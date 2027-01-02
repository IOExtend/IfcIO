namespace IfcIO.Geometry;

/// <summary>
/// Boolean difference, union and intersection of closed triangle meshes with binary space partitioning (BSP) trees,
/// after W. C. Thibault and B. F. Naylor, "Set operations on polyhedra using binary space partitioning trees",
/// SIGGRAPH 1987.
/// </summary>
/// <remarks>
/// Both operands must be closed and consistently oriented: every edge is shared by exactly two triangles that run
/// along it in opposite directions. Vertices closer than a small fraction of the operands' extent are merged first.
/// A union of closed outward shells sets this tolerance separately for each group of nearby shells.
/// Shells with opposite winding are normalized separately when their groups have disjoint bounds.
/// The result is a closed volume whose faces are split along the other operand's planes. Vertices that end on an edge
/// of a neighbouring face are inserted into that edge, so the result is closed by shared edges and can be an operand
/// of a further operation.
/// </remarks>
internal static class IfcMeshBoolean
{
    /// <summary>The largest number of polygons one operation may create before it is abandoned.</summary>
    internal const int PolygonBudget = 250_000;
    // Bound active interval pairs separately from the BSP split budget. A regular 256 x 256 shell grid
    // needs about eight million checks on its sparsest axis even when only one pair meets in 3D.
    private const int ShellPairBudget = 16_000_000;

    // Tolerances relative to the diagonal of the operands' bounding box.
    private const double WeldTolerance = 1e-7;
    private const double PlaneTolerance = 1e-7;

    /// <summary>
    /// Subtracts each cutter from <paramref name="host"/>. Cutters that do not overlap the host are ignored.
    /// </summary>
    /// <param name="host">The mesh to cut.</param>
    /// <param name="cutters">The meshes to subtract, in the same coordinate system as the host.</param>
    /// <param name="uncut">The number of overlapping cutters that could not be subtracted.</param>
    /// <returns>The cut mesh, or <paramref name="host"/> itself when nothing was subtracted.</returns>
    public static IfcMesh Subtract(IfcMesh host, IReadOnlyList<IfcMesh> cutters, out int uncut)
    {
        uncut = 0;
        var hostBox = host.Vertices.Count == 0 ? IfcBoundingBox.Empty : IfcBoundingBox.FromPoints(host.Vertices);
        var overlapping = new List<(IfcMesh Mesh, IfcBoundingBox Box)>();
        foreach (var cutter in cutters)
        {
            if (cutter.Vertices.Count == 0) continue;
            var box = IfcBoundingBox.FromPoints(cutter.Vertices);
            if (Overlaps(hostBox, box)) overlapping.Add((cutter, box));
        }
        if (overlapping.Count == 0) return host;

        var extent = hostBox;
        foreach (var (_, box) in overlapping) extent = Union(extent, box);
        double diagonal = extent.Size.Length;
        if (!double.IsFinite(diagonal) || diagonal <= 0)
        {
            uncut = overlapping.Count;
            return host;
        }

        var tolerances = new Tolerances(diagonal * WeldTolerance, diagonal * PlaneTolerance, diagonal * diagonal * 1e-18);
        // Keep plane distances and vertex welding independent of the model's world coordinates.
        var origin = hostBox.Min;
        var solid = ToPolygons(host, origin, tolerances);
        if (solid is null)
        {
            uncut = overlapping.Count;
            return host;
        }

        var snapper = new CoordinateSnapper(tolerances.Weld);
        snapper.Add(solid);
        bool changed = false;
        foreach (var (mesh, _) in overlapping)
        {
            var cutter = ToPolygons(mesh, origin, tolerances);
            if (cutter is not null) snapper.Add(cutter);
            var result = cutter is null ? null : Run(solid, cutter, tolerances.Plane, DifferenceOf);
            if (result is null)
            {
                uncut++;
                continue;
            }
            solid = result;
            changed = true;
        }

        return changed ? ToMesh(solid, host.Id, host.Name, origin, tolerances, snapper) : host;
    }

