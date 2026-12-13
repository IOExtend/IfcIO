namespace IfcIO.Geometry;

/// <summary>A parameterized rectangular hollow section with square corners and uniform wall thickness.</summary>
public sealed class IfcRectangleHollowProfileDef : IfcProfileDef
{
    public double XDim { get; set; }
    public double YDim { get; set; }
    public double WallThickness { get; set; }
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

    internal bool HasValidDimensions => double.IsFinite(XDim) && double.IsFinite(YDim) &&
        WallThickness > 0 && WallThickness < Math.Min(XDim, YDim) * 0.5;

    internal bool HasValidPlacement => double.IsFinite(Position.X) && double.IsFinite(Position.Y) &&
        double.IsFinite(RotationRadians);

    /// <summary>Returns the exterior profile vertices; the extrusion also uses the interior loop.</summary>
    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        if (!HasValidDimensions || !HasValidPlacement) return [];
        var points = Boundary(XDim * 0.5, YDim * 0.5);
        PlaceBoundary(points);
        return points;
    }

    internal IfcArbitraryProfileDefWithVoids.Cap? TriangulateCap()
    {
        if (!HasValidDimensions || !HasValidPlacement) return null;
        double hx = XDim * 0.5, hy = YDim * 0.5;
        // Triangulate at the local origin, then place the section. This avoids cancellation in
        // area/edge predicates when the centre is far from the swept area's local origin.
        var cap = IfcArbitraryProfileDefWithVoids.TriangulateCap(
            Boundary(hx, hy), [Boundary(hx - WallThickness, hy - WallThickness)]);
        if (cap is not null) PlaceBoundary(cap.Vertices);
        return cap;
    }

    private static IfcVector3[] Boundary(double hx, double hy) =>
        [new(-hx, -hy, 0), new(hx, -hy, 0), new(hx, hy, 0), new(-hx, hy, 0)];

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
