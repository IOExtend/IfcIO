using System.Diagnostics;
using IfcIO.Clash;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Tests;

namespace ClashBenchmark;

/// <summary>
/// Times the triangle test alone on one pair of meshes: a sphere nested inside a larger one. Their boxes overlap but the
/// surfaces never meet, so both implementations test every candidate triangle pair and the result is "no clash".
/// Sweeping the tessellation shows how the triangle index depends on the size of the triangles: the index
/// inflates every triangle box by 101 times the length of its (unnormalised) normal, which is about 200 times its area
/// in metres, so only meshes with small triangles are pruned.
/// </summary>
internal static class NarrowSweep
{
    private const double MinMeasureMs = 300.0;

    public static bool Run()
    {
        Console.WriteLine("Triangle test on one pair of nested spheres (the inner one 80% of the outer radius), no clash");
        Console.WriteLine();
        Console.WriteLine("  {0,-8} {1,-17} {2,-13} {3,12} {4,13} {5,10} {6,14}", "radius", "triangles/mesh", "triangle edge", "brute force", "indexed", "speed-up", "indexed + build");

        bool allEqual = true;
        var warmupInner = Sphere(0.4, 24, 12);
        var warmupOuter = Sphere(0.5, 24, 12);
        var warmupCache = new MeshTriangleIndexCache();
        Measure(() => ClashReference.CheckMeshIntersection(warmupInner, warmupOuter, out _, out _));
        Measure(() => IfcClashDetector.CheckMeshIntersection(warmupInner, warmupOuter, warmupCache, out _, out _));

        foreach (double radius in new[] { 0.5, 5.0 })
        {
            foreach (var (sides, rings) in new[] { (24, 12), (48, 24), (96, 48), (144, 72) })
            {
                var inner = Sphere(radius * 0.8, sides, rings);
                var outer = Sphere(radius, sides, rings);

                var cache = new MeshTriangleIndexCache();
                bool indexedHit = IfcClashDetector.CheckMeshIntersection(inner, outer, cache, out var indexedPoint, out double indexedDistance);
                bool bruteHit = ClashReference.CheckMeshIntersection(inner, outer, out var brutePoint, out double bruteDistance);
                if (indexedHit != bruteHit || indexedPoint != brutePoint || indexedDistance != bruteDistance)
                {
                    allEqual = false;
                    Console.WriteLine($"  [FAIL] radius {radius}, {inner.TriangleCount} triangles: indexed {indexedHit} {indexedPoint} {indexedDistance}, brute force {bruteHit} {brutePoint} {bruteDistance}");
                }

                double brute = Measure(() => ClashReference.CheckMeshIntersection(inner, outer, out _, out _));
                double indexed = Measure(() => IfcClashDetector.CheckMeshIntersection(inner, outer, cache, out _, out _));
                double indexedWithBuild = Measure(() => IfcClashDetector.CheckMeshIntersection(inner, outer, new MeshTriangleIndexCache(), out _, out _));
                double edgeCm = radius * Math.PI / rings * 100.0;
                Console.WriteLine("  {0,-8} {1,-17:N0} {2,-13} {3,12} {4,13} {5,10} {6,14}",
                    $"{radius} m", inner.TriangleCount, $"{edgeCm:0.0} cm", FormatMs(brute), FormatMs(indexed), $"{brute / indexed:0.00}x", FormatMs(indexedWithBuild));
            }
        }

        Console.WriteLine();
        Console.WriteLine(allEqual ? "Results identical." : "RESULTS DIFFER.");
        return allEqual;
    }

    private static IfcMesh Sphere(double radius, int sides, int rings)
    {
        var (vertices, indices) = SyntheticModel.Meshes.Sphere(IfcVector3.Zero, radius, sides, rings);
        return IfcMesh.Create(0, "sphere", vertices, indices);
    }

    private static double Measure(Func<bool> action)
    {
        var sw = Stopwatch.StartNew();
        action();
        double first = sw.Elapsed.TotalMilliseconds;
        if (first >= MinMeasureMs) return first;

        sw.Restart();
        int runs = 0;
        while (sw.Elapsed.TotalMilliseconds < MinMeasureMs || runs < 2)
        {
            action();
            runs++;
        }
        return sw.Elapsed.TotalMilliseconds / runs;
    }

    private static string FormatMs(double ms) => ms switch
    {
        < 10 => $"{ms:0.00} ms",
        < 100 => $"{ms:0.0} ms",
        _ => $"{ms:N0} ms",
    };
}
