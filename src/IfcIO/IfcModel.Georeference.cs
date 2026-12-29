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

    // Doubles are 7.5e-9 m apart at an easting with a zone prefix (3.3e7 m and more), so cancelling a rotated placement
    // there can miss by some 1e-8 m. A micrometre is above that and below anything a map position means.
    private const double MapToleranceMetres = 1e-6;
    private const double MapAxisTolerance = 1e-12;

    // Retain the original frame for the spatial placements, separately from the public map operation.
    private IfcTransform _mapConversionWorldFrame = IfcTransform.Identity;
    private (IfcMapConversion Source, IfcMapConversion Model)? _importedMapParameters;
    private IfcTransform? _mapSitePlacement, _mapBuildingPlacement;
    internal IfcVector3 MapSpatialOffset { get; set; }
    internal IReadOnlyList<string> OmittedMapOperations { get; set; } = [];

    private void SetImportedMapConversion(IfcMapConversion conversion, IfcTransform frame)
    {
        conversion.SetImportedContext(frame);
        if (!frame.IsExactIdentity && TryRebaseMap(conversion, IfcTransform.Identity) is { } rebased)
        {
            // Reuse the original ratios and offsets when only the CRS metadata (or nothing) was edited.
            // Composing a yaw and its inverse can otherwise change the last bits on each save.
            _importedMapParameters = (conversion, rebased.Copy());
            conversion = rebased;
        }
        MapConversion = conversion;
    }

    // Only read the operation of the project's 3D geometry context. Neither a missing MapUnit
    // nor an unfamiliar explicit unit justifies changing the coordinates of the named CRS.
    private IfcMapConversion? ReadMapConversion(StepFile step, int? contextId, double geometryScale,
        ICollection<string> warnings)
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

        IfcLengthUnit? mapUnit = null;
        (ImportedPropertyUnit Unit, double MetresPerUnit)? importedUnit = null;
        if (!crs.GetToken(6).SequenceEqual("$"))
        {
            int? unitId = crs.GetTokenRef(6);
            const string unsupportedUnit = "the explicit map unit is not a length unit with a supported conversion to metres";
            if (PositiveUnitFactor(step, step.Find(unitId), ".LENGTHUNIT.") is not double metresPerMapUnit)
                return Omit(unsupportedUnit);
            if (ToLengthUnit(metresPerMapUnit) is { } known && known.MetresPerUnit() == metresPerMapUnit)
                mapUnit = known;
            if (ReadImportedPropertyUnit(step, unitId, ".LENGTHUNIT.", Schema) is { } unit)
                importedUnit = (unit, metresPerMapUnit);
            else if (mapUnit is null)
                return Omit(unsupportedUnit);
        }

        double? x = ReadTokenReal(conversion, 5), y = ReadTokenReal(conversion, 6);
        double? storedScale = ReadTokenReal(conversion, 7);
        if ((x is null && !conversion.GetToken(5).SequenceEqual("$"))
            || (y is null && !conversion.GetToken(6).SequenceEqual("$")) || HasZeroMapAxis(x, y))
            return Omit("the map axis direction must be finite and nonzero");
        if (storedScale is null && !conversion.GetToken(7).SequenceEqual("$"))
            return Omit("the scale must be a finite number");
        double scale = (storedScale ?? 1.0) / geometryScale;
        if (!double.IsFinite(scale) || scale <= 0) return Omit("the normalized scale must be finite and positive");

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
                ImportedMapUnit = importedUnit,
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

    internal bool HasWritableMapConversion => Schema == IfcSchema.Ifc4 && MapConversion is { } conversion
        && MapConversionWriteProblem(conversion) is null;

    internal IfcMapConversion? MapConversionAfterRecentering(IfcVector3 offset, out IfcVector3 spatialOffset)
    {
        spatialOffset = MapSpatialOffset;
        if (Schema != IfcSchema.Ifc4) return null;
        var conversion = MapConversion;
        if (conversion is not null && MapConversionWriteProblem(conversion) is not null) conversion = null;
        // A conversion assigned after the reset must see the same coordinates as the moved bodies.
        if (conversion is not null || _mapSitePlacement.HasValue || _mapBuildingPlacement.HasValue ||
            Storeys.Any(storey => storey.ImportedMapPlacement.HasValue))
        {
            spatialOffset += offset;
            if (!IsFiniteMapVector(spatialOffset))
                throw new InvalidDataException("Cannot recenter the retained spatial placements: the shift overflows.");
        }
        if (conversion is null) return null;
        // The point moved by +offset. Move its image back by the same vector expressed in map axes and units.
        var offsets = conversion.Offsets - conversion.ToMapVector(offset);
        if (!double.IsFinite(offsets.X) || !double.IsFinite(offsets.Y) || !double.IsFinite(offsets.Z))
            throw new InvalidDataException("Cannot recenter the model without overflowing the map conversion offsets.");
        var moved = conversion.Copy();
        moved.Offsets = offsets;
        CheckRecenteredMapDatums(conversion, moved, spatialOffset, offset);
        return moved;
    }

    private void CheckRecenteredMapDatums(IfcMapConversion before, IfcMapConversion after,
        IfcVector3 spatialOffset, IfcVector3 offset)
    {
        var oldContext = GetWrittenMapFrame(before, out var oldMap);
        var newContext = GetWrittenMapFrame(after, out var newMap);
        var oldRoot = MapSpatialRootPlacements(oldContext, MapSpatialOffset);
        var newRoot = MapSpatialRootPlacements(newContext, spatialOffset);
        var oldSite = MapPlacementAsWritten(oldRoot.Site);
        var newSite = MapPlacementAsWritten(newRoot.Site);
        var oldBuilding = MapPlacementAsWritten(oldRoot.Building);
        var newBuilding = MapPlacementAsWritten(newRoot.Building);
        if (WritesSite && !BuildingOutsideSite)
        {
            oldBuilding = oldSite.Multiply(oldBuilding);
            newBuilding = newSite.Multiply(newBuilding);
        }
        double tolerance = MapTolerance(after.TargetCrs);

        // These placements are already in IFC placement coordinates. Only the map's WCS is
        // inverted here, not the separate transformation from placement to model coordinates.
        var oldProjection = oldMap!.Copy();
        var newProjection = newMap!.Copy();
        oldProjection.UsePlacementCoordinates(oldContext);
        newProjection.UsePlacementCoordinates(newContext);
        void Check(string datum, IfcVector3 oldOrigin, IfcVector3 newOrigin)
        {
            if (!MapVectorsMatch(oldProjection.ToMapCoordinates(oldOrigin), newProjection.ToMapCoordinates(newOrigin), tolerance))
                throw new InvalidDataException($"Cannot recenter without moving the projected {datum} datum.");
        }

        if (WritesSite) Check("site", oldSite.Origin, newSite.Origin);
        Check("building", oldBuilding.Origin, newBuilding.Origin);
        foreach (var storey in Storeys)
        {
            var oldLocal = MapStoreyLocalPlacement(storey, oldRoot.UnshiftedBuilding, oldContext);
            var newLocal = MapStoreyLocalPlacement(storey, newRoot.UnshiftedBuilding, newContext);
            Check($"storey '{storey.Name}'", oldBuilding.Apply(oldLocal.Origin), newBuilding.Apply(newLocal.Origin));
        }
        foreach (var port in AllPorts)
        {
            if (!port.HasPlacement) continue;
            var position = port.Position + offset;
            if (!IsFiniteMapVector(position))
                throw new InvalidDataException($"Cannot recenter port '{port.Name}': its position overflows.");
            // Port positions are in model coordinates, so use the written operations with their source frames.
            if (!MapVectorsMatch(oldMap.ToMapCoordinates(port.Position), newMap.ToMapCoordinates(position), tolerance))
                throw new InvalidDataException($"Cannot recenter without moving the projected position of port '{port.Name}'.");
        }
    }

    // Spatial placements are composed without the WCS so a small local datum is not rounded away by a large WCS origin.
    private void ReadMapSpatialPlacements(StepFile step, int? siteId, int? buildingId,
        Dictionary<int, IfcBuildingStorey> storeys, double geometryScale, ICollection<string>? warnings)
    {
        var placements = new Dictionary<int, (IfcTransform World, bool Complete)>();
        IfcTransform? Placement(StepEntity? spatial)
        {
            if (spatial is null || spatial.GetToken(5).SequenceEqual("$")) return null;
            var frame = spatial.GetTokenRef(5) is int id
                ? ResolveObjectPlacement(step, Schema, IfcTransform.Identity, placements, id,
                    omitUnsupportedPlacements: true, requireComplete: true) : null;
            if (frame is { } value && IsFiniteMapVector(value.Origin * geometryScale))
                return value with { Origin = value.Origin * geometryScale };
            warnings?.Add($"The mapped spatial placement of {spatial.Type} #{spatial.Id} was omitted: it cannot be resolved.");
            return null;
        }

        _mapSitePlacement = Placement(step.Find(siteId));
        _mapBuildingPlacement = Placement(step.Find(buildingId));
        foreach (var (id, storey) in storeys)
            storey.ImportedMapPlacement = Placement(step.Find(id));
    }

    private bool MappedBuildingUnderSite => WritesSite && !BuildingOutsideSite;

    private (IfcTransform Site, IfcTransform Building, IfcTransform UnshiftedBuilding, IfcVector3 Shift) MapSpatialRootPlacements(
        IfcTransform context, IfcVector3 spatialOffset)
    {
        var site = MapSpatialPlacement(_mapSitePlacement, IfcTransform.Identity, context);
        bool buildingUnderSite = MappedBuildingUnderSite;
        var building = MapSpatialPlacement(_mapBuildingPlacement, buildingUnderSite ? site : IfcTransform.Identity, context);
        var shiftInContext = MapPlacementRelativeTo(context with { Origin = IfcVector3.Zero },
            IfcTransform.Translation(spatialOffset)).Origin;
        // Shift each root datum once; children follow through their local placements.
        var buildingLocal = buildingUnderSite ? MapPlacementRelativeTo(site, building)
            : building with { Origin = building.Origin + shiftInContext };
        return (site with { Origin = site.Origin + shiftInContext }, buildingLocal, building, shiftInContext);
    }

    private IfcTransform MapStoreyLocalPlacement(IfcBuildingStorey storey, IfcTransform building, IfcTransform context) =>
        MapPlacementRelativeTo(building, MapSpatialPlacement(storey.ImportedMapPlacement, building, context));

    private IfcTransform MapSpatialPlacement(IfcTransform? placement, IfcTransform fallback, IfcTransform context)
    {
        if (placement is not { } local) return fallback;
        var source = _mapConversionWorldFrame;
        if (source == context) return local;
        // Work from the difference of the context origins rather than adding and subtracting a large datum.
        return MapPlacementRelativeTo(context with { Origin = IfcVector3.Zero }, new IfcTransform(
            source.ApplyVector(local.X), source.ApplyVector(local.Y), source.ApplyVector(local.Z),
            source.ApplyVector(local.Origin) + (source.Origin - context.Origin)));
    }

    private static IfcTransform MapPlacementRelativeTo(IfcTransform parent, IfcTransform child)
    {
        IfcVector3 Project(IfcVector3 vector) => new(IfcVector3.Dot(parent.X, vector), IfcVector3.Dot(parent.Y, vector),
            IfcVector3.Dot(parent.Z, vector));
        var origin = Project(child.Origin - parent.Origin);
        return parent.X == child.X && parent.Y == child.Y && parent.Z == child.Z
            ? IfcTransform.Translation(origin) : new IfcTransform(Project(child.X), Project(child.Y), Project(child.Z), origin);
    }

    private static bool IsFiniteMapVector(IfcVector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static IfcTransform MapPlacementAsWritten(IfcTransform frame)
    {
        if (frame.IsExactIdentity) return frame;
        // Round-trip REALs retain the origin and direction ratios. As for an explicit 3D placement on
        // import, normalize the ratios and reconstruct the axes rather than using the supplied Y.
        var z = NormalizeDirection(frame.Z) ?? IfcVector3.UnitZ;
        var reference = NormalizeDirection(frame.X) ?? IfcVector3.Zero;
        var x = NormalizeDirection(IfcVector3.Cross(z, reference)) is { } y
            ? IfcVector3.Cross(y, z).Normalized() : FirstProjAxis(z, null);
        return new IfcTransform(x, IfcVector3.Cross(z, x), z, frame.Origin);
    }

    private static bool MapVectorsMatch(IfcVector3 first, IfcVector3 second, double tolerance) =>
        Math.Abs(first.X - second.X) <= tolerance && Math.Abs(first.Y - second.Y) <= tolerance
        && Math.Abs(first.Z - second.Z) <= tolerance;

    // With an omitted unit the CRS determines the unit; do not assume it is the project unit.
    private static double MapTolerance(IfcProjectedCrs crs) => MapToleranceMetres / (crs.MetresPerMapUnit ?? 1.0);

    private static void CheckWrittenMapDatum(IfcTransform intended, IfcTransform written, IfcVector3 shift,
        IfcMapConversion conversion, string datum)
    {
        // Compare in context coordinates so a large projected offset cannot hide a lost local datum.
        var origin = intended.Origin + shift;
        double tolerance = MapTolerance(conversion.TargetCrs) / (conversion.Scale ?? 1);
        if (!IsFiniteMapVector(origin) || !IsFiniteMapVector(written.Origin)
            || !MapVectorsMatch(origin, written.Origin, tolerance)
            || !MapVectorsMatch(intended.X, written.X, MapAxisTolerance)
            || !MapVectorsMatch(intended.Y, written.Y, MapAxisTolerance)
            || !MapVectorsMatch(intended.Z, written.Z, MapAxisTolerance))
            throw new InvalidDataException($"Cannot write the georeferenced {datum} placement without moving its datum or axes.");
    }

    private static int WriteMapPlacement(StepWriter w, IfcTransform frame, int identityPlacement)
    {
        if (frame.IsExactIdentity) return identityPlacement;
        var origin = frame.Origin;
        if (!IsFiniteMapVector(origin) || !IsFiniteMapVector(frame.Z) || !IsFiniteMapVector(frame.X))
            throw new InvalidDataException("Cannot write a georeferenced placement with non-finite coordinates or directions.");
        int point = w.Add("IFCCARTESIANPOINT", StepWriter.List(StepWriter.RealRoundTrip(origin.X),
            StepWriter.RealRoundTrip(origin.Y), StepWriter.RealRoundTrip(origin.Z)));
        return w.Add("IFCAXIS2PLACEMENT3D", $"{StepWriter.Ref(point)},"
            + $"{StepWriter.Ref(WriteDirection(w, frame.Z, preservePrecision: true))},{StepWriter.Ref(WriteDirection(w, frame.X, preservePrecision: true))}");
    }

    // Shapes are already in model coordinates. Cancel the written context and spatial frames only on products.
    private IfcTransform GetWrittenMapFrame(IfcMapConversion? map, out IfcMapConversion? conversion)
    {
        conversion = map;
        if (Schema != IfcSchema.Ifc4 || conversion is null)
            return IfcTransform.Identity;

        // An explicit imported anchor is the composition of its own WCS with itself, not
        // the receiving model's context. Keep that WCS when the operation is assigned elsewhere.
        if (!conversion.Frame.IsExactIdentity)
            return conversion.ImportedContext
                ?? throw new InvalidDataException("Cannot write an explicit map source frame without its original context.");

        var frame = _mapConversionWorldFrame;
        // A replacement map acts on model coordinates. For a formerly tilted context, keep its datum
        // but use horizontal axes so an IFC4 map conversion can express the newly assigned operation.
        if (frame.Z != IfcVector3.UnitZ)
            frame = IfcTransform.Translation(frame.Origin);
        if (_importedMapParameters is { } imported && imported.Model.Scale == conversion.Scale
            && SameMapParameters(imported.Model, conversion))
        {
            var crs = conversion.TargetCrs;
            conversion = imported.Source.Copy();
            conversion.TargetCrs = crs;
            return _mapConversionWorldFrame;
        }
        var anchor = frame.Multiply(frame);
        if (anchor == conversion.Frame && frame == _mapConversionWorldFrame) return frame;
        if (TryRebaseMap(conversion, anchor) is { } rebased)
        {
            conversion = rebased;
            return frame;
        }
        // A model-space operation can still be written against an identity WCS if rebasing it would lose the datum.
        return IfcTransform.Identity;
    }

    internal void CopyMapConversionFrom(IfcModel source)
    {
        MapConversion = source.MapConversion?.Copy();
        _mapConversionWorldFrame = source._mapConversionWorldFrame;
        _importedMapParameters = source._importedMapParameters;
        _mapSitePlacement = source._mapSitePlacement;
        _mapBuildingPlacement = source._mapBuildingPlacement;
        MapSpatialOffset = source.MapSpatialOffset;
    }

    internal IfcTransform? MapStoreyPlacementFrom(IfcModel source, IfcBuildingStorey storey)
    {
        // A storey that no file names or places, such as the one given to a file without storeys, has no datum of its own.
        if (MapConversion is null || (storey.GlobalId is null && storey.ImportedMapPlacement is null)) return null;
        var frame = storey.ImportedMapPlacement ?? source._mapBuildingPlacement
            ?? (source.MappedBuildingUnderSite ? source._mapSitePlacement : null) ?? IfcTransform.Identity;
        // Merge has already checked that the source context axes and units match.
        var offset = MapPlacementRelativeTo(_mapConversionWorldFrame with { Origin = IfcVector3.Zero },
            IfcTransform.Translation(source.MapSpatialOffset - MapSpatialOffset)).Origin;
        return frame with { Origin = frame.Origin + offset };
    }

    // A storey without a datum goes with any placement. Files can split one frame differently between the site, the
    // building and the storey, which leaves rounding differences.
    internal bool IsSameMapPlacement(IfcTransform? first, IfcTransform? second) =>
        first is not { } a || second is not { } b
        || (MapVectorsMatch(a.Origin, b.Origin, MapToleranceMetres / LengthUnit.MetresPerUnit())
            && MapVectorsMatch(a.X, b.X, 1e-9) && MapVectorsMatch(a.Y, b.Y, 1e-9) && MapVectorsMatch(a.Z, b.Z, 1e-9));

    internal bool HasSameMapFrame(IfcModel other)
    {
        if (MapConversion is not { } a) return other.MapConversion is null;
        double frameTolerance = MapToleranceMetres / LengthUnit.MetresPerUnit();
        if (other.MapConversion is not { } b || LengthUnit != other.LengthUnit
            || !MapFramesMatch(_mapConversionWorldFrame, other._mapConversionWorldFrame, frameTolerance)) return false;
        var crsA = a.TargetCrs;
        var crsB = b.TargetCrs;
        return crsA.Name == crsB.Name && crsA.GeodeticDatum == crsB.GeodeticDatum && crsA.VerticalDatum == crsB.VerticalDatum
            && SameMapProjection(crsA, crsB)
            && EffectiveMapUnit(crsA) == EffectiveMapUnit(crsB)
            && IsSameMapOperation(a, b, MapTolerance(crsA), frameTolerance);
    }

    private static bool MapFramesMatch(IfcTransform a, IfcTransform b, double originTolerance) =>
        MapVectorsMatch(a.Origin, b.Origin, originTolerance) && MapVectorsMatch(a.X, b.X, MapAxisTolerance)
        && MapVectorsMatch(a.Y, b.Y, MapAxisTolerance) && MapVectorsMatch(a.Z, b.Z, MapAxisTolerance);

    private static bool SameMapProjection(IfcProjectedCrs first, IfcProjectedCrs second)
    {
        if (first.MapProjection == second.MapProjection && first.MapZone == second.MapZone) return true;
        if (!TryGetWgs84UtmCode(first.Name, out int code)) return false;
        string zoneNumber = (code % 100).ToString(CultureInfo.InvariantCulture);
        string zoneWithHemisphere = zoneNumber + (code < 32700 ? "N" : "S");
        return IsRedundant(first) && IsRedundant(second);

        bool IsRedundant(IfcProjectedCrs crs) =>
            (crs.MapProjection is null || string.Equals(crs.MapProjection, "UTM", StringComparison.OrdinalIgnoreCase))
            && (crs.MapZone is null || crs.MapZone == zoneNumber
                || string.Equals(crs.MapZone, zoneWithHemisphere, StringComparison.OrdinalIgnoreCase));
    }

    private static double? EffectiveMapUnit(IfcProjectedCrs crs) =>
        crs.MetresPerMapUnit ?? (TryGetWgs84UtmCode(crs.Name, out _) ? 1.0 : null);

    // EPSG WGS 84 / UTM zones 1–60 (north and south) have metre axes.
    private static bool TryGetWgs84UtmCode(string name, out int code)
    {
        code = 0;
        return name is { Length: 10 } && name.StartsWith("EPSG:", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out code)
            && code is (>= 32601 and <= 32660) or (>= 32701 and <= 32760);
    }

    // Compares what two operations do; SameMapParameters below also sees how they are written, to find an edit.
    private static bool IsSameMapOperation(IfcMapConversion a, IfcMapConversion b, double tolerance, double frameTolerance)
    {
        var (ax, ay) = a.MapAxis;
        var (bx, by) = b.MapAxis;
        double scaleA = a.Scale ?? 1, scaleB = b.Scale ?? 1;
        return MapFramesMatch(a.Frame, b.Frame, frameTolerance) && MapVectorsMatch(a.Offsets, b.Offsets, tolerance)
            && Math.Abs(ax - bx) <= MapAxisTolerance && Math.Abs(ay - by) <= MapAxisTolerance
            && Math.Abs(scaleA - scaleB) <= Math.Abs(scaleA) * 1e-12;
    }

    private static bool SameMapParameters(IfcMapConversion a, IfcMapConversion b) =>
        a.Frame == b.Frame && a.Offsets == b.Offsets
            && a.XAxisAbscissa == b.XAxisAbscissa && a.XAxisOrdinate == b.XAxisOrdinate
            && (a.Scale ?? 1) == (b.Scale ?? 1);

    private static IfcMapConversion? TryRebaseMap(IfcMapConversion conversion, IfcTransform frame)
    {
        if (conversion.Frame.Z != frame.Z || !IsFiniteMapVector(conversion.Frame.Origin) || !IsFiniteMapVector(frame.Origin)
            || MapConversionWriteProblem(conversion) is not null) return null;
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
        string mapUnit = crs.ImportedMapUnit is { } imported ? WriteImportedPropertyUnit(w, imported.Unit)
            : crs.MapUnit is { } unit ? StepWriter.Ref(WriteLengthUnit(w, unit)) : "$";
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
