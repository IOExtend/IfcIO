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
    /// <summary>The edition's effective date as an ISO 8601 date. IFC2x3 stores it as an IfcCalendarDate.</summary>
    public string? EditionDate { get; set; }
    /// <summary>The system description, available in IFC4.</summary>
    public string? Description { get; set; }
    /// <summary>The system URI, available in IFC4.</summary>
    public string? Location { get; set; }
    /// <summary>The ordered facet delimiters, available in IFC4.</summary>
    public List<string> ReferenceTokens { get; } = [];
}

/// <summary>
/// An association with a classification item, an entire IFC4 system, or an IFC2x3 notation.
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
    /// <summary>The item's sorting key, available in IFC4.</summary>
    public string? Sort { get; set; }
    /// <summary>True when the association points to the IFC4 system itself instead of an item.</summary>
    public bool IsSystemAssociation { get; set; }
    /// <summary>The facets of an IFC2x3 IfcClassificationNotation, or null for other associations.</summary>
    public IReadOnlyList<string>? NotationFacets { get; set; }
    internal bool HasInModelNotationItems { get; init; }

    private IfcClassification? _classification;
    private IfcClassificationReference? _parentReference;

    /// <summary>The immediate IFC4 parent item, if any. Setting a parent replaces a direct system link.</summary>
    public IfcClassificationReference? ParentReference
    {
        get => _parentReference;
        set
        {
            _parentReference = value;
            if (value is not null) _classification = null;
        }
    }

    /// <summary>The item's system, including one inherited through a parent. Setting it replaces the parent link.</summary>
    public IfcClassification? Classification
    {
        get
        {
            if (_parentReference is null) return _classification;
            var visited = new HashSet<IfcClassificationReference>();
            var reference = this;
            while (reference._parentReference is { } parent)
            {
                if (!visited.Add(reference)) throw new InvalidOperationException("Classification source cycle.");
                reference = parent;
            }
            return reference._classification;
        }
        set
        {
            _parentReference = null;
            _classification = value;
        }
    }
}
