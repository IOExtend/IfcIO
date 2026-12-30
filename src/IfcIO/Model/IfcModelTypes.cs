using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO.Model;

/// <summary>
/// A surface material and color definition.
/// </summary>
public sealed class IfcMaterial
{
    public required string Name { get; set; }
    public string? Description { get; set; }
    /// <summary>The optional IFC4 material category.</summary>
    public string? Category { get; set; }
    public double R { get; set; } = 0.8;
    public double G { get; set; } = 0.8;
    public double B { get; set; } = 0.8;
    public double Alpha { get; set; } = 1.0;

    public static IfcMaterial Default { get; } = new() { Name = "Default Material" };
}

/// <summary>
/// A single typed property value.
/// </summary>
public sealed class IfcPropertySingleValue : IfcProperty
{
    // The nominal value with its type and, when imported, the literal and unit it was read with
    internal IfcValue Nominal { get; private init; } = new();

    public string Value { get => Nominal.Value; set => Nominal.Value = value; }

    /// <summary>The IFC type written when the value is created or changed; setting it drops the imported type.</summary>
    public string Type { get => Nominal.Type; set => Nominal.Type = value; }

    // Keep the STEP nominal type for comparisons without changing the existing export representation.
    internal string? ImportedNominalType { get => Nominal.ImportedNominalType; set => Nominal.ImportedNominalType = value; }
    internal string? ImportedStepValue { get => Nominal.ImportedStepValue; set => Nominal.ImportedStepValue = value; }
    internal string? ImportedValue { get => Nominal.ImportedValue; set => Nominal.ImportedValue = value; }
    internal IfcSchema ImportedSchema { get => Nominal.ImportedSchema; set => Nominal.ImportedSchema = value; }
    internal PropertyDecimal? ImportedUnitFactor { get => Nominal.ImportedUnitFactor; set => Nominal.ImportedUnitFactor = value; }
    // The unit of a measure kept with its own unit, written as the property's Unit; null when it was read without one
    internal ImportedPropertyUnit? ImportedUnit { get => Nominal.ImportedUnit; set => Nominal.ImportedUnit = value; }

    internal static IfcPropertySingleValue FromNominal(string name, string? description, IfcValue nominal) =>
        new() { Name = name, Description = description, Nominal = nominal };

    public static IfcPropertySingleValue FromText(string name, string value) =>
        new() { Name = name, Value = value, Type = "IfcText" };

    public static IfcPropertySingleValue FromInt(string name, int value) =>
        new() { Name = name, Value = value.ToString(System.Globalization.CultureInfo.InvariantCulture), Type = "IfcInteger" };

    public static IfcPropertySingleValue FromReal(string name, double value) =>
        new() { Name = name, Value = RealText(value), Type = "IfcReal" };

    // G15 keeps stored values short, but rounds values near double.MaxValue out of range ("1.79769313486232E+308"
    // reads back as infinity); those keep their round-trip text.
    internal static string RealText(double value)
    {
        string text = value.ToString("G15", System.Globalization.CultureInfo.InvariantCulture);
        return double.IsFinite(value) && !double.IsFinite(double.Parse(text, System.Globalization.CultureInfo.InvariantCulture))
            ? value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
            : text;
    }

    public static IfcPropertySingleValue FromBool(string name, bool value) =>
        new() { Name = name, Value = value ? ".T." : ".F.", Type = "IfcBoolean" };

    /// <summary>The value as text.</summary>
    public override string ToString() => Value;

    internal override IfcProperty Clone() => FromNominal(Name, Description, Nominal.Clone());
}

/// <summary>
/// A collection of properties grouped into a named property set.
/// </summary>
public sealed class IfcPropertySet
{
    public string Name { get; set; } = string.Empty;
    /// <summary>
    /// The properties of the set, of any kind. <see cref="GetValue"/> and the <c>Add</c> overloads work with single values.
    /// </summary>
    public List<IfcProperty> Properties { get; } = [];
    internal string? Description { get; set; }
    internal List<string>? OmittedProperties { get; set; }

    public IfcPropertySet() { }

    public IfcPropertySet(string name)
    {
        Name = name;
    }

    public void Add(string name, string value) => Properties.Add(IfcPropertySingleValue.FromText(name, value));
    public void Add(string name, int value) => Properties.Add(IfcPropertySingleValue.FromInt(name, value));
    public void Add(string name, double value) => Properties.Add(IfcPropertySingleValue.FromReal(name, value));
    public void Add(string name, bool value) => Properties.Add(IfcPropertySingleValue.FromBool(name, value));

