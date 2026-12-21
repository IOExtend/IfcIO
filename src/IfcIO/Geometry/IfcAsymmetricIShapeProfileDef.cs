namespace IfcIO.Geometry;

/// <summary>An I section with a centred web, unequal flanges and sharp corners.</summary>
public sealed class IfcAsymmetricIShapeProfileDef : IfcProfileDef
{
    public double BottomFlangeWidth { get; set; }
    public double TopFlangeWidth { get; set; }
    public double OverallDepth { get; set; }
    public double WebThickness { get; set; }
    public double BottomFlangeThickness { get; set; }
    public double TopFlangeThickness { get; set; }
    /// <summary>The bounding-box centre in the swept solid's profile plane.</summary>
    public IfcVector3 Position { get; set; }
    /// <summary>Rotation about the profile centre, in radians.</summary>
    public double RotationRadians { get; set; }
    /// <summary>Optional IFC2x3 centre-of-gravity offset, independent of placement.</summary>
    public double? CentreOfGravityInY { get; set; }

    internal double OverallWidth => Math.Max(BottomFlangeWidth, TopFlangeWidth);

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

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        if (!HasValidDimensions || !HasValidPlacement) return [];
        double b = BottomFlangeWidth / 2, t = TopFlangeWidth / 2;
        double h = OverallDepth / 2, w = WebThickness / 2;
        double lowerWeb = -h + BottomFlangeThickness, upperWeb = h - TopFlangeThickness;
        var (sin, cos) = Math.SinCos(RotationRadians);
        IfcVector3 Point(double x, double y) => new(Position.X + (x * cos - y * sin), Position.Y + (x * sin + y * cos), 0);
        return
        [
            Point(-b, -h), Point(b, -h), Point(b, lowerWeb), Point(w, lowerWeb),
            Point(w, upperWeb), Point(t, upperWeb), Point(t, h), Point(-t, h),
            Point(-t, upperWeb), Point(-w, upperWeb), Point(-w, lowerWeb), Point(-b, lowerWeb)
        ];
    }
}
