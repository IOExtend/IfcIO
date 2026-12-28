using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static IfcVector3 ProjectPlacementReference(IfcVector3 z, IfcVector3? reference,
        StepEntity? axisEntity, StepEntity referenceEntity)
    {
        // Use Z × reference rather than subtracting a nearly equal vector along Z. When input rounding can
        // dominate that cross product, use the STEP ratios to distinguish a small tilt from true parallelism.
        var cross = IfcVector3.Cross(z, reference ?? IfcVector3.Zero);
        if (cross.Length < 1e-5 && ReadPlacementCross(axisEntity, referenceEntity) is { } precise)
            cross = precise;
        return NormalizeDirection(cross) is { } y
            ? IfcVector3.Cross(y, z).Normalized()
            : FirstProjAxis(z, null);
    }

    private static IfcVector3? ReadPlacementCross(StepEntity? axisEntity, StepEntity referenceEntity)
    {
        var axis = axisEntity is null ? (default, default, new PropertyDecimal(1, 0)) : ReadRatios(axisEntity);
        if (axis is not { } a || ReadRatios(referenceEntity) is not { } b ||
            DifferenceOfProducts(a.Item2, b.Z, a.Item3, b.Y) is not { } x ||
            DifferenceOfProducts(a.Item3, b.X, a.Item1, b.Z) is not { } y ||
            DifferenceOfProducts(a.Item1, b.Y, a.Item2, b.X) is not { } z)
            return null;
        if (x.Significand.IsZero && y.Significand.IsZero && z.Significand.IsZero)
            return IfcVector3.Zero;

        // Bring the largest component into range before rounding to binary64 (the magnitude itself is irrelevant).
        var scale = new PropertyDecimal(1, Math.Max(Order(x), Math.Max(Order(y), Order(z))));
        return new IfcVector3(x.DivideAndRound(scale) ?? 0, y.DivideAndRound(scale) ?? 0, z.DivideAndRound(scale) ?? 0);

        static long Order(PropertyDecimal value) => value.Significand.IsZero ? long.MinValue :
            value.Exponent + System.Numerics.BigInteger.Abs(value.Significand).ToString(CultureInfo.InvariantCulture).Length - 1;

        static PropertyDecimal? DifferenceOfProducts(PropertyDecimal a, PropertyDecimal b, PropertyDecimal c, PropertyDecimal d) =>
            a.Multiply(b).Add((c with { Significand = -c.Significand }).Multiply(d));

        static (PropertyDecimal X, PropertyDecimal Y, PropertyDecimal Z)? ReadRatios(StepEntity entity)
        {
            var ratios = ParseStepList(entity.GetToken(0).ToString());
            return ratios.Count == 3 && ParseRatio(ratios[0]) is { } x && ParseRatio(ratios[1]) is { } y &&
                ParseRatio(ratios[2]) is { } z ? (x, y, z) : null;
        }

        static PropertyDecimal? ParseRatio(string ratio)
        {
            var token = StepWriter.TrimSeparators(ratio);
            return IsPropertyReal(token, out _) || IsPropertyInteger(token) ? PropertyDecimal.Parse(token) : null;
        }
    }
}