    /// <summary>
    /// Combines two closed meshes given in the same coordinate system.
    /// </summary>
    /// <param name="first">The first operand.</param>
    /// <param name="second">The second operand.</param>
    /// <param name="op">The operation: <paramref name="first"/> minus, united with, or intersected with <paramref name="second"/>.</param>
    /// <returns>
    /// The resulting mesh, which is empty when nothing remains, or null when an operand that overlaps the other is not a
    /// closed and consistently oriented mesh, a mixed union group cannot be closed, or the work limit is exceeded.
    /// </returns>
    public static IfcMesh? Combine(IfcMesh first, IfcMesh second, IfcBooleanOperator op)
    {
        bool firstEmpty = first.Vertices.Count == 0 || first.Indices.Count == 0;
        bool secondEmpty = second.Vertices.Count == 0 || second.Indices.Count == 0;
        if (firstEmpty || secondEmpty)
        {
            return op switch
            {
                IfcBooleanOperator.Union => firstEmpty ? second : first,
                IfcBooleanOperator.Intersection => Empty(first),
                _ => first,
            };
        }

        var firstBox = IfcBoundingBox.FromPoints(first.Vertices);
        var secondBox = IfcBoundingBox.FromPoints(second.Vertices);
        List<IfcMeshTopology.MeshPart>? firstParts = null, secondParts = null;
        bool firstClosed = false, secondClosed = false;
        bool separated = op == IfcBooleanOperator.Union
            ? HasGap(firstBox, secondBox) ||
                ((MissesSlab(first, secondBox) || MissesSlab(second, firstBox)) &&
                 (firstClosed = HasClosedOutwardShells(first, out firstParts)) &&
                 (secondClosed = HasClosedOutwardShells(second, out secondParts)))
            : !Overlaps(firstBox, secondBox);
        if (separated)
        {
            return op switch
            {
                IfcBooleanOperator.Union => Concatenate(first, second),
                IfcBooleanOperator.Intersection => Empty(first),
                _ => first,
            };
        }

        var budget = new Budget(PolygonBudget);
        if (op == IfcBooleanOperator.Union &&
            (firstParts is null ? HasClosedOutwardShells(first, out firstParts) : firstClosed) &&
            (secondParts is null ? HasClosedOutwardShells(second, out secondParts) : secondClosed) &&
            firstParts.Count + secondParts.Count > 2)
        {
            var shells = firstParts.Select(part => new UnionShell(first, part))
                .Concat(secondParts.Select(part => new UnionShell(second, part))).ToArray();
            var groups = GroupNearbyShells(shells);
            if (groups is null) return null;
            if (groups.Length > 1) return CombineUnionGroups(first, shells, firstParts.Count, groups, budget);
        }

        return CombineBsp(first, second, op, firstBox, secondBox, budget);
    }

    private static IfcMesh? CombineBsp(IfcMesh first, IfcMesh second, IfcBooleanOperator op,
        IfcBoundingBox firstBox, IfcBoundingBox secondBox, Budget budget, double toleranceScale = 1)
    {
        // A difference or an intersection lies within the first operand, so its size sets the tolerances; a much larger
        // second operand (such as the stand-in for a half-space) must not coarsen them.
        var extent = op == IfcBooleanOperator.Union ? Union(firstBox, secondBox) : firstBox;
        double diagonal = extent.Size.Length;
        if (!double.IsFinite(diagonal) || diagonal <= 0) return null;

        double size = diagonal * toleranceScale;
        var tolerances = new Tolerances(size * WeldTolerance, size * PlaneTolerance, size * size * 1e-18);
        // Keep plane distances and vertex welding independent of the model's world coordinates.
        var origin = firstBox.Min;
        var a = ToPolygons(first, origin, tolerances);
        var b = a is null ? null : ToPolygons(second, origin, tolerances);
        if (a is null || b is null) return null;

        var result = op switch
        {
            IfcBooleanOperator.Union => Run(a, b, tolerances.Plane, UnionOf, budget),
            IfcBooleanOperator.Intersection => Run(a, b, tolerances.Plane, IntersectionOf, budget),
            _ => Run(a, b, tolerances.Plane, DifferenceOf, budget),
        };
        if (result is null) return null;
        var snapper = new CoordinateSnapper(tolerances.Weld);
        snapper.Add(a);
        snapper.Add(b);
        return ToMesh(result, first.Id, first.Name, origin, tolerances, snapper);
    }

    private readonly record struct UnionShell(IfcMesh Mesh, IfcMeshTopology.MeshPart Part)
    {
        public IfcBoundingBox Box { get; } = Bounds(Mesh, Part);

        private static IfcBoundingBox Bounds(IfcMesh mesh, IfcMeshTopology.MeshPart part)
        {
            var bounds = IfcBoundingBox.Empty;
            foreach (int index in part.Indices)
            {
                var point = mesh.Vertices[index];
                bounds = Union(bounds, new IfcBoundingBox(point, point));
            }
            return bounds;
        }
    }

    private static IGrouping<int, int>[]? GroupNearbyShells(UnionShell[] shells)
    {
        var diagonals = shells.Select(shell => shell.Box.Size.Length).ToArray();
        var sweep = ChooseShellSweep(shells, diagonals);
        if (sweep is null) return null;

        var indices = Enumerable.Range(0, shells.Length).ToArray();
        var parents = (int[])indices.Clone();
        var sizes = new int[shells.Length];
        Array.Fill(sizes, 1);
        var active = new List<(int Index, double End)>();

        foreach (var (index, start, end) in sweep)
        {
            var a = shells[index].Box;
            for (int i = active.Count - 1; i >= 0; i--)
            {
                var (other, last) = active[i];
                if (last < start)
                {
                    active[i] = active[^1];
                    active.RemoveAt(active.Count - 1);
                    continue;
                }

                var b = shells[other].Box;
                double gap = WeldTolerance * (diagonals[index] + diagonals[other]);
                if (a.Min.X - b.Max.X > gap || b.Min.X - a.Max.X > gap ||
                    a.Min.Y - b.Max.Y > gap || b.Min.Y - a.Max.Y > gap ||
                    a.Min.Z - b.Max.Z > gap || b.Min.Z - a.Max.Z > gap) continue;

                int x = Find(index), y = Find(other);
                if (x == y) continue;
                if (sizes[x] < sizes[y]) (x, y) = (y, x);
                parents[y] = x;
                sizes[x] += sizes[y];
            }
            active.Add((index, end));
        }

        // GroupBy preserves the order of the first occurrence and the order within each group.
        return indices.GroupBy(Find).ToArray();

        int Find(int i)
        {
            while (parents[i] != i)
            {
                parents[i] = parents[parents[i]];
                i = parents[i];
            }
            return i;
        }
    }

