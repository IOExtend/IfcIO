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
    private static void ReadIfc4CostItemValues(StepFile step, StepEntity entity, IfcCostItem item, string currency, List<string> warnings)
    {
        var values = new List<(StepEntity Entity, double Amount, string Currency)>();
        foreach (int id in entity.GetRefList(7))
        {
            if (step.Find(id) is not { } value || !IsAppliedValue(value)) continue;
            if (TryReadAppliedValue(step, value, currency, 0, out double amount, out string valueCurrency, out string? problem))
                values.Add((value, amount, valueCurrency));
            else
                warnings.Add(string.Create(CultureInfo.InvariantCulture, $"IFCCOSTITEM #{entity.Id}: cost value #{value.Id} not imported, {problem}."));
        }

        if (ReadQuantityTotal(step, entity.GetRefList(8), item, out bool mixed) is not double quantity)
        {
            foreach (var (value, amount, valueCurrency) in values)
                item.AddCostValue(amount, valueCurrency, value.GetString(6), value.GetString(0));
            return;
        }

        if (mixed)
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"IFCCOSTITEM #{entity.Id}: quantities of different kinds are summed, as IFC4 defines the total quantity."));
        item.Quantity = quantity;
        // One unit rate times the quantity, as IfcIO writes it, stays a unit rate
        if (values.Count == 1 && IsUnitRateValue(values[0].Entity))
        {
            item.UnitRate = values[0].Amount;
            item.UnitRateCurrency = values[0].Currency;
            if (values[0].Entity.GetString(1) is { Length: > 0 } basis) item.UnitBasis = basis;
            return;
        }
        foreach (var (value, amount, valueCurrency) in values)
            item.AddCostValue(amount * quantity, valueCurrency, value.GetString(6), value.GetString(0));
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
    /// by an arithmetic operator; divided by its unit basis.</summary>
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

        if (depth == 0 && step.Find(value.GetRef(3)) is { Type: "IFCMEASUREWITHUNIT" } unitBasis &&
            TryReadNumber(unitBasis.GetRaw(0), out double basis) && basis > 0)
            amount /= basis;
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
        string? currency = unit.GetString(0) ?? unit.GetRaw(0)?.Trim().Trim('.');
        return string.IsNullOrWhiteSpace(currency) || currency == "$" ? null : currency;
    }

    /// <summary>Currency of the project's monetary unit, if its unit assignment has one.</summary>
    private static string? ProjectCurrency(StepFile step, StepEntity? assignment) =>
        assignment?.GetRefList(0).Select(id => MonetaryCurrency(step.Find(id))).FirstOrDefault(c => c is not null);

    /// <summary>Quantities an IFC4 cost item defines as an element quantity, and the unit rate in IfcIO's property
    /// set: the item's informational quantity and rate where its cost values are totals.</summary>
    private static void ReadIfc4CostItemProperties(StepFile step, Dictionary<int, IfcCostItem> items, string projectCurrency, List<string> warnings)
    {
        foreach (var relation in step.IndexedOfType("IFCRELDEFINESBYPROPERTIES"))
        {
            var targets = relation.GetRefList(4).Where(items.ContainsKey).Select(id => items[id]).ToList();
            if (targets.Count == 0 || step.Find(relation.GetRef(5)) is not { } definition) continue;

            if (definition.Type.Equals("IFCELEMENTQUANTITY", StringComparison.OrdinalIgnoreCase))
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

    /// <summary>An IFC4 date and time: UTC with Z, a local time converted to UTC, and an unspecified time as it is.</summary>
    internal static string Ifc4DateTime(DateTime date) => date.Kind switch
    {
        DateTimeKind.Utc => date.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture),
        DateTimeKind.Local => date.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture),
        _ => date.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
    };

    /// <summary>A time for comparison with others: local times as UTC, unspecified ones as they are.</summary>
    private static DateTime Instant(DateTime date) => date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date;
}
