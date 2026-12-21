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
    /// <summary>IFC4 bottom flange fillet radius; null when omitted, zero for a sharp flange.</summary>
    public double? BottomFlangeFilletRadius { get; set; }
    /// <summary>IFC4 top flange fillet radius; null when omitted, zero for a sharp flange.</summary>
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

    internal bool HasSharpFlangeModifiers =>
        IsSharp(BottomFlangeFilletRadius) && IsSharp(TopFlangeFilletRadius) &&
        IsSharp(BottomFlangeEdgeRadius) && IsSharp(BottomFlangeSlope) &&
        IsSharp(TopFlangeEdgeRadius) && IsSharp(TopFlangeSlope);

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

    internal override IReadOnlyList<IfcVector3> GetLocalBoundaryPoints(int segments = 16)
    {
        if (!HasValidDimensions || !HasValidPlacement) return [];
        double b = BottomFlangeWidth / 2, t = TopFlangeWidth / 2;
        double h = OverallDepth / 2, w = WebThickness / 2;
        double lowerWeb = -h + BottomFlangeThickness, upperWeb = h - TopFlangeThickness;
        return
        [
            new(-b, -h, 0), new(b, -h, 0), new(b, lowerWeb, 0), new(w, lowerWeb, 0),
            new(w, upperWeb, 0), new(t, upperWeb, 0), new(t, h, 0), new(-t, h, 0),
            new(-t, upperWeb, 0), new(-w, upperWeb, 0), new(-w, lowerWeb, 0), new(-b, lowerWeb, 0)
        ];
    }
}
