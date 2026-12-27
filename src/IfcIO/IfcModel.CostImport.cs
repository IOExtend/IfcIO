using System.Globalization;
using IfcIO.Core;
using IfcIO.Model.Cost;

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
        string currency, List<string> warnings)
    {
        // IFC4 bills an item's own values, and its sub-items only through a roll-up value
        item.Ifc4BillsOwnValues = true;
        var quantityIds = entity.GetRefList(8);
        double? rawQuantity = ReadQuantityTotal(step, quantityIds, item, out bool mixed);
        item.Quantity = rawQuantity;
        if (mixed)
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"IFCCOSTITEM #{entity.Id}: quantities of different kinds are summed for values without a unit basis."));

        CostQuantityUnits? quantityUnits = null;
        var values = new List<(StepEntity Entity, double Total, double? Rate, string Currency, (string Label, double Quantity)? Basis)>();
        foreach (int id in entity.GetRefList(7))
        {
            if (step.Find(id) is not { } value || !IsAppliedValue(value)) continue;
            // A value with a category and nothing else rolls up the sub-items: all of them for *, else that category
            if (value.GetString(6) is { Length: > 0 } rollup && value.GetRaw(2) is null && value.GetRaw(3) is null &&
                value.GetRaw(8) is null && value.GetRaw(9) is null)
            {
                if (item.Ifc4RollupCategory is { } first && first != rollup)
                    warnings.Add(string.Create(CultureInfo.InvariantCulture,
                        $"IFCCOSTITEM #{entity.Id}: roll-up #{value.Id} of category '{rollup}' not imported, the item rolls up '{first}'."));
                else item.Ifc4RollupCategory = rollup;
                continue;
            }
            if (TryReadAppliedValue(step, value, currency, 0, out double amount, out string valueCurrency, out string? problem))
            {
                double? rate = rawQuantity.HasValue ? amount : null;
                double total = rawQuantity is double quantity ? amount * quantity : amount;
                if (quantityIds.Count > 0 && value.GetRaw(3) is not null)
                {
                    quantityUnits ??= ReadCostQuantityUnits(step, assignment, quantityIds);
                    if (TryExtendCostRate(step, value, amount, quantityUnits.Value, out total, out rate, out problem) &&
                        quantityUnits.Value.CanonicalTotal is double converted)
                    {
                        item.Quantity = converted;
                        item.UnitBasis = quantityUnits.Value.CanonicalLabel;
                    }
                }
                // Without quantities, a basis says what the amount is priced for, and is kept with it
                var basis = quantityIds.Count == 0 && step.Find(value.GetRef(3)) is { Type: "IFCMEASUREWITHUNIT" } basisMeasure
                    ? CostBasis(step, basisMeasure) : null;
                if (problem is null && double.IsFinite(total))
                {
                    values.Add((value, total, rate, valueCurrency, basis));
                    continue;
                }
            }

            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"IFCCOSTITEM #{entity.Id}: cost value #{value.Id} not imported, {problem ?? "its extended value is not finite"}."));
        }

        // One unit rate times the quantity, as IfcIO writes it with that name and category, stays a unit rate.
        if (values.Count == 1 && values[0].Rate is double unitRate && IsIfcIOUnitRate(values[0].Entity))
        {
            item.UnitRate = unitRate;
            item.Ifc4RateBilled = true;
            item.UnitRateCurrency = values[0].Currency;
            if (values[0].Entity.GetRef(3) is null && values[0].Entity.GetString(1) is { Length: > 0 } basis) item.UnitBasis = basis;
            return;
        }
        // So does one with a basis and no quantity, as IfcIO writes a schedule of rates, where the rate per unit is finite
        if (values.Count == 1 && values[0].Basis is { } rateBasis && IsIfcIOUnitRate(values[0].Entity) &&
            values[0].Total / rateBasis.Quantity is var perUnit && double.IsFinite(perUnit))
        {
            item.UnitRate = perUnit;
            item.UnitRateCurrency = values[0].Currency;
            item.UnitBasis = rateBasis.Label;
            return;
        }
        foreach (var (value, total, _, valueCurrency, basis) in values)
        {
            item.AddCostValue(total, valueCurrency, value.GetString(6), value.GetString(0));
            if (basis is { } kept) (item.CostValues[^1].UnitBasis, item.CostValues[^1].Ifc4BasisQuantity) = kept;
        }

        // A quantity of one kind without a label of its own keeps its kind, in metres, square metres and the like
        if (item.UnitRate is null && item.UnitBasis is null && !mixed && quantityIds.Count > 0)
        {
            var units = quantityUnits ?? ReadCostQuantityUnits(step, assignment, quantityIds);
            if (units.CanonicalTotal is double canonical && units.CanonicalLabel is { } label)
                (item.Quantity, item.UnitBasis) = (canonical, label);
        }
    }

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

    // An item's total adds the amounts it bills and, through a roll-up or as built, its sub-items'; amounts in several
    // currencies have no total in one of them. A roll-up is reported where it mixes them, any other item only where
    // none of its sub-items already does. The item ids are looked up only for a warning.
    private static void ReportMixedRollupCurrencies(IEnumerable<IfcCostSchedule> schedules, Dictionary<int, IfcCostItem> items, List<string> warnings)
    {
        Dictionary<IfcCostItem, int>? ids = null;
        foreach (var schedule in schedules)
        {
            List<string> Currencies(IfcCostItem item) => TotalCurrencies(item, "*", schedule.Currency)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
            foreach (var item in schedule.AllCostItems)
            {
                var currencies = Currencies(item);
                if (currencies.Count < 2) continue;
                bool rollup = item.Ifc4RollupCategory is not null && item.SubCostItems.Count > 0;
                if (!rollup && item.SubCostItems.Any(sub => Currencies(sub).Count > 1)) continue;
                ids ??= items.ToDictionary(pair => pair.Value, pair => pair.Key);
                string sums = rollup ? "its roll-up sums" : "its total sums";
                warnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"IFCCOSTITEM #{(ids.TryGetValue(item, out int id) ? id : 0)}: {sums} amounts in {string.Join(", ", currencies)}, which have no total in one currency."));
            }
        }
    }

    // The currencies of the amounts that an item's total, or its part in one category, adds up, as TotalCost and
    // CategoryTotal add them
    private static IEnumerable<string> TotalCurrencies(IfcCostItem item, string category, string scheduleCurrency)
    {
        bool hasSubItems = item.SubCostItems.Count > 0;
        IEnumerable<string> own = hasSubItems && !item.Ifc4BillsOwnValues ? []
            : item.CostValues.Count > 0
                ? item.CostValues.Where(v => v.IsBilled && (category == "*" || string.Equals(v.Category, category, StringComparison.Ordinal))).Select(v => v.Currency)
            : item.UnitRate.HasValue && item.Quantity.HasValue && (category is "*" or "UnitRate") ? [item.UnitRateCurrency ?? scheduleCurrency]
            : [];
        string? subCategory = !hasSubItems ? null
            : item.Ifc4RollupCategory is null ? (item.Ifc4BillsOwnValues ? null : category)
            : category == "*" ? item.Ifc4RollupCategory
            : item.Ifc4RollupCategory == "*" || item.Ifc4RollupCategory == category ? category : null;
        return subCategory is null ? own
            : own.Concat(item.SubCostItems.SelectMany(sub => TotalCurrencies(sub, subCategory, scheduleCurrency)));
    }

    // A unit basis of length, area, volume, mass or time, as metres, square metres, cubic metres, kilograms or seconds
    private static (string Label, double Quantity)? CostBasis(StepFile step, StepEntity basis)
    {
        if (!TryReadNumber(basis.GetRaw(0), out double amount) || amount <= 0 || step.Find(basis.GetRef(1)) is not { } unit ||
            unit.GetRaw(1)?.Trim().ToUpperInvariant() is not { } type)
            return null;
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
        return double.IsFinite(quantity) && quantity > 0 ? (label, quantity) : null;
    }

    private readonly record struct CostQuantityUnits(string? Type, string? CanonicalLabel, double? CanonicalTotal,
        int? CommonUnit, double RawTotal);

    // Prepare the quantity side once, even when the item has multiple cost values with different bases.
    private static CostQuantityUnits ReadCostQuantityUnits(StepFile step, StepEntity? assignment, List<int> ids)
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
        int? common = first.GetRef(2) ?? defaultUnit?.Id;
        foreach (int id in ids)
        {
            if (step.Find(id) is not { } q || q.Type != first.Type || q.GetReal(3) is not double amount || !double.IsFinite(amount))
                return default;
            int? explicitUnit = q.GetRef(2);
            if (common != (explicitUnit ?? defaultUnit?.Id)) common = null;
            raw += amount;
            double? factor = explicitUnit is int unitId ? PositiveUnitFactor(step, step.Find(unitId), type) : defaultFactor;
            canonical += amount * factor;
        }
        if (canonical is double sum && !double.IsFinite(sum)) canonical = null;
        return new CostQuantityUnits(type, label, canonical, common, raw);
    }

    private static bool TryExtendCostRate(StepFile step, StepEntity value, double amount, CostQuantityUnits quantities,
        out double total, out double? rate, out string? problem)
    {
        total = 0;
        rate = null;
        problem = null;
        if (step.Find(value.GetRef(3)) is not { Type: "IFCMEASUREWITHUNIT" } basis ||
            !TryReadNumber(basis.GetRaw(0), out double basisAmount) || basisAmount <= 0 ||
            step.Find(basis.GetRef(1)) is not { } unit)
            return Fail(out problem, "it has an invalid unit basis");
        if (quantities.Type is not { } type || !string.Equals(type, unit.GetRaw(1), StringComparison.OrdinalIgnoreCase))
            return Fail(out problem, "its unit basis does not match the quantity kind");

        if (quantities.CanonicalTotal is double converted && PositiveUnitFactor(step, unit, type) is double factor)
        {
            double divisor = basisAmount * factor;
            if (divisor <= 0 || !double.IsFinite(divisor)) return Fail(out problem, "its converted unit basis is out of range");
            rate = amount / divisor;
            total = rate.Value * converted;
            return true;
        }
        if (unit.Id == quantities.CommonUnit && unit.Type == "IFCCONTEXTDEPENDENTUNIT")
        {
            total = amount * (quantities.RawTotal / basisAmount);
            return true;
        }
        return Fail(out problem, "its quantity units cannot be converted to the cost unit basis");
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
                if (quantity.GetString(1) is { Length: > 0 } basis) item.UnitBasis = basis;
            }
            else if (!kind.Equals(quantity.Type, StringComparison.OrdinalIgnoreCase))
            {
                mixed = true;
            }
        }
        return total;
    }

    private static bool IsUnitRateValue(StepEntity value) =>
        string.Equals(value.GetString(0), "UnitRate", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value.GetString(6), "UnitRate", StringComparison.OrdinalIgnoreCase);

    /// <summary>Amount of an applied value: an inline measure, a measure with a monetary unit, or components combined
    /// by an arithmetic operator. The cost item applies the unit basis to its quantities separately.</summary>
    private static bool TryReadAppliedValue(StepFile step, StepEntity value, string defaultCurrency, int depth,
        out double amount, out string currency, out string? problem)
    {
        amount = 0;
        currency = defaultCurrency;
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
            var parts = new List<double>();
            foreach (int id in components)
            {
                if (step.Find(id) is not { } component || !IsAppliedValue(component))
                {
                    problem = string.Create(CultureInfo.InvariantCulture, $"component #{id} is not an applied value");
                    return false;
                }
                if (!TryReadAppliedValue(step, component, defaultCurrency, depth + 1, out double part, out string partCurrency, out problem))
                    return false;
                if (parts.Count == 0) currency = partCurrency;
                else if (op is ".ADD." or ".SUBTRACT." && !string.Equals(currency, partCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    problem = "its components have incompatible currencies";
                    return false;
                }
                parts.Add(part);
            }
            double result = parts[0];
            foreach (double part in parts.Skip(1))
            {
                switch (op)
                {
                    case ".ADD.": result += part; break;
                    case ".SUBTRACT.": result -= part; break;
                    case ".MULTIPLY.": result *= part; break;
                    case ".DIVIDE." when part != 0: result /= part; break;
                    case ".DIVIDE.":
                        problem = "a component it divides by is zero";
                        return false;
                    default:
                        problem = $"its operator {op} is not one IFC4 defines";
                        return false;
                }
            }
            amount = result;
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
            if (MonetaryCurrency(step.Find(measure.GetRef(1))) is { } measureCurrency) currency = measureCurrency;
        }
        else if (!TryReadNumber(value.GetRaw(2), out amount))
        {
            problem = "it has no numeric value";
            return false;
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
    private static void ReadIfc4CostItemProperties(StepFile step, Dictionary<int, IfcCostItem> items, string projectCurrency, List<string> warnings,
        bool readQuantities)
    {
        foreach (var relation in step.IndexedOfType("IFCRELDEFINESBYPROPERTIES"))
        {
            var targets = relation.GetRefList(4).Where(items.ContainsKey).Select(id => items[id]).ToList();
            if (targets.Count == 0 || step.Find(relation.GetRef(5)) is not { } definition) continue;

            if (definition.Type.Equals("IFCELEMENTQUANTITY", StringComparison.OrdinalIgnoreCase) && readQuantities)
            {
                foreach (var item in targets.Where(item => item.Quantity is null))
                {
                    item.Quantity = ReadQuantityTotal(step, definition.GetRefList(5), item, out bool mixed);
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

    private static void ReadIfc4CostScheduleCurrencies(StepFile step, Dictionary<int, IfcCostSchedule> schedules)
    {
        if (schedules.Count == 0) return;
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
                    if (schedules.TryGetValue(target, out var schedule)) schedule.Currency = currency;
            }
        }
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
