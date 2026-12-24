namespace IfcIO.Geometry;

/// <summary>A T section with a centred web, parallel flange faces and optional root fillets.</summary>
public sealed class IfcTShapeProfileDef : IfcProfileDef
{
    public double Depth { get; set; }
    public double FlangeWidth { get; set; }
    public double WebThickness { get; set; }
    public double FlangeThickness { get; set; }
    /// <summary>Radius of both inner web-to-flange corners; null or zero means sharp.</summary>
    public double? FilletRadius { get; set; }
    public IfcVector3 Position { get; set; }
    /// <summary>Rotation about the profile's bounding-box centre, in radians.</summary>
    public double RotationRadians { get; set; }
    /// <summary>Optional IFC2x3 centre-of-gravity offset toward positive Y, independent of the placement.</summary>
    public double? CentreOfGravityInY { get; set; }

    public IfcTShapeProfileDef() { }

    public IfcTShapeProfileDef(double depth, double flangeWidth, double webThickness, double flangeThickness,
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
        WebThickness > 0 && WebThickness < FlangeWidth && FlangeThickness > 0 && FlangeThickness < Depth;

    internal bool HasValidPlacement => double.IsFinite(Position.X) && double.IsFinite(Position.Y) &&
        double.IsFinite(RotationRadians);

    internal bool HasValidCentre => CentreOfGravityInY is null ||
        CentreOfGravityInY is double offset && double.IsFinite(offset) && offset > 0;

    private double LengthTolerance => 1e-9 * Math.Max(Depth, FlangeWidth);
    private double MaxFilletRadius => Math.Min((FlangeWidth - WebThickness) * 0.5, Depth - FlangeThickness);
    internal bool HasValidFillet => FilletRadius is null or 0 || FilletRadius is double radius &&
        double.IsFinite(radius) && radius > 0 && radius <= MaxFilletRadius + LengthTolerance;
    internal double EffectiveFilletRadius => HasValidFillet && FilletRadius is double radius &&
        Math.Min(radius, MaxFilletRadius) > LengthTolerance ? Math.Min(radius, MaxFilletRadius) : 0;

    internal int FilletTangentMask =>
        ((FlangeWidth - WebThickness) * 0.5 - EffectiveFilletRadius <= LengthTolerance ? 1 : 0) |
        (Depth - FlangeThickness - EffectiveFilletRadius <= LengthTolerance ? 2 : 0);

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        var (sin, cos) = Math.SinCos(RotationRadians);
        return BuildBoundary(segments, (px, py) => new(Position.X + px * cos - py * sin, Position.Y + px * sin + py * cos, 0));
    }

    internal IReadOnlyList<IfcVector3> GetUnplacedBoundaryPoints(int segments) =>
        BuildBoundary(segments, static (px, py) => new(px, py, 0));

    private List<IfcVector3> BuildBoundary(int segments, Func<double, double, IfcVector3> point)
    {
        if (!HasValidDimensions || !HasValidPlacement || !HasValidFillet) return [];
        double x = FlangeWidth * 0.5, y = Depth * 0.5, web = WebThickness * 0.5;
        double bottomOfFlange = y - FlangeThickness;
        // The outer flange is at +Y; the web is symmetric about X = 0.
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

            void Arc(double centreX, double startQuarter)
            {
                for (int i = 0; i <= perCorner; i++)
                {
                    var (arcSin, arcCos) = double.SinCosPi((startQuarter - (double)i / perCorner) * 0.5);
                    double px = centreX + radius * arcCos;
                    double py = bottomOfFlange - radius + radius * arcSin;
                    if (i == 0 || i == perCorner)
                    {
                        // Keep the tangent point exactly on the adjacent web or flange edge.
                        if ((i == 0) == (startQuarter == 2))
                            px = Math.CopySign(web, centreX);
                        else
                            py = bottomOfFlange;
                    }
                    Add(px, py);
                }
            }

            Add(-web, -y);
            Add(web, -y);
            Arc(web + radius, 2);
            Add(x, bottomOfFlange);
            Add(x, y);
            Add(-x, y);
            Add(-x, bottomOfFlange);
            Arc(-web - radius, 1);
            // A root at the web tip can end exactly at the first boundary vertex.
            if (Math.Abs(lastX + web) <= LengthTolerance && Math.Abs(lastY + y) <= LengthTolerance)
                points.RemoveAt(points.Count - 1);
            return points;
        }

        return
        [
            point(-web, -y), point(web, -y), point(web, bottomOfFlange), point(x, bottomOfFlange),
            point(x, y), point(-x, y), point(-x, bottomOfFlange), point(-web, bottomOfFlange)
        ];
    }
}
