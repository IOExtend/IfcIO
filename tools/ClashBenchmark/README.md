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
distance 1 m. Measured on the library code of PR #113 at 1d3f3f2.

Indexed (idx) against brute force (bf), times in ms:

| Elements | Candidate pairs / clashes | Broad idx / bf | Narrow idx / bf | Grouping idx / bf | End to end idx / bf |
|---:|---:|---:|---:|---:|---:|
| 2,000 | 1,974 / 878 | 4.9 / 4.1 (0.8x) | 50 / 112 (2.2x) | 1.1 / 0.5 (0.5x) | 54 / 117 (2.1x) |
| 5,000 | 5,086 / 2,228 | 8.0 / 26 (3.2x) | 63 / 125 (2.0x) | 2.9 / 2.4 (0.8x) | 77 / 158 (2.0x) |
| 10,000 | 17,343 / 4,483 | 8.5 / 106 (12x) | 236 / 496 (2.1x) | 8.3 / 9.0 (1.1x) | 257 / 623 (2.4x) |
| 20,000 | 43,045 / 8,922 | 19 / 497 (26x) | 442 / 828 (1.9x) | 5.5 / 35 (6.4x) | 463 / 1,419 (3.1x) |
| 50,000 | 94,369 / 22,523 | 47 / 3,486 (74x) | 944 / 1,788 (1.9x) | 15 / 247 (17x) | 1,009 / 5,847 (5.8x) |
| 100,000 | 190,597 / 44,483 | 103 / 15,041 (146x) | 2,841 / 6,091 (2.1x) | 31 / 1,006 (32x) | 3,001 / 23,344 (7.8x) |
| 2,000, `--mode cross` | 602 / 403 | 1.5 / 1.9 (1.3x) | 14 / 22 (1.6x) | 0.9 / 0.2 (0.2x) | 16 / 25 (1.6x) |
| 10,000, `--mode cross` | 7,077 / 2,005 | 4.6 / 52 (11x) | 44 / 68 (1.5x) | 2.4 / 1.9 (0.8x) | 57 / 152 (2.7x) |
| 50,000, `--mode cross` | 39,104 / 9,907 | 16 / 1,754 (109x) | 189 / 262 (1.4x) | 5.7 / 44 (7.7x) | 220 / 2,230 (10x) |

Indexed only: 200,000 elements, 6.9 million triangles: broad 217 ms, narrow 5,759 ms, grouping 71 ms, peak working set of
the process 653 MiB. `DetectClashes` allocates 41 MiB at 50,000 elements (brute force 9 MiB). `--smoke` (3,000
elements): narrow 54 / 130 ms (2.4x), end to end 66 / 130 ms (2.0x). Repeated runs differ by about 10%.

Identical output was verified at every size above: all equality checks passed.

- **The broad phase and the grouping scale as intended.** Their cost grows roughly linearly while the all-pairs cost grows
  with the square, so their speed-up grows with the model: 74x and 17x at 50,000 elements, 146x and 32x at 100,000. Below
  a few thousand elements both take a millisecond or two either way, and building the tree can cost more than it saves.
- **The triangle narrow phase is about twice as fast as the all-pairs loop at every size** (1.4x to 1.6x in the cross
  model). The triangle index inflates each triangle box by 101 times the length of the triangle's unnormalised normal,
  about 200 times its area in square metres, so on meshes whose triangles are more than a few centimetres wide a box
  covers most of the mesh and a tree cannot prune. The narrow phase therefore uses the tree only where it can help:
  - mesh pairs with fewer than 4,096 triangle pairs, or a first mesh with fewer than 8 triangles, are compared directly,
    without building an index;
  - a mesh whose inflated triangle boxes cover on average 5% or more of it gets no tree, and every pair is tested in
    order on a copy of its vertices;
  - a triangle whose query box contains the whole tree tests every triangle in order, and a query that returns a
    sixteenth of the mesh or more visits the candidates through a mark per triangle instead of sorting them.

  Every pair test first applies the plane rejection of `TrianglesIntersect` with the plane of the first triangle computed
  once, which makes testing every pair about twice as fast as the old loop. Where the index prunes, it prunes much more.
- `--narrow-sweep` times one pair of nested spheres (the inner one at 80% of the outer radius, so the surfaces never
  meet):

  | Sphere radius | Triangles per mesh | Triangle edge | Brute force | Indexed | Speed-up |
  |---:|---:|---:|---:|---:|---:|
  | 0.5 m | 528 | 13.1 cm | 3.2 ms | 1.6 ms | 2.0x |
  | 0.5 m | 2,208 | 6.5 cm | 54 ms | 23 ms | 2.3x |
  | 0.5 m | 9,024 | 3.3 cm | 868 ms | 46 ms | 19x |
  | 0.5 m | 20,448 | 2.2 cm | 4,493 ms | 14 ms | 329x |
  | 5 m | 528 | 130.9 cm | 3.7 ms | 1.8 ms | 2.1x |
  | 5 m | 2,208 | 65.4 cm | 53 ms | 23 ms | 2.3x |
  | 5 m | 9,024 | 32.7 cm | 868 ms | 357 ms | 2.4x |
  | 5 m | 20,448 | 21.8 cm | 4,398 ms | 1,742 ms | 2.5x |

  The tree prunes the meshes with 3.3 cm and 2.2 cm triangles; for the coarser ones the gain is the faster pair test.

## Limits

- The numbers describe the synthetic model, one machine and one seed. To judge a real project, time
  `IfcClashDetector.DetectClashes` on its file.
- Brute force grows with the square of the model: 22 s per run at 100,000 elements, so a full comparison at that size takes
  a few minutes. Use `--reference-elements` for a smaller comparison size.
- The detector is single-threaded; so is this tool. GC pauses are part of the timings, and the allocation line is the
  total allocated by `DetectClashes`, not the live size.