    /// <summary>The value of the single-value property of that name, or null when there is none.</summary>
    public string? GetValue(string propName) =>
        (Properties.Find(p => p is IfcPropertySingleValue && p.Name.Equals(propName, StringComparison.OrdinalIgnoreCase))
            as IfcPropertySingleValue)?.Value;

    // Sets the text of the single value of that name, keeping its type; a property of another kind with that name is
    // replaced in place by a text value, and a missing one is added
    internal void SetText(string propName, string value)
    {
        int index = Properties.FindIndex(p => p.Name.Equals(propName, StringComparison.OrdinalIgnoreCase));
        if (index < 0) Add(propName, value);
        else if (Properties[index] is IfcPropertySingleValue single)
        {
            // Other elements may hold the same property object, so only this set gets the edited copy
            var edited = (IfcPropertySingleValue)single.Clone();
            edited.Value = value;
            Properties[index] = edited;
        }
        else
        {
            var original = Properties[index];
            var replacement = IfcPropertySingleValue.FromText(original.Name, value);
            replacement.Description = original.Description;
            Properties[index] = replacement;
        }
    }

    /// <summary>The property of that name, of any kind, or null.</summary>
    public IfcProperty? Find(string propName) =>
        Properties.Find(p => p.Name.Equals(propName, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Abstract base class for physical BIM simple quantities (Length, Area, Volume, Count, Weight).
/// Conforms to buildingSMART IFC standard IFCPHYSICALSIMPLEQUANTITY.
/// </summary>
public abstract class IfcPhysicalQuantity
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>Gets the numeric magnitude of this physical simple quantity.</summary>
    public double Value => this switch
    {
        IfcQuantityLength l => l.LengthValue,
        IfcQuantityArea a => a.AreaValue,
        IfcQuantityVolume v => v.VolumeValue,
        IfcQuantityCount c => c.CountValue,
        IfcQuantityWeight w => w.WeightValue,
        _ => 0.0,
    };
}

/// <summary>
/// A physical length quantity (e.g. Height, Width, Length, Perimeter).
/// Conforms to buildingSMART standard IFCQUANTITYLENGTH.
/// </summary>
public sealed class IfcQuantityLength : IfcPhysicalQuantity
{
    public double LengthValue { get; set; }

    public IfcQuantityLength() { }

    public IfcQuantityLength(string name, double value, string? description = null)
    {
        Name = name;
        LengthValue = value;
        Description = description;
    }
}

/// <summary>
/// A physical area quantity (e.g. GrossArea, NetArea, GrossFootprintArea, NetSideArea).
/// Conforms to buildingSMART standard IFCQUANTITYAREA.
/// </summary>
public sealed class IfcQuantityArea : IfcPhysicalQuantity
{
    public double AreaValue { get; set; }

    public IfcQuantityArea() { }

    public IfcQuantityArea(string name, double value, string? description = null)
    {
        Name = name;
        AreaValue = value;
        Description = description;
    }
}

/// <summary>
/// A physical volume quantity (e.g. GrossVolume, NetVolume).
/// Conforms to buildingSMART standard IFCQUANTITYVOLUME.
/// </summary>
public sealed class IfcQuantityVolume : IfcPhysicalQuantity
{
    public double VolumeValue { get; set; }

    public IfcQuantityVolume() { }

    public IfcQuantityVolume(string name, double value, string? description = null)
    {
        Name = name;
        VolumeValue = value;
        Description = description;
    }
}

/// <summary>
/// A physical count quantity (e.g. number of items).
/// Conforms to buildingSMART standard IFCQUANTITYCOUNT.
/// </summary>
public sealed class IfcQuantityCount : IfcPhysicalQuantity
{
    public double CountValue { get; set; }

    public IfcQuantityCount() { }

    public IfcQuantityCount(string name, double value, string? description = null)
    {
        Name = name;
        CountValue = value;
        Description = description;
    }
}

/// <summary>
/// A physical weight quantity (e.g. GrossWeight, NetWeight).
/// Conforms to buildingSMART standard IFCQUANTITYWEIGHT.
/// </summary>
public sealed class IfcQuantityWeight : IfcPhysicalQuantity
{
    public double WeightValue { get; set; }

    public IfcQuantityWeight() { }

    public IfcQuantityWeight(string name, double value, string? description = null)
    {
        Name = name;
        WeightValue = value;
        Description = description;
    }
}

/// <summary>
/// A collection of physical simple quantities associated with an element or element type.
/// Conforms to buildingSMART IFC standard IFCELEMENTQUANTITY.
/// </summary>
public sealed class IfcQuantitySet
{
    public string Name { get; set; } = "BaseQuantities";
    public string? Description { get; set; }
    public string? MethodOfMeasurement { get; set; }
    public List<IfcPhysicalQuantity> Quantities { get; } = [];

    public IfcQuantitySet() { }

    public IfcQuantitySet(string name, string? description = null, string? methodOfMeasurement = null)
    {
        Name = name;
        Description = description;
        MethodOfMeasurement = methodOfMeasurement;
    }

    public void AddLength(string name, double value, string? desc = null) => Quantities.Add(new IfcQuantityLength(name, value, desc));
    public void AddArea(string name, double value, string? desc = null) => Quantities.Add(new IfcQuantityArea(name, value, desc));
    public void AddVolume(string name, double value, string? desc = null) => Quantities.Add(new IfcQuantityVolume(name, value, desc));
    public void AddCount(string name, double value, string? desc = null) => Quantities.Add(new IfcQuantityCount(name, value, desc));
    public void AddWeight(string name, double value, string? desc = null) => Quantities.Add(new IfcQuantityWeight(name, value, desc));

    public double? GetLength(string name) =>
        Quantities.OfType<IfcQuantityLength>().FirstOrDefault(q => q.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.LengthValue;

    public double? GetArea(string name) =>
        Quantities.OfType<IfcQuantityArea>().FirstOrDefault(q => q.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.AreaValue;

    public double? GetVolume(string name) =>
        Quantities.OfType<IfcQuantityVolume>().FirstOrDefault(q => q.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.VolumeValue;

    public double? GetCount(string name) =>
        Quantities.OfType<IfcQuantityCount>().FirstOrDefault(q => q.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.CountValue;

    public double? GetWeight(string name) =>
        Quantities.OfType<IfcQuantityWeight>().FirstOrDefault(q => q.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.WeightValue;
}

/// <summary>
/// Represents a building storey / level.
/// </summary>
public sealed class IfcBuildingStorey
{
    public required string Name { get; set; }
    public double Elevation
    {
        get => _elevation;
        set
        {
            _elevation = value;
            ElevationOmitted = false;
        }
    }
    private double _elevation;
    // The imported storey recorded no Elevation: the property reads 0, which is not a measured height.
    internal bool ElevationOmitted { get; set; }
    internal IfcTransform? ImportedMapPlacement { get; set; }
    internal bool IsSyntheticImportFallback { get; set; }
    public string? GlobalId { get; set; }
    public List<IfcElement> Elements { get; } = [];
    public List<IfcSpace> Spaces { get; } = [];
    internal IfcModel? Model { get; set; }
    private IfcModel? _snapshotModel;
    private List<IfcElement>.Enumerator _elementsSnapshot;
    private List<IfcSpace>.Enumerator _spacesSnapshot;

    internal void SynchronizeIds(IfcModel model)
    {
        // The public lists are mutable. A copied enumerator detects edits, including replacement at
        // the same index, without rescanning every product on normal factory calls.
        if (ReferenceEquals(_snapshotModel, model) && Unchanged(_elementsSnapshot) && Unchanged(_spacesSnapshot)) return;
        foreach (var element in Elements) model.ReserveElementIds(element);
        foreach (var space in Spaces) model.ReserveElementIds(space);
        if (ReferenceEquals(Model, model)) RecordSnapshot(model);
    }

    // Whether this assignment replaces the imported site, building or inherited containment.
    // Another model that also lists the element keeps its own containment.
    internal bool ReplacesImportedContainer(IfcElement element) =>
        element.ImportedContainerStorey?.Model is { } source
        && (Model is null || ReferenceEquals(source, Model))
        && source.Storeys.Contains(this);

    internal void AddExistingElement(IfcElement element)
    {
        bool alreadyHere = false;
        if (ReplacesImportedContainer(element))
        {
            // Reuse or remove the list entry that stood in for the imported containment.
            if (element.ImportedContainerStorey is { } fallback && !ReferenceEquals(fallback, this))
                fallback.Elements.Remove(element);
            alreadyHere = Elements.Contains(element);
            element.ImportedContainer = ImportedSpatialContainer.None;
            element.ImportedContainerStorey = null;
            element.ImportedContainerIsWritten = false;
            element.HasCopiedFillingContainer = false;
        }
        if (Model is { } model)
        {
            SynchronizeIds(model);
            model.ReserveElementIds(element);
        }
        if (!alreadyHere) Elements.Add(element);
        if (Model is not null) RecordSnapshot(Model);
    }

    internal void AddExistingSpace(IfcSpace space)
    {
        if (Model is { } model)
        {
            SynchronizeIds(model);
            model.ReserveElementIds(space);
        }
        Spaces.Add(space);
        if (Model is not null) RecordSnapshot(Model);
    }

    private void RecordSnapshot(IfcModel model)
    {
        _snapshotModel = model;
        _elementsSnapshot = Elements.GetEnumerator();
        _spacesSnapshot = Spaces.GetEnumerator();
    }

    private static bool Unchanged<T>(List<T>.Enumerator snapshot)
    {
        try
        {
            snapshot.MoveNext();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public IfcElement AddWall(string name, IfcMesh? mesh = null, IfcMaterial? material = null) =>
        AddProduct(name, "IFCWALL", mesh, material);

    public IfcElement AddSlab(string name, IfcMesh? mesh = null, IfcMaterial? material = null) =>
        AddProduct(name, "IFCSLAB", mesh, material);

    public IfcElement AddColumn(string name, IfcMesh? mesh = null, IfcMaterial? material = null) =>
        AddProduct(name, "IFCCOLUMN", mesh, material);

    public IfcElement AddBeam(string name, IfcMesh? mesh = null, IfcMaterial? material = null) =>
        AddProduct(name, "IFCBEAM", mesh, material);

    private IfcElement AddProduct(string name, string type, IfcMesh? mesh, IfcMaterial? material)
    {
        int id = Model?.AllocateElementId(this) ??
            checked(1 + Elements.Concat<IfcElement>(Spaces).Select(element => element.Id).Prepend(0).Max());
        var product = new IfcElement { Id = id, Name = name, IfcType = type, Mesh = mesh, Material = material };
        AddExistingElement(product);
        return product;
    }
}

/// <summary>
/// Represents a type definition object (e.g. IFCWALLTYPE, IFCBEAMTYPE, IFCCOLUMNTYPE, IFCSLABTYPE).
/// </summary>
public sealed class IfcTypeProduct
{
    public required string Name { get; set; }
    public string IfcType { get; set; } = "IFCBUILDINGELEMENTPROXYTYPE";
    public string? GlobalId { get; set; }
    public string? Description { get; set; }
    public string? Tag { get; set; }
    public string? ApplicableOccurrence { get; set; }
    public List<IfcPropertySet> PropertySets { get; } = [];
    /// <summary>The classification items the type is associated with (IFCRELASSOCIATESCLASSIFICATION).</summary>
    public List<IfcClassificationReference> Classifications { get; } = [];
    /// <summary>
    /// The material layer set of the type, such as a wall type's build-up; each occurrence refers to it through its own
    /// <see cref="IfcMaterialLayerSetUsage"/> (IFCRELASSOCIATESMATERIAL).
    /// </summary>
    public IfcMaterialLayerSet? MaterialLayerSet { get; set; }
    /// <summary>The material profile set of the type, such as a beam type's section (IFCRELASSOCIATESMATERIAL).</summary>
    public IfcMaterialProfileSet? MaterialProfileSet { get; set; }
    private IfcMaterial? _material;
    /// <summary>The single material of the type, when it has neither a layer set nor a profile set.</summary>
    public IfcMaterial? Material
    {
        get => _material;
        set { _material = value; RetainedMaterialList = null; ImportedMaterialList = null; MaterialConstituentSet = null; }
    }
    internal IReadOnlyList<IfcMaterial>? RetainedMaterialList { get; set; }
    internal IfcMaterialConstituentSet? ImportedMaterialList { get; set; }
    internal IfcMaterialConstituentSet? MaterialConstituentSet { get; set; }

    // The attributes after the eighth, as read, so that a type saved again in its file's schema and entity keeps its
    // predefined type and the other values IfcIO does not model
    internal string? ImportedEntity { get; set; }
    internal IfcSchema? ImportedSchema { get; set; }
    internal string[]? ImportedTail { get; set; }
    internal IReadOnlyDictionary<string, PropertyDecimal?>? ImportedUnitFactors { get; set; }
    internal bool DeclaredInProject { get; set; }
    internal List<string>? OmittedDefinitionData { get; set; }

    internal IfcTypeProduct WithMaterialSets(IfcMaterialLayerSet? layers, IfcMaterialProfileSet? profiles)
    {
        var copy = (IfcTypeProduct)MemberwiseClone();
        copy.MaterialLayerSet = layers;
        copy.MaterialProfileSet = profiles;
        return copy;
    }

    public IfcPropertySet GetOrCreatePropertySet(string name)
    {
        var existing = PropertySets.Find(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;

        var pset = new IfcPropertySet(name);
        PropertySets.Add(pset);
        return pset;
    }
}

internal enum ImportedSpatialContainer
{
    None,
    Site,
    Building,
    Unsupported,
}

internal enum IfcBooleanMeshFallback { None, Complete, Incomplete, PreviewOnly }

/// <summary>
/// Base class for physical BIM elements (Wall, Slab, Column, Beam, Proxy, etc.).
/// </summary>
public class IfcElement
{
    private string? _duplicateIdentity;
    internal string DuplicateIdentity => _duplicateIdentity ??= IfcGuid.NewGuid();

    public required int Id { get; init; }
    public required string Name { get; set; }
    public virtual string? Description { get; set; }
    public string? ObjectType { get; set; }
    public string IfcType { get; set; } = "IFCBUILDINGELEMENTPROXY";
    public string? GlobalId { get; set; }
    public string? Tag { get; set; }
    public string? GridLocation { get; set; }

    // Source containment that cannot be represented by a storey alone, and the storey used in memory. While the
    // element stays there, save restores its site or building if written, or warns about the storey fallback.
    internal ImportedSpatialContainer ImportedContainer { get; set; }
    internal bool ImportedContainerIsWritten { get; set; }
    internal IfcBuildingStorey? ImportedContainerStorey { get; set; }
    // The importer (or copy) listed the element in a storey without an explicit spatial assignment.
    internal bool CanInheritFillingContainer { get; set; }
    // The container is a snapshot that Extract or Merge retained from the host of a filling.
    internal bool HasCopiedFillingContainer { get; set; }

    public IfcTypeProduct? TypeProduct { get; set; }
    private IfcMesh? _mesh;
    private IfcBooleanResult? _booleanResult;
    private Func<bool>? _booleanDisplayState;
    private bool _meshAwaitingBoolean;

    /// <summary>The display mesh. After editing Boolean operands, assign a new mesh to mark it current.</summary>
    public IfcMesh? Mesh
    {
        get => _mesh;
        set
        {
            _mesh = value;
            BooleanPreviewWarning = null;
            _meshAwaitingBoolean = value is not null && _booleanResult is null && Solid is null && RevolvedSolid is null;
            _booleanDisplayState = value is null ? null : _booleanResult?.CaptureDisplayState();
        }
    }
    public IfcExtrudedAreaSolid? Solid { get; set; }
    public IfcRevolvedAreaSolid? RevolvedSolid { get; set; }
    public IfcBooleanResult? BooleanResult
    {
        get => _booleanResult;
        set
        {
            if (ReferenceEquals(_booleanResult, value)) return;
            _booleanResult = value;
            BooleanPreviewWarning = null;
            _booleanDisplayState = _meshAwaitingBoolean ? value?.CaptureDisplayState() : null;
            _meshAwaitingBoolean = false;
        }
    }

    internal bool HasCurrentBooleanDisplay => _booleanDisplayState?.Invoke() == true;

    /// <summary>Why a patch could not fully evaluate the Boolean display mesh; its retained operands are separate.</summary>
    public string? BooleanPreviewWarning { get; private set; }

    internal void SetBooleanDisplay(IfcBooleanResult? boolean, IfcMesh? mesh, bool current, string? warning = null)
    {
        _booleanResult = boolean;
        _mesh = mesh;
        _meshAwaitingBoolean = false;
        _booleanDisplayState = current && mesh is not null ? boolean?.CaptureDisplayState() : null;
        BooleanPreviewWarning = warning;
    }

    // An extract or same-unit merge shares the tree. Do not take a fresh snapshot of an edited tree.
    internal void CopyBooleanDisplayFrom(IfcElement source)
    {
        _booleanResult = source._booleanResult;
        _booleanDisplayState = source._booleanDisplayState;
        _meshAwaitingBoolean = false;
        BooleanPreviewWarning = source.BooleanPreviewWarning;
    }
    internal IfcBooleanMeshFallback BooleanMeshFallback { get; set; }
    // Keep port omissions with the occurrence so extracting it also preserves the diagnostics.
    internal int? UnsupportedPortNestingId { get; set; }
    internal HashSet<string>? UnimportedPortWarnings { get; set; }
    internal void AddUnimportedPortWarning(string warning) => (UnimportedPortWarnings ??= new(StringComparer.Ordinal)).Add(warning);
    private IfcMaterial? _material;
    /// <summary>The assigned material, or the surface style when no material is assigned.</summary>
    public IfcMaterial? Material
    {
        get => _material ?? SurfaceMaterial;
        set
        {
            _material = value;
            RetainedMaterialList = null;
            if (ReferenceEquals(MaterialConstituentSet, ImportedMaterialList) || ReferenceEquals(MaterialConstituentSet, _inheritedMaterial))
                MaterialConstituentSet = null;
            ImportedMaterialList = null;
            if (_inheritedMaterial is IfcMaterial) _inheritedMaterial = null;
        }
    }
    /// <summary>Explicit visual appearance, separate from the assigned construction material.</summary>
    public IfcMaterial? SurfaceMaterial { get; set; }
    internal IfcMaterial? AssignedMaterial => _material;
    // Keep the effective material visible on imported occurrences without writing a second association.
    // Editing a bare usage's alignment or giving it another set makes it an explicit occurrence override.
    private object? _inheritedMaterial;
    private object? _inheritedMaterialSet;
    internal void MarkInheritedMaterial()
    {
        _inheritedMaterial = (object?)MaterialLayerSet ?? (object?)MaterialProfileSet ?? (object?)MaterialConstituentSet ?? _material;
        _inheritedMaterialSet = (object?)MaterialLayerSet?.ForLayerSet ?? MaterialProfileSet?.ForProfileSet;
    }
    internal bool MaterialIsInherited =>
        MaterialLayerSet is { } layers ? layers.IsBareSet && ReferenceEquals(layers, _inheritedMaterial) &&
            ReferenceEquals(layers.ForLayerSet, _inheritedMaterialSet) :
        MaterialProfileSet is { } profiles ? profiles.IsBareSet && profiles.ReferenceExtent is null && ReferenceEquals(profiles, _inheritedMaterial) &&
            ReferenceEquals(profiles.ForProfileSet, _inheritedMaterialSet) :
        MaterialConstituentSet is { } constituents ? ReferenceEquals(constituents, _inheritedMaterial) :
        _material is not null && ReferenceEquals(_material, _inheritedMaterial);
    internal IReadOnlyList<IfcMaterial>? RetainedMaterialList { get; set; }
    internal IfcMaterialConstituentSet? ImportedMaterialList { get; set; }
    public IfcMaterialLayerSetUsage? MaterialLayerSet { get; set; }
    internal List<string>? OmittedMaterialWarnings { get; set; }
    public IfcMaterialProfileSetUsage? MaterialProfileSet { get; set; }
    internal IfcMaterialProfileSetUsage? ActiveMaterialProfileSet => MaterialLayerSet is null ? MaterialProfileSet : null;
    /// <summary>The materials of an element made of several, as IFCMATERIALCONSTITUENTSET or IFCMATERIALLIST.</summary>
    public IfcMaterialConstituentSet? MaterialConstituentSet { get; set; }

    internal IfcMaterialConstituentSet? GetActiveMaterialConstituentSet(IfcSchema schema) =>
        MaterialLayerSet is null && MaterialProfileSet is null &&
        MaterialConstituentSet is { } set && (schema != IfcSchema.Ifc2x3 || set.Constituents.Count > 0)
            ? set : null;

    public List<IfcDistributionPort> Ports { get; } = [];
    public List<IfcPropertySet> PropertySets { get; } = [];
    public List<IfcQuantitySet> QuantitySets { get; } = [];
    public List<IfcOpeningElement> Openings { get; } = [];
    /// <summary>The classification items the element is associated with (IFCRELASSOCIATESCLASSIFICATION).</summary>
    public List<IfcClassificationReference> Classifications { get; } = [];

    // The attributes after Tag, as read, so that an element saved again in its file's schema and entity keeps its
    // predefined type and the other values IfcIO does not model
    internal string? ImportedEntity { get; set; }
    internal IfcSchema? ImportedSchema { get; set; }
    internal string? ImportedTail { get; set; }
    // A door's or window's operation would read along different axes after the writer flattens the placement.
    internal bool ImportedLocalAxesChanged { get; set; }
    // A negative scale mirrors the body, but not the world axes the writer places it on.
    internal bool LocalAxesMirrored { get; set; }
    // The imported usage whose offset is measured from a placement that the writer does not keep.
    internal IfcMaterialLayerSetUsage? LayerUsageWithLostPlanes { get; set; }

    // Openings and their hosts keep the base sweep resolution: cuts are slow and leave slivers between finer facets.
    internal bool TakesPartInCut => this is IfcOpeningElement || Openings.Count > 0;

    /// <summary>
    /// Gets the polygon mesh representation of the element, either explicitly assigned or generated on demand from its parametric solid or CSG boolean operation.
    /// </summary>
    public IfcMesh? GetEffectiveMesh() => Mesh ?? BooleanResult?.ToMesh() ?? Solid?.ToMesh() ?? RevolvedSolid?.ToMesh();

    /// <summary>
    /// Gets the effective mesh with the bodies of <see cref="Openings"/> subtracted, as IFC defines the shape of an
    /// element with voids. <see cref="GetEffectiveMesh"/> and the stored body stay uncut.
    /// </summary>
    /// <param name="uncutOpenings">
    /// The number of openings left uncut: openings without a body, and overlapping openings whose cut fails
    /// because of an open mesh, inconsistent winding, overlapping bounds of opposite-wound shell groups, or
    /// the face limit. Openings that do not overlap the element are not counted.
    /// </param>
    /// <returns>
    /// The cut mesh in the same coordinates as the effective mesh, the effective mesh itself when nothing was cut, or
    /// null when the element has no geometry. Cut faces are split along the openings' planes.
    /// </returns>
    public IfcMesh? GetCutMesh(out int uncutOpenings)
    {
        uncutOpenings = 0;
        var mesh = GetEffectiveMesh();
        if (mesh is null || Openings.Count == 0) return mesh;

        var cutters = new List<IfcMesh>(Openings.Count);
        foreach (var opening in Openings)
        {
            if (opening.GetEffectiveMesh() is { Indices.Count: > 0 } body) cutters.Add(body);
            else uncutOpenings++;
        }
        if (cutters.Count == 0) return mesh;

        var cut = IfcMeshBoolean.Subtract(mesh, cutters, out int failed);
        uncutOpenings += failed;
        return cut;
    }

    /// <summary>Gets the appearance of the element. An explicit style takes precedence over the material.</summary>
    public IfcMaterial? GetEffectiveMaterial()
    {
        if ((SurfaceMaterial ?? _material) is { } material) return material;
        if (MaterialLayerSet?.ForLayerSet.Layers is { Count: 1 } layers) return layers[0].Material;
        if (MaterialProfileSet?.ForProfileSet.MaterialProfiles is { Count: 1 } profiles) return profiles[0].Material;
        return null;
    }

    public IfcPropertySet GetOrCreatePropertySet(string name)
    {
        var existing = PropertySets.Find(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;

        var pset = new IfcPropertySet(name);
        PropertySets.Add(pset);
        return pset;
    }

    public IfcQuantitySet GetOrCreateQuantitySet(string name)
    {
        var existing = QuantitySets.Find(q => q.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;

        var qset = new IfcQuantitySet(name);
        QuantitySets.Add(qset);
        return qset;
    }

    /// <summary>
    /// Evaluates whether this element matches an IfcOpenShell-style selector query string.
    /// </summary>
    public bool Matches(string selectorQuery, IfcModel? model = null) =>
        Query.IfcSelector.Parse(selectorQuery).Matches(this, model);
}

/// <summary>
/// Represents a void or opening in a building element (such as a wall or slab cutout),
/// conforming to buildingSMART standard IFCOPENINGELEMENT.
/// </summary>
public sealed class IfcOpeningElement : IfcElement
{
    private IfcElement? _filling;

    /// <summary>
    /// An optional filling element (e.g. Window or Door) installed inside this opening.
    /// Maps to buildingSMART IFCRELFILLSELEMENT. Assigning a filling replaces any containment
    /// retained when copying that filling from the element whose opening it filled.
    /// </summary>
    public IfcElement? Filling
    {
        get => _filling;
        set
        {
            _filling = value;
            if (value is not { HasCopiedFillingContainer: true }) return;
            value.HasCopiedFillingContainer = false;
            value.ImportedContainer = ImportedSpatialContainer.None;
            value.ImportedContainerIsWritten = false;
        }
    }

    public IfcOpeningElement()
    {
        IfcType = "IFCOPENINGELEMENT";
    }
}

/// <summary>
/// Physical or virtual space boundary definition.
/// </summary>
public enum IfcPhysicalOrVirtual
{
    Physical,
    Virtual,
    NotDefined
}

/// <summary>
/// Internal or external space boundary classification.
/// </summary>
public enum IfcInternalOrExternal
{
    Internal,
    External,
    NotDefined
}

/// <summary>
/// Connects a space to an enclosing physical element (wall, slab, column) or virtual boundary.
/// Conforms to buildingSMART standard IFCRELSPACEBOUNDARY.
/// </summary>
public sealed class IfcSpaceBoundary
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public IfcPhysicalOrVirtual PhysicalOrVirtual { get; set; } = IfcPhysicalOrVirtual.Physical;
    private IfcInternalOrExternal _internalOrExternal = IfcInternalOrExternal.Internal;

    /// <summary>Whether this boundary is internal or external. Setting this value replaces any more specific imported IFC4 classification.</summary>
    public IfcInternalOrExternal InternalOrExternal
    {
        get => _internalOrExternal;
        set
        {
            _internalOrExternal = value;
            ImportedExternalKind = null;
        }
    }
    internal string? ImportedExternalKind { get; set; }
    public IfcElement? RelatedBuildingElement { get; set; }
    public IfcMesh? ConnectionGeometry { get; set; }

    // Source reference for diagnosing a connection geometry that this model cannot round-trip.
    internal int? ImportedConnectionGeometryId { get; set; }

    // A delimiter that was not imported as a storey element. Several boundaries can share the same instance.
    internal IfcVirtualBoundaryTarget? ImportedVirtualTarget { get; set; }
}

internal sealed record IfcVirtualBoundaryTarget(string GlobalId, string? Name, string? Description, string? ObjectType, string? Tag);

/// <summary>
/// Represents an enclosed space, room, or zone within a building,
/// conforming to buildingSMART standard IFCSPACE.
/// </summary>
public sealed class IfcSpace : IfcElement
{
    public string? LongName { get; set; }
    public string? SpaceNumber { get; set; }
    // The existing space API stores the IFC Description attribute as SpaceNumber.
    public override string? Description { get => SpaceNumber; set => SpaceNumber = value; }
    private IfcInternalOrExternal _interiorOrExteriorSpace = IfcInternalOrExternal.Internal;

    /// <summary>Whether the space is internal or external. Setting it, even to its current value, replaces an IFC4
    /// space type that the three values cannot express.</summary>
    public IfcInternalOrExternal InteriorOrExteriorSpace
    {
        get => _interiorOrExteriorSpace;
        set
        {
            _interiorOrExteriorSpace = value;
            ImportedIfc4PredefinedType = null;
        }
    }

    /// <summary>The IFC4 <c>PredefinedType</c> as an IFC4 file gave it, <c>$</c> included.
    /// Saved as IFC4 before <see cref="InteriorOrExteriorSpace"/> is set, the space
    /// keeps the type, such as <c>.GFA.</c>, which the three values cannot express.</summary>
    internal string? ImportedIfc4PredefinedType { get; set; }

    public double GrossFloorArea { get; set; }
    public double NetFloorArea { get; set; }
    public double GrossPerimeter { get; set; }
    public double Height { get; set; } = 3.0;
    public double GrossVolume { get; set; }
    public List<IfcSpaceBoundary> Boundaries { get; } = [];
    internal List<string>? OmittedBoundaryWarnings { get; set; }

    public IfcSpace()
    {
        IfcType = "IFCSPACE";
    }
}

/// <summary>
/// An arbitrary logical grouping of building elements,
/// conforming to buildingSMART standard IFCGROUP.
/// </summary>
public class IfcGroup
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? GlobalId { get; set; }
    public List<IfcElement> Elements { get; } = [];
    public List<IfcPropertySet> PropertySets { get; } = [];
    internal IReadOnlyList<string>? OmittedQuantitySetNames { get; set; }

    public IfcGroup() { }

    public IfcGroup(string name, string? description = null)
    {
        Name = name;
        Description = description;
    }

    public IfcPropertySet GetOrCreatePropertySet(string name)
    {
        var existing = PropertySets.Find(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;
        var pset = new IfcPropertySet(name);
        PropertySets.Add(pset);
        return pset;
    }
}

/// <summary>
/// A functional building system grouping elements (e.g. HVAC, Piping, Electrical, FireProtection),
/// conforming to buildingSMART standard IFCSYSTEM (or IFCDISTRIBUTIONSYSTEM in IFC4).
/// </summary>
public sealed class IfcSystem : IfcGroup
{
    public string SystemType { get; set; } = "HVAC";
    public string? PredefinedType { get; set; }

    public IfcSystem() { }

    public IfcSystem(string name, string systemType = "HVAC") : base(name)
    {
        SystemType = systemType;
    }
}

/// <summary>
/// A spatial group of spaces sharing common thermal, acoustic, fire safety, or security properties.
/// Conforms to buildingSMART standard IFCZONE.
/// </summary>
public sealed class IfcZone : IfcGroup
{
    public string? ZoneType { get; set; }
    public List<IfcSpace> Spaces { get; } = [];

    public IfcZone() { }

    public IfcZone(string name, string? zoneType = null) : base(name)
    {
        ZoneType = zoneType;
    }

    public void AddSpace(IfcSpace space)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (!Spaces.Contains(space))
        {
            Spaces.Add(space);
        }
    }
}
