namespace IfcIO.Geometry;

/// <summary>An I section with a centred web, unequal flanges and optional root fillets.</summary>
public sealed class IfcAsymmetricIShapeProfileDef : IfcProfileDef
{
    public double BottomFlangeWidth { get; set; }
    public double TopFlangeWidth { get; set; }
    public double OverallDepth { get; set; }
    public double WebThickness { get; set; }
    public double BottomFlangeThickness { get; set; }
    public double TopFlangeThickness { get; set; }
    /// <summary>Bottom flange root fillet radius; null when omitted, zero for a sharp flange.</summary>
    public double? BottomFlangeFilletRadius { get; set; }
    /// <summary>Top flange root fillet radius; null when omitted, zero for a sharp flange.</summary>
    public double? TopFlangeFilletRadius { get; set; }
    /// <summary>IFC4 bottom flange edge radius; null when omitted, zero for a sharp flange.</summary>
    public double? BottomFlangeEdgeRadius { get; set; }
    /// <summary>IFC4 bottom flange slope; null when omitted, zero for a parallel flange.</summary>
    public double? BottomFlangeSlope { get; set; }
    /// <summary>IFC4 top flange edge radius; null when omitted, zero for a sharp flange.</summary>
    public double? TopFlangeEdgeRadius { get; set; }
    /// <summary>IFC4 top flange slope; null when omitted, zero for a parallel flange.</summary>
    public double? TopFlangeSlope { get; set; }
    /// <summary>The bounding-box centre in the swept solid's profile plane.</summary>
    public IfcVector3 Position { get; set; }
    /// <summary>Rotation about the profile centre, in radians.</summary>
    public double RotationRadians { get; set; }
    /// <summary>Optional IFC2x3 centre-of-gravity offset, independent of placement.</summary>
    public double? CentreOfGravityInY { get; set; }

    internal double OverallWidth => Math.Max(BottomFlangeWidth, TopFlangeWidth);

    internal bool HasSharpEdges =>
        IsSharp(BottomFlangeEdgeRadius) && IsSharp(BottomFlangeSlope) &&
        IsSharp(TopFlangeEdgeRadius) && IsSharp(TopFlangeSlope);

    private double LengthTolerance => 1e-9 * Math.Max(OverallWidth, OverallDepth);
    private double WebClearance => OverallDepth - BottomFlangeThickness - TopFlangeThickness;
    private double BottomShoulder => (BottomFlangeWidth - WebThickness) / 2;
    private double TopShoulder => (TopFlangeWidth - WebThickness) / 2;
    private double MaxBottomRadius => Math.Min(BottomShoulder, WebClearance);
    private double MaxTopRadius => Math.Min(TopShoulder, WebClearance - EffectiveBottomRadius);
    internal bool HasValidFillets => ValidRadius(BottomFlangeFilletRadius, BottomShoulder) &&
        ValidRadius(TopFlangeFilletRadius, TopShoulder) &&
        (BottomFlangeFilletRadius ?? 0) + (TopFlangeFilletRadius ?? 0) <= WebClearance + LengthTolerance;

    private bool ValidRadius(double? value, double shoulder) =>
        value is null || value is double r && double.IsFinite(r) && r >= 0 && r <= shoulder + LengthTolerance;

    internal double EffectiveBottomRadius => HasValidFillets
        ? EffectiveRadius(BottomFlangeFilletRadius, MaxBottomRadius) : 0;
    internal double EffectiveTopRadius => HasValidFillets
        ? EffectiveRadius(TopFlangeFilletRadius, MaxTopRadius) : 0;

    private double EffectiveRadius(double? value, double maxRadius)
    {
        if (value is not double radius || !double.IsFinite(radius)) return 0;
        double clamped = Math.Min(radius, Math.Max(0, maxRadius));
        return clamped > LengthTolerance ? clamped : 0;
    }

