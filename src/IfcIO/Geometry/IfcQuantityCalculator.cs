using System.Globalization;
using IfcIO.Model;

namespace IfcIO.Geometry;

/// <summary>
/// Computational geometry engine for calculating buildingSMART Base Quantities (QTO)
/// directly from 3D polygon meshes and parametric solids.
/// </summary>
public static class IfcQuantityCalculator
{
    /// <summary>
    /// Computes the signed/absolute enclosed volume of a 3D polygon triangle mesh using the divergence theorem.
    /// </summary>
    public static double ComputeMeshVolume(IfcMesh mesh)
    {
        if (mesh is null || mesh.Vertices.Count < 3 || mesh.Indices.Count < 3) return 0.0;

        double totalVolume = 0.0;
        var verts = mesh.Vertices;
        var inds = mesh.Indices;

        for (int i = 0; i + 2 < inds.Count; i += 3)
        {
            int i0 = inds[i];
            int i1 = inds[i + 1];
            int i2 = inds[i + 2];

            if (i0 < 0 || i0 >= verts.Count ||
                i1 < 0 || i1 >= verts.Count ||
                i2 < 0 || i2 >= verts.Count)
                continue;

            var v0 = verts[i0];
            var v1 = verts[i1];
            var v2 = verts[i2];

            // Signed volume of tetrahedron from origin: 1/6 * (v0 . (v1 x v2))
            var cross = IfcVector3.Cross(v1, v2);
            totalVolume += IfcVector3.Dot(v0, cross);
        }

        return Math.Abs(totalVolume) / 6.0;
    }

    /// <summary>
    /// Computes the total surface area of all polygon faces in a 3D mesh.
    /// </summary>
    public static double ComputeMeshSurfaceArea(IfcMesh mesh)
    {
        if (mesh is null || mesh.Vertices.Count < 3 || mesh.Indices.Count < 3) return 0.0;

        double totalArea = 0.0;
        var verts = mesh.Vertices;
        var inds = mesh.Indices;

        for (int i = 0; i + 2 < inds.Count; i += 3)
        {
            int i0 = inds[i];
            int i1 = inds[i + 1];
            int i2 = inds[i + 2];

            if (i0 < 0 || i0 >= verts.Count ||
                i1 < 0 || i1 >= verts.Count ||
                i2 < 0 || i2 >= verts.Count)
                continue;

            var v0 = verts[i0];
            var v1 = verts[i1];
            var v2 = verts[i2];

            var cross = IfcVector3.Cross(v1 - v0, v2 - v0);
            totalArea += cross.Length * 0.5;
        }

        return totalArea;
    }

