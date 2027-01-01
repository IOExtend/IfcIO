using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static bool IsPlacementDependentCompositeExtrusion(StepFile step, StepEntity item) =>
        item.Type.Equals("IFCEXTRUDEDAREASOLID", StringComparison.OrdinalIgnoreCase) &&
        step.Find(item.GetRef(0)) is { } composite &&
        composite.Type.Equals("IFCCOMPOSITEPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
        composite.GetRefList(2).Any(id =>
            step.Find(id) is { } child &&
            (child.Type.Equals("IFCCENTERLINEPROFILEDEF", StringComparison.OrdinalIgnoreCase) ||
             child.Type.Equals("IFCASYMMETRICISHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase) ||
             IsDerivedOrMirroredProfileDefinition(child)));

    private static IfcMesh? ParseCompositeExtrusion(
        GeometryReadContext ctx, StepEntity extrusion, StepEntity composite, string meshName,
        GeometryPlacementPath placementPath, out bool inWorldFrame)
    {
        inWorldFrame = false;
        // Limit pairwise separation checks to a practical number of children.
        const int maxProfiles = 256;
        bool optionalPosition = ctx.Schema != IfcSchema.Ifc2x3;
        if (!IsArea(composite) ||
            ReadCompleteRefs(composite, 2) is not { Count: >= 2 and <= maxProfiles } refs ||
            refs.Distinct().Count() != refs.Count ||
            extrusion.GetTokenReal(3) is not double depth || !double.IsFinite(depth) || depth <= 0 ||
            !HasValidCompositePlacement(ctx.Step, extrusion, 1, dimensions: 3, allowOmitted: optionalPosition) ||
            ReadCompositeDirection(ctx.Step, extrusion.GetRef(2), dimensions: 3) is not { } direction || direction.Z == 0)
            return null;

        bool hasComposedMirroredSection = refs.Any(id => ctx.Step.Find(id) is { } child && UsesComposedMirroredSectionFrame(ctx.Step, child));
        int? positionId = StepEntity.ParseRef(extrusion.GetToken(1));
        var sweepPlacement = hasComposedMirroredSection
            ? ReadComposedMirroredSectionSweepPlacement(ctx.Step, positionId)
            : ParseAxis2Placement(ctx.Step, positionId);
        if (sweepPlacement is not { } position) return null;
        var shear = new IfcTransform(IfcVector3.UnitX, IfcVector3.UnitY, direction, IfcVector3.Zero);
        var transform = hasComposedMirroredSection
            ? placementPath.ComposedFrame.Append(position).Append(shear)
            : new GeometryFrame(position.Multiply(shear));
        var vertices = new List<IfcVector3>();
        var indices = new List<int>();
        var sections = new List<(IfcBoundingBox Bounds, IfcVector3 Origin)>();
        bool checkAllChildren = refs.Any(id =>
            ctx.Step.Find(id) is { } profile &&
            (profile.Type.Equals("IFCASYMMETRICISHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase) ||
             IsDerivedOrMirroredProfileDefinition(profile)));
        foreach (int id in refs)
        {
            if (ctx.Step.Find(id) is not { } child || !IsArea(child))
                return null;

            IReadOnlyList<IfcVector3> outer;
            IfcArbitraryProfileDefWithVoids.Cap? cap = null;
            IfcBoundingBox? exactBounds = null;
            var boundsOrigin = IfcVector3.Zero;
            var componentTransform = transform;
            bool centerline = false;
            if (child.Type.Equals("IFCARBITRARYCLOSEDPROFILEDEF", StringComparison.OrdinalIgnoreCase))
            {
                int remaining = IfcFaceTriangulator.MaxFaceVertices;
                if (ReadClosedProfileRing(ctx, child.GetRef(2), ref remaining) is not { } ring)
                    return null;
                outer = ring;
            }
            else if (child.Type.Equals("IFCARBITRARYPROFILEDEFWITHVOIDS", StringComparison.OrdinalIgnoreCase))
            {
                if (ParseProfileWithVoids(ctx, child, "") is not { } voided)
                    return null;
                outer = voided.OuterBoundary;
                cap = voided.TriangulatedCap;
            }
            else if (child.Type.Equals("IFCCENTERLINEPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
                child.Arguments.Count == 4 && ParseProfile(ctx, id, out _) is IfcCenterLineProfileDef strip)
            {
                // The parsed strip has already validated its open straight path and constant thickness.
                // Its polygon lies directly in the sweep's XY plane. Triangulate near a local origin
                // while checking separation in the original profile coordinates.
                var origin = strip.CurvePoints[0];
                outer = CompositeCenterlineBoundary(strip, origin);
                if (outer.Count == 0)
                    return null;
                // Keep both outlines in the separation check: eliminating redundant samples must
                // never turn touching sections into disjoint ones.
                exactBounds = IfcBoundingBox.FromPoints(strip.GetBoundaryPoints()
                    .Concat(outer.Select(point => point + origin)).ToArray());
                componentTransform = transform.Append(IfcTransform.Translation(origin));
                centerline = true;
            }
            else if (child.Type.Equals("IFCRECTANGLEPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
                child.GetReal(3) is double width && double.IsFinite(width) && width > 0 &&
                child.GetReal(4) is double height && double.IsFinite(height) && height > 0 &&
                HasValidCompositePlacement(ctx.Step, child, 2, dimensions: 2, allowOmitted: optionalPosition) &&
                ParseProfile(ctx, id, out var rotation) is { } rectangle)
            {
                if (hasComposedMirroredSection)
                {
                    // Keep the rectangular corners local too. Adding them to a large profile
                    // origin can round away overlap or change the width before the sweep cancels it.
                    var rectangleFrame = ParseAxis2Placement(ctx.Step, child.GetRef(2));
                    outer = new IfcRectangleProfileDef(width, height).GetBoundaryPoints();
                    componentTransform = transform.Append(rectangleFrame);
                    boundsOrigin = rectangleFrame.Origin;
                    exactBounds = IfcBoundingBox.FromPoints(outer.Select(rectangleFrame.ApplyVector).ToArray());
                }
                else
                {
                    outer = rectangle.GetBoundaryPoints().Select(rotation.Apply).ToArray();
                }
            }
            else if ((child.Type.Equals("IFCCIRCLEPROFILEDEF", StringComparison.OrdinalIgnoreCase) ||
                      child.Type.Equals("IFCCIRCLEHOLLOWPROFILEDEF", StringComparison.OrdinalIgnoreCase)) &&
                HasValidCompositePlacement(ctx.Step, child, 2, dimensions: 2, allowOmitted: optionalPosition))
            {
                // Use the true outer circle bounds, not just its inscribed polygon:
                // a rotated sample can miss the cardinal points of two touching sections.
                const int segments = 128;
                var profile = ParseProfile(ctx, id, out var circleRotation);
                IfcVector3 centre;
                double radius;
                if (profile is IfcCircleProfileDef circle && circle.Radius > 0 && double.IsFinite(circle.Radius))
                {
                    centre = circle.Position;
                    radius = circle.Radius;
                    if (hasComposedMirroredSection)
                    {
                        circle.Position = IfcVector3.Zero;
                        componentTransform = transform.Append(ParseAxis2Placement(ctx.Step, child.GetRef(2)));
                        outer = circle.GetBoundaryPoints(segments);
                    }
                    else outer = circle.GetBoundaryPoints(segments).Select(circleRotation.Apply).ToArray();
                }
                else if (profile is IfcCircleHollowProfileDef tube && tube.IsValid)
                {
                    centre = tube.Position;
                    radius = tube.Radius;
                    if (hasComposedMirroredSection)
                    {
                        tube.Position = IfcVector3.Zero;
                        componentTransform = transform.Append(IfcTransform.Translation(centre));
                    }
                    outer = tube.GetBoundaryPoints(segments);
                    cap = tube.CreateCap(segments);
                }
                else
                {
                    return null;
                }

                var extent = new IfcVector3(radius, radius, 0);
                boundsOrigin = hasComposedMirroredSection ? centre : IfcVector3.Zero;
                exactBounds = hasComposedMirroredSection ? new IfcBoundingBox(-extent, extent) : new IfcBoundingBox(centre - extent, centre + extent);
            }
            else if (child.Type.Equals("IFCELLIPSEPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
                HasValidCompositePlacement(ctx.Step, child, 2, dimensions: 2, allowOmitted: optionalPosition) &&
                ParseProfile(ctx, id, out _) is IfcEllipseProfileDef ellipse &&
                ellipse.HasValidSemiAxes && ellipse.HasValidPlacement)
            {
                const int segments = 128;
                var centre = ellipse.Position;
                if (hasComposedMirroredSection)
                {
                    ellipse.Position = IfcVector3.Zero;
                    componentTransform = transform.Append(IfcTransform.Translation(centre));
                }
                outer = ellipse.GetBoundaryPoints(segments);
                // The extrema of a rotated ellipse need not be present in its sampled ring.
                double cos = Math.Cos(ellipse.RotationRadians), sin = Math.Sin(ellipse.RotationRadians);
                var extent = new IfcVector3(
                    double.Hypot(ellipse.SemiAxis1 * cos, ellipse.SemiAxis2 * sin),
                    double.Hypot(ellipse.SemiAxis1 * sin, ellipse.SemiAxis2 * cos), 0);
                boundsOrigin = hasComposedMirroredSection ? centre : IfcVector3.Zero;
                exactBounds = hasComposedMirroredSection ? new IfcBoundingBox(-extent, extent) : new IfcBoundingBox(centre - extent, centre + extent);
            }
            else if (child.Type.Equals("IFCROUNDEDRECTANGLEPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
                HasValidCompositePlacement(ctx.Step, child, 2, dimensions: 2, allowOmitted: optionalPosition) &&
                ParseProfile(ctx, id, out _) is IfcRoundedRectangleProfileDef rounded &&
                rounded.HasValidDimensions && rounded.HasValidPlacement)
            {
                var centre = rounded.Position;
                if (hasComposedMirroredSection)
                {
                    rounded.Position = IfcVector3.Zero;
                    componentTransform = transform.Append(IfcTransform.Translation(centre));
                }
                outer = rounded.GetBoundaryPoints(128);
                exactBounds = CenteredBounds(centre, rounded.XDim, rounded.YDim,
                    rounded.RoundingRadius, rounded.RotationRadians);
            }
            else if (child.Type.Equals("IFCRECTANGLEHOLLOWPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
                ParseProfile(ctx, id, out _) is IfcRectangleHollowProfileDef hollow &&
                hollow.HasValidDimensions && hollow.HasValidPlacement)
            {
                var centre = hollow.Position;
                if (hasComposedMirroredSection)
                {
                    hollow.Position = IfcVector3.Zero;
                    componentTransform = transform.Append(IfcTransform.Translation(centre));
                }
                outer = hollow.GetBoundaryPoints(128);
                cap = hollow.TriangulateCap(128);
                if (cap is null) return null; // Never replace a hollow section with a filled cap.
                exactBounds = CenteredBounds(centre, hollow.XDim, hollow.YDim,
                    hollow.EffectiveOuterRadius, hollow.RotationRadians);
            }
            else if (child.Type.Equals("IFCCSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
                ParseProfile(ctx, id, out _) is IfcCShapeProfileDef channel)
            {
                // Triangulate before placement: rotating a collinear edge can introduce
                // roundoff that turns it into a near-zero-area cap triangle.
                outer = channel.GetLocalBoundaryPoints(128);
                componentTransform = transform.Append(channel.GetPlacementTransform());
                // A rotated enclosing rectangle is conservative for the open channel,
                // including the concentric bend arcs between samples.
                exactBounds = CenteredBounds(channel.Position, channel.Width, channel.Depth, 0, channel.RotationRadians);
            }
            else if (child.Type.Equals("IFCZSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
                ParseProfile(ctx, id, out _) is IfcZShapeProfileDef zed)
            {
                outer = zed.GetUnplacedBoundaryPoints(128);
                var (sin, cos) = Math.SinCos(zed.RotationRadians);
                var sectionPlacement = new IfcTransform(new(cos, sin, 0), new(-sin, cos, 0),
                    IfcVector3.UnitZ, new(zed.Position.X, zed.Position.Y, 0));
                componentTransform = transform.Append(sectionPlacement);
                // Both fillets lie inside the rotated rectangle enclosing the sharp outline.
                double overallWidth = 2 * (zed.FlangeWidth - 0.5 * zed.WebThickness);
                if (!double.IsFinite(overallWidth))
                    return null;
                exactBounds = CenteredBounds(zed.Position, overallWidth, zed.Depth, 0, zed.RotationRadians);
            }
            else if (child.Type.Equals("IFCTSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
                ParseProfile(ctx, id, out _) is IfcTShapeProfileDef tee)
            {
                // Keep the cap triangulation in the unplaced section plane; rotated
                // collinear edges can otherwise become numerically non-collinear.
                outer = tee.GetUnplacedBoundaryPoints(128);
                var (sin, cos) = Math.SinCos(tee.RotationRadians);
                var sectionPlacement = new IfcTransform(new(cos, sin, 0), new(-sin, cos, 0),
                    IfcVector3.UnitZ, new(tee.Position.X, tee.Position.Y, 0));
                componentTransform = transform.Append(sectionPlacement);
                // The rotated enclosing rectangle contains both root arcs and the sharp corners,
                // including extrema between sampled points. Reject potentially overlapping children.
                exactBounds = CenteredBounds(tee.Position, tee.FlangeWidth, tee.Depth, 0, tee.RotationRadians);
            }
            else if (child.Type.Equals("IFCISHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
            {
                // The standalone reader approximates some invalid or unsupported modifiers.
                // A composite must instead retain every child or reject the complete sweep.
                if (child.Arguments.Count != (optionalPosition ? 10 : 8) ||
                    !HasValidCompositePlacement(ctx.Step, child, 2, dimensions: 2, allowOmitted: optionalPosition) ||
                    child.GetReal(3) is not double widthI || !double.IsFinite(widthI) || widthI <= 0 ||
                    child.GetReal(4) is not double depthI || !double.IsFinite(depthI) || depthI <= 0 ||
                    child.GetReal(5) is not double web || !double.IsFinite(web) || web <= 0 || web >= widthI ||
                    child.GetReal(6) is not double flange || !double.IsFinite(flange) || flange <= 0 || flange >= depthI * 0.5)
                    return null;
                double? radius = child.GetReal(7);
                double maxRadius = Math.Min((widthI - web) * 0.5, depthI * 0.5 - flange);
                // Dimension subtraction can round the exact tangent radius down by a few ULPs.
                double radiusRoundoff = 2e-15 * Math.Max(widthI, depthI);
                if (!child.IsNullParameter(7) && (radius is not double r || !double.IsFinite(r) ||
                    r < 0 || (!optionalPosition && r == 0) || r - maxRadius > radiusRoundoff))
                    return null;
                if (optionalPosition && ((!child.IsNullParameter(8) && child.GetReal(8) != 0) ||
                    (!child.IsNullParameter(9) && child.GetReal(9) != 0)))
                    return null;

                var profile = new IfcIShapeProfileDef(widthI, depthI, web, flange, radius);
                // Local triangulation avoids rotation-induced near-collinear triangles.
                outer = profile.GetCompositeBoundaryPoints(128);
                var sectionPlacement = ParseAxis2Placement(ctx.Step, child.GetRef(2));
                componentTransform = transform.Append(sectionPlacement);
                boundsOrigin = sectionPlacement.Origin;
                exactBounds = RoundedRectangleBounds(IfcVector3.Zero, widthI, depthI, 0,
                    Math.Atan2(sectionPlacement.X.Y, sectionPlacement.X.X));
            }
            else if (child.Type.Equals("IFCASYMMETRICISHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
            {
                // IFC2x3 inherits the lower flange thickness/radius when omitted; IFC4 has
                // no thickness default. Reuse the validated standalone schema interpretation.
                if (child.Arguments.Count != (optionalPosition ? 15 : 12) ||
                    (!optionalPosition && ((!child.IsNullParameter(7) && child.GetReal(7) is not > 0) ||
                                           (!child.IsNullParameter(10) && child.GetReal(10) is not > 0))) ||
                    ParseProfile(ctx, id, out _) is not IfcAsymmetricIShapeProfileDef section)
                    return null;

                // Reject radii exceeding the section rather than clamping a malformed child.
                // Permit only dimension-subtraction roundoff at exact tangency.
                double roundoff = 2e-15 * Math.Max(section.OverallWidth, section.OverallDepth);
                double rb = section.BottomFlangeFilletRadius ?? 0, rt = section.TopFlangeFilletRadius ?? 0;
                double clearance = section.OverallDepth - section.BottomFlangeThickness - section.TopFlangeThickness;
                if (rb - (section.BottomFlangeWidth - section.WebThickness) / 2 > roundoff ||
                    rt - (section.TopFlangeWidth - section.WebThickness) / 2 > roundoff ||
                    rb + rt - clearance > roundoff ||
                    (!optionalPosition && rb - (section.OverallDepth / 2 - section.BottomFlangeThickness) > roundoff))
                    return null;

                outer = section.GetCompositeBoundaryPoints();
                componentTransform = transform.Append(section.GetPlacementTransform());
                exactBounds = CenteredBounds(section.Position, section.OverallWidth,
                    section.OverallDepth, 0, section.RotationRadians);
            }
            else if (child.Type.Equals("IFCLSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
            {
                // A composite requires the complete section; do not inherit the standalone
                // approximation of unsupported edge radii, slopes or malformed dimensions.
                if (child.Arguments.Count != (optionalPosition ? 9 : 11) ||
                    !HasValidCompositePlacement(ctx.Step, child, 2, dimensions: 2, allowOmitted: optionalPosition) ||
                    child.GetReal(3) is not double angleDepth || !double.IsFinite(angleDepth) || angleDepth <= 0 ||
                    child.GetReal(5) is not double thickness || !double.IsFinite(thickness) || thickness <= 0)
                    return null;
                double angleWidth = child.IsNullParameter(4) ? angleDepth : child.GetReal(4) ?? double.NaN;
                if (!double.IsFinite(angleWidth) || angleWidth <= thickness || angleDepth <= thickness)
                    return null;

                double? radius = child.GetReal(6);
                double maxRadius = Math.Min(angleWidth, angleDepth) - thickness;
                double radiusRoundoff = 2e-15 * Math.Max(angleWidth, angleDepth);
                if (!child.IsNullParameter(6) && (radius is not double r || !double.IsFinite(r) ||
                    r < 0 || (!optionalPosition && r == 0) || r - maxRadius > radiusRoundoff))
                    return null;
                if ((!child.IsNullParameter(7) && (!optionalPosition || child.GetReal(7) != 0)) ||
                    (!child.IsNullParameter(8) && child.GetReal(8) != 0))
                    return null;
                // IFC2x3 centroid offsets are non-geometric metadata. Its measure type is positive.
                if (!optionalPosition &&
                    (!ValidCentroidOffset(9) || !ValidCentroidOffset(10)))
                    return null;

                bool ValidCentroidOffset(int i) => child.IsNullParameter(i) ||
                    (child.GetReal(i) is double offset && double.IsFinite(offset) && offset > 0);

                var angle = new IfcLShapeProfileDef(angleDepth, angleWidth, thickness, radius);
                // Triangulate in the corner-based local frame before rotation or translation.
                outer = angle.GetCompositeBoundaryPoints();
                var sectionPlacement = ParseAxis2Placement(ctx.Step, child.GetRef(2));
                var centreOffset = IfcLShapeProfileDef.CentreOffset(angleWidth, angleDepth);
                var centre = sectionPlacement.Origin;
                componentTransform = transform.Append(sectionPlacement);
                if (ctx.LegacyIfcIoLShapePositionIsCorner)
                    centre = sectionPlacement.Apply(centreOffset);
                else
                    componentTransform = componentTransform.Append(IfcTransform.Translation(-centreOffset));
                exactBounds = CenteredBounds(centre, angleWidth, angleDepth, 0,
                    Math.Atan2(sectionPlacement.X.Y, sectionPlacement.X.X));
            }
            else if (child.Type.Equals("IFCUSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
            {
                // The standalone U-section reader can approximate unsupported modifiers.
                // Composite import must reject the whole profile rather than alter a child.
                if (child.Arguments.Count != (optionalPosition ? 10 : 11) ||
                    !HasValidCompositePlacement(ctx.Step, child, 2, dimensions: 2, allowOmitted: optionalPosition) ||
                    child.GetReal(3) is not double depthU || !double.IsFinite(depthU) || depthU <= 0 ||
                    child.GetReal(4) is not double widthU || !double.IsFinite(widthU) || widthU <= 0 ||
                    child.GetReal(5) is not double web || !double.IsFinite(web) || web <= 0 || web >= widthU ||
                    child.GetReal(6) is not double flange || !double.IsFinite(flange) || flange <= 0 || flange >= depthU * 0.5)
                    return null;
                double? radius = child.GetReal(7);
                double maxRadius = Math.Min(widthU - web, depthU * 0.5 - flange);
                double radiusRoundoff = 2e-15 * Math.Max(widthU, depthU);
                if (!child.IsNullParameter(7) && (radius is not double r || !double.IsFinite(r) ||
                    r < 0 || (!optionalPosition && r == 0) || r - maxRadius > radiusRoundoff))
                    return null;
                if ((!child.IsNullParameter(8) && (!optionalPosition || child.GetReal(8) != 0)) ||
                    (!child.IsNullParameter(9) && child.GetReal(9) != 0))
                    return null;
                // The optional IFC2x3 centroid measure describes properties, not placement.
                if (!optionalPosition && !child.IsNullParameter(10) &&
                    (child.GetReal(10) is not double centroid || !double.IsFinite(centroid) || centroid <= 0))
                    return null;

                var uSection = new IfcUShapeProfileDef(depthU, widthU, web, flange, radius);
                outer = uSection.GetUnplacedCompositeBoundaryPoints();
                var sectionPlacement = ParseAxis2Placement(ctx.Step, child.GetRef(2));
                // The outline uses the back of the web as X=0; IFC places the bounding-box centre.
                componentTransform = transform.Append(sectionPlacement)
                    .Append(IfcTransform.Translation(new(-widthU * 0.5, 0, 0)));
                exactBounds = CenteredBounds(sectionPlacement.Origin, widthU, depthU, 0,
                    Math.Atan2(sectionPlacement.X.Y, sectionPlacement.X.X));
            }
            else if (IsMirroredLocalSectionDefinition(ctx.Step, child))
            {
                if (ReadMirroredLocalSection(ctx, child) is not { } section)
                    return null;
                // Cap the small local ring before placement. The same reflected frame
                // supplies the section bounds and the final extruded coordinates.
                outer = section.Outer;
                componentTransform = transform.Append(section.Frame);
                if (UsesComposedMirroredSectionFrame(ctx.Step, child))
                {
                    boundsOrigin = section.Frame.Origin;
                    exactBounds = IfcBoundingBox.FromPoints(section.Outer.Select(section.Frame.ApplyVector).ToArray());
                }
                else
                {
                    if (PlaceMirroredRing(section.Outer, section.Frame) is not { } placed)
                        return null;
                    exactBounds = section.RoundedBounds ?? IfcBoundingBox.FromPoints(placed);
                }
            }
            else if (IsDerivedOrMirroredProfileDefinition(child))
            {
                if (ReadDerivedChannel(ctx, child, composite: true) is not { } definition)
                    return null;

                // Triangulate the sharp channel in its local frame, then apply the parent's
                // placement followed by the derived profile operator (including reflection).
                var (derivedChannel, origin, x, y, sx, sy, _) = definition;
                outer = derivedChannel.GetUnplacedCompositeBoundaryPoints();
                var (sin, cos) = Math.SinCos(derivedChannel.RotationRadians);
                var parentFrame = new IfcTransform(new(cos, sin, 0), new(-sin, cos, 0),
                    IfcVector3.UnitZ, derivedChannel.Position);
                var op = new IfcTransform(x * sx, y * sy, IfcVector3.UnitZ, origin);
                var derivedFrame = op.Multiply(parentFrame);
                var transformed = outer.Select(derivedFrame.Apply).ToArray();
                // Include the standalone evaluation order in the conservative bounds.
                var standalone = derivedChannel.GetBoundaryPoints()
                    .Select(p => origin + x * (p.X * sx) + y * (p.Y * sy)).ToArray();
                if (transformed.Length != 8 || standalone.Length != 8 ||
                    transformed.Concat(standalone).Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)) ||
                    transformed.Distinct().Count() != 8 || standalone.Distinct().Count() != 8)
                    return null;
                exactBounds = IfcBoundingBox.FromPoints(transformed.Concat(standalone).ToArray());
                componentTransform = transform.Append(derivedFrame);
            }
            else if (child.Type.Equals("IFCTRAPEZIUMPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
                ParseProfile(ctx, id, out _) is IfcTrapeziumProfileDef trapezium)
            {
                // The profile parser validates the dimensions and placement and retains its rotation.
                if (hasComposedMirroredSection)
                {
                    boundsOrigin = trapezium.Position;
                    trapezium.Position = IfcVector3.Zero;
                    componentTransform = transform.Append(IfcTransform.Translation(boundsOrigin));
                }
                outer = trapezium.GetBoundaryPoints();
            }
            else
            {
                return null;
            }

            IfcBoundingBox CenteredBounds(IfcVector3 centre, double width, double height, double radius, double rotation)
            {
                if (!hasComposedMirroredSection) return RoundedRectangleBounds(centre, width, height, radius, rotation);
                boundsOrigin = centre;
                return RoundedRectangleBounds(IfcVector3.Zero, width, height, radius, rotation);
            }

            // A shared interface would need a geometric union, not two capped solids.
            // Disjoint XY bounding boxes are a conservative sufficient condition.
            var bounds = exactBounds ?? IfcBoundingBox.FromPoints(outer);
            foreach (var (other, origin) in sections)
            {
                // Compare the difference of the origins to the required clearance. Adding each
                // origin to its extents first can round a genuine gap down to contact.
                if (!(EndsBefore(other.Max.X, origin.X, bounds.Min.X, boundsOrigin.X) ||
                      EndsBefore(bounds.Max.X, boundsOrigin.X, other.Min.X, origin.X) ||
                      EndsBefore(other.Max.Y, origin.Y, bounds.Min.Y, boundsOrigin.Y) ||
                      EndsBefore(bounds.Max.Y, boundsOrigin.Y, other.Min.Y, origin.Y)))
                    return null;
            }
            sections.Add((bounds, boundsOrigin));
            cap ??= centerline
                ? CompositeCenterlineCap(outer)
                : IfcArbitraryProfileDefWithVoids.TriangulateCap(outer, []);
            if (cap is null)
                return null;

            int first = vertices.Count;
            ctx.CheckVertexBudget(first + 2L * cap.Vertices.Count);
            var frame = componentTransform.Frame;
            var component = IfcExtrudedAreaSolid.ExtrudeCap(cap, frame, depth, meshName,
                originError: componentTransform.OriginError);
            if (centerline || checkAllChildren)
            {
                // Thin sections may collapse at a distant placement, including in a mapped
                // instance. Do not keep other children when a section has lost its volume.
                placementPath.MarkInstanceDependent();
                if (!SweepSurvivesPlacement(component, hasComposedMirroredSection ? null : placementPath))
                {
                    ctx.ChargeVertices(first + component.Vertices.Count);
                    string kind = centerline ? "centerline strip" : "profile child";
                    placementPath.RejectPlacedOperand(extrusion.Id, $"composite {kind} extrusion");
                    return RejectGeometryItem(ctx, extrusion, $"the composite {kind} collapsed before or after placement");
                }
            }
            if (component.Vertices.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)))
                return null;
            vertices.AddRange(component.Vertices);
            var faces = component.Indices;
            bool mirror = frame.Determinant < 0;
            for (int i = 0; i < faces.Count; i += 3)
            {
                indices.Add(first + faces[i]);
                indices.Add(first + faces[i + (mirror ? 2 : 1)]);
                indices.Add(first + faces[i + (mirror ? 1 : 2)]);
            }
        }
        inWorldFrame = hasComposedMirroredSection;
        return IfcMesh.Create(0, meshName, vertices, indices);

        static bool EndsBefore(double max, double maxOrigin, double min, double minOrigin)
        {
            if (maxOrigin == minOrigin) return max < min;
            // When one bound is already absolute, subtract the nearby origin first.
            if (maxOrigin == 0) return max - minOrigin < min;
            if (minOrigin == 0) return max < min - maxOrigin;
            return max - min < minOrigin - maxOrigin;
        }

        static bool IsArea(StepEntity entity) => HasToken(entity, 0, ".AREA.");
    }

    private static IReadOnlyList<IfcVector3> CompositeCenterlineBoundary(IfcCenterLineProfileDef strip, IfcVector3 origin)
    {
        // Rebuild the strip near the origin, removing only redundant straight-segment samples
        // whose deviation is bounded by coordinate roundoff and negligible at the strip scale.
        // Offset sampling at translated collinear vertices otherwise creates near-zero cap faces.
        var points = strip.CurvePoints.Select(p => p - origin).ToList();
        double coordinateScale = strip.CurvePoints.Max(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)));
        double roundoff = (32 * 2.2204460492503131e-16) * coordinateScale;
        for (int i = 1; i + 1 < points.Count;)
        {
            var first = points[i] - points[i - 1];
            var second = points[i + 1] - points[i];
            var chord = points[i + 1] - points[i - 1];
            double a = double.Hypot(first.X, first.Y), b = double.Hypot(second.X, second.Y);
            double c = double.Hypot(chord.X, chord.Y);
            double tolerance = Math.Min(roundoff, 1e-9 * Math.Min(strip.Thickness, Math.Min(a, b)));
            if (a > 0 && b > 0 && c > 0 && double.IsFinite(a) && double.IsFinite(b) && double.IsFinite(c) &&
                IfcVector3.Dot(Unit(first, a), Unit(second, b)) > 0 &&
                Math.Abs(IfcVector3.Cross(Unit(first, a), Unit(chord, c)).Z) * a <= tolerance)
            {
                points.RemoveAt(i);
                if (i > 1) i--;
            }
            else
            {
                i++;
            }
        }
        return new IfcCenterLineProfileDef(points, strip.Thickness).GetBoundaryPoints();

        static IfcVector3 Unit(IfcVector3 vector, double length) => new(vector.X / length, vector.Y / length, 0);
    }

    private static IfcArbitraryProfileDefWithVoids.Cap? CompositeCenterlineCap(IReadOnlyList<IfcVector3> ring)
    {
        // Triangulate each strip segment as its own trapezoid instead of running the general
        // polygon cap triangulation. Joining nearly collinear path samples can produce a sliver
        // that loses its area when the strip origin is added back at placement.
        int count = ring.Count;
        if (count < 4 || (count & 1) != 0)
            return null;
        int pathPoints = count / 2;
        var vertices = new List<IfcVector3>(ring);
        var indices = new List<int>((count - 2) * 3);
        double area = 0;
        for (int i = 0; i + 1 < pathPoints; i++)
        {
            // Ring order runs along one strip side and back along the other, so segment i spans
            // ring[i], ring[i + 1], ring[2n - 2 - i], ring[2n - 1 - i].
            int a = i, b = i + 1, c = count - 2 - i, d = count - 1 - i;
            indices.AddRange([a, b, c, a, c, d]);
            area += 0.5 * (IfcVector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]).Z +
                IfcVector3.Cross(vertices[c] - vertices[a], vertices[d] - vertices[a]).Z);
        }
        var boundary = new List<(int From, int To)>(count);
        double perimeter = 0;
        for (int i = 0; i < count; i++)
        {
            int next = (i + 1) % count;
            boundary.Add((i, next));
            perimeter += (vertices[next] - vertices[i]).Length;
        }
        return area > 0 && double.IsFinite(area) && double.IsFinite(perimeter)
            ? new IfcArbitraryProfileDefWithVoids.Cap(vertices, indices, boundary, area, perimeter)
            : null;
    }

    private static IfcBoundingBox RoundedRectangleBounds(
        IfcVector3 position, double width, double height, double radius, double rotation)
    {
        // A rounded rectangle is the sum of its inset rectangle and a disk.
        // Its support in either coordinate direction is independent of sampling.
        double x = width * 0.5 - radius, y = height * 0.5 - radius;
        double cos = Math.Abs(Math.Cos(rotation)), sin = Math.Abs(Math.Sin(rotation));
        var extent = new IfcVector3(x * cos + y * sin + radius, x * sin + y * cos + radius, 0);
        return new IfcBoundingBox(position - extent, position + extent);
    }

    private static bool HasValidCompositePlacement(
        StepFile step, StepEntity entity, int index, int dimensions, bool allowOmitted)
    {
        var position = entity.GetToken(index);
        if (IsOmitted(position)) return allowOmitted;
        if (StepEntity.ParseRef(position) is not int placementId) return false;

        var placement = step.Find(placementId);
        string type = dimensions == 2 ? "IFCAXIS2PLACEMENT2D" : "IFCAXIS2PLACEMENT3D";
        if (placement is null || !placement.Type.Equals(type, StringComparison.OrdinalIgnoreCase) ||
            ReadProfileVector(step.Find(StepEntity.ParseRef(placement.GetToken(0))), "IFCCARTESIANPOINT", dimensions) is null)
            return false;

        return HasValidDirection(1) && (dimensions == 2 || HasValidDirection(2));

        bool HasValidDirection(int argument)
        {
            var token = placement.GetToken(argument);
            return IsOmitted(token) ||
                StepEntity.ParseRef(token) is int directionId && ReadCompositeDirection(step, directionId, dimensions) is not null;
        }

        static bool IsOmitted(ReadOnlySpan<char> token) => token.Length == 1 && token[0] == '$';
    }

    private static IfcVector3? ReadCompositeDirection(StepFile step, int? id, int dimensions) =>
        ReadProfileVector(step.Find(id), "IFCDIRECTION", dimensions) is { } direction
            ? NormalizeDirection(direction)
            : null;

    private static bool HasValidMirroredExtrusion(StepFile step, StepEntity item) =>
        item.Arguments.Count == 4 && item.GetTokenReal(3) is double depth && double.IsFinite(depth) && depth > 0 &&
        HasValidCompositePlacement(step, item, 1, dimensions: 3, allowOmitted: true) &&
        ReadCompositeDirection(step, item.GetRef(2), dimensions: 3) is { } direction && direction.Z != 0;

    // For a validated sweep placement, an explicit, nonparallel reference determines X even
    // when its projection is tiny. Use cross products instead of subtracting along Z.
    private static IfcTransform? ReadComposedMirroredSectionSweepPlacement(StepFile step, int? id)
    {
        if (step.Find(id) is not { } placement || placement.GetToken(2).SequenceEqual("$"))
            return ParseAxis2Placement(step, id);

        var axisId = StepEntity.ParseRef(placement.GetToken(1));
        var referenceId = StepEntity.ParseRef(placement.GetToken(2));
        var axis = ReadPlacementVector(1, "IFCDIRECTION") ?? IfcVector3.UnitZ;
        if (ReadPlacementVector(2, "IFCDIRECTION") is not { } reference ||
            ReadPlacementVector(0, "IFCCARTESIANPOINT") is not { } location)
            return null;
        var a = ScaleRatios(axis);
        var b = ScaleRatios(reference);
        var cross = new IfcVector3(DifferenceOfProducts(a.Y, b.Z, a.Z, b.Y),
            DifferenceOfProducts(a.Z, b.X, a.X, b.Z), DifferenceOfProducts(a.X, b.Y, a.Y, b.X));
        // Rounding the stored ratios can hide a small projection, or invent one for parallel ratios.
        // Near parallelism, use the exact decimal cross product of the STEP ratios instead.
        if (cross.Length < 1e-5 && ReadPlacementCross(step.Find(axisId), step.Find(referenceId)!) is { } precise)
            cross = precise;
        if (NormalizeDirection(cross) is not { } y) return null; // Explicitly parallel: invalid IFC placement.
        var z = a.Normalized();
        var x = IfcVector3.Cross(y, z).Normalized();
        return new IfcTransform(x, IfcVector3.Cross(z, x), z, location);

        IfcVector3? ReadPlacementVector(int index, string type) =>
            ReadProfileVector(step.Find(StepEntity.ParseRef(placement.GetToken(index))), type, dimensions: 3);

        static IfcVector3 ScaleRatios(IfcVector3 v)
        {
            // Power-of-two scaling avoids introducing a skew before testing parallelism.
            int exponent = Math.ILogB(Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z))));
            return new(Math.ScaleB(v.X, -exponent), Math.ScaleB(v.Y, -exponent), Math.ScaleB(v.Z, -exponent));
        }

        static double DifferenceOfProducts(double a, double b, double c, double d)
        {
            double cd = c * d;
            return Math.FusedMultiplyAdd(a, b, -cd) + Math.FusedMultiplyAdd(-c, d, cd);
        }
    }
}
