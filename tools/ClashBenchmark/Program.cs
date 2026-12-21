using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClashBenchmark;
using IfcIO.Tests;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

if (!Options.TryParse(args, out var options, out string? error))
{
    if (error is not null) Console.Error.WriteLine(error);
    Console.Error.WriteLine(Options.Usage);
    return error is null ? 0 : 1;
}

Console.WriteLine("IfcIO clash benchmark");
Console.WriteLine($"  runtime   {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription}, {Environment.ProcessorCount} logical cores");
Console.WriteLine($"  settings  {(options.Cross ? "two-model clash (structure and architecture vs MEP)" : "self clash")}, seed {options.Seed}, tolerance {options.Tolerance} m, " +
                  $"cluster distance {options.ClusterDistance} m, {options.Segments}-sided round members, median of {options.Repeat} run(s)");
#if DEBUG
Console.WriteLine("  WARNING   Debug build: the numbers are not representative. Use -c Release.");
#endif

if (options.NarrowSweep)
{
    return NarrowSweep.Run() ? 0 : 2;
}

// One small pass so the JIT and the first-call costs are not in the first measurement.
{
    var warmup = Scenario.Create(600, options.Seed, options.Cross, options.Segments, options.Tolerance, options.ClusterDistance);
    Measurement.Run(new IndexedPipeline(), warmup, 1);
    Measurement.Run(new BruteForcePipeline(), warmup, 1);
}

var runs = new List<RunResult>();
if (options.ReferenceElements > 0)
{
    runs.Add(RunScenario(options.ReferenceElements, withReference: true, options));
}
if (options.Elements > 0 && options.Elements != options.ReferenceElements)
{
    runs.Add(RunScenario(options.Elements, withReference: false, options));
}

using (var process = Process.GetCurrentProcess())
{
    Console.WriteLine();
    Console.WriteLine($"Peak working set of the whole process: {process.PeakWorkingSet64 / (1024.0 * 1024.0):N0} MiB");
}

if (options.JsonPath is not null)
{
    WriteJson(options.JsonPath, options, runs);
    Console.WriteLine($"Wrote {options.JsonPath}");
}

bool allOk = runs.All(run => run.Checks.All(check => check.Difference is null));
Console.WriteLine();
Console.WriteLine(allOk ? "All equality checks passed." : "EQUALITY CHECK FAILED: the indexed pipeline does not match.");
return allOk ? 0 : 2;

static RunResult RunScenario(int elements, bool withReference, Options options)
{
    Console.WriteLine();
    var generation = Stopwatch.StartNew();
    var scenario = Scenario.Create(elements, options.Seed, options.Cross, options.Segments, options.Tolerance, options.ClusterDistance);
    var generated = scenario.Generated;
    Console.WriteLine($"== {elements:N0} elements{(withReference ? ": indexed vs brute force" : ": indexed only")} ==");
    Console.WriteLine($"  model     {generated.Elements:N0} elements, {generated.Triangles:N0} triangles, {generated.Buildings} building(s) (generated in {generation.Elapsed.TotalMilliseconds:N0} ms)");

    var (indexedTimes, indexed) = Measurement.Run(new IndexedPipeline(), scenario, options.Repeat);
    PipelineTimes? referenceTimes = null;
    PipelineOutputs? reference = null;
    if (withReference)
    {
        (referenceTimes, reference) = Measurement.Run(new BruteForcePipeline(), scenario, options.Repeat);
    }

    int clashes = indexed.PhaseClashes.Clashes.Count;
    int ungrouped = indexed.PhaseGrouped.Clashes.Count;
    Console.WriteLine($"  result    {indexed.Pairs.Count:N0} candidate pairs, {clashes:N0} clashes, {indexed.Groups:N0} groups (clusters of 2 or more), {ungrouped:N0} clashes left ungrouped");
    var byType = indexed.PhaseClashes.Clashes
        .GroupBy(c => string.CompareOrdinal(c.ElementA.IfcType, c.ElementB.IfcType) <= 0 ? (c.ElementA.IfcType, c.ElementB.IfcType) : (c.ElementB.IfcType, c.ElementA.IfcType))
        .OrderByDescending(g => g.Count())
        .Take(6)
        .Select(g => $"{g.Key.Item1[3..].ToLowerInvariant()}/{g.Key.Item2[3..].ToLowerInvariant()} {g.Count():N0}");
    Console.WriteLine($"  clashes   mostly {string.Join(", ", byType)}");
    Console.WriteLine();

    PrintTimes(indexedTimes, referenceTimes);

    var checks = Verify(indexed, reference, withReference);
    Console.WriteLine();
    foreach (var check in checks)
    {
        Console.WriteLine(check.Difference is null ? $"  [ok]   {check.Name}" : $"  [FAIL] {check.Name}: {check.Difference}");
    }

    return new RunResult(elements, generated.Elements, generated.Buildings, generated.Triangles, indexed.Pairs.Count, clashes, indexed.Groups, ungrouped, indexedTimes, referenceTimes, checks);
}

