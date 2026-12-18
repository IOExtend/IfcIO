# Clash benchmark

Runs clash detection and proximity grouping end to end on a generated building complex and times the three phases
separately (element broad phase, triangle narrow phase, grouping) against the all-pairs implementation the library used
before the AABB tree. It also checks that both give the same result, bit for bit. It is a standalone tool, not part of
`IfcIO.slnx` and not run by CI.

## Run it

```sh
# CI-sized check, a few seconds: 3,000 elements, brute-force comparison, exit code 2 if the results differ.
dotnet run -c Release --project tools/ClashBenchmark -- --smoke

# Full run (about a minute): 50,000 elements, indexed and brute force at the same size, median of 3 runs.
dotnet run -c Release --project tools/ClashBenchmark

# Other sizes and modes.
dotnet run -c Release --project tools/ClashBenchmark -- --elements 200000 --reference-elements 0   # indexed only
dotnet run -c Release --project tools/ClashBenchmark -- --elements 100000 --reference-elements 20000   # both sizes
dotnet run -c Release --project tools/ClashBenchmark -- --mode cross --json clash.json              # structure vs MEP
dotnet run -c Release --project tools/ClashBenchmark -- --narrow-sweep                              # triangle test alone
```

Always use a Release build and an otherwise idle machine, and compare runs from fresh processes. `--help` lists every
option (`--seed`, `--repeat`, `--tolerance`, `--cluster-distance`, `--segments`, `--json`). The exit code is 0 when every
equality check passed, 2 when the indexed result differs from the brute force, and 1 for bad arguments.

## What it measures

| Row | What is timed |
|---|---|
| broad phase | Building the AABB tree over the element boxes and querying it once per element, in the order `DetectClashes` does (brute force: the all-pairs box loop). The result is the list of candidate pairs. |
| narrow phase | The triangle test on those pairs (`CheckMeshIntersection` with the triangle-index cache; brute force: `ClashReference.CheckMeshIntersection`). Building the triangle indexes is included. |
| grouping | `GroupByProximity` on the clashes (brute force: the all-pairs loop in `ClashReference`). |
| total (sum of the phases) | The three rows added. |
| end to end | The public `DetectClashes` plus `GroupByProximity`. It should be close to the sum of the phases; a large gap means the phase code has drifted from the detector. |

The brute-force side is `tests/IfcIO.Tests/ClashReference.cs`, a verbatim copy of the old all-pairs code that the
equivalence tests use, linked into this project. It exists only in test and benchmark code. The phase code uses the
internal `AabbTree` and `MeshTriangleIndexCache`, so `src/IfcIO/IfcIO.csproj` has an `InternalsVisibleTo` entry for
`ClashBenchmark`; no public API changed.

Every run also verifies:

- the phase-by-phase result equals `DetectClashes` followed by `GroupByProximity`, for both implementations;
- the candidate pairs are identical and in the same order;
- the clashes are identical (elements by reference, order, clash point and distance bit for bit) before and after grouping,
  using `ClashReference.FirstDifference`;
- the model produces clashes and groups, so the comparison is not vacuous.

A failed check prints the first difference. Without a brute-force run only the non-vacuity check and the comparison with
`DetectClashes` apply, so use `--reference-elements` at least once at a size you care about.

## The model

`SyntheticModel` generates a deterministic complex of buildings (the same seed and options give the same model) laid
out on a 70 m grid, every third one turned by a random angle so that long members have loose boxes. A building has 12
storeys of about 500 elements each on a 6 x 4 bay grid of 6 m. Sizes run from 2 cm hangers and 8 cm sprinkler heads to
12 m slabs and a 60 m x 48 m ground mesh.

| | Elements |
|---|---|
| structure and architecture | floor slabs, round and square columns, beams, exterior and partition walls, doors, windows, one stair per storey, one ground mesh of 5,760 triangles per building |
| MEP | main and branch ducts, pipe runs and branches, fittings, diffusers, sprinklers, cable trays, hangers, tessellated equipment (a quarter of it with about 4,000 triangles) |

Elements that nominally touch have a gap of 0.5 mm or 4 mm, so a share of them are broad-phase candidates without a
clash. The MEP layer crosses beams and partition walls, and doors and windows sit inside walls without openings. The
50,000-element model has 1.7 million triangles (34 per element on average), 94,000 candidate pairs and 22,500 clashes,
mostly MEP through partition walls, beams against columns (a fifth of the beams run grid to grid), diffusers on ducts, and
doors and windows inside walls. It is not a real project, but it has the clash density, the clustering and the spread of
element sizes of an unfiltered coordination run. `--mode cross` puts the MEP elements into a second model and clashes it
against the rest.

