using IfcIO.Geometry;

namespace IfcIO.Clash;

/// <summary>
/// A static bounding volume hierarchy over axis-aligned boxes, used by clash detection and
/// proximity grouping to find candidate pairs without comparing every pair.
/// </summary>
/// <remarks>
/// The tree is built once and is immutable afterwards, so concurrent queries are safe as long
/// as each caller passes its own result list. <see cref="Query"/> returns exactly the stored
/// boxes that satisfy the closed overlap test used by the brute-force code, because a node box
/// is the component-wise min/max of its items and that test is monotone in the stored box.
/// </remarks>
internal sealed class AabbTree
{
    /// <summary>The largest number of items kept in one leaf.</summary>
    public const int LeafSize = 4;

    // A query keeps at most one pending sibling per level, plus the node being expanded.
    private const int MaxDepth = 63;

    private struct Node
    {
        public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

        // Leaf: Count > 0, items [Start, Start + Count). Internal: Count == 0, children Start and Start + 1.
        public int Start;
        public int Count;
    }

    private readonly Node[] _nodes;
    private readonly int[] _ids;

    // Six values per item, in leaf order: MinX, MinY, MinZ, MaxX, MaxY, MaxZ.
    private readonly double[] _boxes;

    private AabbTree(Node[] nodes, int[] ids, double[] boxes)
    {
        _nodes = nodes;
        _ids = ids;
        _boxes = boxes;
    }

    /// <summary>The number of stored boxes (boxes with a NaN coordinate are not stored).</summary>
    public int Count => _ids.Length;

    /// <summary>
    /// Builds a tree in which <paramref name="ids"/>[k] is reported for <paramref name="boxes"/>[k].
    /// </summary>
    /// <remarks>
    /// Ids need not be unique or sorted. Boxes with any NaN coordinate are dropped; every other box is
    /// kept verbatim, including inverted (<see cref="IfcBoundingBox.IsEmpty"/>) and infinite boxes.
    /// </remarks>
    public static AabbTree Build(ReadOnlySpan<int> ids, ReadOnlySpan<IfcBoundingBox> boxes)
    {
        if (ids.Length != boxes.Length)
        {
            throw new ArgumentException("The id and box spans must have the same length.", nameof(ids));
        }

        int n = 0;
        for (int k = 0; k < boxes.Length; k++)
        {
            if (!HasNaN(boxes[k])) n++;
        }

        var srcIds = new int[n];
        var src = new double[n * 6];
        for (int k = 0, m = 0; k < boxes.Length; k++)
        {
            var b = boxes[k];
            if (HasNaN(b)) continue;
            srcIds[m] = ids[k];
            int o = m * 6;
            src[o] = b.Min.X;
            src[o + 1] = b.Min.Y;
            src[o + 2] = b.Min.Z;
            src[o + 3] = b.Max.X;
            src[o + 4] = b.Max.Y;
            src[o + 5] = b.Max.Z;
            m++;
        }

        if (n == 0)
        {
            return new AabbTree([], [], []);
        }

        // Every split of more than LeafSize items leaves at least two items per child,
        // so there are at most n / 2 leaves and n - 1 nodes.
        var nodes = new Node[Math.Max(1, n - 1)];
        int nodeCount = 1;

        var order = new int[n];
        for (int k = 0; k < n; k++) order[k] = k;
        var keys = new double[n];

        var work = new Stack<(int Node, int Start, int Count, int Depth)>();
        work.Push((0, 0, n, 0));

        while (work.Count > 0)
        {
            var (nodeIndex, start, count, depth) = work.Pop();
            if (depth > MaxDepth)
            {
                throw new InvalidOperationException("The bounding volume hierarchy is deeper than expected.");
            }

            ref var node = ref nodes[nodeIndex];
            node.MinX = node.MinY = node.MinZ = double.PositiveInfinity;
            node.MaxX = node.MaxY = node.MaxZ = double.NegativeInfinity;

            double kMinX = double.PositiveInfinity, kMinY = double.PositiveInfinity, kMinZ = double.PositiveInfinity;
            double kMaxX = double.NegativeInfinity, kMaxY = double.NegativeInfinity, kMaxZ = double.NegativeInfinity;

            for (int k = start; k < start + count; k++)
            {
                int o = order[k] * 6;
                double minX = src[o], minY = src[o + 1], minZ = src[o + 2];
                double maxX = src[o + 3], maxY = src[o + 4], maxZ = src[o + 5];

                if (minX < node.MinX) node.MinX = minX;
                if (minY < node.MinY) node.MinY = minY;
                if (minZ < node.MinZ) node.MinZ = minZ;
                if (maxX > node.MaxX) node.MaxX = maxX;
                if (maxY > node.MaxY) node.MaxY = maxY;
                if (maxZ > node.MaxZ) node.MaxZ = maxZ;

                double cx = CentroidKey(minX, maxX), cy = CentroidKey(minY, maxY), cz = CentroidKey(minZ, maxZ);
                if (cx < kMinX) kMinX = cx;
                if (cx > kMaxX) kMaxX = cx;
                if (cy < kMinY) kMinY = cy;
                if (cy > kMaxY) kMaxY = cy;
                if (cz < kMinZ) kMinZ = cz;
                if (cz > kMaxZ) kMaxZ = cz;
            }

            if (count <= LeafSize)
            {
                node.Start = start;
                node.Count = count;
                continue;
            }

            double ex = Extent(kMinX, kMaxX), ey = Extent(kMinY, kMaxY), ez = Extent(kMinZ, kMaxZ);
            int axis = 0;
            double best = ex;
            if (ey > best) { axis = 1; best = ey; }
            if (ez > best) axis = 2;

            for (int k = start; k < start + count; k++)
            {
                int o = order[k] * 6 + axis;
                keys[k] = CentroidKey(src[o], src[o + 3]);
            }
            Array.Sort(keys, order, start, count);

            int left = nodeCount;
            nodeCount += 2;
            node.Start = left;
            node.Count = 0;

            int half = count / 2;
            work.Push((left + 1, start + half, count - half, depth + 1));
            work.Push((left, start, half, depth + 1));
        }

        if (nodeCount < nodes.Length)
        {
            Array.Resize(ref nodes, nodeCount);
        }

        var leafIds = new int[n];
        var leafBoxes = new double[n * 6];
        for (int k = 0; k < n; k++)
        {
            int item = order[k];
            leafIds[k] = srcIds[item];
            Array.Copy(src, item * 6, leafBoxes, k * 6, 6);
        }

        return new AabbTree(nodes, leafIds, leafBoxes);
    }