static void PrintTimes(PipelineTimes indexed, PipelineTimes? reference)
{
    var rows = new List<(string Name, double Indexed, double? Reference)>
    {
        ("broad phase", indexed.BroadMs, reference?.BroadMs),
        ("narrow phase", indexed.NarrowMs, reference?.NarrowMs),
        ("grouping", indexed.GroupingMs, reference?.GroupingMs),
        ("total (sum of the phases)", indexed.PhaseSumMs, reference?.PhaseSumMs),
        ("end to end: DetectClashes + GroupByProximity", indexed.EndToEndMs, reference?.EndToEndMs),
    };

    string header = reference is null ? "  {0,-47} {1,12}" : "  {0,-47} {1,12} {2,14} {3,10}";
    Console.WriteLine(string.Format(CultureInfo.InvariantCulture, header, "phase", "indexed", "brute force", "speed-up"));
    foreach (var (name, idx, @ref) in rows)
    {
        Console.WriteLine(string.Format(CultureInfo.InvariantCulture, header, name, FormatMs(idx), @ref is null ? "" : FormatMs(@ref.Value), @ref is null ? "" : FormatSpeedUp(@ref.Value / idx)));
    }
    Console.WriteLine($"  allocated by DetectClashes: {indexed.AllocatedMiB:N1} MiB indexed" + (reference is null ? "" : $", {reference.AllocatedMiB:N1} MiB brute force"));
}

static List<Check> Verify(PipelineOutputs indexed, PipelineOutputs? reference, bool withReference)
{
    var checks = new List<Check>
    {
        new("the benchmark finds clashes and groups, so the comparison is not vacuous",
            indexed.PhaseClashes.Clashes.Count > 0 && indexed.Groups > 0 ? null : $"{indexed.PhaseClashes.Clashes.Count} clashes and {indexed.Groups} groups"),
        new("indexed: the phase-by-phase run matches DetectClashes and GroupByProximity",
            ClashReference.FirstDifference(indexed.DetectClashes, indexed.PhaseClashes) ?? ClashReference.FirstDifference(indexed.DetectGrouped, indexed.PhaseGrouped)),
    };

    if (withReference && reference is not null)
    {
        checks.Add(new("brute force: the phase-by-phase run matches its DetectClashes and GroupByProximity",
            ClashReference.FirstDifference(reference.DetectClashes, reference.PhaseClashes) ?? ClashReference.FirstDifference(reference.DetectGrouped, reference.PhaseGrouped)));
        checks.Add(new($"candidate pairs identical ({indexed.Pairs.Count:N0} pairs, same order)",
            indexed.Pairs.SequenceEqual(reference.Pairs) ? null : $"{indexed.Pairs.Count} indexed pairs, {reference.Pairs.Count} brute-force pairs, or a different order"));
        checks.Add(new("clashes identical to brute force (elements, order, clash point and distance bit for bit)",
            ClashReference.FirstDifference(reference.DetectClashes, indexed.DetectClashes)));
        checks.Add(new("groups identical to brute force (members, order, names, remaining clashes)",
            ClashReference.FirstDifference(reference.DetectGrouped, indexed.DetectGrouped)));
    }
    else
    {
        checks.Add(new("brute force not run at this size (use --reference-elements to compare)", null));
    }
    return checks;
}

static string FormatMs(double ms) => ms switch
{
    < 10 => $"{ms:0.00} ms",
    < 100 => $"{ms:0.0} ms",
    _ => $"{ms:N0} ms",
};

static string FormatSpeedUp(double factor) => factor < 10 ? $"{factor:0.0}x" : $"{factor:N0}x";

