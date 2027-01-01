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

    // The rounding residual of the product origin, accumulated along the local placement chain that
    // ResolveObjectPlacement composes. Zero for any chain that is not purely IfcLocalPlacement.
    private static IfcVector3 LocalPlacementOriginError(GeometryReadContext ctx, int? placementId)
    {
        var axes = new List<int?>();
        var visited = new HashSet<int>();
        for (int? id = placementId; id is int current && visited.Add(current);)
        {
            if (ctx.Step.Find(current) is not { Type: "IFCLOCALPLACEMENT" } placement) return IfcVector3.Zero;
            axes.Add(placement.GetTokenRef(1));
            id = placement.GetTokenRef(0);
        }
        var frame = new GeometryFrame(ctx.Root);
        for (int i = axes.Count - 1; i >= 0; i--)
            frame = frame.Append(ParseAxis2Placement(ctx.Step, axes[i], preserveExplicitReference: true));
        return frame.OriginError;
    }

    private static IfcVector3? ReadPlacementCross(StepEntity? axisEntity, StepEntity referenceEntity)
    {
        if (ReadPlacementRatios(axisEntity) is not { } a || ReadPlacementRatios(referenceEntity) is not { } b ||
            DifferenceOfProducts(a.Y, b.Z, a.Z, b.Y) is not { } x ||
            DifferenceOfProducts(a.Z, b.X, a.X, b.Z) is not { } y ||
            DifferenceOfProducts(a.X, b.Y, a.Y, b.X) is not { } z)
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
    }

    private static (PropertyDecimal X, PropertyDecimal Y, PropertyDecimal Z)? ReadPlacementRatios(StepEntity? entity)
    {
        if (entity is null) return (default, default, new PropertyDecimal(1, 0));
        var ratios = ParseStepList(entity.GetToken(0).ToString());
        return ratios.Count == 3 && ParseRatio(ratios[0]) is { } x && ParseRatio(ratios[1]) is { } y &&
            ParseRatio(ratios[2]) is { } z ? (x, y, z) : null;

        static PropertyDecimal? ParseRatio(string ratio)
        {
            var token = StepWriter.TrimSeparators(ratio);
            if (token.Contains('e')) token = token.ToString().ToUpperInvariant();
            int exponent = token.IndexOf('E');
            // Geometry also reads direction ratios spelled as an integer mantissa with an exponent.
            return IsPropertyReal(token, out _) || IsPropertyInteger(token)
                || (exponent > 0 && IsPropertyInteger(token[..exponent]) && IsPropertyInteger(token[(exponent + 1)..]))
                ? PropertyDecimal.Parse(token) : null;
        }
    }
}
