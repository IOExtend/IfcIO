namespace IfcIO.Geometry;

/// <summary>A sharp-cornered T section with a centred web and parallel flange faces.</summary>
public sealed class IfcTShapeProfileDef : IfcProfileDef
{
    public double Depth { get; set; }
    public double FlangeWidth { get; set; }
    public double WebThickness { get; set; }
    public double FlangeThickness { get; set; }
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

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        if (!HasValidDimensions || !HasValidPlacement) return [];
        double x = FlangeWidth * 0.5, y = Depth * 0.5, web = WebThickness * 0.5;
        double bottomOfFlange = y - FlangeThickness;
        var (sin, cos) = Math.SinCos(RotationRadians);
        IfcVector3 Point(double px, double py) => new(Position.X + px * cos - py * sin, Position.Y + px * sin + py * cos, 0);
        // The outer flange is at +Y; the web is symmetric about X = 0.
        return
        [
            Point(-web, -y), Point(web, -y), Point(web, bottomOfFlange), Point(x, bottomOfFlange),
            Point(x, y), Point(-x, y), Point(-x, bottomOfFlange), Point(-web, bottomOfFlange)
        ];
    }
}
