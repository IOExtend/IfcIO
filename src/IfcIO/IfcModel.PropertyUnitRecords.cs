using IfcIO.Core;
using IfcIO.Schema;

namespace IfcIO;

// A unit that a property measure was read with, copied from the source file. Measures other than length, area,
// volume and plane angle use this copy as an explicit override rather than relying on the written project defaults.
internal sealed class ImportedPropertyUnit
{
    // The copied records in dependency order: a record refers only to records before it. The last one is the unit.
    internal required IReadOnlyList<ImportedUnitRecord> Records { get; init; }
}

// One copied record. An argument is a STEP token, a reference to the record at an index of the copy,
// or a list of such references.
internal sealed record ImportedUnitRecord(string Type, IReadOnlyList<ImportedUnitArgument> Arguments);

internal abstract record ImportedUnitArgument;

internal sealed record ImportedUnitToken(string Token) : ImportedUnitArgument;

internal sealed record ImportedUnitReference(int Index) : ImportedUnitArgument;

internal sealed record ImportedUnitReferences(IReadOnlyList<int> Indices) : ImportedUnitArgument;

public sealed partial class IfcModel
{
    // Marks the measure that takes an IfcMonetaryUnit, which has no UnitType attribute.
    private const string MonetaryUnitType = "MONETARY";

