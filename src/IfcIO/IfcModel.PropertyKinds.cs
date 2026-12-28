using System.Globalization;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO;

// Reading and writing the kinds of IFCPROPERTY other than a reference value. The values of one attribute (a list, the
// bounds of a range, one table column, the values of an enumeration) share one Unit attribute and, by the schema's rules,
// one value type, so they are written together: unchanged imported values keep their type and unit, and otherwise all of
// them are written by their Type
public sealed partial class IfcModel
{
    // Complex properties nested deeper than this are not read
    private const int MaxComplexPropertyDepth = 16;

    private static readonly string[] CurveInterpolations = ["LINEAR", "LOG_LINEAR", "LOG_LOG", "NOTDEFINED"];

    private static string? ReadEnumerationName(ReadOnlySpan<char> token)
    {
        if (token.Length < 3 || token[0] != '.' || token[^1] != '.') return null;
        string name = token[1..^1].ToString().ToUpperInvariant();
        return Array.IndexOf(CurveInterpolations, name) >= 0 ? name : null;
    }

    // The value as imported, its number converted to the written project unit where it has one; null when it was
    // created or changed, is not valid in the written schema or was read in a unit that cannot be kept. A value read
    // without a unit is not kept when the written project declares a default for its kind, such as a currency, which it
    // would otherwise take
    private string? WriteImportedValue(IfcValue value, HashSet<string> projectOtherUnitTypes)
    {
        if (value.ImportedStepValue is not { } literal || value.ImportedNominalType is not { } nominalType
            || !string.Equals(value.Value, value.ImportedValue, StringComparison.Ordinal)) return null;
        int literalStart = literal.IndexOf('(') + 1;
        // The source read has already checked the literal and canonicalized it. A different schema may
        // disallow the wrapper or its value (for example, IFC4 bounds the length of an IfcLabel).
        if (value.ImportedSchema != Schema &&
            ReadImportedPropertyLiteral(literal.AsSpan(literalStart), nominalType, value.Value, Schema, Iso8859Revision.Current) is null)
            return null;
        // The copied unit was checked against the source schema only, and the schemas differ in currencies, units with
        // an offset and the meaning of a sound power.
        if (value.ImportedSchema is { } source && source != Schema && OtherMeasureUnitType(nominalType, source) is not null) return null;
        if (value.ImportedUnit is null && OtherMeasureUnitType(nominalType, Schema) is { } unitKind
            && projectOtherUnitTypes.Contains(unitKind)) return null;

        if (WrittenPropertyUnitFactor(PropertyUnitType(nominalType)) is not { } targetFactor) return literal;
        if (value.ImportedUnitFactor is not { } sourceFactor) return null;
        var token = literal.AsSpan(literalStart..^1);
        if (sourceFactor == targetFactor) return TryReadPropertyReal(token, out _) ? literal : null;

        // The property is written without a unit override. Convert its magnitude to the written project unit.
        if (PropertyDecimal.Parse(token) is not { } nominal || nominal.Multiply(sourceFactor).DivideAndRound(targetFactor) is not double converted)
            return null;
        // A shortest round-trip spelling (e.g. 5.E-324) can be materially different as a STEP decimal.
        string text = double.IsSubnormal(converted) ? StepReal(converted.ToString("G17", CultureInfo.InvariantCulture)) : StepWriter.RealRoundTrip(converted);
        return $"{nominalType}({text})";
    }

    private static string WriteValueByType(IfcValue value) => value.Type switch
    {
        "IfcInteger" => $"IFCINTEGER({value.Value})",
        "IfcReal" => $"IFCREAL({StepReal(value.Value)})",
        "IfcBoolean" => $"IFCBOOLEAN({value.Value})",
        _ => $"IFCTEXT({StepWriter.Str(value.Value)})",
    };