    private static (int Index, double Start, double End)[]? ChooseShellSweep(UnionShell[] shells, double[] diagonals)
    {
        var intervals = new (int Index, double Start, double End)[shells.Length];
        var best = new (int Index, double Start, double End)[shells.Length];
        var ends = new double[shells.Length];
        long fewest = ShellPairBudget + 1;
        for (int axis = 0; axis < 3; axis++)
        {
            for (int i = 0; i < shells.Length; i++)
            {
                var box = shells[i].Box;
                // Broad-phase padding only. Leave room for rounding; grouping tests the actual pair tolerance.
                double padding = 2 * WeldTolerance * diagonals[i];
                double start = Math.BitDecrement(Coordinate(box.Min, axis) - padding);
                double end = Math.BitIncrement(Coordinate(box.Max, axis) + padding);
                intervals[i] = (i, start, end);
                ends[i] = end;
            }
            Array.Sort(intervals, static (a, b) => a.Start.CompareTo(b.Start));
            Array.Sort(ends);

            // Counting with sorted endpoints is linear after sorting. Every unexpired predecessor will
            // incur a pair check in the sweep, whether or not its other two intervals overlap.
            int expired = 0;
            long pairs = 0;
            for (int i = 0; i < intervals.Length && pairs < fewest; i++)
            {
                while (expired < i && ends[expired] < intervals[i].Start) expired++;
                pairs += i - expired;
            }
            if (pairs >= fewest) continue;
            (best, intervals) = (intervals, best);
            fewest = pairs;
            if (pairs == 0) break;
        }
        return fewest <= ShellPairBudget ? best : null;

        static double Coordinate(IfcVector3 value, int axis) => axis switch { 0 => value.X, 1 => value.Y, _ => value.Z };
    }

    private static IfcMesh? CombineUnionGroups(IfcMesh first, UnionShell[] shells, int firstCount,
        IGrouping<int, int>[] groups, Budget budget)
    {
        var vertices = new List<IfcVector3>();
        var indices = new List<int>();
        var map = new Dictionary<int, int>();
        foreach (var group in groups)
        {
            if (group.First() >= firstCount || group.Last() < firstCount)
            {
                CopyShells(group, vertices, indices);
                continue;
            }

            var a = MakeOperand(group.TakeWhile(i => i < firstCount));
            var b = MakeOperand(group.SkipWhile(i => i < firstCount));
            // Do not apply the strict gap shortcuts to a group: the BSP must still see nearly touching shells.
            var result = CombineBsp(a, b, IfcBooleanOperator.Union, a.BoundingBox, b.BoundingBox, budget);
            if (result is null) return null;
            // Two solids that touch only along an edge keep all their faces, so the BSP leaves four faces on that
            // edge. Keep them as separate closed shells instead of retrying.
            if (!IsClosed(result) && TouchOnly(a, b, result)) result = Concatenate(a, b);
            // A plane can classify a shallow overlap as coplanar even when the matching vertices
            // fall in separate weld buckets. Resolve the overlap as a cut instead, using finer
            // tolerances for both classification and welding, and charge the same split budget.
            for (double scale = 1.0 / 16; !IsClosed(result); scale /= 16)
            {
                if (scale < 1.0 / 4096) return null;
                result = CombineBsp(a, b, IfcBooleanOperator.Union, a.BoundingBox, b.BoundingBox, budget, scale);
                if (result is null) return null;
            }
            int offset = vertices.Count;
            vertices.AddRange(result.Vertices);
            foreach (int index in result.Indices) indices.Add(offset + index);
        }
        return IfcMesh.Create(first.Id, first.Name, vertices, indices);

        static bool IsClosed(IfcMesh mesh)
        {
            int covered = 0;
            foreach (var part in IfcMeshTopology.GetParts(mesh.Vertices.Count, mesh.Indices))
            {
                if (!part.Closed) return false;
                covered += part.Indices.Count;
            }
            return covered > 0 && covered == mesh.Indices.Count;
        }

        IfcMesh MakeOperand(IEnumerable<int> selected)
        {
            var points = new List<IfcVector3>();
            var faces = new List<int>();
            CopyShells(selected, points, faces);
            return IfcMesh.Create(first.Id, first.Name, points, faces);
        }

        void CopyShells(IEnumerable<int> selected, List<IfcVector3> points, List<int> faces)
        {
            map.Clear();
            foreach (int shellIndex in selected)
            {
                var shell = shells[shellIndex];
                foreach (int source in shell.Part.Indices)
                {
                    if (!map.TryGetValue(source, out int index))
                    {
                        map.Add(source, index = points.Count);
                        points.Add(shell.Mesh.Vertices[source]);
                    }
                    faces.Add(index);
                }
            }
        }
    }

