using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static bool IsSweptDiskEntity(StepEntity item) =>
        IsEntity(item, "IFCSWEPTDISKSOLID") || IsEntity(item, "IFCSWEPTDISKSOLIDPOLYGONAL");

    private static IfcMesh? ParseSweptDisk(GeometryReadContext ctx, StepEntity item, string meshName,
        GeometryPlacementPath placementPath, bool validateEnclosing = true)
    {
        var mesh = GetSweptDiskSource(ctx, item, meshName, cacheSource: placementPath.Enclosing is not null, out bool reusedSource);
        if (mesh is null) return null;

        placementPath.MarkInstanceDependent();
        if (!SweepSurvivesPlacement(mesh, validateEnclosing ? placementPath : null))
        {
            // Failed instances still do placement work but never reach the mapped-output charge.
            if (reusedSource) ctx.ChargeVertices(mesh.Vertices.Count);
            placementPath.RejectPlacedOperand(item.Id, "swept-disk");
            return RejectGeometryItem(ctx, item, "the swept disk collapsed after placement (degenerate triangles or no finite volume)");
        }
        return mesh;
    }

    private static IfcMesh? GetSweptDiskSource(GeometryReadContext ctx, StepEntity item, string meshName,
        bool cacheSource, out bool reusedSource)
    {
        // Share only the source mesh between bounds probes and placed instances.
        // Placement and its diagnostics still depend on each use.
        reusedSource = ctx.SweptDiskSources.TryGetValue(item.Id, out var mesh);
        if (reusedSource) return mesh;
        mesh = BuildSweptDiskSource(ctx, item, meshName);
        if (mesh is null) return null;
        ctx.ChargeVertices(mesh.Vertices.Count);
        if (cacheSource) ctx.SweptDiskSources.Add(item.Id, mesh);
        return mesh;
    }

    private static IfcMesh? BuildSweptDiskSource(GeometryReadContext ctx, StepEntity item, string meshName)
    {
        var step = ctx.Step;
        bool polygonal = item.Type.Equals("IFCSWEPTDISKSOLIDPOLYGONAL", StringComparison.OrdinalIgnoreCase);
        bool ifc2x3 = ctx.Schema == IfcSchema.Ifc2x3;
        if (polygonal && ifc2x3) return RejectGeometryItem(ctx, item, "IfcSweptDiskSolidPolygonal does not exist in IFC2x3");

        if (item.GetReal(1) is not double radius || !double.IsFinite(radius) || radius <= 0)
            return RejectGeometryItem(ctx, item, "the radius is not a positive number");
        double innerRadius = 0;
        if (!item.IsNullParameter(2))
        {
            if (item.GetReal(2) is not double inner || !double.IsFinite(inner) || inner <= 0 || inner >= radius)
                return RejectGeometryItem(ctx, item, "the inner radius is not positive and smaller than the radius");
            innerRadius = inner;
        }

        // Rounds the bends of a polygonal directrix. The schema asks for a fillet at least as wide as the disk,
        // and a fillet of zero leaves the bends sharp.
        double filletRadius = 0;
        if (polygonal && !item.IsNullParameter(5))
        {
            if (item.GetReal(5) is not double fillet || !double.IsFinite(fillet) || fillet < 0
                || (fillet > 0 && fillet < radius))
                return RejectGeometryItem(ctx, item, "the fillet radius must be zero or at least the disk radius");
            filletRadius = fillet;
        }

        if (step.Find(item.GetRef(0)) is not { } curve) return RejectGeometryItem(ctx, item, "the directrix is missing");
        // Interior points closer than this are merged; consecutive pieces of a composite curve must meet within it.
        double tolerance = radius * 1e-3;
        int remainingPieces = MaxDirectrixPieces;
        var directrix = polygonal ? ReadLinearPieces(ctx, curve, polygonal: true, ref remainingPieces)
            : ReadDirectrixCurve(ctx, curve, tolerance, [], ref remainingPieces);
        if (directrix is null) return RejectGeometryItem(ctx, item, $"the directrix {curve.Type} #{curve.Id} cannot be read (unsupported curve or invalid path)");

        double start = !ifc2x3 && item.IsNullParameter(3) ? directrix.Start : item.GetReal(3) ?? double.NaN;
        double end = !ifc2x3 && item.IsNullParameter(4) ? directrix.End : item.GetReal(4) ?? double.NaN;
        double slack = 1e-9 * Math.Max(1, Math.Max(Math.Abs(directrix.Start), Math.Abs(directrix.End)));
        if (!double.IsFinite(start) || !double.IsFinite(end)
            || start < directrix.Start - slack || end > directrix.End + slack || end <= start)
            return RejectGeometryItem(ctx, item, "the start and end parameters do not select a part of the directrix");

        int ringVertices = IfcSweptDiskMesher.Sides * (innerRadius > 0 ? 2 : 1);
        void CheckPoints(int count) => ctx.CheckVertexBudget((long)count * ringVertices + 2);
        start = Math.Max(start, directrix.Start);
        end = Math.Min(end, directrix.End);
        var path = directrix.Sample(start, end, tolerance, CheckPoints, out var startTangent, out var endTangent);
        if (path is not null && filletRadius > 0) path = ApplyFillets(path, filletRadius, tolerance, CheckPoints);
        if (path is null) return RejectGeometryItem(ctx, item, "the selected part of the directrix has fewer than two distinct points, or a fillet does not fit on its legs");

        // A path that returns to its start is a closed loop; its seam is joined instead of capped.
        bool closed = path[0] == path[^1];
        // Allow a rounded seam on a whole polycurve with enough points to form a loop.
        // Trimmed curves and composite transitions determine their own closure.
        if (!closed && path.Count >= 4 && start == directrix.Start && end == directrix.End
            && (IsEntity(curve, "IFCPOLYLINE") || IsEntity(curve, "IFCINDEXEDPOLYCURVE"))
            && (directrix.StartPoint - directrix.EndPoint).Length <= tolerance)
        {
            path[^1] = path[0];
            closed = true;
        }
        if (closed && path.Count < 4) return RejectGeometryItem(ctx, item, "a closed directrix needs at least three distinct points");

        var mesh = IfcSweptDiskMesher.Build(item.Id, meshName, path, radius, innerRadius, closed, startTangent, endTangent);
        // Charge failed attempts too: the mesher can allocate all the rings before rejecting a path.
        if (mesh is null)
        {
            ctx.ChargeVertices(path.Count * ringVertices);
            return RejectGeometryItem(ctx, item, "the disk cannot be swept along the directrix (it doubles back, or a bend is tighter than the disk radius)");
        }
        return mesh;
    }

    internal static bool IsNondegenerateSolidMesh(IfcMesh mesh) => SweepSurvivesPlacement(mesh, null);

    private static bool SweepSurvivesPlacement(IfcMesh mesh, GeometryPlacementPath? placementPath)
    {
        IReadOnlyList<IfcVector3> vertices = mesh.Vertices;
        IfcVector3[]? placed = null;
        // Apply the transforms in the order the reader materialises them. A collapsed intermediate
        // result must not appear solid again due to rounding in a later transform.
        if (mesh.TriangleCount == 0 || !HasVolume()) return false;
        for (GeometryPlacementPath? path = placementPath; path is not null; path = path.Enclosing)
            if (!ApplyAndCheck(path.Origin) || !ApplyAndCheck(path.Target)) return false;
        return true;

        bool ApplyAndCheck(IfcTransform transform)
        {
            if (transform.IsExactIdentity) return true;
            placed ??= new IfcVector3[vertices.Count];
            for (int i = 0; i < placed.Length; i++) placed[i] = transform.Apply(vertices[i]);
            vertices = placed;
            return HasVolume();
        }

        bool HasVolume()
        {
            var origin = vertices[0];
            double volume = 0;
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = vertices[mesh.Indices[i]];
                var b = vertices[mesh.Indices[i + 1]];
                var c = vertices[mesh.Indices[i + 2]];
                var normal = IfcVector3.Cross(b - a, c - a);
                if (normal == IfcVector3.Zero || !double.IsFinite(normal.X) || !double.IsFinite(normal.Y)
                    || !double.IsFinite(normal.Z)) return false;
                // Reference tetrahedra to a mesh vertex, not the world origin. Use no geometric
                // minimum volume: short sweeps are valid if the placed mesh still encloses volume.
                volume += IfcVector3.Dot(a - origin, normal);
            }
            return double.IsFinite(volume) && volume != 0;
        }
    }

    /// <summary>
    /// Replaces each interior corner of a polyline with a circular arc of the given radius that is tangent to both
    /// legs. Returns null when the arcs do not fit on their legs or a leg doubles back on itself.
    /// </summary>
    private static List<IfcVector3>? ApplyFillets(List<IfcVector3> path, double radius, double tolerance, Action<int> checkPointCount)
    {
        int count = path.Count;
        var directions = new IfcVector3[count - 1];
        var reach = new double[count]; // Distance from each corner to its tangent points; zero at the ends.
        var turns = new double[count];
        for (int i = 0; i < count - 1; i++) directions[i] = (path[i + 1] - path[i]).Normalized();
        for (int i = 1; i < count - 1; i++)
        {
            double cosine = IfcVector3.Dot(directions[i - 1], directions[i]);
            if (cosine <= -1 + 1e-9) return null;
            turns[i] = Math.Acos(Math.Min(1, cosine));
            if (turns[i] > 1e-9) reach[i] = radius * Math.Tan(turns[i] / 2);
        }
        for (int i = 0; i < count - 1; i++)
        {
            if (!double.IsFinite(reach[i]) || reach[i] + reach[i + 1] > (path[i + 1] - path[i]).Length * (1 + 1e-9)) return null;
        }

        var builder = new IfcPathBuilder(tolerance, checkPointCount);
        builder.Add(path[0]);
        for (int i = 1; i < count - 1; i++)
        {
            if (reach[i] == 0)
            {
                builder.Add(path[i]);
                continue;
            }

            var before = directions[i - 1];
            var after = directions[i];
            var first = path[i] - before * reach[i];
            var axis = IfcVector3.Cross(before, after).Normalized();
            var spoke = IfcVector3.Cross(axis, before) * -radius; // From the arc centre to its first point.
            var centre = first - spoke;
            int steps = IfcDirectrix.ArcSteps(turns[i]);
            builder.Add(first);
            for (int step = 1; step < steps; step++)
            {
                double angle = turns[i] * step / steps;
                builder.Add(centre + spoke * Math.Cos(angle) + IfcVector3.Cross(axis, spoke) * Math.Sin(angle));
            }
            builder.Add(path[i] + after * reach[i]);
        }
        builder.Add(path[^1], preserveEndpoint: true);
        return builder.Points.Count >= 2 ? builder.Points : null;
    }

    private static IfcDirectrix? ReadLinearPieces(GeometryReadContext ctx, StepEntity curve, bool polygonal, ref int remainingPieces) =>
        ReadLinearDirectrix(ctx, curve, polygonal, remainingPieces + 1) is { } points ? LinePieces(points, ref remainingPieces) : null;

    private static IfcDirectrix? LinePieces(List<IfcVector3> points, ref int remainingPieces)
    {
        int count = points.Count - 1;
        if (count < 1 || count > remainingPieces) return null;
        remainingPieces -= count;
        var pieces = new List<IfcDirectrixPiece>(count);
        for (int i = 0; i + 1 < points.Count; i++) pieces.Add(new IfcDirectrixPiece(i, i + 1, points[i], points[i + 1], null));
        return IfcDirectrix.Create(pieces);
    }

    private static List<IfcVector3>? ReadLinearDirectrix(GeometryReadContext ctx, StepEntity curve, bool polygonal, int maxPoints)
    {
        var points = new List<IfcVector3>();
        if (curve.Type.Equals("IFCPOLYLINE", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadReferenceList(curve, 0) is not { Count: >= 2 } ids || ids.Count > maxPoints) return null;
            foreach (int id in ids)
            {
                if (!TryReadFacetedPoint(ctx.Step.Find(id), out var point)) return null;
                points.Add(point);
            }
            return points;
        }

        if (!curve.Type.Equals("IFCINDEXEDPOLYCURVE", StringComparison.OrdinalIgnoreCase)
            || ReadCartesianPointList(ctx, curve.GetRef(0)) is not { Length: >= 2 } coordinates
            || (!curve.IsNullParameter(2) && curve.GetBool(2) != false)) return null;

        return ReadIndexedLinearCurve(curve, coordinates, implicitOnly: polygonal, maxPoints: maxPoints);
    }

    // The same 1-based IfcLineIndex rules apply to a swept disk's directrix and a planar profile.
    private static List<IfcVector3>? ReadIndexedLinearCurve(StepEntity curve, IfcVector3?[] coordinates,
        bool implicitOnly = false, bool closeRing = false, int maxPoints = int.MaxValue)
    {
        if (coordinates.Length < 2) return null;
        var points = new List<IfcVector3>();
        if (curve.GetToken(1).SequenceEqual("$"))
        {
            if (coordinates.Length > maxPoints) return null;
            foreach (var point in coordinates)
            {
                if (point is not IfcVector3 coordinate) return null;
                points.Add(coordinate);
            }
            return CloseRingIf(closeRing, points);
        }
        if (implicitOnly) return null; // The polygonal swept disk subtype requires Segments to be omitted.

        int firstIndex = -1, lastIndex = -1;
        var segments = ParseStepList(curve.GetToken(1).ToString());
        if (segments.Count == 0 || segments.Count >= maxPoints) return null;
        foreach (string raw in segments)
        {
            const string lineIndex = "IFCLINEINDEX";
            var segment = StepWriter.TrimSeparators(raw);
            if (!segment.StartsWith(lineIndex, StringComparison.OrdinalIgnoreCase)) return null;
            var wrapper = ParseStepList(StepWriter.TrimSeparators(segment[lineIndex.Length..]).ToString());
            if (wrapper.Count != 1) return null;
            var indices = ParseStepList(StepWriter.TrimSeparators(wrapper[0]).ToString());
            if (indices.Count < 2 || indices.Count - (lastIndex == -1 ? 0 : 1) > maxPoints - points.Count) return null;
            for (int i = 0; i < indices.Count; i++)
            {
                if (!int.TryParse(StepWriter.TrimSeparators(indices[i]), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
                    || index <= 0 || index > coordinates.Length || coordinates[index - 1] is not IfcVector3 point)
                    return null;
                if (firstIndex == -1) firstIndex = index;
                if (i == 0 && lastIndex != -1)
                {
                    if (index != lastIndex) return null;
                }
                else
                {
                    points.Add(point);
                }
                lastIndex = index;
            }
        }
        return CloseRingIf(closeRing, points);
    }

    // A profile boundary is closed even when its last point does not repeat its first, as IfcOpenShell reads it
    private static List<IfcVector3> CloseRingIf(bool close, List<IfcVector3> points)
    {
        if (close && points[0] != points[^1]) points.Add(points[0]);
        return points;
    }
}
