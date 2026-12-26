using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static IfcVector3? FindBooleanMirroredSectionOrigin(GeometryReadContext ctx, StepEntity item, HashSet<int> active)
    {
        if (ctx.BooleanMirroredSectionOrigins.TryGetValue(item.Id, out var cached)) return cached;
        if (active.Contains(item.Id))
            throw new InvalidDataException($"Boolean operand cycle at #{item.Id}.");
        if (active.Count >= MaxBooleanDepth)
            throw new InvalidDataException($"Boolean operands at #{item.Id} exceed the depth limit ({MaxBooleanDepth}).");
        active.Add(item.Id);
        // A difference lies within its first operand, so only the host may choose the common datum.
        // Letting a disjoint cutter choose it would move the host to the cutter's site coordinates.
        var origin = string.Equals(item.GetRaw(0), ".DIFFERENCE.", StringComparison.OrdinalIgnoreCase)
            ? ReadOrigin(1)
            : ReadOrigin(1) ?? ReadOrigin(2);
        active.Remove(item.Id);
        return ctx.BooleanMirroredSectionOrigins[item.Id] = origin;

        IfcVector3? ReadOrigin(int index)
        {
            var step = ctx.Step;
            if (step.Find(item.GetRef(index)) is not { } operand) return null;
            if (IsBooleanEntity(operand)) return FindBooleanMirroredSectionOrigin(ctx, operand, active);
            if (!UsesComposedMirroredSectionExtrusion(step, operand) || !HasValidMirroredExtrusion(step, operand) ||
                ReadComposedMirroredSectionSweepPlacement(step, operand.GetRef(1)) is not { } position ||
                ReadMirroredLocalSection(ctx, step.Find(operand.GetRef(0))!) is not { } section)
                return null;
            var centre = position.Apply(section.Frame.Origin);
            return double.IsFinite(centre.X) && double.IsFinite(centre.Y) && double.IsFinite(centre.Z) ? centre : null;
        }
    }

    private static bool BooleanOperandsAreSeparated(IfcBooleanResult result, IfcTransform? rebase)
    {
        if (rebase is not { } translation ||
            !TryGetBooleanOperandBounds(result, first: true, out var firstBox) ||
            !TryGetBooleanOperandBounds(result, first: false, out var secondBox) ||
            firstBox.IsEmpty || secondBox.IsEmpty)
            return false;

        // Rebasing only translates the operands, so each coordinate can round by a fraction of an
        // ulp of the largest translated coordinate. Require more than that gap before treating the
        // cutter as provably disjoint from the host.
        double largest = Math.Max(
            Math.Max(AbsMax(firstBox.Min), AbsMax(firstBox.Max)),
            Math.Max(Math.Max(AbsMax(secondBox.Min), AbsMax(secondBox.Max)), AbsMax(translation.Origin)));
        double margin = Math.ScaleB(Math.Max(largest, 1.0), -50);
        return firstBox.Max.X + margin < secondBox.Min.X || secondBox.Max.X + margin < firstBox.Min.X
            || firstBox.Max.Y + margin < secondBox.Min.Y || secondBox.Max.Y + margin < firstBox.Min.Y
            || firstBox.Max.Z + margin < secondBox.Min.Z || secondBox.Max.Z + margin < firstBox.Min.Z;

        static double AbsMax(IfcVector3 value) =>
            Math.Max(Math.Abs(value.X), Math.Max(Math.Abs(value.Y), Math.Abs(value.Z)));
    }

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
        if (hasFirst && hasSecond)
        {
            bounds = new IfcBoundingBox(
                new(Math.Min(first.Min.X, second.Min.X), Math.Min(first.Min.Y, second.Min.Y), Math.Min(first.Min.Z, second.Min.Z)),
                new(Math.Max(first.Max.X, second.Max.X), Math.Max(first.Max.Y, second.Max.Y), Math.Max(first.Max.Z, second.Max.Z)));
            return true;
        }
        bounds = IfcBoundingBox.Empty;
        return false;
    }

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

    private static (IfcExtrudedAreaSolid? Solid, IfcRevolvedAreaSolid? Revolved, IfcMesh? Mesh, IfcMesh? EvaluationMesh, IfcBoundingBox Bounds) ReadBooleanOperand(
        GeometryReadContext ctx, StepEntity item, GeometryPlacementPath path, IfcTransform? rebase,
        bool keepRevolvedMesh, ref bool incomplete)
    {
        var composed = rebase is { } translation && UsesComposedMirroredSectionExtrusion(ctx.Step, item)
            ? new GeometryFrame(translation) : (GeometryFrame?)null;
        Action? reportPrecisionLoss = rebase is { IsExactIdentity: false }
            ? () => path.RejectPlacedOperand(item.Id, "rebased Boolean") : null;
        var swept = ParseSweptSolid(ctx, item, "BooleanOperand", out var extruded, out var revolved,
            rebase, path, composed, reportPrecisionLoss);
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
                mesh = ParseMeshEntity(ctx, item, "Mesh", meshPath, ref incomplete);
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
                        validateVolume = SweepSurvivesPlacement(mesh, null);
                        var placed = placement.ApplyTo(mesh);
                        bounds = placed.BoundingBox;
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
        if (!IsSweptDiskEntity(item)) ctx.ChargeVertices((swept ?? mesh)?.Vertices.Count ?? 0);
        IfcMesh? evaluationMesh = null;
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
