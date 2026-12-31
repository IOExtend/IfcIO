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
            bool changed = false;
            foreach (var area in areas)
            {
                if (area.Box.Min.X >= box.Max.X || pieces.Count == 0) break;
                if (!Overlap(area.Box, box)) continue;
                for (int p = pieces.Count - 1; p >= 0; p--)
                {
                    var piece = pieces[p];
                    if (!Overlap(area.Box, piece.Box) || Outside(piece.Points, area.Corners) is not { } outside) continue;
                    // What is left lies outside this void, so it need not be visited again for it.
                    pieces.RemoveAt(p);
                    foreach (var points in outside) pieces.Add((points, IfcBoundingBox.FromPoints(points)));
                    changed = true;
                }
            }

            if (!changed)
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
            var outside = ClipLeft(inside, to, from);
            inside = ClipLeft(inside, from, to);
            if (!CoversArea(inside)) return null;
            if (CoversArea(outside)) result.Add(outside);
        }
        return result;
    }

    // The part of a convex polygon on the left of the vertical plane through a line.
    private static List<IfcVector3> ClipLeft(List<IfcVector3> polygon, IfcVector3 from, IfcVector3 to)
    {
        var line = to - from;
        double length = Math.Sqrt(HorizontalSquare(line));
        // Points this close are on the line, so a triangle that only shares an edge with a void stays whole.
        double tolerance = length * ((1e-9 * length) + (1e-12 * (Math.Abs(from.X) + Math.Abs(from.Y))));
        var result = new List<IfcVector3>(polygon.Count + 1);
        for (int i = 0; i < polygon.Count; i++)
        {
            IfcVector3 current = polygon[i], next = polygon[(i + 1) % polygon.Count];
            double here = Side(current), there = Side(next);
            if (here >= 0) result.Add(current);
            if ((here > 0 && there < 0) || (here < 0 && there > 0))
                result.Add(current + ((next - current) * (here / (here - there))));
        }
        return result;

        double Side(IfcVector3 point)
        {
            double side = HorizontalCross(line, point - from);
            return Math.Abs(side) <= tolerance ? 0 : side;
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
