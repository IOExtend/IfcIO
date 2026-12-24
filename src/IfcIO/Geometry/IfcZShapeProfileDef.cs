namespace IfcIO.Geometry;

/// <summary>A Z-section with opposite flanges and optional root fillets, centred on its bounding box.</summary>
public sealed class IfcZShapeProfileDef : IfcProfileDef
{
    public double Depth { get; set; }
    /// <summary>Flange length measured from the opposite face of the web, including the web thickness.</summary>
    public double FlangeWidth { get; set; }
    public double WebThickness { get; set; }
    public double FlangeThickness { get; set; }
    /// <summary>Radius of both inner web-to-flange corners; null or zero means sharp.</summary>
    public double? FilletRadius { get; set; }
    public IfcVector3 Position { get; set; }
    public double RotationRadians { get; set; }

    public IfcZShapeProfileDef() { }

    public IfcZShapeProfileDef(double depth, double flangeWidth, double webThickness, double flangeThickness,
        IfcVector3? position = null, string? name = null, double rotationRadians = 0)
    {
        Depth = depth;
        FlangeWidth = flangeWidth;
        WebThickness = webThickness;
        FlangeThickness = flangeThickness;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
        RotationRadians = rotationRadians;
    }

    internal bool HasValidDimensions => double.IsFinite(Depth) && double.IsFinite(FlangeWidth) &&
        WebThickness > 0 && WebThickness < FlangeWidth &&
        FlangeThickness > 0 && FlangeThickness < Depth * 0.5;

    internal bool HasValidPlacement => double.IsFinite(Position.X) && double.IsFinite(Position.Y) &&
        double.IsFinite(RotationRadians);

    private double LengthTolerance => 1e-9 * Math.Max(Depth, FlangeWidth);
    private double MaxFilletRadius => Math.Min(FlangeWidth - WebThickness, Depth - FlangeThickness);
    internal bool HasValidFillet => FilletRadius is null or 0 || FilletRadius is double radius &&
        double.IsFinite(radius) && radius > 0 && radius <= MaxFilletRadius + LengthTolerance;
    internal double EffectiveFilletRadius => HasValidFillet && FilletRadius is double radius &&
        Math.Min(radius, MaxFilletRadius) > LengthTolerance ? Math.Min(radius, MaxFilletRadius) : 0;

    internal int FilletTangentMask =>
        (FlangeWidth - WebThickness - EffectiveFilletRadius <= LengthTolerance ? 1 : 0) |
        (Depth - FlangeThickness - EffectiveFilletRadius <= LengthTolerance ? 2 : 0);

    internal double Area => HasValidDimensions && HasValidFillet
        ? WebThickness * Depth + 2 * (FlangeWidth - WebThickness) * FlangeThickness
            + (2 - Math.PI / 2) * EffectiveFilletRadius * EffectiveFilletRadius : 0;
    internal double Perimeter => HasValidDimensions && HasValidFillet
        ? 2 * (Depth + FlangeWidth + (FlangeWidth - WebThickness)) - (4 - Math.PI) * EffectiveFilletRadius : 0;

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        var (sin, cos) = Math.SinCos(RotationRadians);
        return BuildBoundary(segments, (px, py) => new(Position.X + px * cos - py * sin, Position.Y + px * sin + py * cos, 0));
    }

    internal IReadOnlyList<IfcVector3> GetUnplacedBoundaryPoints(int segments) =>
        BuildBoundary(segments, static (px, py) => new(px, py, 0));

    private List<IfcVector3> BuildBoundary(int segments, Func<double, double, IfcVector3> point)
    {
        if (!HasValidDimensions || !HasValidPlacement || !HasValidFillet)
            return [];

        double y = Depth * 0.5, w = WebThickness * 0.5, x = FlangeWidth - w, t = FlangeThickness;

        // IFC defines the upper flange toward negative X and lower flange toward positive X.
        double radius = EffectiveFilletRadius;
        if (radius > 0)
        {
            int perCorner = (Math.Clamp(segments, 8, 1024) + 3) / 4;
            var points = new List<IfcVector3>(8 + 2 * perCorner);
            double lastX = double.NaN, lastY = double.NaN;
            void Add(double px, double py)
            {
                if (Math.Abs(px - lastX) <= LengthTolerance && Math.Abs(py - lastY) <= LengthTolerance) return;
                points.Add(point(px, py));
                (lastX, lastY) = (px, py);
            }

            void Arc(double cx, double cy, double startQuarter)
            {
                for (int i = 0; i <= perCorner; i++)
                {
                    var (arcSin, arcCos) = double.SinCosPi((startQuarter - (double)i / perCorner) * 0.5);
                    Add(cx + radius * arcCos, cy + radius * arcSin);
                }
            }

            Add(-w, -y);
            Add(x, -y);
            Add(x, -y + t);
            Arc(w + radius, -y + t + radius, -1);
            Add(w, y);
            Add(-x, y);
            Add(-x, y - t);
            Arc(-w - radius, y - t - radius, 1);
            if (Math.Abs(lastX + w) <= LengthTolerance && Math.Abs(lastY + y) <= LengthTolerance)
                points.RemoveAt(points.Count - 1);
            return points;
        }

        return
        [
            point(-w, -y), point(x, -y), point(x, -y + t), point(w, -y + t),
            point(w, y), point(-x, y), point(-x, y - t), point(-w, y - t)
        ];
    }
}
