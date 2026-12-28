using System.Globalization;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO;

// Reading and writing the kinds of IFCPROPERTY other than a reference value. The values of one attribute (a list, the
// bounds of a range, one table column, the values of an enumeration) share one Unit attribute and, by the schema's rules,
// one value type, so they are written together. Compatible imported values keep their type and unit.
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

    private static string PropertyValueType(string? nominalType) => nominalType switch
    {
        "IFCINTEGER" => "IfcInteger",
        "IFCREAL" => "IfcReal",
        "IFCBOOLEAN" => "IfcBoolean",
        null or "IFCTEXT" => "IfcText",
        "IFCLABEL" => "IfcLabel",
        "IFCIDENTIFIER" => "IfcIdentifier",
        "IFCLENGTHMEASURE" => "IfcLengthMeasure",
        "IFCNUMERICMEASURE" => "IfcNumericMeasure",
        _ => nominalType,
    };

    // The value as imported, its number converted to the written project unit where it has one; null when it was
    // created, is not valid in the written schema or was read in a unit that cannot be kept. A value read
    // without a unit is not kept when the written project declares a default for its kind, such as a currency, which it
    // would otherwise take
    private string? WriteImportedValue(IfcValue value, HashSet<string> projectOtherUnitTypes, bool allowEdit)
    {
        if (value.ImportedNominalType is not { } nominalType
            || ImportedLiteral(value, nominalType, allowEdit) is not { } literal) return null;
        int literalStart = literal.IndexOf('(') + 1;
        // The source read has already checked the literal and canonicalized it. A different schema may
        // disallow the wrapper or its value (for example, IFC4 bounds the length of an IfcLabel).
        if (value.ImportedSchema != Schema &&
            ReadImportedPropertyLiteral(literal.AsSpan(literalStart), nominalType, value.Value, Schema, Iso8859Revision.Current) is null)
            return null;
        // The copied unit was checked against the source schema only, and the schemas differ in currencies, units with
        // an offset and the meaning of a sound power.
        if (value.ImportedSchema != Schema && (OtherMeasureUnitType(nominalType, value.ImportedSchema) is not null
            || value.ImportedUnit is not null)) return null;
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

    private static string? ImportedLiteral(IfcValue value, string nominalType, bool allowEdit)
    {
        if (value.Value == value.ImportedValue || value.ImportedStepValue is null) return value.ImportedStepValue;
        if (!allowEdit) return null;
        // Validate edited text against the same lexical and schema rules as the original input.
        string text = IsPropertyStringType(nominalType) ? StepWriter.Str(value.Value) : value.Value.Trim();
        var literal = ReadImportedPropertyLiteral(text + ")", nominalType, value.Value, value.ImportedSchema, Iso8859Revision.Current);
        if (literal is not null) return literal;
        string real = StepReal(text);
        return real == text ? null
            : ReadImportedPropertyLiteral(real + ")", nominalType, value.Value, value.ImportedSchema, Iso8859Revision.Current);
    }

    private static string WriteValueByType(IfcValue value)
    {
        // Do not reinterpret a rejected imported value without the validation and unit checks above.
        if (value.ImportedNominalType is null)
        {
            string text = value.Value.Trim();
            if (value.Type == "IfcInteger" && IsPropertyInteger(text)) return $"IFCINTEGER({text})";
            if (value.Type == "IfcBoolean" && text is ".T." or ".F.") return $"IFCBOOLEAN({text})";
            if (value.Type == "IfcReal")
            {
                string real = StepReal(text);
                if (IsPropertyReal(real, out _)) return $"IFCREAL({real})";
            }
        }
        return $"IFCTEXT({StepWriter.Str(value.Value)})";
    }

    private static string LiteralType(string literal) => literal[..literal.IndexOf('(')];

    // Compare the value of the written literal rather than its STEP spelling. The wrapper is part of the key;
    // quoted strings (already escaped canonically), logical values and binaries are not decimal numbers.
    private static (string Type, string Value) TypedValueKey(string literal)
    {
        string type = LiteralType(literal);
        var token = literal.AsSpan(type.Length + 1, literal.Length - type.Length - 2);
        if (IsPropertyInteger(token) || IsPropertyReal(token, out _)) return (type, DecimalValueKey(token));
        if (type == "IFCCOMPLEXNUMBER")
        {
            int comma = token.IndexOf(',');
            return (type, $"{DecimalValueKey(token[1..comma])},{DecimalValueKey(token[(comma + 1)..^1])}");
        }
        return (type, token.ToString());
    }

    // Sign, significant digits, and decimal exponent; no binary64 rounding or fixed precision limit.
    private static string DecimalValueKey(ReadOnlySpan<char> token)
    {
        bool negative = token[0] == '-';
        var unsigned = UnsignedPropertyNumber(token);
        int marker = unsigned.IndexOf('E');
        var mantissa = marker < 0 ? unsigned : unsigned[..marker];
        if (mantissa.IndexOfAnyExcept('0', '.') < 0) return "0";
        long exponent = 0;
        if (marker >= 0 && !long.TryParse(unsigned[(marker + 1)..], NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out exponent)) return token.ToString();
        int point = mantissa.IndexOf('.');
        string digits = point < 0 ? mantissa.ToString() : string.Concat(mantissa[..point], mantissa[(point + 1)..]);
        var withoutTrailingZeros = digits.AsSpan().TrimEnd('0');
        int adjustment = digits.Length - withoutTrailingZeros.Length - (point < 0 ? 0 : mantissa.Length - point - 1);
        return string.Create(CultureInfo.InvariantCulture, $"{(negative ? "-" : "")}{withoutTrailingZeros.TrimStart('0')}E{(Int128)exponent + adjustment}");
    }

    private static (string Type, string Value)? EnumerationValueKey(IfcValue value)
    {
        string? literal = value.ImportedNominalType is { } nominalType
            ? ImportedLiteral(value, nominalType, allowEdit: true) : WriteValueByType(value);
        return literal is null ? null : TypedValueKey(literal);
    }

    private static List<int>? MatchEnumerationValues(List<IfcValue> selections, List<IfcValue> members)
    {
        var indices = new Dictionary<(string Type, string Value), int>();
        for (int i = 0; i < members.Count; i++)
            if (EnumerationValueKey(members[i]) is { } key) indices.TryAdd(key, i);
        var matches = new List<int>(selections.Count);
        foreach (var selection in selections)
        {
            if (EnumerationValueKey(selection) is not { } key) return null;
            // A caller can still pick a label or identifier with FromText. Imported selections must match their IFC type.
            if (!indices.TryGetValue(key, out int index)
                && !(selection.ImportedNominalType is null && key.Type == "IFCTEXT"
                    && (indices.TryGetValue(("IFCLABEL", key.Value), out index)
                        || indices.TryGetValue(("IFCIDENTIFIER", key.Value), out index)))) return null;
            matches.Add(index);
        }
        return matches;
    }

    // Imported values keep their type when all of them have compatible literals and share one unit, which an attribute
    // without a Unit of its own cannot carry. Otherwise use authored types, falling back to text for mixed slots.
    private (List<string> Literals, string Unit) WriteValueSlot(StepWriter w, List<IfcValue> values, bool hasUnitAttribute,
        HashSet<string> projectOtherUnitTypes, bool allowEdit = true)
    {
        var literals = new List<string>(values.Count);
        ImportedPropertyUnit? unit = null;
        foreach (var value in values)
        {
            string? kept = WriteImportedValue(value, projectOtherUnitTypes, allowEdit);
            var valueUnit = kept is not null ? value.ImportedUnit : null;
            if (literals.Count == 0) unit = valueUnit;
            if (!ReferenceEquals(valueUnit, unit) || (!hasUnitAttribute && valueUnit is not null)) break;
            string literal = kept ?? WriteValueByType(value);
            if (literals.Count != 0 && LiteralType(literal) != LiteralType(literals[0])) break;
            literals.Add(literal);
        }
        return literals.Count == values.Count ? (literals, unit is null ? "$" : WriteImportedPropertyUnit(w, unit))
            : (values.Select(v => $"IFCTEXT({StepWriter.Str(v.Value)})").ToList(), "$");
    }

    // The enumeration's entity and the literal written for each of its values, or null when it has no values. A value
    // that repeats an earlier one is written once; an enumeration whose name another one with other values already took
    // in this file is written under that name with " (2)", " (3)" and so on after it, as its name is unique in a file
    private (int Id, List<string> Literals)? WriteEnumeration(StepWriter w, IfcPropertyEnumeration enumeration, HashSet<string> projectOtherUnitTypes)
    {
        if (enumeration.Values.Count == 0) return null;
        var (literals, unit) = WriteValueSlot(w, enumeration.Values, hasUnitAttribute: true, projectOtherUnitTypes);
        var unique = new Dictionary<(string Type, string Value), string>();
        var uniqueLiterals = new List<string>(literals.Count);
        for (int i = 0; i < literals.Count; i++)
        {
            var key = TypedValueKey(literals[i]);
            if (unique.TryGetValue(key, out var first)) literals[i] = first;
            else
            {
                unique.Add(key, literals[i]);
                uniqueLiterals.Add(literals[i]);
            }
        }
        if (w.WrittenObjects.TryGetValue(enumeration, out int written)) return (written, literals);

        string attributes = $"{StepWriter.List(uniqueLiterals)},{unit}";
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
                var (literals, unit) = WriteValueSlot(w, [single.Nominal], hasUnitAttribute: true, projectOtherUnitTypes, allowEdit: false);
                return w.Add("IFCPROPERTYSINGLEVALUE", $"{head},{literals[0]},{unit}");
            }
            case IfcPropertyEnumeratedValue enumerated:
            {
                if (enumerated.Values.Count == 0 && ifc2x3) return null;
                // The values take the enumeration's literals, so that each is one of its values; a value that is not
                // in the enumeration drops the reference
                List<string>? literals = null;
                string reference = "$";
                if (enumerated.Enumeration is { } enumeration
                    && MatchEnumerationValues(enumerated.Values, enumeration.Values) is { } indexes
                    && WriteEnumeration(w, enumeration, projectOtherUnitTypes) is var (enumerationId, enumerationLiterals))
                {
                    literals = indexes.ConvertAll(i => enumerationLiterals[i]);
                    reference = StepWriter.Ref(enumerationId);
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
                var seen = new HashSet<(string Type, string Value)>();
                var pairs = Enumerable.Range(0, count).Where(i => seen.Add(TypedValueKey(defining[i]))).ToList();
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
