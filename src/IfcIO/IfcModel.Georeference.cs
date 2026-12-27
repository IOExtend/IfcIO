using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    /// <summary>
    /// Where the model lies in a projected coordinate reference system (IFC4 IfcMapConversion with its IfcProjectedCRS).
    /// It is read from IFC4 files and written to IFC4 files; IFC2X3 has no such entities, so it is not written there.
    /// </summary>
    public IfcMapConversion? MapConversion { get; set; }

    // The map conversion of the file's 3D model context, or else its first one. Map coordinates without a map unit are in
    // the project's length unit and are converted as geometry is; a map unit that IfcIO has no IfcLengthUnit for is
    // converted to metres. A conversion with an unreadable map unit or value is not read.
    private static IfcMapConversion? ReadMapConversion(StepFile step, double geometryScale)
    {
        var conversions = step.IndexedOfType("IFCMAPCONVERSION").ToList();
        if (conversions.Count == 0) return null;
        var conversion = conversions.FirstOrDefault(c => step.Find(c.GetRef(0)) is
                { Type: "IFCGEOMETRICREPRESENTATIONCONTEXT" } context
            && string.Equals(context.GetString(1), "Model", StringComparison.OrdinalIgnoreCase)
            && context.GetInt(2) == 3) ?? conversions[0];

        if (step.Find(conversion.GetRef(1)) is not { Type: "IFCPROJECTEDCRS" } crs || crs.GetString(0) is not { } name) return null;
        if (conversion.GetReal(2) is not double eastings || conversion.GetReal(3) is not double northings
            || conversion.GetReal(4) is not double height) return null;

        double scale = geometryScale;
        IfcLengthUnit? mapUnit = null;
        if (!crs.IsNullParameter(6))
        {
            if (PositiveUnitFactor(step, step.Find(crs.GetRef(6)), ".LENGTHUNIT.") is not double metresPerMapUnit) return null;
            mapUnit = ToLengthUnit(metresPerMapUnit) ?? IfcLengthUnit.Metre;
            scale = ToLengthUnit(metresPerMapUnit) is null ? metresPerMapUnit : 1.0;
        }

        double? Optional(int index) => conversion.IsNullParameter(index) ? null : conversion.GetReal(index);
        var result = new IfcMapConversion
        {
            TargetCrs = new IfcProjectedCrs
            {
                Name = name,
                Description = crs.GetString(1),
                GeodeticDatum = crs.GetString(2),
                VerticalDatum = crs.GetString(3),
                MapProjection = crs.GetString(4),
                MapZone = crs.GetString(5),
                MapUnit = mapUnit,
            },
            Eastings = eastings * scale,
            Northings = northings * scale,
            OrthogonalHeight = height * scale,
            XAxisAbscissa = Optional(5),
            XAxisOrdinate = Optional(6),
            Scale = Optional(7),
        };
        // An optional value given but unreadable leaves the conversion out rather than changing its meaning
        if (!conversion.IsNullParameter(5) && result.XAxisAbscissa is null || !conversion.IsNullParameter(6) && result.XAxisOrdinate is null
            || !conversion.IsNullParameter(7) && result.Scale is null) return null;
        return result;
    }

    // Writes the map conversion of the model context, in IFC4 only. A conversion with a value that is not finite, a zero
    // x axis or a scale that is not positive is not written.
    private void WriteMapConversion(StepWriter w, int contextId)
    {
        if (Schema != IfcSchema.Ifc4 || MapConversion is not { } conversion || conversion.TargetCrs is not { } crs
            || string.IsNullOrEmpty(crs.Name)) return;
        double?[] optional = [conversion.XAxisAbscissa, conversion.XAxisOrdinate, conversion.Scale];
        if (!double.IsFinite(conversion.Eastings) || !double.IsFinite(conversion.Northings) || !double.IsFinite(conversion.OrthogonalHeight)
            || optional.Any(value => value is double v && !double.IsFinite(v))) return;
        if (conversion.XAxisAbscissa is double x && conversion.XAxisOrdinate is double y && x == 0 && y == 0) return;
        if (conversion.Scale is double s && s <= 0) return;

        string mapUnit = crs.MapUnit is { } unit ? StepWriter.Ref(WriteLengthUnit(w, unit)) : "$";
        int crsId = w.Add("IFCPROJECTEDCRS",
            $"{StepWriter.Str(crs.Name)},{StepWriter.Str(crs.Description)},{StepWriter.Str(crs.GeodeticDatum)},{StepWriter.Str(crs.VerticalDatum)},{StepWriter.Str(crs.MapProjection)},{StepWriter.Str(crs.MapZone)},{mapUnit}");
        string Optional(double? value) => value is double v ? StepWriter.RealRoundTrip(v) : "$";
        w.Add("IFCMAPCONVERSION",
            $"{StepWriter.Ref(contextId)},{StepWriter.Ref(crsId)},{StepWriter.RealRoundTrip(conversion.Eastings)},{StepWriter.RealRoundTrip(conversion.Northings)},{StepWriter.RealRoundTrip(conversion.OrthogonalHeight)},{Optional(conversion.XAxisAbscissa)},{Optional(conversion.XAxisOrdinate)},{Optional(conversion.Scale)}");
    }
}