    // Members of IfcMeasureValue and IfcDerivedMeasureValue that IfcIO keeps with a unit of their own type, and that
    // type as IfcUnitEnum or IfcDerivedUnitEnum spells it. Length, area, volume and plane angle measures are converted
    // to the written project units instead. Measures without a unit, lists (IfcCompoundPlaneAngleMeasure), IfcPHMeasure,
    // whose range check needs exact decimals, and IfcContextDependentMeasure, which has no unit type, are left out.
    private static string? OtherMeasureUnitType(string? nominalType, IfcSchema schema) => nominalType switch
    {
        "IFCABSORBEDDOSEMEASURE" => ".ABSORBEDDOSEUNIT.",
        "IFCACCELERATIONMEASURE" => ".ACCELERATIONUNIT.",
        "IFCAMOUNTOFSUBSTANCEMEASURE" => ".AMOUNTOFSUBSTANCEUNIT.",
        "IFCANGULARVELOCITYMEASURE" => ".ANGULARVELOCITYUNIT.",
        "IFCAREADENSITYMEASURE" when schema != IfcSchema.Ifc2x3 => ".AREADENSITYUNIT.",
        "IFCCURVATUREMEASURE" => ".CURVATUREUNIT.",
        "IFCDOSEEQUIVALENTMEASURE" => ".DOSEEQUIVALENTUNIT.",
        "IFCDYNAMICVISCOSITYMEASURE" => ".DYNAMICVISCOSITYUNIT.",
        "IFCELECTRICCAPACITANCEMEASURE" => ".ELECTRICCAPACITANCEUNIT.",
        "IFCELECTRICCHARGEMEASURE" => ".ELECTRICCHARGEUNIT.",
        "IFCELECTRICCONDUCTANCEMEASURE" => ".ELECTRICCONDUCTANCEUNIT.",
        "IFCELECTRICCURRENTMEASURE" => ".ELECTRICCURRENTUNIT.",
        "IFCELECTRICRESISTANCEMEASURE" => ".ELECTRICRESISTANCEUNIT.",
        "IFCELECTRICVOLTAGEMEASURE" => ".ELECTRICVOLTAGEUNIT.",
        "IFCENERGYMEASURE" => ".ENERGYUNIT.",
        "IFCFORCEMEASURE" => ".FORCEUNIT.",
        "IFCFREQUENCYMEASURE" => ".FREQUENCYUNIT.",
        "IFCHEATFLUXDENSITYMEASURE" => ".HEATFLUXDENSITYUNIT.",
        "IFCHEATINGVALUEMEASURE" => ".HEATINGVALUEUNIT.",
        "IFCILLUMINANCEMEASURE" => ".ILLUMINANCEUNIT.",
        "IFCINDUCTANCEMEASURE" => ".INDUCTANCEUNIT.",
        "IFCINTEGERCOUNTRATEMEASURE" => ".INTEGERCOUNTRATEUNIT.",
        "IFCIONCONCENTRATIONMEASURE" => ".IONCONCENTRATIONUNIT.",
        "IFCISOTHERMALMOISTURECAPACITYMEASURE" => ".ISOTHERMALMOISTURECAPACITYUNIT.",
        "IFCKINEMATICVISCOSITYMEASURE" => ".KINEMATICVISCOSITYUNIT.",
        "IFCLINEARFORCEMEASURE" => ".LINEARFORCEUNIT.",
        "IFCLINEARMOMENTMEASURE" => ".LINEARMOMENTUNIT.",
        "IFCLINEARSTIFFNESSMEASURE" => ".LINEARSTIFFNESSUNIT.",
        "IFCLINEARVELOCITYMEASURE" => ".LINEARVELOCITYUNIT.",
        "IFCLUMINOUSFLUXMEASURE" => ".LUMINOUSFLUXUNIT.",
        "IFCLUMINOUSINTENSITYDISTRIBUTIONMEASURE" => ".LUMINOUSINTENSITYDISTRIBUTIONUNIT.",
        "IFCLUMINOUSINTENSITYMEASURE" => ".LUMINOUSINTENSITYUNIT.",
        "IFCMAGNETICFLUXDENSITYMEASURE" => ".MAGNETICFLUXDENSITYUNIT.",
        "IFCMAGNETICFLUXMEASURE" => ".MAGNETICFLUXUNIT.",
        "IFCMASSDENSITYMEASURE" => ".MASSDENSITYUNIT.",
        "IFCMASSFLOWRATEMEASURE" => ".MASSFLOWRATEUNIT.",
        "IFCMASSMEASURE" => ".MASSUNIT.",
        "IFCMASSPERLENGTHMEASURE" => ".MASSPERLENGTHUNIT.",
        "IFCMODULUSOFELASTICITYMEASURE" => ".MODULUSOFELASTICITYUNIT.",
        "IFCMODULUSOFLINEARSUBGRADEREACTIONMEASURE" => ".MODULUSOFLINEARSUBGRADEREACTIONUNIT.",
        "IFCMODULUSOFROTATIONALSUBGRADEREACTIONMEASURE" => ".MODULUSOFROTATIONALSUBGRADEREACTIONUNIT.",
        "IFCMODULUSOFSUBGRADEREACTIONMEASURE" => ".MODULUSOFSUBGRADEREACTIONUNIT.",
        "IFCMOISTUREDIFFUSIVITYMEASURE" => ".MOISTUREDIFFUSIVITYUNIT.",
        "IFCMOLECULARWEIGHTMEASURE" => ".MOLECULARWEIGHTUNIT.",
        "IFCMOMENTOFINERTIAMEASURE" => ".MOMENTOFINERTIAUNIT.",
        "IFCMONETARYMEASURE" => MonetaryUnitType,
        "IFCPLANARFORCEMEASURE" => ".PLANARFORCEUNIT.",
        "IFCPOWERMEASURE" => ".POWERUNIT.",
        "IFCPRESSUREMEASURE" => ".PRESSUREUNIT.",
        "IFCRADIOACTIVITYMEASURE" => ".RADIOACTIVITYUNIT.",
        "IFCROTATIONALFREQUENCYMEASURE" => ".ROTATIONALFREQUENCYUNIT.",
        "IFCROTATIONALMASSMEASURE" => ".ROTATIONALMASSUNIT.",
        "IFCROTATIONALSTIFFNESSMEASURE" => ".ROTATIONALSTIFFNESSUNIT.",
        "IFCSECTIONALAREAINTEGRALMEASURE" => ".SECTIONAREAINTEGRALUNIT.",
        "IFCSECTIONMODULUSMEASURE" => ".SECTIONMODULUSUNIT.",
        "IFCSHEARMODULUSMEASURE" => ".SHEARMODULUSUNIT.",
        "IFCSOLIDANGLEMEASURE" => ".SOLIDANGLEUNIT.",
        "IFCSOUNDPOWERLEVELMEASURE" when schema != IfcSchema.Ifc2x3 => ".SOUNDPOWERLEVELUNIT.",
        "IFCSOUNDPOWERMEASURE" => ".SOUNDPOWERUNIT.",
        "IFCSOUNDPRESSURELEVELMEASURE" when schema != IfcSchema.Ifc2x3 => ".SOUNDPRESSURELEVELUNIT.",
        "IFCSOUNDPRESSUREMEASURE" => ".SOUNDPRESSUREUNIT.",
        "IFCSPECIFICHEATCAPACITYMEASURE" => ".SPECIFICHEATCAPACITYUNIT.",
        "IFCTEMPERATUREGRADIENTMEASURE" => ".TEMPERATUREGRADIENTUNIT.",
        "IFCTEMPERATURERATEOFCHANGEMEASURE" when schema != IfcSchema.Ifc2x3 => ".TEMPERATURERATEOFCHANGEUNIT.",
        "IFCTHERMALADMITTANCEMEASURE" => ".THERMALADMITTANCEUNIT.",
        "IFCTHERMALCONDUCTIVITYMEASURE" => ".THERMALCONDUCTANCEUNIT.",
        "IFCTHERMALEXPANSIONCOEFFICIENTMEASURE" => ".THERMALEXPANSIONCOEFFICIENTUNIT.",
        "IFCTHERMALRESISTANCEMEASURE" => ".THERMALRESISTANCEUNIT.",
        "IFCTHERMALTRANSMITTANCEMEASURE" => ".THERMALTRANSMITTANCEUNIT.",
        "IFCTHERMODYNAMICTEMPERATUREMEASURE" => ".THERMODYNAMICTEMPERATUREUNIT.",
        "IFCTIMEMEASURE" => ".TIMEUNIT.",
        "IFCTORQUEMEASURE" => ".TORQUEUNIT.",
        "IFCVAPORPERMEABILITYMEASURE" => ".VAPORPERMEABILITYUNIT.",
        "IFCVOLUMETRICFLOWRATEMEASURE" => ".VOLUMETRICFLOWRATEUNIT.",
        "IFCWARPINGCONSTANTMEASURE" => ".WARPINGCONSTANTUNIT.",
        "IFCWARPINGMOMENTMEASURE" => ".WARPINGMOMENTUNIT.",
        _ => null,
    };

