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

    // Retain the original frame for the spatial placements, separately from the public map operation.
    private IfcTransform _mapConversionWorldFrame = IfcTransform.Identity;
    private (IfcMapConversion Source, IfcMapConversion Model)? _importedMapParameters;
    internal IReadOnlyList<string> OmittedMapOperations { get; set; } = [];

    private void SetImportedMapConversion(IfcMapConversion conversion, IfcTransform frame)
    {
        _mapConversionWorldFrame = frame;
        conversion.Frame = frame;
        if (!frame.IsExactIdentity && TryRebaseMap(conversion, IfcTransform.Identity) is { } rebased)
        {
            // Reuse the original ratios and offsets when only the CRS metadata (or nothing) was edited.
            // Composing a yaw and its inverse can otherwise change the last bits on each save.
            _importedMapParameters = (conversion, rebased.Copy());
            conversion = rebased;
        }
        MapConversion = conversion;
    }

    // Only read the operation of the project's 3D geometry context. Map coordinates without a map unit are in
    // the project's length unit. Other map units are converted to a supported unit using the actual ratio.
    private IfcMapConversion? ReadMapConversion(StepFile step, int? contextId, double geometryScale,
        double? projectMetresPerUnit, ICollection<string> warnings)
    {
        StepEntity? conversion = null;
        List<string>? omissions = null;
        foreach (var operation in step.IndexedOfType("IFCMAPCONVERSION"))
        {
            int? sourceId = operation.GetTokenRef(0);
            if (contextId.HasValue && sourceId == contextId && conversion is null)
            {
                conversion = operation;
                continue;
            }
            var source = step.Find(sourceId);
            string sourceName = source?.Type == "IFCGEOMETRICREPRESENTATIONCONTEXT" ? source.GetTokenString(1) ?? source.Type
                : source?.Type ?? "unknown";
            string reference = sourceId is int id ? $" #{id}" : "";
            string reason = contextId.HasValue && sourceId == contextId ? "only one operation can be kept for the Model context"
                : "it is not the project's supported 3D geometry context";
            (omissions ??= []).Add($"IfcMapConversion #{operation.Id} was omitted: source {sourceName}{reference}: {reason}.");
        }
        if (omissions is not null)
        {
            OmittedMapOperations = omissions;
            foreach (string warning in omissions) warnings.Add(warning);
        }
        if (conversion is null) return null;
        IfcMapConversion? Omit(string reason)
        {
            warnings.Add($"IfcMapConversion #{conversion.Id} was omitted: {reason}.");
            return null;
        }

        if (step.Find(conversion.GetTokenRef(1)) is not { Type: "IFCPROJECTEDCRS" } crs
            || crs.GetTokenString(0) is not { Length: > 0 } name)
            return Omit("the target must be a named IfcProjectedCRS");
        if (ReadTokenReal(conversion, 2) is not double eastings || ReadTokenReal(conversion, 3) is not double northings
            || ReadTokenReal(conversion, 4) is not double height)
            return Omit("the map offsets must be finite numbers");

        double mapNormalization;
        IfcLengthUnit? mapUnit = null;
        if (crs.GetToken(6).SequenceEqual("$"))
        {
            if (projectMetresPerUnit is not double metresPerUnit)
                return Omit("the implicit map unit cannot be resolved from the project length unit");
            mapNormalization = metresPerUnit / LengthUnit.MetresPerUnit();
        }
        else
        {
            var sourceUnit = step.Find(crs.GetTokenRef(6));
            if (PositiveUnitFactor(step, sourceUnit, ".LENGTHUNIT.") is not double metresPerMapUnit)
                return Omit("the explicit map unit is not a length unit with a supported conversion to metres");
            mapUnit = ToLengthUnit(metresPerMapUnit) ?? IfcLengthUnit.Metre;
            mapNormalization = metresPerMapUnit / mapUnit.Value.MetresPerUnit();
        }

        double? x = ReadTokenReal(conversion, 5), y = ReadTokenReal(conversion, 6);
        double? storedScale = ReadTokenReal(conversion, 7);
        if ((x is null && !conversion.GetToken(5).SequenceEqual("$"))
            || (y is null && !conversion.GetToken(6).SequenceEqual("$")) || HasZeroMapAxis(x, y))
            return Omit("the map axis direction must be finite and nonzero");
        if (storedScale is null && !conversion.GetToken(7).SequenceEqual("$"))
            return Omit("the scale must be a finite number");
        double scale = (storedScale ?? 1.0) * (mapNormalization / geometryScale);
        if (!double.IsFinite(scale) || scale <= 0) return Omit("the normalized scale must be finite and positive");
        eastings *= mapNormalization;
        northings *= mapNormalization;
        height *= mapNormalization;
        if (!double.IsFinite(eastings) || !double.IsFinite(northings) || !double.IsFinite(height))
            return Omit("the normalized map offsets must be finite");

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
            Eastings = eastings,
            Northings = northings,
            OrthogonalHeight = height,
            XAxisAbscissa = x,
            XAxisOrdinate = y,
            Scale = storedScale is null && scale == 1.0 ? null : scale,
        };
    }

    private static double? ReadTokenReal(StepEntity entity, int index) =>
        double.TryParse(entity.GetToken(index), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
        && double.IsFinite(value) ? value : null;

    internal IfcVector3? MapOffsetsAfterRecentering(IfcVector3 offset)
    {
        if (Schema != IfcSchema.Ifc4 || MapConversion is not { } conversion || MapConversionWriteProblem(conversion) is not null)
            return null;
        // The point moved by +offset. Move its image back by the same vector expressed in map axes and units.
        var offsets = conversion.Offsets - conversion.ToMapVector(offset);
        if (!double.IsFinite(offsets.X) || !double.IsFinite(offsets.Y) || !double.IsFinite(offsets.Z))
            throw new InvalidDataException("Cannot recenter the model without overflowing the map conversion offsets.");
        return offsets;
    }

    // Shapes are already in model coordinates. Cancel the written context on their placements, not the spatial datums.
    private (int Context, int Product, IfcMapConversion? Conversion) WriteMapFrame(StepWriter w, int identityPlacement)
    {
        var conversion = MapConversion;
        if (Schema != IfcSchema.Ifc4 || conversion is null)
            return (identityPlacement, identityPlacement, conversion);

        var frame = _mapConversionWorldFrame;
        // A replacement map acts on model coordinates. For a formerly tilted context, keep its datum
        // but use horizontal axes so an IFC4 map conversion can express the newly assigned operation.
        if (conversion.Frame.IsExactIdentity && frame.Z != IfcVector3.UnitZ)
            frame = IfcTransform.Translation(frame.Origin);
        if (_importedMapParameters is { } imported && imported.Model.Scale == conversion.Scale
            && SameMapParameters(imported.Model, conversion))
        {
            var crs = conversion.TargetCrs;
            conversion = imported.Source.Copy();
            conversion.TargetCrs = crs;
        }
        else if (TryRebaseMap(conversion, frame) is { } rebased) conversion = rebased;
        frame = conversion.Frame;
        if (frame.IsExactIdentity) return (identityPlacement, identityPlacement, conversion);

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
        return (WritePlacement(frame.Origin, frame.Z, frame.X), WritePlacement(inverseOrigin, inverseZ, inverseX), conversion);
    }

    internal void CopyMapConversionFrom(IfcModel source)
    {
        MapConversion = source.MapConversion?.Copy();
        _mapConversionWorldFrame = source._mapConversionWorldFrame;
        _importedMapParameters = source._importedMapParameters;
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
            && SameMapParameters(a, b);
    }

    private static bool SameMapParameters(IfcMapConversion a, IfcMapConversion b) =>
        a.Frame == b.Frame && a.Offsets == b.Offsets
            && a.XAxisAbscissa == b.XAxisAbscissa && a.XAxisOrdinate == b.XAxisOrdinate
            && (a.Scale ?? 1) == (b.Scale ?? 1);

    private static IfcMapConversion? TryRebaseMap(IfcMapConversion conversion, IfcTransform frame)
    {
        if (conversion.Frame.Z != frame.Z || MapConversionWriteProblem(conversion) is not null) return null;
        var rebased = conversion.Rebase(frame);
        if (MapConversionWriteProblem(rebased) is not null) return null;

        // If the larger new offsets erase the old datum, keep the explicit source frame instead.
        var recovered = rebased.ToMapCoordinates(conversion.Frame.Origin);
        static bool Preserved(double expected, double actual) =>
            Math.Abs(expected - actual) <= Math.Max(1e-10, Math.Abs(expected) * 1e-14);
        return Preserved(conversion.Eastings, recovered.X) && Preserved(conversion.Northings, recovered.Y)
            && Preserved(conversion.OrthogonalHeight, recovered.Z) ? rebased : null;
    }

    // Writes the map conversion of the model context, in IFC4 only. A conversion with a value that is not finite, a zero
    // x axis or a scale that is not positive is not written.
    private void WriteMapConversion(StepWriter w, int contextId, IfcMapConversion? conversion, List<string> warnings)
    {
        if (conversion is null) return;
        if (Schema == IfcSchema.Ifc2x3)
        {
            warnings.Add("IfcMapConversion was omitted: IFC2x3 does not support projected map placement.");
            return;
        }
        if (Schema != IfcSchema.Ifc4) return;
        if (MapConversionWriteProblem(conversion) is { } problem)
        {
            warnings.Add($"IfcMapConversion was omitted: {problem}.");
            return;
        }

        var crs = conversion.TargetCrs;
        string mapUnit = crs.MapUnit is { } unit ? StepWriter.Ref(WriteLengthUnit(w, unit)) : "$";
        int crsId = w.Add("IFCPROJECTEDCRS",
            $"{StepWriter.Str(crs.Name)},{StepWriter.Str(crs.Description)},{StepWriter.Str(crs.GeodeticDatum)},{StepWriter.Str(crs.VerticalDatum)},{StepWriter.Str(crs.MapProjection)},{StepWriter.Str(crs.MapZone)},{mapUnit}");
        string Optional(double? value) => value is double v ? StepWriter.RealRoundTrip(v) : "$";
        w.Add("IFCMAPCONVERSION",
            $"{StepWriter.Ref(contextId)},{StepWriter.Ref(crsId)},{StepWriter.RealRoundTrip(conversion.Eastings)},{StepWriter.RealRoundTrip(conversion.Northings)},{StepWriter.RealRoundTrip(conversion.OrthogonalHeight)},{Optional(conversion.XAxisAbscissa)},{Optional(conversion.XAxisOrdinate)},{Optional(conversion.Scale)}");
    }

    private static string? MapConversionWriteProblem(IfcMapConversion conversion)
    {
        if (string.IsNullOrEmpty(conversion.TargetCrs?.Name)) return "the target must be a named IfcProjectedCRS";
        if (conversion.TargetCrs.MapUnit is { } unit && !Enum.IsDefined(unit)) return "the map unit is not supported";
        if (!double.IsFinite(conversion.Eastings) || !double.IsFinite(conversion.Northings) || !double.IsFinite(conversion.OrthogonalHeight))
            return "the map offsets must be finite";
        double? x = conversion.XAxisAbscissa, y = conversion.XAxisOrdinate;
        if ((x is double a && !double.IsFinite(a)) || (y is double b && !double.IsFinite(b)) || HasZeroMapAxis(x, y))
            return "the map axis direction must be finite and nonzero";
        double scale = conversion.Scale ?? 1;
        return !double.IsFinite(scale) || scale <= 0 ? "the scale must be finite and positive" : null;
    }

    private static bool HasZeroMapAxis(double? x, double? y) =>
        (x.HasValue || y.HasValue) && x.GetValueOrDefault() == 0 && y.GetValueOrDefault() == 0;
}
