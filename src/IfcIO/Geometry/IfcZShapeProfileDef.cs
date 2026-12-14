namespace IfcIO.Geometry;

/// <summary>A sharp-cornered Z-section centred on its bounding box.</summary>
public sealed class IfcZShapeProfileDef : IfcProfileDef
{
    public double Depth { get; set; }
    /// <summary>Flange length measured from the opposite face of the web, including the web thickness.</summary>
    public double FlangeWidth { get; set; }
    public double WebThickness { get; set; }
    public double FlangeThickness { get; set; }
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

    internal double Area => HasValidDimensions
        ? WebThickness * Depth + 2 * (FlangeWidth - WebThickness) * FlangeThickness : 0;
    internal double Perimeter => HasValidDimensions
        ? 2 * (Depth + FlangeWidth + (FlangeWidth - WebThickness)) : 0;

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        if (!HasValidDimensions || !HasValidPlacement)
            return [];

        double y = Depth * 0.5, w = WebThickness * 0.5, x = FlangeWidth - w, t = FlangeThickness;
        var (sin, cos) = Math.SinCos(RotationRadians);
        IfcVector3 Point(double px, double py) => new(Position.X + px * cos - py * sin, Position.Y + px * sin + py * cos, 0);

        // IFC defines the upper flange toward negative X and lower flange toward positive X.
        return
        [
            Point(-w, -y), Point(x, -y), Point(x, -y + t), Point(w, -y + t),
            Point(w, y), Point(-x, y), Point(-x, y - t), Point(-w, y - t)
        ];
    }
}
