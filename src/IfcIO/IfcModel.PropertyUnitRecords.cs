using IfcIO.Core;
using IfcIO.Schema;

namespace IfcIO;

// A unit that a property measure was read with, copied from the source file. IfcIO declares project units for length,
// area, volume and plane angle only, so a measure of any other kind is written with this copy as its own unit and keeps
// the meaning it had in the source file.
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
        "IFCHEATINGVALUEMEASURE" => IsPropertyReal(literal, out bool zero) && !zero && literal[0] != '-',
        _ => IsPropertyReal(literal, out _),
    };

    // The project's default unit of a type that IfcIO writes no project unit for. Found is false when the unit
    // assignment cannot be read, declares the type twice, or its unit cannot be copied: the measure is then written as
    // text. Found is true with no unit when the project declares none of that type: the measure is written without a
    // unit, as it was read, since the written project declares none either.
    private static (bool Found, ImportedPropertyUnit? Unit) ReadProjectOtherUnit(StepFile step, StepEntity? assignment, string unitType, IfcSchema schema)
    {
        if (assignment is null) return (true, null);
        if (assignment.Type != "IFCUNITASSIGNMENT" || ReadUnitRecord(assignment) is not { Arguments: [var list] }
            || !TryReadUnitReferences(list, out var ids)) return (false, null);
        var members = ids.Select(id => (Id: id, Unit: step.Find(id))).ToList();
        if (members.Count == 0 || members.Any(member => !IsIfcUnitMember(member.Unit, schema))) return (false, null);
        var matches = members.Where(member => IsUnitOfType(member.Unit!, unitType)).Take(2).ToList();
        return matches.Count switch
        {
            0 => (true, null),
            1 => ReadImportedPropertyUnit(step, matches[0].Id, unitType, schema) is { } unit ? (true, unit) : (false, null),
            _ => (false, null),
        };
    }

    // The type of an IfcUnit: an IfcMonetaryUnit has none, every other member of the select has its UnitType second.
    private static bool IsUnitOfType(StepEntity unit, string unitType) =>
        unitType == MonetaryUnitType
            ? unit.Type == "IFCMONETARYUNIT"
            : unit.Type != "IFCMONETARYUNIT" && ReadUnitRecord(unit) is { } record
                && record.GetToken(1).Equals(unitType, StringComparison.OrdinalIgnoreCase);

    // A copy of the unit at id and every record it refers to, or null when one of them is not a well-formed unit record
    private static ImportedPropertyUnit? ReadImportedPropertyUnit(StepFile step, int? id, string unitType, IfcSchema schema)
    {
        if (step.Find(id) is not { } unit || !IsIfcUnitMember(unit, schema) || !IsUnitOfType(unit, unitType)) return null;
        var copy = new PropertyUnitCopy(step, schema);
        return copy.Copy(id, UnitRole.Unit, 0) is not null ? new ImportedPropertyUnit { Records = copy.Records } : null;
    }

    private enum UnitRole { Unit, NamedUnit, DerivedUnitElement, Dimensions, MeasureWithUnit }

    private sealed class PropertyUnitCopy(StepFile step, IfcSchema schema)
    {
        private const int MaxDepth = 8;
        private const int MaxRecords = 64;
        private readonly Dictionary<int, (int Index, string Type)> _copied = [];
        private readonly List<ImportedUnitRecord> _records = [];

        internal IReadOnlyList<ImportedUnitRecord> Records => _records;

        internal int? Copy(int? id, UnitRole role, int depth)
        {
            if (id is not int sourceId || depth > MaxDepth || _records.Count >= MaxRecords) return null;
            if (_copied.TryGetValue(sourceId, out var done)) return Fits(done.Type, role) ? done.Index : null;
            if (ReadUnitRecord(step.Find(sourceId)) is not { } record || !Fits(record.Type, role)) return null;

            var arguments = ReadArguments(record, depth);
            if (arguments is null) return null;
            int index = _records.Count;
            _records.Add(new ImportedUnitRecord(record.Type, arguments));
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
                Copy(StepEntity.ParseRef(a[i]), role, depth + 1) is int index ? new ImportedUnitReference(index) : null;

            ImportedUnitArgument?[]? read = record.Type switch
            {
                "IFCSIUNIT" when a.Count == 4 => [a[0] == "*" ? Token(a[0]) : null, Enumeration(a[1]),
                    a[2] == "$" ? Token(a[2]) : Enumeration(a[2]), Enumeration(a[3])],
                "IFCCONVERSIONBASEDUNIT" when a.Count == 4 => [Ref(0, UnitRole.Dimensions), Enumeration(a[1]), Label(a[2], record.Revision),
                    Ref(3, UnitRole.MeasureWithUnit)],
                "IFCCONVERSIONBASEDUNITWITHOFFSET" when a.Count == 5 => [Ref(0, UnitRole.Dimensions), Enumeration(a[1]),
                    Label(a[2], record.Revision), Ref(3, UnitRole.MeasureWithUnit), Real(a[4])],
                "IFCCONTEXTDEPENDENTUNIT" when a.Count == 3 => [Ref(0, UnitRole.Dimensions), Enumeration(a[1]), Label(a[2], record.Revision)],
                "IFCDERIVEDUNIT" when a.Count == 3 => [Elements(a[0], depth), Enumeration(a[1]),
                    a[2] == "$" ? Token(a[2]) : Label(a[2], record.Revision)],
                "IFCDERIVEDUNITELEMENT" when a.Count == 2 => [Ref(0, UnitRole.NamedUnit), Integer(a[1])],
                "IFCDIMENSIONALEXPONENTS" when a.Count == 7 => a.Select(Integer).ToArray(),
                "IFCMEASUREWITHUNIT" when a.Count == 2 => [Value(a[0]), Ref(1, UnitRole.Unit)],
                // IfcMonetaryUnit.Currency is an IfcLabel in IFC4 and an IfcCurrencyEnum in IFC2X3
                "IFCMONETARYUNIT" when a.Count == 1 => [schema == IfcSchema.Ifc2x3 ? Enumeration(a[0]) : Label(a[0], record.Revision)],
                _ => null,
            };
            return read is not null && read.All(argument => argument is not null) ? [.. read.Select(argument => argument!)] : null;
        }

        // IfcDerivedUnit.Elements: a set of one or more IfcDerivedUnitElement
        private ImportedUnitReferences? Elements(string list, int depth)
        {
            if (!TryReadUnitReferences(list, out var ids) || ids.Count == 0) return null;
            var indices = new List<int>(ids.Count);
            foreach (int id in ids)
            {
                if (Copy(id, UnitRole.DerivedUnitElement, depth + 1) is not int index) return null;
                indices.Add(index);
            }
            return new ImportedUnitReferences(indices);
        }

        private static ImportedUnitToken Token(string token) => new(token);

        private static ImportedUnitToken? Enumeration(string token) =>
            token.Length >= 3 && token[0] == '.' && token[^1] == '.'
                && token.AsSpan(1, token.Length - 2).IndexOfAnyExcept(EnumerationCharacters) < 0
                && char.IsAsciiLetterUpper(token[1])
                ? new(token) : null;

        // A label is written again from its decoded value, with the writer's escapes, as a kept string property is
        private ImportedUnitToken? Label(string token, Iso8859Revision revision)
        {
            if (!IsPropertyString(token, revision) || StepEntity.DecodeString(token, revision) is not { } value) return null;
            if (schema != IfcSchema.Ifc2x3 && value.Length > 255 && value.EnumerateRunes().Count() > 255) return null;
            return new(StepWriter.Str(value));
        }

        private static ImportedUnitToken? Integer(string token) => IsPropertyInteger(token) ? new(token) : null;

        private static ImportedUnitToken? Real(string token) => IsPropertyReal(token, out _) ? new(token) : null;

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
                "IFCNORMALISEDRATIOMEASURE" => IsNormalisedPropertyRatio(literal),
                _ => PropertyUnitType(type) is not null ? IsPropertyMeasure(literal, type, schema)
                    : OtherMeasureUnitType(type, schema) is not null && IsOtherMeasure(literal, type),
            };
            return valid ? new($"{type}({literal})") : null;
        }
    }

    private static readonly System.Buffers.SearchValues<char> EnumerationCharacters =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_");

    // Writes the copied unit once per file and returns the reference to it
    private static string WriteImportedPropertyUnit(StepWriter w, ImportedPropertyUnit unit)
    {
        if (w.WrittenObjects.TryGetValue(unit, out int written)) return StepWriter.Ref(written);
        var ids = new int[unit.Records.Count];
        for (int i = 0; i < ids.Length; i++)
        {
            var record = unit.Records[i];
            var arguments = record.Arguments.Select(argument => argument switch
            {
                ImportedUnitToken token => token.Token,
                ImportedUnitReference reference => StepWriter.Ref(ids[reference.Index]),
                ImportedUnitReferences references => StepWriter.List(references.Indices.Select(index => StepWriter.Ref(ids[index]))),
                _ => throw new InvalidOperationException("Unknown unit argument."),
            });
            ids[i] = w.Add(record.Type, string.Join(',', arguments));
        }
        w.WrittenObjects[unit] = ids[^1];
        return StepWriter.Ref(ids[^1]);
    }
}