    internal bool HasFillets => EffectiveBottomRadius > 0 || EffectiveTopRadius > 0;
    internal int FilletTangentMask =>
        (EffectiveBottomRadius > 0 ? 1 : 0) | (EffectiveTopRadius > 0 ? 2 : 0) |
        (BottomShoulder - EffectiveBottomRadius <= LengthTolerance ? 4 : 0) |
        (TopShoulder - EffectiveTopRadius <= LengthTolerance ? 8 : 0) |
        (WebClearance - EffectiveBottomRadius - EffectiveTopRadius <= LengthTolerance ? 16 : 0);

    // IFC2x3 inherits the bottom radius when the top radius is omitted. A sharp top with
    // a rounded bottom cannot be encoded using its positive-length optional radius.
    // It also inherits IfcIShapeProfileDef.WR3, which limits that radius to half the
    // depth remaining after twice the bottom flange thickness, which can be smaller
    // than the clear web height when the top flange is thinner than the bottom one.
    internal bool HasSupportedModifiers(bool ifc2x3) => HasSharpEdges && HasValidFillets &&
        (!ifc2x3 || (BottomFlangeFilletRadius ?? 0) == 0 || (TopFlangeFilletRadius ?? 0) > 0) &&
        (!ifc2x3 || (BottomFlangeFilletRadius ?? 0) <= (OverallDepth - 2 * BottomFlangeThickness) / 2 + LengthTolerance);

    private static bool IsSharp(double? value) => value is not double radius || radius == 0;

    internal bool HasValidDimensions =>
        double.IsFinite(BottomFlangeWidth) && double.IsFinite(TopFlangeWidth) && double.IsFinite(OverallDepth) &&
        WebThickness > 0 && WebThickness < BottomFlangeWidth && WebThickness < TopFlangeWidth &&
        BottomFlangeThickness > 0 && TopFlangeThickness > 0 &&
        BottomFlangeThickness + TopFlangeThickness < OverallDepth;

    internal bool HasValidPlacement => double.IsFinite(Position.X) && double.IsFinite(Position.Y) &&
        double.IsFinite(RotationRadians);

    internal bool IsValidFor(bool ifc2x3) => HasValidDimensions && HasValidPlacement && (!ifc2x3 ||
        (TopFlangeWidth <= BottomFlangeWidth && BottomFlangeThickness < OverallDepth / 2 &&
        (CentreOfGravityInY is null ||
            CentreOfGravityInY is double offset && double.IsFinite(offset) && offset > 0)));

    internal override IfcTransform GetPlacementTransform()
    {
        var (sin, cos) = Math.SinCos(RotationRadians);
        return new IfcTransform(new IfcVector3(cos, sin, 0), new IfcVector3(-sin, cos, 0), IfcVector3.UnitZ,
            new IfcVector3(Position.X, Position.Y, 0));
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        var local = GetLocalBoundaryPoints(segments);
        if (local.Count == 0) return [];
        var placement = GetPlacementTransform();
        var points = new IfcVector3[local.Count];
        for (int i = 0; i < points.Length; i++) points[i] = placement.Apply(local[i]);
        return points;
    }