    // Concatenation does not repair winding. Require paired, opposing edges
    // and positive volume per shell without welding away a narrow feature.
    // Leave seams, inward shells and invalid operands to the normal BSP checks.
    private static bool HasClosedOutwardShells(IfcMesh mesh, out List<IfcMeshTopology.MeshPart> parts)
    {
        var vertices = mesh.Vertices;
        int covered = 0;
        parts = IfcMeshTopology.GetParts(vertices.Count, mesh.Indices);
        foreach (var part in parts)
        {
            if (!part.Closed) return false;
            var indices = part.Indices;
            var origin = vertices[indices[0]];
            double volume = 0;
            for (int i = 0; i < indices.Count; i += 3)
            {
                var a = vertices[indices[i]] - origin;
                var b = vertices[indices[i + 1]] - origin;
                var c = vertices[indices[i + 2]] - origin;
                var normal = IfcVector3.Cross(b - a, c - a);
                if (normal == IfcVector3.Zero) return false;
                volume += IfcVector3.Dot(a, normal);
            }
            if (!double.IsFinite(volume) || volume <= 0) return false;
            covered += indices.Count;
        }
        return covered == mesh.Indices.Count;
    }

    // A nested union can straddle the other operand without entering its slab.
    // Prove separation on one common axis before a large BSP tolerance can weld
    // away a distant thin shell. Checking vertices alone would miss spanning faces.
    private static bool MissesSlab(IfcMesh mesh, IfcBoundingBox box)
    {
        var indices = mesh.Indices;
        var vertices = mesh.Vertices;
        if (indices.Count % 3 != 0) return false;
        bool x = true, y = true, z = true;
        for (int i = 0; i < indices.Count; i += 3)
        {
            if ((uint)indices[i] >= (uint)vertices.Count || (uint)indices[i + 1] >= (uint)vertices.Count ||
                (uint)indices[i + 2] >= (uint)vertices.Count) return false;
            var a = vertices[indices[i]];
            var b = vertices[indices[i + 1]];
            var c = vertices[indices[i + 2]];
            x &= Outside(a.X, b.X, c.X, box.Min.X, box.Max.X);
            y &= Outside(a.Y, b.Y, c.Y, box.Min.Y, box.Max.Y);
            z &= Outside(a.Z, b.Z, c.Z, box.Min.Z, box.Max.Z);
            if (!x && !y && !z) return false;
        }
        return true;

        static bool Outside(double a, double b, double c, double min, double max) =>
            (a < min && b < min && c < min) || (a > max && b > max && c > max);
    }

    // When the operands only touch, the result keeps every face of both, so area and volume are the sums.
    private static bool TouchOnly(IfcMesh a, IfcMesh b, IfcMesh result)
    {
        var (areaA, volumeA) = Measure(a);
        var (areaB, volumeB) = Measure(b);
        var (areaR, volumeR) = Measure(result);
        return Near(areaR, areaA + areaB) && Near(volumeR, volumeA + volumeB);

        static bool Near(double value, double expected) => Math.Abs(value - expected) <= 1e-9 * Math.Abs(expected);

        // Volume is measured from a vertex of the mesh, as for the shell checks, to limit cancellation.
        static (double Area, double Volume) Measure(IfcMesh mesh)
        {
            var vertices = mesh.Vertices;
            var indices = mesh.Indices;
            if (vertices.Count == 0 || indices.Count % 3 != 0) return (double.NaN, double.NaN);
            var origin = vertices[0];
            double area = 0, volume = 0;
            for (int i = 0; i < indices.Count; i += 3)
            {
                var a = vertices[indices[i]] - origin;
                var b = vertices[indices[i + 1]] - origin;
                var c = vertices[indices[i + 2]] - origin;
                area += IfcVector3.Cross(b - a, c - a).Length / 2;
                volume += IfcVector3.Dot(a, IfcVector3.Cross(b, c)) / 6;
            }
            return (area, volume);
        }
    }

    private static IfcMesh Empty(IfcMesh like) =>
        IfcMesh.Create(like.Id, like.Name, Array.Empty<IfcVector3>(), Array.Empty<int>());

    private static IfcMesh Concatenate(IfcMesh first, IfcMesh second)
    {
        var vertices = new List<IfcVector3>(first.Vertices.Count + second.Vertices.Count);
        vertices.AddRange(first.Vertices);
        vertices.AddRange(second.Vertices);
        var indices = new List<int>(first.Indices.Count + second.Indices.Count);
        indices.AddRange(first.Indices);
        foreach (int index in second.Indices) indices.Add(index + first.Vertices.Count);
        return IfcMesh.Create(first.Id, first.Name, vertices, indices);
    }

    private readonly record struct Tolerances(double Weld, double Plane, double Area);