    // The value of such a measure: IfcIntegerCountRateMeasure is an INTEGER, IfcHeatingValueMeasure a REAL above 0
    // (its WR1), every other one a REAL.
    private static bool IsOtherMeasure(ReadOnlySpan<char> literal, string type) => type switch
    {
        "IFCINTEGERCOUNTRATEMEASURE" => IsPropertyInteger(literal),
        "IFCHEATINGVALUEMEASURE" => TryReadPropertyReal(literal, out double value) && value > 0,
        _ => TryReadPropertyReal(literal, out _),
    };

    // A reference on the way to a copied unit is '#' and digits. Integer parsing alone also takes a sign, and the
    // copy would turn a reference that names nothing into a valid one.
    private static int? ParseCopiedUnitRef(ReadOnlySpan<char> token) =>
        token is ['#', .. var digits] && !digits.ContainsAnyExceptInRange('0', '9') ? StepEntity.ParseRef(token) : null;

    // The project's default unit for a retained measure. Found is false when the unit
    // assignment cannot be read, declares the type twice, or its unit cannot be copied: the measure is then written as
    // text. Found is true with no unit when the project declares none of that type: the measure is written without a
    // unit if the output also has no default of that type.
    // readUnit copies a unit by its record, so that a project default and an explicit reference to the same record share one copy.
    private static (bool Found, ImportedPropertyUnit? Unit) ReadProjectOtherUnit(StepFile step, StepEntity? assignment, string unitType, IfcSchema schema,
        Func<int, ImportedPropertyUnit?> readUnit)
    {
        if (assignment is not { Type: "IFCUNITASSIGNMENT" } || ReadUnitRecord(assignment) is not { Arguments: [var list] }
            || !TryReadUnitReferences(list, out var ids, digitsOnly: true) || ids.Count == 0 || ids.Distinct().Count() != ids.Count)
            return (false, null);
        int? match = null;
        foreach (int id in ids)
        {
            if (ReadUnitRecord(step.Find(id)) is not { } record || ReadUnitKind(record, schema) is not { } kind) return (false, null);
            if (kind != unitType) continue;
            if (match is not null) return (false, null);
            match = id;
        }
        if (match is null) return (true, null);
        return readUnit(match.Value) is { } unit ? (true, unit) : (false, null);
    }

