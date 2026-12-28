using System.Globalization;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    // The dimensional attributes beyond IfcTypeProduct in IFC4 ADD2 TC1. IFC2X3 has none.
    // Indices here are relative to the tail, i.e. the first eight STEP attributes are excluded.
    private static readonly (int Index, string Name, string Measure)[] FastenerMeasures =
        [(2, "NominalDiameter", "IFCPOSITIVELENGTHMEASURE"), (3, "NominalLength", "IFCPOSITIVELENGTHMEASURE")];
    private static readonly (int Index, string Name, string Measure)[] BarMeasures =
        [(2, "NominalDiameter", "IFCPOSITIVELENGTHMEASURE"), (3, "CrossSectionArea", "IFCAREAMEASURE"),
         (4, "BarLength", "IFCPOSITIVELENGTHMEASURE"), (7, "BendingParameters", "IFCBENDINGPARAMETERSELECT")];
    private static readonly (int Index, string Name, string Measure)[] MeshMeasures =
        [(2, "MeshLength", "IFCPOSITIVELENGTHMEASURE"), (3, "MeshWidth", "IFCPOSITIVELENGTHMEASURE"),
         (4, "LongitudinalBarNominalDiameter", "IFCPOSITIVELENGTHMEASURE"), (5, "TransverseBarNominalDiameter", "IFCPOSITIVELENGTHMEASURE"),
         (6, "LongitudinalBarCrossSectionArea", "IFCAREAMEASURE"), (7, "TransverseBarCrossSectionArea", "IFCAREAMEASURE"),
         (8, "LongitudinalBarSpacing", "IFCPOSITIVELENGTHMEASURE"), (9, "TransverseBarSpacing", "IFCPOSITIVELENGTHMEASURE"),
         (11, "BendingParameters", "IFCBENDINGPARAMETERSELECT")];
    private static readonly (int Index, string Name, string Measure)[] TendonMeasures =
        [(2, "NominalDiameter", "IFCPOSITIVELENGTHMEASURE"), (3, "CrossSectionArea", "IFCAREAMEASURE"),
         (4, "SheathDiameter", "IFCPOSITIVELENGTHMEASURE")];

    private static ReadOnlySpan<(int Index, string Name, string Measure)> TypeProductMeasures(string entity) => entity switch
    {
        "IFCMECHANICALFASTENERTYPE" => FastenerMeasures,
        "IFCREINFORCINGBARTYPE" => BarMeasures,
        "IFCREINFORCINGMESHTYPE" => MeshMeasures,
        "IFCTENDONTYPE" => TendonMeasures,
        _ => [],
    };

    private string WriteImportedTypeTail(IfcTypeProduct type, string entity, string[] imported, List<string> warnings)
    {
        if (imported.Length == 0) return string.Empty;
        var attributes = imported;
        if (Schema == IfcSchema.Ifc4)
        {
            foreach (var (index, name, measure) in TypeProductMeasures(entity))
            {
                string raw = imported[index];
                if (raw == StepWriter.Null) continue;
                string? converted = measure == "IFCBENDINGPARAMETERSELECT"
                    ? ConvertBendingParameters(type, raw) : ConvertTypeMeasure(type, raw, measure);
                if (converted is null)
                    warnings.Add($"Type '{type.Name}' ({entity}): omitted {name} because its value or unit conversion is unsupported.");
                if (converted == raw) continue;
                if (ReferenceEquals(attributes, imported)) attributes = (string[])imported.Clone();
                attributes[index] = converted ?? StepWriter.Null;
            }
        }
        return "," + string.Join(",", attributes);
    }

    private string? ConvertTypeMeasure(IfcTypeProduct type, string raw, string measure)
    {
        if (PropertyUnitType(measure) is not { } unit || type.ImportedUnitFactors?.GetValueOrDefault(unit) is not { } source
            || WrittenPropertyUnitFactor(unit) is not { } target || !IsPropertyMeasure(raw, measure, Schema)) return null;
        if (source == target) return TryReadPropertyReal(raw, out _) ? raw : null;
        if (PropertyDecimal.Parse(raw) is not { } nominal || nominal.Multiply(source).DivideAndRound(target) is not double value)
            return null;
        return double.IsSubnormal(value) ? StepReal(value.ToString("G17", CultureInfo.InvariantCulture)) : StepWriter.RealRoundTrip(value);
    }

    private string? ConvertBendingParameters(IfcTypeProduct type, string raw)
    {
        if (raw.Length < 3 || raw[0] != '(' || raw[^1] != ')' || !TryReadStepMembers(raw[1..^1], out var members)) return null;
        var converted = new List<string>();
        foreach (string member in members)
        {
            int open = member.IndexOf('(');
            if (open <= 0 || member[^1] != ')') return null;
            string measure = StepWriter.TrimSeparators(member.AsSpan(0, open)).ToString().ToUpperInvariant();
            if (measure is not ("IFCLENGTHMEASURE" or "IFCPLANEANGLEMEASURE") ||
                ConvertTypeMeasure(type, StepWriter.TrimSeparators(member.AsSpan(open + 1, member.Length - open - 2)).ToString(), measure)
                    is not { } value) return null;
            converted.Add($"{measure}({value})");
        }
        return converted.Count > 0 ? StepWriter.List(converted) : null;
    }
}
