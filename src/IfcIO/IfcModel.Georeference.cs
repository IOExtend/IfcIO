using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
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

    // The source frame in model length units (geometry has already been placed in this frame on import).
    private IfcTransform _mapConversionWorldFrame = IfcTransform.Identity;

    // Only read the operation of the project's 3D geometry context. Map coordinates without a map unit are in
    // the project's length unit and are converted as geometry is; a map unit that IfcIO has no IfcLengthUnit for is
    // converted to metres. A conversion with an unreadable map unit or value is not read.
    private static IfcMapConversion? ReadMapConversion(StepFile step, int contextId, double geometryScale)
    {
        var conversion = step.IndexedOfType("IFCMAPCONVERSION")
            .FirstOrDefault(c => StepEntity.ParseRef(c.GetToken(0)) == contextId);
        if (conversion is null) return null;

        if (step.Find(StepEntity.ParseRef(conversion.GetToken(1))) is not { Type: "IFCPROJECTEDCRS" } crs
            || crs.GetTokenString(0) is not { } name) return null;
        if (ReadTokenReal(conversion, 2) is not double eastings || ReadTokenReal(conversion, 3) is not double northings
            || ReadTokenReal(conversion, 4) is not double height) return null;

        double mapNormalization = geometryScale;
        IfcLengthUnit? mapUnit = null;
        if (!crs.GetToken(6).SequenceEqual("$"))
        {
            var sourceUnit = step.Find(StepEntity.ParseRef(crs.GetToken(6)));
            if (PositiveUnitFactor(step, sourceUnit, ".LENGTHUNIT.") is not double metresPerMapUnit) return null;
            var knownUnit = ToLengthUnit(metresPerMapUnit);
            mapUnit = knownUnit ?? IfcLengthUnit.Metre;
            mapNormalization = knownUnit is null ? metresPerMapUnit : 1.0;
        }

        double? x = ReadTokenReal(conversion, 5), y = ReadTokenReal(conversion, 6);
        double? storedScale = ReadTokenReal(conversion, 7);
        if ((x is null && !conversion.GetToken(5).SequenceEqual("$"))
            || (y is null && !conversion.GetToken(6).SequenceEqual("$"))
            || (storedScale is null && !conversion.GetToken(7).SequenceEqual("$"))) return null;
        double scale = (storedScale ?? 1.0) * (mapNormalization / geometryScale);
        if (!double.IsFinite(scale) || scale <= 0) return null;

        return new IfcMapConversion
        {
            TargetCrs = new IfcProjectedCrs
            {
                Name = name,
                Description = crs.GetTokenString(1),
                GeodeticDatum = crs.GetTokenString(2),
                VerticalDatum = crs.GetTokenString(3),
                MapProjection = crs.GetTokenString(4),
                MapZone = crs.GetTokenString(5),
                MapUnit = mapUnit,
            },
            Eastings = eastings * mapNormalization,
            Northings = northings * mapNormalization,
            OrthogonalHeight = height * mapNormalization,
            XAxisAbscissa = x,
            XAxisOrdinate = y,
            Scale = storedScale is null && scale == 1.0 ? null : scale,
        };
    }

    private static double? ReadTokenReal(StepEntity entity, int index) =>
        double.TryParse(entity.GetToken(index), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
        && double.IsFinite(value) ? value : null;

    // The writer keeps geometry in model coordinates. Cancel the retained WCS once at the root of the
    // product placement hierarchy so the exported product coordinates are relative to that WCS.
    private (int ContextPlacement, int SitePlacement) WriteMapFrame(StepWriter w, int identityPlacement)
    {
        var frame = _mapConversionWorldFrame;
        if (Schema != IfcSchema.Ifc4 || MapConversion is null || frame.IsExactIdentity)
            return (identityPlacement, identityPlacement);

        int WritePlacement(IfcVector3 origin, IfcVector3 z, IfcVector3 x)
        {
            int point = w.Add("IFCCARTESIANPOINT", StepWriter.List(StepWriter.RealRoundTrip(origin.X),
                StepWriter.RealRoundTrip(origin.Y), StepWriter.RealRoundTrip(origin.Z)));
            return w.Add("IFCAXIS2PLACEMENT3D", $"{StepWriter.Ref(point)},"
                + $"{StepWriter.Ref(WriteDirection(w, z, preservePrecision: true))},{StepWriter.Ref(WriteDirection(w, x, preservePrecision: true))}");
        }

        var inverseOrigin = new IfcVector3(-IfcVector3.Dot(frame.X, frame.Origin),
            -IfcVector3.Dot(frame.Y, frame.Origin), -IfcVector3.Dot(frame.Z, frame.Origin));
        var inverseZ = new IfcVector3(frame.X.Z, frame.Y.Z, frame.Z.Z);
        var inverseX = new IfcVector3(frame.X.X, frame.Y.X, frame.Z.X);
        return (WritePlacement(frame.Origin, frame.Z, frame.X), WritePlacement(inverseOrigin, inverseZ, inverseX));
    }

    internal void CopyMapConversionFrom(IfcModel source)
    {
        MapConversion = source.MapConversion?.Copy();
        _mapConversionWorldFrame = source._mapConversionWorldFrame;
    }

    internal bool HasSameMapFrame(IfcModel other)
    {
        if (MapConversion is not { } a) return other.MapConversion is null;
        if (other.MapConversion is not { } b || LengthUnit != other.LengthUnit
            || _mapConversionWorldFrame != other._mapConversionWorldFrame) return false;
        var crsA = a.TargetCrs;
        var crsB = b.TargetCrs;
        return crsA.Name == crsB.Name && crsA.GeodeticDatum == crsB.GeodeticDatum && crsA.VerticalDatum == crsB.VerticalDatum
            && crsA.MapProjection == crsB.MapProjection && crsA.MapZone == crsB.MapZone
            && (crsA.MapUnit ?? LengthUnit) == (crsB.MapUnit ?? other.LengthUnit)
            && a.Eastings == b.Eastings && a.Northings == b.Northings && a.OrthogonalHeight == b.OrthogonalHeight
            && (a.XAxisAbscissa ?? 1) == (b.XAxisAbscissa ?? 1) && (a.XAxisOrdinate ?? 0) == (b.XAxisOrdinate ?? 0)
            && (a.Scale ?? 1) == (b.Scale ?? 1);
    }

    // Writes the map conversion of the model context, in IFC4 only. A conversion with a value that is not finite, a zero
    // x axis or a scale that is not positive is not written.
    private void WriteMapConversion(StepWriter w, int contextId, List<string> warnings)
    {
        if (MapConversion is not { } conversion) return;
        if (Schema == IfcSchema.Ifc2x3)
        {
            warnings.Add("IfcMapConversion was omitted: IFC2x3 does not support projected map placement.");
            return;
        }
        if (Schema != IfcSchema.Ifc4 || conversion.TargetCrs is not { } crs || string.IsNullOrEmpty(crs.Name)) return;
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
