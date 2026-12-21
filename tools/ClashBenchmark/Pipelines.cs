using System.Diagnostics;
using System.Runtime.InteropServices;
using IfcIO;
using IfcIO.Clash;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Tests;

namespace ClashBenchmark;

/// <summary>A generated model (or a pair of models) and the settings a clash run uses on it.</summary>
internal sealed class Scenario
{
    public required SyntheticModel.Result Generated { get; init; }
    public required IfcClashOptions Options { get; init; }
    public required double ClusterDistance { get; init; }

    public IfcModel ModelA => Generated.Primary;

    /// <summary>The second model of a two-model run, or <see langword="null"/> for a self-clash run.</summary>
    public IfcModel? ModelB => Generated.Mep;

    public bool IsSelf => ModelB is null;

    /// <summary>Elements with a mesh, in the order the detector visits them (the synthetic models have no mesh-less elements).</summary>
    public required List<(IfcElement Element, IfcMesh Mesh)> ElementsA { get; init; }

    /// <summary>The elements checked against <see cref="ElementsA"/>; the same list in a self-clash run.</summary>
    public required List<(IfcElement Element, IfcMesh Mesh)> ElementsB { get; init; }

    public double Tolerance => Math.Max(0.0, Options.Tolerance);

    public static Scenario Create(int elements, int seed, bool cross, int segments, double tolerance, double clusterDistance)
    {
        var generated = SyntheticModel.Generate(elements, seed, cross, segments);
        var a = Participating(generated.Primary);
        var b = generated.Mep is null ? a : Participating(generated.Mep);
        return new Scenario
        {
            Generated = generated,
            Options = new IfcClashOptions { Tolerance = tolerance },
            ClusterDistance = clusterDistance,
            ElementsA = a,
            ElementsB = b,
        };
    }

    private static List<(IfcElement, IfcMesh)> Participating(IfcModel model)
    {
        var list = new List<(IfcElement, IfcMesh)>();
        foreach (var element in model.AllElements)
        {
            if (element.Mesh is { } mesh && mesh.Vertices.Count >= 3 && mesh.Indices.Count >= 3) list.Add((element, mesh));
        }
        return list;
    }
}

/// <summary>One implementation of the clash pipeline, exposed phase by phase.</summary>
internal interface IClashPipeline
{
    /// <summary>Element pairs (positions in the A and B lists, ascending) whose boxes overlap within the tolerance.</summary>
    List<(int A, int B)> BroadPhase(Scenario scenario);

    /// <summary>Runs the triangle test on the candidate pairs and returns the clashes it finds, ungrouped.</summary>
    IfcClashReport NarrowPhase(Scenario scenario, List<(int A, int B)> pairs);

    /// <summary>Groups the clashes of <paramref name="report"/> by proximity, in place.</summary>
    int Group(IfcClashReport report, double clusterDistance);

    /// <summary>Broad and narrow phase through the public detector entry point.</summary>
    IfcClashReport Detect(Scenario scenario);
}

/// <summary>
/// The shipped code. The phase methods call the building blocks <c>DetectClashes</c> is made of (the AABB tree and
/// the triangle index cache); <see cref="Detect"/> and <see cref="Group"/> call the public API.
/// </summary>
internal sealed class IndexedPipeline : IClashPipeline
{
    public List<(int A, int B)> BroadPhase(Scenario scenario)
    {
        var elementsB = scenario.ElementsB;
        var ids = new List<int>(elementsB.Count);
        var boxes = new List<IfcBoundingBox>(elementsB.Count);
        for (int j = 0; j < elementsB.Count; j++)
        {
            var box = elementsB[j].Mesh.BoundingBox;
            if (box.IsEmpty) continue;
            ids.Add(j);
            boxes.Add(box);
        }
        var tree = AabbTree.Build(CollectionsMarshal.AsSpan(ids), CollectionsMarshal.AsSpan(boxes));

        double tol = scenario.Tolerance;
        var pairs = new List<(int, int)>();
        var candidates = new List<int>();
        for (int i = 0; i < scenario.ElementsA.Count; i++)
        {
            var boxA = scenario.ElementsA[i].Mesh.BoundingBox;
            if (boxA.IsEmpty) continue;

            candidates.Clear();
            tree.Query(boxA, tol, candidates);
            candidates.Sort();
            foreach (int j in candidates)
            {
                if (scenario.IsSelf && j <= i) continue;
                pairs.Add((i, j));
            }
        }
        return pairs;
    }