    private static bool Overlaps(IfcBoundingBox a, IfcBoundingBox b) =>
        !a.IsEmpty && !b.IsEmpty
        && a.Min.X < b.Max.X && b.Min.X < a.Max.X
        && a.Min.Y < b.Max.Y && b.Min.Y < a.Max.Y
        && a.Min.Z < b.Max.Z && b.Min.Z < a.Max.Z;

    // A union must process touching faces to remove the shared boundary.
    private static bool HasGap(IfcBoundingBox a, IfcBoundingBox b) =>
        a.Max.X < b.Min.X || b.Max.X < a.Min.X
        || a.Max.Y < b.Min.Y || b.Max.Y < a.Min.Y
        || a.Max.Z < b.Min.Z || b.Max.Z < a.Min.Z;

    internal static IfcBoundingBox Union(IfcBoundingBox a, IfcBoundingBox b) => new(
        new(Math.Min(a.Min.X, b.Min.X), Math.Min(a.Min.Y, b.Min.Y), Math.Min(a.Min.Z, b.Min.Z)),
        new(Math.Max(a.Max.X, b.Max.X), Math.Max(a.Max.Y, b.Max.Y), Math.Max(a.Max.Z, b.Max.Z)));

    // Returns the outward-facing triangles of a closed, consistently oriented mesh, or null for any other mesh.
    private static List<Polygon>? ToPolygons(IfcMesh mesh, IfcVector3 origin, Tolerances tolerances)
    {
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        if (indices.Count == 0 || indices.Count % 3 != 0) return null;

        var welded = new Dictionary<(long, long, long), int>();
        var points = new List<IfcVector3>();
        var map = new int[vertices.Count];
        for (int i = 0; i < vertices.Count; i++)
        {
            var v = vertices[i] - origin;
            if (!double.IsFinite(v.X) || !double.IsFinite(v.Y) || !double.IsFinite(v.Z)) return null;
            var key = (Quantize(v.X), Quantize(v.Y), Quantize(v.Z));
            if (!welded.TryGetValue(key, out int index))
            {
                index = points.Count;
                welded.Add(key, index);
                points.Add(v);
            }
            map[i] = index;
        }

        var triangles = new List<int>(indices.Count);
        for (int i = 0; i < indices.Count; i += 3)
        {
            if ((uint)indices[i] >= (uint)map.Length || (uint)indices[i + 1] >= (uint)map.Length
                || (uint)indices[i + 2] >= (uint)map.Length) return null;
            int a = map[indices[i]], b = map[indices[i + 1]], c = map[indices[i + 2]];
            if (a == b || b == c || c == a) continue;
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }
        if (triangles.Count < 12) return null;

        var parts = IfcMeshTopology.GetParts(points.Count, triangles);
        var outwardBounds = IfcBoundingBox.Empty;
        var inwardBounds = IfcBoundingBox.Empty;
        var polygons = new List<Polygon>(triangles.Count / 3);
        foreach (var part in parts)
        {
            if (!part.Closed) return null;
            var shellOrigin = points[part.Indices[0]];
            var bounds = IfcBoundingBox.Empty;
            double volume = 0;
            for (int i = 0; i < part.Indices.Count; i += 3)
            {
                var a = points[part.Indices[i]];
                var b = points[part.Indices[i + 1]];
                var c = points[part.Indices[i + 2]];
                volume += IfcVector3.Dot(a - shellOrigin, IfcVector3.Cross(b - shellOrigin, c - shellOrigin));
                bounds = Union(bounds, new(a, a));
                bounds = Union(bounds, new(b, b));
                bounds = Union(bounds, new(c, c));
            }
            if (volume == 0 || !double.IsFinite(volume)) return null;

            bool inward = volume < 0;
            if (inward) inwardBounds = Union(inwardBounds, bounds);
            else outwardBounds = Union(outwardBounds, bounds);
            // Opposite-wound shells with overlapping bounds may describe a cavity.
            if (Overlaps(inwardBounds, outwardBounds)) return null;

            for (int i = 0; i < part.Indices.Count; i += 3)
            {
                var a = points[part.Indices[i]];
                var b = points[part.Indices[i + 1]];
                var c = points[part.Indices[i + 2]];
                if (inward) (b, c) = (c, b);
                var normal = IfcVector3.Cross(b - a, c - a);
                // Slivers have no reliable plane; the faces around them still bound the volume.
                if (normal.Length * 0.5 <= tolerances.Area) continue;
                polygons.Add(new Polygon([a, b, c], Plane.Through(a, normal)));
            }
        }
        return polygons;

        long Quantize(double value) => (long)Math.Round(value / tolerances.Weld);
    }

    /// <summary>The most open edges the T-junction repair compares with each other.</summary>
    private const int MaxRepairedEdges = 4_000;