    /// <summary>
    /// Computes the 2D cross-sectional area of a profile definition.
    /// </summary>
    public static double ComputeProfileArea(IfcProfileDef profile)
    {
        if (profile is null) return 0.0;

        if (profile is IfcCircleHollowProfileDef tube)
            return tube.IsValid ? tube.Area : 0.0;

        if (profile is IfcCenterLineProfileDef strip)
            return strip.IsValid ? strip.Area : 0.0;

        if (profile is IfcArbitraryProfileDefWithVoids voided)
            return voided.TriangulatedCap?.Area ?? 0.0;

        if (profile is IfcRectangleHollowProfileDef hollow)
            return hollow.HasValidDimensions
                ? hollow.Area
                : 0.0;

        if (profile is IfcRectangleProfileDef rect)
        {
            return Math.Abs(rect.XDim * rect.YDim);
        }

        if (profile is IfcRoundedRectangleProfileDef rounded)
        {
            return rounded.HasValidDimensions
                ? rounded.XDim * rounded.YDim - (4.0 - Math.PI) * rounded.RoundingRadius * rounded.RoundingRadius
                : 0.0;
        }

        if (profile is IfcIShapeProfileDef { EffectiveFilletRadius: > 0 and var filletRadius } iShape)
            return 2 * iShape.OverallWidth * iShape.FlangeThickness +
                iShape.WebThickness * (iShape.OverallDepth - 2 * iShape.FlangeThickness) +
                (4 - Math.PI) * filletRadius * filletRadius;

        if (profile is IfcUShapeProfileDef { EffectiveFilletRadius: > 0 and var channelRadius, HasValidPlacement: true } channelSection)
            return 2 * channelSection.FlangeWidth * channelSection.FlangeThickness +
                channelSection.WebThickness * (channelSection.Depth - 2 * channelSection.FlangeThickness) +
                (2 - Math.PI / 2) * channelRadius * channelRadius;

        if (profile is IfcLShapeProfileDef { EffectiveFilletRadius: > 0 and var rootRadius } angle)
            return angle.Thickness * (angle.Width + angle.Depth - angle.Thickness) +
                (1 - Math.PI / 4) * rootRadius * rootRadius;

        if (profile is IfcAsymmetricIShapeProfileDef asymmetric)
            return asymmetric.HasValidDimensions && asymmetric.HasValidFillets && asymmetric.HasSharpEdges
                ? asymmetric.BottomFlangeWidth * asymmetric.BottomFlangeThickness +
                    asymmetric.TopFlangeWidth * asymmetric.TopFlangeThickness +
                    asymmetric.WebThickness * (asymmetric.OverallDepth - asymmetric.BottomFlangeThickness - asymmetric.TopFlangeThickness) +
                    (2 - Math.PI / 2) * (asymmetric.EffectiveBottomRadius * asymmetric.EffectiveBottomRadius +
                        asymmetric.EffectiveTopRadius * asymmetric.EffectiveTopRadius)
                : 0.0;

        if (profile is IfcTShapeProfileDef tee)
            return tee.HasValidDimensions && tee.HasValidFillet
                ? tee.FlangeWidth * tee.FlangeThickness + tee.WebThickness * (tee.Depth - tee.FlangeThickness) +
                    (2 - Math.PI / 2) * tee.EffectiveFilletRadius * tee.EffectiveFilletRadius
                : 0.0;

        if (profile is IfcCircleProfileDef circle)
        {
            return Math.PI * circle.Radius * circle.Radius;
        }

        if (profile is IfcEllipseProfileDef ellipse)
        {
            return Math.PI * Math.Abs(ellipse.SemiAxis1 * ellipse.SemiAxis2);
        }

        if (profile is IfcTrapeziumProfileDef trapezium)
        {
            return (trapezium.BottomXDim + trapezium.TopXDim) / 2 * trapezium.YDim;
        }

        if (profile is IfcZShapeProfileDef zed)
            return zed.Area;

        if (profile is IfcCShapeProfileDef channel)
            return channel.Area;

        var pts = profile.GetBoundaryPoints(32);
        if (pts.Count < 3) return 0.0;

        // Shift to the first vertex before multiplying. Large absolute coordinates can
        // otherwise round away the area in the difference of two nearly equal products.
        var origin = pts[0];
        var previous = pts[1] - origin;
        double area = 0.0;
        for (int i = 2; i < pts.Count; i++)
        {
            var current = pts[i] - origin;
            area += previous.X * current.Y - current.X * previous.Y;
            previous = current;
        }

        return Math.Abs(area) * 0.5;
    }

