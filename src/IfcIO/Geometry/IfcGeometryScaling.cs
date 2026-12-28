namespace IfcIO.Geometry;

/// <summary>
/// Copies of parametric bodies with every length multiplied by a factor, for converting a body to another length unit.
/// Directions, angles and slopes are kept.
/// </summary>
internal static class IfcGeometryScaling
{
    internal const int ConvertedSweepSegments = 64;
    internal const int BaseProfileSegments = 16;
    internal const int BaseRevolutionSegments = 24;

    /// <summary>The extrusion with its lengths scaled, or null when its profile type cannot be scaled.</summary>
    internal static IfcExtrudedAreaSolid? Scale(IfcExtrudedAreaSolid solid, double factor) =>
        Scale(solid.Profile, factor) is { } profile
            ? new IfcExtrudedAreaSolid(profile, solid.Depth * factor, solid.Position * factor, solid.Direction)
            : null;

    // Scaling parameters and then adding the sweep offsets can round differently from
    // scaling the original vertices. In particular, a short sweep can lose both caps' separation.
    internal static bool PreservesExtrusionMesh(IfcExtrudedAreaSolid converted, IfcMesh expected, int segments = ConvertedSweepSegments) =>
        PreservesMesh(ReopenExtrusionMesh(converted, segments), expected);

    internal static bool PreservesTranslatedExtrusion(IfcExtrudedAreaSolid source, IfcExtrudedAreaSolid moved,
        IfcTransform translation, int segments, out IfcMesh expected)
    {
        var original = source.ToMesh(segments);
        expected = translation.ApplyTo(original);
        if (original.TriangleCount == 0) return true;
        var reopened = ReopenExtrusionMesh(moved, segments);
        if (!PreservesMesh(reopened, expected)) return false;

        for (int i = 0; i < original.Vertices.Count; i++)
        {
            var before = original.Vertices[i];
            var written = reopened.Vertices[i];
            var target = expected.Vertices[i];
            // A resolved translation must not disappear entirely, even below the edge-relative tolerance.
            if (Lost(before.X, written.X, target.X) || Lost(before.Y, written.Y, target.Y) || Lost(before.Z, written.Z, target.Z))
                return false;
        }
        return true;

        static bool Lost(double before, double written, double target) => written == before && target != before;
    }

    private static IfcMesh ReopenExtrusionMesh(IfcExtrudedAreaSolid solid, int segments) =>
        new IfcExtrudedAreaSolid(ReopenSectionAnchor(solid.Profile), solid.Depth, solid.Position, solid.Direction).ToMesh(segments);

    private static bool PreservesMesh(IfcMesh rebuilt, IfcMesh scaledMesh) =>
        rebuilt.Indices.Count > 0 && rebuilt.Vertices.Count == scaledMesh.Vertices.Count &&
        rebuilt.Indices.SequenceEqual(scaledMesh.Indices) &&
        // A common rounding error can move every vertex without changing any edge vector.
        IfcExtrudedAreaSolid.TranslationPreservesEdges(rebuilt.Vertices, scaledMesh.Indices,
            i => scaledMesh.Vertices[i], origin: IfcVector3.Zero);

    /// <summary>The scaled revolution, or null if its profile or geometry around the axis cannot be preserved.</summary>
    internal static IfcRevolvedAreaSolid? Scale(IfcRevolvedAreaSolid solid, double factor, IfcMesh? scaledMesh = null,
        int profileSegments = ConvertedSweepSegments, int radialSegments = ConvertedSweepSegments)
    {
        if (Scale(solid.Profile, factor) is not { } profile) return null;
        var converted = new IfcRevolvedAreaSolid(profile, solid.Angle, solid.Position * factor,
            new IfcAxis1Placement(solid.Axis.Location * factor, solid.Axis.Axis, solid.Axis.DirectionRatios));
        var reopened = ReopenRevolution(converted);
        if (!solid.PreservesRevolutionPlacement(converted, reopened, factor)) return null;
        if (scaledMesh is not null && !PreservesMesh(reopened.ToMesh(profileSegments, radialSegments), scaledMesh))
            return null;
        return converted;
    }

