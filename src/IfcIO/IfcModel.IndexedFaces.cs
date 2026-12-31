using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static IfcMesh? ParseTriangulatedFaceSet(GeometryReadContext ctx, StepEntity item, string meshName, ref bool incomplete)
    {
        bool terrain = item.Type.Equals("IFCTRIANGULATEDIRREGULARNETWORK", StringComparison.OrdinalIgnoreCase);
        var faces = ParseTokenList(item.GetRaw(3));
        int[]? flags = null;
        if (terrain)
        {
            if (ctx.Schema != IfcSchema.Ifc4x3) return RejectGeometryItem(ctx, item, "TIN requires IFC4.3");
            if (!item.GetToken(2).Equals(".F.", StringComparison.OrdinalIgnoreCase))
                return RejectGeometryItem(ctx, item, "a TIN must be an open shell");
            var rawFlags = ParseTokenList(item.GetRaw(5));
            if (faces.Count == 0 || rawFlags.Count != faces.Count)
                return RejectGeometryItem(ctx, item, "TIN needs one flag per triangle");
            flags = new int[rawFlags.Count];
            for (int i = 0; i < flags.Length; i++)
                if (!int.TryParse(rawFlags[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out flags[i]))
                    return RejectGeometryItem(ctx, item, "TIN has an invalid triangle flag");
        }

        var vertices = ReadCartesianPointList(ctx, item.GetRef(0));
        if (vertices is null) return null;

        // An omitted PnIndex may still carry print control directives around its '$'.
        string? pointNumberList = item.GetRaw(4);
        if (pointNumberList is not null && StepWriter.TrimSeparators(pointNumberList).Equals("$", StringComparison.Ordinal))
            pointNumberList = null;
        var pointNumbers = ParseTokenList(pointNumberList);
        if (pointNumberList is not null && pointNumbers.Count == 0) return null;
        // Before IFC4 Addendum 2 this slot held NormalIndex, a list of triplets.
        if (pointNumbers.Count > 0 && pointNumbers[0].StartsWith('('))
        {
            if (terrain) return RejectGeometryItem(ctx, item, "TIN has an invalid point-number index");
            pointNumbers.Clear();
        }

        var indices = new List<int>();
        var voids = new List<int>();
        int visibleFaces = faces.Count, readFaces = 0;
        bool anyHidden = false;
        for (int i = 0; i < faces.Count; i++)
        {
            // Negative flags denote hidden holes/voids (including future negative values).
            // Breakline flags do not change the triangle's positions or winding.
            bool hidden = flags is not null && flags[i] < 0;
            if (hidden) visibleFaces--;
            var parts = TrimTokens(ParseStepList(faces[i]));
            // Hidden triangles are validated too, but their vertices are not emitted.
            if (parts.Count != 3 || !TryResolveVertex(parts[0], pointNumbers, vertices, out int a)
                || !TryResolveVertex(parts[1], pointNumbers, vertices, out int b)
                || !TryResolveVertex(parts[2], pointNumbers, vertices, out int c)) continue;
            // A hidden triangle without a horizontal area is degenerate: neither a hole nor a void.
            if (hidden && !HasHorizontalArea(vertices[a].GetValueOrDefault(), vertices[b].GetValueOrDefault(),
                vertices[c].GetValueOrDefault())) continue;
            readFaces++;
            if (hidden)
            {
                anyHidden = true;
                // Only a hole (-1) may be filled by other geometry.
                if (flags![i] != -1) voids.AddRange([a, b, c]);
                continue;
            }
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        // Each validated hidden triangle counts, even when other faces make the network unreadable.
        if (anyHidden)
            ctx.HiddenTerrainAreas[item.Id] = CreateIndexedMesh(item.Id, meshName, vertices, voids)
                ?? IfcMesh.Create(item.Id, meshName, [], []);

        // Preserve a deliberately empty TIN as a successful representation until selection,
        // so its hidden surface is not replaced with a fallback representation. Every
        // triangle must be readable first; otherwise the network is reported as unreadable.
        if (terrain && visibleFaces == 0 && readFaces == faces.Count) return IfcMesh.Create(item.Id, meshName, [], []);
        return FinishIndexedFaces(ctx, item, meshName, vertices, indices, faces.Count, readFaces, ref incomplete);
    }

    private static IfcMesh? ParsePolygonalFaceSet(GeometryReadContext ctx, StepEntity item, string meshName, ref bool incomplete)
    {
        var vertices = ReadCartesianPointList(ctx, item.GetRef(0));
        if (vertices is null) return null;
        string? pointNumberList = item.GetRaw(3);
        var pointNumbers = ParseStepList(pointNumberList);
        if (pointNumberList is not null && pointNumbers.Count == 0) return null;

        var indices = new List<int>();
        var faceVertices = new List<IfcVector3>();
        var faceToGlobal = new List<int>();
        var bounds = new List<IfcFaceTriangulator.Bound>();
        var seenFaces = new HashSet<int>();

        var faces = ParseStepList(item.GetRaw(2));
        int faceCount = faces.Count, read = 0;
        foreach (string reference in faces)
        {
            if (!reference.StartsWith('#') || !int.TryParse(reference.AsSpan(1), NumberStyles.None,
                CultureInfo.InvariantCulture, out int faceId) || faceId <= 0) continue;
            // A repeated face is the same surface; do not triangulate it repeatedly.
            if (!seenFaces.Add(faceId))
            {
                faceCount--;
                continue;
            }
            var face = ctx.Step.Find(faceId);
            if (face is null) continue;
            bool hasHoles = face.Type.Equals("IFCINDEXEDPOLYGONALFACEWITHVOIDS", StringComparison.OrdinalIgnoreCase);
            if (!hasHoles && !face.Type.Equals("IFCINDEXEDPOLYGONALFACE", StringComparison.OrdinalIgnoreCase)) continue;

            faceVertices.Clear();
            faceToGlobal.Clear();
            bounds.Clear();
            if (!ReadRing(face.GetRaw(0), isOuter: true)) continue;
            if (hasHoles)
            {
                var holes = ParseStepList(face.GetRaw(1));
                if (holes.Count == 0 || !holes.All(hole => ReadRing(hole, isOuter: false))) continue;
            }

            if (IfcFaceTriangulator.Triangulate(faceVertices, bounds, strictPolygon: true) is not { Count: > 0 } triangles) continue;
            foreach (int local in triangles) indices.Add(faceToGlobal[local]);
            read++;
        }

        return FinishIndexedFaces(ctx, item, meshName, vertices, indices, faceCount, read, ref incomplete);

        bool ReadRing(string? raw, bool isOuter)
        {
            var numbers = ParseStepList(raw);
            if (numbers.Count < 3 || numbers.Count > IfcFaceTriangulator.MaxFaceVertices - faceVertices.Count) return false;
            var ring = new List<int>(numbers.Count);
            foreach (string number in numbers)
            {
                if (!TryResolveVertex(number, pointNumbers, vertices, out int index)) return false;
                ring.Add(faceVertices.Count);
                faceVertices.Add(vertices[index].GetValueOrDefault());
                faceToGlobal.Add(index);
            }
            bounds.Add(new IfcFaceTriangulator.Bound(ring, isOuter));
            return true;
        }
    }

    private static IfcMesh? FinishIndexedFaces(GeometryReadContext ctx, StepEntity item, string meshName,
        IfcVector3?[] vertices, List<int> indices, int faceCount, int read, ref bool incomplete)
    {
        incomplete |= read < faceCount || indices.Count == 0;
        if (read < faceCount)
        {
            string reason = string.Create(CultureInfo.InvariantCulture, $"{faceCount - read} of {faceCount} faces could not be read");
            if (indices.Count == 0) return RejectGeometryItem(ctx, item, reason);
            ctx.GeometryWarnings.Add(string.Create(CultureInfo.InvariantCulture, $"{item.Type} #{item.Id}: {reason}."));
        }
        return CreateIndexedMesh(item.Id, meshName, vertices, indices);
    }

    // A list whose items are read with their print control directives and separators removed, e.g. (\N\(1,2,3), \F\4).
    private static List<string> ParseTokenList(string? raw)
    {
        if (raw is null) return [];
        var trimmed = StepWriter.TrimSeparators(raw);
        return TrimTokens(ParseStepList(trimmed.Length == raw.Length ? raw : trimmed.ToString()));
    }

    // Only an item that holds a directive, a separator or surrounding whitespace is rebuilt.
    private static List<string> TrimTokens(List<string> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            string item = items[i];
            if (item.Contains('\\') || item.AsSpan().Trim().Length != item.Length)
                items[i] = StepWriter.TrimSeparators(item).ToString();
        }
        return items;
    }

    private static IfcVector3?[]? ReadCartesianPointList(GeometryReadContext ctx, int? id, bool is2D = false, bool charge = true)
    {
        if (id is not int pointListId) return null;
        var pointList = ctx.Step.Find(pointListId);
        string type = is2D ? "IFCCARTESIANPOINTLIST2D" : "IFCCARTESIANPOINTLIST3D";
        if (pointList is null || !pointList.Type.Equals(type, StringComparison.OrdinalIgnoreCase)) return null;
        if (ctx.CartesianPointLists.TryGetValue(pointListId, out var cached)) return cached;
        var tuples = ParseStepList(pointList.GetToken(0).ToString());
        if (charge) ctx.ChargeVertices(tuples.Count);
        var points = new IfcVector3?[tuples.Count];
        int dimensions = is2D ? 2 : 3;
        for (int i = 0; i < tuples.Count; i++)
        {
            var coordinates = ParseStepList(StepWriter.TrimSeparators(tuples[i]).ToString());
            double z = 0;
            if (coordinates.Count == dimensions && TryCoordinate(coordinates[0], out double x)
                && TryCoordinate(coordinates[1], out double y)
                && (is2D || TryCoordinate(coordinates[2], out z)))
                points[i] = new IfcVector3(x, y, z);
        }
        ctx.CartesianPointLists.Add(pointListId, points);
        return points;

        static bool TryCoordinate(string value, out double coordinate) =>
            double.TryParse(StepWriter.TrimSeparators(value), NumberStyles.Float, CultureInfo.InvariantCulture, out coordinate) && double.IsFinite(coordinate);
    }

    private static bool TryResolveVertex(string token, List<string> pointNumbers, IfcVector3?[] points, out int index)
    {
        index = 0;
        if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) || number <= 0) return false;
        if (pointNumbers.Count > 0 && (number > pointNumbers.Count
            || !int.TryParse(pointNumbers[number - 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out number))) return false;
        if (number <= 0 || number > points.Length || !points[number - 1].HasValue) return false;
        index = number - 1;
        return true;
    }

    private static IfcMesh? CreateIndexedMesh(int id, string name, IfcVector3?[] points, List<int> indices)
    {
        if (indices.Count == 0) return null;
        var vertices = new List<IfcVector3>(Math.Min(points.Length, indices.Count));
        if (indices.Count < points.Length / 4)
        {
            // Sparse sets must not scan or retain a large shared coordinate table.
            var used = new HashSet<int>(indices);
            var sparseRemap = new Dictionary<int, int>(used.Count);
            foreach (int source in used.Order())
            {
                sparseRemap.Add(source, vertices.Count);
                vertices.Add(points[source].GetValueOrDefault());
            }
            for (int i = 0; i < indices.Count; i++) indices[i] = sparseRemap[indices[i]];
            return IfcMesh.Create(id, name, vertices, indices);
        }

        var remap = new int[points.Length];
        foreach (int index in indices) remap[index] = 1;
        for (int i = 0; i < points.Length; i++)
        {
            if (remap[i] == 0) continue;
            remap[i] = vertices.Count;
            vertices.Add(points[i].GetValueOrDefault());
        }
        if (vertices.Count != points.Length)
            for (int i = 0; i < indices.Count; i++) indices[i] = remap[indices[i]];
        return IfcMesh.Create(id, name, vertices, indices);
    }
}
