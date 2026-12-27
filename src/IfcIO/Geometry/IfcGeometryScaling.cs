namespace IfcIO.Geometry;

/// <summary>
/// Copies of parametric bodies with every length multiplied by a factor, for converting a body to another length unit.
/// Directions, angles and slopes are kept.
/// </summary>
internal static class IfcGeometryScaling
{
    /// <summary>The extrusion with its lengths scaled, or null when its profile type cannot be scaled.</summary>
    internal static IfcExtrudedAreaSolid? Scale(IfcExtrudedAreaSolid solid, double factor) =>
        Scale(solid.Profile, factor) is { } profile
            ? new IfcExtrudedAreaSolid(profile, solid.Depth * factor, solid.Position * factor, solid.Direction)
            : null;

    /// <summary>The scaled revolution, or null if the profile or its topology at the axis cannot be preserved.</summary>
    internal static IfcRevolvedAreaSolid? Scale(IfcRevolvedAreaSolid solid, double factor)
    {
        if (Scale(solid.Profile, factor) is not { } profile) return null;
        var converted = new IfcRevolvedAreaSolid(profile, solid.Angle, solid.Position * factor,
            new IfcAxis1Placement(solid.Axis.Location * factor, solid.Axis.Axis, solid.Axis.DirectionRatios));
        return solid.PreservesStationaryVertices(converted) ? converted : null;
    }