    // Composite triangulation uses exact tangent endpoints and lowers the arc sampling
    // near the existing profile tolerance to avoid numerically collapsed cap triangles.
    internal IReadOnlyList<IfcVector3> GetCompositeBoundaryPoints()
    {
        if (!HasValidDimensions || !HasValidPlacement || !HasValidFillets || !HasSharpEdges) return [];
        double b = BottomFlangeWidth / 2, t = TopFlangeWidth / 2;
        double h = OverallDepth / 2, w = WebThickness / 2;
        double low = -h + BottomFlangeThickness, high = h - TopFlangeThickness;
        double rb = EffectiveBottomRadius, rt = EffectiveTopRadius;
        double by = low + rb, ty = high - rt;
        double bx = w + rb, tx = w + rt;
        int mask = FilletTangentMask;
        if (rb > 0 && (mask & 4) != 0) bx = b;
        if (rt > 0 && (mask & 8) != 0) tx = t;
        if (rb > 0 && rt > 0 && (mask & 16) != 0)
            by = ty = by + (ty - by) / 2;
        else if (rb > 0 && (mask & 16) != 0)
            by = high;
        else if (rt > 0 && (mask & 16) != 0)
            ty = low;

        var points = new List<IfcVector3>();
        void Add(IfcVector3 point)
        {
            if (points.Count == 0 || points[^1] != point) points.Add(point);
        }

        List<IfcVector3> Root(double radius, double x, double cy, double tangentY, bool isBottom)
        {
            if (radius == 0) return [new(w, tangentY, 0)];
            int chords = 2;
            while (chords < 32)
            {
                double s = Math.Sin(Math.PI / (8 * chords));
                if (radius * (2 * s * s) <= LengthTolerance) break;
                chords++;
            }
            var arc = new List<IfcVector3>(chords + 1) { new(x, tangentY, 0) };
            for (int i = 1; i < chords; i++)
            {
                var (sin, cos) = double.SinCosPi(0.5 * i / chords);
                arc.Add(new(x - radius * sin, cy + (isBottom ? -radius * cos : radius * cos), 0));
            }
            arc.Add(new(w, cy, 0));
            return arc;
        }

        var lower = Root(rb, bx, by, low, true);
        var upper = Root(rt, tx, ty, high, false);
        Add(new(-b, -h, 0)); Add(new(b, -h, 0)); Add(new(b, low, 0));
        foreach (var p in lower) Add(p);
        for (int i = upper.Count - 1; i >= 0; i--) Add(upper[i]);
        Add(new(t, high, 0)); Add(new(t, h, 0)); Add(new(-t, h, 0)); Add(new(-t, high, 0));
        foreach (var p in upper) Add(new(-p.X, p.Y, 0));
        for (int i = lower.Count - 1; i >= 0; i--) Add(new(-lower[i].X, lower[i].Y, 0));
        Add(new(-b, low, 0));
        return points;
    }

    internal override IReadOnlyList<IfcVector3> GetLocalBoundaryPoints(int segments = 16)
    {
        if (!HasValidDimensions || !HasValidPlacement || !HasValidFillets || !HasSharpEdges) return [];
        double b = BottomFlangeWidth / 2, t = TopFlangeWidth / 2;
        double h = OverallDepth / 2, w = WebThickness / 2;
        double lowerWeb = -h + BottomFlangeThickness, upperWeb = h - TopFlangeThickness;
        double rb = EffectiveBottomRadius, rt = EffectiveTopRadius;
        if (rb > 0 || rt > 0)
        {
            int perCorner = (Math.Clamp(segments, 8, 1024) + 3) / 4;
            var points = new List<IfcVector3>(12 + 4 * perCorner);

            void Add(double x, double y)
            {
                if (points.Count > 0 && Math.Abs(points[^1].X - x) <= LengthTolerance &&
                    Math.Abs(points[^1].Y - y) <= LengthTolerance) return;
                points.Add(new IfcVector3(x, y, 0));
            }

            void Arc(double cx, double cy, double radius, double startQuarter)
            {
                for (int i = 0; i <= perCorner; i++)
                {
                    var (sin, cos) = double.SinCosPi((startQuarter - (double)i / perCorner) / 2);
                    Add(cx + radius * cos, cy + radius * sin);
                }
            }

            Add(-b, -h); Add(b, -h); Add(b, lowerWeb);
            Arc(w + rb, lowerWeb + rb, rb, -1);
            Arc(w + rt, upperWeb - rt, rt, 2);
            Add(t, upperWeb); Add(t, h); Add(-t, h); Add(-t, upperWeb);
            Arc(-w - rt, upperWeb - rt, rt, 1);
            Arc(-w - rb, lowerWeb + rb, rb, 0);
            Add(-b, lowerWeb);
            return points;
        }
        return
        [
            new(-b, -h, 0), new(b, -h, 0), new(b, lowerWeb, 0), new(w, lowerWeb, 0),
            new(w, upperWeb, 0), new(t, upperWeb, 0), new(t, h, 0), new(-t, h, 0),
            new(-t, upperWeb, 0), new(-w, upperWeb, 0), new(-w, lowerWeb, 0), new(-b, lowerWeb, 0)
        ];
    }
}