    // The values of one attribute and the Unit written for them. Imported values are kept with their type when all of
    // them are unchanged and share one unit, which an attribute without a Unit of its own cannot carry. Otherwise each is
    // written by its Type, and all as IfcText when their Types differ, so that the attribute holds one value type
    private (List<string> Literals, string Unit) WriteValueSlot(StepWriter w, List<IfcValue> values, bool hasUnitAttribute,
        HashSet<string> projectOtherUnitTypes)
    {
        var literals = new List<string>(values.Count);
        foreach (var value in values)
        {
            if (WriteImportedValue(value, projectOtherUnitTypes) is not { } literal) break;
            literals.Add(literal);
        }
        if (literals.Count == values.Count)
        {
            var unit = values.FirstOrDefault(v => v.ImportedUnit is not null)?.ImportedUnit;
            if (unit is null) return (literals, "$");
            if (hasUnitAttribute && values.All(v => ReferenceEquals(v.ImportedUnit, unit))) return (literals, WriteImportedPropertyUnit(w, unit));
        }

        literals = values.Select(WriteValueByType).ToList();
        if (literals.Select(l => l.AsSpan(0, l.IndexOf('(')).ToString()).Distinct(StringComparer.Ordinal).Skip(1).Any())
            literals = values.Select(v => $"IFCTEXT({StepWriter.Str(v.Value)})").ToList();
        return (literals, "$");
    }

    // The enumeration's entity and the literal written for each of its values, or null when it has no values. A value
    // that repeats an earlier one is written once; an enumeration whose name another one with other values already took
    // in this file is written under that name with " (2)", " (3)" and so on after it, as its name is unique in a file
    private (int Id, List<string> Literals)? WriteEnumeration(StepWriter w, IfcPropertyEnumeration enumeration, HashSet<string> projectOtherUnitTypes)
    {
        if (enumeration.Values.Count == 0) return null;
        var (literals, unit) = WriteValueSlot(w, enumeration.Values, hasUnitAttribute: true, projectOtherUnitTypes);
        if (w.WrittenObjects.TryGetValue(enumeration, out int written)) return (written, literals);

        string attributes = $"{StepWriter.List(literals.Distinct(StringComparer.Ordinal))},{unit}";
        for (int n = 1; ; n++)
        {
            string name = n == 1 ? enumeration.Name : $"{enumeration.Name} ({n})";
            if (!w.WrittenEnumerations.TryGetValue(name, out var sameName))
                w.WrittenEnumerations[name] = sameName = [];
            int id = sameName.Find(e => e.Attributes == attributes).Id;
            if (id == 0 && sameName.Count == 0)
            {
                id = w.Add("IFCPROPERTYENUMERATION", $"{StepWriter.Str(name)},{attributes}");
                sameName.Add((attributes, id));
            }
            if (id == 0) continue;
            w.WrittenObjects[enumeration] = id;
            return (id, literals);
        }
    }

