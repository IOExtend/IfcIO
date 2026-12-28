using IfcIO.Schema;

namespace IfcIO.Geometry;

public sealed partial class IfcBooleanResult
{
    internal bool HasCurvedOperand => FirstRevolved is not null || SecondRevolved is not null ||
        FirstBakedSweep is not null || SecondBakedSweep is not null ||
        FirstSolid is { } first && !HasStraightProfile(first.Profile) ||
        SecondSolid is { } second && !HasStraightProfile(second.Profile) ||
        FirstBoolean?.HasCurvedOperand == true || SecondBoolean?.HasCurvedOperand == true;

    internal static bool HasStraightProfile(IfcProfileDef profile) => profile is IfcRectangleProfileDef or
        IfcTrapeziumProfileDef or IfcArbitraryClosedProfileDef or IfcArbitraryProfileDefWithVoids or IfcCenterLineProfileDef or
        IfcRectangleHollowProfileDef { InnerFilletRadius: null or 0, OuterFilletRadius: null or 0 } or
        IfcIShapeProfileDef { FilletRadius: null or 0 } or IfcLShapeProfileDef { FilletRadius: null or 0 } or
        IfcUShapeProfileDef { FilletRadius: null or 0 } or IfcTShapeProfileDef { FilletRadius: null or 0 } or
        IfcZShapeProfileDef { FilletRadius: null or 0 } or IfcCShapeProfileDef { InternalFilletRadius: null };

    /// <summary>
    /// A copy with every length multiplied by the factor. The operands stay as they were modelled, so a cut is saved
    /// whatever its size, not evaluated within the tolerance and the facets of a mesh. A negative factor mirrors the body.
    /// </summary>
    /// <exception cref="InvalidDataException">An operand is missing, or cannot be scaled without changing its shape.</exception>
    internal IfcBooleanResult Scaled(double factor, IfcSchema schema)
    {
        if (LostOperandsOnImport || !HasRequiredOperands())
            throw new InvalidDataException("the operation is missing operands.");
        double size = Math.Abs(factor);
        var scaled = Convert(boolean => boolean.Scaled(size, schema), IfcTransform.Scale(size),
            solid => IfcGeometryScaling.ScaleOperand(solid, size) is { } sweep && IfcModel.CanWriteSweptProfile(sweep.Profile, schema) ? sweep : null,
            sweep => IfcGeometryScaling.Scale(sweep, size) is { } converted && IfcModel.CanWriteSweptProfile(converted.Profile, schema) ? converted : null);
        return factor < 0 ? scaled.Mirrored() : scaled;
    }

    private IfcBooleanResult Mirrored() =>
        Convert(boolean => boolean.Mirrored(), IfcTransform.Scale(-1), IfcGeometryScaling.Mirror, IfcGeometryScaling.Mirror);