    internal static bool PreservesTranslatedRevolution(IfcRevolvedAreaSolid source, IfcRevolvedAreaSolid translated, IfcVector3 offset) =>
        source.PreservesRevolutionPlacement(translated, ReopenRevolution(translated), 1, offset);

    private static IfcRevolvedAreaSolid ReopenRevolution(IfcRevolvedAreaSolid solid) => new(
        ReopenSectionAnchor(solid.Profile), solid.Angle, solid.Position,
        new IfcAxis1Placement((solid.Axis.Location - solid.Position) + solid.Position, solid.Axis.Axis, solid.Axis.DirectionRatios));

    // These sections write bounding-box centres, not the anchors used to construct their vertices.
    private static IfcProfileDef ReopenSectionAnchor(IfcProfileDef profile)
    {
        if (profile is IfcLShapeProfileDef angle)
        {
            var offset = IfcLShapeProfileDef.CentreOffset(angle.Width, angle.Depth);
            return new IfcLShapeProfileDef(angle.Depth, angle.Width, angle.Thickness, angle.FilletRadius,
                (angle.Position + offset) - offset);
        }
        if (profile is IfcUShapeProfileDef channel)
        {
            var offset = IfcUShapeProfileDef.CentreOffset(channel.FlangeWidth, channel.RotationRadians);
            double rotation = IfcModel.ReopenProfileRotation(channel.RotationRadians);
            var centre = channel.Position + offset;
            return new IfcUShapeProfileDef(channel.Depth, channel.FlangeWidth, channel.WebThickness, channel.FlangeThickness,
                channel.FilletRadius, centre - IfcUShapeProfileDef.CentreOffset(channel.FlangeWidth, rotation))
                { RotationRadians = rotation };
        }
        return profile;
    }

    /// <summary>
    /// The Boolean tree with every operand scaled: extrusions and revolutions as above, meshes vertex by vertex, and
    /// half-spaces with their plane moved and its normal kept. Null when an extrusion or revolution in it cannot be scaled or its geometry cannot be preserved.
    /// </summary>
    internal static IfcBooleanResult? Scale(IfcBooleanResult result, double factor)
    {
        var copy = new IfcBooleanResult
        {
            Operator = result.Operator,
            SourceId = result.SourceId,
            SeparatedAfterPlacementRejection = result.SeparatedAfterPlacementRejection,
            LostOperandsOnImport = result.LostOperandsOnImport,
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
        if (result.FirstSolid is { } firstSolid && (copy.FirstSolid = ScalePreserved(firstSolid, factor)) is null) return null;
        if (result.SecondSolid is { } secondSolid && (copy.SecondSolid = ScalePreserved(secondSolid, factor)) is null) return null;
        if (result.FirstRevolved is { } firstRevolved && (copy.FirstRevolved = ScalePreserved(firstRevolved, factor)) is null) return null;
        if (result.SecondRevolved is { } secondRevolved && (copy.SecondRevolved = ScalePreserved(secondRevolved, factor)) is null) return null;
        if (result.FirstBoolean is { } firstBoolean && (copy.FirstBoolean = Scale(firstBoolean, factor)) is null) return null;
        if (result.SecondBoolean is { } secondBoolean && (copy.SecondBoolean = Scale(secondBoolean, factor)) is null) return null;
        return copy;
    }

    // A sweep operand is kept only when its scaled parameters rebuild its scaled mesh, as an element's sweep is
    private static IfcExtrudedAreaSolid? ScalePreserved(IfcExtrudedAreaSolid solid, double factor) =>
        Scale(solid, factor) is { } converted && PreservesExtrusionMesh(converted, Scale(solid.ToMesh(ConvertedSweepSegments), factor))
            ? converted : null;

    private static IfcRevolvedAreaSolid? ScalePreserved(IfcRevolvedAreaSolid solid, double factor) =>
        Scale(solid, factor, Scale(solid.ToMesh(ConvertedSweepSegments, ConvertedSweepSegments), factor));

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
