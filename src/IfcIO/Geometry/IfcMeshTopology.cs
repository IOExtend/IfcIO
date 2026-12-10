namespace IfcIO.Geometry;

internal static class IfcMeshTopology
{
    internal sealed class MeshPart
    {
        public List<int> Indices { get; } = [];
        public bool Closed { get; set; } = true;
    }

    /// <summary>Groups triangles by shared edges. A closed shell requires paired, oppositely directed edges.</summary>
    internal static List<MeshPart> GetParts(int vertexCount, IReadOnlyList<int> indices)
    {
        var parents = new int[indices.Count / 3];
        Array.Fill(parents, -1);
        var edges = new Dictionary<(int, int), (int Face, int Count, int Balance)>();
        for (int i = 0; i < parents.Length; i++)
        {
            int a = indices[i * 3], b = indices[i * 3 + 1], c = indices[i * 3 + 2];
            if ((uint)a >= (uint)vertexCount || (uint)b >= (uint)vertexCount
                || (uint)c >= (uint)vertexCount || a == b || b == c || a == c) continue;
            parents[i] = i;
            JoinEdge(a, b, i);
            JoinEdge(b, c, i);
            JoinEdge(c, a, i);
        }

        var byRoot = new Dictionary<int, MeshPart>();
        for (int i = 0; i < parents.Length; i++)
        {
            if (parents[i] < 0) continue;
            int root = Find(i);
            if (!byRoot.TryGetValue(root, out var part))
                byRoot.Add(root, part = new MeshPart());
            part.Indices.Add(indices[i * 3]);
            part.Indices.Add(indices[i * 3 + 1]);
            part.Indices.Add(indices[i * 3 + 2]);
        }
        foreach (var edge in edges.Values)
            if (edge.Count != 2 || edge.Balance != 0)
                byRoot[Find(edge.Face)].Closed = false;
        return byRoot.Values.ToList();

        int Find(int face)
        {
            while (parents[face] != face)
            {
                parents[face] = parents[parents[face]];
                face = parents[face];
            }
            return face;
        }

        void JoinEdge(int first, int second, int face)
        {
            bool forward = first < second;
            var key = forward ? (first, second) : (second, first);
            int sign = forward ? 1 : -1;
            if (edges.TryGetValue(key, out var existing))
            {
                parents[Find(face)] = Find(existing.Face);
                edges[key] = (existing.Face, existing.Count + 1, existing.Balance + sign);
            }
            else
            {
                edges.Add(key, (face, 1, sign));
            }
        }
    }
}