## Results

Single-threaded, Release, .NET 10.0.16, Windows 11, 24 logical cores, median of 3 runs, seed 1, tolerance 1 mm, cluster
distance 1 m. Measured on the library code of PR #113 at 9470500.

Self clash, indexed (idx) against brute force (bf), times in ms:

| Elements | Candidate pairs / clashes | Broad idx / bf | Narrow idx / bf | Grouping idx / bf | End to end idx / bf |
|---:|---:|---:|---:|---:|---:|
| 2,000 | 1,974 / 878 | 1.5 / 4.0 (2.8x) | 229 / 116 (0.5x) | 0.8 / 0.5 (0.6x) | 225 / 121 (0.5x) |
| 5,000 | 5,086 / 2,228 | 5.4 / 25 (4.7x) | 242 / 128 (0.5x) | 1.7 / 2.3 (1.3x) | 256 / 163 (0.6x) |
| 10,000 | 17,343 / 4,483 | 8.7 / 124 (14x) | 1,024 / 543 (0.5x) | 4.9 / 10.7 (2.2x) | 1,035 / 653 (0.6x) |
| 20,000 | 43,045 / 8,922 | 18 / 504 (27x) | 1,677 / 857 (0.5x) | 5.4 / 36 (6.6x) | 1,753 / 1,460 (0.8x) |
| 50,000 | 94,369 / 22,523 | 46 / 3,503 (76x) | 3,755 / 1,934 (0.5x) | 15 / 249 (17x) | 3,818 / 6,001 (1.6x) |
| 100,000 | 190,597 / 44,483 | 101 / 14,776 (146x) | 12,256 / 6,542 (0.5x) | 33 / 1,013 (30x) | 12,420 / 23,708 (1.9x) |
| 50,000, `--mode cross` | 39,104 / 9,907 | 16 / 1,645 (106x) | 609 / 275 (0.5x) | 5.4 / 44 (8.1x) | 613 / 2,154 (3.5x) |

Indexed only: 200,000 elements, 6.9 million triangles: broad 220 ms, narrow 25,926 ms, grouping 72 ms, peak working set of
the process 1,168 MiB. `DetectClashes` allocates 473 MiB at 50,000 elements (brute force 9 MiB), most of it the triangle
indexes. Repeated runs differ by about 10%.

Identical output was verified at every size above: all equality checks passed.

- **The broad phase and the grouping scale as intended.** Their cost grows roughly linearly while the all-pairs cost grows
  with the square, so their speed-up grows with the model: 76x and 17x at 50,000 elements, 146x and 30x at 100,000.
- **The triangle narrow phase is about twice as slow as the all-pairs loop on this model, at every size.** The index
  inflates each triangle box by 101 times the length of the triangle's unnormalised normal, about 200 times its area in
  square metres. That margin exceeds the size of the mesh once the triangles are more than a few centimetres wide, so the
  tree prunes almost nothing and the query and sort are pure overhead. The narrow phase dominates both columns at 50,000
  elements, which is why the end-to-end gain is only 1.6x there (1.9x at 100,000), a loss below about 30,000 elements, and
  3.5x in the cross model, which has fewer and cheaper pairs.
- `--narrow-sweep` shows the break-even on one pair of nested spheres (the inner one at 80% of the outer radius, so the
  surfaces never meet). The index wins by 15x at a triangle edge of 3.3 cm and by 330x at 2.2 cm, and loses (0.6x) at
  6.5 cm and above. With the same tessellations on a sphere of 5 m radius it loses everywhere (0.4x to 0.6x), because the
  margin grows with the triangle area.

## Limits

- The numbers describe the synthetic model, one machine and one seed. To judge a real project, time
  `IfcClashDetector.DetectClashes` on its file.
- Brute force grows with the square of the model: 22 s per run at 100,000 elements, so a full comparison at that size takes
  a few minutes. Use `--reference-elements` for a smaller comparison size.
- The detector is single-threaded; so is this tool. GC pauses are part of the timings, and the allocation line is the
  total allocated by `DetectClashes`, not the live size.
