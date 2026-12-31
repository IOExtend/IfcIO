using IfcIO.Geometry;

namespace IfcIO;

// Hidden triangles of IFC4.3 terrain networks. A hole (flag -1) may be filled by other geometry; a void must not.
public sealed partial class IfcModel
{
    // A terrain triangle that is collinear or vertical covers no horizontal area.
    private static bool HasHorizontalArea(IfcVector3 a, IfcVector3 b, IfcVector3 c)
    {
        double longest = Math.Max(HorizontalSquare(b - a), Math.Max(HorizontalSquare(c - b), HorizontalSquare(a - c)));
        return Math.Abs(HorizontalCross(b - a, c - a)) > 1e-9 * longest;
    }

    private static double HorizontalSquare(IfcVector3 v) => (v.X * v.X) + (v.Y * v.Y);

    private static double HorizontalCross(IfcVector3 u, IfcVector3 v) => (u.X * v.Y) - (u.Y * v.X);

    /// <summary>
    /// Removes the horizontal area of the voids from a representation that replaces the one declaring them.
    /// Returns <paramref name="mesh"/> itself when none of its triangles covers a void.
    /// </summary>
    private static IfcMesh CutVoids(GeometryReadContext ctx, IfcMesh mesh, List<IfcMesh> voids)
    {
        var areas = voids
            .SelectMany(hidden => hidden.Indices.Chunk(3).Select(t =>
            {
                IfcVector3 a = hidden.Vertices[t[0]], b = hidden.Vertices[t[1]], c = hidden.Vertices[t[2]];
                // Counter-clockwise from above, so that the inside is on the left of every edge.
                IfcVector3[] corners = HorizontalCross(b - a, c - a) < 0 ? [a, c, b] : [a, b, c];
                return (Corners: corners, Box: IfcBoundingBox.FromPoints(corners));
            }))
            .Where(area => HasHorizontalArea(area.Corners[0], area.Corners[1], area.Corners[2]))
            .OrderBy(area => area.Box.Min.X)
            .ToArray();
        if (areas.Length == 0) return mesh;
        // A balanced tree of XY bounds over contiguous ranges preserves cut order while
        // pruning both expired voids and voids that start beyond the fallback face.
        var ranges = new IfcBoundingBox[areas.Length];
        BuildBounds(0, areas.Length);

        var vertices = new List<IfcVector3>(mesh.Vertices.Count);
        var indices = new List<int>(mesh.Indices.Count);
        var kept = new Dictionary<int, int>();
        bool cut = false;
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            List<IfcVector3> triangle =
                [mesh.Vertices[mesh.Indices[i]], mesh.Vertices[mesh.Indices[i + 1]], mesh.Vertices[mesh.Indices[i + 2]]];
            var box = IfcBoundingBox.FromPoints(triangle);
            var pieces = new List<(List<IfcVector3> Points, IfcBoundingBox Box)> { (triangle, box) };
            if (!CutOverlaps(0, areas.Length, box, pieces))
            {
                for (int corner = i; corner < i + 3; corner++)
                {
                    int source = mesh.Indices[corner];
                    if (!kept.TryGetValue(source, out int index))
                    {
                        kept.Add(source, index = vertices.Count);
                        vertices.Add(mesh.Vertices[source]);
                    }
                    indices.Add(index);
                }
                continue;
            }

            cut = true;
            int added = vertices.Count;
            foreach (var (points, _) in pieces)
            {
                int first = vertices.Count;
                vertices.AddRange(points);
                for (int k = 2; k < points.Count; k++)
                {
                    if (!HasHorizontalArea(points[0], points[k - 1], points[k])) continue;
                    indices.Add(first);
                    indices.Add(first + k - 1);
                    indices.Add(first + k);
                }
            }
            ctx.ChargeVertices(vertices.Count - added);
        }

        return cut ? IfcMesh.Create(mesh.Id, mesh.Name, vertices, indices) : mesh;

        IfcBoundingBox BuildBounds(int start, int end)
        {
            if (end - start == 1) return areas[start].Box;
            int middle = start + (end - start) / 2;
            var left = BuildBounds(start, middle);
            var right = BuildBounds(middle, end);
            // Each split index is unique; leaf bounds are already in areas.
            return ranges[middle] = new(
                new(left.Min.X, Math.Min(left.Min.Y, right.Min.Y), 0),
                new(Math.Max(left.Max.X, right.Max.X), Math.Max(left.Max.Y, right.Max.Y), 0));
        }

