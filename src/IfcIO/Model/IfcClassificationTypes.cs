namespace IfcIO.Model;

/// <summary>
/// A classification system, such as Uniclass 2015 or OmniClass, conforming to buildingSMART IFCCLASSIFICATION.
/// </summary>
public sealed class IfcClassification
{
    /// <summary>The name of the system, such as <c>Uniclass</c>.</summary>
    public required string Name { get; set; }
    /// <summary>The organisation that publishes the system.</summary>
    public string? Source { get; set; }
    public string? Edition { get; set; }
}

/// <summary>
/// A reference to an item of a classification system, such as Uniclass <c>EF_25_10</c> for walls, conforming to
/// buildingSMART IFCCLASSIFICATIONREFERENCE.
/// </summary>
public sealed class IfcClassificationReference
{
    /// <summary>The item's code: <c>Identification</c> in IFC4 and <c>ItemReference</c> in IFC2X3.</summary>
    public string? Identification { get; set; }
    public string? Name { get; set; }
    /// <summary>Where the item is described, such as a URL.</summary>
    public string? Location { get; set; }
    /// <summary>A description of the item; IFC2X3 has no place for it.</summary>
    public string? Description { get; set; }
    /// <summary>The system the item belongs to.</summary>
    public IfcClassification? Classification { get; set; }
}
