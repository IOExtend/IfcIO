namespace IfcIO.Geometry;

public sealed partial class IfcBooleanResult
{
    // Public operands can be edited in place. A mesh assigned alongside this tree is current
    // only while the operand geometry at the time of assignment is unchanged.
    internal Func<bool>? CaptureDisplayState()
    {
        var checks = new List<Func<bool>>();
        // Optional provenance must not copy unbounded mesh operands during import.
        int remaining = 64 * 1024;
        return Capture(this) ? () => checks.All(check => check()) : null;

        bool Capture(IfcBooleanResult tree)
        {
            Save(() => (tree.Operator, tree.FirstSolid, tree.FirstRevolved, tree.FirstMesh,
                tree.FirstBoolean, tree.SecondSolid, tree.SecondRevolved, tree.SecondMesh,
                tree.SecondBoolean, tree.SecondHalfSpace, tree.SecondBoundedHalfSpace));
            if (tree.SecondBoundedHalfSpace is { } bounded)
            {
                Save(() => (bounded.Position, bounded.HalfSpace));
                SaveHalfSpace(bounded.HalfSpace);
                if (!SaveSequence(bounded.Boundary)) return false;
            }
            if (tree.SecondHalfSpace is { } halfSpace) SaveHalfSpace(halfSpace);
            return CaptureOperand(tree.FirstSolid, tree.FirstRevolved, tree.FirstMesh, tree.FirstBoolean) &&
                CaptureOperand(tree.SecondSolid, tree.SecondRevolved, tree.SecondMesh, tree.SecondBoolean);
        }

        bool CaptureOperand(IfcExtrudedAreaSolid? solid, IfcRevolvedAreaSolid? revolution, IfcMesh? mesh, IfcBooleanResult? nested)
        {
            if (solid is not null)
            {
                Save(() => (solid.Position, solid.Direction, solid.Depth, solid.Profile));
                if (!CaptureProfile(solid.Profile)) return false;
            }
            if (revolution is not null)
            {
                Save(() => (revolution.Position, revolution.Angle, revolution.Profile, revolution.Axis.Location,
                    revolution.Axis.Axis, revolution.Axis.DirectionRatios));
                if (!CaptureProfile(revolution.Profile)) return false;
            }
            return (mesh is null || SaveSequence(mesh.Vertices) && SaveSequence(mesh.Indices)) &&
                (nested is null || Capture(nested));
        }

        bool CaptureProfile(IfcProfileDef profile)
        {
            var geometry = ProfileState(profile);
            if (geometry is null) return false; // An extensible profile need not expose all of its state.
            Save(() => profile.ProfileType);
            checks.Add(() => Equals(geometry, ProfileState(profile)));
            return profile is not IfcArbitraryClosedProfileDef p || SaveSequence(p.CurvePoints);
        }

        void SaveHalfSpace(IfcHalfSpaceSolid halfSpace) =>
            Save(() => (halfSpace.AgreementFlag, halfSpace.BaseSurface.Location, halfSpace.BaseSurface.Normal));

        void Save<T>(Func<T> read)
        {
            T original = read();
            checks.Add(() => EqualityComparer<T>.Default.Equals(original, read()));
        }

        bool SaveSequence<T>(IReadOnlyList<T> values)
        {
            if (values.Count > remaining) return false;
            remaining -= values.Count;
            var original = values.ToArray();
            checks.Add(() => original.SequenceEqual(values));
            return true;
        }
    }

    internal static object? ProfileState(IfcProfileDef profile) => profile switch
    {
        IfcRectangleProfileDef p => (p.XDim, p.YDim, p.Position, p.ProfileXAxis),
        IfcRoundedRectangleProfileDef p => (p.XDim, p.YDim, p.RoundingRadius, p.Position, p.RotationRadians),
        IfcCircleProfileDef p => (p.Radius, p.Position),
        IfcCircleHollowProfileDef p => (p.Radius, p.WallThickness, p.Position, p.RotationRadians),
        IfcEllipseProfileDef p => (p.SemiAxis1, p.SemiAxis2, p.Position, p.RotationRadians),
        IfcTrapeziumProfileDef p => (p.BottomXDim, p.TopXDim, p.YDim, p.TopXOffset, p.Position, p.RotationRadians),
        IfcIShapeProfileDef p => (p.OverallWidth, p.OverallDepth, p.WebThickness, p.FlangeThickness, p.FilletRadius, p.Position),
        IfcAsymmetricIShapeProfileDef p => (p.BottomFlangeWidth, p.TopFlangeWidth, p.OverallDepth, p.WebThickness,
            p.BottomFlangeThickness, p.TopFlangeThickness, p.BottomFlangeFilletRadius, p.TopFlangeFilletRadius,
            p.BottomFlangeEdgeRadius, p.TopFlangeEdgeRadius, p.BottomFlangeSlope, p.TopFlangeSlope,
            p.CentreOfGravityInY, p.Position, p.RotationRadians),
        IfcLShapeProfileDef p => (p.Depth, p.Width, p.Thickness, p.FilletRadius, p.Position),
        IfcUShapeProfileDef p => (p.Depth, p.FlangeWidth, p.WebThickness, p.FlangeThickness, p.FilletRadius, p.Position, p.RotationRadians),
        IfcTShapeProfileDef p => (p.Depth, p.FlangeWidth, p.WebThickness, p.FlangeThickness, p.FilletRadius,
            p.CentreOfGravityInY, p.Position, p.RotationRadians),
        IfcZShapeProfileDef p => (p.Depth, p.FlangeWidth, p.WebThickness, p.FlangeThickness, p.FilletRadius, p.Position, p.RotationRadians),
        IfcCShapeProfileDef p => (p.Depth, p.Width, p.WallThickness, p.Girth, p.InternalFilletRadius,
            p.CentreOfGravityInX, p.Position, p.RotationRadians),
        IfcRectangleHollowProfileDef p => (p.XDim, p.YDim, p.WallThickness, p.InnerFilletRadius, p.OuterFilletRadius,
            p.Position, p.RotationRadians),
        // The outline of an arbitrary profile is tracked separately; the other two profiles own immutable outlines.
        IfcArbitraryClosedProfileDef or IfcArbitraryProfileDefWithVoids or IfcCenterLineProfileDef => profile,
        _ => null,
    };
}