    // Triangulates the result polygons. Vertices that split an edge of a neighbouring polygon (T-junctions) are
    // inserted into that edge, so that a closed result is also closed by shared edges and can be used as an operand
    // again.
    private static IfcMesh ToMesh(
        List<Polygon> polygons, int id, string name, IfcVector3 origin, Tolerances tolerances, CoordinateSnapper snapper)
    {
        var points = new List<IfcVector3>();
        var lookup = new Dictionary<(long, long, long), int>();
        var rings = new List<List<int>>(polygons.Count);
        foreach (var polygon in polygons)
        {
            var ring = new List<int>(polygon.Vertices.Length);
            foreach (var corner in polygon.Vertices)
            {
                int index = Index(snapper.Snap(corner));
                if (ring.Count == 0 || ring[^1] != index) ring.Add(index);
            }
            while (ring.Count > 1 && ring[^1] == ring[0]) ring.RemoveAt(ring.Count - 1);
            if (ring.Count >= 3) rings.Add(ring);
        }

        RepairTJunctions(rings, points, tolerances.Plane);

        var vertices = new List<IfcVector3>(points.Count);
        foreach (var point in points) vertices.Add(point + origin);
        var indices = new List<int>();
        foreach (var ring in rings)
        {
            bool fan = ring.Count == 3;
            if (!fan)
            {
                fan = true;
                for (int i = 1; i + 1 < ring.Count && fan; i++)
                    fan = Area(ring[0], ring[i], ring[i + 1]) > tolerances.Area;
            }

            if (fan)
            {
                for (int i = 1; i + 1 < ring.Count; i++)
                {
                    if (Area(ring[0], ring[i], ring[i + 1]) <= tolerances.Area) continue;
                    indices.AddRange([ring[0], ring[i], ring[i + 1]]);
                }
                continue;
            }

            // The polygon is convex but has corners on its edges: fan it from its centroid instead.
            var centroid = IfcVector3.Zero;
            foreach (int index in ring) centroid += points[index];
            centroid *= 1.0 / ring.Count;
            int centre = vertices.Count;
            vertices.Add(centroid + origin);
            points.Add(centroid);
            for (int i = 0; i < ring.Count; i++)
            {
                int a = ring[i], b = ring[(i + 1) % ring.Count];
                if (Area(centre, a, b) <= tolerances.Area) continue;
                indices.AddRange([centre, a, b]);
            }
        }
        return IfcMesh.Create(id, name, vertices, indices);

        double Area(int a, int b, int c) => IfcVector3.Cross(points[b] - points[a], points[c] - points[a]).Length * 0.5;

        int Index(IfcVector3 point)
        {
            var key = ((long)Math.Round(point.X / tolerances.Weld), (long)Math.Round(point.Y / tolerances.Weld),
                (long)Math.Round(point.Z / tolerances.Weld));
            if (!lookup.TryGetValue(key, out int index))
            {
                index = points.Count;
                lookup.Add(key, index);
                points.Add(point);
            }
            return index;
        }
    }

    // Inserts into each edge without an opposite twin the end points of other such edges that lie on it.
    private static void RepairTJunctions(List<List<int>> rings, List<IfcVector3> points, double tolerance)
    {
        var directed = new HashSet<(int, int)>();
        foreach (var ring in rings)
            for (int i = 0; i < ring.Count; i++) directed.Add((ring[i], ring[(i + 1) % ring.Count]));

        var open = new List<(int Ring, int Edge)>();
        var candidates = new HashSet<int>();
        for (int r = 0; r < rings.Count; r++)
        {
            var ring = rings[r];
            for (int i = 0; i < ring.Count; i++)
            {
                int a = ring[i], b = ring[(i + 1) % ring.Count];
                if (directed.Contains((b, a))) continue;
                open.Add((r, i));
                candidates.Add(a);
                candidates.Add(b);
            }
        }
        if (open.Count == 0 || open.Count > MaxRepairedEdges) return;

        var inserts = new Dictionary<(int Ring, int Edge), List<(double T, int Vertex)>>();
        foreach (var (r, i) in open)
        {
            var ring = rings[r];
            int a = ring[i], b = ring[(i + 1) % ring.Count];
            var start = points[a];
            var direction = points[b] - start;
            double lengthSquared = IfcVector3.Dot(direction, direction);
            if (lengthSquared <= tolerance * tolerance) continue;
            double margin = tolerance / Math.Sqrt(lengthSquared);
            foreach (int v in candidates)
            {
                if (v == a || v == b) continue;
                var offset = points[v] - start;
                double t = IfcVector3.Dot(offset, direction) / lengthSquared;
                if (t <= margin || t >= 1 - margin) continue;
                var gap = offset - direction * t;
                if (IfcVector3.Dot(gap, gap) > tolerance * tolerance) continue;
                if (!inserts.TryGetValue((r, i), out var list)) inserts[(r, i)] = list = [];
                list.Add((t, v));
            }
        }

        foreach (var group in inserts.GroupBy(entry => entry.Key.Ring))
        {
            var ring = rings[group.Key];
            var byEdge = group.ToDictionary(entry => entry.Key.Edge, entry => entry.Value);
            var repaired = new List<int>(ring.Count + 4);
            for (int i = 0; i < ring.Count; i++)
            {
                repaired.Add(ring[i]);
                if (!byEdge.TryGetValue(i, out var list)) continue;
                list.Sort((x, y) => x.T.CompareTo(y.T));
                foreach (var (_, vertex) in list)
                    if (repaired[^1] != vertex) repaired.Add(vertex);
            }
            rings[group.Key] = repaired;
        }
    }