        bool CutOverlaps(int start, int end, IfcBoundingBox box, List<(List<IfcVector3> Points, IfcBoundingBox Box)> pieces)
        {
            if (pieces.Count == 0) return false;
            if (end - start > 1)
            {
                int middle = start + (end - start) / 2;
                if (!Overlap(ranges[middle], box)) return false;
                bool cutLeft = CutOverlaps(start, middle, box, pieces);
                bool cutRight = CutOverlaps(middle, end, box, pieces);
                return cutLeft || cutRight;
            }

            var area = areas[start];
            if (!Overlap(area.Box, box)) return false;
            bool changed = false;
            for (int p = pieces.Count - 1; p >= 0; p--)
            {
                var piece = pieces[p];
                if (!Overlap(area.Box, piece.Box) || Outside(piece.Points, area.Corners) is not { } outside) continue;
                // What is left lies outside this void, so it need not be visited again for it.
                pieces.RemoveAt(p);
                foreach (var points in outside) pieces.Add((points, IfcBoundingBox.FromPoints(points)));
                changed = true;
            }
            return changed;
        }

        static bool Overlap(IfcBoundingBox a, IfcBoundingBox b) =>
            a.Min.X < b.Max.X && a.Max.X > b.Min.X && a.Min.Y < b.Max.Y && a.Max.Y > b.Min.Y;
    }

    // The convex pieces a convex polygon keeps outside a void triangle; null when the two do not overlap.
    private static List<List<IfcVector3>>? Outside(List<IfcVector3> polygon, IfcVector3[] area)
    {
        var result = new List<List<IfcVector3>>(3);
        var inside = polygon;
        for (int edge = 0; edge < 3; edge++)
        {
            IfcVector3 from = area[edge], to = area[(edge + 1) % 3];
            (inside, var outside) = Split(inside, from, to);
            if (!CoversArea(inside)) return null;
            if (CoversArea(outside) && ExtendsLeft(outside, to, from, area[(edge + 2) % 3])) result.Add(outside);
        }
        // An overlap no deeper than coordinate roundoff is a shared edge, not a cut.
        for (int edge = 0; edge < 3; edge++)
            if (!ExtendsLeft(inside, area[edge], area[(edge + 1) % 3], area[(edge + 2) % 3])) return null;
        return result;
    }

    // Split at the actual line, sharing only boundary points and the computed intersections.
    private static (List<IfcVector3> Left, List<IfcVector3> Right) Split(
        List<IfcVector3> polygon, IfcVector3 from, IfcVector3 to)
    {
        var line = to - from;
        var left = new List<IfcVector3>(polygon.Count + 1);
        var right = new List<IfcVector3>(polygon.Count + 1);
        var current = polygon[^1];
        double here = HorizontalCross(line, current - from);
        foreach (var next in polygon)
        {
            double there = HorizontalCross(line, next - from);
            if ((here > 0 && there < 0) || (here < 0 && there > 0))
            {
                var intersection = current + ((next - current) * (here / (here - there)));
                left.Add(intersection);
                right.Add(intersection);
            }
            if (there >= 0) left.Add(next);
            if (there <= 0) right.Add(next);
            current = next;
            here = there;
        }
        return (left, right);
    }

    // Allow for placement and intersection rounding, but never use that allowance to put a point
    // on both sides. Project a few ULPs of the edge coordinates onto the line's normal,
    // without making a genuinely narrow void indistinguishable from its own edge.
    private static bool ExtendsLeft(List<IfcVector3> polygon, IfcVector3 from, IfcVector3 to, IfcVector3 opposite)
    {
        var line = to - from;
        double spacing = Math.Max(Spacing(from.X, to.X), Spacing(from.Y, to.Y));
        double tolerance = Math.Min(8 * spacing * (Math.Abs(line.X) + Math.Abs(line.Y)),
            0.125 * Math.Abs(HorizontalCross(line, opposite - from)));
        foreach (var point in polygon)
            if (HorizontalCross(line, point - from) > tolerance) return true;
        return false;

        static double Spacing(double a, double b)
        {
            double magnitude = Math.Max(Math.Abs(a), Math.Abs(b));
            return magnitude - Math.BitDecrement(magnitude);
        }
    }

    private static bool CoversArea(List<IfcVector3> polygon)
    {
        double area = 0, longest = 0;
        for (int i = 1; i < polygon.Count; i++)
        {
            var spoke = polygon[i] - polygon[0];
            longest = Math.Max(longest, HorizontalSquare(spoke));
            if (i > 1) area += HorizontalCross(polygon[i - 1] - polygon[0], spoke);
        }
        return Math.Abs(area) > 1e-9 * longest;
    }

    private static IfcMesh Concatenate(string meshName, List<IfcMesh> parts)
    {
        if (parts.Count == 1) return parts[0];
        var vertices = new List<IfcVector3>(parts.Sum(p => p.Vertices.Count));
        var indices = new List<int>(parts.Sum(p => p.Indices.Count));
        foreach (var part in parts)
        {
            int offset = vertices.Count;
            vertices.AddRange(part.Vertices);
            foreach (int index in part.Indices) indices.Add(index + offset);
        }
        return IfcMesh.Create(parts[0].Id, meshName, vertices, indices);
    }
}
