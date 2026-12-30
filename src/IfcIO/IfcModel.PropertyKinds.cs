using System.Globalization;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;
using IfcIO.Validation.Ids;

namespace IfcIO;

// The first unscanned suffix and the earliest occurrence of each definition before it.
internal sealed class EnumerationSuffixSearch(long next)
{
    internal long Next = next;
    internal Dictionary<string, (string Name, int Id)> Definitions { get; } = new(StringComparer.Ordinal);
}

// What a writer works out about an enumeration the first time a property refers to it, so that each further
// reference only processes its own selections
internal sealed class PreparedEnumeration
{
    // The first value with each type, value and unit, and the units described while making those keys
    internal Dictionary<(string Type, string Value, string? Unit), int> Members { get; } = [];
    internal Dictionary<ImportedPropertyUnit, string> Units { get; } = [];

    // The enumeration's entity and the literal of each of its values, once written
    internal (int Id, List<string> Literals)? Written { get; set; }
}

// Reading and writing the kinds of IFCPROPERTY other than a reference value. The values of one attribute (a list, the
// bounds of a range, one table column, the values of an enumeration) share one Unit attribute and, by the schema's rules,
// one value type, so they are written together. Compatible imported values keep their type and unit.
public sealed partial class IfcModel
{
    // Count complex properties (not leaves) along a path, on both read and write.
    private const int MaxComplexPropertyDepth = 32;
    private const int MaxRepeatedIfc2x3ComplexChildVisits = 16_384;

    private static readonly string[] CurveInterpolations = ["LINEAR", "LOG_LINEAR", "LOG_LOG", "NOTDEFINED"];