    private IfcBooleanResult Convert(Func<IfcBooleanResult, IfcBooleanResult> convertTree, IfcTransform transform,
        Func<IfcExtrudedAreaSolid, IfcExtrudedAreaSolid?> convertExtrusion, Func<IfcRevolvedAreaSolid, IfcRevolvedAreaSolid?> convertRevolution)
    {
        var result = new IfcBooleanResult
        {
            Operator = Operator,
            FirstBoolean = FirstBoolean is null ? null : convertTree(FirstBoolean),
            SecondBoolean = SecondBoolean is null ? null : convertTree(SecondBoolean),
        };
        (result.FirstSolid, result.FirstRevolved, result.FirstMesh) = ConvertOperand(FirstSolid, FirstRevolved, FirstMesh, FirstBakedSweep);
        (result.SecondSolid, result.SecondRevolved, result.SecondMesh) = ConvertOperand(SecondSolid, SecondRevolved, SecondMesh, SecondBakedSweep);
        if (SecondBoundedHalfSpace is { } bounded)
        {
            // A polygonal bounded half-space cannot be written. The part of it around the first operand is an exact prism.
            var prism = Operator == IfcBooleanOperator.Union ? null : IfcHalfSpaceBody.Build(bounded.HalfSpace, bounded,
                Region(FirstSolid, FirstRevolved, FirstMesh, FirstBoolean));
            result.SecondMesh = ConvertMesh(prism ?? throw CannotConvert());
        }

        if (SecondHalfSpace is { } halfSpace)
        {
            var (location, normal) = (transform.Apply(halfSpace.BaseSurface.Location), halfSpace.BaseSurface.Normal);
            result.SecondHalfSpace = new IfcHalfSpaceSolid(
                new IfcPlane { Location = location, Normal = transform.Determinant < 0 ? -normal : normal }, halfSpace.AgreementFlag);
            if (!PreservesHalfSpaceSides(result))
                throw new InvalidDataException("rounding would change which sides of the clipping plane contain the operand.");
        }
        return result;

        (IfcExtrudedAreaSolid?, IfcRevolvedAreaSolid?, IfcMesh?) ConvertOperand(
            IfcExtrudedAreaSolid? solid, IfcRevolvedAreaSolid? revolution, IfcMesh? mesh, IfcMesh? bakedSweep)
        {
            // The writer prefers a sweep to a mesh, which may be left from before the sweep was edited.
            if (solid is not null)
            {
                if (convertExtrusion(solid) is { } extrusion) return (extrusion, null, null);
                if (!HasStraightProfile(solid.Profile)) throw CannotConvert();
                return (null, null, ConvertMesh(solid.ToMesh())); // Flat faces are exact in a mesh too.
            }
            if (revolution is not null && IfcModel.CanWriteRevolution(revolution))
                return (null, convertRevolution(revolution) ?? throw CannotConvert(), null);
            // Only the coarse mesh of these curved operands can be written, and it may miss a small cut.
            if (revolution is not null || mesh is not null && mesh == bakedSweep) throw CannotConvert();
            return (null, null, mesh is null ? null : ConvertMesh(mesh));
        }

        IfcMesh ConvertMesh(IfcMesh mesh)
        {
            var converted = transform.ApplyTo(mesh);
            if (!converted.Vertices.All(IsFinite)) throw CannotConvert();
            return IfcModel.CheckScaledShells(mesh, converted, transform.X.X) switch
            {
                IfcModel.BooleanSeparation.Preserved => converted,
                IfcModel.BooleanSeparation.BudgetExceeded => throw new InvalidDataException(
                    "checking the voids of a mesh operand exceeds the work limit."),
                _ => throw CannotConvert(),
            };
        }

        static bool IsFinite(IfcVector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

        static InvalidDataException CannotConvert() =>
            new("an operand would lose its shape in the new length unit.");
    }

    private bool PreservesHalfSpaceSides(IfcBooleanResult converted)
    {
        var before = SecondHalfSpace!.BaseSurface;
        var after = converted.SecondHalfSpace!.BaseSurface;
        if (!double.IsFinite(after.Location.X) || !double.IsFinite(after.Location.Y) || !double.IsFinite(after.Location.Z))
            return false;
        if (Operator == IfcBooleanOperator.Union) return true;

        // Compare support relative to each plane, not world-coordinate projections. Absolute
        // rounding may leave the solid and plane valid separately but bring a cap onto the plane.
        // A face on the plane is a rounding error away from it, on either side, so only a part of the
        // operand that reached further than such noise can be lost or appear.
        var source = Sides(before, FirstWrittenMesh());
        var result = Sides(after, converted.FirstWrittenMesh());
        return SameSide(source.Positive, source.Noise, result.Positive, result.Noise) &&
            SameSide(source.Negative, source.Noise, result.Negative, result.Noise);

        static bool SameSide(double before, double beforeNoise, double after, double afterNoise) =>
            !(before > beforeNoise && after <= 0) && !(after > afterNoise && before <= 0);

        // How far the operand reaches from the plane along its normal and against it, 0 when it does not
        static (double Negative, double Positive, double Noise) Sides(IfcPlane plane, IfcMesh? mesh)
        {
            if (mesh is null) return default;
            double negative = 0, positive = 0;
            foreach (var vertex in mesh.Vertices)
            {
                double distance = IfcVector3.Dot(plane.Normal, vertex - plane.Location);
                negative = Math.Max(negative, -distance);
                positive = Math.Max(positive, distance);
            }
            return (negative, positive, 1e-9 * IfcBoundingBox.FromPoints(mesh.Vertices).Size.Length);
        }
    }

    // A box around an operand, whatever the evaluation of a nested operation leaves of it.
    private static IfcBoundingBox Region(IfcExtrudedAreaSolid? solid, IfcRevolvedAreaSolid? revolution, IfcMesh? mesh, IfcBooleanResult? nested)
    {
        if ((solid?.ToMesh() ?? revolution?.ToMesh() ?? mesh) is { } body) return IfcBoundingBox.FromPoints(body.Vertices);
        if (nested is null) return IfcBoundingBox.Empty;
        var first = Region(nested.FirstSolid, nested.FirstRevolved, nested.FirstMesh, nested.FirstBoolean);
        return nested.Operator == IfcBooleanOperator.Union
            ? IfcMeshBoolean.Union(first, Region(nested.SecondSolid, nested.SecondRevolved, nested.SecondMesh, nested.SecondBoolean))
            : first;
    }
}