    public IfcClashReport NarrowPhase(Scenario scenario, List<(int A, int B)> pairs)
    {
        var report = NewReport(scenario);
        var cache = new MeshTriangleIndexCache();
        foreach (var (i, j) in pairs)
        {
            var (elementA, meshA) = scenario.ElementsA[i];
            var (elementB, meshB) = scenario.ElementsB[j];
            if (IfcClashDetector.CheckMeshIntersection(meshA, meshB, cache, out var point, out double distance))
            {
                report.Clashes.Add(NewClash(scenario, elementA, elementB, point, distance));
            }
        }
        return report;
    }

    public int Group(IfcClashReport report, double clusterDistance) => report.GroupByProximity(clusterDistance);

    public IfcClashReport Detect(Scenario scenario) =>
        scenario.IsSelf
            ? IfcClashDetector.DetectClashes(scenario.ModelA, scenario.Options)
            : IfcClashDetector.DetectClashes(scenario.ModelA, scenario.ModelB!, scenario.Options);

    internal static IfcClashReport NewReport(Scenario scenario) => new()
    {
        ModelAName = scenario.ModelA.ProjectName,
        ModelBName = scenario.ModelB?.ProjectName,
        Tolerance = scenario.Options.Tolerance,
    };

    internal static IfcClashResult NewClash(Scenario scenario, IfcElement a, IfcElement b, IfcVector3 point, double distance) => new()
    {
        ElementA = a,
        ElementB = b,
        ClashPoint = point,
        Distance = distance,
        ClashType = scenario.Options.ClashType,
    };
}

/// <summary>
/// The brute-force implementation the repository carried before the spatial index, kept in
/// <c>tests/IfcIO.Tests/ClashReference.cs</c>: every pair of elements, every pair of triangles, every pair of clashes.
/// </summary>
internal sealed class BruteForcePipeline : IClashPipeline
{
    public List<(int A, int B)> BroadPhase(Scenario scenario)
    {
        double tol = scenario.Tolerance;
        var pairs = new List<(int, int)>();
        var elementsA = scenario.ElementsA;
        var elementsB = scenario.ElementsB;
        for (int i = 0; i < elementsA.Count; i++)
        {
            var boxA = elementsA[i].Mesh.BoundingBox;
            if (boxA.IsEmpty) continue;

            var expanded = new IfcBoundingBox(
                new IfcVector3(boxA.Min.X - tol, boxA.Min.Y - tol, boxA.Min.Z - tol),
                new IfcVector3(boxA.Max.X + tol, boxA.Max.Y + tol, boxA.Max.Z + tol));

            for (int j = scenario.IsSelf ? i + 1 : 0; j < elementsB.Count; j++)
            {
                var boxB = elementsB[j].Mesh.BoundingBox;
                if (boxB.IsEmpty) continue;
                if (Overlap(expanded, boxB)) pairs.Add((i, j));
            }
        }
        return pairs;
    }

    public IfcClashReport NarrowPhase(Scenario scenario, List<(int A, int B)> pairs)
    {
        var report = IndexedPipeline.NewReport(scenario);
        foreach (var (i, j) in pairs)
        {
            var (elementA, meshA) = scenario.ElementsA[i];
            var (elementB, meshB) = scenario.ElementsB[j];
            if (ClashReference.CheckMeshIntersection(meshA, meshB, out var point, out double distance))
            {
                report.Clashes.Add(IndexedPipeline.NewClash(scenario, elementA, elementB, point, distance));
            }
        }
        return report;
    }

    public int Group(IfcClashReport report, double clusterDistance) => ClashReference.GroupByProximity(report, clusterDistance);

    public IfcClashReport Detect(Scenario scenario) =>
        scenario.IsSelf
            ? ClashReference.DetectClashes(scenario.ModelA, scenario.Options)
            : ClashReference.DetectClashes(scenario.ModelA, scenario.ModelB!, scenario.Options);

