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

    // The residual of the product origin, relative to the rounded placement the product is read with.
    // The chain's own origin may carry part of the residual after renormalisation, so measure against the rounded one.
    private static IfcVector3 LocalPlacementOriginError(GeometryReadContext ctx, int? placementId, IfcTransform placement) =>
        LocalPlacementFrame(ctx, placementId) is { } frame
            ? (frame.Frame.Origin - placement.Origin) + frame.OriginError
            : IfcVector3.Zero;

    // Each local placement is composed once and memoised with its ancestors, so products that share a
    // chain do not reparse it. Null when the chain holds a non-local placement or a cycle.
    private static GeometryFrame? LocalPlacementFrame(GeometryReadContext ctx, int? placementId)
    {
        if (placementId is not int leaf) return new GeometryFrame(ctx.Root);
        if (ctx.LocalPlacementFrames.TryGetValue(leaf, out var memo)) return memo;

        var chain = new List<(int Id, int? Axis)>();
        var visited = new HashSet<int>();
        var frame = new GeometryFrame(ctx.Root);
        bool valid = true;
        for (int? id = placementId; id is int current;)
        {
            if (ctx.LocalPlacementFrames.TryGetValue(current, out var known))
            {
                valid = known is not null;
                frame = known ?? frame;
                break;
            }
            if (!visited.Add(current) || ctx.Step.Find(current) is not { Type: "IFCLOCALPLACEMENT" } placement)
            {
                valid = false;
                break;
            }
            chain.Add((current, placement.GetTokenRef(1)));
            id = placement.GetTokenRef(0);
        }
        if (!valid)
        {
            // Every placement collected so far has the invalid ancestor, so none of them is local.
            foreach (var (node, _) in chain) ctx.LocalPlacementFrames[node] = null;
            return null;
        }

        for (int i = chain.Count - 1; i >= 0; i--)
        {
            frame = frame.Append(ParseAxis2Placement(ctx.Step, chain[i].Axis, preserveExplicitReference: true));
            ctx.LocalPlacementFrames[chain[i].Id] = frame;
        }
        return frame;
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
