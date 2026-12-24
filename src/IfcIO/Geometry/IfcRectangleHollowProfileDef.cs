namespace IfcIO.Geometry;

/// <summary>A parameterized rectangular hollow section with optional inner and outer corner fillets.</summary>
public sealed class IfcRectangleHollowProfileDef : IfcProfileDef
{
    public double XDim { get; set; }
    public double YDim { get; set; }
    public double WallThickness { get; set; }
    /// <summary>Optional radius of the four corners of the opening.</summary>
    public double? InnerFilletRadius { get; set; }
    /// <summary>Optional radius of the four exterior corners.</summary>
    public double? OuterFilletRadius { get; set; }
    public IfcVector3 Position { get; set; }
    /// <summary>Rotation of the profile's local X axis around its centre, in radians.</summary>
    public double RotationRadians { get; set; }

    public IfcRectangleHollowProfileDef() { }

    public IfcRectangleHollowProfileDef(double xDim, double yDim, double wallThickness,
        IfcVector3? position = null, string? name = null, double rotationRadians = 0)
    {
        XDim = xDim;
        YDim = yDim;
        WallThickness = wallThickness;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
        RotationRadians = rotationRadians;
    }

    internal override bool HasVoids => true;

    private double MinHalfDimension => Math.Min(XDim, YDim) * 0.5;
    private double LengthTolerance => 1e-9 * Math.Min(XDim, YDim);
    private double MaxInnerRadius => MinHalfDimension - WallThickness;

    private double EffectiveInnerRadius => EffectiveRadius(InnerFilletRadius, MaxInnerRadius);
    internal double EffectiveOuterRadius => EffectiveRadius(OuterFilletRadius, MinHalfDimension);

    private static double EffectiveRadius(double? radius, double maxRadius) =>
        radius is double value && double.IsFinite(value) && value > 0 && maxRadius > 0
            ? Math.Min(value, maxRadius)
            : 0;

    internal bool HasValidDimensions
    {
        get
        {
            if (!double.IsFinite(XDim) || !double.IsFinite(YDim)) return false;
            double half = MinHalfDimension;
            double tolerance = LengthTolerance;
            double inner = InnerFilletRadius ?? 0, outer = OuterFilletRadius ?? 0;
            if (!(WallThickness > 0 && WallThickness < half) ||
                !(inner >= 0 && inner <= half - WallThickness + tolerance) ||
                !(outer >= 0 && outer <= half + tolerance))
                return false;
            // Both loops must remain disjoint. When the outer corner centre is
            // inside the inner corner centre, the minimum clearance is diagonal.
            double difference = EffectiveOuterRadius - EffectiveInnerRadius;
            return difference <= WallThickness ||
                Math.Sqrt(2) * (difference - WallThickness) < difference;
        }
    }

    internal double Area => 2 * WallThickness * (XDim + YDim - 2 * WallThickness) -
        (4 - Math.PI) * (EffectiveOuterRadius * EffectiveOuterRadius -
            EffectiveInnerRadius * EffectiveInnerRadius);

    internal double Perimeter => 4 * (XDim + YDim - 2 * WallThickness) -
        (8 - 2 * Math.PI) * (EffectiveOuterRadius + EffectiveInnerRadius);

    internal bool HasValidPlacement => double.IsFinite(Position.X) && double.IsFinite(Position.Y) &&
        double.IsFinite(RotationRadians);

    /// <summary>Returns the exterior profile vertices; the extrusion also uses the interior loop.</summary>
    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        if (!HasValidDimensions || !HasValidPlacement) return [];
        var points = Boundary(XDim * 0.5, YDim * 0.5, EffectiveOuterRadius, segments);
        PlaceBoundary(points);
        return points;
    }

    internal IfcArbitraryProfileDefWithVoids.Cap? TriangulateCap(int segments = 128)
    {
        if (!HasValidDimensions || !HasValidPlacement) return null;
        double hx = XDim * 0.5, hy = YDim * 0.5;
        // Triangulate at the local origin, then place the section. This avoids cancellation in
        // area/edge predicates when the centre is far from the swept area's local origin.
        var outer = Boundary(hx, hy, EffectiveOuterRadius, segments);
        var inner = Boundary(hx - WallThickness, hy - WallThickness, EffectiveInnerRadius, segments);
        SnapSharedCoordinates(outer, inner);
        var cap = IfcArbitraryProfileDefWithVoids.TriangulateCap(outer, [inner]);
        if (cap is not null) PlaceBoundary(cap.Vertices);
        return cap;
    }

    private void SnapSharedCoordinates(IfcVector3[] outer, IfcVector3[] inner)
    {
        // A corner arc endpoint and an opposite loop's straight side can describe the same
        // coordinate through different expressions. Snap such coordinates to the outer loop's
        // exact value so the triangulator sees them as collinear rather than as a sliver.
        double tolerance = LengthTolerance;
        foreach (ref var point in inner.AsSpan())
        {
            foreach (var reference in outer)
            {
                if (Math.Abs(point.X - reference.X) <= tolerance) point = new(reference.X, point.Y, point.Z);
                if (Math.Abs(point.Y - reference.Y) <= tolerance) point = new(point.X, reference.Y, point.Z);
            }
        }
    }

    private static IfcVector3[] Boundary(double hx, double hy, double radius, int segments) =>
        radius == 0
            ? [new(-hx, -hy, 0), new(hx, -hy, 0), new(hx, hy, 0), new(-hx, hy, 0)]
            : new IfcRoundedRectangleProfileDef(2 * hx, 2 * hy, radius).GetBoundaryPoints(segments).ToArray();

    private void PlaceBoundary(IList<IfcVector3> points)
    {
        var (sin, cos) = Math.SinCos(RotationRadians);
        for (int i = 0; i < points.Count; i++)
        {
            var p = points[i];
            points[i] = new(Position.X + p.X * cos - p.Y * sin, Position.Y + p.X * sin + p.Y * cos, 0);
        }
    }
}
