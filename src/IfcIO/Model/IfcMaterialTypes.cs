using System.Diagnostics.CodeAnalysis;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO.Model;

/// <summary>
/// A single layer of material within a multi-layer composite construction (e.g. plaster, insulation, concrete).
/// Conforms to buildingSMART standard IFCMATERIALLAYER.
/// </summary>
public sealed class IfcMaterialLayer
{
    private IfcMaterial _material = null!;
    public required IfcMaterial Material
    {
        get => _material;
        set
        {
            _material = value;
            HasMaterialPlaceholder = false;
            MaterialOmitted = false;
        }
    }
    // The public layer API expects a material even for a gap imported without one. An edited one is a real material.
    private bool _hasMaterialPlaceholder;
    internal bool HasMaterialPlaceholder
    {
        get => _hasMaterialPlaceholder && _material is { Name: PlaceholderName, Category: null, R: 0.8, G: 0.8, B: 0.8, Alpha: 1.0 };
        set => _hasMaterialPlaceholder = value;
    }
    internal bool MaterialOmitted { get; set; }
    internal const string PlaceholderName = "DefaultMaterial";
    public double LayerThickness { get; set; }
    private bool _isVentilated;
    public bool IsVentilated
    {
        get => _isVentilated;
        set
        {
            _isVentilated = value;
            RetainedVentilationToken = null;
        }
    }
    // UNKNOWN and omission both project to false, but neither means FALSE in STEP.
    internal string? RetainedVentilationToken { get; set; }
    internal (string Direction, double Start, double End)? EdgeOffsets { get; set; }
    public int? Priority { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Category { get; set; }

    public IfcMaterialLayer() { }

    [SetsRequiredMembers]
    public IfcMaterialLayer(IfcMaterial material, double thickness, bool isVentilated = false, string? name = null)
    {
        Material = material ?? throw new ArgumentNullException(nameof(material));
        LayerThickness = thickness;
        IsVentilated = isVentilated;
        Name = name;
    }
}

/// <summary>
/// An ordered sequence of material layers forming a composite wall, slab, or roof.
/// Conforms to buildingSMART standard IFCMATERIALLAYERSET.
/// </summary>
public sealed class IfcMaterialLayerSet
{
    internal List<int>? UnsupportedMemberIds { get; set; }
    internal List<IfcMaterial>? UnsupportedMemberMaterials { get; set; }
    private string _layerSetName = "Material Layer Set";
    public string LayerSetName
    {
        get => _layerSetName;
        set
        {
            _layerSetName = value;
            LayerSetNameOmitted = false;
        }
    }
    // Keep the public display name without writing it into an omitted IFC field.
    internal bool LayerSetNameOmitted { get; set; } = true;
    internal string? AssignedLayerSetName => LayerSetNameOmitted ? null : LayerSetName;
    public string? Description { get; set; }
    public List<IfcMaterialLayer> Layers { get; } = [];

    public double TotalThickness => Layers.Sum(l => l.LayerThickness);

    internal bool RequiresMaterialList(IfcSchema schema) => schema == IfcSchema.Ifc2x3 &&
        Layers.Any(layer => !double.IsFinite(layer.LayerThickness) || layer.LayerThickness <= 0);

    public IfcMaterialLayerSet() { }

    public IfcMaterialLayerSet(string layerSetName, IEnumerable<IfcMaterialLayer>? layers = null)
    {
        LayerSetName = layerSetName;
        if (layers is not null)
        {
            Layers.AddRange(layers);
        }
    }

    public IfcMaterialLayer AddLayer(IfcMaterial material, double thickness, bool isVentilated = false, string? name = null)
    {
        var layer = new IfcMaterialLayer(material, thickness, isVentilated, name);
        Layers.Add(layer);
        return layer;
    }
}

/// <summary>
/// Specifies how a material layer set is positioned and oriented relative to a host element reference axis.
/// Conforms to buildingSMART standard IFCMATERIALLAYERSETUSAGE.
/// </summary>
public sealed class IfcMaterialLayerSetUsage
{
    public required IfcMaterialLayerSet ForLayerSet { get; set; }
    internal double? ReferenceExtent { get; set; }
    internal string? LengthNormalizationWarning { get; set; }
    // A bare set has no alignment, even though the public API exposes it through this wrapper.
    internal bool IsBareSet { get; set; }
    private string _layerSetDirection = ".AXIS2.";
    private string _directionSense = ".POSITIVE.";
    private double _offsetFromReferenceLine;
    public string LayerSetDirection
    {
        get => _layerSetDirection;
        set { if (_layerSetDirection != value) IsBareSet = false; _layerSetDirection = value; }
    }
    public string DirectionSense
    {
        get => _directionSense;
        set { if (_directionSense != value) IsBareSet = false; _directionSense = value; }
    }
    public double OffsetFromReferenceLine
    {
        get => _offsetFromReferenceLine;
        set { if (_offsetFromReferenceLine != value) IsBareSet = false; _offsetFromReferenceLine = value; }
    }

    public IfcMaterialLayerSetUsage() { }

