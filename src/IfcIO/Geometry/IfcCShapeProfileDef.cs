namespace IfcIO.Geometry;

/// <summary>A lipped C-channel with constant wall thickness.</summary>
public sealed class IfcCShapeProfileDef : IfcProfileDef
{
    public double Depth { get; set; }
    public double Width { get; set; }
    public double WallThickness { get; set; }
    /// <summary>Overall depth of each return lip measured from the flange face.</summary>
    public double Girth { get; set; }
    /// <summary>Optional bend radius on the inside of the wall; zero retains the outer bend.</summary>
    public double? InternalFilletRadius { get; set; }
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

    private double LengthTolerance => 1e-12 * Math.Min(Width, Depth);
    private double MaxFilletRadius => Math.Min(Math.Min(Width * 0.5, Depth * 0.5), Girth) - WallThickness;
    internal bool HasValidFillet => InternalFilletRadius is null ||
        InternalFilletRadius is double r && double.IsFinite(r) && r >= 0 && r <= MaxFilletRadius + LengthTolerance;
    private double InnerRadius => Math.Min(InternalFilletRadius ?? 0, MaxFilletRadius);
    private double OuterRadius => InnerRadius + WallThickness;

    internal double Area => HasValidDimensions && HasValidFillet
        ? WallThickness * (Depth + 2 * (Width + Girth - 2 * WallThickness)) -
            (InternalFilletRadius.HasValue ? (4 - Math.PI) * WallThickness * (OuterRadius + InnerRadius) : 0)
        : 0;

    internal double Perimeter => HasValidDimensions && HasValidFillet
        ? 4 * (Width + Girth) + 2 * Depth - 6 * WallThickness -
            (InternalFilletRadius.HasValue ? (8 - 2 * Math.PI) * (OuterRadius + InnerRadius) : 0)
        : 0;

    internal override IfcTransform GetPlacementTransform()
    {
        var (sin, cos) = Math.SinCos(RotationRadians);
        return new IfcTransform(new(cos, sin, 0), new(-sin, cos, 0), IfcVector3.UnitZ,
            new(Position.X, Position.Y, 0));
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        var frame = GetPlacementTransform();
        return GetLocalBoundaryPoints(segments).Select(frame.Apply).ToArray();
    }

    internal override IReadOnlyList<IfcVector3> GetLocalBoundaryPoints(int segments = 16) =>
        BuildLocalBoundary(segments, sharp: false);

    // The independent tapered-extrusion compatibility path uses the old sharp outline
    // without changing the parsed radius or the ordinary/scale-only sweep geometry.
    internal IReadOnlyList<IfcVector3> GetSharpBoundaryPoints()
    {
        var frame = GetPlacementTransform();
        return BuildLocalBoundary(16, sharp: true).Select(frame.Apply).ToArray();
    }

    private List<IfcVector3> BuildLocalBoundary(int segments, bool sharp)
    {
        if (!HasValidDimensions || !HasValidPlacement || !HasValidFillet) return [];
        double x = Width * 0.5, y = Depth * 0.5, t = WallThickness;

        // The four inside and outside bend arcs are concentric, with a constant wall thickness.
        if (!sharp && InternalFilletRadius.HasValue)
        {
            double r = InnerRadius, outer = OuterRadius;
            double cx = x - outer, cy = y - outer;
            int perCorner = (Math.Clamp(segments, 64, 1024) + 3) / 4;
            var points = new List<IfcVector3>(8 * (perCorner + 1) + 4);
            void Add(double px, double py)
            {
                if (points.Count > 0 && Math.Abs(points[^1].X - px) <= LengthTolerance &&
                    Math.Abs(points[^1].Y - py) <= LengthTolerance) return;
                points.Add(new(px, py, 0));
            }
            void Arc(double ax, double ay, double radius, int quarter, int direction)
            {
                if (radius <= LengthTolerance) { Add(ax, ay); return; }
                for (int i = 0; i <= perCorner; i++)
                {
                    var (sin, cos) = double.SinCosPi((quarter + direction * (double)i / perCorner) * 0.5);
                    Add(ax + radius * cos, ay + radius * sin);
                }
            }

            Arc(-cx, -cy, outer, -2, 1);
            Arc(cx, -cy, outer, -1, 1);
            Add(x, -y + Girth); Add(x - t, -y + Girth);
            Arc(cx, -cy, r, 0, -1);
            Arc(-cx, -cy, r, -1, -1);
            Arc(-cx, cy, r, 2, -1);
            Arc(cx, cy, r, 1, -1);
            Add(x - t, y - Girth); Add(x, y - Girth);
            Arc(cx, cy, outer, 0, 1);
            Arc(-cx, cy, outer, 1, 1);
            if (Math.Abs(points[0].X - points[^1].X) <= LengthTolerance &&
                Math.Abs(points[0].Y - points[^1].Y) <= LengthTolerance)
                points.RemoveAt(points.Count - 1);
            return points;
        }

        // The web is on the negative-X side; the two lips turn inward on the positive-X side.
        return
        [
            new(-x, -y, 0), new(x, -y, 0), new(x, -y + Girth, 0), new(x - t, -y + Girth, 0),
            new(x - t, -y + t, 0), new(-x + t, -y + t, 0), new(-x + t, y - t, 0), new(x - t, y - t, 0),
            new(x - t, y - Girth, 0), new(x, y - Girth, 0), new(x, y, 0), new(-x, y, 0)
        ];
    }
}