static void WriteJson(string path, Options options, List<RunResult> runs)
{
    static object Times(PipelineTimes? t) => t is null ? null! : new
    {
        broadMs = t.BroadMs,
        narrowMs = t.NarrowMs,
        groupingMs = t.GroupingMs,
        phaseSumMs = t.PhaseSumMs,
        detectMs = t.DetectMs,
        endToEndMs = t.EndToEndMs,
        allocatedMiB = t.AllocatedMiB,
    };

    var document = new
    {
        runtime = RuntimeInformation.FrameworkDescription,
        os = RuntimeInformation.OSDescription,
        logicalCores = Environment.ProcessorCount,
        mode = options.Cross ? "cross" : "self",
        seed = options.Seed,
        tolerance = options.Tolerance,
        clusterDistance = options.ClusterDistance,
        segments = options.Segments,
        repeat = options.Repeat,
        runs = runs.Select(run => new
        {
            requestedElements = run.Requested,
            elements = run.Elements,
            buildings = run.Buildings,
            triangles = run.Triangles,
            candidatePairs = run.CandidatePairs,
            clashes = run.Clashes,
            groups = run.Groups,
            ungroupedClashes = run.Ungrouped,
            indexed = Times(run.Indexed),
            bruteForce = Times(run.Reference),
            speedUp = run.Reference is null ? null : new
            {
                broad = run.Reference.BroadMs / run.Indexed.BroadMs,
                narrow = run.Reference.NarrowMs / run.Indexed.NarrowMs,
                grouping = run.Reference.GroupingMs / run.Indexed.GroupingMs,
                endToEnd = run.Reference.EndToEndMs / run.Indexed.EndToEndMs,
            },
            checks = run.Checks.Select(c => new { name = c.Name, ok = c.Difference is null, difference = c.Difference }),
        }),
    };
    File.WriteAllText(path, JsonSerializer.Serialize(document, new JsonSerializerOptions { WriteIndented = true }));
}

internal sealed record Check(string Name, string? Difference);

internal sealed record RunResult(
    int Requested, int Elements, int Buildings, long Triangles, int CandidatePairs, int Clashes, int Groups, int Ungrouped,
    PipelineTimes Indexed, PipelineTimes? Reference, List<Check> Checks);

internal sealed class Options
{
    public const string Usage = """
        Usage: ClashBenchmark [options]

          --smoke                  CI-sized run: 3,000 elements, brute-force comparison at the same size, 1 repetition.
          --elements <n>           Size of the indexed run (default 50000; 0 skips it).
          --reference-elements <n> Size of the run that also runs the brute-force path and compares the results
                                   (default 50000; 0 skips it). Equal to --elements: one run does both.
          --mode <self|cross>      self: one model against itself. cross: structure and architecture against MEP (default self).
          --seed <n>               Seed of the model generator (default 1).
          --repeat <n>             Timed repetitions per pipeline; the median is reported (default 3).
          --tolerance <metres>     Clash tolerance (default 0.001).
          --cluster-distance <m>   Proximity grouping distance (default 1).
          --segments <n>           Sides of the round members; more sides, more triangles (default 16).
          --narrow-sweep           Instead of the model run: time the triangle test alone on pairs of nested spheres of growing
                                   tessellation, to show how it depends on the size of the triangles.
          --json <path>            Also write the results as JSON.
          --help                   Show this text.

        Exit code: 0 when every equality check passed, 2 when the indexed result differs from the brute force, 1 for bad arguments.
        """;

    public int Elements { get; private set; } = 50_000;
    public int ReferenceElements { get; private set; } = 50_000;
    public int Seed { get; private set; } = 1;
    public bool Cross { get; private set; }
    public int Repeat { get; private set; } = 3;
    public double Tolerance { get; private set; } = 0.001;
    public double ClusterDistance { get; private set; } = 1.0;
    public int Segments { get; private set; } = 16;
    public string? JsonPath { get; private set; }
    public bool NarrowSweep { get; private set; }

    public static bool TryParse(string[] args, out Options options, out string? error)
    {
        options = new Options();
        error = null;

        if (args.Contains("--smoke"))
        {
            options.Elements = 3_000;
            options.ReferenceElements = 3_000;
            options.Repeat = 1;
        }

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--help" or "-h" or "/?") return false;
            if (arg == "--smoke") continue;
            if (arg == "--narrow-sweep")
            {
                options.NarrowSweep = true;
                continue;
            }

            if (i + 1 >= args.Length)
            {
                error = $"Missing value for {arg}.";
                return false;
            }
            string value = args[++i];

            switch (arg)
            {
                case "--elements" when TryInt(value, 0, out int n): options.Elements = n; break;
                case "--reference-elements" when TryInt(value, 0, out int n): options.ReferenceElements = n; break;
                case "--seed" when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n): options.Seed = n; break;
                case "--repeat" when TryInt(value, 1, out int n): options.Repeat = n; break;
                case "--segments" when TryInt(value, 3, out int n): options.Segments = n; break;
                case "--tolerance" when TryDouble(value, out double d): options.Tolerance = d; break;
                case "--cluster-distance" when TryDouble(value, out double d): options.ClusterDistance = d; break;
                case "--mode" when value is "self" or "cross": options.Cross = value == "cross"; break;
                case "--json": options.JsonPath = value; break;
                default:
                    error = $"Invalid option or value: {arg} {value}";
                    return false;
            }
        }
        if (options.Elements == 0 && options.ReferenceElements == 0)
        {
            error = "Nothing to run: --elements and --reference-elements are both 0.";
            return false;
        }
        return true;
    }

    private static bool TryInt(string value, int min, out int result) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result) && result >= min;

    private static bool TryDouble(string value, out double result) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) && double.IsFinite(result);
}
