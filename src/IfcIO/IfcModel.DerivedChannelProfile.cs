using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static bool IsMirroredProfileDefinition(StepEntity profile) =>
        profile.Type.Equals("IFCMIRROREDPROFILEDEF", StringComparison.OrdinalIgnoreCase);

    private static bool IsDerivedOrMirroredProfileDefinition(StepEntity profile) =>
        profile.Type.Equals("IFCDERIVEDPROFILEDEF", StringComparison.OrdinalIgnoreCase) ||
        IsMirroredProfileDefinition(profile);

    private static bool IsMirroredAngleDefinition(StepFile step, StepEntity profile) =>
        IsMirroredProfileDefinition(profile) &&
        step.Find(profile.GetRef(2)) is { } parent &&
        parent.Type.Equals("IFCLSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase);

    private static bool IsMirroredZedDefinition(StepFile step, StepEntity profile) =>
        IsMirroredProfileDefinition(profile) &&
        step.Find(profile.GetRef(2)) is { } parent &&
        parent.Type.Equals("IFCZSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase);

    private static bool IsMirroredLippedChannelDefinition(StepFile step, StepEntity profile) =>
        IsMirroredProfileDefinition(profile) &&
        step.Find(profile.GetRef(2)) is { } parent &&
        parent.Type.Equals("IFCCSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase);

    private static bool IsMirroredTeeDefinition(StepFile step, StepEntity profile) =>
        IsMirroredProfileDefinition(profile) &&
        step.Find(profile.GetRef(2)) is { } parent &&
        parent.Type.Equals("IFCTSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase);

    private static bool IsMirroredISectionDefinition(StepFile step, StepEntity profile) =>
        IsMirroredProfileDefinition(profile) &&
        step.Find(profile.GetRef(2)) is { } parent &&
        parent.Type.Equals("IFCISHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase);

    private static bool IsMirroredRectangleDefinition(StepFile step, StepEntity profile) =>
        IsMirroredProfileDefinition(profile) &&
        step.Find(profile.GetRef(2)) is { } parent &&
        parent.Type.Equals("IFCRECTANGLEPROFILEDEF", StringComparison.OrdinalIgnoreCase);

    private static bool IsMirroredTrapeziumDefinition(StepFile step, StepEntity profile) =>
        IsMirroredProfileDefinition(profile) &&
        step.Find(profile.GetRef(2)) is { } parent &&
        parent.Type.Equals("IFCTRAPEZIUMPROFILEDEF", StringComparison.OrdinalIgnoreCase);

    private static bool IsMirroredLocalSectionDefinition(StepFile step, StepEntity profile) =>
        IsMirroredAngleDefinition(step, profile) || IsMirroredZedDefinition(step, profile) ||
        IsMirroredLippedChannelDefinition(step, profile) || IsMirroredTeeDefinition(step, profile) ||
        IsMirroredRectangleDefinition(step, profile) || IsMirroredISectionDefinition(step, profile) ||
        IsMirroredTrapeziumDefinition(step, profile);

    private static bool UsesComposedMirroredSectionFrame(StepFile step, StepEntity profile) =>
        IsMirroredRectangleDefinition(step, profile) || IsMirroredISectionDefinition(step, profile) ||
        IsMirroredTrapeziumDefinition(step, profile) ||
        (IsMirroredTeeDefinition(step, profile) && step.Find(profile.GetRef(2))?.GetTokenReal(7) is > 0) ||
        (IsMirroredAngleDefinition(step, profile) && step.Find(profile.GetRef(2))?.GetTokenReal(6) is > 0);

    // Compares a whole argument token, so print separators around it do not change the meaning.
    private static bool HasToken(StepEntity entity, int index, string value) =>
        entity.GetToken(index).Equals(value, StringComparison.OrdinalIgnoreCase);

    private static (IfcVector3[] Outer, IfcTransform Frame, IfcBoundingBox? RoundedBounds)? ReadMirroredLocalSection(
        GeometryReadContext ctx, StepEntity mirrored)
    {
        var step = ctx.Step;
        if (ctx.Schema == IfcSchema.Ifc2x3 || mirrored.Arguments.Count != 5 || !HasToken(mirrored, 3, "*") ||
            !HasToken(mirrored, 0, ".AREA.") ||
            step.Find(mirrored.GetRef(2)) is not { } parent ||
            !HasToken(parent, 0, ".AREA.") ||
            !HasValidCompositePlacement(step, parent, 2, dimensions: 2, allowOmitted: true) ||
            parent.GetTokenReal(3) is not double firstDimension || !double.IsFinite(firstDimension) || firstDimension <= 0)
            return null;

        // Rectangles have only XDim and YDim. Trapezia store height after both
        // widths; the remaining sections store thickness in that same slot.
        bool rectangle = parent.Type.Equals("IFCRECTANGLEPROFILEDEF", StringComparison.OrdinalIgnoreCase);
        if (parent.GetTokenReal(rectangle ? 4 : 5) is not double heightOrThickness ||
            !double.IsFinite(heightOrThickness) || heightOrThickness <= 0)
            return null;

        double thickness = heightOrThickness;
        double depth = firstDimension;
        IfcVector3[] outer;
        double? roundedWidth = null;
        double roundedRadius = 0;
        if (rectangle)
        {
            if (parent.Arguments.Count != 5) return null;
            outer = new IfcRectangleProfileDef(firstDimension, heightOrThickness).GetLocalBoundaryPoints().ToArray();
        }
        else if (parent.Type.Equals("IFCTRAPEZIUMPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            if (parent.Arguments.Count != 7 || parent.GetTokenReal(4) is not double topWidth ||
                parent.GetTokenReal(6) is not double offset)
                return null;

            var section = new IfcTrapeziumProfileDef(firstDimension, topWidth, heightOrThickness, offset);
            if (!section.HasValidDimensions || !section.HasValidPlacement) return null;
            outer = section.GetBoundaryPoints().ToArray();
        }
        else if (parent.Type.Equals("IFCLSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            double width = parent.IsNullParameter(4) ? depth : parent.GetTokenReal(4) ?? double.NaN;
            if (parent.Arguments.Count != 9 || !IsZeroOrOmitted(7) || !IsZeroOrOmitted(8) ||
                !double.IsFinite(width) || width <= thickness || depth <= thickness)
                return null;

            // The L-section outline starts at its lower left corner. IFC normally puts
            // Position at the bounding-box centre; retain the explicit legacy opt-in.
            double? radius = parent.IsNullParameter(6) ? null : parent.GetTokenReal(6) ?? double.NaN;
            double shortLeg = Math.Min(width, depth);
            double maxRadius = shortLeg - thickness;
            // The clearance inherits rounding from both input dimensions, even when it is small.
            double radiusRoundoff = 2e-15 * shortLeg;
            if (radius is double r && (!double.IsFinite(r) || r < 0 || r - maxRadius > radiusRoundoff))
                return null;
            var section = new IfcLShapeProfileDef(depth, width, thickness, radius);
            var centre = ctx.LegacyIfcIoLShapePositionIsCorner ? IfcVector3.Zero : IfcLShapeProfileDef.CentreOffset(width, depth);
            outer = section.GetMirroredBoundaryPoints(128, out var limits).Select(p => p - centre).ToArray();
            if (radius is > 0)
            {
                // The concave root contributes 32 chords. Only shared endpoints at
                // limiting radii may disappear; a positive fillet must not become sharp.
                if (section.EffectiveFilletRadius <= 0) return null;
                if (outer.Length != 38 - (limits.Width ? 1 : 0) - (limits.Depth ? 1 : 0))
                    return null;
            }
            else if (outer.Length != 6) return null;
        }
        else if (parent.Type.Equals("IFCZSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            // A Z-section is already centred on the bounding box; its flange extends
            // in opposite directions at the two ends of the web.
            double width = parent.GetTokenReal(4) ?? double.NaN;
            double flange = parent.GetTokenReal(6) ?? double.NaN;
            if (parent.Arguments.Count != 9 || !IsZeroOrOmitted(7) || !IsZeroOrOmitted(8) ||
                !double.IsFinite(width) || width <= thickness ||
                !double.IsFinite(flange) || flange <= 0 || flange >= depth * 0.5)
                return null;
            var section = new IfcZShapeProfileDef(depth, width, thickness, flange);
            outer = section.GetUnplacedBoundaryPoints(16).ToArray();
            if (outer.Length != 8) return null;
        }
        else if (parent.Type.Equals("IFCISHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            double width = firstDimension;
            double overallDepth = parent.GetTokenReal(4) ?? double.NaN;
            double flange = parent.GetTokenReal(6) ?? double.NaN;
            if (parent.Arguments.Count != 10 || !IsZeroOrOmitted(8) ||
                !IsZeroOrOmitted(9) || width <= thickness || !double.IsFinite(overallDepth) ||
                !double.IsFinite(flange) || flange <= 0 || flange >= overallDepth * 0.5)
                return null;
            double? radius = parent.IsNullParameter(7) ? null : parent.GetTokenReal(7) ?? double.NaN;
            double flangeClearance = (width - thickness) * 0.5;
            double webClearance = overallDepth * 0.5 - flange;
            double radiusRoundoff = 2e-15 * Math.Max(width, overallDepth);
            if (radius is double r && (!double.IsFinite(r) || r < 0 ||
                r - Math.Min(flangeClearance, webClearance) > radiusRoundoff))
                return null;
            var section = new IfcIShapeProfileDef(width, overallDepth, thickness, flange, radius);
            outer = section.GetMirroredBoundaryPoints(128, out bool rootsPreserved).ToArray();
            if (radius is > 0)
            {
                // Keep at least one interior sample on each root fillet; tangent endpoints
                // may still merge with the adjacent edge or the opposite root.
                if (!rootsPreserved) return null;
            }
            else if (outer.Length != 12) return null;
        }
        else if (parent.Type.Equals("IFCTSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            // A T-section is centred on its bounding box, with the flange at +Y.
            double width = parent.GetTokenReal(4) ?? double.NaN;
            double flange = parent.GetTokenReal(6) ?? double.NaN;
            if (parent.Arguments.Count != 12 || !IsZeroOrOmitted(8) ||
                !IsZeroOrOmitted(9) || !IsZeroOrOmitted(10) || !IsZeroOrOmitted(11) ||
                !double.IsFinite(width) || width <= thickness ||
                !double.IsFinite(flange) || flange <= 0 || flange >= depth)
                return null;
            double? radius = parent.IsNullParameter(7) ? null : parent.GetTokenReal(7) ?? double.NaN;
            var section = new IfcTShapeProfileDef(depth, width, thickness, flange) { FilletRadius = radius };
            if (!section.HasValidFillet) return null;
            outer = section.GetUnplacedBoundaryPoints(128).ToArray();
            if (radius is > 0)
            {
                // Each quarter arc contributes 32 chords. Only tangent endpoints shared
                // with the flange edge or web tip may be removed; never flatten a fillet.
                if (section.EffectiveFilletRadius <= 0) return null;
                int expected = 72 - ((section.FilletTangentMask & 1) != 0 ? 2 : 0)
                    - ((section.FilletTangentMask & 2) != 0 ? 2 : 0);
                if (outer.Length != expected) return null;
            }
            else if (outer.Length != 8) return null;
        }
        else if (parent.Type.Equals("IFCCSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            // An omitted radius is sharp; an explicit zero retains the outer bends.
            if (parent.Arguments.Count != 8)
                return null;
            double width = parent.GetTokenReal(4) ?? double.NaN;
            double girth = parent.GetTokenReal(6) ?? double.NaN;
            if (!double.IsFinite(width) || thickness >= width * 0.5 ||
                !double.IsFinite(girth) || girth <= thickness || girth >= depth * 0.5)
                return null;
            double? radius = parent.IsNullParameter(7) ? null : parent.GetTokenReal(7) ?? double.NaN;
            double maxRadius = Math.Min(Math.Min(width * 0.5, depth * 0.5), girth) - thickness;
            double tolerance = 1e-12 * Math.Min(width, depth);
            if (radius is double r && (!double.IsFinite(r) || r < 0 || r - maxRadius > tolerance))
                return null;
            var section = new IfcCShapeProfileDef(depth, width, thickness, girth)
            {
                InternalFilletRadius = radius,
            };
            outer = section.GetLocalBoundaryPoints(128).ToArray();
            if (radius is null)
            {
                if (outer.Length != 12) return null;
            }
            else
            {
                // Keep all bend samples, allowing only the coincident tangent endpoints
                // when the radius fills a return lip or the web-to-flange bend centre
                // reaches the section mid-plane. Do not flatten unresolved bends.
                double innerRadius = Math.Min(radius.Value, maxRadius);
                double outerRadius = innerRadius + thickness;
                int expected = 268
                    - (2 * Math.Abs(width * 0.5 - outerRadius) <= tolerance ? 4 : 0)
                    - (Math.Abs(outerRadius - girth) <= tolerance ? 4 : 0);
                if (radius == 0 ? outer.Length != 140 : outer.Length != expected)
                    return null;
                roundedWidth = width;
                roundedRadius = outerRadius;
            }
        }
        else
        {
            return null;
        }

        if (!IsValidMirroredRing(outer))
            return null;
        var parentFrame = ParseAxis2Placement(step, parent.GetRef(2));
        // Mirror the parent after its own placement, not at its local origin.
        var reflection = new IfcTransform(IfcVector3.UnitX * -1, IfcVector3.UnitY, IfcVector3.UnitZ, IfcVector3.Zero);
        var frame = reflection.Multiply(parentFrame);
        // The full rounded outer envelope is conservative between arc samples as well.
        IfcBoundingBox? bounds = roundedWidth is double w
            ? RoundedRectangleBounds(frame.Origin, w, depth, roundedRadius, Math.Atan2(frame.X.Y, frame.X.X))
            : null;
        return (outer, frame, bounds);

        bool IsZeroOrOmitted(int index) => parent.IsNullParameter(index) || parent.GetTokenReal(index) == 0;
    }

    private static bool IsValidMirroredRing(IfcVector3[] ring) =>
        ring.All(p => double.IsFinite(p.X) && double.IsFinite(p.Y)) && ring.Distinct().Count() == ring.Length;

    private static IfcVector3[]? PlaceMirroredRing(IfcVector3[] outer, IfcTransform frame)
    {
        var placed = outer.Select(frame.Apply).ToArray();
        return IsValidMirroredRing(placed) ? placed : null;
    }

    private static IfcArbitraryClosedProfileDef? ParseDerivedOrMirroredProfile(
        GeometryReadContext ctx, StepEntity derived, string name)
    {
        if (IsMirroredLocalSectionDefinition(ctx.Step, derived) && !UsesComposedMirroredSectionFrame(ctx.Step, derived))
        {
            if (ReadMirroredLocalSection(ctx, derived) is not { } section ||
                PlaceMirroredRing(section.Outer, section.Frame) is not { } placed ||
                IfcArbitraryProfileDefWithVoids.TriangulateCap(placed, []) is null)
                return null;
            Array.Reverse(placed);
            return new IfcArbitraryClosedProfileDef(placed.Append(placed[0]), name);
        }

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

        if (IsMirroredProfileDefinition(derived))
        {
            // IFC4+ derives Operator rather than serializing a transformation reference.
            // Reflect X after applying the parent's own 2D position and rotation.
            if (ctx.Schema == IfcSchema.Ifc2x3 || derived.Arguments.Count != 5 ||
                !HasToken(derived, 3, "*") || parent.Arguments.Count != 10 ||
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
                    (!parent.IsNullParameter(10) && !IsPositive(parent.GetTokenReal(10) ?? double.NaN)))))
                return null;
        }
        return (channel, origin, x, y, sx, sy, mirror);

        IfcUShapeProfileDef? ReadChannel() =>
            ParseProfile(ctx, parent.Id, out _) is IfcUShapeProfileDef channel &&
            IsPositive(channel.FlangeWidth) && IsPositive(channel.Depth) &&
            IsPositive(channel.WebThickness) && channel.WebThickness < channel.FlangeWidth &&
            IsPositive(channel.FlangeThickness) && channel.FlangeThickness < channel.Depth / 2
                ? channel : null;

        static bool IsArea(StepEntity entity) => HasToken(entity, 0, ".AREA.");

        static bool IsPositive(double value) => double.IsFinite(value) && value > 0;

        static bool IsZeroOrOmitted(StepEntity entity, int index) =>
            entity.IsNullParameter(index) || entity.GetTokenReal(index) == 0;
    }
}