    // Builds trees over copies of both operands and applies the operation to them. Null when the work limit is reached.
    private static List<Polygon>? Run(
        List<Polygon> first, List<Polygon> second, double epsilon, Func<Node, Node, double, Budget, List<Polygon>> operation,
        Budget? sharedBudget = null)
    {
        var budget = sharedBudget ?? new Budget(PolygonBudget);
        try
        {
            // The trees flip and split their polygons, so work on copies and keep the operands for a failed operation.
            var a = new Node();
            Build(a, first.ConvertAll(polygon => polygon.Clone()), epsilon, budget);
            var b = new Node();
            Build(b, second.ConvertAll(polygon => polygon.Clone()), epsilon, budget);
            return operation(a, b, epsilon, budget);
        }
        catch (BudgetExceededException)
        {
            return null;
        }
    }

    // A ∩ ¬B: complement A, keep the parts of each boundary outside the other solid, then complement the union back.
    private static List<Polygon> DifferenceOf(Node a, Node b, double epsilon, Budget budget)
    {
        Invert(a);
        ClipTo(a, b, epsilon, budget);
        ClipTo(b, a, epsilon, budget);
        Invert(b);
        ClipTo(b, a, epsilon, budget);
        Invert(b);
        Build(a, AllPolygons(b), epsilon, budget);
        Invert(a);
        return AllPolygons(a);
    }

    // A ∪ B: keep the parts of each boundary outside the other solid. Faces shared by both operands lie on both
    // boundaries; clipping the inverted B against A removes B's copy so that each is kept once.
    private static List<Polygon> UnionOf(Node a, Node b, double epsilon, Budget budget)
    {
        ClipTo(a, b, epsilon, budget);
        ClipTo(b, a, epsilon, budget);
        Invert(b);
        ClipTo(b, a, epsilon, budget);
        Invert(b);
        Build(a, AllPolygons(b), epsilon, budget);
        return AllPolygons(a);
    }

    // A ∩ B = ¬(¬A ∪ ¬B).
    private static List<Polygon> IntersectionOf(Node a, Node b, double epsilon, Budget budget)
    {
        Invert(a);
        ClipTo(b, a, epsilon, budget);
        Invert(b);
        ClipTo(a, b, epsilon, budget);
        ClipTo(b, a, epsilon, budget);
        Build(a, AllPolygons(b), epsilon, budget);
        Invert(a);
        return AllPolygons(a);
    }

    /// <summary>
    /// Moves each coordinate of a result vertex onto the same coordinate of an operand vertex when they differ by no more
    /// than the weld tolerance. Intersection points computed on an operand's face then keep its exact coordinates, so an
    /// axis-aligned cut gives the same bounds as its operands instead of values a few units in the last place away.
    /// </summary>
    private sealed class CoordinateSnapper(double tolerance)
    {
        private readonly List<double> _x = [], _y = [], _z = [];
        private bool _sorted;

        public void Add(List<Polygon> polygons)
        {
            foreach (var polygon in polygons)
            {
                foreach (var v in polygon.Vertices)
                {
                    _x.Add(v.X);
                    _y.Add(v.Y);
                    _z.Add(v.Z);
                }
            }
            _sorted = false;
        }

        public IfcVector3 Snap(IfcVector3 point)
        {
            if (!_sorted)
            {
                _x.Sort();
                _y.Sort();
                _z.Sort();
                _sorted = true;
            }
            return new(Nearest(_x, point.X), Nearest(_y, point.Y), Nearest(_z, point.Z));
        }

        private double Nearest(List<double> values, double value)
        {
            int index = values.BinarySearch(value);
            if (index >= 0) return value;
            index = ~index;
            double best = value, bestDistance = tolerance;
            if (index < values.Count && values[index] - value <= bestDistance)
            {
                best = values[index];
                bestDistance = values[index] - value;
            }
            if (index > 0 && value - values[index - 1] < bestDistance) best = values[index - 1];
            return best;
        }
    }

    private sealed class Budget(int remaining)
    {
        public void Spend(int count)
        {
            remaining -= count;
            if (remaining < 0) throw new BudgetExceededException();
        }
    }

    private sealed class BudgetExceededException : Exception;

    private readonly record struct Plane(IfcVector3 Normal, double Offset)
    {
        public static Plane Through(IfcVector3 point, IfcVector3 normal)
        {
            var unit = normal.Normalized();
            return new Plane(unit, IfcVector3.Dot(unit, point));
        }

        public Plane Flipped() => new(-Normal, -Offset);

        public double Distance(IfcVector3 point) => IfcVector3.Dot(Normal, point) - Offset;
    }

    private sealed class Polygon(IfcVector3[] vertices, Plane plane)
    {
        public IfcVector3[] Vertices { get; private set; } = vertices;
        public Plane Plane { get; private set; } = plane;

        public Polygon Clone() => new((IfcVector3[])Vertices.Clone(), Plane);

        public void Flip()
        {
            Array.Reverse(Vertices);
            Plane = Plane.Flipped();
        }
    }

