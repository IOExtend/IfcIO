using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    // The port keeps its reference direction for the next save. The geometry reader drops a projection shorter than its
    // length cutoff, so an explicit reference that is not parallel to the axis is projected again without that cutoff.
    private static IfcVector3? ReadPortReference(GeometryReadContext ctx, int? placementId, IfcTransform resolved)
    {
        if (ctx.Step.Find(placementId) is { } placement &&
            placement.Type.Equals("IFCLOCALPLACEMENT", StringComparison.OrdinalIgnoreCase) &&
            ctx.Step.Find(placement.GetRef(1)) is { } frame &&
            frame.Type.Equals("IFCAXIS2PLACEMENT3D", StringComparison.OrdinalIgnoreCase) &&
            ReadCompositeDirection(ctx.Step, frame.GetRef(2), dimensions: 3) is { } reference &&
            (frame.IsNullParameter(1) ? IfcVector3.UnitZ : ReadCompositeDirection(ctx.Step, frame.GetRef(1), dimensions: 3)) is { } axis &&
            // Directions closer to parallel than this differ only by rounding, which names no reference.
            IfcVector3.Cross(axis, reference).Length > 1e-15 &&
            ReadComposedMirroredSectionSweepPlacement(ctx.Step, frame.Id) is { } local &&
            ResolveObjectPlacement(ctx, placement.GetRef(0)) is { } parent)
            return NormalizeDirection(parent.ApplyVector(local.X));

        // Resolved axes carry the model's length scale.
        return NormalizeDirection(resolved.X);
    }
}
