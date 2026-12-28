using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    /// <summary>
    /// Reads an IfcPolygonalBoundedHalfSpace: the base plane in object coordinates, and a closed 2D boundary in the XY
    /// plane of its Position. Returns null when the boundary is not an IfcPolyline or a linear IfcIndexedPolyCurve.
    /// </summary>
    private static IfcPolygonalBoundedHalfSpace? ParsePolygonalBoundedHalfSpace(GeometryReadContext ctx, StepEntity entity)
    {
        var step = ctx.Step;
        if (ParseHalfSpaceSolid(step, entity.Id) is not { } halfSpace
            || step.Find(entity.GetTokenRef(2)) is not { } position
            || !position.Type.Equals("IFCAXIS2PLACEMENT3D", StringComparison.OrdinalIgnoreCase)
            || ReadBoundary2D(ctx, step.Find(entity.GetTokenRef(3)), out bool closed2D) is not { Count: >= 3 } boundary)
            return null;

        var frame = ParseAxis2Placement(step, position.Id, preserveExplicitReference: true);
        var planePosition = FindBaseSurfacePlacement(step, entity.GetTokenRef(0));
        return new IfcPolygonalBoundedHalfSpace(halfSpace, frame, boundary)
        {
            HasClosed2DSource = closed2D,
            HasValidSourceFrame = IsValidAxis2Placement3D(step, position)
                && IsValidAxis2Placement3D(step, planePosition)
                && HasNonPerpendicularAxes(step, position, planePosition!, frame.Z, halfSpace.BaseSurface.Normal),
        };
    }

    private static bool HasNonPerpendicularAxes(StepFile step, StepEntity position, StepEntity plane,
        IfcVector3 axis, IfcVector3 normal)
    {
        // Normalization can round an exact zero dot product away from zero, or lose a small nonzero one.
        if (Math.Abs(IfcVector3.Dot(axis, normal)) >= 1e-5) return true;
        return ReadPlacementRatios(step.Find(position.GetTokenRef(1))) is { } a
            && ReadPlacementRatios(step.Find(plane.GetTokenRef(1))) is { } b
            && a.X.Multiply(b.X).Add(a.Y.Multiply(b.Y)) is { } xy
            && xy.Add(a.Z.Multiply(b.Z)) is { Significand.IsZero: false };
    }

    /// <summary>
    /// Checks a stored IfcAxis2Placement3D strictly: the location and directions need three finite components, and
    /// the optional directions must be either two valid, non-parallel direction references or two explicit '$' tokens.
    /// </summary>
    private static bool IsValidAxis2Placement3D(StepFile step, StepEntity? ent)
    {
        if (ent is null || !ent.Type.Equals("IFCAXIS2PLACEMENT3D", StringComparison.OrdinalIgnoreCase)) return false;
        if (step.Find(ent.GetTokenRef(0)) is not { } point
            || !point.Type.Equals("IFCCARTESIANPOINT", StringComparison.OrdinalIgnoreCase)
            || !TryReadVector(point, out _)) return false;

        bool axisOmitted = IsNullToken(ent.GetToken(1));
        bool referenceOmitted = IsNullToken(ent.GetToken(2));
        if (axisOmitted || referenceOmitted) return axisOmitted && referenceOmitted;

        var axisEntity = step.Find(ent.GetTokenRef(1));
        var referenceEntity = step.Find(ent.GetTokenRef(2));
        if (ReadDirection(axisEntity) is not { } axis || ReadDirection(referenceEntity) is not { } reference)
            return false;
        var cross = IfcVector3.Cross(axis, reference);
        if (cross.Length >= 1e-5) return true;
        return ReadPlacementCross(axisEntity, referenceEntity!) is { } precise && precise != IfcVector3.Zero;

        static IfcVector3? ReadDirection(StepEntity? direction) =>
            direction is not null && direction.Type.Equals("IFCDIRECTION", StringComparison.OrdinalIgnoreCase)
            && TryReadVector(direction, out var ratios) ? NormalizeDirection(ratios) : null;
    }

    private static StepEntity? FindBaseSurfacePlacement(StepFile step, int? baseSurfaceId) =>
        step.Find(baseSurfaceId) is { } surface && surface.Type.Equals("IFCPLANE", StringComparison.OrdinalIgnoreCase)
            ? step.Find(surface.GetTokenRef(0)) : null;

    private static bool TryReadVector(StepEntity entity, out IfcVector3 vector)
    {
        vector = default;
        if (ReadHalfSpaceList(entity.GetToken(0)) is not { Count: 3 } values) return false;
        if (!TryReadComponent(values[0], out double x)
            || !TryReadComponent(values[1], out double y)
            || !TryReadComponent(values[2], out double z)) return false;
        vector = new IfcVector3(x, y, z);
        return true;
    }

    private static bool TryReadComponent(string raw, out double value) =>
        double.TryParse(StepWriter.TrimSeparators(raw), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value);

    private static bool IsNullToken(ReadOnlySpan<char> token) => token.Length == 1 && token[0] == '$';

    private static List<string>? ReadHalfSpaceList(ReadOnlySpan<char> raw)
    {
        raw = StepWriter.TrimSeparators(raw);
        if (raw.Length < 2 || raw[0] != '(' || raw[^1] != ')') return null;
        var inner = StepWriter.TrimSeparators(raw[1..^1]);
        return inner.EndsWith(",", StringComparison.Ordinal) ? null : StepEntity.ParseArguments(inner.ToString());
    }

    /// <param name="closed2D">True when the curve is continuous, ends where it starts and has only 2D points.</param>
    private static List<IfcVector3>? ReadBoundary2D(GeometryReadContext ctx, StepEntity? curve, out bool closed2D)
    {
        closed2D = false;
        if (curve is null) return null;
        var points = new List<IfcVector3>();
        bool planar = true, continuous = true;
        if (curve.Type.Equals("IFCPOLYLINE", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadHalfSpaceList(curve.GetToken(0)) is not { Count: >= 3 } references) return null;
            foreach (string item in references)
            {
                var token = StepWriter.TrimSeparators(item);
                if (token.IsEmpty || token[0] != '#' || !int.TryParse(token[1..], NumberStyles.None,
                    CultureInfo.InvariantCulture, out int id) || id <= 0) return null;
                var point = ctx.Step.Find(id);
                if (point is null || !point.Type.Equals("IFCCARTESIANPOINT", StringComparison.OrdinalIgnoreCase)
                    || ReadCoordinates(point.GetToken(0), ref planar) is not { } xy) return null;
                points.Add(xy);
            }
            closed2D = planar && points[0] == points[^1];
            return points;
        }

        if (!curve.Type.Equals("IFCINDEXEDPOLYCURVE", StringComparison.OrdinalIgnoreCase)
            || ctx.Step.Find(curve.GetTokenRef(0)) is not { } list
            || !list.Type.Equals("IFCCARTESIANPOINTLIST2D", StringComparison.OrdinalIgnoreCase)
            || ReadHalfSpaceList(list.GetToken(0)) is not { } tuples) return null;

        ctx.ChargeVertices(tuples.Count);
        var coordinates = new IfcVector3[tuples.Count];
        for (int i = 0; i < tuples.Count; i++)
        {
            if (ReadCoordinates(tuples[i], ref planar) is not { } xy) return null;
            coordinates[i] = xy;
        }

        var segmentToken = curve.GetToken(1);
        if (IsNullToken(segmentToken))
        {
            points.AddRange(coordinates);
            closed2D = planar && points.Count > 0 && points[0] == points[^1];
            return points;
        }

        // Only straight segments: arcs (IfcArcIndex) are not sampled here.
        if (ReadHalfSpaceList(segmentToken) is not { } segments) return null;
        int firstIndex = 0, lastIndex = 0;
        bool anySegment = false, validSegments = true;
        foreach (string item in segments)
        {
            const string lineIndex = "IFCLINEINDEX";
            var segment = StepWriter.TrimSeparators(item);
            if (!segment.StartsWith(lineIndex, StringComparison.OrdinalIgnoreCase)) return null;
            if (ReadHalfSpaceList(segment[lineIndex.Length..]) is not { Count: 1 } wrapper
                || ReadHalfSpaceList(wrapper[0]) is not { } members) return null;
            var indices = new List<int>();
            foreach (string token in members)
            {
                if (!int.TryParse(StepWriter.TrimSeparators(token), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
                    || index <= 0 || index > coordinates.Length) return null;
                indices.Add(index);
            }
            // The Consecutive rule joins segments by point index, and requires at least two indices per segment.
            if (indices.Count < 2) validSegments = false;
            if (indices.Count > 0)
            {
                if (!anySegment) firstIndex = indices[0];
                else if (indices[0] != lastIndex) continuous = false;
                lastIndex = indices[^1];
                anySegment = true;
            }
            // Consecutive segments share their end points; the ring builder drops the repeats.
            foreach (int index in indices) points.Add(coordinates[index - 1]);
        }
        closed2D = planar && continuous && validSegments && anySegment && firstIndex == lastIndex;
        return points;

        // Reads "(x,y)" or "(x,y,z)" and keeps x and y; a third value clears planar.
        static IfcVector3? ReadCoordinates(ReadOnlySpan<char> raw, ref bool planar)
        {
            if (ReadHalfSpaceList(raw) is not { Count: 2 or 3 } values
                || !TryReadComponent(values[0], out double x) || !TryReadComponent(values[1], out double y)
                || (values.Count == 3 && !TryReadComponent(values[2], out _))) return null;
            planar &= values.Count == 2;
            return new IfcVector3(x, y, 0);
        }
    }
}
