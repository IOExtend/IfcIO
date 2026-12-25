using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static bool IsMirroredChannelDefinition(StepEntity profile) =>
        profile.Type.Equals("IFCMIRROREDPROFILEDEF", StringComparison.OrdinalIgnoreCase);

    private static bool IsDerivedChannelDefinition(StepEntity profile) =>
        profile.Type.Equals("IFCDERIVEDPROFILEDEF", StringComparison.OrdinalIgnoreCase) ||
        IsMirroredChannelDefinition(profile);

    private static IfcArbitraryClosedProfileDef? ParseDerivedChannelProfile(
        GeometryReadContext ctx, StepEntity derived, string name)
    {
        if (ReadDerivedChannel(ctx, derived) is not { } definition)
            return null;

        // The channel boundary already includes the parent's Position and RefDirection.
        // Keep a straight polygon, reversing reflected rings to retain their cap orientation.
        var (channel, origin, x, y, sx, sy, mirror) = definition;
        var ring = channel.GetBoundaryPoints().Select(p => origin + x * (p.X * sx) + y * (p.Y * sy)).ToArray();
        if (ring.Length != 8 || ring.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)) ||
            ring.Distinct().Count() != ring.Length || IfcArbitraryProfileDefWithVoids.TriangulateCap(ring, []) is null)
            return null;

        if (mirror) Array.Reverse(ring);
        return new IfcArbitraryClosedProfileDef(ring.Append(ring[0]), name);
    }

    private static (IfcUShapeProfileDef Channel, IfcVector3 Origin, IfcVector3 X, IfcVector3 Y,
        double ScaleX, double ScaleY, bool Mirror)? ReadDerivedChannel(
        GeometryReadContext ctx, StepEntity derived, bool composite = false)
    {
        var step = ctx.Step;
        if (!IsArea(derived) ||
            step.Find(derived.GetRef(2)) is not { } parent ||
            !parent.Type.Equals("IFCUSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase) ||
            !IsArea(parent) ||
            !HasValidCompositePlacement(step, parent, 2, dimensions: 2, allowOmitted: ctx.Schema != IfcSchema.Ifc2x3) ||
            !IsZeroOrOmitted(parent, 7) || !IsZeroOrOmitted(parent, 8) || !IsZeroOrOmitted(parent, 9))
            return null;

        if (IsMirroredChannelDefinition(derived))
        {
            // IFC4+ derives Operator rather than serializing a transformation reference.
            // Reflect X after applying the parent's own 2D position and rotation.
            if (ctx.Schema == IfcSchema.Ifc2x3 || derived.Arguments.Count != 5 ||
                derived.Arguments[3] != "*" || parent.Arguments.Count != 10 ||
                ReadChannel() is not { } mirroredChannel)
                return null;
            return (mirroredChannel, IfcVector3.Zero, IfcVector3.UnitX * -1, IfcVector3.UnitY, 1, 1, true);
        }

        if (step.Find(derived.GetRef(3)) is not { } op ||
            ReadProfileVector(step.Find(op.GetRef(2)), "IFCCARTESIANPOINT", dimensions: 2) is not { } origin)
            return null;

        bool nonUniform = op.Type.Equals("IFCCARTESIANTRANSFORMATIONOPERATOR2DNONUNIFORM", StringComparison.OrdinalIgnoreCase);
        if (!nonUniform && !op.Type.Equals("IFCCARTESIANTRANSFORMATIONOPERATOR2D", StringComparison.OrdinalIgnoreCase))
            return null;

        var axis1 = ReadCompositeDirection(step, op.GetRef(0), dimensions: 2);
        var axis2 = ReadCompositeDirection(step, op.GetRef(1), dimensions: 2);
        if (axis1 is null && !op.IsNullParameter(0) || axis2 is null && !op.IsNullParameter(1))
            return null;

        // IfcBaseAxis: axis 1 determines X when present, axis 2 selects the sense of Y.
        var x = axis1 ?? (axis2 is { } yOnly ? new IfcVector3(yOnly.Y, -yOnly.X, 0) : IfcVector3.UnitX);
        var y = new IfcVector3(-x.Y, x.X, 0);
        bool mirror = axis2 is { } yAxis && IfcVector3.Dot(y, yAxis) < 0;
        if (mirror) y = y * -1;

        double sx = op.IsNullParameter(3) ? 1 : op.GetReal(3) ?? double.NaN;
        double sy = !nonUniform || op.IsNullParameter(4) ? sx : op.GetReal(4) ?? double.NaN;
        if (!IsPositive(sx) || !IsPositive(sy) ||
            ReadChannel() is not { } channel)
            return null;

        if (composite)
        {
            bool ifc2x3 = ctx.Schema == IfcSchema.Ifc2x3;
            if (derived.Arguments.Count != 5 || parent.Arguments.Count != (ifc2x3 ? 11 : 10) ||
                op.Arguments.Count != (nonUniform ? 5 : 4) ||
                (ifc2x3 && (!parent.IsNullParameter(7) || !parent.IsNullParameter(8) ||
                    (!parent.IsNullParameter(10) && !IsPositive(parent.GetReal(10) ?? double.NaN)))))
                return null;
        }
        return (channel, origin, x, y, sx, sy, mirror);

        IfcUShapeProfileDef? ReadChannel() =>
            ParseProfile(ctx, parent.Id, out _) is IfcUShapeProfileDef channel &&
            IsPositive(channel.FlangeWidth) && IsPositive(channel.Depth) &&
            IsPositive(channel.WebThickness) && channel.WebThickness < channel.FlangeWidth &&
            IsPositive(channel.FlangeThickness) && channel.FlangeThickness < channel.Depth / 2
                ? channel : null;

        static bool IsArea(StepEntity entity) =>
            string.Equals(entity.GetRaw(0), ".AREA.", StringComparison.OrdinalIgnoreCase);

        static bool IsPositive(double value) => double.IsFinite(value) && value > 0;

        static bool IsZeroOrOmitted(StepEntity entity, int index) =>
            entity.IsNullParameter(index) || entity.GetReal(index) == 0;
    }
}