    /// <summary>
    /// Computes the 2D perimeter of a profile definition.
    /// </summary>
    public static double ComputeProfilePerimeter(IfcProfileDef profile)
    {
        if (profile is null) return 0.0;

        if (profile is IfcCircleHollowProfileDef tube)
            return tube.IsValid ? tube.Perimeter : 0.0;

        if (profile is IfcArbitraryProfileDefWithVoids voided)
            return voided.TriangulatedCap?.Perimeter ?? 0.0;

        if (profile is IfcRectangleHollowProfileDef hollow)
            return hollow.HasValidDimensions ? hollow.Perimeter : 0.0;

        if (profile is IfcRectangleProfileDef rect)
        {
            return 2.0 * (Math.Abs(rect.XDim) + Math.Abs(rect.YDim));
        }

        if (profile is IfcRoundedRectangleProfileDef rounded)
        {
            return rounded.HasValidDimensions
                ? 2.0 * (rounded.XDim - 2.0 * rounded.RoundingRadius + rounded.YDim - 2.0 * rounded.RoundingRadius) + 2.0 * Math.PI * rounded.RoundingRadius
                : 0.0;
        }

        if (profile is IfcIShapeProfileDef { EffectiveFilletRadius: > 0 and var filletRadius } iShape)
            return 2 * (iShape.OverallDepth + 2 * iShape.OverallWidth - iShape.WebThickness) -
                (8 - 2 * Math.PI) * filletRadius;

        if (profile is IfcUShapeProfileDef { EffectiveFilletRadius: > 0 and var channelRadius, HasValidPlacement: true } channelSection)
            return 2 * (channelSection.Depth + 2 * channelSection.FlangeWidth - channelSection.WebThickness) -
                (4 - Math.PI) * channelRadius;

        if (profile is IfcLShapeProfileDef { EffectiveFilletRadius: > 0 and var rootRadius } angle)
            return 2 * (angle.Width + angle.Depth) - (2 - Math.PI / 2) * rootRadius;

        if (profile is IfcAsymmetricIShapeProfileDef asymmetric)
            return asymmetric.HasValidDimensions && asymmetric.HasValidFillets && asymmetric.HasSharpEdges
                ? 2 * (asymmetric.OverallDepth + asymmetric.BottomFlangeWidth + asymmetric.TopFlangeWidth - asymmetric.WebThickness) -
                    (4 - Math.PI) * (asymmetric.EffectiveBottomRadius + asymmetric.EffectiveTopRadius)
                : 0.0;

        if (profile is IfcTShapeProfileDef tee)
            return tee.HasValidDimensions && tee.HasValidFillet
                ? 2.0 * (tee.Depth + tee.FlangeWidth) - (4 - Math.PI) * tee.EffectiveFilletRadius
                : 0.0;

        if (profile is IfcCircleProfileDef circle)
        {
            return 2.0 * Math.PI * Math.Abs(circle.Radius);
        }

        if (profile is IfcEllipseProfileDef { HasValidSemiAxes: true } ellipse)
            return ComputeEllipsePerimeter(ellipse.SemiAxis1, ellipse.SemiAxis2);

        if (profile is IfcTrapeziumProfileDef trapezium)
        {
            double rightOffset = trapezium.TopXOffset + trapezium.TopXDim - trapezium.BottomXDim;
            return trapezium.BottomXDim + trapezium.TopXDim
                + new IfcVector3(trapezium.TopXOffset, trapezium.YDim, 0).Length
                + new IfcVector3(rightOffset, trapezium.YDim, 0).Length;
        }

        if (profile is IfcZShapeProfileDef zed)
            return zed.Perimeter;

        if (profile is IfcCShapeProfileDef channel)
            return channel.Perimeter;

        var pts = profile.GetBoundaryPoints(32);
        if (pts.Count < 2) return 0.0;

        double perimeter = 0.0;
        for (int i = 0; i < pts.Count; i++)
        {
            var p1 = pts[i];
            var p2 = pts[(i + 1) % pts.Count];
            perimeter += (p2 - p1).Length;
        }

        return perimeter;
    }

    private static double ComputeEllipsePerimeter(double semiAxis1, double semiAxis2)
    {
        // Integrate the speed of the parametric ellipse over one quadrant. Normalizing by
        // the major radius avoids both large products and loss of small absolute dimensions.
        // The perimeter does not depend on the profile's rotation, translation or mesh resolution.
        double major = Math.Max(semiAxis1, semiAxis2);
        double ratio = Math.Min(semiAxis1, semiAxis2) / major;
        if (ratio == 1)
            return 2 * Math.PI * major;

        const double end = Math.PI / 2;
        double middle = Speed(end / 2);
        double whole = Simpson(0, end, ratio, middle, 1);
        return major * (4 * Integrate(0, end, ratio, middle, 1, whole, 1e-12, 20));

        double Speed(double angle)
        {
            double sin = Math.Sin(angle), minorCos = ratio * Math.Cos(angle);
            return Math.Sqrt(sin * sin + minorCos * minorCos);
        }

        static double Simpson(double left, double right, double fLeft, double fMiddle, double fRight) =>
            (right - left) / 6 * (fLeft + 4 * fMiddle + fRight);

        // Bounded adaptive Simpson quadrature, with an error budget in normalized units.
        double Integrate(double left, double right, double fLeft, double fMiddle, double fRight,
            double estimate, double tolerance, int depth)
        {
            double mid = (left + right) / 2;
            double fLeftMid = Speed((left + mid) / 2);
            double fRightMid = Speed((mid + right) / 2);
            double leftEstimate = Simpson(left, mid, fLeft, fLeftMid, fMiddle);
            double rightEstimate = Simpson(mid, right, fMiddle, fRightMid, fRight);
            double delta = leftEstimate + rightEstimate - estimate;
            if (depth == 0 || Math.Abs(delta) <= 15 * tolerance)
                return leftEstimate + rightEstimate + delta / 15;

            return Integrate(left, mid, fLeft, fLeftMid, fMiddle, leftEstimate, tolerance / 2, depth - 1) +
                Integrate(mid, right, fMiddle, fRightMid, fRight, rightEstimate, tolerance / 2, depth - 1);
        }
    }