    private static bool Overlap(IfcBoundingBox a, IfcBoundingBox b) =>
        a.Min.X <= b.Max.X && a.Max.X >= b.Min.X &&
        a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y &&
        a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;
}

/// <summary>Times of one pipeline, in milliseconds, each the median over the repetitions.</summary>
internal sealed record PipelineTimes(double BroadMs, double NarrowMs, double GroupingMs, double DetectMs, double AllocatedMiB)
{
    public double PhaseSumMs => BroadMs + NarrowMs + GroupingMs;

    /// <summary>The public <c>DetectClashes</c> plus <c>GroupByProximity</c>.</summary>
    public double EndToEndMs => DetectMs + GroupingMs;
}

/// <summary>What a pipeline produced in its last repetition, for comparing pipelines and phases.</summary>
internal sealed class PipelineOutputs
{
    public required List<(int A, int B)> Pairs { get; init; }

    /// <summary>The clashes the narrow phase found on the broad-phase pairs.</summary>
    public required IfcClashReport PhaseClashes { get; init; }

    /// <summary><see cref="PhaseClashes"/> after grouping.</summary>
    public required IfcClashReport PhaseGrouped { get; init; }

    /// <summary>The report of the public <c>DetectClashes</c>.</summary>
    public required IfcClashReport DetectClashes { get; init; }

    /// <summary><see cref="DetectClashes"/> after grouping.</summary>
    public required IfcClashReport DetectGrouped { get; init; }

    public required int Groups { get; init; }
}

internal static class Measurement
{
    public static (PipelineTimes Times, PipelineOutputs Outputs) Run(IClashPipeline pipeline, Scenario scenario, int repeat)
    {
        var broad = new List<double>();
        var narrow = new List<double>();
        var grouping = new List<double>();
        var detect = new List<double>();
        var allocated = new List<double>();
        PipelineOutputs? outputs = null;

        for (int rep = 0; rep < repeat; rep++)
        {
            Settle();
            var sw = Stopwatch.StartNew();
            var pairs = pipeline.BroadPhase(scenario);
            broad.Add(sw.Elapsed.TotalMilliseconds);

            Settle();
            sw.Restart();
            var phaseClashes = pipeline.NarrowPhase(scenario, pairs);
            narrow.Add(sw.Elapsed.TotalMilliseconds);

            var phaseGrouped = Copy(phaseClashes);
            Settle();
            sw.Restart();
            int groups = pipeline.Group(phaseGrouped, scenario.ClusterDistance);
            grouping.Add(sw.Elapsed.TotalMilliseconds);

            Settle();
            long before = GC.GetTotalAllocatedBytes(precise: true);
            sw.Restart();
            var detected = pipeline.Detect(scenario);
            detect.Add(sw.Elapsed.TotalMilliseconds);
            allocated.Add((GC.GetTotalAllocatedBytes(precise: true) - before) / (1024.0 * 1024.0));

            // Not timed: grouping the detector's own report, to compare it with the phase output.
            var detectGrouped = Copy(detected);
            int detectGroups = pipeline.Group(detectGrouped, scenario.ClusterDistance);
            if (detectGroups != groups) throw new InvalidOperationException($"Grouping created {groups} groups on the phase output but {detectGroups} on the detector output.");

            outputs = new PipelineOutputs
            {
                Pairs = pairs,
                PhaseClashes = phaseClashes,
                PhaseGrouped = phaseGrouped,
                DetectClashes = detected,
                DetectGrouped = detectGrouped,
                Groups = groups,
            };
        }

        var times = new PipelineTimes(Median(broad), Median(narrow), Median(grouping), Median(detect), Median(allocated));
        return (times, outputs!);
    }

    /// <summary>A report with the same header and clashes (the same objects) and no groups, so grouping can run again.</summary>
    public static IfcClashReport Copy(IfcClashReport source)
    {
        var copy = new IfcClashReport
        {
            ModelAName = source.ModelAName,
            ModelBName = source.ModelBName,
            Tolerance = source.Tolerance,
        };
        copy.Clashes.AddRange(source.Clashes);
        return copy;
    }

    private static void Settle()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static double Median(List<double> values)
    {
        var sorted = values.Order().ToList();
        int n = sorted.Count;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) / 2.0;
    }
}
