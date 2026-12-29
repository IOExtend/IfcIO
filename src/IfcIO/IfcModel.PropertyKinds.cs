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
    // Count complex properties (not leaves) along a path, on both read and write.
    private const int MaxComplexPropertyDepth = 32;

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
        "IFCCONTEXTDEPENDENTMEASURE" => "IfcContextDependentMeasure",
        _ => nominalType,
    };

    // The value as imported, its number converted to the written project unit where it has one; null when it was
    // created, is not valid in the written schema or was read in a unit that cannot be kept. A value read
    // without a unit is not kept when the written project declares a default for its kind, such as a currency, which it
    // would otherwise take
    private string? WriteImportedValue(StepWriter w, IfcValue value, HashSet<string> projectOtherUnitTypes, bool allowEdit)
    {
        if (value.ImportedNominalType is not { } nominalType
            || ImportedLiteral(value, nominalType, allowEdit) is not { } literal) return null;
        int literalStart = literal.IndexOf('(') + 1;
        // The source read has already checked the literal and canonicalized it. A different schema may
        // disallow the wrapper or its value (for example, IFC4 bounds the length of an IfcLabel).
        if (value.ImportedSchema != Schema &&
            ReadImportedPropertyLiteral(literal.AsSpan(literalStart), nominalType, value.Value, Schema, Iso8859Revision.Current) is null)
            return null;
        if (value.ImportedSchema != Schema)
        {
            string? sourceKind = OtherMeasureUnitType(nominalType, value.ImportedSchema);
            string? targetKind = OtherMeasureUnitType(nominalType, Schema);
            if (sourceKind != targetKind) return null;
            if (value.ImportedUnit is { } unit)
            {
                if (!w.CheckedPropertyUnits.TryGetValue((unit, targetKind), out bool valid))
                    w.CheckedPropertyUnits[(unit, targetKind)] = valid = CanWritePropertyUnit(unit, targetKind, value.ImportedSchema, Schema);
                if (!valid) return null;
            }
            else if (sourceKind is not null) return null; // No retained unit to establish the same meaning.
        }
        if (value.ImportedUnit is null && OtherMeasureUnitType(nominalType, Schema) is { } unitKind
            && projectOtherUnitTypes.Contains(unitKind)) return null;

        if (value.ImportedUnit is not null || WrittenPropertyUnitFactor(PropertyUnitType(nominalType)) is not { } targetFactor) return literal;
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

    internal static string? ImportedLiteral(IfcValue value, string nominalType, bool allowEdit)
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

    internal static string WriteValueByType(IfcValue value)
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

    internal static string LiteralType(string literal) => literal[..literal.IndexOf('(')];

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

    // Match imported measures in their source units, before the writer rounds any conversions. For units whose
    // conversion is not known here, require the same unit definition as well as the same exact nominal value.
    private static (string Type, string Value, string? Unit)? InputValueKey(IfcValue value, Dictionary<ImportedPropertyUnit, string> units)
    {
        string? literal = value.ImportedNominalType is { } nominalType
            ? ImportedLiteral(value, nominalType, allowEdit: true) : WriteValueByType(value);
        if (literal is null) return null;
        var (type, key) = TypedValueKey(literal);
        if (value.ImportedNominalType is null) return (type, key, null);
        var token = literal.AsSpan(type.Length + 1, literal.Length - type.Length - 2);
        if (value.ImportedUnitFactor is { } factor)
        {
            return PropertyDecimal.Parse(token) is { } number
                ? (type, ExactNumberKey(number.Multiply(factor)), PropertyUnitType(type))
                : (type, key, $"{PropertyUnitType(type)}:{ExactNumberKey(factor)}");
        }
        if (value.ImportedUnit is not { } unit) return (type, key, null);
        if (unit.Records[^1] is { Type: "IFCSIUNIT", Arguments: [_, ImportedUnitToken kind, ImportedUnitToken prefix, ImportedUnitToken name] }
            && name.Token != ".DEGREE_CELSIUS." && SiPrefix(prefix.Token == "$" ? null : prefix.Token.Trim('.')) is { } si
            && PropertyDecimal.Parse(token) is { } magnitude)
        {
            int power = name.Token switch { ".SQUARE_METRE." => 2, ".CUBIC_METRE." => 3, _ => 1 };
            return (type, ExactNumberKey(magnitude.Multiply(new PropertyDecimal(1, power * si.Exponent))), $"{kind.Token}{name.Token}");
        }
        if (!units.TryGetValue(unit, out string? definition))
        {
            units.Add(unit, definition = DescribeUnit(unit));
        }
        return (type, key, definition);
    }

    private static string DescribeUnit(ImportedPropertyUnit unit)
    {
        var scratch = new StepWriter();
        return DescribePropertyRecord(scratch, StepEntity.ParseRef(WriteImportedPropertyUnit(scratch, unit))!.Value);
    }

    // Values from different properties or files can carry separate declarations of one unit
    private static bool IsSameUnit(ImportedPropertyUnit? first, ImportedPropertyUnit? second) =>
        ReferenceEquals(first, second) || (first is not null && second is not null && DescribeUnit(first) == DescribeUnit(second));

    private static string ExactNumberKey(PropertyDecimal number) =>
        string.Create(CultureInfo.InvariantCulture, $"{number.Significand}E{number.Exponent}");

    private static bool HasImportedUnit(IfcValue value) => value.ImportedNominalType is not null
        && (value.ImportedUnit is not null || value.ImportedUnitFactor.HasValue);

    internal static List<int>? MatchEnumerationValues(List<IfcValue> selections, List<IfcValue> members)
    {
        var units = new Dictionary<ImportedPropertyUnit, string>();
        var indices = new Dictionary<(string Type, string Value, string? Unit), int>();
        for (int i = 0; i < members.Count; i++)
            if (InputValueKey(members[i], units) is { } key) indices.TryAdd(key, i);
        var matches = new List<int>(selections.Count);
        foreach (var selection in selections)
        {
            if (InputValueKey(selection, units) is not { } key) return null;
            // A caller can still pick a label or identifier with FromText. Imported selections must match their IFC type.
            if (!indices.TryGetValue(key, out int index)
                && !(selection.ImportedNominalType is null && key.Type == "IFCTEXT"
                    && (indices.TryGetValue(("IFCLABEL", key.Value, null), out index)
                        || indices.TryGetValue(("IFCIDENTIFIER", key.Value, null), out index)))) return null;
            matches.Add(index);
        }
        return matches;
    }

    private static int[] UniqueWrittenValues(List<IfcValue> values, List<string> literals, string description)
        => FirstPropertyValueIndices(values, literals.Count, literals, description);

    // Keep the first of genuinely equal values. IDS uses exact input keys; export also checks that distinct
    // input values will not collide after rounding into the written project units.
    internal static int[] FirstPropertyValueIndices(List<IfcValue> values, int count, List<string>? written = null,
        string? description = null)
    {
        var units = new Dictionary<ImportedPropertyUnit, string>();
        var seen = new Dictionary<(string Type, string Value, string? Unit), int>();
        var firstIndices = new int[count];
        for (int i = 0; i < count; i++)
        {
            var key = written is null ? InputValueKey(values[i], units) : WrittenKey(written[i]);
            if (key is null || seen.TryAdd(key.Value, i)) firstIndices[i] = i;
            else
            {
                int first = seen[key.Value];
                if (written is not null && !ReferenceEquals(values[first], values[i]))
                {
                    var firstValue = InputValueKey(values[first], units);
                    if (firstValue is null || firstValue != InputValueKey(values[i], units))
                    {
                        if (description is not null)
                            throw new InvalidOperationException($"Cannot write {description}: distinct input values would have the same written value.");
                        first = i;
                    }
                }
                firstIndices[i] = first;
            }
        }
        return firstIndices;

        static (string Type, string Value, string? Unit) WrittenKey(string literal)
        {
            var (type, key) = TypedValueKey(literal);
            return (type, key, null);
        }
    }

    // A mixed slot is written entirely as text. IDS uses the same compatibility check with source-unit literals,
    // because auditing should not depend on rounding into the output project's units.
    internal struct PropertyValueSlot
    {
        internal string? Type { get; private set; }
        internal ImportedPropertyUnit? Unit { get; private set; }

        internal bool TryAdd(string type, ImportedPropertyUnit? unit, bool hasUnitAttribute)
        {
            if (!hasUnitAttribute && unit is not null) return false;
            if (Type is not null) return type == Type && IsSameUnit(unit, Unit);
            Type = type;
            Unit = unit;
            return true;
        }
    }

    private (List<string> Literals, string Unit) WriteValueSlot(StepWriter w, List<IfcValue> values, bool hasUnitAttribute,
        HashSet<string> projectOtherUnitTypes, bool allowEdit = true, ImportedPropertyUnit? emptyUnit = null)
    {
        var literals = new List<string>(values.Count);
        var slot = new PropertyValueSlot();
        foreach (var value in values)
        {
            string? kept = WriteImportedValue(w, value, projectOtherUnitTypes, allowEdit);
            string literal = kept ?? WriteValueByType(value);
            if (!slot.TryAdd(LiteralType(literal), kept is null ? null : value.ImportedUnit, hasUnitAttribute)) break;
            literals.Add(literal);
        }
        var unit = values.Count == 0 ? emptyUnit : slot.Unit;
        return literals.Count == values.Count ? (literals, unit is null ? "$" : WriteImportedPropertyUnit(w, unit))
            : (values.Select(TextPropertyLiteral).ToList(), "$");
    }

    internal static string TextPropertyLiteral(IfcValue value) => $"IFCTEXT({StepWriter.Str(value.Value)})";

    // The enumeration's entity and the literal written for each of its values, or null when it has no values. A value
    // that repeats an earlier one is written once; an enumeration whose name another one with other values already took
    // in this file is written under that name with " (2)", " (3)" and so on after it, as its name is unique in a file
    private (int Id, List<string> Literals)? WriteEnumeration(StepWriter w, IfcPropertyEnumeration enumeration, HashSet<string> projectOtherUnitTypes)
    {
        if (enumeration.Values.Count == 0) return null;
        var (literals, unit) = WriteValueSlot(w, enumeration.Values, hasUnitAttribute: true, projectOtherUnitTypes);
        for (int i = 0; i < literals.Count; i++)
        {
            var member = enumeration.Values[i];
            if (HasImportedUnit(member) && LiteralType(literals[i]) != member.ImportedNominalType)
                throw new InvalidOperationException($"Cannot write enumeration '{enumeration.Name}': its allowed values' units and types cannot be preserved in the written schema and units.");
        }
        var firstIndices = UniqueWrittenValues(enumeration.Values, literals, $"enumeration '{enumeration.Name}'");
        var uniqueLiterals = new List<string>(literals.Count);
        for (int i = 0; i < literals.Count; i++)
        {
            if (firstIndices[i] == i) uniqueLiterals.Add(literals[i]);
            else literals[i] = literals[firstIndices[i]];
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
        => WriteProperty(w, property, openComplexProperties, projectOtherUnitTypes, 0, out _);

    private int? WriteProperty(StepWriter w, IfcProperty property, HashSet<IfcComplexProperty> openComplexProperties,
        HashSet<string> projectOtherUnitTypes, int depth, out int height)
    {
        height = 0;
        if (property is IfcComplexProperty complex && openComplexProperties.Contains(complex)) return null;
        // IFC2X3 PartOfComplex permits at most one parent; emit separate copies in that schema.
        bool reuse = Schema != IfcSchema.Ifc2x3;
        if (reuse && w.WrittenProperties.TryGetValue(property, out var saved))
        {
            height = saved.Height;
            CheckDepth(depth + height);
            return saved.Id;
        }
        if (property is IfcComplexProperty) CheckDepth(depth + 1);
        int? id = WritePropertyRecord(w, property, openComplexProperties, projectOtherUnitTypes, depth, out height);
        if (reuse && id is int written) w.WrittenProperties.Add(property, (written, height));
        return id;

        void CheckDepth(int total)
        {
            if (total > MaxComplexPropertyDepth)
                throw new InvalidOperationException($"Cannot write property '{property.Name}': complex property depth exceeds {MaxComplexPropertyDepth}.");
        }
    }

    private int? WritePropertyRecord(StepWriter w, IfcProperty property, HashSet<IfcComplexProperty> openComplexProperties,
        HashSet<string> projectOtherUnitTypes, int depth, out int height)
    {
        height = 0;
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
                if (literals is null && enumerated.Enumeration is not null && enumerated.Values.Exists(HasImportedUnit))
                    throw new InvalidOperationException($"Cannot write enumerated property '{property.Name}': its selection does not match the enumeration in type, unit and magnitude.");
                if (literals is null)
                {
                    // Unlike the enumeration's member list, an unreferenced selection can mix types.
                    literals = new List<string>(enumerated.Values.Count);
                    foreach (var selection in enumerated.Values)
                    {
                        string? kept = selection.ImportedUnit is null
                            ? WriteImportedValue(w, selection, projectOtherUnitTypes, allowEdit: true) : null;
                        if (HasImportedUnit(selection) && kept is null)
                            throw new InvalidOperationException($"Cannot write enumerated property '{property.Name}': without an enumeration reference, its selection's unit and type cannot be preserved in the written project units.");
                        literals.Add(kept ?? WriteValueByType(selection));
                    }
                }
                string values = literals.Count == 0 ? "$" : StepWriter.List(literals);
                return w.Add("IFCPROPERTYENUMERATEDVALUE", $"{head},{values},{reference}");
            }
            case IfcPropertyListValue list:
            {
                if (list.Values.Count == 0 && ifc2x3) return null;
                var (literals, unit) = WriteValueSlot(w, list.Values, hasUnitAttribute: true, projectOtherUnitTypes, emptyUnit: list.DeclaredUnit);
                return w.Add("IFCPROPERTYLISTVALUE", $"{head},{(literals.Count == 0 ? "$" : StepWriter.List(literals))},{unit}");
            }
            case IfcPropertyBoundedValue bounded:
            {
                if (ifc2x3 && bounded.UpperBound is null && bounded.LowerBound is null) return null;
                IfcValue?[] slots = ifc2x3 ? [bounded.UpperBound, bounded.LowerBound] : [bounded.UpperBound, bounded.LowerBound, bounded.SetPoint];
                var present = slots.OfType<IfcValue>().ToList();
                var (literals, unit) = WriteValueSlot(w, present, hasUnitAttribute: true, projectOtherUnitTypes,
                    emptyUnit: bounded.DeclaredUnit);
                if (bounded.UpperBound is { } upper && bounded.LowerBound is { } lower
                    && WrittenPropertyUnitFactor(PropertyUnitType(LiteralType(literals[0]))) is { } targetFactor
                    && (upper.ImportedUnitFactor != targetFactor || lower.ImportedUnitFactor != targetFactor)
                    && TypedValueKey(literals[0]) == TypedValueKey(literals[1]))
                {
                    var units = new Dictionary<ImportedPropertyUnit, string>();
                    if (InputValueKey(upper, units) != InputValueKey(lower, units))
                        throw new InvalidOperationException($"Cannot write bounded property '{property.Name}': distinct bounds would become equal in the written project unit.");
                }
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
                if (count == 0 && ifc2x3) return null;
                var definingValues = table.DefiningValues.Take(count).ToList();
                var (defining, definingUnit) = WriteValueSlot(w, definingValues, hasUnitAttribute: true, projectOtherUnitTypes,
                    emptyUnit: table.DeclaredDefiningUnit);
                var (defined, definedUnit) = WriteValueSlot(w, table.DefinedValues.Take(count).ToList(), hasUnitAttribute: true, projectOtherUnitTypes,
                    emptyUnit: table.DeclaredDefinedUnit);
                var firstIndices = UniqueWrittenValues(definingValues, defining, $"defining column of table property '{property.Name}'");
                var pairs = Enumerable.Range(0, count).Where(i => firstIndices[i] == i).ToList();
                string definingList = pairs.Count == 0 ? "$" : StepWriter.List(pairs.Select(i => defining[i]));
                string definedList = pairs.Count == 0 ? "$" : StepWriter.List(pairs.Select(i => defined[i]));
                string interpolation = ifc2x3 ? ""
                    : table.CurveInterpolation?.ToUpperInvariant() is { } name && Array.IndexOf(CurveInterpolations, name) >= 0 ? $",.{name}." : ",$";
                return w.Add("IFCPROPERTYTABLEVALUE",
                    $"{head},{definingList},{definedList},{StepWriter.Str(table.Expression)},{definingUnit},{definedUnit}{interpolation}");
            }
            case IfcComplexProperty complex:
            {
                openComplexProperties.Add(complex);
                height = 1;
                var ids = new List<int>();
                var members = new Dictionary<string, IfcProperty>(StringComparer.Ordinal);
                foreach (var nested in complex.Properties)
                {
                    members.TryGetValue(nested.Name, out var prior);
                    if (ReferenceEquals(prior, nested)) continue;
                    if (WriteProperty(w, nested, openComplexProperties, projectOtherUnitTypes, depth + 1, out int nestedHeight) is not int id)
                        continue;
                    if (prior is not null)
                        throw new InvalidOperationException($"Cannot write complex property '{complex.Name}': its children contain the duplicate name '{nested.Name}' (IfcComplexProperty.WR22).");
                    members.Add(nested.Name, nested);
                    ids.Add(id);
                    height = Math.Max(height, 1 + nestedHeight);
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