    // Writes a property and returns its entity, or null when this schema cannot hold it: IFC2X3 has no empty list,
    // enumerated value or table and no range without a bound, and a complex property needs at least one property
    private int? WriteProperty(StepWriter w, IfcProperty property, HashSet<IfcComplexProperty> openComplexProperties,
        HashSet<string> projectOtherUnitTypes)
    {
        string head = $"{StepWriter.Str(property.Name)},{StepWriter.Str(property.Description)}";
        bool ifc2x3 = Schema == IfcSchema.Ifc2x3;
        switch (property)
        {
            case IfcPropertySingleValue single:
            {
                var (literals, unit) = WriteValueSlot(w, [single.Nominal], hasUnitAttribute: true, projectOtherUnitTypes);
                return w.Add("IFCPROPERTYSINGLEVALUE", $"{head},{literals[0]},{unit}");
            }
            case IfcPropertyEnumeratedValue enumerated:
            {
                if (enumerated.Values.Count == 0 && ifc2x3) return null;
                // The values take the enumeration's literals, so that each is one of its values; a value that is not
                // in the enumeration drops the reference
                List<string>? literals = null;
                string reference = "$";
                if (enumerated.Enumeration is { } enumeration)
                {
                    var indexes = enumerated.Values
                        .Select(v => enumeration.Values.FindIndex(e => string.Equals(e.Value, v.Value, StringComparison.Ordinal))).ToList();
                    if (indexes.TrueForAll(i => i >= 0) && WriteEnumeration(w, enumeration, projectOtherUnitTypes) is var (enumerationId, enumerationLiterals))
                    {
                        literals = indexes.ConvertAll(i => enumerationLiterals[i]);
                        reference = StepWriter.Ref(enumerationId);
                    }
                }
                literals ??= WriteValueSlot(w, enumerated.Values, hasUnitAttribute: false, projectOtherUnitTypes).Literals;
                string values = literals.Count == 0 ? "$" : StepWriter.List(literals);
                return w.Add("IFCPROPERTYENUMERATEDVALUE", $"{head},{values},{reference}");
            }
            case IfcPropertyListValue list:
            {
                if (list.Values.Count == 0 && ifc2x3) return null;
                var (literals, unit) = WriteValueSlot(w, list.Values, hasUnitAttribute: true, projectOtherUnitTypes);
                return w.Add("IFCPROPERTYLISTVALUE", $"{head},{(literals.Count == 0 ? "$" : StepWriter.List(literals))},{unit}");
            }
            case IfcPropertyBoundedValue bounded:
            {
                if (ifc2x3 && bounded.UpperBound is null && bounded.LowerBound is null) return null;
                IfcValue?[] slots = ifc2x3 ? [bounded.UpperBound, bounded.LowerBound] : [bounded.UpperBound, bounded.LowerBound, bounded.SetPoint];
                var present = slots.OfType<IfcValue>().ToList();
                var (literals, unit) = WriteValueSlot(w, present, hasUnitAttribute: true, projectOtherUnitTypes);
                int next = 0;
                var written = slots.Select(v => v is null ? "$" : literals[next++]).ToList();
                string setPoint = ifc2x3 ? "" : $",{written[2]}";
                return w.Add("IFCPROPERTYBOUNDEDVALUE", $"{head},{written[0]},{written[1]},{unit}{setPoint}");
            }
            case IfcPropertyTableValue table:
            {
                // Pairs up to the shorter list; a pair whose defining value repeats an earlier one is left out, as the
                // defining values are unique
                int count = Math.Min(table.DefiningValues.Count, table.DefinedValues.Count);
                var (defining, definingUnit) = WriteValueSlot(w, table.DefiningValues.Take(count).ToList(), hasUnitAttribute: true, projectOtherUnitTypes);
                var (defined, definedUnit) = WriteValueSlot(w, table.DefinedValues.Take(count).ToList(), hasUnitAttribute: true, projectOtherUnitTypes);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var pairs = Enumerable.Range(0, count).Where(i => seen.Add(defining[i])).ToList();
                if (pairs.Count == 0 && ifc2x3) return null;
                string definingList = pairs.Count == 0 ? "$" : StepWriter.List(pairs.Select(i => defining[i]));
                string definedList = pairs.Count == 0 ? "$" : StepWriter.List(pairs.Select(i => defined[i]));
                string interpolation = ifc2x3 ? ""
                    : table.CurveInterpolation?.ToUpperInvariant() is { } name && Array.IndexOf(CurveInterpolations, name) >= 0 ? $",.{name}." : ",$";
                return w.Add("IFCPROPERTYTABLEVALUE",
                    $"{head},{definingList},{definedList},{StepWriter.Str(table.Expression)},{definingUnit},{definedUnit}{interpolation}");
            }
            case IfcComplexProperty complex:
            {
                // A complex property never contains itself
                if (!openComplexProperties.Add(complex)) return null;
                var ids = new List<int>();
                foreach (var nested in complex.Properties)
                {
                    if (WriteProperty(w, nested, openComplexProperties, projectOtherUnitTypes) is int id) ids.Add(id);
                }
                openComplexProperties.Remove(complex);
                if (ids.Count == 0) return null;
                return w.Add("IFCCOMPLEXPROPERTY", $"{head},{StepWriter.Str(complex.UsageName)},{StepWriter.List(ids.Select(StepWriter.Ref))}");
            }
            default:
                return null;
        }
    }
}