    [SetsRequiredMembers]
    public IfcMaterialLayerSetUsage(
        IfcMaterialLayerSet layerSet,
        double offsetFromReferenceLine = 0.0,
        string layerSetDirection = ".AXIS2.",
        string directionSense = ".POSITIVE.")
    {
        ForLayerSet = layerSet ?? throw new ArgumentNullException(nameof(layerSet));
        OffsetFromReferenceLine = offsetFromReferenceLine;
        LayerSetDirection = layerSetDirection;
        DirectionSense = directionSense;
    }
}

/// <summary>
/// Associates a material with a parameterized 2D profile (e.g. steel grade S355 assigned to HEA 200 profile).
/// Conforms to buildingSMART standard IFCMATERIALPROFILE.
/// </summary>
public sealed class IfcMaterialProfile
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Category { get; set; }
    public int? Priority { get; set; }
    public IfcMaterial? Material { get; set; }
    private IfcProfileDef _profile = null!;
    public required IfcProfileDef Profile
    {
        get => _profile;
        set
        {
            if (!ReferenceEquals(_profile, value))
            {
                ProfileXAxis = null;
                IsCurveProfile = false;
            }
            _profile = value;
        }
    }
    // Some profile classes store only the offset; their parsed X axis is separate.
    internal IfcVector3? ProfileXAxis { get; set; }
    internal bool IsCurveProfile { get; set; }
    internal int? OmittedPrioritySourceId { get; set; }

    public IfcMaterialProfile() { }

    [SetsRequiredMembers]
    public IfcMaterialProfile(IfcProfileDef profile, IfcMaterial? material = null, string? name = null)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        Material = material;
        Name = name;
    }
}

/// <summary>
/// A collection of material profiles forming a structural member cross-section.
/// Conforms to buildingSMART standard IFCMATERIALPROFILESET.
/// </summary>
public sealed class IfcMaterialProfileSet
{
    internal int? UnsupportedMemberId { get; set; }
    // IDS needs these labels even when there is no writable profile geometry.
    internal List<(IfcMaterial? Material, string? Name, string? Category)> UnsupportedMemberMaterials { get; } = [];
    public string Name { get; set; } = "Material Profile Set";
    public string? Description { get; set; }
    public List<IfcMaterialProfile> MaterialProfiles { get; } = [];
    internal CompositeSection? CompositeProfile { get; set; }
    internal bool OmittedCompositeProfile { get; set; }

    internal sealed record CompositeSection(string? Name, string? Label, (object Scope, int Id)[] Profiles, bool IsCurveProfile);

    public IfcMaterialProfileSet() { }

    public IfcMaterialProfileSet(string name, IEnumerable<IfcMaterialProfile>? profiles = null)
    {
        Name = name;
        if (profiles is not null)
        {
            MaterialProfiles.AddRange(profiles);
        }
    }

    public IfcMaterialProfile AddProfile(IfcProfileDef profile, IfcMaterial? material = null, string? name = null)
    {
        var mp = new IfcMaterialProfile(profile, material, name);
        MaterialProfiles.Add(mp);
        return mp;
    }
}

/// <summary>
/// Specifies the positioning alignment (cardinal point) of a material profile set along an element axis.
/// Conforms to buildingSMART standard IFCMATERIALPROFILESETUSAGE.
/// </summary>
public sealed class IfcMaterialProfileSetUsage
{
    public required IfcMaterialProfileSet ForProfileSet { get; set; }
    internal bool IsBareSet { get; set; }
    public double? ReferenceExtent { get; set; }
    internal string? LengthNormalizationWarning { get; set; }
    // The public default is not an explicit alignment in an imported usage.
    internal bool CardinalPointOmitted { get; set; }
    internal int? StoredCardinalPoint
    {
        get => CardinalPointOmitted ? null : _cardinalPoint;
        set { _cardinalPoint = value ?? 5; CardinalPointOmitted = !value.HasValue; }
    }
    private int _cardinalPoint = 5;

    /// <summary>
    /// Cardinal point alignment (1 = bottom-left, 5 = centroid/center, 8 = top-center, etc., 1..9).
    /// </summary>
    public int CardinalPoint
    {
        get => _cardinalPoint;
        set { _cardinalPoint = value; CardinalPointOmitted = false; IsBareSet = false; }
    }

    public IfcMaterialProfileSetUsage() { }

    [SetsRequiredMembers]
    public IfcMaterialProfileSetUsage(IfcMaterialProfileSet profileSet, int cardinalPoint = 5)
    {
        ForProfileSet = profileSet ?? throw new ArgumentNullException(nameof(profileSet));
        CardinalPoint = cardinalPoint;
    }
}

/// <summary>
/// One material of a constituent set, with the share of the element it makes up. Conforms to buildingSMART standard
/// IFCMATERIALCONSTITUENT.
/// </summary>
public sealed class IfcMaterialConstituent
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public required IfcMaterial Material { get; set; }
    private double? _fraction;
    // An imported fraction outside 0..1 is omitted, but the next save reports it.
    internal bool InvalidFractionOmitted { get; set; }
    /// <summary>The share of the element made of this material, from 0 to 1.</summary>
    public double? Fraction
    {
        get => _fraction;
        set
        {
            _fraction = value;
            InvalidFractionOmitted = false;
        }
    }
    /// <summary>The part of the element the material is used for, such as <c>Frame</c> or <c>Glazing</c>.</summary>
    public string? Category { get; set; }
}

/// <summary>
/// The materials of an element made of several, such as a window's frame and glazing. Conforms to buildingSMART
/// standard IFCMATERIALCONSTITUENTSET. Nonempty sets are written as IFCMATERIALLIST in IFC2X3.
/// </summary>
public sealed class IfcMaterialConstituentSet
{
    internal bool FromTaperedProfileUsage { get; init; }
    // Names and categories of the profiles without a material: IDS needs them, a constituent cannot be written without one.
    internal List<(string? Name, string? Category)> ProfileLabelsWithoutMaterial { get; } = [];
    public string? Name { get; set; }
    public string? Description { get; set; }
    public List<IfcMaterialConstituent> Constituents { get; } = [];
}
