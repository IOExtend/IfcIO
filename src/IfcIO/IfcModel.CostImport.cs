using System.Globalization;
using IfcIO.Core;
using IfcIO.Model.Cost;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    /// <summary>Property set that holds a cost item's unit rate when IFC4 cost values cannot carry it without
    /// changing the item's total.</summary>
    internal const string CostItemPropertySetName = "IfcIO_CostItem";
    private const string CostSchedulePropertySetName = "IfcIO_CostSchedule";

    /// <summary>Reads the cost values and quantities that an IFC4 cost item lists. With quantities, IFC4 defines
    /// the values as unit costs multiplied by the total quantity; without, as totals. The item gets the same total.</summary>
    private static void ReadIfc4CostItemValues(StepFile step, StepEntity entity, IfcCostItem item, StepEntity? assignment,
        string currency, List<CachedCostRollup> cachedRollups, List<string> warnings)
    {
        // IFC4 bills an item's own values, and its sub-items only through a roll-up value
        item.Ifc4BillsOwnValues = true;
        var quantityIds = entity.GetRefList(8);
        double? rawQuantity = ReadQuantityTotal(step, quantityIds, item, out bool mixed);
        var quantityUnits = !mixed && quantityIds.Count > 0 ? ReadCostQuantityUnits(step, assignment, quantityIds) : default;
        item.Quantity = quantityUnits.CanonicalTotal ?? rawQuantity;
        if (quantityUnits.CanonicalTotal.HasValue) item.UnitBasis = quantityUnits.CanonicalLabel;
        else if (rawQuantity.HasValue && quantityUnits.HasUnit)
            ReadUnconvertedCostQuantity(step, entity, item, quantityIds, quantityUnits, warnings);
        if (mixed)
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"IFCCOSTITEM #{entity.Id}: quantities of different kinds are summed for values without a unit basis."));

        // A parent must keep the basis of a local quote: dropping it can make a categorized charge a roll-up.
        bool keepListedQuotes = item.SubCostItems.Count > 0 && rawQuantity.HasValue;
        var values = new List<(StepEntity Entity, double Amount, double Total, double? Rate, string Currency, (string Label, double Quantity, bool ContextCount)? Basis)>();
        foreach (int id in entity.GetRefList(7))
        {
            if (step.Find(id) is not { } value || !IsAppliedValue(value)) continue;
            // On a parent, a category rolls up the sub-items even if the exporter stored a cached amount.
            if (item.SubCostItems.Count > 0 && value.GetString(6) is { Length: > 0 } rollup && value.GetRaw(3) is null &&
                value.GetRaw(8) is null && value.GetRaw(9) is null)
            {
                item.Ifc4Rollups.Add((value.GetString(0), value.GetString(1), rollup, value.GetString(4), value.GetString(5), value.GetString(7)));
                ReportCostValueQualifications(entity, value, warnings);
                if (value.GetRaw(2) is not null)
                    cachedRollups.Add(new(entity.Id, value, rollup));
                continue;
            }
            if (TryReadAppliedValue(step, value, currency, 0, out double amount, out string? valueCurrency, out string? problem) &&
                valueCurrency is not null)
            {
                double? rate = rawQuantity.HasValue ? amount : null;
                double total = rawQuantity is double quantity ? amount * quantity : amount;
                if (rawQuantity is double raw && quantityUnits.CanonicalTotal is double canonical && raw != canonical)
                    rate = total / canonical;
                if (quantityIds.Count > 0 && value.GetRaw(3) is not null)
                {
                    TryExtendCostRate(step, value, amount, quantityUnits, out total, out rate, out problem);
                }
                // Without quantities, a basis says what the amount is priced for, and is kept with it
                var basis = quantityIds.Count == 0 && step.Find(value.GetRef(3)) is { Type: "IFCMEASUREWITHUNIT" } basisMeasure
                    ? CostBasis(step, basisMeasure) : null;
                if (quantityIds.Count == 0 && value.GetRaw(3) is not null && basis is null)
                    problem = "its unit basis cannot be represented";
                if (problem is null && double.IsFinite(total))
                {
                    values.Add((value, amount, total, rate, valueCurrency, basis));
                    continue;
                }
            }

            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"IFCCOSTITEM #{entity.Id}: cost value #{value.Id} not imported, {problem ?? (valueCurrency is null ? "its value is not monetary" : "its extended value is not finite")}."));
        }
        if ((item.Ifc4Rollups.Count > 0 || keepListedQuotes && values.Exists(v => v.Entity.GetRaw(3) is not null)) &&
            rawQuantity is double direct && item.Quantity is double normalized)
            item.Ifc4DirectRollupQuantity = (direct, normalized);

        // One unit rate times the quantity, as IfcIO writes it with that name and category, stays a unit rate.
        // Qualified values stay values so their restrictions can be written back.
        if (values.Count == 1 && values[0].Rate is double unitRate && double.IsFinite(unitRate) && IsIfcIOUnitRate(values[0].Entity) &&
            !(keepListedQuotes && values[0].Entity.GetRaw(3) is not null) &&
            !HasCostValueQualifications(values[0].Entity))
        {
            item.UnitRate = unitRate;
            item.Ifc4RateBilled = true;
            item.UnitRateCurrency = values[0].Currency;
            if (values[0].Entity.GetRef(3) is null && values[0].Entity.GetString(1) is { Length: > 0 } basis) item.UnitBasis ??= basis;
            return;
        }
        // Keep the per-unit projection, but also the native quote: estimates can carry a price before the takeoff.
        if (values.Count == 1 && values[0].Basis is { ContextCount: false } rateBasis && IsIfcIOUnitRate(values[0].Entity) && !HasCostValueQualifications(values[0].Entity) &&
            values[0].Total / rateBasis.Quantity is var perUnit && double.IsFinite(perUnit))
        {
            item.UnitRate = perUnit;
            item.UnitRateCurrency = values[0].Currency;
            item.UnitBasis = rateBasis.Label;
            item.Ifc4StandaloneQuote = (values[0].Total, rateBasis.Quantity, perUnit, rateBasis.Label, values[0].Entity.GetString(1));
            return;
        }
        foreach (var (value, amount, total, _, valueCurrency, basis) in values)
        {
            item.AddCostValue(total, valueCurrency, value.GetString(6), value.GetString(0));
            if (keepListedQuotes && value.GetRaw(3) is not null)
            {
                item.CostValues[^1].Ifc4ListedQuoteRequired = true;
                item.CostValues[^1].Ifc4ListedQuote = ReadListedCostQuote(step, value, quantityUnits.Type!, item.UnitBasis, amount, total);
            }
            if (basis is { } kept)
                (item.CostValues[^1].UnitBasis, item.CostValues[^1].Ifc4BasisQuantity, item.CostValues[^1].Ifc4ContextCountBasis) = kept;
            (item.CostValues[^1].Ifc4ApplicableDate, item.CostValues[^1].Ifc4FixedUntilDate, item.CostValues[^1].Ifc4Condition) =
                (value.GetString(4), value.GetString(5), value.GetString(7));
            ReportCostValueQualifications(entity, value, warnings);
        }
    }

    private readonly record struct CachedCostRollup(int ItemId, StepEntity Value, string Category);

    private static void ReportCachedCostRollups(StepFile step, Dictionary<int, IfcCostItem> items,
        List<CachedCostRollup> cached, string currency, List<string> warnings)
    {
        var subtotals = new Dictionary<(IfcCostItem, string), Dictionary<string, double>>();
        foreach (var entry in cached)
        {
            // AppliedValue is the subtotal before the parent's own quantity multiplier.
            var amounts = items[entry.ItemId].SubCostItems.SelectMany(child => child.BilledAmounts(currency, subtotals, entry.Category));
            double subtotal = IfcCostItem.Summarize(amounts, currency, out string? subtotalCurrency);
            if (TryReadAppliedValue(step, entry.Value, currency, 0, out double amount, out string? cachedCurrency, out _) &&
                subtotal == amount && string.Equals(cachedCurrency, subtotalCurrency, StringComparison.OrdinalIgnoreCase))
                continue;
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"IFCCOSTITEM #{entry.ItemId}: cached amount on cost value #{entry.Value.Id} disagrees with the nested subtotal and was ignored."));
        }
    }

    private static void ReportCostValueQualifications(StepEntity entity, StepEntity value, List<string> warnings)
    {
        if (value.GetRaw(4) is not null || value.GetRaw(5) is not null)
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"IFCCOSTITEM #{entity.Id}: cost value #{value.Id} applies only between dates, which the total does not take into account; the dates are kept for saving."));
        if (value.GetRaw(7) is not null)
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"IFCCOSTITEM #{entity.Id}: cost value #{value.Id} has a condition whose applicability the total does not evaluate; the condition is kept for saving."));
    }

    private static bool HasCostValueQualifications(StepEntity value) =>
        value.GetRaw(4) is not null || value.GetRaw(5) is not null || value.GetRaw(7) is not null;

    // IfcIO writes a unit rate with both its name and its category UnitRate; another program's value of that name is
    // a value like any other
    private static bool IsIfcIOUnitRate(StepEntity value) =>
        string.Equals(value.GetString(0), "UnitRate", StringComparison.Ordinal) &&
        string.Equals(value.GetString(6), "UnitRate", StringComparison.Ordinal);

    // A schedule of rates lists what each unit of a basis costs: a value with a basis and no quantity to price is a
    // rate there, and no charge
    private static void MarkCatalogueRates(IEnumerable<IfcCostSchedule> schedules)
    {
        foreach (var schedule in schedules.Where(s => s.ScheduleType == IfcCostScheduleType.ScheduleOfRates))
            foreach (var value in schedule.AllCostItems.SelectMany(item => item.CostValues).Where(v => v.Ifc4BasisQuantity is not null))
                value.IsCatalogueRate = true;
    }

    // An amount of an earlier IfcIO export with no project currency is in its item's schedule currency; an item in
    // schedules of different currencies, or in none, has no known currency for it, which is reported
    private static void ResolveLegacyCostCurrencies(List<IfcCostSchedule> schedules, Dictionary<int, IfcCostItem> items,
        List<(int ItemId, IfcCostValue Value)> amounts, List<string> warnings)
    {
        if (amounts.Count == 0) return;
        var currencies = new Dictionary<IfcCostItem, HashSet<string>>();
        foreach (var schedule in schedules)
            foreach (var item in schedule.AllCostItems)
            {
                if (!currencies.TryGetValue(item, out var set)) currencies.Add(item, set = new(StringComparer.OrdinalIgnoreCase));
                set.Add(schedule.Currency);
            }
        foreach (var (itemId, value) in amounts)
        {
            if (currencies.TryGetValue(items[itemId], out var set) && set.Count == 1) value.Currency = set.First();
            else
                warnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"IFCCOSTITEM #{itemId}: an amount of {value.Amount} has no currency of its own, and the item is in {(set is null ? "no cost schedule" : "schedules of different currencies")}; it is read in {value.Currency}."));
        }
    }

    private static void ReportMixedCostCurrencies(IEnumerable<IfcCostSchedule> schedules, Dictionary<int, IfcCostItem> items, List<string> warnings)
    {
        var ids = items.ToDictionary(pair => pair.Value, pair => pair.Key);
        var reported = new HashSet<IfcCostItem>();
        foreach (var schedule in schedules)
        {
            var subtotals = new Dictionary<(IfcCostItem, string), Dictionary<string, double>>();
            var currencyTotals = new Dictionary<IfcCostItem, string[]>();
            foreach (var item in schedule.AllCostItems)
            {
                if (currencyTotals.ContainsKey(item)) continue;
                var currencies = item.BilledAmounts(schedule.Currency, subtotals).Select(v => v.Currency).OfType<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
                currencyTotals.Add(item, currencies);
                if (currencies.Length < 2 || !reported.Add(item)) continue;
                string source = item.Ifc4Rollups.Count > 0 ? "its roll-up" : "the item";
                warnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"IFCCOSTITEM #{ids[item]}: {source} sums amounts in {string.Join(", ", currencies)}, which have no total in one currency."));
            }
            if (schedule.RootCostItems.All(root => currencyTotals[root].Length < 2) &&
                schedule.RootCostItems.SelectMany(root => currencyTotals[root]).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.Ordinal).ToArray() is { Length: > 1 } mixed)
                warnings.Add($"Cost schedule '{schedule.Name}' sums amounts in {string.Join(", ", mixed)}, which have no total in one currency.");
        }
    }

    // A unit basis of length, area, volume, mass or time, as metres, square metres, cubic metres, kilograms or seconds
    private static (string Label, double Quantity, bool ContextCount)? CostBasis(StepFile step, StepEntity basis, bool allowGenericCount = false)
    {
        if (!TryReadNumber(basis.GetRaw(0), out double amount) || amount <= 0 || step.Find(basis.GetRef(1)) is not { } unit ||
            unit.GetRaw(1)?.Trim().ToUpperInvariant() is not { } type)
            return null;
        string? measure = CostBasisMeasureType(basis);
        if (type == ".USERDEFINED." && (measure == "IFCCOUNTMEASURE" || allowGenericCount && IsGenericCostBasisMeasure(measure)) &&
            NamedContextCountUnit(step, unit) is { } name)
            return (name, amount, true);
        string? label = type switch
        {
            ".LENGTHUNIT." => "m",
            ".AREAUNIT." => "m2",
            ".VOLUMEUNIT." => "m3",
            ".MASSUNIT." => "kg",
            ".TIMEUNIT." => "s",
            _ => null,
        };
        if (label is null || PositiveUnitFactor(step, unit, type) is not double factor) return null;
        double quantity = amount * factor;
        return double.IsFinite(quantity) && quantity > 0 ? (label, quantity, false) : null;
    }

    private readonly record struct CostQuantityUnits(string? Type, string? CanonicalLabel, double? CanonicalTotal,
        int? CommonUnit, double RawTotal, bool HasUnit, SourceCostQuantities? Source);

    internal sealed record SourceCostQuantities(double RawTotal, PropertyDecimal Canonical, SourceCostQuantity[] Rows)
    {
        internal bool UsesNamedUnit => Rows[0].Unit.Type == "IFCCONTEXTDEPENDENTUNIT";
    }
    internal sealed record SourceCostQuantity(string Kind, string Name, string? Description, string? Formula,
        string Amount, SourceCostUnit Unit);
    internal sealed record SourceCostUnit(string Type, string Arguments, string? Dimensions = null,
        string? Measure = null, SourceCostUnit? BaseUnit = null);
    internal sealed record ListedCostQuote(double Amount, double Total, string? QuantityUnit, string Measure, SourceCostUnit Unit,
        PropertyDecimal CanonicalBasis);

    private static ListedCostQuote? ReadListedCostQuote(StepFile step, StepEntity value, string type, string? quantityUnit,
        double amount, double total)
    {
        // Only called after extending the price against compatible quantities. Save the denominator without
        // converting its decimal to binary64, so an underflowing basis still extends correctly on reopen.
        if (ReadUnitRecord(step.Find(value.GetRef(3))) is not { } basis ||
            ReadUnitRecord(step.Find(basis.GetRef(1))) is not { } unit ||
            ReadCostDecimal(ExtractNominalValue(basis.GetRaw(0))) is not { Significand.Sign: > 0 } exact)
            return null;

        if (CaptureNamedCostUnit(step, unit, type) is { } named)
            return new(amount, total, quantityUnit, basis.GetRaw(0)!, named, exact);

        return ReadPropertyUnitFactor(step, unit, type, IfcSchema.Ifc4) is { } factor
            ? new(amount, total, quantityUnit, basis.GetRaw(0)!, CaptureCostUnit(step, unit, type), exact.Multiply(factor))
            : null;
    }

    private static double? WriteListedQuoteAmount(IfcCostItem item, IfcCostValue value, ListedCostQuote quote)
    {
        if (!item.Quantity.HasValue) return value.Amount;
        if (item.UnitBasis != quote.QuantityUnit) return null;
        if (value.Amount == quote.Total && item.Quantity == item.Ifc4DirectRollupQuantity?.Canonical)
            return quote.Amount;
        if (value.Amount == 0) return 0;
        if (!double.IsFinite(value.Amount) || !double.IsFinite(item.Quantity.Value)) return null;

        // CostValues holds the billed amount. If it or the takeoff changed, recover the price for the same basis.
        var quantity = item.Ifc4SourceQuantities?.Canonical ?? ReadCostDecimal(StepWriter.RealRoundTrip(item.Quantity.Value));
        var amount = ReadCostDecimal(StepWriter.RealRoundTrip(value.Amount));
        return quantity is { Significand.Sign: > 0 } q && amount is { } billed
            ? billed.Multiply(quote.CanonicalBasis).DivideAndRound(q) : null;
    }

    private static void ReadUnconvertedCostQuantity(StepFile step, StepEntity entity, IfcCostItem item, List<int> ids,
        CostQuantityUnits units, List<string> warnings)
    {
        if (units.Source is { } source)
        {
            item.Ifc4SourceQuantities = source;
            return;
        }
        if (step.Find(units.CommonUnit) is { Type: "IFCCONTEXTDEPENDENTUNIT" } unit &&
            string.Equals(unit.GetRaw(1), units.Type, StringComparison.OrdinalIgnoreCase) &&
            unit.GetString(2) is { } name && step.Find(unit.GetRef(0)) is { Type: "IFCDIMENSIONALEXPONENTS", Arguments.Count: 7 } dimensions &&
            Enumerable.Range(0, 7).All(i => dimensions.GetInt(i).HasValue))
        {
            item.Ifc4QuantityContextUnit = (step.Find(ids[0])!.Type, units.Type!, name, string.Join(",", dimensions.Arguments));
            item.UnitBasis = name;
            return;
        }
        item.Ifc4UnsupportedQuantityUnits = true;
        warnings.Add(string.Create(CultureInfo.InvariantCulture,
            $"{entity.Type} #{entity.Id}: the quantity units for cost item '{item.Name}' cannot be converted or written to IFC4."));
    }

    // Prepare the quantity side once, even when the item has multiple cost values with different bases.
    private static CostQuantityUnits ReadCostQuantityUnits(StepFile step, StepEntity? assignment, List<int> ids, IfcSchema schema = IfcSchema.Ifc4)
    {
        if (step.Find(ids[0]) is not { } first) return default;
        var (type, label) = first.Type switch
        {
            "IFCQUANTITYLENGTH" => (".LENGTHUNIT.", "m"),
            "IFCQUANTITYAREA" => (".AREAUNIT.", "m2"),
            "IFCQUANTITYVOLUME" => (".VOLUMEUNIT.", "m3"),
            "IFCQUANTITYWEIGHT" => (".MASSUNIT.", "kg"),
            "IFCQUANTITYTIME" => (".TIMEUNIT.", "s"),
            "IFCQUANTITYCOUNT" => (".USERDEFINED.", null),
            _ => (null, null),
        };
        if (type is null) return default;

        double? defaultFactor = ParseProjectUnitFactor(step, assignment, type, out var defaultUnit);
        double raw = 0;
        double? canonical = 0;
        bool needsSource = false;
        bool rawLosesPrecision = false;
        int? common = first.GetRef(2) ?? defaultUnit?.Id;
        bool hasUnit = common.HasValue;
        foreach (int id in ids)
        {
            if (step.Find(id) is not { } q || q.Type != first.Type || q.GetReal(3) is not double amount || !double.IsFinite(amount))
                return default;
            int? explicitUnit = q.GetRef(2);
            hasUnit |= explicitUnit.HasValue;
            int? effectiveUnit = explicitUnit ?? defaultUnit?.Id;
            if (common != effectiveUnit && !EquivalentContextUnits(step, step.Find(common), step.Find(effectiveUnit)))
                common = null;
            raw += amount;
            bool nonzeroRoundedToZero = amount == 0 && q.GetRaw(3) is { } token && IsPropertyReal(token, out bool zero) && !zero;
            rawLosesPrecision |= double.IsSubnormal(amount) || nonzeroRoundedToZero;
            double? factor = explicitUnit is int unitId ? PositiveUnitFactor(step, step.Find(unitId), type) : defaultFactor;
            double? converted = amount * factor;
            if (converted is double scaled && (double.IsSubnormal(amount) || double.IsSubnormal(scaled) ||
                scaled == 0 && (amount != 0 || nonzeroRoundedToZero)))
                needsSource = true;
            canonical += converted;
        }
        if (canonical is double sum && !double.IsFinite(sum)) canonical = null;
        // Keep the original decimal quantities and their units if rounding the terms loses meaningful bits.
        bool exactNamed = schema == IfcSchema.Ifc2x3 && (rawLosesPrecision || !double.IsFinite(raw)) &&
            CaptureNamedCostUnit(step, step.Find(common), type) is not null;
        var source = exactNamed || needsSource && canonical.HasValue
            ? ReadSourceCostQuantities(step, ids, defaultUnit, type, raw, schema, exactNamed) : null;
        if (exactNamed && source is null) raw = double.NaN; // Decline a projection when the exact takeoff could not be kept.
        return new CostQuantityUnits(type, label, needsSource ? null : canonical, common, raw, hasUnit, source);
    }

    private static SourceCostQuantities? ReadSourceCostQuantities(StepFile step, List<int> ids, StepEntity? defaultUnit,
        string type, double rawTotal, IfcSchema schema, bool named)
    {
        if (!named && !double.IsFinite(rawTotal)) return null;
        var rows = new SourceCostQuantity[ids.Count];
        var units = new Dictionary<int, (SourceCostUnit Unit, PropertyDecimal Factor)>();
        PropertyDecimal sum = default;
        for (int i = 0; i < ids.Count; ++i)
        {
            var q = step.Find(ids[i])!;
            var unit = q.GetRef(2) is int id ? step.Find(id) : defaultUnit;
            if (unit is null || q.GetRaw(3) is not { } literal || ReadCostDecimal(literal) is not { } exact) return null;
            if (!units.TryGetValue(unit.Id, out var source))
            {
                if (named && CaptureNamedCostUnit(step, unit, type) is { } original)
                    source = (original, new PropertyDecimal(1, 0));
                else if (!named && ReadPropertyUnitFactor(step, unit, type, schema) is { } factor)
                    source = (CaptureCostUnit(step, unit, type), factor);
                else return null;
                units.Add(unit.Id, source);
            }
            if (sum.Add(exact.Multiply(source.Factor)) is not { } next) return null;
            sum = next;
            // These quantity kinds store a REAL, even if the reader accepted an integer token.
            rows[i] = new(q.Type, q.GetString(0) ?? "Quantity", q.GetString(1), q.GetString(4),
                IsPropertyInteger(literal) ? literal + "." : literal, source.Unit);
        }
        return new(rawTotal, sum, rows);
    }

    private static SourceCostUnit? CaptureNamedCostUnit(StepFile step, StepEntity? unit, string type) =>
        unit is { Type: "IFCCONTEXTDEPENDENTUNIT" } && string.Equals(type, unit.GetRaw(1), StringComparison.OrdinalIgnoreCase) &&
        unit.GetString(2) is { Length: > 0 } name &&
        ReadUnitRecord(step.Find(unit.GetRef(0))) is { Type: "IFCDIMENSIONALEXPONENTS", Arguments.Count: 7 } dimensions &&
        Enumerable.Range(0, 7).All(i => dimensions.GetInt(i).HasValue)
            ? new(unit.Type, $"{type},{StepWriter.Str(name)}", dimensions.RawArgs) : null;

    // Follow the same separator-normalized records as ReadPropertyUnitFactor, which checked the whole chain.
    private static SourceCostUnit CaptureCostUnit(StepFile step, StepEntity unit, string type)
    {
        unit = ReadUnitRecord(unit)!;
        if (unit.Type == "IFCSIUNIT") return new(unit.Type, string.Join(",", unit.Arguments));
        var dimensions = ReadUnitRecord(step.Find(unit.GetRef(0)))!;
        var measure = ReadUnitRecord(step.Find(unit.GetRef(3)))!;
        return new("IFCCONVERSIONBASEDUNIT", $"{type},{StepWriter.Str(unit.GetString(2))}",
            dimensions.RawArgs, measure.GetRaw(0), CaptureCostUnit(step, step.Find(measure.GetRef(1))!, type));
    }

    private static int WriteSourceCostUnit(StepWriter writer, SourceCostUnit unit, Dictionary<SourceCostUnit, int> units)
    {
        if (units.TryGetValue(unit, out int id)) return id;
        string arguments = unit.Arguments;
        if (unit.Dimensions is { } dimensions)
        {
            int dim = writer.Add("IFCDIMENSIONALEXPONENTS", dimensions);
            arguments = $"{StepWriter.Ref(dim)},{arguments}";
            if (unit.BaseUnit is { } baseUnit)
            {
                int conversion = writer.Add("IFCMEASUREWITHUNIT", $"{unit.Measure},{StepWriter.Ref(WriteSourceCostUnit(writer, baseUnit, units))}");
                arguments += $",{StepWriter.Ref(conversion)}";
            }
        }
        id = writer.Add(unit.Type, arguments);
        units.Add(unit, id);
        return id;
    }

    private static void WriteSourceCostQuantities(StepWriter writer, SourceCostQuantities source, List<int> ids, bool listed,
        Dictionary<SourceCostUnit, int> units, bool ifc4)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        int suffix = 0;
        foreach (var row in source.Rows)
        {
            string name = row.Name;
            // IfcElementQuantity requires distinct quantity names, while IfcCostItem does not.
            if (!listed)
                while (!names.Add(name)) name = string.Create(CultureInfo.InvariantCulture, $"Quantity {++suffix}");
            string formula = ifc4 ? $",{StepWriter.Str(row.Formula)}" : "";
            ids.Add(writer.Add(row.Kind,
                $"{StepWriter.Str(name)},{StepWriter.Str(row.Description)},{StepWriter.Ref(WriteSourceCostUnit(writer, row.Unit, units))},{row.Amount}{formula}"));
        }
    }

    private static PropertyDecimal? ReadCostDecimal(string literal) =>
        IsPropertyReal(literal, out _) || IsPropertyInteger(literal) ? PropertyDecimal.Parse(literal) : null;

    private static bool EquivalentContextUnits(StepFile step, StepEntity? first, StepEntity? second)
    {
        if (first is not { Type: "IFCCONTEXTDEPENDENTUNIT" } || second is not { Type: "IFCCONTEXTDEPENDENTUNIT" }) return false;
        if (first.Id == second.Id) return true;
        if (!string.Equals(first.GetRaw(1), second.GetRaw(1), StringComparison.OrdinalIgnoreCase) ||
            first.GetString(2) is not { } name || name != second.GetString(2) ||
            step.Find(first.GetRef(0)) is not { Type: "IFCDIMENSIONALEXPONENTS", Arguments.Count: 7 } a ||
            step.Find(second.GetRef(0)) is not { Type: "IFCDIMENSIONALEXPONENTS", Arguments.Count: 7 } b) return false;
        for (int i = 0; i < 7; ++i)
            if (a.GetInt(i) is not int exponent || b.GetInt(i) != exponent) return false;
        return true;
    }

    private static bool TryExtendCostRate(StepFile step, StepEntity value, double amount, CostQuantityUnits quantities,
        out double total, out double? rate, out string? problem)
    {
        total = 0;
        rate = null;
        problem = null;
        if (step.Find(value.GetRef(3)) is not { Type: "IFCMEASUREWITHUNIT" } basis ||
            !TryReadNumber(basis.GetRaw(0), out double basisAmount) ||
            step.Find(basis.GetRef(1)) is not { } unit)
            return Fail(out problem, "it has an invalid unit basis");
        if (quantities.Type is not { } type || !string.Equals(type, unit.GetRaw(1), StringComparison.OrdinalIgnoreCase))
            return Fail(out problem, "its unit basis does not match the quantity kind");

        if (quantities.Source is { } source)
        {
            PropertyDecimal? factorForBasis = source.UsesNamedUnit
                ? EquivalentContextUnits(step, unit, step.Find(quantities.CommonUnit)) ? new PropertyDecimal(1, 0) : null
                : ReadPropertyUnitFactor(step, unit, type, IfcSchema.Ifc4);
            if (ReadCostDecimal(ExtractNominalValue(basis.GetRaw(0))) is not { Significand.Sign: > 0 } exactBasis ||
                factorForBasis is not { } exactFactor ||
                ReadCostDecimal(StepWriter.RealRoundTrip(amount)) is not { } price ||
                price.Multiply(source.Canonical).DivideAndRound(exactBasis.Multiply(exactFactor)) is not double extended)
                return Fail(out problem, "its extended value cannot be represented from the original quantities and unit basis");
            total = extended;
            return true;
        }
        if (basisAmount <= 0) return Fail(out problem, "it has an invalid unit basis");

        if (quantities.CanonicalTotal is double converted && PositiveUnitFactor(step, unit, type) is double factor)
        {
            double divisor = basisAmount * factor;
            double perUnit = amount / divisor;
            if (double.IsNormal(divisor) && (double.IsNormal(perUnit) || amount == 0))
            {
                total = perUnit * converted;
                if (double.IsFinite(total))
                {
                    rate = perUnit;
                    return true;
                }
            }
            total = ExtendCostRateScaled(amount, converted, basisAmount, factor);
            return true;
        }
        if (EquivalentContextUnits(step, unit, step.Find(quantities.CommonUnit)))
        {
            total = ExtendCostRateScaled(amount, quantities.RawTotal, basisAmount, 1);
            return true;
        }
        return Fail(out problem, "its quantity units cannot be converted to the cost unit basis");
    }

    // Keep the significands near one so neither the converted basis nor the quantity-to-basis ratio
    // needs to fit in a double before the price is applied.
    private static double ExtendCostRateScaled(double amount, double quantity, double basis, double factor)
    {
        if (!double.IsFinite(quantity)) return double.NaN;
        if (amount == 0 || quantity == 0) return 0;
        int pricePower = Math.ILogB(amount), quantityPower = Math.ILogB(quantity);
        int basisPower = Math.ILogB(basis), factorPower = Math.ILogB(factor);
        double numerator = Math.ScaleB(amount, -pricePower) * Math.ScaleB(quantity, -quantityPower);
        double denominator = Math.ScaleB(basis, -basisPower) * Math.ScaleB(factor, -factorPower);
        return Math.ScaleB(numerator / denominator, pricePower + quantityPower - basisPower - factorPower);
    }

    /// <summary>Sum of the values of physical quantities, as IFC4 totals a cost item's quantities; null with none.</summary>
    private static double? ReadQuantityTotal(StepFile step, IReadOnlyList<int> ids, IfcCostItem item, out bool mixed)
    {
        double? total = null;
        string? kind = null;
        mixed = false;
        foreach (int id in ids)
        {
            if (step.Find(id) is not { } quantity || !quantity.Type.StartsWith("IFCQUANTITY", StringComparison.OrdinalIgnoreCase) ||
                quantity.GetReal(3) is not double value || !double.IsFinite(value))
                continue;
            total = (total ?? 0) + value;
            if (kind is null)
            {
                kind = quantity.Type;
                item.Ifc4QuantityDescription = quantity.GetString(1);
            }
            else if (!kind.Equals(quantity.Type, StringComparison.OrdinalIgnoreCase))
            {
                mixed = true;
            }
        }
        return total;
    }

    /// <summary>Amount of an applied value: an inline measure, a measure with a monetary unit, or components combined
    /// by an arithmetic operator. The cost item applies the unit basis to its quantities separately.</summary>
    private static bool TryReadAppliedValue(StepFile step, StepEntity value, string defaultCurrency, int depth,
        out double amount, out string? currency, out string? problem)
    {
        amount = 0;
        currency = null;
        problem = null;
        if (depth > 16)
        {
            problem = "its components are nested too deeply";
            return false;
        }

        string? op = value.GetRaw(8)?.Trim().ToUpperInvariant();
        var components = value.GetRefList(9);
        if (op is not null && op != "$" && components.Count > 0)
        {
            for (int i = 0; i < components.Count; i++)
            {
                int id = components[i];
                if (step.Find(id) is not { } component || !IsAppliedValue(component))
                {
                    problem = string.Create(CultureInfo.InvariantCulture, $"component #{id} is not an applied value");
                    return false;
                }
                if (HasCostValueQualifications(component) || component.GetRaw(3) is not null)
                    return Fail(out problem, string.Create(CultureInfo.InvariantCulture,
                        $"component #{id} has a date, condition or unit basis that cannot be preserved when evaluating the expression"));
                if (!TryReadAppliedValue(step, component, defaultCurrency, depth + 1, out double part, out string? partCurrency, out problem))
                    return false;
                if (i == 0)
                {
                    (amount, currency) = (part, partCurrency);
                    continue;
                }
                bool sameUnit = string.Equals(currency, partCurrency, StringComparison.OrdinalIgnoreCase);
                switch (op)
                {
                    case ".ADD." or ".SUBTRACT.":
                        if (!sameUnit) return Fail(out problem, "its components have incompatible currencies or units");
                        amount = op == ".ADD." ? amount + part : amount - part;
                        break;
                    case ".MULTIPLY.":
                        if (currency is not null && partCurrency is not null)
                            return Fail(out problem, "it multiplies two monetary components");
                        currency ??= partCurrency;
                        amount *= part;
                        break;
                    case ".DIVIDE.":
                        if (part == 0) return Fail(out problem, "a component it divides by is zero");
                        if (partCurrency is not null)
                        {
                            if (!sameUnit) return Fail(out problem, "it divides by a component with incompatible units or currency");
                            currency = null;
                        }
                        amount /= part;
                        break;
                    default:
                        problem = $"its operator {op} is not one IFC4 defines";
                        return false;
                }
            }
        }
        else if (value.GetRef(2) is int valueId)
        {
            if (step.Find(valueId) is not { Type: "IFCMEASUREWITHUNIT" } measure)
            {
                problem = $"its value is an {step.Find(valueId)?.Type ?? "unknown entity"}, which is not read";
                return false;
            }
            if (!TryReadNumber(measure.GetRaw(0), out amount))
            {
                problem = "its measure has no numeric value";
                return false;
            }
            currency = MonetaryCurrency(step.Find(measure.GetRef(1)));
            if (currency is null) return Fail(out problem, "its measure has an unsupported nonmonetary unit");
        }
        else
        {
            string? raw = value.GetRaw(2);
            if (!TryReadNumber(raw, out amount)) return Fail(out problem, "it has no numeric value");
            int open = raw?.IndexOf('(') ?? -1;
            string? type = open > 0 ? raw![..open].Trim().ToUpperInvariant() : null;
            switch (type)
            {
                case "IFCMONETARYMEASURE": currency = defaultCurrency; break;
                case "IFCRATIOMEASURE" or "IFCPOSITIVERATIOMEASURE" or "IFCNORMALISEDRATIOMEASURE" or
                    "IFCREAL" or "IFCINTEGER" or "IFCPOSITIVEINTEGER" or "IFCCOUNTMEASURE" or "IFCNUMERICMEASURE": break;
                default: return Fail(out problem, "its value has an unsupported measure type");
            }
        }

        return double.IsFinite(amount) || Fail(out problem, "its value is not finite");
    }

    private static bool Fail(out string? problem, string reason)
    {
        problem = reason;
        return false;
    }

    private static bool TryReadNumber(string? raw, out double value) =>
        double.TryParse(ExtractNominalValue(raw), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    /// <summary>Currency of an IFCMONETARYUNIT: a label in IFC4, an enumeration in IFC2X3.</summary>
    private static string? MonetaryCurrency(StepEntity? unit)
    {
        if (unit is null || !unit.Type.Equals("IFCMONETARYUNIT", StringComparison.OrdinalIgnoreCase)) return null;
        string? raw = unit.GetRaw(0)?.Trim();
        string? currency = raw is not null && raw.StartsWith('.') ? raw.Trim('.') : unit.GetString(0);
        return string.IsNullOrWhiteSpace(currency) || currency == "$" ? null : currency;
    }

    /// <summary>Currency of the project's monetary unit, if its unit assignment has one.</summary>
    private static string? ProjectCurrency(StepFile step, StepEntity? assignment) =>
        assignment?.GetRefList(0).Select(id => MonetaryCurrency(step.Find(id))).FirstOrDefault(c => c is not null);

    /// <summary>Quantities an IFC4 cost item defines as an element quantity, and the unit rate in IfcIO's property
    /// set, in both schemas: the item's informational quantity and rate where its cost values are totals. IFC2X3 reads
    /// its element quantities with the item's values.</summary>
    private static void ReadIfc4CostItemProperties(StepFile step, Dictionary<int, IfcCostItem> items, StepEntity? assignment,
        string projectCurrency, List<string> warnings, bool readQuantities)
    {
        foreach (var relation in step.IndexedOfType("IFCRELDEFINESBYPROPERTIES"))
        {
            var targets = relation.GetRefList(4).Where(items.ContainsKey).Select(id => items[id]).ToList();
            if (targets.Count == 0 || step.Find(relation.GetRef(5)) is not { } definition) continue;

            if (definition.Type.Equals("IFCELEMENTQUANTITY", StringComparison.OrdinalIgnoreCase) && readQuantities)
            {
                foreach (var item in targets.Where(item => item.Quantity is null))
                {
                    var ids = definition.GetRefList(5);
                    item.Quantity = ReadQuantityTotal(step, ids, item, out bool mixed);
                    if (!mixed && ids.Count > 0)
                    {
                        var units = ReadCostQuantityUnits(step, assignment, ids);
                        if (units.CanonicalTotal is double canonical) (item.Quantity, item.UnitBasis) = (canonical, units.CanonicalLabel);
                        else if (item.Quantity.HasValue && units.HasUnit) ReadUnconvertedCostQuantity(step, definition, item, ids, units, warnings);
                        // IfcIO's informational quantities previously kept their model unit label in Description.
                        else if (step.Find(ids[0])?.GetString(0) == "Quantity") item.UnitBasis = item.Ifc4QuantityDescription;
                    }
                    if (mixed)
                        warnings.Add(string.Create(CultureInfo.InvariantCulture, $"IFCELEMENTQUANTITY #{definition.Id}: quantities of different kinds are summed."));
                }
            }
            else if (definition.Type.Equals("IFCPROPERTYSET", StringComparison.OrdinalIgnoreCase) &&
                definition.GetString(2) == CostItemPropertySetName)
            {
                foreach (int id in definition.GetRefList(4))
                {
                    if (step.Find(id) is not { Type: "IFCPROPERTYSINGLEVALUE" } property) continue;
                    switch (property.GetString(0))
                    {
                        case "UnitRate" when TryReadNumber(property.GetRaw(2), out double rate):
                            string currency = MonetaryCurrency(step.Find(property.GetRef(3))) ?? projectCurrency;
                            foreach (var item in targets)
                            {
                                item.UnitRate = rate;
                                item.Ifc4RateInformational = true;
                                item.UnitRateCurrency = currency;
                            }
                            break;
                        case "UnitBasis" when ExtractNominalValue(property.GetRaw(2)) is { Length: > 0 } basis:
                            foreach (var item in targets) item.UnitBasis ??= basis;
                            break;
                    }
                }
            }
        }
    }

    private static Dictionary<int, string> ReadCostScheduleCurrencies(StepFile step, HashSet<int> schedules)
    {
        var currencies = new Dictionary<int, string>();
        if (schedules.Count == 0) return currencies;
        foreach (var relation in step.IndexedOfType("IFCRELDEFINESBYPROPERTIES"))
        {
            if (step.Find(relation.GetRef(5)) is not { Type: "IFCPROPERTYSET" } set || set.GetString(2) != CostSchedulePropertySetName)
                continue;
            foreach (int id in set.GetRefList(4))
            {
                if (step.Find(id) is not { Type: "IFCPROPERTYSINGLEVALUE" } property || property.GetString(0) != "Currency") continue;
                string currency = ExtractNominalValue(property.GetRaw(2));
                if (string.IsNullOrWhiteSpace(currency)) continue;
                foreach (int target in relation.GetRefList(4))
                    if (schedules.Contains(target)) currencies[target] = currency;
            }
        }
        return currencies;
    }

    /// <summary>An IFC4 date and time: UTC with Z, a local time converted to UTC, and an unspecified time as it is,
    /// each with its fraction of a second, to the tick, when it has one.</summary>
    internal static string Ifc4DateTime(DateTime date) => date.Kind switch
    {
        DateTimeKind.Utc => date.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture),
        DateTimeKind.Local => date.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture),
        _ => date.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
    };

    /// <summary>A time for comparison with others: local times as UTC, unspecified ones as they are.</summary>
    private static DateTime Instant(DateTime date) => date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date;
}
