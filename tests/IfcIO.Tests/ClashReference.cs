using System.Diagnostics;
using System.Globalization;
using IfcIO.Clash;
using IfcIO.Geometry;
using IfcIO.Model;

namespace IfcIO.Tests;

/// <summary>
/// The brute-force clash detection and proximity grouping of main@462db4a, kept verbatim as a reference
/// for the spatial-index implementation. It uses only the public IfcIO API and the BCL (no xUnit), so the
/// clash benchmark can link this file too.
/// </summary>
internal static class ClashReference
{
    /// <summary>Brute-force copy of <see cref="IfcClashDetector.DetectClashes(IfcModel, IfcModel, IfcClashOptions?)"/>.</summary>
    public static IfcClashReport DetectClashes(IfcModel modelA, IfcModel modelB, IfcClashOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(modelA);
        ArgumentNullException.ThrowIfNull(modelB);

        options ??= new IfcClashOptions();
        var sw = Stopwatch.StartNew();

        var report = new IfcClashReport
        {
            ModelAName = modelA.ProjectName,
            ModelBName = modelB.ProjectName,
            Tolerance = options.Tolerance,
        };

        var elemsA = GetParticipatingElements(modelA, options.SelectorA);
        var elemsB = GetParticipatingElements(modelB, options.SelectorB);

        var storeyMapA = BuildStoreyMap(modelA);
        var storeyMapB = BuildStoreyMap(modelB);

        double tol = Math.Max(0.0, options.Tolerance);

        foreach (var (elemA, meshA) in elemsA)
        {
            var boxA = meshA.BoundingBox;
            if (boxA.IsEmpty) continue;

            var expandedBoxA = new IfcBoundingBox(
                new IfcVector3(boxA.Min.X - tol, boxA.Min.Y - tol, boxA.Min.Z - tol),
                new IfcVector3(boxA.Max.X + tol, boxA.Max.Y + tol, boxA.Max.Z + tol)
            );

            storeyMapA.TryGetValue(elemA, out var sA);

            foreach (var (elemB, meshB) in elemsB)
            {
                if (options.ExcludeSameType && elemA.IfcType.Equals(elemB.IfcType, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (options.ExcludeSameStorey && sA is not null && storeyMapB.TryGetValue(elemB, out var sB) && sA.Name.Equals(sB.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var boxB = meshB.BoundingBox;
                if (boxB.IsEmpty) continue;

                // Broad phase: AABB overlap check
                if (!BoxesOverlap(expandedBoxA, boxB))
                {
                    continue;
                }

                // Narrow phase
                if (NarrowPhase(elemA, meshA, elemB, meshB, options.ClashType, tol) is { } clash)
                {
                    report.Clashes.Add(clash);
                }
            }
        }

        sw.Stop();
        report.Elapsed = sw.Elapsed;
        return report;
    }

    /// <summary>Brute-force copy of <see cref="IfcClashDetector.DetectClashes(IfcModel, IfcClashOptions?)"/>.</summary>
    public static IfcClashReport DetectClashes(IfcModel model, IfcClashOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        options ??= new IfcClashOptions();
        var sw = Stopwatch.StartNew();

        var report = new IfcClashReport
        {
            ModelAName = model.ProjectName,
            Tolerance = options.Tolerance,
        };

        var elems = GetParticipatingElements(model, options.SelectorA);
        var storeyMap = BuildStoreyMap(model);
        double tol = Math.Max(0.0, options.Tolerance);

        int count = elems.Count;
        for (int i = 0; i < count; i++)
        {
            var (elemA, meshA) = elems[i];
            var boxA = meshA.BoundingBox;
            if (boxA.IsEmpty) continue;

            var expandedBoxA = new IfcBoundingBox(
                new IfcVector3(boxA.Min.X - tol, boxA.Min.Y - tol, boxA.Min.Z - tol),
                new IfcVector3(boxA.Max.X + tol, boxA.Max.Y + tol, boxA.Max.Z + tol)
            );

            storeyMap.TryGetValue(elemA, out var sA);

            for (int j = i + 1; j < count; j++)
            {
                var (elemB, meshB) = elems[j];

                if (options.ExcludeSameType && elemA.IfcType.Equals(elemB.IfcType, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (options.ExcludeSameStorey && sA is not null && storeyMap.TryGetValue(elemB, out var sB) && ReferenceEquals(sA, sB))
                {
                    continue;
                }

                var boxB = meshB.BoundingBox;
                if (boxB.IsEmpty) continue;

                if (!BoxesOverlap(expandedBoxA, boxB))
                {
                    continue;
                }

                if (NarrowPhase(elemA, meshA, elemB, meshB, options.ClashType, tol) is { } clash)
                {
                    report.Clashes.Add(clash);
                }
            }
        }

        sw.Stop();
        report.Elapsed = sw.Elapsed;
        return report;
    }

    /// <summary>
    /// The narrow phase of one pair. A hard clash uses the brute-force triangle test below. <c>Clearance</c> and
    /// <c>Duplicates</c> use the detector's own test, which <c>IfcClashDetectorTests</c> covers: this class checks the
    /// broad phase, which only decides which pairs reach that test.
    /// </summary>
    private static IfcClashResult? NarrowPhase(IfcElement elemA, IfcMesh meshA, IfcElement elemB, IfcMesh meshB,
        IfcClashType type, double tolerance)
    {
        if (type != IfcClashType.Hard)
            return IfcClashDetector.TestPair(elemA, meshA, elemB, meshB, type, tolerance, new MeshTriangleIndexCache());

        return CheckMeshIntersection(meshA, meshB, out var clashPoint, out double distance)
            ? new IfcClashResult
            {
                ElementA = elemA,
                ElementB = elemB,
                ClashPoint = clashPoint,
                Distance = distance,
                ClashType = type,
            }
            : null;
    }

    /// <summary>Brute-force copy of <see cref="IfcClashDetector.CheckMeshIntersection"/>.</summary>
    public static bool CheckMeshIntersection(IfcMesh meshA, IfcMesh meshB, out IfcVector3 clashPoint, out double distance)
    {
        var vertsA = meshA.Vertices;
        var idxA = meshA.Indices;
        var vertsB = meshB.Vertices;
        var idxB = meshB.Indices;

        int triCountA = idxA.Count / 3;
        int triCountB = idxB.Count / 3;

        for (int i = 0; i < triCountA; i++)
        {
            var a0 = vertsA[idxA[i * 3]];
            var a1 = vertsA[idxA[i * 3 + 1]];
            var a2 = vertsA[idxA[i * 3 + 2]];

            for (int j = 0; j < triCountB; j++)
            {
                var b0 = vertsB[idxB[j * 3]];
                var b1 = vertsB[idxB[j * 3 + 1]];
                var b2 = vertsB[idxB[j * 3 + 2]];

                if (IfcClashDetector.TrianglesIntersect(a0, a1, a2, b0, b1, b2, out var pt))
                {
                    clashPoint = pt;
                    // Compute penetration depth approximation
                    var centerA = (a0 + a1 + a2) * (1.0 / 3.0);
                    var centerB = (b0 + b1 + b2) * (1.0 / 3.0);
                    distance = -(centerA - centerB).Length;
                    return true;
                }
            }
        }

        clashPoint = IfcVector3.Zero;
        distance = 0.0;
        return false;
    }

    /// <summary>Brute-force copy of <see cref="IfcClashGrouper.GroupByProximity"/>.</summary>
    public static int GroupByProximity(
        IfcClashReport report,
        double clusterDistance = 1.0,
        string groupPrefix = "Cluster",
        int minGroupSize = 2)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Clashes.Count < minGroupSize) return 0;

        int n = report.Clashes.Count;
        var ds = new DisjointSet(n);
        double distSqThreshold = clusterDistance * clusterDistance;

        for (int i = 0; i < n; i++)
        {
            var ptA = report.Clashes[i].ClashPoint;
            for (int j = i + 1; j < n; j++)
            {
                var ptB = report.Clashes[j].ClashPoint;
                double dx = ptA.X - ptB.X;
                double dy = ptA.Y - ptB.Y;
                double dz = ptA.Z - ptB.Z;
                double dSq = dx * dx + dy * dy + dz * dz;

                if (dSq <= distSqThreshold)
                {
                    ds.Union(i, j);
                }
            }
        }

        var clusters = new Dictionary<int, List<IfcClashResult>>();
        for (int i = 0; i < n; i++)
        {
            int root = ds.Find(i);
            if (!clusters.TryGetValue(root, out var list))
            {
                list = [];
                clusters[root] = list;
            }
            list.Add(report.Clashes[i]);
        }

        int groupsCreated = 0;
        var toRemoveFromClashes = new HashSet<IfcClashResult>();

        foreach (var cluster in clusters.Values)
        {
            if (cluster.Count >= minGroupSize)
            {
                groupsCreated++;
                string groupName = $"{groupPrefix} {report.Groups.Count + 1}";
                var group = new IfcClashGroup(groupName, cluster[0].Status)
                {
                    Description = $"Spatial cluster of {cluster.Count} clashes within {clusterDistance:F2} m proximity.",
                    GridLocation = cluster[0].GridLocation,
                };

                foreach (var clash in cluster)
                {
                    group.AddClash(clash);
                    toRemoveFromClashes.Add(clash);
                }

                report.Groups.Add(group);
            }
        }

        report.Clashes.RemoveAll(toRemoveFromClashes.Contains);
        return groupsCreated;
    }

    /// <summary>
    /// Describes the first difference between two reports, or returns <see langword="null"/> when they match.
    /// Ignores <see cref="IfcClashResult.Id"/>, <see cref="IfcClashGroup.GroupGuid"/> and <see cref="IfcClashReport.Elapsed"/>;
    /// compares elements by reference and doubles bit for bit.
    /// </summary>
    public static string? FirstDifference(IfcClashReport expected, IfcClashReport actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);

        if (!string.Equals(expected.ModelAName, actual.ModelAName, StringComparison.Ordinal))
            return $"ModelAName: expected '{expected.ModelAName}', actual '{actual.ModelAName}'";
        if (!string.Equals(expected.ModelBName, actual.ModelBName, StringComparison.Ordinal))
            return $"ModelBName: expected '{expected.ModelBName}', actual '{actual.ModelBName}'";
        if (!SameBits(expected.Tolerance, actual.Tolerance))
            return $"Tolerance: expected {Format(expected.Tolerance)}, actual {Format(actual.Tolerance)}";

        string? diff = CompareClashes("Clashes", expected.Clashes, actual.Clashes);
        if (diff is not null) return diff;

        if (expected.Groups.Count != actual.Groups.Count)
            return $"Groups.Count: expected {expected.Groups.Count}, actual {actual.Groups.Count}";

        for (int g = 0; g < expected.Groups.Count; g++)
        {
            var e = expected.Groups[g];
            var a = actual.Groups[g];
            string at = $"Groups[{g}]";
            if (!string.Equals(e.Name, a.Name, StringComparison.Ordinal))
                return $"{at}.Name: expected '{e.Name}', actual '{a.Name}'";
            if (!string.Equals(e.Status, a.Status, StringComparison.Ordinal))
                return $"{at}.Status: expected '{e.Status}', actual '{a.Status}'";
            if (!string.Equals(e.Description, a.Description, StringComparison.Ordinal))
                return $"{at}.Description: expected '{e.Description}', actual '{a.Description}'";
            if (!string.Equals(e.GridLocation, a.GridLocation, StringComparison.Ordinal))
                return $"{at}.GridLocation: expected '{e.GridLocation}', actual '{a.GridLocation}'";
            if (!string.Equals(e.AssignedTo, a.AssignedTo, StringComparison.Ordinal))
                return $"{at}.AssignedTo: expected '{e.AssignedTo}', actual '{a.AssignedTo}'";

            diff = CompareClashes($"{at}.Clashes", e.Clashes, a.Clashes);
            if (diff is not null) return diff;
        }

        return null;
    }

    private static string? CompareClashes(string at, List<IfcClashResult> expected, List<IfcClashResult> actual)
    {
        if (expected.Count != actual.Count)
            return $"{at}.Count: expected {expected.Count}, actual {actual.Count}";

        for (int i = 0; i < expected.Count; i++)
        {
            var e = expected[i];
            var a = actual[i];
            string item = $"{at}[{i}]";
            if (!ReferenceEquals(e.ElementA, a.ElementA))
                return $"{item}.ElementA: expected #{e.ElementA.Id} '{e.ElementA.Name}', actual #{a.ElementA.Id} '{a.ElementA.Name}'";
            if (!ReferenceEquals(e.ElementB, a.ElementB))
                return $"{item}.ElementB: expected #{e.ElementB.Id} '{e.ElementB.Name}', actual #{a.ElementB.Id} '{a.ElementB.Name}'";
            if (!SameBits(e.ClashPoint.X, a.ClashPoint.X) || !SameBits(e.ClashPoint.Y, a.ClashPoint.Y) || !SameBits(e.ClashPoint.Z, a.ClashPoint.Z))
                return $"{item}.ClashPoint: expected {Format(e.ClashPoint)}, actual {Format(a.ClashPoint)}";
            if (!SameBits(e.Distance, a.Distance))
                return $"{item}.Distance: expected {Format(e.Distance)}, actual {Format(a.Distance)}";
            if (e.ClashType != a.ClashType)
                return $"{item}.ClashType: expected {e.ClashType}, actual {a.ClashType}";
            if (!string.Equals(e.Status, a.Status, StringComparison.Ordinal))
                return $"{item}.Status: expected '{e.Status}', actual '{a.Status}'";
            if (!string.Equals(e.GridLocation, a.GridLocation, StringComparison.Ordinal))
                return $"{item}.GridLocation: expected '{e.GridLocation}', actual '{a.GridLocation}'";
            if (!string.Equals(e.AssignedTo, a.AssignedTo, StringComparison.Ordinal))
                return $"{item}.AssignedTo: expected '{e.AssignedTo}', actual '{a.AssignedTo}'";
            if (!string.Equals(e.Description, a.Description, StringComparison.Ordinal))
                return $"{item}.Description: expected '{e.Description}', actual '{a.Description}'";
        }

        return null;
    }

    private static bool SameBits(double x, double y) =>
        BitConverter.DoubleToInt64Bits(x) == BitConverter.DoubleToInt64Bits(y);

    private static string Format(double value) =>
        value.ToString("R", CultureInfo.InvariantCulture);

    private static string Format(IfcVector3 v) =>
        $"({Format(v.X)}, {Format(v.Y)}, {Format(v.Z)})";

    private static bool BoxesOverlap(IfcBoundingBox a, IfcBoundingBox b)
    {
        return a.Min.X <= b.Max.X && a.Max.X >= b.Min.X &&
               a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y &&
               a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;
    }

    private static List<(IfcElement Element, IfcMesh Mesh)> GetParticipatingElements(IfcModel model, string? selector)
    {
        var elements = !string.IsNullOrEmpty(selector)
            ? model.Select(selector)
            : model.AllElements;

        var list = new List<(IfcElement, IfcMesh)>();
        foreach (var elem in elements)
        {
            var mesh = elem.GetEffectiveMesh();
            if (mesh is not null && mesh.Vertices.Count >= 3 && mesh.Indices.Count >= 3)
            {
                list.Add((elem, mesh));
            }
        }
        return list;
    }

    private static Dictionary<IfcElement, IfcBuildingStorey> BuildStoreyMap(IfcModel model)
    {
        var map = new Dictionary<IfcElement, IfcBuildingStorey>(ReferenceEqualityComparer.Instance);
        foreach (var storey in model.Storeys)
        {
            foreach (var elem in storey.Elements)
            {
                map[elem] = storey;
            }
        }
        return map;
    }

    private sealed class DisjointSet
    {
        private readonly int[] _parent;
        private readonly int[] _rank;

        public DisjointSet(int size)
        {
            _parent = new int[size];
            _rank = new int[size];
            for (int i = 0; i < size; i++) _parent[i] = i;
        }

        public int Find(int i)
        {
            if (_parent[i] != i) _parent[i] = Find(_parent[i]);
            return _parent[i];
        }

        public void Union(int x, int y)
        {
            int rx = Find(x);
            int ry = Find(y);
            if (rx == ry) return;

            if (_rank[rx] < _rank[ry]) _parent[rx] = ry;
            else if (_rank[rx] > _rank[ry]) _parent[ry] = rx;
            else
            {
                _parent[ry] = rx;
                _rank[rx]++;
            }
        }
    }
}
