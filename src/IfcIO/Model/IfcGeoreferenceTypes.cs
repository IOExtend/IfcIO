using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO.Model;

/// <summary>
/// A projected coordinate reference system, such as a UTM zone, that the model is placed in.
/// Conforms to buildingSMART IFCPROJECTEDCRS (IFC4).
/// </summary>
public sealed class IfcProjectedCrs
{
    /// <summary>Name of the system, for example an EPSG code such as EPSG:32634.</summary>
    public required string Name { get; set; }

    public string? Description { get; set; }

    /// <summary>Geodetic datum, for example WGS84.</summary>
    public string? GeodeticDatum { get; set; }

    /// <summary>Vertical datum that heights are measured from.</summary>
    public string? VerticalDatum { get; set; }

    /// <summary>Map projection, for example UTM.</summary>
    public string? MapProjection { get; set; }

    /// <summary>Zone of the projection, for example 34N.</summary>
    public string? MapZone { get; set; }

    /// <summary>
    /// Explicit unit of the map coordinates, when it matches an <see cref="IfcLengthUnit"/>.
    /// Null also represents an omitted unit or a retained unit outside that enum.
    /// Setting this property replaces any retained unit without rescaling coordinates.
    /// </summary>
    public IfcLengthUnit? MapUnit
    {
        get => _mapUnit;
        set
        {
            _mapUnit = value;
            ImportedMapUnit = null;
        }
    }

    /// <summary>Metres per explicit map unit, including a retained unit outside <see cref="IfcLengthUnit"/>.
    /// Null when the unit is omitted; the CRS definition may supply it.</summary>
    public double? MetresPerMapUnit => ImportedMapUnit?.MetresPerUnit ?? MapUnit?.MetresPerUnit();

    private IfcLengthUnit? _mapUnit;
    internal (ImportedPropertyUnit Unit, double MetresPerUnit)? ImportedMapUnit { get; set; }

    internal IfcProjectedCrs Copy() => (IfcProjectedCrs)MemberwiseClone();
}

/// <summary>
/// Places the model in a projected coordinate reference system. The offsets and axis refer to model coordinates
/// unless <see cref="SourceFrame"/> is set. Conforms to buildingSMART IFCMAPCONVERSION (IFC4).
/// </summary>
public sealed class IfcMapConversion
{
    /// <summary>The coordinate reference system that the model is placed in.</summary>
    public required IfcProjectedCrs TargetCrs { get; set; }

    /// <summary>Easting of the source frame's origin (normally the model origin), in the map unit.</summary>
    public double Eastings { get; set; }

    /// <summary>Northing of the source frame's origin (normally the model origin), in the map unit.</summary>
    public double Northings { get; set; }

    /// <summary>Height of the source frame's origin above the vertical datum, in the map unit.</summary>
    public double OrthogonalHeight { get; set; }

    /// <summary>Easting component of the source frame's x axis on the map; with <see cref="XAxisOrdinate"/> it gives the rotation.</summary>
    public double? XAxisAbscissa { get; set; }

    /// <summary>Northing component of the source frame's x axis on the map.</summary>
    public double? XAxisOrdinate { get; set; }

    /// <summary>Scale from model units to map units, for example a grid scale factor. Unset means 1.</summary>
    public double? Scale { get; set; }

    /// <summary>
    /// Origin (in model units) and unit axes of an imported source frame expressed in model coordinates.
    /// Null when the conversion acts directly on model coordinates. A tilted frame cannot be absorbed
    /// into IFC4's horizontal map rotation; use <see cref="ToMapCoordinates"/> to apply the full conversion.
    /// </summary>
    public (IfcVector3 Origin, IfcVector3 XAxis, IfcVector3 YAxis, IfcVector3 ZAxis)? SourceFrame =>
        Frame.IsExactIdentity ? null : (Frame.Origin, Frame.X, Frame.Y, Frame.Z);

    internal IfcTransform Frame { get; private set; } = IfcTransform.Identity;
    internal IfcTransform? ImportedContext { get; private set; }

    internal void SetImportedContext(IfcTransform context)
    {
        // Geometry import applies the context to resolved IFC placement coordinates. The map
        // anchor is the WCS expressed in those placement coordinates, not the placement origin.
        ImportedContext = context;
        Frame = context.Multiply(context);
    }

    internal void UsePlacementCoordinates(IfcTransform context)
    {
        Frame = context;
        ImportedContext = null;
    }