    // The type of an IfcUnit: an IfcMonetaryUnit has none, every other member of the select has its UnitType second.
    private static string? ReadUnitKind(StepEntity unit, IfcSchema schema)
    {
        if (!IsIfcUnitMember(unit, schema)) return null;
        if (unit.Type == "IFCMONETARYUNIT") return MonetaryUnitType;
        string? kind = unit.GetRaw(1);
        if (kind is null) return null;
        bool declared = kind == ".USERDEFINED." || (unit.Type == "IFCDERIVEDUNIT"
            ? DerivedMeasureDimensions(kind, schema) : NamedUnitDimensions(kind, schema)) is not null;
        return declared ? kind : null;
    }

    // A copy of the unit at id and every record it refers to, or null when one of them is not a well-formed unit record
    private static ImportedPropertyUnit? ReadImportedPropertyUnit(StepFile step, int? id, string? unitType, IfcSchema schema) =>
        ReadImportedPropertyUnit(step.Find, id, unitType, schema);

    private static ImportedPropertyUnit? ReadImportedPropertyUnit(Func<int?, StepEntity?> find, int? id, string? unitType, IfcSchema schema)
    {
        if (ReadUnitRecord(find(id)) is not { } unit || ReadUnitKind(unit, schema) is not { } kind) return null;
        // Only an IfcMonetaryUnit can be the unit of a monetary measure; a user-defined physical unit is not a currency.
        if (unitType == MonetaryUnitType && kind != MonetaryUnitType) return null;
        var copy = new PropertyUnitCopy(find, schema);
        if (copy.Copy(id, UnitRole.Unit, 0) is not int index) return null;
        // The unit's own dimensions decide, not its label or kind: an explicit override may name another unit of the
        // same dimensions, such as an MPa SI pressure unit for a modulus of elasticity. A derived unit labelled with
        // the measure's kind but built of other base units is not that kind. A monetary unit has no dimensions.
        string expectedKind = unitType ?? kind;
        if (expectedKind != MonetaryUnitType && (unitType is not null || expectedKind != ".USERDEFINED.")
            && !copy.MatchesDimensions(index, NamedUnitDimensions(expectedKind, schema)
                ?? DerivedMeasureDimensions(expectedKind, schema))) return null;
        return new ImportedPropertyUnit { Records = copy.Records };
    }

    // Replay the retained records through the same unit checks against the target schema before writing them.
    // A change of dimensions is not a conversion, even when both schemas accept the same name or wrapper.
    private static bool CanWritePropertyUnit(ImportedPropertyUnit unit, string? kind, IfcSchema source, IfcSchema target)
    {
        if (!SameKindDimensions(kind)) return false;
        var entities = new StepEntity[unit.Records.Count];
        int[] ids = Enumerable.Range(1, entities.Length).ToArray();
        for (int i = 0; i < entities.Length; i++)
        {
            var record = unit.Records[i];
            if (record is { Type: "IFCSIUNIT", Arguments: [_, _, _, ImportedUnitToken name] }
                && !SiUnitDimensions(name.Token, source).AsSpan().SequenceEqual(SiUnitDimensions(name.Token, target))) return false;
            if (record is { Type: "IFCDERIVEDUNIT", Arguments: [_, ImportedUnitToken derived, _] }
                && !SameKindDimensions(derived.Token)) return false;
            if (record is { Type: "IFCMEASUREWITHUNIT", Arguments: [ImportedUnitToken factor, _] })
            {
                string wrapper = LiteralType(factor.Token);
                string? factorKind = OtherMeasureUnitType(wrapper, source);
                if (factorKind != OtherMeasureUnitType(wrapper, target) || !SameKindDimensions(factorKind)) return false;
            }
            // IFC2X3 has no offset unit; IFC4 and IFC4.3 document different conversion conventions.
            if (record.Type == "IFCCONVERSIONBASEDUNITWITHOFFSET") return false;
            if (PropertyUnitArguments(record, ids, target) is not { } arguments) return false;
            entities[i] = new StepEntity
            {
                Id = ids[i], Type = record.Type, RawArgs = arguments, Revision = Iso8859Revision.Current,
            };
        }
        return ReadImportedPropertyUnit(id => id is int n && n > 0 && n <= entities.Length ? entities[n - 1] : null,
            ids[^1], kind, target) is not null;

        bool SameKindDimensions(string? type) => type is null || Dimensions(type, source).AsSpan().SequenceEqual(Dimensions(type, target));
        static int[]? Dimensions(string type, IfcSchema schema) => NamedUnitDimensions(type, schema) ?? DerivedMeasureDimensions(type, schema);
    }