    // The interpolation as it is written to an IFC4 table, or null when it has none
    internal static string? EffectiveCurveInterpolation(string? interpolation) =>
        interpolation?.ToUpperInvariant() is { } name && Array.IndexOf(CurveInterpolations, name) >= 0 ? name : null;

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
    private string? WriteImportedValue(StepWriter w, IfcValue value, Dictionary<string, (string Type, string Arguments)> writtenOtherUnits, bool allowEdit)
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
            && writtenOtherUnits.ContainsKey(unitKind)) return null;

        if (value.ImportedUnit is not null || WrittenPropertyUnitFactor(PropertyUnitType(nominalType)) is not { } targetFactor) return literal;
        if (value.ImportedUnitFactor is not { } sourceFactor) return null;
        var token = literal.AsSpan(literalStart..^1);
        if (sourceFactor == targetFactor) return TryReadPropertyReal(token, out _) ? literal : null;

        // The property is written without a unit override. Convert its magnitude to the written project unit.
        if (PropertyDecimal.Parse(token) is not { } nominal || nominal.Multiply(sourceFactor).DivideAndRound(targetFactor) is not double converted)
            return null;
        return $"{nominalType}({ConvertedReal(converted)})";
    }

    // A shortest round-trip spelling (e.g. 5.E-324) can be materially different as a STEP decimal.
    private static string ConvertedReal(double value) =>
        double.IsSubnormal(value) ? StepReal(value.ToString("G17", CultureInfo.InvariantCulture)) : StepWriter.RealRoundTrip(value);

    // A length, area, volume or plane angle in a derived or offset unit keeps that unit as an override, which a
    // selection without an enumeration reference has no place for. It is written in the project unit instead,
    // converted as IDS compares it. False when the value holds no such unit; the literal is null when the unit has no
    // conversion or the converted number does not fit the type.
    private bool TryWriteInProjectUnit(IfcValue value, out string? literal)
    {
        literal = null;
        if (value.ImportedUnit is not { } unit || value.ImportedNominalType is not { } nominalType
            || WrittenPropertyUnitFactor(PropertyUnitType(nominalType)) is not { } targetFactor
            || ImportedLiteral(value, nominalType, allowEdit: true) is not { } source) return false;
        if (IdsSiValues.ConvertToUnit(unit, value.ImportedSchema, source, targetFactor) is double converted)
            literal = ReadImportedPropertyLiteral(ConvertedReal(converted) + ")", nominalType, value.Value, Schema,
                Iso8859Revision.Current);
        return true;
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

    internal static bool SameStructuredValue(IfcValue? before, IfcValue? after, Dictionary<ImportedPropertyUnit, string> units)
    {
        if (ReferenceEquals(before, after)) return true;
        if (before is null || after is null) return false;
        var left = InputValueKey(before, units);
        var right = InputValueKey(after, units);
        return left == right && (left is not null ||
            (before.Value == after.Value && before.Type.Equals(after.Type, StringComparison.OrdinalIgnoreCase)));
    }

    // Values from different properties or files can carry separate declarations of one unit
    private static bool IsSameUnit(ImportedPropertyUnit? first, ImportedPropertyUnit? second) =>
        ReferenceEquals(first, second) || (first is not null && second is not null && DescribeUnit(first) == DescribeUnit(second));

    private static string ExactNumberKey(PropertyDecimal number) =>
        string.Create(CultureInfo.InvariantCulture, $"{number.Significand}E{number.Exponent}");

    private static bool HasImportedUnit(IfcValue value) => value.ImportedNominalType is not null
        && (value.ImportedUnit is not null || value.ImportedUnitFactor.HasValue);

    private static PreparedEnumeration PrepareEnumeration(StepWriter w, IfcPropertyEnumeration enumeration)
    {
        if (w.PreparedEnumerations.TryGetValue(enumeration, out var prepared)) return prepared;
        w.PreparedEnumerations.Add(enumeration, prepared = IndexEnumeration(enumeration.Values));
        return prepared;
    }

    internal static PreparedEnumeration IndexEnumeration(List<IfcValue> members)
    {
        var prepared = new PreparedEnumeration();
        for (int i = 0; i < members.Count; i++)
            if (InputValueKey(members[i], prepared.Units) is { } key) prepared.Members.TryAdd(key, i);
        return prepared;
    }

    internal static List<int>? MatchEnumerationValues(List<IfcValue> selections, PreparedEnumeration enumeration)
    {
        var units = enumeration.Units;
        var indices = enumeration.Members;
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

        internal bool TryAdd(string type, ImportedPropertyUnit? unit)
        {
            if (Type is not null) return type == Type && IsSameUnit(unit, Unit);
            Type = type;
            Unit = unit;
            return true;
        }
    }

    // Imported values keep their type when all of them have compatible literals and share one unit.
    // Otherwise use authored types, falling back to text for mixed slots.
    private (List<string> Literals, string Unit) WriteValueSlot(StepWriter w, List<IfcValue> values,
        Dictionary<string, (string Type, string Arguments)> writtenOtherUnits, bool allowEdit = true, ImportedPropertyUnit? emptyUnit = null)
    {
        var literals = new List<string>(values.Count);
        var slot = new PropertyValueSlot();
        foreach (var value in values)
        {
            string? kept = WriteImportedValue(w, value, writtenOtherUnits, allowEdit);
            string literal = kept ?? WriteValueByType(value);
            if (!slot.TryAdd(LiteralType(literal), kept is null ? null : value.ImportedUnit)) break;
            literals.Add(literal);
        }
        var unit = values.Count == 0 ? emptyUnit : slot.Unit;
        return literals.Count == values.Count ? (literals, unit is null ? "$" : WriteImportedPropertyUnit(w, unit, Schema))
            : (values.Select(TextPropertyLiteral).ToList(), "$");
    }

    internal static string TextPropertyLiteral(IfcValue value) => $"IFCTEXT({StepWriter.Str(value.Value)})";

    // The enumeration's entity and the literal written for each of its values, or null when it has no values. A value
    // that repeats an earlier one is written once; an enumeration whose name another one with other values already took
    // in this file is written under that name with " (2)", " (3)" and so on after it, as its name is unique in a file
    private (int Id, List<string> Literals)? WriteEnumeration(StepWriter w, IfcPropertyEnumeration enumeration,
        PreparedEnumeration prepared, Dictionary<string, (string Type, string Arguments)> writtenOtherUnits)
    {
        if (prepared.Written is not null || enumeration.Values.Count == 0) return prepared.Written;
        var (literals, unit) = WriteValueSlot(w, enumeration.Values, writtenOtherUnits);
        var firstIndices = UniqueWrittenValues(enumeration.Values, literals, $"enumeration '{enumeration.Name}'");
        var uniqueLiterals = new List<string>(literals.Count);
        for (int i = 0; i < literals.Count; i++)
        {
            if (firstIndices[i] == i) uniqueLiterals.Add(literals[i]);
            else literals[i] = literals[firstIndices[i]];
        }

        string attributes = $"{StepWriter.List(uniqueLiterals)},{unit}";
        string baseName = Schema == IfcSchema.Ifc4 ? LabelPrefix(enumeration.Name, EnumerationLabelLimit) : enumeration.Name;
        var (name, id) = AssignEnumerationName(w, baseName, attributes);
        if (baseName != enumeration.Name)
            w.SaveWarnings?.Add($"Property enumeration '{enumeration.Name}': renamed to '{name}' to fit the IFC4 label limit.");
        WarnOfEnumerationTextFallback(w, id, name, enumeration.Values, literals);
        prepared.Written = (id, literals);
        return prepared.Written;
    }

    private const int EnumerationLabelLimit = 255;

    private static (string Name, int Id) AssignEnumerationName(StepWriter w, string baseName, string attributes)
    {
        if (!w.WrittenEnumerations.TryGetValue(baseName, out var existing)) return (baseName, Add(baseName));
        if (existing.Attributes == attributes) return (baseName, existing.Id);

        // Crossing a power of ten shortens the stem. Within a digit band, equal stems have identical
        // candidate names, so they share a cursor and the first matching definition in the scanned prefix.
        long start = 2, end = 10;
        for (int digits = 1; ; digits++, start = end, end *= 10)
        {
            string stem = LabelPrefix(baseName, EnumerationLabelLimit - digits - 3);
            var key = (stem, digits);
            if (!w.EnumerationSuffixes.TryGetValue(key, out var search))
                w.EnumerationSuffixes.Add(key, search = new EnumerationSuffixSearch(start));
            if (search.Definitions.TryGetValue(attributes, out var match)) return match;

            while (search.Next < end)
            {
                long suffix = search.Next++;
                string name = FormattableString.Invariant($"{stem} ({suffix})");
                if (!w.WrittenEnumerations.TryGetValue(name, out existing))
                {
                    var added = (name, Add(name));
                    search.Definitions.Add(attributes, added);
                    return added;
                }
                search.Definitions.TryAdd(existing.Attributes, (name, existing.Id));
                if (existing.Attributes == attributes) return (name, existing.Id);
            }
        }

        int Add(string name)
        {
            int id = w.Add("IFCPROPERTYENUMERATION", $"{StepWriter.Str(name)},{attributes}");
            w.WrittenEnumerations.Add(name, (attributes, id));
            return id;
        }
    }

    private static string LabelPrefix(string name, int room)
    {
        if (name.Length <= room) return name;
        int length = 0;
        foreach (var rune in name.EnumerateRunes())
        {
            if (room-- == 0) break;
            length += rune.Utf16SequenceLength;
        }
        return name[..length];
    }

    // One warning per written enumeration whose imported measures or unit-bearing values fall back to text.
    private static void WarnOfEnumerationTextFallback(StepWriter w, int id, string name, List<IfcValue> values, List<string> literals)
    {
        if (w.SaveWarnings is not { } warnings) return;
        var types = new SortedSet<string>(StringComparer.Ordinal);
        bool hadUnit = false;
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i].ImportedNominalType is not { } type || LiteralType(literals[i]) != "IFCTEXT") continue;
            bool hasUnit = HasImportedUnit(values[i]);
            if (!hasUnit && !type.EndsWith("MEASURE", StringComparison.Ordinal)) continue;
            types.Add(type);
            hadUnit |= hasUnit;
        }
        if (types.Count > 0 && w.WarnedEnumerations.Add(id))
            warnings.Add($"Property enumeration '{name}': wrote its values as IFCTEXT instead of {string.Join(", ", types)}{(hadUnit ? ", without their unit" : "")}.");
    }

    // Writes a property and returns its entity, or null when this schema cannot hold it: IFC2X3 has no empty list,
    // enumerated value or table and no range without a bound, and a complex property needs at least one property
    private int? WriteProperty(StepWriter w, IfcProperty property, HashSet<IfcComplexProperty> openComplexProperties,
        Dictionary<string, (string Type, string Arguments)> writtenOtherUnits)
    {
        // Bound expansion within one complex root, not reuse across independent writes.
        if (Schema == IfcSchema.Ifc2x3 && property is IfcComplexProperty)
        {
            w.VisitedIfc2x3ComplexChildren?.Clear();
            w.RepeatedIfc2x3ComplexChildVisits = 0;
        }
        return WriteProperty(w, property, openComplexProperties, writtenOtherUnits, 0, out _);
    }

    private int? WriteProperty(StepWriter w, IfcProperty property, HashSet<IfcComplexProperty> openComplexProperties,
        Dictionary<string, (string Type, string Arguments)> writtenOtherUnits, int depth, out int height)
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
        // Charge before writing a repeated child, even if it turns out to have no writable record.
        // Unique children and flat sets do not consume this expansion budget.
        if (!reuse && depth > 0
            && !(w.VisitedIfc2x3ComplexChildren ??= new(ReferenceEqualityComparer.Instance)).Add(property)
            && ++w.RepeatedIfc2x3ComplexChildVisits > MaxRepeatedIfc2x3ComplexChildVisits)
            throw new InvalidOperationException($"Cannot write property '{property.Name}': IFC2X3 complex property expansion exceeds {MaxRepeatedIfc2x3ComplexChildVisits} repeated child visits.");
        if (property is IfcComplexProperty) CheckDepth(depth + 1);
        int? id = WritePropertyRecord(w, property, openComplexProperties, writtenOtherUnits, depth, out height);
        if (reuse && id is int written) w.WrittenProperties.Add(property, (written, height));
        return id;

        void CheckDepth(int total)
        {
            if (total > MaxComplexPropertyDepth)
                throw new InvalidOperationException($"Cannot write property '{property.Name}': complex property depth exceeds {MaxComplexPropertyDepth}.");
        }
    }

    private int? WritePropertyRecord(StepWriter w, IfcProperty property, HashSet<IfcComplexProperty> openComplexProperties,
        Dictionary<string, (string Type, string Arguments)> writtenOtherUnits, int depth, out int height)
    {
        height = 0;
        string head = $"{StepWriter.Str(property.Name)},{StepWriter.Str(property.Description)}";
        bool ifc2x3 = Schema == IfcSchema.Ifc2x3;
        switch (property)
        {
            case IfcPropertySingleValue single:
            {
                var (literals, unit) = WriteValueSlot(w, [single.Nominal], writtenOtherUnits, allowEdit: false);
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
                    var prepared = PrepareEnumeration(w, enumeration);
                    if (MatchEnumerationValues(enumerated.Values, prepared) is { } indexes
                        && WriteEnumeration(w, enumeration, prepared, writtenOtherUnits) is var (enumerationId, enumerationLiterals))
                    {
                        literals = indexes.ConvertAll(i => enumerationLiterals[i]);
                        reference = StepWriter.Ref(enumerationId);
                    }
                }
                if (literals is null && enumerated.Enumeration is not null && enumerated.Values.Exists(HasImportedUnit))
                    throw new InvalidOperationException($"Cannot write enumerated property '{property.Name}': its selection does not match the enumeration in type, unit and magnitude.");
                if (literals is null)
                {
                    // Only a referenced IfcPropertyEnumeration requires a common literal type.
                    literals = new List<string>(enumerated.Values.Count);
                    foreach (var selection in enumerated.Values)
                    {
                        if (TryWriteInProjectUnit(selection, out string? converted))
                        {
                            if (converted is null)
                                w.SaveWarnings?.Add($"Enumerated property '{enumerated.Name}': wrote a selection as IFCTEXT, without its unit, which cannot be converted to the project unit.");
                            literals.Add(converted ?? TextPropertyLiteral(selection));
                            continue;
                        }
                        string? literal = WriteImportedValue(w, selection, writtenOtherUnits, allowEdit: true);
                        if (HasImportedUnit(selection) && (literal is null ||
                            (selection.ImportedUnit is { } unit && !IsWrittenProjectUnit(selection, unit, writtenOtherUnits))))
                            throw new InvalidOperationException($"Cannot write enumerated property '{property.Name}': without an enumeration reference, its selection's unit and type cannot be preserved in the written project units.");
                        literals.Add(literal ?? WriteValueByType(selection));
                    }
                }
                string values = literals.Count == 0 ? "$" : StepWriter.List(literals);
                return w.Add("IFCPROPERTYENUMERATEDVALUE", $"{head},{values},{reference}");
            }
            case IfcPropertyListValue list:
            {
                if (list.Values.Count == 0 && ifc2x3) return null;
                var (literals, unit) = WriteValueSlot(w, list.Values, writtenOtherUnits, emptyUnit: list.DeclaredUnit);
                return w.Add("IFCPROPERTYLISTVALUE", $"{head},{(literals.Count == 0 ? "$" : StepWriter.List(literals))},{unit}");
            }
            case IfcPropertyBoundedValue bounded:
            {
                if (ifc2x3 && bounded.SetPoint is not null)
                    w.SaveWarnings?.Add($"Bounded property '{property.Name}': omitted SetPointValue, which IFC2X3 cannot represent.");
                if (ifc2x3 && bounded.UpperBound is null && bounded.LowerBound is null) return null;
                IfcValue?[] slots = ifc2x3 ? [bounded.UpperBound, bounded.LowerBound] : [bounded.UpperBound, bounded.LowerBound, bounded.SetPoint];
                var present = slots.OfType<IfcValue>().ToList();
                var (literals, unit) = WriteValueSlot(w, present, writtenOtherUnits,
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
                if (ifc2x3 && table.CurveInterpolation is not null)
                    w.SaveWarnings?.Add($"Table property '{property.Name}': omitted CurveInterpolation, which IFC2X3 cannot represent.");
                // Pairs up to the shorter list; a pair whose defining value repeats an earlier one is left out, as the
                // defining values are unique
                int count = Math.Min(table.DefiningValues.Count, table.DefinedValues.Count);
                if (count == 0 && ifc2x3) return null;
                var definingValues = table.DefiningValues.Take(count).ToList();
                var (defining, definingUnit) = WriteValueSlot(w, definingValues, writtenOtherUnits,
                    emptyUnit: table.DeclaredDefiningUnit);
                var (defined, definedUnit) = WriteValueSlot(w, table.DefinedValues.Take(count).ToList(), writtenOtherUnits,
                    emptyUnit: table.DeclaredDefinedUnit);
                var firstIndices = UniqueWrittenValues(definingValues, defining, $"defining column of table property '{property.Name}'");
                var pairs = Enumerable.Range(0, count).Where(i => firstIndices[i] == i).ToList();
                string definingList = pairs.Count == 0 ? "$" : StepWriter.List(pairs.Select(i => defining[i]));
                string definedList = pairs.Count == 0 ? "$" : StepWriter.List(pairs.Select(i => defined[i]));
                string interpolation = ifc2x3 ? ""
                    : EffectiveCurveInterpolation(table.CurveInterpolation) is { } name ? $",.{name}." : ",$";
                return w.Add("IFCPROPERTYTABLEVALUE",
                    $"{head},{definingList},{definedList},{StepWriter.Str(table.Expression)},{definingUnit},{definedUnit}{interpolation}");
            }
            case IfcComplexProperty complex:
            {
                openComplexProperties.Add(complex);
                height = 1;
                var ids = new List<int>();
                var members = new HashSet<IfcProperty>(ReferenceEqualityComparer.Instance);
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var nested in complex.Properties)
                {
                    if (!members.Add(nested)) continue;
                    if (WriteProperty(w, nested, openComplexProperties, writtenOtherUnits, depth + 1, out int nestedHeight) is not int id)
                        continue;
                    if (!names.Add(nested.Name))
                        _saveWarnings.Add($"Complex property '{complex.Name}' keeps distinct children named '{nested.Name}' (IfcComplexProperty.WR22).");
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

    private bool IsWrittenProjectUnit(IfcValue value, ImportedPropertyUnit unit,
        Dictionary<string, (string Type, string Arguments)> writtenOtherUnits) =>
        OtherMeasureUnitType(value.ImportedNominalType, Schema) is { } kind
        && writtenOtherUnits.TryGetValue(kind, out var written)
        && IsEquivalentWrittenUnit(unit, written.Type, written.Arguments);

    // A copied unit has the meaning of the written unit when it is the same record, or when a chain of
    // conversion-based units scales to exactly one of the written SI unit.
    private bool IsEquivalentWrittenUnit(ImportedPropertyUnit unit, string writtenType, string writtenArguments)
    {
        var records = unit.Records;
        if (writtenType != "IFCSIUNIT")
            return records.Count == 1 && records[0].Type == writtenType
                && PropertyUnitArguments(records[0], [], Schema) == writtenArguments;

        var scale = new PropertyDecimal(1, 0);
        int index = records.Count - 1;
        for (int steps = 0; index >= 0 && index < records.Count && steps < records.Count; steps++)
        {
            var record = records[index];
            if (record.Type == "IFCSIUNIT")
                return scale == new PropertyDecimal(1, 0)
                    && PropertyUnitArguments(record, [], Schema) == writtenArguments;
            if (record.Type != "IFCCONVERSIONBASEDUNIT"
                || record.Arguments is not [_, ImportedUnitToken _, _, ImportedUnitReference factorRef]
                || factorRef.Index < 0 || factorRef.Index >= records.Count
                || records[factorRef.Index] is not { Type: "IFCMEASUREWITHUNIT", Arguments: [ImportedUnitToken factorToken, ImportedUnitReference unitRef] }
                || unitRef.Index < 0 || unitRef.Index >= records.Count) return false;
            string token = factorToken.Token;
            int open = token.IndexOf('(');
            if (open <= 0 || token[^1] != ')') return false;
            var literal = StepWriter.TrimSeparators(token.AsSpan(open + 1, token.Length - open - 2));
            if (literal.IsEmpty || PropertyDecimal.Parse(literal) is not { } factor || factor.Significand.Sign <= 0) return false;
            scale = scale.Multiply(factor);
            index = unitRef.Index;
        }
        return false;
    }
}
