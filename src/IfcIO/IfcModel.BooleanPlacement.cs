using System.Numerics;
using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static IfcVector3? FindBooleanLocalSectionOrigin(GeometryReadContext ctx, StepEntity item,
        GeometryPlacementPath path, HashSet<int> active, Dictionary<int, IfcVector3?> origins, HashSet<int> cuts)
    {
        if (origins.TryGetValue(item.Id, out var cached)) return cached;
        if (active.Contains(item.Id))
            throw new InvalidDataException($"Boolean operand cycle at #{item.Id}.");
        if (active.Count >= MaxBooleanDepth)
            throw new InvalidDataException($"Boolean operands at #{item.Id} exceed the depth limit ({MaxBooleanDepth}).");
        active.Add(item.Id);
        var origin = ReadOrigin(1);
        bool union = string.Equals(item.GetRaw(0), ".UNION.", StringComparison.OrdinalIgnoreCase);
        if (union && origin is { } left && ReadOrigin(2) is { } right && left != right)
        {
            // A standalone sweep must not take precedence over a cut merely
            // because it occurs first. Break ties in the placed frame.
            path.MarkInstanceDependent();
            bool firstCut = cuts.Contains(item.GetRef(1) ?? -1);
            bool secondCut = cuts.Contains(item.GetRef(2) ?? -1);
            var frame = path.ComposedFrame.Transform;
            origin = firstCut != secondCut ? (firstCut ? left : right)
                : Rank(left).CompareTo(Rank(right)) <= 0 ? left : right;

            (double, double, double, double) Rank(IfcVector3 point) =>
                (AbsMax(frame.Apply(point)), point.X, point.Y, point.Z);
        }
        else if (origin is null && ReadOrigin(2) is { } cutterOrigin)
        {
            // An overlapping cutter needs its local datum as much as the host does. Only
            // exclude it from datum selection if source bounds prove it cannot affect the host.
            if (string.Equals(item.GetRaw(0), ".DIFFERENCE.", StringComparison.OrdinalIgnoreCase) &&
                AreSeparated(ReadBooleanSourceBounds(ctx, item.GetRef(1), []),
                    ReadBooleanSourceBounds(ctx, item.GetRef(2), []), IfcVector3.Zero))
                ctx.DisjointBooleanDifferences.Add(item.Id);
            else
                origin = cutterOrigin;
        }
        if (origin is not null && (!union || cuts.Contains(item.GetRef(1) ?? -1) || cuts.Contains(item.GetRef(2) ?? -1)))
            cuts.Add(item.Id);
        if (origin is { } datum && datum != IfcVector3.Zero && union)
        {
            // A subtree's aggregate bounds can hide a small leaf near zero. Check
            // disjoint siblings throughout the union, even if the root boxes overlap.
            // Keep cuts and intersections intact: their operands need a common datum.
            var seen = new HashSet<int>();
            var shared = datum;
            var safe = datum;
            CheckUnion(item, 0);
            if (shared != datum)
            {
                // A remote sibling can prefer zero even when that would round a
                // clipped web before its product or mapping translation cancels.
                // Keep cancelling axes and let the normal operand precision checks
                // validate the translation. Cache this choice only within this placement.
                path.MarkInstanceDependent();
                var frame = path.ComposedFrame.Transform;
                shared = new IfcVector3(
                    SelectAxis(frame.X, safe.X, shared.X),
                    SelectAxis(frame.Y, safe.Y, shared.Y),
                    SelectAxis(frame.Z, safe.Z, shared.Z));

                double SelectAxis(IfcVector3 axis, double candidate, double filtered)
                {
                    if (candidate == filtered) return filtered;
                    double scale = AbsMax(axis);
                    if (!(scale > 0) || !double.IsFinite(scale)) return filtered;
                    var direction = axis * (1 / scale);
                    double before = IfcVector3.Dot(frame.Origin, direction);
                    double after = IfcVector3.Dot(frame.Origin + axis * candidate, direction);
                    return Math.Abs(after) < Math.Abs(before) ? candidate : filtered;
                }
            }
            origin = shared == IfcVector3.Zero ? null : shared;

            void CheckUnion(StepEntity node, int depth)
            {
                if (depth >= MaxBooleanDepth || !seen.Add(node.Id)) return;
                var first = ReadBooleanSourceBounds(ctx, node.GetRef(1), []);
                var second = ReadBooleanSourceBounds(ctx, node.GetRef(2), []);
                if (AreSeparated(first, second, IfcVector3.Zero))
                {
                    shared = new IfcVector3(
                        KeepDatumComponent(first.Min.X, first.Max.X, second.Min.X, second.Max.X, shared.X),
                        KeepDatumComponent(first.Min.Y, first.Max.Y, second.Min.Y, second.Max.Y, shared.Y),
                        KeepDatumComponent(first.Min.Z, first.Max.Z, second.Min.Z, second.Max.Z, shared.Z));
                }
                for (int i = 1; i <= 2; i++)
                {
                    if (ctx.Step.Find(node.GetRef(i)) is not { } child) continue;
                    if (IsBooleanEntity(child) && string.Equals(child.GetRaw(0), ".UNION.", StringComparison.OrdinalIgnoreCase))
                    {
                        CheckUnion(child, depth + 1);
                        continue;
                    }
                    var bounds = i == 1 ? first : second;
                    var grid = ctx.BooleanSourceGrid.GetValueOrDefault(child.Id);
                    safe = new IfcVector3(
                        SafeShift(bounds.Min.X, bounds.Max.X, grid.X, safe.X),
                        SafeShift(bounds.Min.Y, bounds.Max.Y, grid.Y, safe.Y),
                        SafeShift(bounds.Min.Z, bounds.Max.Z, grid.Z, safe.Z));
                }
            }

            // Restoring a filtered axis is optional. Where a leaf moves farther
            // from zero, require its coordinate grid and the shift to fit exactly.
            static double SafeShift(double min, double max, double grid, double shift)
            {
                if (shift == 0) return 0;
                double distance = Math.Max(Math.Abs(min - shift), Math.Abs(max - shift));
                if (distance <= Math.Max(Math.Abs(min), Math.Abs(max))) return shift;
                double spacing = Math.BitIncrement(distance) - distance;
                return grid >= spacing && GridStep(shift) >= spacing ? shift : 0;
            }
        }
        active.Remove(item.Id);
        return origins[item.Id] = origin;

        IfcVector3? ReadOrigin(int index) => ctx.Step.Find(item.GetRef(index)) is not { } operand ? null
            : IsBooleanEntity(operand) ? FindBooleanLocalSectionOrigin(ctx, operand, path, active, origins, cuts)
            : ReadBooleanLocalSectionOrigin(ctx, operand);
    }

    // A zero datum is still a local evaluation frame for a tapered Boolean.
    // Traverse unique source nodes, not every occurrence in a shared Boolean DAG.
    private static bool BooleanContainsTaper(GeometryReadContext ctx, StepEntity item)
    {
        if (ctx.BooleanContainsTaper.TryGetValue(item.Id, out bool cached)) return cached;
        var active = new HashSet<int>();
        return Read(item);

        bool Read(StepEntity node)
        {
            if (IsTaperedRevolution(node)) return true;
            if (!IsBooleanEntity(node)) return false;
            if (ctx.BooleanContainsTaper.TryGetValue(node.Id, out bool found)) return found;
            if (active.Count >= MaxBooleanDepth || !active.Add(node.Id))
                throw new InvalidDataException($"Invalid Boolean operand tree at #{node.Id}.");
            bool result = (ctx.Step.Find(node.GetRef(1)) is { } first && Read(first)) ||
                (ctx.Step.Find(node.GetRef(2)) is { } second && Read(second));
            active.Remove(node.Id);
            return ctx.BooleanContainsTaper[node.Id] = result;
        }
    }

    private static double KeepDatumComponent(double firstMin, double firstMax, double secondMin, double secondMax, double datum)
    {
        return Farther(firstMin, firstMax, datum) || Farther(secondMin, secondMax, datum) ? 0 : datum;

        static bool Farther(double min, double max, double offset) =>
            Math.Max(Math.Abs(min - offset), Math.Abs(max - offset)) > Math.Max(Math.Abs(min), Math.Abs(max));
    }

    private static IfcVector3? ReadBooleanLocalSectionOrigin(GeometryReadContext ctx, StepEntity operand)
    {
        var step = ctx.Step;
        if (IsTaperedRevolution(operand) &&
            ReadComposedMirroredSectionSweepPlacement(step, StepEntity.ParseRef(operand.GetToken(1))) is { } sweep &&
            step.Find(operand.GetRef(0)) is { } profile &&
            profile.Type.Equals("IFCRECTANGLEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            var taperCentre = sweep.Apply(ParseAxis2Placement(step, profile.GetRef(2)).Origin);
            return double.IsFinite(AbsMax(taperCentre)) ? taperCentre : null;
        }
        if (!UsesComposedMirroredSectionExtrusion(step, operand) || !HasValidMirroredExtrusion(step, operand) ||
            ReadComposedMirroredSectionSweepPlacement(step, StepEntity.ParseRef(operand.GetToken(1))) is not { } position ||
            ReadMirroredLocalSection(ctx, step.Find(operand.GetRef(0))!) is not { } section)
            return null;
        var centre = position.Apply(section.Frame.Origin);
        return double.IsFinite(AbsMax(centre)) ? centre : null;
    }

    // Largest power of two dividing a coordinate. Zero lies on every grid.
    private static double GridStep(double value)
    {
        if (value == 0) return double.PositiveInfinity;
        if (!double.IsFinite(value)) return 0;
        ulong bits = BitConverter.DoubleToUInt64Bits(value);
        int exponent = (int)((bits >> 52) & 2047);
        ulong significand = bits & ((1UL << 52) - 1);
        if (exponent != 0) significand |= 1UL << 52;
        return Math.ScaleB(1, Math.Max(1, exponent) - 1075 + BitOperations.TrailingZeroCount(significand));
    }

    private static IfcBoundingBox ReadBooleanSourceBounds(GeometryReadContext ctx, int? id, HashSet<int> active)
    {
        if (ctx.Step.Find(id) is not { } item) return IfcBoundingBox.Empty;
        if (ctx.BooleanSourceBounds.TryGetValue(item.Id, out var cached)) return cached;
        IfcBoundingBox bounds;
        if (IsBooleanEntity(item))
        {
            if (active.Count >= MaxBooleanDepth || !active.Add(item.Id))
                return IfcBoundingBox.Empty; // The operand reader reports invalid trees.
            ctx.ChargeBooleanNode(item.Id);
            var first = ReadBooleanSourceBounds(ctx, item.GetRef(1), active);
            bounds = item.GetRaw(0)?.ToUpperInvariant() switch
            {
                ".DIFFERENCE." => first,
                ".INTERSECTION." => first.IsEmpty ? ReadBooleanSourceBounds(ctx, item.GetRef(2), active) : first,
                ".UNION." => EncloseBoth(first, ReadBooleanSourceBounds(ctx, item.GetRef(2), active)),
                _ => IfcBoundingBox.Empty,
            };
            active.Remove(item.Id);
        }
        else if (item.Type.Equals("IFCTRIANGULATEDFACESET", StringComparison.OrdinalIgnoreCase) ||
                 item.Type.Equals("IFCPOLYGONALFACESET", StringComparison.OrdinalIgnoreCase))
        {
            // Every referenced vertex is in the coordinate list, even with PnIndex.
            // Reuse the list the face reader needs without decoding or allocating triangles.
            bounds = ReadBooleanPointListBounds(ctx, item.GetRef(0));
        }
        else if (IsSweptDiskEntity(item))
        {
            // Miters can extend beyond a simple radius around the directrix. Reuse the
            // charged source mesh for evaluation instead of building it just for bounds.
            bounds = GetSweptDiskSource(ctx, item, "Mesh", cacheSource: true, out _)?.BoundingBox ?? IfcBoundingBox.Empty;
        }
        else
        {
            // Probe each source at most once. Keep a revolved source for its first actual use. Mesh a mirrored
            // section near its own datum so the proof does not depend on rounded corners.
            var anchor = ReadBooleanLocalSectionOrigin(ctx, item) ?? IfcVector3.Zero;
            var path = new GeometryPlacementPath(IfcTransform.Identity, IfcTransform.Identity, null);
            bool incomplete = false;
            var operand = ReadBooleanOperand(ctx, item, path, IfcTransform.Translation(-anchor),
                keepRevolvedMesh: false, ref incomplete, cacheRevolvedSource: true);
            bounds = operand.Bounds;
            if (incomplete || path.PlacementRejections != 0 || bounds.IsEmpty)
                bounds = IfcBoundingBox.Empty;
            else
            {
                // Retain three scalars, not another copy of the bounds probe mesh.
                if ((operand.EvaluationMesh ?? operand.Mesh) is { } probe)
                {
                    double x = GridStep(anchor.X), y = GridStep(anchor.Y), z = GridStep(anchor.Z);
                    foreach (var point in probe.Vertices)
                    {
                        x = Math.Min(x, GridStep(point.X));
                        y = Math.Min(y, GridStep(point.Y));
                        z = Math.Min(z, GridStep(point.Z));
                    }
                    ctx.BooleanSourceGrid[item.Id] = new(x, y, z);
                }
                double scale = Math.Max(AbsMax(anchor), Math.Max(AbsMax(bounds.Min), AbsMax(bounds.Max)));
                if (item.Type.Equals("IFCEXTRUDEDAREASOLID", StringComparison.OrdinalIgnoreCase))
                    scale = Math.Max(scale, AbsMax(ParseAxis2Placement(ctx.Step, item.GetRef(1)).Origin));
                double margin = Math.ScaleB(Math.Max(scale, 1.0), -48);
                var padding = new IfcVector3(margin, margin, margin);
                bounds = new(bounds.Min + anchor - padding, bounds.Max + anchor + padding);
            }
        }
        return ctx.BooleanSourceBounds[item.Id] = bounds;
    }

    private static IfcBoundingBox ReadBooleanPointListBounds(GeometryReadContext ctx, int? id)
    {
        if (id is not int pointListId) return IfcBoundingBox.Empty;
        if (ctx.BooleanPointListBounds.TryGetValue(pointListId, out var cached)) return cached;
        if (ReadCartesianPointList(ctx, pointListId) is not { } points) return IfcBoundingBox.Empty;
        var bounds = IfcBoundingBox.Empty;
        foreach (var point in points)
        {
            if (point is not { } p) continue;
            var pointBounds = new IfcBoundingBox(p, p);
            bounds = bounds.IsEmpty ? pointBounds : EncloseBoth(bounds, pointBounds);
        }
        return ctx.BooleanPointListBounds[pointListId] = bounds;
    }

    private static bool BooleanOperandsAreSeparated(IfcBooleanResult result, IfcTransform? rebase)
    {
        if (rebase is not { } translation ||
            !TryGetBooleanOperandBounds(result, first: true, out var firstBox) ||
            !TryGetBooleanOperandBounds(result, first: false, out var secondBox))
            return false;

        return AreSeparated(firstBox, secondBox, translation.Origin);
    }

    internal static bool AreSeparated(IfcBoundingBox firstBox, IfcBoundingBox secondBox, IfcVector3 shift)
    {
        if (firstBox.IsEmpty || secondBox.IsEmpty) return false;
        // Allow for roundoff before treating the operands as provably disjoint.
        double largest = Math.Max(
            Math.Max(AbsMax(firstBox.Min), AbsMax(firstBox.Max)),
            Math.Max(Math.Max(AbsMax(secondBox.Min), AbsMax(secondBox.Max)), AbsMax(shift)));
        if (!double.IsFinite(largest)) return false;
        double margin = Math.ScaleB(Math.Max(largest, 1.0), -50);
        return firstBox.Max.X + margin < secondBox.Min.X || secondBox.Max.X + margin < firstBox.Min.X
            || firstBox.Max.Y + margin < secondBox.Min.Y || secondBox.Max.Y + margin < firstBox.Min.Y
            || firstBox.Max.Z + margin < secondBox.Min.Z || secondBox.Max.Z + margin < firstBox.Min.Z;
    }

    private static double AbsMax(IfcVector3 value) =>
        Math.Max(Math.Abs(value.X), Math.Max(Math.Abs(value.Y), Math.Abs(value.Z)));

    private static bool TryGetBooleanOperandBounds(IfcBooleanResult result, bool first, out IfcBoundingBox bounds)
    {
        if (first)
        {
            if (result.FirstBoolean is { } child) return TryGetBooleanResultBounds(child, out bounds);
            bounds = result.FirstBounds;
            if (bounds.IsEmpty && (result.FirstEvaluationMesh ?? result.FirstMesh) is { } mesh)
                bounds = mesh.BoundingBox;
        }
        else
        {
            if (result.SecondBoolean is { } child) return TryGetBooleanResultBounds(child, out bounds);
            bounds = result.SecondBounds;
            if (bounds.IsEmpty && (result.SecondEvaluationMesh ?? result.SecondMesh) is { } mesh)
                bounds = mesh.BoundingBox;
        }
        return !bounds.IsEmpty;
    }

    // Conservative bounds of a Boolean subtree as an operand: a difference is within its first
    // operand, an intersection within either operand, and a union within both.
    private static bool TryGetBooleanResultBounds(IfcBooleanResult result, out IfcBoundingBox bounds)
    {
        bool hasFirst = TryGetBooleanOperandBounds(result, first: true, out var first);
        if (result.Operator == IfcBooleanOperator.Difference)
        {
            bounds = first;
            return hasFirst;
        }
        bool hasSecond = TryGetBooleanOperandBounds(result, first: false, out var second);
        if (result.Operator == IfcBooleanOperator.Intersection)
        {
            if (hasFirst) { bounds = first; return true; }
            bounds = second;
            return hasSecond;
        }
        bounds = EncloseBoth(first, second);
        return hasFirst && hasSecond;
    }

    private static IfcBoundingBox EncloseBoth(IfcBoundingBox first, IfcBoundingBox second) =>
        first.IsEmpty || second.IsEmpty ? IfcBoundingBox.Empty : new(
            new(Math.Min(first.Min.X, second.Min.X), Math.Min(first.Min.Y, second.Min.Y), Math.Min(first.Min.Z, second.Min.Z)),
            new(Math.Max(first.Max.X, second.Max.X), Math.Max(first.Max.Y, second.Max.Y), Math.Max(first.Max.Z, second.Max.Z)));

    private readonly record struct BooleanRebase(IfcTransform Translation, GeometryPlacementPath Remaining);

    private static BooleanRebase RebaseBoolean(
        GeometryPlacementPath path, IfcVector3 anchor)
    {
        // Evaluate in a translated representation frame, keeping its axes and units. In particular,
        // non-uniform mapping scales must not change the Boolean tolerances or half-space normals.
        // Choose a datum near the section, rather than moving operands to a possibly distant world origin.
        // The enclosing placement of that datum is composed independently of the Boolean vertices.
        path.MarkInstanceDependent();
        var remaining = path.ComposedFrame.Append(IfcTransform.Translation(anchor)).Transform;
        return new(IfcTransform.Translation(-anchor), new GeometryPlacementPath(remaining, IfcTransform.Identity, null));
    }

    // The evaluated cut can contain narrow BSP triangulation slivers that turn
    // exactly collinear only after placing the result. If any collapsed taper seam
    // has already been excluded, retriangulate a bounded number of those faces
    // without moving vertices or leaving open edges. Do not repair lost solid
    // features: only roundoff-scale faces and a preserved closed volume qualify.
    private static IfcMesh? RetriangulatePlacedBooleanSlivers(IfcMesh local, IfcMesh placed, IfcTransform placement)
    {
        var triangles = placed.Indices.ToArray();
        var points = placed.Vertices;
        double extent = placed.BoundingBox.Size.Length;
        double areaLimit = Math.ScaleB(extent * extent, -40);
        if (!double.IsFinite(areaLimit) || areaLimit <= 0) return null;
        var edges = new Dictionary<(int, int), int>();
        var pending = new List<int>();
        for (int i = 0; i < triangles.Length; i += 3)
        {
            var (a, b, c) = Face(i);
            if (!AddEdges(i, a, b, c)) return null;
            if (Normal(a, b, c) != IfcVector3.Zero) continue;
            var x = placement.ApplyVector(local.Vertices[b] - local.Vertices[a]);
            var y = placement.ApplyVector(local.Vertices[c] - local.Vertices[a]);
            if (!(IfcVector3.Cross(x, y).Length <= areaLimit) || pending.Count == 64) return null;
            pending.Add(i);
        }
        if (pending.Count == 0 || edges.Keys.Any(e => !edges.ContainsKey((e.Item2, e.Item1)))) return null;

        while (pending.Count != 0)
        {
            int before = pending.Count;
            for (int p = pending.Count - 1; p >= 0; p--)
            {
                int i = pending[p];
                var (a, b, c) = Face(i);
                double ab = (points[b] - points[a]).Length;
                double bc = (points[c] - points[b]).Length;
                double ca = (points[a] - points[c]).Length;
                if (bc > ab && bc >= ca) (a, b, c) = (b, c, a);
                else if (ca > ab && ca > bc) (a, b, c) = (c, a, b);
                if (points[a] == points[b] || points[c] == points[a] || points[c] == points[b] ||
                    IfcVector3.Dot(points[c] - points[a], points[c] - points[b]) >= 0)
                    return null;
                if (!edges.TryGetValue((b, a), out int j) || j == i) return null;
                var (d1, d2, d3) = Face(j);
                int d = d1 != a && d1 != b ? d1 : d2 != a && d2 != b ? d2 : d3;
                var normal = Normal(d1, d2, d3);
                if (normal == IfcVector3.Zero) continue; // A neighbouring sliver may be repaired first.
                if (d == c || edges.ContainsKey((c, d)) || edges.ContainsKey((d, c)) ||
                    !(IfcVector3.Dot(Normal(b, c, d), normal) > 0) ||
                    !(IfcVector3.Dot(Normal(c, a, d), normal) > 0)) return null;

                RemoveEdges(a, b, c);
                RemoveEdges(d1, d2, d3);
                SetFace(i, b, c, d);
                SetFace(j, c, a, d);
                if (!AddEdges(i, b, c, d) || !AddEdges(j, c, a, d)) return null;
                pending.RemoveAt(p);
            }
            if (pending.Count == before) return null;
        }

        var repaired = IfcMesh.Create(placed.Id, placed.Name, points, triangles);
        if (!SweepSurvivesPlacement(repaired, null) ||
            IfcMeshTopology.GetParts(points.Count, triangles).Any(part => !part.Closed)) return null;

        return repaired;

        (int A, int B, int C) Face(int i) => (triangles[i], triangles[i + 1], triangles[i + 2]);
        IfcVector3 Normal(int a, int b, int c) => IfcVector3.Cross(points[b] - points[a], points[c] - points[a]);
        bool AddEdges(int i, int a, int b, int c) =>
            edges.TryAdd((a, b), i) && edges.TryAdd((b, c), i) && edges.TryAdd((c, a), i);
        void RemoveEdges(int a, int b, int c)
        {
            edges.Remove((a, b));
            edges.Remove((b, c));
            edges.Remove((c, a));
        }
        void SetFace(int i, int a, int b, int c)
        {
            triangles[i] = a;
            triangles[i + 1] = b;
            triangles[i + 2] = c;
        }
    }

    // Compare in the same oriented frame, without the large translated origin.
    // ApplyTo flips reflected triangle winding. The pre-repair placed indices
    // retain that orientation even if a sliver repair changes the triangulation.
    private static bool BooleanPlacementPreservesVolume(IfcMesh local, IfcMesh placed,
        IReadOnlyList<int> referenceWinding, IfcTransform placement)
    {
        var parts = IfcMeshTopology.GetParts(local.Vertices.Count, referenceWinding);
        if (parts.Count == 0) return false;
        // The repair replaces faces in their original slots using only edges
        // within a part. Thus both lists enumerate the same parts by first face.
        var actualParts = ReferenceEquals(referenceWinding, placed.Indices)
            ? parts : IfcMeshTopology.GetParts(placed.Vertices.Count, placed.Indices);
        if (actualParts.Count != parts.Count) return false;
        for (int i = 0; i < parts.Count; i++)
        {
            var reference = parts[i].Indices;
            var actual = actualParts[i].Indices;
            var origin = local.Vertices[reference[0]];
            var placedOrigin = placed.Vertices[reference[0]];
            double expectedVolume = Volume(reference, j => placement.ApplyVector(local.Vertices[j] - origin), out double areaTwice);
            double actualVolume = Volume(actual, j => placed.Vertices[j] - placedOrigin, out _);
            double spacing = 0;
            foreach (int j in reference)
            {
                double coordinate = AbsMax(placed.Vertices[j]);
                spacing = Math.Max(spacing, Math.BitIncrement(coordinate) - coordinate);
            }
            // Coordinate rounding perturbs volume on the scale of surface area
            // times coordinate spacing. The cap still rejects material distortion
            // if a feature is too small to represent at its site coordinates.
            double tolerance = Math.Max(1e-8, Math.Min(1e-5, (spacing * areaTwice / Math.Abs(expectedVolume)) * 3));
            if (!double.IsFinite(expectedVolume) || expectedVolume == 0 || !double.IsFinite(actualVolume) ||
                !double.IsFinite(tolerance) || Math.Abs(actualVolume - expectedVolume) > Math.Abs(expectedVolume) * tolerance)
                return false;
        }
        return true;

        static double Volume(IReadOnlyList<int> indices, Func<int, IfcVector3> relative, out double areaTwice)
        {
            double volume = 0, error = 0;
            areaTwice = 0;
            for (int i = 0; i < indices.Count; i += 3)
            {
                var a = relative(indices[i]);
                var b = relative(indices[i + 1]);
                var c = relative(indices[i + 2]);
                double term = IfcVector3.Dot(a, IfcVector3.Cross(b, c));
                areaTwice += IfcVector3.Cross(b - a, c - a).Length;
                double y = term - error;
                double sum = volume + y;
                error = (sum - volume) - y;
                volume = sum;
            }
            return volume;
        }
    }

    // A closed mesh can keep its total volume while rounding two separate
    // shells onto each other. Preserve separating coordinate intervals of the
    // evaluated components, even when no original taper seam was lost.
    internal enum BooleanSeparation { Preserved, Lost, BudgetExceeded }

    private static BooleanSeparation CheckBooleanComponentSeparation(IfcMesh local, IfcMesh placed,
        IReadOnlyList<int> referenceWinding, IfcTransform placement)
    {
        var parts = IfcMeshTopology.GetParts(local.Vertices.Count, referenceWinding);
        if (parts.Count <= 1) return BooleanSeparation.Preserved;

        // An interval gap may round away even though another axis (or an
        // oblique separating plane) still separates the shells. Only actual
        // new cross-component contact constitutes lost separation.
        var residual = IfcExtrudedAreaSolid.TranslationRoundoff(placement.ApplyVector(local.Vertices[0]),
            placement.Origin, placed.Vertices[0]);
        if (placement.IsExactTranslation && Enumerable.Range(0, local.Vertices.Count).All(i =>
            IfcExtrudedAreaSolid.TranslationRoundoff(placement.ApplyVector(local.Vertices[i]),
                placement.Origin, placed.Vertices[i]) == residual)) return BooleanSeparation.Preserved;
        return CheckBooleanFaceSeparation(local, placed, placement);
    }

    private readonly record struct BooleanFace(int A, int B, int C, IfcBoundingBox Bounds);

    private sealed record BooleanFaceNode(IfcBoundingBox Bounds, int Start, int Count,
        BooleanFaceNode? Left = null, BooleanFaceNode? Right = null);

    private static BooleanSeparation CheckBooleanFaceSeparation(IfcMesh local, IfcMesh placed, IfcTransform placement,
        List<IfcMeshTopology.MeshPart>? shellParts = null, int[]? voidOwners = null)
    {
        var parts = shellParts ?? IfcMeshTopology.GetParts(placed.Vertices.Count, placed.Indices);
        var bounds = parts.Select(p => Bounds(p.Indices, i => placed.Vertices[i])).ToArray();
        var idealBounds = new Dictionary<int, IfcBoundingBox>();
        var trees = new Dictionary<int, (BooleanFace[] Faces, BooleanFaceNode Root)>();
        // Limit both the broad phase and the narrow phase. Disjoint boxes
        // never consume the expensive triangle-contact budget.
        int traversalBudget = 8_000_000;
        int contactBudget = 1_000_000;
        int exactBudget = 250_000;
        if (voidOwners is null)
            return Sweep(Enumerable.Range(0, parts.Count));

        // Only the outer shell and its own voids have to be disjoint for this BREP.
        // Group first, so unrelated shells cannot spend the pair traversal budget.
        foreach (var group in Enumerable.Range(0, parts.Count).Where(i => voidOwners[i] >= 0).GroupBy(i => voidOwners[i]))
        {
            foreach (int cavity in group)
            {
                var shellResult = CheckPair(group.Key, cavity);
                if (shellResult != BooleanSeparation.Preserved) return shellResult;
            }
            var result = Sweep(group);
            if (result != BooleanSeparation.Preserved) return result;
        }
        return BooleanSeparation.Preserved;

        BooleanSeparation Sweep(IEnumerable<int> shells)
        {
            var order = shells.OrderBy(i => bounds[i].Min.X).ToArray();
            for (int i = 0; i < order.Length; i++)
                for (int j = i + 1; j < order.Length && bounds[order[j]].Min.X <= bounds[order[i]].Max.X; j++)
                {
                    var result = CheckPair(order[i], order[j]);
                    if (result != BooleanSeparation.Preserved) return result;
                }
            return BooleanSeparation.Preserved;
        }

        BooleanSeparation CheckPair(int a, int b)
        {
            if (--traversalBudget < 0) return BooleanSeparation.BudgetExceeded;
            if (Disjoint(bounds[a], bounds[b])) return BooleanSeparation.Preserved;
            var first = Tree(a);
            var second = Tree(b);
            // Strictly disjoint ideal bounds establish separation even when
            // the gap is smaller than the triangle SAT roundoff margin.
            bool originallyDisjoint = voidOwners is null && Disjoint(IdealBounds(a), IdealBounds(b));
            return Check(first.Faces, first.Root, second.Faces, second.Root, originallyDisjoint);
        }

        BooleanSeparation Check(BooleanFace[] first, BooleanFaceNode f, BooleanFace[] second, BooleanFaceNode g, bool originallyDisjoint)
        {
            if (--traversalBudget < 0) return BooleanSeparation.BudgetExceeded;
            if (Disjoint(f.Bounds, g.Bounds)) return BooleanSeparation.Preserved;
            // Descend the larger node, visiting each potentially overlapping
            // leaf pair just once. A balanced tree bounds recursion depth.
            if (f.Left is not null && (g.Left is null || f.Count >= g.Count))
            {
                var result = Check(first, f.Left, second, g, originallyDisjoint);
                return result == BooleanSeparation.Preserved ? Check(first, f.Right!, second, g, originallyDisjoint) : result;
            }
            if (g.Left is not null)
            {
                var result = Check(first, f, second, g.Left, originallyDisjoint);
                return result == BooleanSeparation.Preserved ? Check(first, f, second, g.Right!, originallyDisjoint) : result;
            }
            for (int i = f.Start; i < f.Start + f.Count; i++)
                for (int j = g.Start; j < g.Start + g.Count; j++)
                {
                    if (--traversalBudget < 0) return BooleanSeparation.BudgetExceeded;
                    var a = first[i]; var b = second[j];
                    if (Disjoint(a.Bounds, b.Bounds)) continue;
                    if (--contactBudget < 0) return BooleanSeparation.BudgetExceeded;
                    var origin = placed.Vertices[a.A];
                    if (FacesSeparated(a, b, k => placed.Vertices[k] - origin)) continue;
                    if (voidOwners is null && !originallyDisjoint)
                    {
                        // Only new contact is a placement error. When checking a void's topology,
                        // the caller instead requires separation regardless of the original frame.
                        var localOrigin = local.Vertices[a.A];
                        if (!FacesSeparated(a, b, k => placement.ApplyVector(local.Vertices[k] - localOrigin)))
                        {
                            if (--exactBudget < 0) return BooleanSeparation.BudgetExceeded;
                            if (!ExactlySeparated(a, b, local.Vertices)) continue;
                        }
                    }
                    // Do not confuse the approximate placed SAT margin with
                    // contact if the rounded coordinates still separate.
                    if (--exactBudget < 0) return BooleanSeparation.BudgetExceeded;
                    if (!ExactlySeparated(a, b, placed.Vertices)) return BooleanSeparation.Lost;
                }
            return BooleanSeparation.Preserved;
        }

        IfcBoundingBox IdealBounds(int part)
        {
            if (!idealBounds.TryGetValue(part, out var box))
                idealBounds[part] = box = Bounds(parts[part].Indices, i => placement.ApplyVector(local.Vertices[i]));
            return box;
        }

        static IfcBoundingBox Bounds(IReadOnlyList<int> indices, Func<int, IfcVector3> point)
        {
            var result = IfcBoundingBox.Empty;
            foreach (int index in indices)
            {
                var p = point(index);
                result = result.IsEmpty ? new(p, p) : EncloseBoth(result, new(p, p));
            }
            return result;
        }

        (BooleanFace[] Faces, BooleanFaceNode Root) Tree(int part)
        {
            if (trees.TryGetValue(part, out var cached)) return cached;
            var indices = parts[part].Indices;
            var result = new BooleanFace[indices.Count / 3];
            for (int i = 0; i < result.Length; i++)
            {
                int a = indices[i * 3], b = indices[i * 3 + 1], c = indices[i * 3 + 2];
                var box = EncloseBoth(new(placed.Vertices[a], placed.Vertices[a]),
                    new(placed.Vertices[b], placed.Vertices[b]));
                result[i] = new(a, b, c, EncloseBoth(box, new(placed.Vertices[c], placed.Vertices[c])));
            }
            return trees[part] = (result, BuildFaceTree(result, 0, result.Length));
        }
    }

    private static bool Disjoint(IfcBoundingBox a, IfcBoundingBox b) =>
        a.Max.X < b.Min.X || b.Max.X < a.Min.X || a.Max.Y < b.Min.Y || b.Max.Y < a.Min.Y ||
        a.Max.Z < b.Min.Z || b.Max.Z < a.Min.Z;

    // True when an axis keeps the two triangles more than roundoff apart.
    private static bool FacesSeparated(BooleanFace f, BooleanFace g, Func<int, IfcVector3> point)
    {
        var a = point(f.A); var b = point(f.B); var c = point(f.C);
        var d = point(g.A); var e = point(g.B); var h = point(g.C);
        var ab = b - a; var bc = c - b; var ca = a - c;
        var de = e - d; var eh = h - e; var hd = d - h;
        var n = IfcVector3.Cross(ab, bc);
        var m = IfcVector3.Cross(de, eh);
        if (Gap(n) || Gap(m)) return true;
        // Face normals and edge-cross-edge axes cover noncoplanar
        // triangles. The in-plane edge normals also cover coplanar ones.
        ReadOnlySpan<IfcVector3> firstEdges = [ab, bc, ca];
        ReadOnlySpan<IfcVector3> secondEdges = [de, eh, hd];
        foreach (var u in firstEdges)
        {
            if (Gap(IfcVector3.Cross(n, u))) return true;
            foreach (var v in secondEdges)
                if (Gap(IfcVector3.Cross(u, v))) return true;
        }
        return Gap(IfcVector3.Cross(m, de)) || Gap(IfcVector3.Cross(m, eh)) || Gap(IfcVector3.Cross(m, hd));

        bool Gap(IfcVector3 axis)
        {
            double magnitude = AbsMax(axis);
            if (!(magnitude > 0) || !double.IsFinite(magnitude)) return false;
            axis = axis * (1 / magnitude);
            double p = IfcVector3.Dot(a, axis), q = IfcVector3.Dot(b, axis), r = IfcVector3.Dot(c, axis);
            double x = IfcVector3.Dot(d, axis), y = IfcVector3.Dot(e, axis), z = IfcVector3.Dot(h, axis);
            double minA = Math.Min(p, Math.Min(q, r)), maxA = Math.Max(p, Math.Max(q, r));
            double minB = Math.Min(x, Math.Min(y, z)), maxB = Math.Max(x, Math.Max(y, z));
            double margin = Math.ScaleB(Math.Max(Math.Max(AbsMax(a), AbsMax(b)), Math.Max(AbsMax(c),
                Math.Max(AbsMax(d), Math.Max(AbsMax(e), AbsMax(h))))), -45);
            return minB - maxA > margin || minA - maxB > margin;
        }
    }

    private static BooleanFaceNode BuildFaceTree(BooleanFace[] faces, int start, int count)
    {
        var box = faces[start].Bounds;
        for (int i = start + 1; i < start + count; i++) box = EncloseBoth(box, faces[i].Bounds);
        if (count <= 8) return new(box, start, count);
        var size = box.Max - box.Min;
        int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        double Center(BooleanFace face) => axis switch
        {
            0 => face.Bounds.Min.X / 2 + face.Bounds.Max.X / 2,
            1 => face.Bounds.Min.Y / 2 + face.Bounds.Max.Y / 2,
            _ => face.Bounds.Min.Z / 2 + face.Bounds.Max.Z / 2
        };
        Array.Sort(faces, start, count, Comparer<BooleanFace>.Create((a, b) => Center(a).CompareTo(Center(b))));
        int half = count / 2;
        return new(box, start, count, BuildFaceTree(faces, start, half), BuildFaceTree(faces, start + half, count - half));
    }

    private readonly record struct ExactPoint(BigInteger X, BigInteger Y, BigInteger Z)
    {
        public static ExactPoint operator -(ExactPoint a, ExactPoint b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static ExactPoint Cross(ExactPoint a, ExactPoint b) =>
            new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public static BigInteger Dot(ExactPoint a, ExactPoint b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    }

    // Exact dyadic SAT for ambiguous pairs only. Every finite double is an
    // integer times a power of two; use a common exponent for the six vertices
    // and compare integer projections without normalisation or tolerance.
    private static bool ExactlySeparated(BooleanFace f, BooleanFace g, IReadOnlyList<IfcVector3> points)
    {
        Span<double> coordinates = stackalloc double[18];
        ReadOnlySpan<int> vertices = [f.A, f.B, f.C, g.A, g.B, g.C];
        int exponent = int.MaxValue;
        for (int i = 0; i < vertices.Length; i++)
        {
            var point = points[vertices[i]];
            coordinates[3 * i] = point.X;
            coordinates[3 * i + 1] = point.Y;
            coordinates[3 * i + 2] = point.Z;
        }
        foreach (double value in coordinates)
        {
            if (!double.IsFinite(value)) return false;
            var (mantissa, power) = Decompose(value);
            if (mantissa != 0) exponent = Math.Min(exponent, power);
        }
        if (exponent == int.MaxValue) return false;
        ExactPoint Point(int index) => new(Integer(points[index].X), Integer(points[index].Y), Integer(points[index].Z));
        BigInteger Integer(double value)
        {
            var (mantissa, power) = Decompose(value);
            return mantissa == 0 ? BigInteger.Zero : new BigInteger(mantissa) << (power - exponent);
        }
        static (long Mantissa, int Power) Decompose(double value)
        {
            long bits = BitConverter.DoubleToInt64Bits(value);
            int encodedExponent = (int)((bits >> 52) & 0x7ff);
            long mantissa = bits & 0x000fffffffffffffL;
            if (encodedExponent != 0) mantissa |= 1L << 52;
            return (bits < 0 ? -mantissa : mantissa, encodedExponent == 0 ? -1074 : encodedExponent - 1075);
        }

        var a = Point(f.A); var b = Point(f.B) - a; var c = Point(f.C) - a;
        var d = Point(g.A) - a; var e = Point(g.B) - a; var h = Point(g.C) - a;
        a = default;
        var ab = b - a; var bc = c - b; var ca = a - c;
        var de = e - d; var eh = h - e; var hd = d - h;
        var n = ExactPoint.Cross(ab, bc);
        var m = ExactPoint.Cross(de, eh);
        if (Gap(n) || Gap(m)) return true;
        ReadOnlySpan<ExactPoint> firstEdges = [ab, bc, ca];
        ReadOnlySpan<ExactPoint> secondEdges = [de, eh, hd];
        foreach (var u in firstEdges)
        {
            if (Gap(ExactPoint.Cross(n, u))) return true;
            foreach (var v in secondEdges)
                if (Gap(ExactPoint.Cross(u, v))) return true;
        }
        return Gap(ExactPoint.Cross(m, de)) || Gap(ExactPoint.Cross(m, eh)) || Gap(ExactPoint.Cross(m, hd));

        bool Gap(ExactPoint axis)
        {
            if (axis == default) return false;
            var p = ExactPoint.Dot(a, axis); var q = ExactPoint.Dot(b, axis); var r = ExactPoint.Dot(c, axis);
            var x = ExactPoint.Dot(d, axis); var y = ExactPoint.Dot(e, axis); var z = ExactPoint.Dot(h, axis);
            return BigInteger.Max(p, BigInteger.Max(q, r)) < BigInteger.Min(x, BigInteger.Min(y, z)) ||
                BigInteger.Max(x, BigInteger.Max(y, z)) < BigInteger.Min(p, BigInteger.Min(q, r));
        }
    }

    private static (IfcExtrudedAreaSolid? Solid, IfcRevolvedAreaSolid? Revolved, IfcMesh? Mesh, IfcMesh? EvaluationMesh, IfcBoundingBox Bounds) ReadBooleanOperand(
        GeometryReadContext ctx, StepEntity item, GeometryPlacementPath path, IfcTransform? rebase,
        bool keepRevolvedMesh, ref bool incomplete, bool cacheRevolvedSource = false)
    {
        if (IsTaperedRevolution(item))
        {
            if (rebase is not null && !cacheRevolvedSource) path.HasRebasedTaper = true;
            // Compose the temporary Boolean translation before materialising the
            // taper vertices. The common frame retains the axes and model units.
            var taper = ParseTaperedRevolution(ctx, item, "Mesh", path, rebase: rebase, deferPlacedCaps: !cacheRevolvedSource && rebase is not null);
            if (taper is not null)
            {
                ctx.ChargeVertices(taper.Vertices.Count);
                // The saved Boolean tree uses world coordinates. An operand
                // may be unrepresentable there even when the evaluated cut is sound.
                if (!cacheRevolvedSource && path.BooleanResultPlacement is { } final &&
                    !final.Origin.IsExactIdentity && !path.UnsafeTaperExportOperand)
                {
                    ctx.CheckVertexBudget(taper.Vertices.Count);
                    var placed = final.Origin.ApplyTo(taper);
                    path.UnsafeTaperExportOperand = !SweepSurvivesPlacement(placed, null) ||
                        !BooleanPlacementPreservesVolume(taper, placed, placed.Indices, final.Origin);
                }
            }
            return (null, null, taper, null, taper?.BoundingBox ?? IfcBoundingBox.Empty);
        }
        var composed = rebase is { } translation && UsesComposedMirroredSectionExtrusion(ctx.Step, item)
            ? new GeometryFrame(translation) : (GeometryFrame?)null;
        Action? reportPrecisionLoss = rebase is { IsExactIdentity: false }
            ? () => path.RejectPlacedOperand(item.Id, "rebased Boolean") : null;
        IfcMesh? swept;
        IfcExtrudedAreaSolid? extruded;
        IfcRevolvedAreaSolid? revolved;
        // A bounds probe may already have built this revolution in its representation
        // frame. Consume the source once: the parametric object is mutable and later
        // uses may have different translations. Validate the actual placement as before.
        bool reusedRevolution = ctx.BooleanRevolvedSources.Remove(item.Id, out var source);
        if (reusedRevolution)
        {
            extruded = null;
            revolved = source.Solid;
            var placement = rebase ?? IfcTransform.Identity;
            swept = placement.ApplyTo(source.Mesh);
            if (reportPrecisionLoss is not null &&
                !IfcExtrudedAreaSolid.TranslationPreservesEdges(swept.Vertices, source.Mesh.Indices,
                    i => source.Mesh.Vertices[i], origin: placement.Origin))
                reportPrecisionLoss();
        }
        else
        {
            swept = ParseSweptSolid(ctx, item, "BooleanOperand", out extruded, out revolved,
                rebase, path, composed, reportPrecisionLoss);
        }
        var bounds = swept?.BoundingBox ?? IfcBoundingBox.Empty;
        IfcMesh? mesh = null;
        bool validateVolume = swept is not null;
        if (extruded is null && (revolved is null || keepRevolvedMesh))
        {
            mesh = swept;
            if (mesh is null)
            {
                // These readers produce a mesh in the original representation frame.
                var meshPath = rebase is { } offset && !offset.IsExactIdentity
                    ? new GeometryPlacementPath(offset, IfcTransform.Identity, path) : path;
                // Keep a disk's valid source mesh until its bounds are available. Like
                // other mesh operands, validate the temporary translation below.
                bool sweptDisk = IsSweptDiskEntity(item);
                mesh = rebase is not null && sweptDisk
                    ? ParseSweptDisk(ctx, item, "Mesh", meshPath, validateEnclosing: false)
                    : ParseMeshEntity(ctx, item, "Mesh", meshPath, ref incomplete);
                if (rebase is { } placement)
                {
                    if (meshPath != path && meshPath.PlacementRejections != 0)
                    {
                        var (id, kind) = meshPath.LastPlacementRejection;
                        path.RejectPlacedOperand(id, kind);
                    }
                    if (mesh is not null)
                    {
                        // Preserve existing handling of open surface operands. Only require
                        // finite nonzero volume when the unre-based mesh had it.
                        validateVolume = sweptDisk || SweepSurvivesPlacement(mesh, null);
                        var sourceBounds = mesh.BoundingBox;
                        if (!sourceBounds.IsEmpty)
                            bounds = new(placement.Apply(sourceBounds.Min), placement.Apply(sourceBounds.Max));
                        var placed = placement.ApplyTo(mesh);
                        if (validateVolume && !IfcExtrudedAreaSolid.TranslationPreservesEdges(placed.Vertices, mesh.Indices, i => mesh.Vertices[i], origin: placement.Origin))
                        {
                            ctx.ChargeVertices(placed.Vertices.Count);
                            path.RejectPlacedOperand(item.Id, "rebased Boolean");
                            return (null, null, placed, null, bounds);
                        }
                        mesh = placed;
                    }
                }
            }
        }

        if (rebase is { } shift)
        {
            // ParseSweptSolid placed the mesh but returns the parametric operands unplaced.
            if (extruded is not null) extruded.Position += shift.Origin;
            if (revolved is not null)
            {
                revolved.Position += shift.Origin;
                revolved.Axis.Location += shift.Origin;
            }
        }
        // The proof already charged the unplaced source. A nonidentity placement
        // creates another vertex array and is still charged, as are all later uses.
        if (!IsSweptDiskEntity(item) && (!reusedRevolution || rebase is { IsExactIdentity: false }))
            ctx.ChargeVertices((swept ?? mesh)?.Vertices.Count ?? 0);
        if (cacheRevolvedSource && rebase is { IsExactIdentity: true } && swept is not null &&
            item.Type.Equals("IFCREVOLVEDAREASOLID", StringComparison.OrdinalIgnoreCase))
            ctx.BooleanRevolvedSources[item.Id] = (swept, revolved);
        // The written tree reconstructs an extrusion from its translated frame,
        // rather than translating its already evaluated corners. Detect both
        // a collapsed profile and a frame offset rounded before adding corners.
        if (!cacheRevolvedSource && path.ValidateTaperExportOperands && !path.UnsafeTaperExportOperand &&
            path.BooleanResultPlacement is { } finalFrame && finalFrame.Origin.IsExactTranslation &&
            !finalFrame.Origin.IsExactIdentity && extruded is not null && swept is not null)
        {
            ctx.CheckVertexBudget(swept.Vertices.Count);
            bool precisionLost = false;
            var reconstructed = extruded.ToMesh(16, "BooleanOperand", finalFrame.Origin, () => precisionLost = true);
            path.UnsafeTaperExportOperand = precisionLost || reconstructed.Vertices.Count != swept.Vertices.Count ||
                !reconstructed.Indices.SequenceEqual(swept.Indices) || !SweepSurvivesPlacement(reconstructed, null) ||
                !BooleanPlacementPreservesVolume(swept, reconstructed, reconstructed.Indices, finalFrame.Origin);
        }
        if (!cacheRevolvedSource && path.ValidateTaperExportOperands && !path.UnsafeTaperExportOperand &&
            path.BooleanResultPlacement is { } finalRevolutionFrame && finalRevolutionFrame.Origin.IsExactTranslation &&
            !finalRevolutionFrame.Origin.IsExactIdentity && revolved is not null && swept is not null)
        {
            ctx.CheckVertexBudget(swept.Vertices.Count);
            var exportPlacement = finalRevolutionFrame.Origin;
            var position = revolved.Position + exportPlacement.Origin;
            var axisLocation = revolved.Axis.Location + exportPlacement.Origin;
            // The writer stores the translated position and an axis relative
            // to it. Reconstruct the same absolute axis as the reader does.
            var axis = new IfcAxis1Placement(position + (axisLocation - position), revolved.Axis.Axis,
                revolved.Axis.DirectionRatios);
            var reconstructed = new IfcRevolvedAreaSolid(revolved.Profile, revolved.Angle, position, axis)
                .ToMesh(16, 24, "BooleanOperand");
            path.UnsafeTaperExportOperand = reconstructed.Vertices.Count != swept.Vertices.Count ||
                !reconstructed.Indices.SequenceEqual(swept.Indices) || !SweepSurvivesPlacement(reconstructed, null) ||
                !IfcExtrudedAreaSolid.TranslationPreservesEdges(reconstructed.Vertices, swept.Indices,
                    i => swept.Vertices[i], origin: exportPlacement.Origin) ||
                !BooleanPlacementPreservesVolume(swept, reconstructed, reconstructed.Indices, exportPlacement);
        }
        IfcMesh? evaluationMesh = reusedRevolution && mesh is null ? swept : null;
        if (rebase is not null && validateVolume)
        {
            // The mesh was already built (and charged) by the swept-solid reader.
            // Use that exact mesh for evaluation, not a second parametric tessellation.
            var evaluated = mesh ?? swept;
            if (evaluated is not null)
            {
                bounds = evaluated.BoundingBox;
                if (!SweepSurvivesPlacement(evaluated, path))
                {
                    path.RejectPlacedOperand(item.Id, "rebased Boolean");
                    if (mesh is null) evaluationMesh = evaluated;
                    return (extruded, revolved, mesh, evaluationMesh, bounds);
                }
            }
            if (mesh is null) evaluationMesh = evaluated;
        }
        if (bounds.IsEmpty)
        {
            if (mesh is { } placedMesh) bounds = placedMesh.BoundingBox;
            else if (swept is { } sweptMesh) bounds = sweptMesh.BoundingBox;
            else if (evaluationMesh is { } evalMesh) bounds = evalMesh.BoundingBox;
        }
        return (extruded, revolved, mesh, evaluationMesh, bounds);
    }
}
