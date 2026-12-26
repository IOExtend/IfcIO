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
        var origin = ReadOrigin(1) ?? ReadOrigin(2);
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

    private static (IfcExtrudedAreaSolid? Solid, IfcRevolvedAreaSolid? Revolved, IfcMesh? Mesh, IfcMesh? EvaluationMesh) ReadBooleanOperand(
        GeometryReadContext ctx, StepEntity item, GeometryPlacementPath path, IfcTransform? rebase,
        bool keepRevolvedMesh, ref bool incomplete)
    {
        var composed = rebase is { } translation && UsesComposedMirroredSectionExtrusion(ctx.Step, item)
            ? new GeometryFrame(translation) : (GeometryFrame?)null;
        Action? reportPrecisionLoss = rebase is { IsExactIdentity: false }
            ? () => path.RejectPlacedOperand(item.Id, "rebased Boolean") : null;
        var swept = ParseSweptSolid(ctx, item, "BooleanOperand", out var extruded, out var revolved,
            rebase, path, composed, reportPrecisionLoss);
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
                        if (validateVolume && !IfcExtrudedAreaSolid.TranslationPreservesEdges(placed.Vertices, mesh.Indices, i => mesh.Vertices[i], origin: placement.Origin))
                        {
                            ctx.ChargeVertices(placed.Vertices.Count);
                            path.RejectPlacedOperand(item.Id, "rebased Boolean");
                            return (null, null, null, null);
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
            if (evaluated is not null && !SweepSurvivesPlacement(evaluated, path))
            {
                path.RejectPlacedOperand(item.Id, "rebased Boolean");
                return (null, null, null, null);
            }
            if (mesh is null) evaluationMesh = evaluated;
        }
        return (extruded, revolved, mesh, evaluationMesh);
    }
}