    /// <summary>
    /// The Boolean tree with every operand scaled: extrusions and revolutions as above, meshes vertex by vertex, and
    /// half-spaces with their plane moved and its normal kept. Null when an extrusion or revolution in it cannot be scaled.
    /// </summary>
    internal static IfcBooleanResult? Scale(IfcBooleanResult result, double factor)
    {
        var copy = new IfcBooleanResult
        {
            Operator = result.Operator,
            SourceId = result.SourceId,
            SeparatedAfterPlacementRejection = result.SeparatedAfterPlacementRejection,
            FirstBounds = Scale(result.FirstBounds, factor),
            SecondBounds = Scale(result.SecondBounds, factor),
            FirstMesh = Scale(result.FirstMesh, factor),
            SecondMesh = Scale(result.SecondMesh, factor),
            FirstEvaluationMesh = Scale(result.FirstEvaluationMesh, factor),
            SecondEvaluationMesh = Scale(result.SecondEvaluationMesh, factor),
            SecondHalfSpace = Scale(result.SecondHalfSpace, factor),
        };
        if (result.SecondBoundedHalfSpace is { } bounded)
        {
            var position = bounded.Position;
            copy.SecondBoundedHalfSpace = new IfcPolygonalBoundedHalfSpace(Scale(bounded.HalfSpace, factor)!,
                position with { Origin = position.Origin * factor }, bounded.Boundary.Select(p => p * factor).ToList());
        }
        if (result.FirstSolid is { } firstSolid && (copy.FirstSolid = Scale(firstSolid, factor)) is null) return null;
        if (result.SecondSolid is { } secondSolid && (copy.SecondSolid = Scale(secondSolid, factor)) is null) return null;
        if (result.FirstRevolved is { } firstRevolved && (copy.FirstRevolved = Scale(firstRevolved, factor)) is null) return null;
        if (result.SecondRevolved is { } secondRevolved && (copy.SecondRevolved = Scale(secondRevolved, factor)) is null) return null;
        if (result.FirstBoolean is { } firstBoolean && (copy.FirstBoolean = Scale(firstBoolean, factor)) is null) return null;
        if (result.SecondBoolean is { } secondBoolean && (copy.SecondBoolean = Scale(secondBoolean, factor)) is null) return null;
        return copy;
    }

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(mesh))]
    private static IfcMesh? Scale(IfcMesh? mesh, double factor) =>
        mesh is null ? null : IfcMesh.Create(mesh.Id, mesh.Name, mesh.Vertices.Select(v => v * factor).ToList(), new List<int>(mesh.Indices));

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(halfSpace))]
    private static IfcHalfSpaceSolid? Scale(IfcHalfSpaceSolid? halfSpace, double factor) => halfSpace is null ? null
        : new IfcHalfSpaceSolid(new IfcPlane { Location = halfSpace.BaseSurface.Location * factor, Normal = halfSpace.BaseSurface.Normal },
            halfSpace.AgreementFlag);

    private static IfcBoundingBox Scale(IfcBoundingBox box, double factor) =>
        box.IsEmpty ? box : new IfcBoundingBox(box.Min * factor, box.Max * factor);

    /// <summary>The profile with its lengths scaled, or null for a profile type that is not listed here.</summary>
    internal static IfcProfileDef? Scale(IfcProfileDef profile, double k)
    {
        IfcProfileDef? scaled = profile switch
        {
            IfcRectangleProfileDef p => new IfcRectangleProfileDef
            {
                XDim = p.XDim * k, YDim = p.YDim * k, Position = p.Position * k,
            },
            IfcRoundedRectangleProfileDef p => new IfcRoundedRectangleProfileDef
            {
                XDim = p.XDim * k, YDim = p.YDim * k, RoundingRadius = p.RoundingRadius * k,
                Position = p.Position * k, RotationRadians = p.RotationRadians,
            },
            IfcCircleProfileDef p => new IfcCircleProfileDef { Radius = p.Radius * k, Position = p.Position * k },
            IfcCircleHollowProfileDef p => new IfcCircleHollowProfileDef
            {
                Radius = p.Radius * k, WallThickness = p.WallThickness * k,
                Position = p.Position * k, RotationRadians = p.RotationRadians,
            },
            IfcEllipseProfileDef p => new IfcEllipseProfileDef
            {
                SemiAxis1 = p.SemiAxis1 * k, SemiAxis2 = p.SemiAxis2 * k,
                Position = p.Position * k, RotationRadians = p.RotationRadians,
            },
            IfcTrapeziumProfileDef p => new IfcTrapeziumProfileDef
            {
                BottomXDim = p.BottomXDim * k, TopXDim = p.TopXDim * k, YDim = p.YDim * k, TopXOffset = p.TopXOffset * k,
                Position = p.Position * k, RotationRadians = p.RotationRadians,
            },
            IfcArbitraryClosedProfileDef p => new IfcArbitraryClosedProfileDef(p.CurvePoints.Select(v => v * k)),
            IfcArbitraryProfileDefWithVoids p => new IfcArbitraryProfileDefWithVoids(
                p.OuterBoundary.Select(v => v * k), p.InnerBoundaries.Select(loop => loop.Select(v => v * k))),
            IfcCenterLineProfileDef p => new IfcCenterLineProfileDef(p.CurvePoints.Select(v => v * k).ToArray(), p.Thickness * k),
            IfcIShapeProfileDef p => new IfcIShapeProfileDef
            {
                OverallWidth = p.OverallWidth * k, OverallDepth = p.OverallDepth * k,
                WebThickness = p.WebThickness * k, FlangeThickness = p.FlangeThickness * k,
                FilletRadius = p.FilletRadius * k, Position = p.Position * k,
            },
            IfcAsymmetricIShapeProfileDef p => new IfcAsymmetricIShapeProfileDef
            {
                BottomFlangeWidth = p.BottomFlangeWidth * k, TopFlangeWidth = p.TopFlangeWidth * k,
                OverallDepth = p.OverallDepth * k, WebThickness = p.WebThickness * k,
                BottomFlangeThickness = p.BottomFlangeThickness * k, TopFlangeThickness = p.TopFlangeThickness * k,
                BottomFlangeFilletRadius = p.BottomFlangeFilletRadius * k, TopFlangeFilletRadius = p.TopFlangeFilletRadius * k,
                BottomFlangeEdgeRadius = p.BottomFlangeEdgeRadius * k, TopFlangeEdgeRadius = p.TopFlangeEdgeRadius * k,
                BottomFlangeSlope = p.BottomFlangeSlope, TopFlangeSlope = p.TopFlangeSlope,
                CentreOfGravityInY = p.CentreOfGravityInY * k,
                Position = p.Position * k, RotationRadians = p.RotationRadians,
            },
            IfcLShapeProfileDef p => new IfcLShapeProfileDef
            {
                Depth = p.Depth * k, Width = p.Width * k, Thickness = p.Thickness * k,
                FilletRadius = p.FilletRadius * k, Position = p.Position * k,
            },
            IfcUShapeProfileDef p => new IfcUShapeProfileDef
            {
                Depth = p.Depth * k, FlangeWidth = p.FlangeWidth * k, WebThickness = p.WebThickness * k,
                FlangeThickness = p.FlangeThickness * k, FilletRadius = p.FilletRadius * k,
                Position = p.Position * k, RotationRadians = p.RotationRadians,
            },
            IfcCShapeProfileDef p => new IfcCShapeProfileDef
            {
                Depth = p.Depth * k, Width = p.Width * k, WallThickness = p.WallThickness * k, Girth = p.Girth * k,
                InternalFilletRadius = p.InternalFilletRadius * k, CentreOfGravityInX = p.CentreOfGravityInX * k,
                Position = p.Position * k, RotationRadians = p.RotationRadians,
            },
            IfcZShapeProfileDef p => new IfcZShapeProfileDef
            {
                Depth = p.Depth * k, FlangeWidth = p.FlangeWidth * k, WebThickness = p.WebThickness * k,
                FlangeThickness = p.FlangeThickness * k, FilletRadius = p.FilletRadius * k,
                Position = p.Position * k, RotationRadians = p.RotationRadians,
            },
            IfcTShapeProfileDef p => new IfcTShapeProfileDef
            {
                Depth = p.Depth * k, FlangeWidth = p.FlangeWidth * k, WebThickness = p.WebThickness * k,
                FlangeThickness = p.FlangeThickness * k, FilletRadius = p.FilletRadius * k,
                CentreOfGravityInY = p.CentreOfGravityInY * k,
                Position = p.Position * k, RotationRadians = p.RotationRadians,
            },
            IfcRectangleHollowProfileDef p => new IfcRectangleHollowProfileDef
            {
                XDim = p.XDim * k, YDim = p.YDim * k, WallThickness = p.WallThickness * k,
                InnerFilletRadius = p.InnerFilletRadius * k, OuterFilletRadius = p.OuterFilletRadius * k,
                Position = p.Position * k, RotationRadians = p.RotationRadians,
            },
            _ => null,
        };
        if (scaled is not null)
        {
            scaled.ProfileName = profile.ProfileName;
            scaled.ProfileType = profile.ProfileType;
        }
        return scaled;
    }
}
