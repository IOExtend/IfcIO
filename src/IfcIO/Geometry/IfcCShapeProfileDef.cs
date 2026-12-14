namespace IfcIO.Geometry;

/// <summary>A sharp-cornered lipped C-channel with constant wall thickness.</summary>
public sealed class IfcCShapeProfileDef : IfcProfileDef
{
    public double Depth { get; set; }
    public double Width { get; set; }
    public double WallThickness { get; set; }
    /// <summary>Overall depth of each return lip measured from the flange face.</summary>
    public double Girth { get; set; }
    public IfcVector3 Position { get; set; }
    /// <summary>Rotation about the profile's bounding-box centre, in radians.</summary>
    public double RotationRadians { get; set; }
    /// <summary>Optional IFC2x3 centre-of-gravity offset toward negative X; not applied to the placement.</summary>
    public double? CentreOfGravityInX { get; set; }

    public IfcCShapeProfileDef() { }

    public IfcCShapeProfileDef(double depth, double width, double wallThickness, double girth,
        IfcVector3? position = null, string? name = null, double rotationRadians = 0)
    {
        Depth = depth;
        Width = width;
        WallThickness = wallThickness;
        Girth = girth;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
        RotationRadians = rotationRadians;
    }

    internal bool HasValidDimensions => double.IsFinite(Depth) && double.IsFinite(Width) &&
        WallThickness > 0 && WallThickness < Width * 0.5 &&
        Girth > WallThickness && Girth < Depth * 0.5;

    internal bool HasValidPlacement => double.IsFinite(Position.X) && double.IsFinite(Position.Y) &&
        double.IsFinite(RotationRadians);

    internal bool HasValidCentre => CentreOfGravityInX is null ||
        CentreOfGravityInX is double offset && double.IsFinite(offset) && offset > 0;

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        if (!HasValidDimensions || !HasValidPlacement) return [];
        double x = Width * 0.5, y = Depth * 0.5, t = WallThickness;
        var (sin, cos) = Math.SinCos(RotationRadians);
        IfcVector3 Point(double px, double py) => new(Position.X + px * cos - py * sin, Position.Y + px * sin + py * cos, 0);
        // The web is on the negative-X side; the two lips turn inward on the positive-X side.
        return
        [
            Point(-x, -y), Point(x, -y), Point(x, -y + Girth), Point(x - t, -y + Girth),
            Point(x - t, -y + t), Point(-x + t, -y + t), Point(-x + t, y - t), Point(x - t, y - t),
            Point(x - t, y - Girth), Point(x, y - Girth), Point(x, y), Point(-x, y)
        ];
    }
}