    private enum UnitRole { Unit, NamedUnit, DerivedUnitElement, Dimensions, MeasureWithUnit }

    private sealed class PropertyUnitCopy(Func<int?, StepEntity?> find, IfcSchema schema)
    {
        private const int MaxDepth = 8;
        private const int MaxRecords = 64;
        private readonly Dictionary<int, (int Index, string Type)> _copied = [];
        private readonly List<ImportedUnitRecord> _records = [];
        private readonly List<Int128[]?> _dimensions = [];

        internal IReadOnlyList<ImportedUnitRecord> Records => _records;

        internal int? Copy(int? id, UnitRole role, int depth)
        {
            if (id is not int sourceId || depth > MaxDepth || _records.Count >= MaxRecords) return null;
            if (_copied.TryGetValue(sourceId, out var done)) return Fits(done.Type, role) ? done.Index : null;
            if (ReadUnitRecord(find(sourceId)) is not { } record || !Fits(record.Type, role)) return null;

            var arguments = ReadArguments(record, depth);
            if (arguments is null || !TryReadDimensions(record.Type, arguments, out var dimensions)) return null;
            int index = _records.Count;
            _records.Add(new ImportedUnitRecord(record.Type, arguments));
            _dimensions.Add(dimensions);
            _copied[sourceId] = (index, record.Type);
            return index;
        }

        private bool Fits(string type, UnitRole role) => role switch
        {
            UnitRole.Unit => type is "IFCDERIVEDUNIT" or "IFCMONETARYUNIT" || Fits(type, UnitRole.NamedUnit),
            UnitRole.NamedUnit => type is "IFCSIUNIT" or "IFCCONVERSIONBASEDUNIT" or "IFCCONTEXTDEPENDENTUNIT"
                || type == "IFCCONVERSIONBASEDUNITWITHOFFSET" && schema != IfcSchema.Ifc2x3,
            UnitRole.DerivedUnitElement => type == "IFCDERIVEDUNITELEMENT",
            UnitRole.Dimensions => type == "IFCDIMENSIONALEXPONENTS",
            UnitRole.MeasureWithUnit => type == "IFCMEASUREWITHUNIT",
            _ => false,
        };