    private sealed class Node
    {
        public Plane? Plane;
        public Node? Front;
        public Node? Back;
        public List<Polygon> Polygons = [];
    }

    private const int Coplanar = 0;
    private const int InFront = 1;
    private const int Behind = 2;
    private const int Spanning = InFront | Behind;

    // Sorts a polygon into the four lists by its position relative to the plane, splitting it when it crosses.
    private static void Split(
        Plane plane, Polygon polygon, double epsilon, Budget budget,
        List<Polygon> coplanarFront, List<Polygon> coplanarBack, List<Polygon> front, List<Polygon> back)
    {
        var vertices = polygon.Vertices;
        Span<int> sides = vertices.Length <= 64 ? stackalloc int[vertices.Length] : new int[vertices.Length];
        int polygonSide = Coplanar;
        for (int i = 0; i < vertices.Length; i++)
        {
            double distance = plane.Distance(vertices[i]);
            sides[i] = distance < -epsilon ? Behind : distance > epsilon ? InFront : Coplanar;
            polygonSide |= sides[i];
        }

        switch (polygonSide)
        {
            case Coplanar:
                (IfcVector3.Dot(plane.Normal, polygon.Plane.Normal) > 0 ? coplanarFront : coplanarBack).Add(polygon);
                return;
            case InFront:
                front.Add(polygon);
                return;
            case Behind:
                back.Add(polygon);
                return;
        }

        var frontVertices = new List<IfcVector3>(vertices.Length + 1);
        var backVertices = new List<IfcVector3>(vertices.Length + 1);
        for (int i = 0; i < vertices.Length; i++)
        {
            int j = (i + 1) % vertices.Length;
            var current = vertices[i];
            if (sides[i] != Behind) frontVertices.Add(current);
            if (sides[i] != InFront) backVertices.Add(current);
            if ((sides[i] | sides[j]) == Spanning)
            {
                var next = vertices[j];
                double t = (plane.Offset - IfcVector3.Dot(plane.Normal, current))
                    / IfcVector3.Dot(plane.Normal, next - current);
                var crossing = current + (next - current) * t;
                frontVertices.Add(crossing);
                backVertices.Add(crossing);
            }
        }
        budget.Spend(2);
        if (frontVertices.Count >= 3) front.Add(new Polygon([.. frontVertices], polygon.Plane));
        if (backVertices.Count >= 3) back.Add(new Polygon([.. backVertices], polygon.Plane));
    }

    // Adds polygons to the tree, splitting them by the planes already in it. Iterative, as trees can be deep.
    private static void Build(Node root, List<Polygon> polygons, double epsilon, Budget budget)
    {
        var pending = new Stack<(Node Node, List<Polygon> Polygons)>();
        pending.Push((root, polygons));
        while (pending.TryPop(out var item))
        {
            var (node, list) = item;
            if (list.Count == 0) continue;
            node.Plane ??= list[0].Plane;
            var front = new List<Polygon>();
            var back = new List<Polygon>();
            foreach (var polygon in list)
                Split(node.Plane.Value, polygon, epsilon, budget, node.Polygons, node.Polygons, front, back);
            if (front.Count > 0) pending.Push((node.Front ??= new Node(), front));
            if (back.Count > 0) pending.Push((node.Back ??= new Node(), back));
        }
    }

    // Removes the parts of the polygons inside the solid the tree bounds.
    private static List<Polygon> ClipPolygons(Node root, List<Polygon> polygons, double epsilon, Budget budget)
    {
        if (root.Plane is null) return [.. polygons];
        var kept = new List<Polygon>();
        var pending = new Stack<(Node Node, List<Polygon> Polygons)>();
        pending.Push((root, polygons));
        while (pending.TryPop(out var item))
        {
            var (node, list) = item;
            var front = new List<Polygon>();
            var back = new List<Polygon>();
            foreach (var polygon in list)
                Split(node.Plane!.Value, polygon, epsilon, budget, front, back, front, back);
            if (node.Front is not null) pending.Push((node.Front, front));
            else kept.AddRange(front);
            if (node.Back is not null) pending.Push((node.Back, back));
        }
        return kept;
    }

    private static void ClipTo(Node target, Node solid, double epsilon, Budget budget)
    {
        foreach (var node in Nodes(target))
            node.Polygons = ClipPolygons(solid, node.Polygons, epsilon, budget);
    }

    private static void Invert(Node root)
    {
        foreach (var node in Nodes(root))
        {
            foreach (var polygon in node.Polygons) polygon.Flip();
            node.Plane = node.Plane?.Flipped();
            (node.Front, node.Back) = (node.Back, node.Front);
        }
    }

    private static List<Polygon> AllPolygons(Node root)
    {
        var polygons = new List<Polygon>();
        foreach (var node in Nodes(root)) polygons.AddRange(node.Polygons);
        return polygons;
    }

    private static List<Node> Nodes(Node root)
    {
        var nodes = new List<Node>();
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            nodes.Add(node);
            if (node.Front is not null) pending.Push(node.Front);
            if (node.Back is not null) pending.Push(node.Back);
        }
        return nodes;
    }
}
