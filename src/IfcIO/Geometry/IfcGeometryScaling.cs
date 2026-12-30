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
        // The expected mesh is rounded at the new position too, so it cannot show what that rounding flattened.
        if (!PreservesMesh(reopened, expected) || !PreservesMovedShape(original, reopened)) return false;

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

    /// <summary>The extruded Boolean operand with its lengths scaled, or null when its shape cannot be preserved.</summary>
    internal static IfcExtrudedAreaSolid? ScaleOperand(IfcExtrudedAreaSolid solid, double factor)
    {
        if (Scale(solid, factor) is not { } converted) return null;
        var rebuilt = ReopenExtrusionMesh(converted, BaseProfileSegments);
        var source = solid.ToMesh();
        var expected = IfcTransform.Scale(factor).ApplyTo(source);
        if (rebuilt.Vertices.Count != expected.Vertices.Count ||
            IfcModel.CheckScaledShells(source, rebuilt) != IfcModel.BooleanSeparation.Preserved) return null;
        for (int i = 0; i < expected.Indices.Count; i++)
        {
            // The caps may be triangulated differently. Far from the origin the vertices round to the spacing of their
            // coordinates in either unit, so a short edge must not set the tolerance.
            var a = expected.Vertices[expected.Indices[i]];
            var b = expected.Vertices[expected.Indices[i % 3 == 2 ? i - 2 : i + 1]];
            double coordinate = Math.Max(Largest(a), Largest(b));
            double tolerance = Math.Max(Largest(b - a) * 1e-6, Spacing(coordinate) * 8);
            if (!(Largest(rebuilt.Vertices[expected.Indices[i]] - a) <= tolerance)) return null;
        }
        return converted;
    }

    /// <summary>The extrusion mirrored in the origin, or null when its profile cannot be turned.</summary>
    /// <remarks>Mirroring turns the profile half way round and swaps the two caps.</remarks>
    internal static IfcExtrudedAreaSolid? Mirror(IfcExtrudedAreaSolid solid) => Mirror(solid.Profile) is { } profile
        ? new IfcExtrudedAreaSolid(profile, solid.Depth, -(solid.Position + solid.GetProfileFrame().Z * solid.Depth), solid.Direction)
        : null;

    /// <summary>The revolution mirrored in the origin, or null when its profile cannot be turned.</summary>
    internal static IfcRevolvedAreaSolid? Mirror(IfcRevolvedAreaSolid solid) => Mirror(solid.Profile) is { } profile
        ? new IfcRevolvedAreaSolid(profile, solid.Angle, -solid.Position,
            new IfcAxis1Placement(-solid.Axis.Location, solid.Axis.Axis, solid.Axis.DirectionRatios))
        : null;

    private static IfcProfileDef? Mirror(IfcProfileDef profile)
    {
        var turned = Scale(profile, 1);
        switch (turned)
        {
            // Half a turn does not change these about their centres.
            case IfcRectangleProfileDef p:
                p.Position = -p.Position;
                if (p.ProfileXAxis is { } axis) p.ProfileXAxis = -axis;
                break;
            case IfcRoundedRectangleProfileDef p: p.Position = -p.Position; break;
            case IfcRectangleHollowProfileDef p: p.Position = -p.Position; break;
            case IfcCircleProfileDef p: p.Position = -p.Position; break;
            case IfcCircleHollowProfileDef p: p.Position = -p.Position; break;
            case IfcEllipseProfileDef p: p.Position = -p.Position; break;
            case IfcIShapeProfileDef p: p.Position = -p.Position; break;
            case IfcZShapeProfileDef p: p.Position = -p.Position; break;
            case IfcTrapeziumProfileDef p: (p.Position, p.RotationRadians) = (-p.Position, p.RotationRadians + Math.PI); break;
            case IfcAsymmetricIShapeProfileDef p: (p.Position, p.RotationRadians) = (-p.Position, p.RotationRadians + Math.PI); break;
            case IfcUShapeProfileDef p: (p.Position, p.RotationRadians) = (-p.Position, p.RotationRadians + Math.PI); break;
            case IfcCShapeProfileDef p: (p.Position, p.RotationRadians) = (-p.Position, p.RotationRadians + Math.PI); break;
            case IfcTShapeProfileDef p: (p.Position, p.RotationRadians) = (-p.Position, p.RotationRadians + Math.PI); break;
            case IfcArbitraryClosedProfileDef or IfcArbitraryProfileDefWithVoids: return Scale(profile, -1);
            case IfcCenterLineProfileDef p:
                return new IfcCenterLineProfileDef(p.CurvePoints.Select(v => -v).ToArray(), p.Thickness, p.ProfileName);
            default: return null;
        }
        return turned;
    }

    internal static IfcMesh ReopenExtrusionMesh(IfcExtrudedAreaSolid solid, int segments) =>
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

    internal static bool PreservesTranslatedRevolution(IfcRevolvedAreaSolid source, IfcRevolvedAreaSolid translated,
        IfcVector3 offset, bool refineSweep = false)
    {
        var reopened = ReopenRevolution(translated);
        if (!source.PreservesRevolutionPlacement(translated, reopened, 1, offset)) return false;
        var translation = IfcTransform.Translation(offset);
        // Standalone sweeps normally reopen at higher resolution, but can also use the base
        // resolution when the geometry budget is tight. Both sets of rings must survive.
        return PreservesRings(BaseProfileSegments, BaseRevolutionSegments) &&
            (!refineSweep || PreservesRings(ConvertedSweepSegments, ConvertedSweepSegments));

        bool PreservesRings(int profileSegments, int radialSegments)
        {
            var original = source.ToMesh(profileSegments, radialSegments);
            var expected = translation.ApplyTo(original);
            var actual = reopened.ToMesh(profileSegments, radialSegments);
            return PreservesMesh(actual, expected) && PreservesTranslatedSolidMesh(original, actual, offset);
        }
    }

    internal static bool PreservesTranslatedSolidMesh(IfcMesh original, IfcMesh translated, IfcVector3 offset)
    {
        var faces = FacesWithArea(original);
        return IfcModel.IsNondegenerateSolidMesh(IfcMesh.Create(0, translated.Name, translated.Vertices, faces)) &&
            IfcExtrudedAreaSolid.TranslationPreservesEdges(translated.Vertices, faces, i => original.Vertices[i], origin: offset);
    }

    // For a sweep, whose reopened vertices round the position and the profile separately: false where a face was
    // flattened, or an edge changed by more than the rounding of its coordinates explains. That excuse ends at a
    // thousandth of the edge; an edge negligible on its face may also move by a hundred-millionth of the face.
    internal static bool PreservesMovedShape(IfcMesh original, IfcMesh moved)
    {
        var faces = FacesWithArea(original);
        for (int i = 0; i < faces.Count; i += 3)
        {
            int p = faces[i], q = faces[i + 1], r = faces[i + 2];
            double longest = Math.Max(Length(p, q), Math.Max(Length(q, r), Length(r, p)));
            if (IfcVector3.Cross(moved.Vertices[q] - moved.Vertices[p], moved.Vertices[r] - moved.Vertices[p]) == IfcVector3.Zero ||
                !Kept(p, q, longest) || !Kept(q, r, longest) || !Kept(r, p, longest))
                return false;
        }
        return true;

        double Length(int from, int to) => Largest(original.Vertices[to] - original.Vertices[from]);

        bool Kept(int from, int to, double longest)
        {
            var edge = original.Vertices[to] - original.Vertices[from];
            double length = Largest(edge);
            double coordinate = Math.Max(Math.Max(Largest(original.Vertices[from]), Largest(original.Vertices[to])),
                Math.Max(Largest(moved.Vertices[from]), Largest(moved.Vertices[to])));
            double tolerance = Math.Max(length * 1e-6,
                Math.Min(Spacing(coordinate) * 4, Math.Max(length * 1e-3, longest * 1e-8)));
            return Largest(moved.Vertices[to] - moved.Vertices[from] - edge) <= tolerance;
        }
    }

    // A move cannot damage a triangle that had no area to begin with: one that is flat within the rounding of its
    // coordinates, such as the triangle closing a split edge.
    private static List<int> FacesWithArea(IfcMesh mesh)
    {
        var faces = new List<int>(mesh.Indices.Count);
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            var u = b - a;
            var v = c - a;
            double x = AxisSpacing(a.X, b.X, c.X);
            double y = AxisSpacing(a.Y, b.Y, c.Y);
            double z = AxisSpacing(a.Z, b.Z, c.Z);
            // Bound the uncertainty of each projected area separately. A coarse X coordinate
            // cannot hide area in YZ, and in XZ its error is multiplied by the Z span, not X.
            if (HasArea(u.Y, u.Z, v.Y, v.Z, y, z) || HasArea(u.Z, u.X, v.Z, v.X, z, x) ||
                HasArea(u.X, u.Y, v.X, v.Y, x, y))
                faces.AddRange([mesh.Indices[i], mesh.Indices[i + 1], mesh.Indices[i + 2]]);
        }
        return faces;

        static double AxisSpacing(double a, double b, double c) =>
            Spacing(Math.Max(Math.Abs(a), Math.Max(Math.Abs(b), Math.Abs(c))));

        static bool HasArea(double ux, double uy, double vx, double vy, double dx, double dy) =>
            Math.Abs(ux * vy - uy * vx) >
            2 * (dx * (Math.Abs(uy) + Math.Abs(vy)) + dy * (Math.Abs(ux) + Math.Abs(vx)) + 4 * dx * dy);
    }

    private static double Largest(IfcVector3 v) => Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));

    private static double Spacing(double coordinate) => Math.BitIncrement(coordinate) - coordinate;

    internal static IfcRevolvedAreaSolid ReopenRevolution(IfcRevolvedAreaSolid solid) => new(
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

    internal static bool TryScaleLength(double value, double scale, out double scaled)
    {
        scaled = value * scale;
        return double.IsFinite(scaled) && (scaled != 0 || value == 0);
    }

    /// <summary>The scaled profile, or null when the type or a required length cannot be represented.</summary>
    internal static IfcProfileDef? Scale(IfcProfileDef profile, double k, bool requireRepresentableLengths = false)
    {
        bool lostLength = false;
        double Length(double value)
        {
            double scaledValue = value * k;
            if (requireRepresentableLengths && (!double.IsFinite(scaledValue) || scaledValue == 0 && value != 0))
                lostLength = true;
            return scaledValue;
        }
        double? Optional(double? value) => value is double length ? Length(length) : null;
        IfcVector3 Point(IfcVector3 value) => new(Length(value.X), Length(value.Y), Length(value.Z));

        IfcProfileDef? scaled = profile switch
        {
            IfcRectangleProfileDef p => new IfcRectangleProfileDef
            {
                XDim = Length(p.XDim), YDim = Length(p.YDim), Position = Point(p.Position),
                ProfileXAxis = p.ProfileXAxis,
            },
            IfcRoundedRectangleProfileDef p => new IfcRoundedRectangleProfileDef
            {
                XDim = Length(p.XDim), YDim = Length(p.YDim), RoundingRadius = Length(p.RoundingRadius),
                Position = Point(p.Position), RotationRadians = p.RotationRadians,
            },
            IfcCircleProfileDef p => new IfcCircleProfileDef { Radius = Length(p.Radius), Position = Point(p.Position) },
            IfcCircleHollowProfileDef p => new IfcCircleHollowProfileDef
            {
                Radius = Length(p.Radius), WallThickness = Length(p.WallThickness),
                Position = Point(p.Position), RotationRadians = p.RotationRadians,
            },
            IfcEllipseProfileDef p => new IfcEllipseProfileDef
            {
                SemiAxis1 = Length(p.SemiAxis1), SemiAxis2 = Length(p.SemiAxis2),
                Position = Point(p.Position), RotationRadians = p.RotationRadians,
            },
            IfcTrapeziumProfileDef p => new IfcTrapeziumProfileDef
            {
                BottomXDim = Length(p.BottomXDim), TopXDim = Length(p.TopXDim), YDim = Length(p.YDim), TopXOffset = Length(p.TopXOffset),
                Position = Point(p.Position), RotationRadians = p.RotationRadians,
            },
            IfcArbitraryClosedProfileDef p => new IfcArbitraryClosedProfileDef(p.CurvePoints.Select(Point)),
            IfcArbitraryProfileDefWithVoids p => new IfcArbitraryProfileDefWithVoids(
                p.OuterBoundary.Select(Point), p.InnerBoundaries.Select(loop => loop.Select(Point))),
            IfcCenterLineProfileDef p => new IfcCenterLineProfileDef(p.CurvePoints.Select(Point).ToArray(), Length(p.Thickness)),
            IfcIShapeProfileDef p => new IfcIShapeProfileDef
            {
                OverallWidth = Length(p.OverallWidth), OverallDepth = Length(p.OverallDepth),
                WebThickness = Length(p.WebThickness), FlangeThickness = Length(p.FlangeThickness),
                FilletRadius = Optional(p.FilletRadius), Position = Point(p.Position),
            },
            IfcAsymmetricIShapeProfileDef p => new IfcAsymmetricIShapeProfileDef
            {
                BottomFlangeWidth = Length(p.BottomFlangeWidth), TopFlangeWidth = Length(p.TopFlangeWidth),
                OverallDepth = Length(p.OverallDepth), WebThickness = Length(p.WebThickness),
                BottomFlangeThickness = Length(p.BottomFlangeThickness), TopFlangeThickness = Length(p.TopFlangeThickness),
                BottomFlangeFilletRadius = Optional(p.BottomFlangeFilletRadius), TopFlangeFilletRadius = Optional(p.TopFlangeFilletRadius),
                BottomFlangeEdgeRadius = Optional(p.BottomFlangeEdgeRadius), TopFlangeEdgeRadius = Optional(p.TopFlangeEdgeRadius),
                BottomFlangeSlope = p.BottomFlangeSlope, TopFlangeSlope = p.TopFlangeSlope,
                CentreOfGravityInY = Optional(p.CentreOfGravityInY),
                Position = Point(p.Position), RotationRadians = p.RotationRadians,
            },
            IfcLShapeProfileDef p => new IfcLShapeProfileDef
            {
                Depth = Length(p.Depth), Width = Length(p.Width), Thickness = Length(p.Thickness),
                FilletRadius = Optional(p.FilletRadius), Position = Point(p.Position),
            },
            IfcUShapeProfileDef p => new IfcUShapeProfileDef
            {
                Depth = Length(p.Depth), FlangeWidth = Length(p.FlangeWidth), WebThickness = Length(p.WebThickness),
                FlangeThickness = Length(p.FlangeThickness), FilletRadius = Optional(p.FilletRadius),
                Position = Point(p.Position), RotationRadians = p.RotationRadians,
            },
            IfcCShapeProfileDef p => new IfcCShapeProfileDef
            {
                Depth = Length(p.Depth), Width = Length(p.Width), WallThickness = Length(p.WallThickness), Girth = Length(p.Girth),
                InternalFilletRadius = Optional(p.InternalFilletRadius), CentreOfGravityInX = Optional(p.CentreOfGravityInX),
                Position = Point(p.Position), RotationRadians = p.RotationRadians,
            },
            IfcZShapeProfileDef p => new IfcZShapeProfileDef
            {
                Depth = Length(p.Depth), FlangeWidth = Length(p.FlangeWidth), WebThickness = Length(p.WebThickness),
                FlangeThickness = Length(p.FlangeThickness), FilletRadius = Optional(p.FilletRadius),
                Position = Point(p.Position), RotationRadians = p.RotationRadians,
            },
            IfcTShapeProfileDef p => new IfcTShapeProfileDef
            {
                Depth = Length(p.Depth), FlangeWidth = Length(p.FlangeWidth), WebThickness = Length(p.WebThickness),
                FlangeThickness = Length(p.FlangeThickness), FilletRadius = Optional(p.FilletRadius),
                CentreOfGravityInY = Optional(p.CentreOfGravityInY),
                Position = Point(p.Position), RotationRadians = p.RotationRadians,
            },
            IfcRectangleHollowProfileDef p => new IfcRectangleHollowProfileDef
            {
                XDim = Length(p.XDim), YDim = Length(p.YDim), WallThickness = Length(p.WallThickness),
                InnerFilletRadius = Optional(p.InnerFilletRadius), OuterFilletRadius = Optional(p.OuterFilletRadius),
                Position = Point(p.Position), RotationRadians = p.RotationRadians,
            },
            _ => null,
        };
        if (lostLength) return null;
        if (scaled is not null)
        {
            scaled.ProfileName = profile.ProfileName;
            scaled.ProfileType = profile.ProfileType;
            scaled.Source = profile.Source ?? profile;
            scaled.SourceProfile = profile.SourceProfile;
        }
        return scaled;
    }
}