        // The attributes each record declares, in order; null when one is missing, extra or not of its kind
        private List<ImportedUnitArgument>? ReadArguments(StepEntity record, int depth)
        {
            var a = record.Arguments;
            ImportedUnitArgument? Ref(int i, UnitRole role) =>
                Copy(ParseCopiedUnitRef(a[i]), role, depth + 1) is int index ? new ImportedUnitReference(index) : null;

            ImportedUnitArgument?[]? read = record.Type switch
            {
                "IFCSIUNIT" when a.Count == 4 => [a[0] == "*" ? Token(a[0]) : null, Token(a[1]),
                    a[2] == "$" || SiPrefixes.Contains(a[2]) ? Token(a[2]) : null, Token(a[3])],
                "IFCCONVERSIONBASEDUNIT" when a.Count == 4 => [Ref(0, UnitRole.Dimensions), Token(a[1]), Label(a[2], record.Revision),
                    Ref(3, UnitRole.MeasureWithUnit)],
                "IFCCONVERSIONBASEDUNITWITHOFFSET" when a.Count == 5 => [Ref(0, UnitRole.Dimensions), Token(a[1]),
                    Label(a[2], record.Revision), Ref(3, UnitRole.MeasureWithUnit), Real(a[4])],
                "IFCCONTEXTDEPENDENTUNIT" when a.Count == 3 => [Ref(0, UnitRole.Dimensions), Token(a[1]), Label(a[2], record.Revision)],
                // IfcDerivedUnit.WR2: USERDEFINED requires a label.
                "IFCDERIVEDUNIT" when a.Count == 3 && ReadUnitKind(record, schema) is not null
                    && (a[1] != ".USERDEFINED." || a[2] != "$") =>
                    [Elements(a[0], depth), Token(a[1]), a[2] == "$" ? Token(a[2]) : Label(a[2], record.Revision)],
                "IFCDERIVEDUNITELEMENT" when a.Count == 2 => [Ref(0, UnitRole.NamedUnit), Integer(a[1])],
                "IFCDIMENSIONALEXPONENTS" when a.Count == 7 => a.Select(Integer).ToArray(),
                "IFCMEASUREWITHUNIT" when a.Count == 2 => [Value(a[0]), Ref(1, UnitRole.Unit)],
                // IfcMonetaryUnit.Currency is an IfcLabel in IFC4 and an IfcCurrencyEnum in IFC2X3
                "IFCMONETARYUNIT" when a.Count == 1 => [schema == IfcSchema.Ifc2x3
                    ? Ifc2x3PropertyCurrencies.Contains(a[0]) ? Token(a[0]) : null : Label(a[0], record.Revision)],
                _ => null,
            };
            return read is not null && read.All(argument => argument is not null) ? [.. read.Select(argument => argument!)] : null;
        }

        internal bool MatchesDimensions(int index, int[]? expected) =>
            expected is not null && _dimensions[index] is { } actual && SameDimensions(actual, expected);

        private static bool SameDimensions(Int128[] actual, int[] expected)
        {
            for (int i = 0; i < actual.Length; i++)
                if (actual[i] != expected[i]) return false;
            return true;
        }

        // Input exponents are bounded to Int32; Int128 keeps products and their sum exact, even on cancellation.
        private bool TryReadDimensions(string type, List<ImportedUnitArgument> args, out Int128[]? dimensions)
        {
            dimensions = null;
            string At(int i) => ((ImportedUnitToken)args[i]).Token;
            Int128[]? RefDimensions(int i) => _dimensions[((ImportedUnitReference)args[i]).Index];
            switch (type)
            {
                case "IFCSIUNIT":
                    if (SiUnitDimensions(At(3), schema) is not { } si) return false;
                    dimensions = Array.ConvertAll(si, n => (Int128)n);
                    break;
                case "IFCCONTEXTDEPENDENTUNIT" or "IFCCONVERSIONBASEDUNIT" or "IFCCONVERSIONBASEDUNITWITHOFFSET":
                    dimensions = RefDimensions(0)!;
                    if (type != "IFCCONTEXTDEPENDENTUNIT" && (RefDimensions(3) is not { } factorUnit
                        || !dimensions.AsSpan().SequenceEqual(factorUnit))) return false;
                    break;
                case "IFCMEASUREWITHUNIT":
                    dimensions = RefDimensions(1);
                    return true;
                case "IFCDIMENSIONALEXPONENTS":
                    dimensions = new Int128[7];
                    for (int i = 0; i < dimensions.Length; i++)
                    {
                        if (!TryReadExponent(At(i), out int exponent)) return false;
                        dimensions[i] = exponent;
                    }
                    return true;
                case "IFCDERIVEDUNITELEMENT":
                    if (!TryReadExponent(At(1), out int power)) return false;
                    dimensions = Array.ConvertAll(RefDimensions(0)!, n => n * power);
                    return true;
                case "IFCDERIVEDUNIT":
                    var elements = ((ImportedUnitReferences)args[0]).Indices;
                    // IfcDerivedUnit.WR1 excludes one named unit raised to the first power.
                    if (elements is [int only] && _records[only].Arguments[1] is ImportedUnitToken exponentToken
                        && TryReadExponent(exponentToken.Token, out int onlyPower) && onlyPower == 1) return false;
                    dimensions = new Int128[7];
                    foreach (int element in elements)
                        for (int i = 0; i < dimensions.Length; i++) dimensions[i] += _dimensions[element]![i];
                    return true;
                default:
                    return true;
            }
            // USERDEFINED is a valid IfcUnitEnum member with no prescribed dimensions.
            return At(1) == ".USERDEFINED." || NamedUnitDimensions(At(1), schema) is { } expected && SameDimensions(dimensions, expected);
        }