    /// <summary>
    /// Automatically calculates buildingSMART Base Quantities for an IFC element based on its 3D geometry.
    /// </summary>
    public static IfcQuantitySet CalculateBaseQuantities(IfcElement element)
    {
        ArgumentNullException.ThrowIfNull(element);

        double grossVolume = 0.0;
        double totalSurfaceArea = 0.0;
        double length = 0.0;
        double width = 0.0;
        double height = 0.0;
        double footprintArea = 0.0;
        double perimeter = 0.0;

        if (element.Solid is not null)
        {
            var solid = element.Solid;
            double profArea = ComputeProfileArea(solid.Profile);
            perimeter = ComputeProfilePerimeter(solid.Profile);
            height = solid.Depth;
            grossVolume = profArea * solid.Depth;
            footprintArea = profArea;
            double sideArea = perimeter * solid.Depth;
            totalSurfaceArea = (2.0 * profArea) + sideArea;

            if (solid.Profile is IfcRectangleHollowProfileDef hollow)
            {
                length = Math.Max(hollow.XDim, hollow.YDim);
                width = Math.Min(hollow.XDim, hollow.YDim);
            }
            else if (solid.Profile is IfcRectangleProfileDef rect)
            {
                length = Math.Max(rect.XDim, rect.YDim);
                width = Math.Min(rect.XDim, rect.YDim);
            }
            else if (solid.Profile is IfcRoundedRectangleProfileDef rounded)
            {
                length = Math.Max(rounded.XDim, rounded.YDim);
                width = Math.Min(rounded.XDim, rounded.YDim);
            }
            else if (solid.Profile is IfcCircleHollowProfileDef tube)
            {
                length = 2.0 * tube.Radius;
                width = length;
            }
            else if (solid.Profile is IfcCircleProfileDef circle)
            {
                length = circle.Radius * 2.0;
                width = circle.Radius * 2.0;
            }
            else if (solid.Profile is IfcEllipseProfileDef ellipse)
            {
                length = 2.0 * Math.Max(ellipse.SemiAxis1, ellipse.SemiAxis2);
                width = 2.0 * Math.Min(ellipse.SemiAxis1, ellipse.SemiAxis2);
            }
            else if (solid.Profile is IfcTrapeziumProfileDef trapezium)
            {
                double xExtent = Math.Max(trapezium.BottomXDim, trapezium.TopXOffset + trapezium.TopXDim)
                    - Math.Min(0, trapezium.TopXOffset);
                length = Math.Max(xExtent, trapezium.YDim);
                width = Math.Min(xExtent, trapezium.YDim);
            }
            else if (solid.Profile is IfcAsymmetricIShapeProfileDef asymmetric && asymmetric.HasValidDimensions)
            {
                length = Math.Max(asymmetric.OverallWidth, asymmetric.OverallDepth);
                width = Math.Min(asymmetric.OverallWidth, asymmetric.OverallDepth);
            }
            else if (solid.Profile is IfcZShapeProfileDef zed && zed.HasValidDimensions)
            {
                double xExtent = zed.FlangeWidth + (zed.FlangeWidth - zed.WebThickness);
                length = Math.Max(xExtent, zed.Depth);
                width = Math.Min(xExtent, zed.Depth);
            }
            else
            {
                length = Math.Sqrt(profArea);
                width = length;
            }
        }
        else if (element.RevolvedSolid is not null)
        {
            var mesh = element.RevolvedSolid.ToMesh();
            grossVolume = ComputeMeshVolume(mesh);
            totalSurfaceArea = ComputeMeshSurfaceArea(mesh);
            var aabb = mesh.BoundingBox;
            length = aabb.Max.X - aabb.Min.X;
            width = aabb.Max.Y - aabb.Min.Y;
            height = aabb.Max.Z - aabb.Min.Z;
            footprintArea = length * width;
            perimeter = 2.0 * (length + width);
        }
        else if (element.Mesh is not null)
        {
            var mesh = element.Mesh;
            grossVolume = ComputeMeshVolume(mesh);
            totalSurfaceArea = ComputeMeshSurfaceArea(mesh);
            var aabb = mesh.BoundingBox;
            length = aabb.Max.X - aabb.Min.X;
            width = aabb.Max.Y - aabb.Min.Y;
            height = aabb.Max.Z - aabb.Min.Z;
            footprintArea = length * width;
            perimeter = 2.0 * (length + width);
        }

        // Calculate opening deductions
        double openingsVolume = 0.0;
        double openingsSideArea = 0.0;
        foreach (var op in element.Openings)
        {
            if (op.Solid is not null)
            {
                double opProfArea = ComputeProfileArea(op.Solid.Profile);
                double opPerim = ComputeProfilePerimeter(op.Solid.Profile);
                openingsVolume += opProfArea * op.Solid.Depth;
                openingsSideArea += opPerim * op.Solid.Depth;
            }
            else if (op.Mesh is not null)
            {
                openingsVolume += ComputeMeshVolume(op.Mesh);
                openingsSideArea += ComputeMeshSurfaceArea(op.Mesh) * 0.5;
            }
        }

        double netVolume = Math.Max(0.0, grossVolume - openingsVolume);
        double netSideArea = Math.Max(0.0, totalSurfaceArea - (2.0 * footprintArea) - openingsSideArea);
        double grossSideArea = Math.Max(0.0, totalSurfaceArea - (2.0 * footprintArea));

        string typeUpper = element.IfcType.ToUpperInvariant();

        if (typeUpper.Contains("WALL", StringComparison.Ordinal))
        {
            return StandardQtoSets.WallBaseQuantities(
                length: Math.Round(length, 4),
                width: Math.Round(width, 4),
                height: Math.Round(height, 4),
                grossFootprintArea: Math.Round(footprintArea, 4),
                netFootprintArea: Math.Round(footprintArea, 4),
                grossSideArea: Math.Round(grossSideArea, 4),
                netSideArea: Math.Round(netSideArea, 4),
                grossVolume: Math.Round(grossVolume, 4),
                netVolume: Math.Round(netVolume, 4));
        }

        if (typeUpper.Contains("SLAB", StringComparison.Ordinal))
        {
            return StandardQtoSets.SlabBaseQuantities(
                width: Math.Round(width, 4),
                length: Math.Round(length, 4),
                depth: Math.Round(height, 4),
                perimeter: Math.Round(perimeter, 4),
                grossArea: Math.Round(footprintArea, 4),
                netArea: Math.Round(footprintArea, 4),
                grossVolume: Math.Round(grossVolume, 4),
                netVolume: Math.Round(netVolume, 4));
        }

        if (typeUpper.Contains("COLUMN", StringComparison.Ordinal))
        {
            return StandardQtoSets.ColumnBaseQuantities(
                length: Math.Round(height, 4),
                crossSectionArea: Math.Round(footprintArea, 4),
                outerSurfaceArea: Math.Round(grossSideArea, 4),
                totalSurfaceArea: Math.Round(totalSurfaceArea, 4),
                grossVolume: Math.Round(grossVolume, 4),
                netVolume: Math.Round(netVolume, 4));
        }

        if (typeUpper.Contains("BEAM", StringComparison.Ordinal))
        {
            return StandardQtoSets.BeamBaseQuantities(
                length: Math.Round(length, 4),
                crossSectionArea: Math.Round(width * height, 4),
                outerSurfaceArea: Math.Round(totalSurfaceArea, 4),
                grossVolume: Math.Round(grossVolume, 4),
                netVolume: Math.Round(netVolume, 4));
        }

        if (typeUpper.Contains("WINDOW", StringComparison.Ordinal))
        {
            return StandardQtoSets.WindowBaseQuantities(
                height: Math.Round(height, 4),
                width: Math.Round(width, 4),
                area: Math.Round(footprintArea > 0 ? footprintArea : length * height, 4),
                perimeter: Math.Round(perimeter, 4));
        }

        if (typeUpper.Contains("DOOR", StringComparison.Ordinal))
        {
            return StandardQtoSets.DoorBaseQuantities(
                height: Math.Round(height, 4),
                width: Math.Round(width, 4),
                area: Math.Round(footprintArea > 0 ? footprintArea : length * height, 4),
                perimeter: Math.Round(perimeter, 4));
        }

        // Generic fallback Qto set
        var genericQto = new IfcQuantitySet("Qto_BaseQuantities");
        genericQto.AddVolume("GrossVolume", Math.Round(grossVolume, 4));
        genericQto.AddVolume("NetVolume", Math.Round(netVolume, 4));
        genericQto.AddArea("TotalSurfaceArea", Math.Round(totalSurfaceArea, 4));
        genericQto.AddLength("Height", Math.Round(height, 4));
        genericQto.AddLength("Length", Math.Round(length, 4));
        genericQto.AddLength("Width", Math.Round(width, 4));
        return genericQto;
    }
}
