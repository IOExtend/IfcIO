using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static IfcArbitraryProfileDefWithVoids? ParseProfileWithVoids(GeometryReadContext ctx, StepEntity entity, string name)
    {
        if (!string.Equals(entity.GetRaw(0), ".AREA.", StringComparison.OrdinalIgnoreCase)) return null;

        int remaining = IfcFaceTriangulator.MaxFaceVertices;
        if (ReadClosedProfileRing(ctx, entity.GetRef(2), ref remaining) is not { } outer ||
            entity.GetTokenRefList(3, requireAll: true) is not { Count: > 0 } innerRefs)
            return null;

        var holes = new List<List<IfcVector3>>();
        foreach (int id in innerRefs)
        {
            if (ReadClosedProfileRing(ctx, id, ref remaining) is not { } hole) return null;
            holes.Add(hole);
        }
        var profile = new IfcArbitraryProfileDefWithVoids(outer, holes, name);
        return profile.TriangulatedCap is not null ? profile : null;
    }

    private static List<IfcVector3>? ReadClosedProfileRing(GeometryReadContext ctx, int? id, ref int remaining)
    {
        var curve = ctx.Step.Find(id);
        if (curve is null || !curve.Type.Equals("IFCINDEXEDPOLYCURVE", StringComparison.OrdinalIgnoreCase))
            return ReadClosedProfilePolyline(ctx.Step, id, ref remaining);

        var selfIntersect = curve.GetToken(2);
        if (ctx.Schema == IfcSchema.Ifc2x3 || (!selfIntersect.SequenceEqual("$") && !selfIntersect.Equals(".F.", StringComparison.OrdinalIgnoreCase)) ||
            ReadCartesianPointList(ctx, curve.GetTokenRef(0), is2D: true) is not { Length: >= 3 } points ||
            ReadIndexedLinearCurve(curve, points, closeRing: true, maxPoints: remaining + 1) is not { Count: >= 4 } ring ||
            ring.Count - 1 > remaining)
            return null;

        ring.RemoveAt(ring.Count - 1);
        remaining -= ring.Count;
        return ring;
    }

    // Join only straight 2D spans, without closing a gap or approximating an unsupported parent curve.
    private static List<IfcVector3>? ReadCompositeProfileRing(StepFile step, StepEntity curve)
    {
        int remainingEdges = IfcFaceTriangulator.MaxFaceVertices;
        var selfIntersect = curve.GetToken(1);
        if ((!selfIntersect.Equals(".F.", StringComparison.OrdinalIgnoreCase) &&
             !selfIntersect.Equals(".U.", StringComparison.OrdinalIgnoreCase)) ||
            ReadCompleteRefs(curve, 0) is not { Count: > 0 } segments || segments.Count > remainingEdges)
            return null;

        var ring = new List<IfcVector3>();
        foreach (int id in segments)
        {
            if (step.Find(id) is not { } segment || !IsEntity(segment, "IFCCOMPOSITECURVESEGMENT") ||
                step.Find(segment.GetTokenRef(2)) is not { } parent || !IsEntity(parent, "IFCPOLYLINE") ||
                ReadCompleteRefs(parent, 0) is not { Count: >= 2 } points || points.Count - 1 > remainingEdges)
                return null;

            var transition = segment.GetToken(0);
            if (!transition.Equals(".CONTINUOUS.", StringComparison.OrdinalIgnoreCase) &&
                !transition.Equals(".CONTSAMEGRADIENT.", StringComparison.OrdinalIgnoreCase) &&
                !transition.Equals(".CONTSAMEGRADIENTSAMECURVATURE.", StringComparison.OrdinalIgnoreCase))
                return null;
            var sense = segment.GetToken(1);
            bool forward = sense.Equals(".T.", StringComparison.OrdinalIgnoreCase);
            if (!forward && !sense.Equals(".F.", StringComparison.OrdinalIgnoreCase)) return null;

            remainingEdges -= points.Count - 1;
            for (int i = 0; i < points.Count; i++)
            {
                if (ReadProfileVector(step.Find(points[forward ? i : points.Count - 1 - i]),
                        "IFCCARTESIANPOINT", dimensions: 2) is not { } point)
                    return null;
                if (i == 0 && ring.Count > 0)
                {
                    if (ring[^1] != point) return null;
                    continue;
                }
                if (ring.Count > 0 && ring[^1] == point) return null;
                ring.Add(point);
            }
        }

        if (ring.Count < 4 || ring[0] != ring[^1] ||
            IfcFaceTriangulator.Triangulate(ring.GetRange(0, ring.Count - 1),
                [new(Enumerable.Range(0, ring.Count - 1).ToArray(), true)], strictPolygon: true) is null)
            return null;
        return ring;
    }

    // Only replace a composite by its basis conic if the arcs join and traverse that conic exactly once.
    private static StepEntity? ReadCompositeProfileConic(GeometryReadContext ctx, StepEntity curve)
    {
        var selfIntersect = curve.GetToken(1);
        if ((!selfIntersect.Equals(".F.", StringComparison.OrdinalIgnoreCase) &&
             !selfIntersect.Equals(".U.", StringComparison.OrdinalIgnoreCase)) ||
            ReadCompleteRefs(curve, 0) is not { Count: >= 2 and <= IfcFaceTriangulator.MaxFaceVertices } segments)
            return null;

        StepEntity? basis = null;
        IfcTransform frame = default;
        double axis1 = 0, axis2 = 0, firstStart = 0, previousEnd = 0;
        // Cartesian trims use atan2, and parameter trims may be in a converted angle unit.
        // Compare the joins modulo a turn without snapping the directed spans.
        const double angularTolerance = 1e-9;
        bool increasing = false;
        double totalSpan = 0;
        for (int i = 0; i < segments.Count; i++)
        {
            if (ctx.Step.Find(segments[i]) is not { } segment || !IsEntity(segment, "IFCCOMPOSITECURVESEGMENT") ||
                ctx.Step.Find(segment.GetTokenRef(2)) is not { } arc || !IsEntity(arc, "IFCTRIMMEDCURVE") ||
                arc.GetTokenRef(0) is not int basisId || !TrySense(segment, 1, out bool sameSense) ||
                !TrySense(arc, 3, out bool agrees)) return null;
            var transition = segment.GetToken(0);
            if (!transition.Equals(".CONTINUOUS.", StringComparison.OrdinalIgnoreCase) &&
                !transition.Equals(".CONTSAMEGRADIENT.", StringComparison.OrdinalIgnoreCase) &&
                !transition.Equals(".CONTSAMEGRADIENTSAMECURVATURE.", StringComparison.OrdinalIgnoreCase)) return null;

            bool forward = sameSense == agrees;
            if (basis is null)
            {
                basis = ctx.Step.Find(basisId);
                if (basis is null || (!IsEntity(basis, "IFCCIRCLE") && !IsEntity(basis, "IFCELLIPSE")) ||
                    !HasValidCompositePlacement(ctx.Step, basis, 0, dimensions: 2, allowOmitted: false)) return null;
                axis1 = basis.GetTokenReal(1) ?? 0;
                axis2 = IsEntity(basis, "IFCCIRCLE") ? axis1 : basis.GetTokenReal(2) ?? 0;
                if (!Positive(axis1) || !Positive(axis2)) return null;
                frame = ParseAxis2Placement(ctx.Step, basis.GetTokenRef(0));
                increasing = forward;
            }
            else
            {
                if (forward != increasing) return null;
                // Separate records may describe the same conic. Keep the parameter axes as well as
                // the radii and centre: a rotated circle has the same locus but different trims.
                if (basisId != basis.Id &&
                    (ctx.Step.Find(basisId) is not { } other || !IsEntity(other, basis.Type) ||
                     other.GetTokenReal(1) != axis1 || (!IsEntity(basis, "IFCCIRCLE") && other.GetTokenReal(2) != axis2) ||
                     !HasValidCompositePlacement(ctx.Step, other, 0, dimensions: 2, allowOmitted: false) ||
                     ParseAxis2Placement(ctx.Step, other.GetTokenRef(0)) != frame)) return null;
            }

            var preference = arc.GetToken(4);
            bool pointFirst = preference.Equals(".CARTESIAN.", StringComparison.OrdinalIgnoreCase);
            if (!pointFirst && !preference.Equals(".PARAMETER.", StringComparison.OrdinalIgnoreCase) &&
                !preference.Equals(".UNSPECIFIED.", StringComparison.OrdinalIgnoreCase)) return null;
            if (Angle(arc, sameSense ? 1 : 2, pointFirst) is not double start ||
                Angle(arc, sameSense ? 2 : 1, pointFirst) is not double end || start == end) return null;
            if (i == 0) firstStart = start;
            else if (!SameAngle(previousEnd, start)) return null;
            double span = increasing ? end - start : start - end;
            totalSpan += span > 0 ? span : span + Math.Tau;
            if (totalSpan > Math.Tau + angularTolerance) return null;
            previousEnd = end;
        }
        return SameAngle(previousEnd, firstStart) && Math.Abs(totalSpan - Math.Tau) <= angularTolerance ? basis : null;

        static bool SameAngle(double a, double b) => Math.Abs(Math.IEEERemainder(a - b, Math.Tau)) <= angularTolerance;

        double? Angle(StepEntity arc, int index, bool pointFirst)
        {
            if (ReadTrim(ctx, arc.GetToken(index), dimensions: 2) is not { } trim) return null;
            double angle;
            if (UsePoint(trim, pointFirst))
            {
                var offset = trim.Point!.Value - frame.Origin;
                double x = IfcVector3.Dot(offset, frame.X) / axis1;
                double y = IfcVector3.Dot(offset, frame.Y) / axis2;
                double squared = x * x + y * y;
                if (!double.IsFinite(squared) || Math.Abs(squared - 1) > 1e-12) return null;
                angle = Math.Atan2(y, x);
            }
            else angle = trim.Parameter!.Value * ctx.RadiansPerAngleUnit;
            if (!double.IsFinite(angle)) return null;
            angle = Math.IEEERemainder(angle, Math.Tau);
            return angle == Math.PI ? -Math.PI : angle;
        }

        static bool TrySense(StepEntity entity, int index, out bool forward)
        {
            var token = entity.GetToken(index);
            forward = token.Equals(".T.", StringComparison.OrdinalIgnoreCase);
            return forward || token.Equals(".F.", StringComparison.OrdinalIgnoreCase);
        }
    }

    // An ordinary sweep may have points with a third coordinate, as many files write them, and an outline without an area.
    // It has no mesh then, but a Boolean result keeps its operand and can be saved.
    private static List<IfcVector3>? ReadClosedProfilePolyline(StepFile step, int? id, ref int remaining, bool ordinarySweep = false)
    {
        int minimum = ordinarySweep ? 1 : 3;
        var curve = step.Find(id);
        if (curve is null || !curve.Type.Equals("IFCPOLYLINE", StringComparison.OrdinalIgnoreCase) ||
            ReadCompleteRefs(curve, 0) is not { } ids || ids.Count < minimum || ids.Count - 1 > remaining)
            return null;

        var points = new List<IfcVector3>(ids.Count);
        foreach (int pointId in ids)
        {
            var entity = step.Find(pointId);
            if ((ReadProfileVector(entity, "IFCCARTESIANPOINT", dimensions: 2) ??
                (ordinarySweep ? ReadProfileVector(entity, "IFCCARTESIANPOINT", dimensions: 3) : null)) is not { } point)
                return null;
            points.Add(new IfcVector3(point.X, point.Y, 0));
        }
        // An open polyline is closed by its first point, as IfcOpenShell reads it
        if (points.Count > 1 && points[0] == points[^1]) points.RemoveAt(points.Count - 1);
        if (points.Count < minimum || points.Count > remaining) return null;
        remaining -= points.Count;
        return points;
    }

    private static IfcVector3? ReadProfileVector(StepEntity? entity, string type, int dimensions)
    {
        if (entity is null || !entity.Type.Equals(type, StringComparison.OrdinalIgnoreCase)) return null;

        var aggregate = entity.GetToken(0);
        if (aggregate.Length < 2 || aggregate[0] != '(' || aggregate[^1] != ')') return null;
        var coordinates = aggregate[1..^1];
        Span<Range> components = stackalloc Range[4];
        double z = 0;
        return coordinates.Split(components, ',') == dimensions
            && TryCoordinate(coordinates[components[0]], out double x)
            && TryCoordinate(coordinates[components[1]], out double y)
            && (dimensions == 2 || TryCoordinate(coordinates[components[2]], out z))
            ? new IfcVector3(x, y, z)
            : null;

        static bool TryCoordinate(ReadOnlySpan<char> value, out double coordinate) =>
            double.TryParse(StepWriter.TrimSeparators(value), NumberStyles.Float, CultureInfo.InvariantCulture,
                out coordinate) && double.IsFinite(coordinate);
    }

    private static List<int>? ReadCompleteRefs(StepEntity record, int index)
    {
        var token = record.GetToken(index);
        if (token.Length < 2 || token[0] != '(' || token[^1] != ')') return null;
        var inner = StepWriter.TrimSeparators(token[1..^1]);
        var refs = record.GetTokenRefList(index);
        if ((!inner.IsEmpty && inner[^1] == ',') || StepEntity.ParseArguments(inner.ToString()).Count != refs.Count)
            return null;
        return refs;
    }
}