        private static bool TryReadExponent(string token, out int exponent) => int.TryParse(token,
            System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out exponent);

        // IfcDerivedUnit.Elements: a set of one or more IfcDerivedUnitElement
        private ImportedUnitReferences? Elements(string list, int depth)
        {
            if (!TryReadUnitReferences(list, out var ids, digitsOnly: true) || ids.Count == 0 || ids.Distinct().Count() != ids.Count)
                return null;
            var indices = new List<int>(ids.Count);
            foreach (int id in ids)
            {
                if (Copy(id, UnitRole.DerivedUnitElement, depth + 1) is not int index) return null;
                indices.Add(index);
            }
            return new ImportedUnitReferences(indices);
        }

        private static ImportedUnitToken Token(string token) => new(token);

        // A label is written again from its decoded value, with the writer's escapes, as a kept string property is
        private ImportedUnitToken? Label(string token, Iso8859Revision revision)
        {
            if (!IsPropertyString(token, revision) || StepEntity.DecodeString(token, revision) is not { } value) return null;
            if (schema != IfcSchema.Ifc2x3 && value.Length > 255 && value.EnumerateRunes().Count() > 255) return null;
            return new(StepWriter.Str(value));
        }

        private static ImportedUnitToken? Integer(string token) => IsPropertyInteger(token) ? new(token) : null;

        private static ImportedUnitToken? Real(string token) => TryReadPropertyReal(token, out _) ? new(token) : null;

        // IfcMeasureWithUnit.ValueComponent: a measure, or a REAL or INTEGER, that the conversion factor is given in
        private ImportedUnitToken? Value(string raw)
        {
            int open = raw.IndexOf('(');
            if (open <= 0 || raw[^1] != ')') return null;
            string type = StepWriter.TrimSeparators(raw.AsSpan(0, open)).ToString().ToUpperInvariant();
            var literal = StepWriter.TrimSeparators(raw.AsSpan(open + 1, raw.Length - open - 2));
            bool valid = type switch
            {
                "IFCREAL" or "IFCRATIOMEASURE" or "IFCPARAMETERVALUE" => IsPropertyReal(literal, out _),
                "IFCINTEGER" => IsPropertyInteger(literal),
                "IFCPOSITIVEINTEGER" => schema != IfcSchema.Ifc2x3 && IsPositivePropertyInteger(literal),
                "IFCNUMERICMEASURE" or "IFCCOUNTMEASURE" => IsPropertyInteger(literal) || IsPropertyReal(literal, out _),
                "IFCPOSITIVERATIOMEASURE" => IsPositivePropertyRatio(literal),
                // A factor's UnitComponent gives its unit, so a context-dependent number is a valid factor too
                "IFCCONTEXTDEPENDENTMEASURE" => IsPropertyReal(literal, out _),
                "IFCNORMALISEDRATIOMEASURE" => IsNormalisedPropertyRatio(literal),
                _ => PropertyUnitType(type) is not null ? IsPropertyMeasure(literal, type, schema)
                    : OtherMeasureUnitType(type, schema) is not null && IsOtherMeasure(literal, type),
            };
            // A factor that a double rounds to zero or infinity would give another unit, and a conversion scale must be positive
            return valid && double.TryParse(literal, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double factor) && double.IsFinite(factor) && factor > 0
                ? new($"{type}({literal})") : null;
        }
    }

