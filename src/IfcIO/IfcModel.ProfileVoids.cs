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
            ReadCompleteRefs(entity, 3) is not { Count: > 0 } innerRefs)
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

        if (ctx.Schema == IfcSchema.Ifc2x3 || (!curve.IsNullParameter(2) && curve.GetBool(2) != false) ||
            ReadCartesianPointList(ctx, curve.GetRef(0), is2D: true) is not { Length: >= 3 } points ||
            ReadIndexedLinearCurve(curve, points, closeRing: true) is not { Count: >= 4 } ring ||
            ring.Count - 1 > remaining)
            return null;

        ring.RemoveAt(ring.Count - 1);
        remaining -= ring.Count;
        return ring;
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
