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
    /// Unit of the map coordinates of <see cref="IfcMapConversion"/>. Null means the model's
    /// <see cref="IfcModel.LengthUnit"/>.
    /// </summary>
    public IfcLengthUnit? MapUnit { get; set; }

    internal IfcProjectedCrs Copy() => (IfcProjectedCrs)MemberwiseClone();
}

/// <summary>
/// Places the model's coordinate system in a projected coordinate reference system: the map coordinates of the model's
/// origin, the direction of its x axis on the map and its scale. Conforms to buildingSMART IFCMAPCONVERSION (IFC4).
/// </summary>
public sealed class IfcMapConversion
{
    /// <summary>The coordinate reference system that the model is placed in.</summary>
    public required IfcProjectedCrs TargetCrs { get; set; }

    /// <summary>Easting of the model's origin, in the map unit.</summary>
    public double Eastings { get; set; }

    /// <summary>Northing of the model's origin, in the map unit.</summary>
    public double Northings { get; set; }

    /// <summary>Height of the model's origin above the vertical datum, in the map unit.</summary>
    public double OrthogonalHeight { get; set; }

    /// <summary>Easting component of the model's x axis on the map; with <see cref="XAxisOrdinate"/> it gives the rotation.</summary>
    public double? XAxisAbscissa { get; set; }

    /// <summary>Northing component of the model's x axis on the map.</summary>
    public double? XAxisOrdinate { get; set; }

    /// <summary>Scale from model units to map units, for example a grid scale factor. Unset means 1.</summary>
    public double? Scale { get; set; }

    internal IfcMapConversion Copy()
    {
        var copy = (IfcMapConversion)MemberwiseClone();
        copy.TargetCrs = TargetCrs.Copy();
        return copy;
    }
}