    /// <summary>
    /// Appends to <paramref name="results"/> (without clearing it) the id of every stored box b with
    /// <c>qMin.X &lt;= b.Max.X &amp;&amp; qMax.X &gt;= b.Min.X</c> and the same for Y and Z, where
    /// <c>qMin = box.Min - inflate</c> and <c>qMax = box.Max + inflate</c> per component.
    /// </summary>
    /// <remarks>The order of the appended ids is unspecified. A NaN in the box or in <paramref name="inflate"/> matches nothing.</remarks>
    public void Query(in IfcBoundingBox box, double inflate, List<int> results)
    {
        ArgumentNullException.ThrowIfNull(results);

        double qMinX = box.Min.X - inflate, qMinY = box.Min.Y - inflate, qMinZ = box.Min.Z - inflate;
        double qMaxX = box.Max.X + inflate, qMaxY = box.Max.Y + inflate, qMaxZ = box.Max.Z + inflate;

        if (_nodes.Length == 0 ||
            double.IsNaN(qMinX) || double.IsNaN(qMinY) || double.IsNaN(qMinZ) ||
            double.IsNaN(qMaxX) || double.IsNaN(qMaxY) || double.IsNaN(qMaxZ))
        {
            return;
        }

        var nodes = _nodes;
        var boxes = _boxes;
        Span<int> stack = stackalloc int[MaxDepth + 1];
        int top = 0;
        stack[top++] = 0;

        while (top > 0)
        {
            ref readonly var node = ref nodes[stack[--top]];
            if (!(qMinX <= node.MaxX && qMaxX >= node.MinX &&
                  qMinY <= node.MaxY && qMaxY >= node.MinY &&
                  qMinZ <= node.MaxZ && qMaxZ >= node.MinZ))
            {
                continue;
            }

            if (node.Count == 0)
            {
                stack[top++] = node.Start + 1;
                stack[top++] = node.Start;
                continue;
            }

            int end = node.Start + node.Count;
            for (int k = node.Start; k < end; k++)
            {
                int o = k * 6;
                if (qMinX <= boxes[o + 3] && qMaxX >= boxes[o] &&
                    qMinY <= boxes[o + 4] && qMaxY >= boxes[o + 1] &&
                    qMinZ <= boxes[o + 5] && qMaxZ >= boxes[o + 2])
                {
                    results.Add(_ids[k]);
                }
            }
        }
    }

    private static bool HasNaN(IfcBoundingBox b) =>
        double.IsNaN(b.Min.X) || double.IsNaN(b.Min.Y) || double.IsNaN(b.Min.Z) ||
        double.IsNaN(b.Max.X) || double.IsNaN(b.Max.Y) || double.IsNaN(b.Max.Z);

    private static double CentroidKey(double min, double max)
    {
        double key = min + max;
        return double.IsNaN(key) ? 0.0 : key;
    }

    private static double Extent(double minKey, double maxKey) =>
        minKey == maxKey ? 0.0 : maxKey - minKey;
}