    /// <summary>Converts a point in model coordinates to the target map coordinates.</summary>
    public IfcVector3 ToMapCoordinates(IfcVector3 point)
    {
        var delta = Delta(point, 1);
        double scale = Scale ?? 1;
        if (scale > 0 && double.IsFinite(scale * 4) && (!double.IsFinite(delta.X) || !double.IsFinite(delta.Y) || !double.IsFinite(delta.Z)))
        {
            // Leave headroom for the subtraction as well as the two rotations. Restore the
            // power of two in the scale so the unscaled delta never needs to be represented.
            return Project(Delta(point, 0.25), scale * 4, Offsets);
        }
        return Project(delta, scale, Offsets);

        IfcVector3 Delta(IfcVector3 position, double factor)
        {
            var anchor = Frame.Origin;
            if (ImportedContext is not { } context
                || (double.IsFinite(anchor.X) && double.IsFinite(anchor.Y) && double.IsFinite(anchor.Z)))
                return position * factor - anchor * factor;
            // Keep the two translations separate when their sum is outside binary64.
            var origin = context.Origin * factor;
            return position * factor - origin - context.ApplyVector(origin);
        }
    }

    internal IfcVector3 Offsets
    {
        get => new(Eastings, Northings, OrthogonalHeight);
        set => (Eastings, Northings, OrthogonalHeight) = (value.X, value.Y, value.Z);
    }

    internal (double X, double Y) MapAxis
    {
        get
        {
            double x = XAxisAbscissa ?? (XAxisOrdinate is null ? 1 : 0), y = XAxisOrdinate ?? 0;
            double largest = Math.Max(Math.Abs(x), Math.Abs(y));
            x /= largest;
            y /= largest;
            double length = double.Hypot(x, y);
            return (x / length, y / length);
        }
    }

    private IfcVector3 InSourceAxes(IfcVector3 vector) => new(IfcVector3.Dot(Frame.X, vector),
        IfcVector3.Dot(Frame.Y, vector), IfcVector3.Dot(Frame.Z, vector));

    internal IfcVector3 ToMapVector(IfcVector3 vector) => Project(vector, Scale ?? 1, IfcVector3.Zero);

    private IfcVector3 Project(IfcVector3 vector, double scale, IfcVector3 offsets)
    {
        var (x, y) = MapAxis;
        var rotated = Rotate(vector);
        var projected = ScaleAndOffset(rotated, scale);
        if (scale > 0 && double.IsFinite(scale * 4) && (!double.IsFinite(rotated.X) || !double.IsFinite(rotated.Y) || !double.IsFinite(rotated.Z)))
        {
            // Leave headroom through both rotations, not just the final sum.
            var retry = ScaleAndOffset(Rotate(vector * 0.25), scale * 4);
            return new IfcVector3(double.IsFinite(rotated.X) ? projected.X : retry.X,
                double.IsFinite(rotated.Y) ? projected.Y : retry.Y, double.IsFinite(rotated.Z) ? projected.Z : retry.Z);
        }
        return projected;

        IfcVector3 ScaleAndOffset(IfcVector3 value, double factor) => new(
            Add(value.X, factor, offsets.X), Add(value.Y, factor, offsets.Y), Add(value.Z, factor, offsets.Z));

        static double Add(double value, double factor, double offset)
        {
            double scaled = value * factor;
            // Preserve ordinary rounding; fuse only when an opposing offset could rescue an overflow.
            return double.IsInfinity(scaled) && double.IsFinite(value) && double.IsFinite(factor) && double.IsFinite(offset)
                ? Math.FusedMultiplyAdd(value, factor, offset) : offset + scaled;
        }

        IfcVector3 Rotate(IfcVector3 value)
        {
            var local = InSourceAxes(value);
            return new IfcVector3(x * local.X - y * local.Y, y * local.X + x * local.Y, local.Z);
        }
    }

    // Re-express the same operation in another frame with the same vertical axis.
    internal IfcMapConversion Rebase(IfcTransform frame)
    {
        if (frame == Frame) return this;
        var conversion = (IfcMapConversion)MemberwiseClone();
        conversion.Offsets = ToMapCoordinates(frame.Origin);
        if (Frame.X != frame.X)
        {
            var (x, y) = MapAxis;
            var localX = InSourceAxes(frame.X);
            conversion.XAxisAbscissa = x * localX.X - y * localX.Y;
            conversion.XAxisOrdinate = y * localX.X + x * localX.Y;
        }
        conversion.Frame = frame;
        conversion.ImportedContext = null;
        return conversion;
    }

    internal IfcMapConversion Copy()
    {
        var copy = (IfcMapConversion)MemberwiseClone();
        copy.TargetCrs = TargetCrs.Copy();
        return copy;
    }
}
