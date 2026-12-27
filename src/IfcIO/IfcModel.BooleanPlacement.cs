using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static IfcVector3? FindBooleanLocalSectionOrigin(GeometryReadContext ctx, StepEntity item, HashSet<int> active)
    {
        if (ctx.BooleanMirroredSectionOrigins.TryGetValue(item.Id, out var cached)) return cached;
        if (active.Contains(item.Id))
            throw new InvalidDataException($"Boolean operand cycle at #{item.Id}.");
        if (active.Count >= MaxBooleanDepth)
            throw new InvalidDataException($"Boolean operands at #{item.Id} exceed the depth limit ({MaxBooleanDepth}).");
        active.Add(item.Id);
        var origin = ReadOrigin(1);
        if (origin is null && ReadOrigin(2) is { } cutterOrigin)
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
        if (origin is { } datum && datum != IfcVector3.Zero &&
            string.Equals(item.GetRaw(0), ".UNION.", StringComparison.OrdinalIgnoreCase))
        {
            var first = ReadBooleanSourceBounds(ctx, item.GetRef(1), []);
            var second = ReadBooleanSourceBounds(ctx, item.GetRef(2), []);
            if (AreSeparated(first, second, IfcVector3.Zero))
            {
                // Drop only the axes on which rebasing can cost an operand precision.
                // An orthogonal offset must not discard the datum that cancels a large placement.
                var shared = new IfcVector3(
                    KeepDatumComponent(first.Min.X, first.Max.X, second.Min.X, second.Max.X, datum.X),
                    KeepDatumComponent(first.Min.Y, first.Max.Y, second.Min.Y, second.Max.Y, datum.Y),
                    KeepDatumComponent(first.Min.Z, first.Max.Z, second.Min.Z, second.Max.Z, datum.Z));
                origin = shared == IfcVector3.Zero ? null : shared;
            }
        }
        active.Remove(item.Id);
        return ctx.BooleanMirroredSectionOrigins[item.Id] = origin;

        IfcVector3? ReadOrigin(int index) => ctx.Step.Find(item.GetRef(index)) is not { } operand ? null
            : IsBooleanEntity(operand) ? FindBooleanLocalSectionOrigin(ctx, operand, active)
            : ReadBooleanLocalSectionOrigin(ctx, operand);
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
            ReadComposedMirroredSectionSweepPlacement(step, operand.GetRef(1)) is { } sweep &&
            step.Find(operand.GetRef(0)) is { } profile &&
            profile.Type.Equals("IFCRECTANGLEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            var taperCentre = sweep.Apply(ParseAxis2Placement(step, profile.GetRef(2)).Origin);
            return double.IsFinite(AbsMax(taperCentre)) ? taperCentre : null;
        }
        if (!UsesComposedMirroredSectionExtrusion(step, operand) || !HasValidMirroredExtrusion(step, operand) ||
            ReadComposedMirroredSectionSweepPlacement(step, operand.GetRef(1)) is not { } position ||
            ReadMirroredLocalSection(ctx, step.Find(operand.GetRef(0))!) is not { } section)
            return null;
        var centre = position.Apply(section.Frame.Origin);
        return double.IsFinite(AbsMax(centre)) ? centre : null;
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

    private static bool AreSeparated(IfcBoundingBox firstBox, IfcBoundingBox secondBox, IfcVector3 shift)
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
    // exactly collinear only after placing the result. If the original cap seam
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
            double expectedVolume = Volume(reference, j => placement.ApplyVector(local.Vertices[j] - origin));
            double actualVolume = Volume(actual, j => placed.Vertices[j] - placedOrigin);
            if (!double.IsFinite(expectedVolume) || expectedVolume == 0 || !double.IsFinite(actualVolume) ||
                Math.Abs(actualVolume - expectedVolume) > Math.Abs(expectedVolume) * 1e-8)
                return false;
        }
        return true;

        static double Volume(IReadOnlyList<int> indices, Func<int, IfcVector3> relative)
        {
            double volume = 0, error = 0;
            for (int i = 0; i < indices.Count; i += 3)
            {
                double term = IfcVector3.Dot(relative(indices[i]),
                    IfcVector3.Cross(relative(indices[i + 1]), relative(indices[i + 2])));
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
    private static bool BooleanPlacementPreservesComponentSeparation(IfcMesh local, IfcMesh placed,
        IReadOnlyList<int> referenceWinding, IfcTransform placement)
    {
        var parts = IfcMeshTopology.GetParts(local.Vertices.Count, referenceWinding);
        if (parts.Count <= 1) return true;

        var bounds = new (IfcBoundingBox Expected, IfcBoundingBox Actual)[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            var indices = parts[i].Indices;
            var expected = IfcBoundingBox.Empty;
            var actual = IfcBoundingBox.Empty;
            foreach (int index in indices)
            {
                var a = placement.ApplyVector(local.Vertices[index]);
                var b = placed.Vertices[index];
                expected = expected.IsEmpty ? new(a, a) : EncloseBoth(expected, new(a, a));
                actual = actual.IsEmpty ? new(b, b) : EncloseBoth(actual, new(b, b));
            }
            bounds[i] = (expected, actual);
        }

        return PreservesIntervals(p => p.X) && PreservesIntervals(p => p.Y) && PreservesIntervals(p => p.Z);

        bool PreservesIntervals(Func<IfcVector3, double> axis)
        {
            // Sweep ideal lower and upper endpoints independently. The
            // largest placed upper endpoint of all earlier disjoint intervals
            // must remain strictly below the current placed lower endpoint.
            // This detects rounded-away gaps without a quadratic shell scan.
            var starts = bounds.OrderBy(b => axis(b.Expected.Min)).ToArray();
            var ends = bounds.OrderBy(b => axis(b.Expected.Max)).ToArray();
            double last = double.NegativeInfinity;
            int k = 0;
            foreach (var current in starts)
            {
                while (k < ends.Length && axis(ends[k].Expected.Max) < axis(current.Expected.Min))
                {
                    last = Math.Max(last, axis(ends[k].Actual.Max));
                    k++;
                }
                if (last >= axis(current.Actual.Min)) return false;
            }
            return true;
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
            if (taper is not null) ctx.ChargeVertices(taper.Vertices.Count);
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