    private static readonly HashSet<string> SiPrefixes = new(StringComparer.Ordinal)
    {
        ".EXA.", ".PETA.", ".TERA.", ".GIGA.", ".MEGA.", ".KILO.", ".HECTO.", ".DECA.",
        ".DECI.", ".CENTI.", ".MILLI.", ".MICRO.", ".NANO.", ".PICO.", ".FEMTO.", ".ATTO.",
    };

    // IFC2X3 TC1 IfcCurrencyEnum (not a list of present-day ISO currency codes).
    private static readonly HashSet<string> Ifc2x3PropertyCurrencies = new(StringComparer.Ordinal)
    {
        ".AED.", ".AES.", ".ATS.", ".AUD.", ".BBD.", ".BEG.", ".BGL.", ".BHD.", ".BMD.", ".BND.", ".BRL.", ".BSD.", ".BWP.",
        ".BZD.", ".CAD.", ".CBD.", ".CHF.", ".CLP.", ".CNY.", ".CYS.", ".CZK.", ".DDP.", ".DEM.", ".DKK.", ".EGL.", ".EST.",
        ".EUR.", ".FAK.", ".FIM.", ".FJD.", ".FKP.", ".FRF.", ".GBP.", ".GIP.", ".GMD.", ".GRX.", ".HKD.", ".HUF.", ".ICK.",
        ".IDR.", ".ILS.", ".INR.", ".IRP.", ".ITL.", ".JMD.", ".JOD.", ".JPY.", ".KES.", ".KRW.", ".KWD.", ".KYD.", ".LKR.",
        ".LUF.", ".MTL.", ".MUR.", ".MXN.", ".MYR.", ".NLG.", ".NOK.", ".NZD.", ".OMR.", ".PGK.", ".PHP.", ".PKR.", ".PLN.",
        ".PTN.", ".QAR.", ".RUR.", ".SAR.", ".SCR.", ".SEK.", ".SGD.", ".SKP.", ".THB.", ".TRL.", ".TTD.", ".TWD.", ".USD.",
        ".VEB.", ".VND.", ".XEU.", ".ZAR.", ".ZWD.",
    };

    // Writes the copied unit once per file and returns the reference to it
    private static string WriteImportedPropertyUnit(StepWriter w, ImportedPropertyUnit unit, IfcSchema? target = null)
    {
        if (w.WrittenObjects.TryGetValue(unit, out int written)) return StepWriter.Ref(written);
        var ids = new int[unit.Records.Count];
        for (int i = 0; i < ids.Length; i++)
        {
            var record = unit.Records[i];
            string arguments = PropertyUnitArguments(record, ids, target)
                ?? throw new InvalidOperationException("Cannot write the retained property currency in the target schema.");
            ids[i] = w.Add(record.Type, arguments);
        }
        w.WrittenObjects[unit] = ids[^1];
        return StepWriter.Ref(ids[^1]);
    }

    private static string? PropertyUnitArguments(ImportedUnitRecord record, int[] ids, IfcSchema? target)
    {
        // A retained currency is already validated in its source syntax. Render it in the target syntax
        // before checking or writing it, without guessing an enum member for an unrecognized label.
        if (target is not null && record is { Type: "IFCMONETARYUNIT", Arguments: [ImportedUnitToken currency] })
        {
            string token = currency.Token;
            if (target == IfcSchema.Ifc2x3)
            {
                if (token.StartsWith('\'')) token = $".{StepEntity.DecodeString(token, Iso8859Revision.Current)}.";
                return Ifc2x3PropertyCurrencies.Contains(token) ? token : null;
            }
            return token.StartsWith('.') ? StepWriter.Str(token[1..^1]) : token;
        }
        return string.Join(',', record.Arguments.Select(argument => argument switch
        {
            ImportedUnitToken token => token.Token,
            ImportedUnitReference reference => StepWriter.Ref(ids[reference.Index]),
            ImportedUnitReferences references => StepWriter.List(references.Indices.Select(index => StepWriter.Ref(ids[index]))),
            _ => throw new InvalidOperationException("Unknown unit argument."),
        }));
    }
}
