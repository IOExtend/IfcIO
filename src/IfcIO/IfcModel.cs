using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO;

/// <summary>
/// Top-level in-memory IFC BIM model.
/// Manages spatial hierarchy (Project, Site, Building, Storeys), geometry meshes,
/// materials, property sets, and serialization to ISO 10303-21 STEP physical files (.ifc, .ifczip).
/// </summary>
public sealed partial class IfcModel
{
    private const double DegreeInRadians = 0.017453292519943278;

    // Some STEP readers require the exchange marker at byte zero.
    private static readonly Encoding StepOutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public IfcSchema Schema { get; set; } = IfcSchema.Ifc2x3;
    /// <summary>The exact FILE_SCHEMA identifier of the source file, or null for a new model.</summary>
    public string? SourceSchemaIdentifier { get; internal set; }

    internal bool IsIfc4x3Subset => Schema == IfcSchema.Ifc4x3 || IsIfc4x3Identifier(SourceSchemaIdentifier);
    internal int? UnsupportedPortNestingId { get; set; }
    internal IReadOnlyList<string> UnimportedPortWarnings { get; set; } = [];
    /// <summary>Number of IFC4X3 product representations or ports omitted because their placement is unsupported.</summary>
    public int UnsupportedPlacementCount { get; internal set; }

    /// <summary>Boolean import warnings for skipped operands or operations not evaluated in the mesh.</summary>
    public IReadOnlyList<string> BooleanImportWarnings { get; internal set; } = [];

    /// <summary>Missing representations and unreadable items encountered during import.</summary>
    public IReadOnlyList<IfcRepresentationImportWarning> RepresentationImportWarnings { get; internal set; } = [];

    /// <summary>
    /// Items that were imported only approximately, or not at all, with the reason: faces of an
    /// <c>IfcAdvancedBrep</c> on surfaces that are tessellated as boundary polygons, and tapered extrusions
    /// whose start and end profiles do not match. Also includes map conversions that could not be read.
    /// </summary>
    public IReadOnlyList<string> GeometryImportWarnings { get; internal set; } = [];

    /// <summary>Task times left out because a task has another time in a second IFC2X3 schedule, which the model,
    /// holding one time a task, cannot keep.</summary>
    public IReadOnlyList<string> ScheduleImportWarnings { get; internal set; } = [];

    /// <summary>
    /// What the last save could not write as the model holds it, such as an IFC2X3 sequence lag in work time or as a
    /// ratio of a predecessor without a duration, which IFC2X3 gives only as elapsed time.
    /// </summary>
    public IReadOnlyList<string> SaveWarnings => _saveWarnings;
    private List<string> _saveWarnings = [];
    internal bool ScaledWithoutMaterialLengths { get; set; }
    internal IReadOnlyList<string> QuantityImportWarnings { get; private set; } = [];

    /// <summary>
    /// Cost values whose amount could not be read, quantities of different kinds that were summed, and cost items
    /// left out of the breakdown because nesting them would give an item two parents or make it contain itself.
    /// </summary>
    public IReadOnlyList<string> CostImportWarnings { get; internal set; } = [];

    /// <summary>
    /// Every representation item (or whole representation) that was left out while reading a product's shape,
    /// with the product's STEP ID, GlobalId and name, the representation, the item's entity type and the reason.
    /// The product keeps the geometry of its other items. Elements are listed in file order and one product's items
    /// in the order they were read; STEP IDs refer to the source file. Empty for models that were not read from a file.
    /// </summary>
    public IReadOnlyList<IfcSkippedRepresentationItem> SkippedRepresentationItems { get; internal set; } = [];

    /// <summary>Totals of the items read and skipped while importing the products of the model.</summary>
    public IfcRepresentationImportSummary RepresentationImportSummary { get; internal set; } = IfcRepresentationImportSummary.Empty;
    public IfcLengthUnit LengthUnit { get; set; } = IfcLengthUnit.Millimetre;
    public IfcPlaneAngleUnit AngleUnit { get; set; } = IfcPlaneAngleUnit.Degree;

    public string ProjectName { get; set; } = "IfcIO Project";
    public string BuildingName { get; set; } = "Default Building";
    public string Author { get; set; } = "mahach666";
    public string Organization { get; set; } = "IOExtend";
    public string Application { get; set; } = "IfcIO";

    /// <summary>Whether to use modern IfcTriangulatedFaceSet for IFC4 exports (60% smaller files, faster).</summary>
    public bool UseTessellationInIfc4 { get; set; } = true;

    public List<IfcBuildingStorey> Storeys { get; } = [];
    public List<IfcMaterial> Materials { get; } = [];
    public List<IfcMaterialLayerSet> MaterialLayerSets { get; } = [];
    public List<IfcMaterialProfileSet> MaterialProfileSets { get; } = [];
    public List<IfcTypeProduct> TypeProducts { get; } = [];
    /// <summary>Product type data or assignments that the last successful IFC serialization omitted or changed.</summary>
    public IReadOnlyList<string> TypeProductWriteWarnings { get; private set; } = [];
    public List<IfcGroup> Groups { get; } = [];
    public List<IfcSystem> Systems { get; } = [];
    public List<IfcZone> Zones { get; } = [];
    public List<Model.Sequence.IfcWorkSchedule> WorkSchedules { get; } = [];
    public List<Model.Cost.IfcCostSchedule> CostSchedules { get; } = [];

    public IEnumerable<IfcElement> AllElements => Storeys.SelectMany(s => s.Elements);
    public IEnumerable<IfcSpace> AllSpaces => Storeys.SelectMany(s => s.Spaces);
    /// <summary>Openings reachable from model elements, including openings hosted by their fillings.</summary>
    public IEnumerable<IfcOpeningElement> AllOpenings => ReachableOccurrences.OfType<IfcOpeningElement>();
    /// <summary>Distribution ports on model elements, their openings and the elements that fill those.</summary>
    public IEnumerable<IfcDistributionPort> AllPorts => ReachableOccurrences.SelectMany(e => e.Ports);

    internal IEnumerable<IfcElement> ReachableOccurrences
    {
        get
        {
            var seen = new HashSet<IfcElement>(ReferenceEqualityComparer.Instance);
            var pending = new Queue<IfcElement>();
            // Keep storey elements and spaces ahead of occurrences found through their openings.
            foreach (var root in AllElements.Concat(AllSpaces))
            {
                if (!seen.Add(root)) continue;
                yield return root;
                EnqueueChildren(root);
            }
            while (pending.TryDequeue(out var element))
            {
                if (!seen.Add(element)) continue;
                yield return element;
                EnqueueChildren(element);
            }

            void EnqueueChildren(IfcElement element)
            {
                foreach (var opening in element.Openings) pending.Enqueue(opening);
                if (element is IfcOpeningElement { Filling: { } filling }) pending.Enqueue(filling);
            }
        }
    }

    private bool _hasCustomStorey;
    private readonly HashSet<int> _reservedElementIds = [];
    private int _nextElementId = 1;

    // Imported parts and fillings whose original openings could not be read.
    private readonly List<(IfcElement Child, IfcElement Parent)> _inheritedContainers = [];

    internal readonly record struct SpatialElement(IfcElement Element, ImportedSpatialContainer Container, bool IsWritten,
        bool CanInheritFillingContainer);

    private static SpatialElement SpatialEntry(IfcElement element, IfcBuildingStorey storey, IfcElement source,
        IfcBuildingStorey? listedStorey = null)
    {
        bool canInherit = element.CanInheritFillingContainer && ReferenceEquals(element.ImportedContainerStorey, listedStorey ?? storey);
        return ReferenceEquals(source.ImportedContainerStorey, storey)
            ? new(element, source.ImportedContainer, source.ImportedContainerIsWritten, canInherit)
            : new(element, ImportedSpatialContainer.None, false, canInherit);
    }

    internal static IEnumerable<SpatialElement> ElementsForSave(IfcBuildingStorey storey, InheritedContainment? inherited) =>
        inherited is null ? storey.Elements.Select(e => SpatialEntry(e, storey, e)) : inherited.ElementsOf(storey);

    internal InheritedContainment? ResolveInheritedContainment() => InheritedContainment.Resolve(this);

    // The containment of the elements that follow another one. Only the ends of the links are looked up, so its size
    // follows their number, not the model's.
    internal sealed class InheritedContainment
    {
        // The storey each follower is saved in, and the element whose containment it takes
        private readonly Dictionary<IfcElement, (IfcBuildingStorey Storey, IfcElement Source)> _locations = [];
        // The followers saved in another storey than lists them, listed in storeys before and after that one
        private readonly Dictionary<IfcBuildingStorey, (List<SpatialElement> Earlier, List<SpatialElement> Later)> _arrivals = [];
        // The links in use, each after those of its parent
        private readonly List<(IfcElement Child, IfcElement Parent, bool IsFilling)> _links = [];

        internal static InheritedContainment? Resolve(IfcModel model)
        {
            // The listed element whose container each filling takes. A filling that no storey lists is written
            // with the listed element above it, and so are the fillings below it.
            Dictionary<IfcElement, IfcElement>? hosts = null;
            Queue<(IfcElement Host, IfcElement Root)>? unlisted = null;
            // Starts with the listed elements, which are followed from their own storeys.
            HashSet<IfcElement>? followed = null;
            // Each filling on the way with that listed element, for the parts of the fillings that no storey lists
            List<(IfcElement Filling, IfcElement Root)>? fillings = null;
            foreach (var storey in model.Storeys)
                foreach (var element in storey.Elements)
                    Follow(element, element);
            while (unlisted?.Count > 0)
            {
                var (host, root) = unlisted.Dequeue();
                Follow(host, root);
            }
            if (hosts is null && model._inheritedContainers.Count == 0) return null;

            void Follow(IfcElement host, IfcElement root)
            {
                foreach (var opening in host.Openings)
                {
                    if (opening.Filling is not { } filling) continue;
                    if (filling is { CanInheritFillingContainer: true, ImportedContainerStorey: { } })
                        (hosts ??= [])[filling] = root;
                    if (model._inheritedContainers.Count > 0) (fillings ??= []).Add((filling, root));
                    if (filling.Openings.Count > 0 && (followed ??= model.AllElements.ToHashSet()).Add(filling))
                        (unlisted ??= new()).Enqueue((filling, root));
                }
            }

            var ends = new HashSet<IfcElement>();
            if (hosts is not null)
                foreach (var (filling, host) in hosts)
                {
                    ends.Add(filling);
                    ends.Add(host);
                }
            foreach (var (child, parent) in model._inheritedContainers)
            {
                ends.Add(child);
                ends.Add(parent);
            }

            // Only the fillings that a link ends at matter, and where the element above each of them is listed
            fillings?.RemoveAll(pair => !ends.Contains(pair.Filling));
            foreach (var (_, root) in fillings ?? [])
                ends.Add(root);
            var listed = new Dictionary<IfcElement, IfcBuildingStorey>();
            foreach (var storey in model.Storeys)
                foreach (var element in storey.Elements)
                    if (ends.Contains(element)) listed[element] = storey;
            // A filling that only its opening holds is saved with the listed element above it, so its own parts
            // follow it there
            fillings?.RemoveAll(pair => listed.ContainsKey(pair.Filling));
            foreach (var (filling, root) in fillings ?? [])
                listed[filling] = listed[root];
            // An element follows another one only while it is listed where the file put it
            bool Unmoved(IfcElement element) =>
                listed.TryGetValue(element, out var storey) && ReferenceEquals(storey, element.ImportedContainerStorey);

            var parents = new Dictionary<IfcElement, IfcElement>();
            foreach (var (child, parent) in model._inheritedContainers)
                if (Unmoved(child) && listed.ContainsKey(parent)) parents[child] = parent;
            if (hosts is not null)
                foreach (var (filling, host) in hosts)
                    if (Unmoved(filling) && listed.ContainsKey(host)) parents[filling] = host;
            foreach (var (filling, root) in fillings ?? [])
                parents[filling] = root;

            var inherited = new InheritedContainment();
            var path = new Stack<IfcElement>();
            var climbed = new HashSet<IfcElement>();
            foreach (var element in parents.Keys)
            {
                // Climb to an element that follows nothing or is resolved. Openings can be filled in a circle.
                var top = element;
                while (!inherited._locations.ContainsKey(top) && parents.TryGetValue(top, out var above) && climbed.Add(top))
                {
                    path.Push(top);
                    top = above;
                }
                var location = inherited._locations.TryGetValue(top, out var known) ? known : (listed[top], top);
                while (path.TryPop(out var child))
                {
                    inherited._locations[child] = location;
                    var parent = parents[child];
                    inherited._links.Add((child, parent, ReferenceEquals(hosts?.GetValueOrDefault(child), parent)));
                }
            }

            for (int from = 0; from < model.Storeys.Count; from++)
                foreach (var element in model.Storeys[from].Elements)
                {
                    if (!ReferenceEquals(model.Storeys[from], element.ImportedContainerStorey)
                        || !inherited._locations.TryGetValue(element, out var location)
                        || ReferenceEquals(location.Storey, element.ImportedContainerStorey)) continue;
                    if (!inherited._arrivals.TryGetValue(location.Storey, out var arrivals))
                        inherited._arrivals[location.Storey] = arrivals = ([], []);
                    (from < model.Storeys.IndexOf(location.Storey) ? arrivals.Earlier : arrivals.Later)
                        .Add(SpatialEntry(element, location.Storey, location.Source, model.Storeys[from]));
                }
            return inherited;
        }

        // The elements saved in a storey, in the order the model lists them
        internal IEnumerable<SpatialElement> ElementsOf(IfcBuildingStorey storey)
        {
            bool hasArrivals = _arrivals.TryGetValue(storey, out var arrivals);
            if (hasArrivals)
                foreach (var entry in arrivals.Earlier) yield return entry;
            foreach (var element in storey.Elements)
            {
                if (!ReferenceEquals(storey, element.ImportedContainerStorey) || !_locations.TryGetValue(element, out var location))
                    yield return SpatialEntry(element, storey, element);
                else if (ReferenceEquals(location.Storey, storey))
                    yield return SpatialEntry(element, storey, location.Source);
            }
            if (hasArrivals)
                foreach (var entry in arrivals.Later) yield return entry;
        }

        // The copies of the followers follow the copies of their hosts. A part whose host is left out follows the
        // nearest copied element above it.
        internal void CopyTo(IfcModel target, IReadOnlyDictionary<IfcElement, IfcElement> copies)
        {
            var hosts = new Dictionary<IfcElement, IfcElement>();
            foreach (var (child, parent, isFilling) in _links)
            {
                var host = copies.ContainsKey(parent) ? parent : hosts.GetValueOrDefault(parent);
                if (host is not null) hosts[child] = host;
                if (!copies.TryGetValue(child, out var copy)) continue;
                // The clone has its host's container. A copied host brings the opening, and putting the clone into
                // it takes that snapshot back; without the host it stays until the clone is put into an opening.
                if (isFilling) copy.HasCopiedFillingContainer = true;
                else if (host is not null) target._inheritedContainers.Add((copy, copies[host]));
            }
        }
    }

    public IfcModel()
    {
        // Default storey
        RegisterStorey(new IfcBuildingStorey { Name = "Level 1", Elevation = 0.0 });
    }

    internal int AllocateElementId(IfcBuildingStorey? targetStorey = null)
    {
        foreach (var storey in Storeys)
            AttachStorey(storey);
        if (targetStorey is not null && targetStorey.Model != this)
            AttachStorey(targetStorey);
        while (!_reservedElementIds.Add(_nextElementId))
        {
            if (_nextElementId == int.MaxValue)
                throw new InvalidOperationException("The model has exhausted its positive element IDs.");
            _nextElementId++;
        }
        return _nextElementId;
    }

    internal void ReserveElementIds(IfcElement element)
    {
        _reservedElementIds.Add(element.Id);
        foreach (var opening in element.Openings)
        {
            _reservedElementIds.Add(opening.Id);
            if (opening.Filling is { } filling)
                _reservedElementIds.Add(filling.Id);
        }
    }

    internal void ReserveReachableElementIds()
    {
        foreach (var element in ReachableOccurrences) _reservedElementIds.Add(element.Id);
    }

    private void AttachStorey(IfcBuildingStorey storey)
    {
        if (storey.Model is null) storey.Model = this;
        storey.SynchronizeIds(this);
    }

    internal void RegisterStorey(IfcBuildingStorey storey)
    {
        AttachStorey(storey);
        Storeys.Add(storey);
    }

    /// <summary>Creates a new empty IFC model with the specified project name and schema.</summary>
    public static IfcModel Create(string projectName, IfcSchema schema = IfcSchema.Ifc2x3)
    {
        return new IfcModel
        {
            ProjectName = projectName,
            Schema = schema,
        };
    }

    /// <summary>Adds a storey to the building spatial hierarchy.</summary>
    public IfcBuildingStorey AddStorey(string name, double elevation = 0.0)
    {
        var existing = Storeys.Find(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            AttachStorey(existing);
            _hasCustomStorey = true;
            existing.Elevation = elevation;
            return existing;
        }

        // If no custom storeys have been configured and the only storey is the default empty "Level 1", reuse/rename it
        if (!_hasCustomStorey && Storeys.Count == 1 && Storeys[0].Elements.Count == 0 && Storeys[0].Spaces.Count == 0 && Storeys[0].Name == "Level 1" && Math.Abs(Storeys[0].Elevation) < 1e-9)
        {
            _hasCustomStorey = true;
            Storeys[0].Name = name;
            Storeys[0].Elevation = elevation;
            return Storeys[0];
        }

        _hasCustomStorey = true;
        var storey = new IfcBuildingStorey { Name = name, Elevation = elevation };
        RegisterStorey(storey);
        return storey;
    }

    /// <summary>Gets or creates a reusable IFC type definition object.</summary>
    public IfcTypeProduct GetOrCreateType(string typeName, string? ifcType = null)
    {
        var existing = TypeProducts.Find(t => t.Name.Equals(typeName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) return existing;

        var type = new IfcTypeProduct
        {
            Name = typeName,
            IfcType = ifcType ?? DeriveTypeProduct(typeName),
        };
        TypeProducts.Add(type);
        return type;
    }

    /// <summary>Adds an element to the specified storey (or the first storey by default).</summary>
    public void AddElement(IfcElement element, IfcBuildingStorey? storey = null)
    {
        ArgumentNullException.ThrowIfNull(element);
        storey ??= Storeys[0];
        AttachStorey(storey);
        ReserveElementIds(element);
        storey.AddExistingElement(element);
    }

    /// <summary>Creates and adds an element with a 3D mesh geometry to the model.</summary>
    public IfcElement AddMesh(
        string name,
        IReadOnlyList<IfcVector3> vertices,
        IReadOnlyList<int> indices,
        IfcMaterial? material = null,
        IfcBuildingStorey? storey = null,
        string? ifcType = null)
    {
        storey ??= Storeys[0];

        int nextId = AllocateElementId(storey);
        var mesh = IfcMesh.Create(nextId, name, vertices, indices);

        var element = new IfcElement
        {
            Id = nextId,
            Name = name,
            IfcType = ifcType ?? ClassifyElement(name, material?.Name),
            Mesh = mesh,
            Material = material,
        };

        if (material is not null && !Materials.Contains(material))
        {
            Materials.Add(material);
        }

        storey.AddExistingElement(element);
        return element;
    }

    /// <summary>Creates and adds an element with a parametric rectangular extruded swept solid.</summary>
    public IfcElement AddExtrudedRectangle(
        string name,
        double xDim,
        double yDim,
        double depth,
        IfcVector3? position = null,
        IfcVector3? direction = null,
        IfcMaterial? material = null,
        IfcBuildingStorey? storey = null,
        string? ifcType = null)
    {
        storey ??= Storeys[0];
        int nextId = AllocateElementId(storey);
        var profile = new IfcRectangleProfileDef(xDim, yDim, name: $"{name}_Profile");
        var solid = new IfcExtrudedAreaSolid(profile, depth, position, direction);

        var element = new IfcElement
        {
            Id = nextId,
            Name = name,
            IfcType = ifcType ?? ClassifyElement(name, material?.Name),
            Solid = solid,
            Material = material,
        };

        if (material is not null && !Materials.Contains(material))
        {
            Materials.Add(material);
        }

        storey.AddExistingElement(element);
        return element;
    }

    /// <summary>Creates and adds an element with a parametric circular extruded swept solid.</summary>
    public IfcElement AddExtrudedCircle(
        string name,
        double radius,
        double depth,
        IfcVector3? position = null,
        IfcVector3? direction = null,
        IfcMaterial? material = null,
        IfcBuildingStorey? storey = null,
        string? ifcType = null)
    {
        storey ??= Storeys[0];
        int nextId = AllocateElementId(storey);
        var profile = new IfcCircleProfileDef(radius, name: $"{name}_Profile");
        var solid = new IfcExtrudedAreaSolid(profile, depth, position, direction);

        var element = new IfcElement
        {
            Id = nextId,
            Name = name,
            IfcType = ifcType ?? ClassifyElement(name, material?.Name),
            Solid = solid,
            Material = material,
        };

        if (material is not null && !Materials.Contains(material))
        {
            Materials.Add(material);
        }

        storey.AddExistingElement(element);
        return element;
    }

    /// <summary>Creates and adds an element with a parametric revolved swept solid.</summary>
    public IfcElement AddRevolvedSolid(
        string name,
        IfcProfileDef profile,
        double angle = 2.0 * Math.PI,
        IfcVector3? position = null,
        IfcAxis1Placement? axis = null,
        IfcMaterial? material = null,
        IfcBuildingStorey? storey = null,
        string? ifcType = null)
    {
        storey ??= Storeys[0];
        int nextId = AllocateElementId(storey);
        var solid = new IfcRevolvedAreaSolid(profile, angle, position, axis);

        var element = new IfcElement
        {
            Id = nextId,
            Name = name,
            IfcType = ifcType ?? ClassifyElement(name, material?.Name),
            RevolvedSolid = solid,
            Material = material,
        };

        if (material is not null && !Materials.Contains(material))
        {
            Materials.Add(material);
        }

        storey.AddExistingElement(element);
        return element;
    }

    /// <summary>
    /// Computes buildingSMART standard Base Quantities (QTO) for all elements in the model based on their 3D geometry.
    /// Lengths are in the model's <see cref="LengthUnit"/>, areas in square metres and volumes in cubic metres.
    /// </summary>
    /// <param name="overwriteExisting">Whether to replace existing Qto_* sets if already present.</param>
    public void CalculateAllBaseQuantities(bool overwriteExisting = false)
    {
        foreach (var element in AllElements)
        {
            if (!overwriteExisting && element.QuantitySets.Any(q => q.Name.StartsWith("Qto_", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var baseQto = IfcQuantityCalculator.CalculateBaseQuantities(element);
            // The standalone calculator works in powers of the model's length unit.
            double metres = LengthUnit.MetresPerUnit();
            if (metres != 1)
            {
                foreach (var quantity in baseQto.Quantities)
                {
                    if (quantity is IfcQuantityArea area) area.AreaValue *= metres * metres;
                    else if (quantity is IfcQuantityVolume volume) volume.VolumeValue *= metres * metres * metres;
                }
            }
            if (overwriteExisting)
            {
                element.QuantitySets.RemoveAll(q => q.Name.Equals(baseQto.Name, StringComparison.OrdinalIgnoreCase));
            }
            element.QuantitySets.Add(baseQto);
        }
    }

    /// <summary>
    /// Adds an opening / void element to a host building element (e.g. wall cutout for window/door).
    /// </summary>
    public IfcOpeningElement AddOpening(
        IfcElement hostElement,
        string name,
        IfcExtrudedAreaSolid? solid = null,
        IfcMesh? mesh = null,
        IfcElement? filling = null)
    {
        ArgumentNullException.ThrowIfNull(hostElement);

        ReserveElementIds(hostElement);
        if (filling is not null) ReserveElementIds(filling);
        int nextId = AllocateElementId();
        var opening = new IfcOpeningElement
        {
            Id = nextId,
            Name = name,
            Solid = solid,
            Mesh = mesh,
            Filling = filling,
        };

        hostElement.Openings.Add(opening);
        return opening;
    }

    /// <summary>
    /// Adds an architectural space, room, or zone to the specified storey.
    /// </summary>
    public IfcSpace AddSpace(
        string name,
        string? spaceNumber = null,
        string? longName = null,
        double grossFloorArea = 0.0,
        double height = 3.0,
        IfcBuildingStorey? storey = null,
        IfcMesh? mesh = null)
    {
        storey ??= Storeys[0];
        int nextId = AllocateElementId(storey);
        var space = new IfcSpace
        {
            Id = nextId,
            Name = name,
            SpaceNumber = spaceNumber,
            LongName = longName ?? name,
            GrossFloorArea = grossFloorArea,
            NetFloorArea = grossFloorArea > 0 ? grossFloorArea * 0.95 : 0.0,
            Height = height,
            GrossVolume = grossFloorArea * height,
            Mesh = mesh,
        };
        storey.AddExistingSpace(space);
        return space;
    }

    /// <summary>
    /// Creates and registers a functional MEP building system (e.g. HVAC, Hydronic, Plumbing, Electrical).
    /// </summary>
    public IfcSystem AddSystem(string name, string systemType = "HVAC", IEnumerable<IfcElement>? elements = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var sys = new IfcSystem(name, systemType);
        if (elements is not null)
        {
            sys.Elements.AddRange(elements);
        }
        Systems.Add(sys);
        return sys;
    }

    /// <summary>
    /// Creates and registers a logical grouping of building elements.
    /// </summary>
    public IfcGroup AddGroup(string name, string? description = null, IEnumerable<IfcElement>? elements = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var group = new IfcGroup { Name = name, Description = description };
        if (elements is not null)
        {
            group.Elements.AddRange(elements);
        }
        Groups.Add(group);
        return group;
    }

    /// <summary>
    /// Creates and registers a spatial zone grouping spaces sharing thermal, fire, or acoustic classifications.
    /// Conforms to buildingSMART standard IFCZONE.
    /// </summary>
    public IfcZone AddZone(string name, string? zoneType = null, IEnumerable<IfcSpace>? spaces = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var zone = new IfcZone(name, zoneType);
        if (spaces is not null)
        {
            foreach (var s in spaces) zone.AddSpace(s);
        }
        Zones.Add(zone);
        return zone;
    }

    /// <summary>
    /// Creates and registers a 4D construction work schedule.
    /// Conforms to buildingSMART standard IFCWORKSCHEDULE.
    /// </summary>
    public Model.Sequence.IfcWorkSchedule AddWorkSchedule(string name, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var schedule = new Model.Sequence.IfcWorkSchedule(name, description);
        WorkSchedules.Add(schedule);
        return schedule;
    }

    /// <summary>
    /// Creates and registers a 5D cost schedule / budget plan.
    /// Conforms to buildingSMART standard IFCCOSTSCHEDULE.
    /// </summary>
    public Model.Cost.IfcCostSchedule AddCostSchedule(
        string name,
        string currency = "USD",
        Model.Cost.IfcCostScheduleType type = Model.Cost.IfcCostScheduleType.CostPlan)
    {
        ArgumentNullException.ThrowIfNull(name);
        var schedule = new Model.Cost.IfcCostSchedule(name, currency, type);
        CostSchedules.Add(schedule);
        return schedule;
    }

    /// <summary>Calculates the grand total cost across all cost schedules in the model.</summary>
    public double CalculateTotalCost() => CalculateTotalCost(out _);

    /// <summary>Calculates the grand total and its currency, or NaN and null for mixed currencies.</summary>
    public double CalculateTotalCost(out string? currency) =>
        Model.Cost.IfcCostItem.Summarize(CostSchedules.SelectMany(s => s.BilledAmounts()), null, out currency);

    /// <summary>Gets the 4D construction simulation state of an element at the specified date using the active work schedule.</summary>
    public Model.Sequence.IfcElementSimulationState GetElementSimulationStateAt(IfcElement element, DateTime date)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (WorkSchedules.Count == 0) return Model.Sequence.IfcElementSimulationState.Constructed;
        return WorkSchedules[0].GetElementStateAt(element, date);
    }

    /// <summary>Gets the overall 4D construction schedule progress (0.0 to 100.0) at the specified date.</summary>
    public double GetSimulationProgressAt(DateTime date)
    {
        if (WorkSchedules.Count == 0) return 100.0;
        return WorkSchedules[0].GetProgressAt(date);
    }

    /// <summary>
    /// Adds an element defined by a 3D solid clipped by an infinite plane (Constructive Solid Geometry / Boolean clipping).
    /// Conforms to buildingSMART IFCBOOLEANCLIPPINGRESULT.
    /// </summary>
    public IfcElement AddClippedSolid(
        string name,
        IfcExtrudedAreaSolid solid,
        IfcPlane plane,
        bool agreementFlag = true,
        IfcMaterial? material = null,
        IfcBuildingStorey? storey = null,
        string ifcType = "IfcBuildingElementProxy")
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(solid);
        ArgumentNullException.ThrowIfNull(plane);

        storey ??= Storeys[0];
        int nextId = AllocateElementId(storey);

        var halfSpace = new IfcHalfSpaceSolid(plane, agreementFlag);
        var booleanResult = new IfcBooleanResult(solid, halfSpace, IfcBooleanOperator.Difference);
        var element = new IfcElement
        {
            Id = nextId,
            Name = name,
            IfcType = ifcType,
            BooleanResult = booleanResult,
            Material = material,
        };
        AddElement(element, storey);
        return element;
    }

    /// <summary>
    /// Adds an MEP distribution port (terminal) to an element for flow network connectivity.
    /// Conforms to buildingSMART IFCDISTRIBUTIONPORT, nested in its element by IFCRELNESTS in IFC4 and connected to it
    /// by IFCRELCONNECTSPORTTOELEMENT in IFC2X3.
    /// </summary>
    public static IfcDistributionPort AddDistributionPort(
        IfcElement hostElement,
        string name,
        IfcFlowDirection flowDirection = IfcFlowDirection.SourceAndSink,
        IfcVector3? position = null,
        IfcVector3? direction = null,
        string? systemType = null)
    {
        ArgumentNullException.ThrowIfNull(hostElement);
        ArgumentNullException.ThrowIfNull(name);

        var port = new IfcDistributionPort(name, flowDirection, position, direction, systemType)
        {
            HostElement = hostElement,
        };
        hostElement.Ports.Add(port);
        return port;
    }

    /// <summary>
    /// Connects two distribution ports to model fluid, airflow, or electrical continuity between MEP elements.
    /// By their flow directions when the model is saved, a source is the relating port and a sink is the related port.
    /// When the directions do not distinguish the ports, the first argument is preferred as the relating port, but export
    /// may reverse the link to give each port at most one connection in each role. Saving keeps branches that exceed
    /// this limit and reports them in <see cref="SaveWarnings"/>. A self-link is refused.
    /// </summary>
    public static void ConnectPorts(IfcDistributionPort portA, IfcDistributionPort portB)
    {
        ArgumentNullException.ThrowIfNull(portA);
        ArgumentNullException.ThrowIfNull(portB);

        portA.AddConnection(portB, imported: false);
    }

    private static int PortFlowOrder(IfcDistributionPort port) => port.FlowDirection switch
    {
        IfcFlowDirection.Source => -1,
        IfcFlowDirection.Sink => 1,
        _ => 0,
    };

    /// <summary>
    /// Traverses the connected MEP distribution element network using Breadth-First Search (BFS) starting from the specified element.
    /// </summary>
    public static List<IfcElement> TraceConnectedElements(IfcElement startElement)
    {
        ArgumentNullException.ThrowIfNull(startElement);

        var visited = new HashSet<IfcElement>();
        var queue = new Queue<IfcElement>();
        queue.Enqueue(startElement);
        visited.Add(startElement);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var port in current.Ports)
            {
                var links = port.Connections;
                if (links.Count == 0) Visit(port.ConnectedPort);
                for (int i = 0; i < links.Count; i++) Visit(port.OppositeEnd(links[i]));
            }
        }

        return visited.ToList();

        void Visit(IfcDistributionPort? port)
        {
            if (port?.HostElement is { } host && visited.Add(host)) queue.Enqueue(host);
        }
    }

    /// <summary>
    /// Creates and registers a multi-layer material set (composite construction) in the model.
    /// Conforms to buildingSMART IFCMATERIALLAYERSET.
    /// </summary>
    public IfcMaterialLayerSet AddMaterialLayerSet(string name, IEnumerable<IfcMaterialLayer>? layers = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var layerSet = new IfcMaterialLayerSet(name, layers);
        MaterialLayerSets.Add(layerSet);
        return layerSet;
    }

    /// <summary>
    /// Associates a multi-layer material set with an element with an optional reference line offset.
    /// Conforms to buildingSMART IFCMATERIALLAYERSETUSAGE and IFCRELASSOCIATESMATERIAL.
    /// </summary>
    public void AssignMaterialLayerSet(IfcElement element, IfcMaterialLayerSet layerSet, double offset = 0.0)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(layerSet);

        element.MaterialLayerSet = new IfcMaterialLayerSetUsage(layerSet, offset);
        if (!MaterialLayerSets.Contains(layerSet))
        {
            MaterialLayerSets.Add(layerSet);
        }
    }

    /// <summary>
    /// Creates and registers a structural material profile set in the model.
    /// Conforms to buildingSMART IFCMATERIALPROFILESET.
    /// </summary>
    public IfcMaterialProfileSet AddMaterialProfileSet(string name, IEnumerable<IfcMaterialProfile>? profiles = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var profileSet = new IfcMaterialProfileSet(name, profiles);
        MaterialProfileSets.Add(profileSet);
        return profileSet;
    }

    /// <summary>
    /// Associates a material profile set with a structural element with a cardinal point alignment.
    /// Conforms to buildingSMART IFCMATERIALPROFILESETUSAGE and IFCRELASSOCIATESMATERIAL.
    /// </summary>
    public void AssignMaterialProfileSet(IfcElement element, IfcMaterialProfileSet profileSet, int cardinalPoint = 5)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(profileSet);

        element.MaterialProfileSet = new IfcMaterialProfileSetUsage(profileSet, cardinalPoint);
        if (!MaterialProfileSets.Contains(profileSet))
        {
            MaterialProfileSets.Add(profileSet);
        }
    }

    /// <summary>Validates the model against buildingSMART MVD and geometric integrity rules.</summary>
    public Validation.IfcValidationResult Validate() => Validation.IfcValidator.Validate(this);

    /// <summary>Selects all elements in the model matching an IfcOpenShell-style selector query string.</summary>
    public IEnumerable<IfcElement> Select(string selectorQuery) =>
        Query.IfcSelector.Parse(selectorQuery).Evaluate(this);

    /// <summary>Purges unreferenced, empty, and duplicate property sets, quantity sets, and empty building storeys.</summary>
    public Patch.IfcPurgeStats Purge() => Patch.IfcPatch.Purge(this);

    /// <summary>Offsets the bodies of all elements, spaces, openings and their fillings by a translation vector.</summary>
    public void OffsetCoordinates(Geometry.IfcVector3 offset) => Patch.IfcPatch.OffsetCoordinates(this, offset);

    /// <summary>
    /// Detects large absolute coordinate offsets and centers geometry around the local origin (0,0,0) to prevent precision jitter.
    /// </summary>
    public bool ResetCoordinates(out Geometry.IfcVector3 offset, double thresholdDistance = 10000.0) =>
        Patch.IfcPatch.ResetCoordinates(this, out offset, thresholdDistance);

    /// <summary>Extracts elements matching a selector query string into a new self-contained IFC model.</summary>
    public IfcModel Extract(string selectorQuery, string? newProjectName = null) =>
        Patch.IfcPatch.Extract(this, selectorQuery, newProjectName);

    /// <summary>Extracts elements matching a predicate into a new self-contained IFC model.</summary>
    public IfcModel Extract(Func<IfcElement, bool> predicate, string? newProjectName = null) =>
        Patch.IfcPatch.Extract(this, predicate, newProjectName);

    /// <summary>Merges multiple IFC models into a single coordinated model, reconciling storeys and re-indexing IDs.</summary>
    /// <remarks>
    /// With multiple inputs, replaces missing, empty, and repeated element GlobalIds in the merged model.
    /// With one input, returns the original model unchanged, without repairing GlobalIds.
    /// </remarks>
    public static IfcModel Merge(IEnumerable<IfcModel> models, string mergedProjectName = "Merged Project") =>
        Patch.IfcPatch.Merge(models, mergedProjectName);

    /// <summary>Validates the model against a buildingSMART Information Delivery Specification (IDS 1.0) XML file.</summary>
    public Validation.Ids.IfcIdsValidationReport ValidateIds(string idsPath) =>
        Validation.Ids.IfcIdsValidator.ValidateFile(this, idsPath);

    /// <summary>Validates the model against a buildingSMART Information Delivery Specification (IDS 1.0) XML stream.</summary>
    public Validation.Ids.IfcIdsValidationReport ValidateIds(Stream idsStream) =>
        Validation.Ids.IfcIdsValidator.Validate(this, idsStream);

    /// <summary>Validates the model against a loaded buildingSMART IDS <see cref="System.Xml.Linq.XDocument"/>.</summary>
    public Validation.Ids.IfcIdsValidationReport ValidateIds(System.Xml.Linq.XDocument idsDoc) =>
        Validation.Ids.IfcIdsValidator.Validate(this, idsDoc);

    /// <summary>Serializes the IFC model to a file on disk (.ifc or .ifczip).</summary>
    public void Save(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.EndsWith(".ifczip", StringComparison.OrdinalIgnoreCase))
        {
            SaveZip(path);
            return;
        }

        // Build and check the STEP entities before opening the destination for writing.
        var step = BuildStep();
        using var fs = File.Create(path);
        using var writer = new StreamWriter(fs, StepOutputEncoding, bufferSize: 65536);
        WriteStep(step, writer, Path.GetFileName(path));
    }

    /// <summary>Serializes the IFC model to a compressed PKZip (.ifczip) archive file on disk.</summary>
    public void SaveZip(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string innerName = Path.GetFileNameWithoutExtension(path) + ".ifc";

        var step = BuildStep();
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry(innerName, CompressionLevel.Optimal);
        using var entryStream = entry.Open();
        using var writer = new StreamWriter(entryStream, StepOutputEncoding, bufferSize: 65536);
        WriteStep(step, writer, innerName);
    }

    /// <summary>Serializes the IFC model to a <see cref="Stream"/> in ISO 10303-21 format.</summary>
    public void Save(Stream stream, string fileName = "model.ifc")
    {
        ArgumentNullException.ThrowIfNull(stream);
        var step = BuildStep();
        using var writer = new StreamWriter(stream, StepOutputEncoding, bufferSize: 65536, leaveOpen: true);
        WriteStep(step, writer, fileName);
    }

    /// <summary>Serializes the IFC model to an ISO 10303-21 STEP physical string.</summary>
    public string ToStepString(string fileName = "model.ifc")
    {
        using var sw = new StringWriter();
        Save(sw, fileName);
        return sw.ToString();
    }

    /// <summary>Serializes the IFC model to a <see cref="TextWriter"/> in ISO 10303-21 format.</summary>
    public void Save(TextWriter writer, string fileName = "model.ifc")
    {
        ArgumentNullException.ThrowIfNull(writer);
        WriteStep(BuildStep(), writer, fileName);
    }

    // Occurrence classes that the Coordination View 2.0 entity list excludes
    private static readonly string[] ClassesOutsideCoordinationView =
        ["IFCELECTRICDISTRIBUTIONPOINT", "IFCELECTRICALELEMENT", "IFCEQUIPMENTELEMENT"];

    private void WriteStep(StepWriter step, TextWriter writer, string fileName)
    {
        string schemaStr = Schema == IfcSchema.Ifc4 ? "IFC4" : "IFC2X3";
        string description = Schema == IfcSchema.Ifc4 ? "ViewDefinition [DesignTransferView_V1.0]"
            : WorkSchedules.Count > 0 || CostSchedules.Count > 0 ? "IFC2X3 schedule or cost data"
            : step.HasFullSchemaClassification ? "IFC2X3 classification data"
            : Array.Exists(ClassesOutsideCoordinationView, step.ContainsEntity) ? "IFC2X3 elements outside the Coordination View"
            // IFC2x3 supports these shells, but Coordination View 2.0 excludes the entity.
            : step.ContainsEntity("IFCFACETEDBREPWITHVOIDS") ? "IFC2X3"
            : "ViewDefinition [CoordinationView_V2.0]";
        step.WriteTo(writer, fileName, schemaStr, description, Application, Organization);
    }

    private StepWriter BuildStep()
    {
        EnsureWritableSchema();
        var saveWarnings = _saveWarnings = [];
        var w = new StepWriter { SaveWarnings = saveWarnings };
        if (ScaledWithoutMaterialLengths)
            saveWarnings.Add("ScaleModel did not scale material profile dimensions or profile usage extents. " +
                "Check them against the scaled geometry. For unit conversion, use IfcPatch.Merge with a target-unit model first and the unscaled source second.");
        saveWarnings.AddRange(OmittedMapOperations.Distinct(StringComparer.Ordinal));
        // Each occurrence of a type names the same omitted ports.
        saveWarnings.AddRange(UnimportedPortWarnings
            .Concat(ReachableOccurrences.SelectMany(element => (IEnumerable<string>?)element.UnimportedPortWarnings ?? []))
            .Distinct(StringComparer.Ordinal));

        // One IFC2X3 cost item is shared by all its owning schedules; its rate can name only one currency.
        if (Schema == IfcSchema.Ifc2x3 && CostSchedules.Count > 1)
        {
            var defaultRateCurrencies = new Dictionary<Model.Cost.IfcCostItem, string>();
            foreach (var schedule in CostSchedules)
            foreach (var item in schedule.AllCostItems)
            {
                if (!item.UnitRate.HasValue || item.ExplicitRateCurrency is not null) continue;
                if (!defaultRateCurrencies.TryAdd(item, schedule.Currency) &&
                    !string.Equals(defaultRateCurrencies[item], schedule.Currency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Shared IFC2X3 cost item '{item.Name}' has conflicting schedule currencies " +
                        $"'{defaultRateCurrencies[item]}' and '{schedule.Currency}'. Set an explicit UnitRateCurrency before saving.");
            }
        }

        // 1. Project infrastructure & Owner History
        int personId = w.Add("IFCPERSON", $"$,{StepWriter.Str(Author)},$,$,$,$,$,$");
        int orgId = w.Add("IFCORGANIZATION", $"$,{StepWriter.Str(Organization)},$,$,$");
        int personOrgId = w.Add("IFCPERSONANDORGANIZATION", $"{StepWriter.Ref(personId)},{StepWriter.Ref(orgId)},$");
        int appId = w.Add("IFCAPPLICATION", $"{StepWriter.Ref(orgId)},'0.1.0',{StepWriter.Str(Application)},'IfcIO'");

        int epochSeconds = (int)(DateTime.UtcNow - DateTime.UnixEpoch).TotalSeconds;
        int ownerHistoryId = w.Add("IFCOWNERHISTORY",
            $"{StepWriter.Ref(personOrgId)},{StepWriter.Ref(appId)},.READWRITE.,.NOCHANGE.,$,$,$,{epochSeconds}");

        // 2. Units & Geometric Context
        int lengthUnitId = WriteLengthUnit(w, LengthUnit);
        int angleUnitId = WritePlaneAngleUnit(w, AngleUnit);

        int areaUnitId = w.Add("IFCSIUNIT", "*,.AREAUNIT.,$,.SQUARE_METRE.");
        int volumeUnitId = w.Add("IFCSIUNIT", "*,.VOLUMEUNIT.,$,.CUBIC_METRE.");

        // Cost values are in the project's monetary unit, the currency of the first cost schedule; a value in another
        // currency names its unit. IFC4 takes any currency label, IFC2X3 only the codes of IfcCurrencyEnum.
        var monetaryUnits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        bool IsMonetaryUnit(string? currency) => !string.IsNullOrWhiteSpace(currency) &&
            (Schema == IfcSchema.Ifc4 || Ifc2x3Currencies.Contains(currency.Trim().ToUpperInvariant()));
        string CurrencyToken(string currency) => Schema == IfcSchema.Ifc4
            ? StepWriter.Str(currency) : $".{currency.Trim().ToUpperInvariant()}.";
        int MonetaryUnit(string currency)
        {
            if (!monetaryUnits.TryGetValue(currency, out int id))
                monetaryUnits.Add(currency, id = w.Add("IFCMONETARYUNIT", CurrencyToken(currency)));
            return id;
        }
        string? projectCurrency = CostSchedules.Count > 0 && IsMonetaryUnit(CostSchedules[0].Currency) ? CostSchedules[0].Currency : null;
        var projectUnits = new List<string> { StepWriter.Ref(lengthUnitId), StepWriter.Ref(angleUnitId), StepWriter.Ref(areaUnitId), StepWriter.Ref(volumeUnitId) };
        // Keep the actual written defaults for property slots that cannot carry an override.
        var writtenOtherUnits = new Dictionary<string, (string Type, string Arguments)>(StringComparer.Ordinal);
        if (projectCurrency is not null)
        {
            projectUnits.Add(StepWriter.Ref(MonetaryUnit(projectCurrency)));
            writtenOtherUnits.Add(MonetaryUnitType, ("IFCMONETARYUNIT", CurrencyToken(projectCurrency)));
        }
        // IFC2X3 gives durations and lags as time measures in the project's time unit: seconds, named so
        bool writesTimeUnit = Schema == IfcSchema.Ifc2x3 && WorkSchedules.Count > 0;
        if (writesTimeUnit)
        {
            const string seconds = "*,.TIMEUNIT.,$,.SECOND.";
            projectUnits.Add(StepWriter.Ref(w.Add("IFCSIUNIT", seconds)));
            writtenOtherUnits.Add(".TIMEUNIT.", ("IFCSIUNIT", seconds));
        }
        int unitAssignmentId = w.Add("IFCUNITASSIGNMENT", StepWriter.List(projectUnits));

        int originPointId = w.Add("IFCCARTESIANPOINT", StepWriter.List(StepWriter.Real(0), StepWriter.Real(0), StepWriter.Real(0)));
        int axisZId = w.Add("IFCDIRECTION", StepWriter.List(StepWriter.Real(0), StepWriter.Real(0), StepWriter.Real(1)));
        int axisXId = w.Add("IFCDIRECTION", StepWriter.List(StepWriter.Real(1), StepWriter.Real(0), StepWriter.Real(0)));
        int worldPlacement3dId = w.Add("IFCAXIS2PLACEMENT3D",
            $"{StepWriter.Ref(originPointId)},{StepWriter.Ref(axisZId)},{StepWriter.Ref(axisXId)}");
        var contextFrame = GetWrittenMapFrame(MapConversion, out var writtenMapConversion);
        int contextPlacementId = WriteMapPlacement(w, contextFrame, worldPlacement3dId);
        bool mapped = Schema == IfcSchema.Ifc4 && writtenMapConversion is not null;
        var checkedMap = mapped && MapConversionWriteProblem(writtenMapConversion!) is null ? writtenMapConversion : null;
        bool droppedMap = HasModelMapConversion && checkedMap is null;

        string trueNorth = ModelTrueNorth is { } north
            ? StepWriter.Ref(w.Add("IFCDIRECTION", StepWriter.List(StepWriter.RealRoundTrip(north.X), StepWriter.RealRoundTrip(north.Y))))
            : "$";
        if (ModelTrueNorthUnavailable)
            saveWarnings.Add("Omitted IfcGeometricRepresentationContext.TrueNorth because the source direction or its frame cannot be preserved.");
        if (droppedMap && MapConversion is null)
            saveWarnings.Add("Omitted the model context's IfcMapConversion; an equivalent geographic bearing cannot be established for TrueNorth.");
        if (IncompatibleMergedGeography)
            saveWarnings.Add("Omitted site latitude, longitude, elevation and true north from inputs with incompatible geographic references.");
        int mainContextId = w.Add("IFCGEOMETRICREPRESENTATIONCONTEXT",
            $"$,'Model',3,1.E-05,{StepWriter.Ref(contextPlacementId)},{trueNorth}");
        int bodySubContextId = w.Add("IFCGEOMETRICREPRESENTATIONSUBCONTEXT",
            $"'Body','Model',*,*,*,*,{StepWriter.Ref(mainContextId)},$,.MODEL_VIEW.,$");
        WriteMapConversion(w, mainContextId, writtenMapConversion, saveWarnings);

        // Discover opening-only hosts before reserving identities and placing any filling. A listed filling may
        // be encountered before the opening it belongs to, even below an unlisted host. Root is the saved storey
        // entry that the host's chain starts from, whose container a placement that reaches the host uses.
        HashSet<IfcElement>? storeyElements = null;
        var inheritedContainment = ResolveInheritedContainment();
        var openingOfFilling = new Dictionary<IfcElement, (IfcOpeningElement Opening, IfcElement Host, SpatialElement Root, int StoreyIndex)>();
        var unlistedOpeningHosts = new List<IfcElement>();
        for (int sIdx = 0; sIdx < Storeys.Count; sIdx++)
            foreach (var entry in ElementsForSave(Storeys[sIdx], inheritedContainment))
                RegisterFillings(entry.Element, entry, sIdx);
        for (int i = 0; i < unlistedOpeningHosts.Count; i++)
        {
            var host = unlistedOpeningHosts[i];
            var (_, _, root, storeyIndex) = openingOfFilling[host];
            RegisterFillings(host, root, storeyIndex);
        }

        void RegisterFillings(IfcElement host, SpatialElement root, int storeyIndex)
        {
            foreach (var opening in host.Openings)
            {
                if (opening.Filling is not { } filling) continue;
                if (!openingOfFilling.TryAdd(filling, (opening, host, root, storeyIndex)))
                    throw new InvalidDataException($"IFC filling '{filling.Name}' cannot fill more than one opening.");
                if (filling.Openings.Count > 0 && !(storeyElements ??= AllElements.ToHashSet()).Contains(filling))
                    unlistedOpeningHosts.Add(filling);
            }
        }

        // Explicit occurrence and type IDs take precedence over the collapsed spatial hierarchy.
        var productGuids = new HashSet<string>(StringComparer.Ordinal);
        var duplicatedProductIds = ReserveProductIdentities(productGuids, unlistedOpeningHosts);
        var virtualTargetGuids = new Dictionary<IfcVirtualBoundaryTarget, string>(ReferenceEqualityComparer.Instance);
        foreach (var boundary in AllSpaces.SelectMany(space => space.Boundaries))
        {
            if (boundary.PhysicalOrVirtual == IfcPhysicalOrVirtual.Physical || boundary.RelatedBuildingElement is not null ||
                boundary.ImportedVirtualTarget is not { } target || virtualTargetGuids.ContainsKey(target)) continue;
            string guid = target.GlobalId;
            while (!productGuids.Add(guid)) guid = IfcGuid.NewGuid();
            virtualTargetGuids.Add(target, guid);
        }
        var assignedTypes = Storeys.SelectMany(s => s.Elements.SelectMany(e => OpeningTypes(e).Prepend(e.TypeProduct))
            .Concat(s.Spaces.Select(space => space.TypeProduct)))
            .Concat(unlistedOpeningHosts.SelectMany(OpeningTypes)).OfType<IfcTypeProduct>().ToHashSet();
        static IEnumerable<IfcTypeProduct?> OpeningTypes(IfcElement host) =>
            host.Openings.SelectMany(o => new[] { o.TypeProduct, o.Filling?.TypeProduct });
        var typesToWrite = TypeProducts.Concat(assignedTypes).Distinct().ToArray();
        var originalTypeGuids = typesToWrite.Select(type => type.GlobalId).OfType<string>().ToHashSet(StringComparer.Ordinal);

        // 3. Spatial Hierarchy: Project -> optional Site -> Building -> Storeys
        var spatialGuids = SpatialContextGuids(productGuids, originalTypeGuids, saveWarnings, WritesSite);
        int projectId = w.Add("IFCPROJECT",
            $"{StepWriter.Str(spatialGuids.Project)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(ProjectName)},{StepWriter.Str(ProjectDescription)},$,{StepWriter.Str(ProjectLongName)},{StepWriter.Str(ProjectPhase)},({StepWriter.Ref(mainContextId)}),{StepWriter.Ref(unitAssignmentId)}");

        var (shiftedSite, buildingLocalFrame, buildingFrame, spatialShift) = mapped ? MapSpatialRootPlacements(contextFrame, MapSpatialOffset)
            : (IfcTransform.Identity, IfcTransform.Identity, IfcTransform.Identity, IfcVector3.Zero);
        var siteAsWritten = MapPlacementAsWritten(shiftedSite);
        var buildingLocalAsWritten = MapPlacementAsWritten(buildingLocalFrame);
        bool buildingUnderSite = spatialGuids.Site is not null && !BuildingOutsideSite;
        var buildingAsWritten = buildingUnderSite ? siteAsWritten.Multiply(buildingLocalAsWritten) : buildingLocalAsWritten;
        if (checkedMap is not null)
        {
            if (spatialGuids.Site is not null)
                CheckWrittenMapDatum(shiftedSite, siteAsWritten, IfcVector3.Zero, checkedMap, "site");
            CheckWrittenMapDatum(buildingFrame, buildingAsWritten, spatialShift, checkedMap, "building");
        }
        int TranslatedPlacement(IfcVector3 offset) => WriteMapPlacement(w, IfcTransform.Translation(offset), worldPlacement3dId);

        var siteOrigin = SiteOrigin ?? IfcVector3.Zero;
        bool keepSiteReference = (checkedMap is not null && _mapSitePlacement.HasValue)
            || (SiteOrigin.HasValue && !ModelTrueNorthUnavailable && !droppedMap);
        if (!keepSiteReference && (SiteRefLatitude is not null || SiteRefLongitude is not null || SiteRefElevation is not null))
            saveWarnings.Add(droppedMap
                ? "Omitted IfcSite latitude, longitude and elevation because the source coordinate operation cannot be preserved."
                : "Omitted IfcSite latitude, longitude and elevation because the source site placement or TrueNorth cannot be preserved.");
        string siteLatitude = keepSiteReference ? WriteSiteAngle(_siteLatitude, longitude: false, saveWarnings) : "$";
        string siteLongitude = keepSiteReference ? WriteSiteAngle(_siteLongitude, longitude: true, saveWarnings) : "$";
        string siteElevation = keepSiteReference ? WriteOptionalLength(SiteRefElevation) : "$";
        int? sitePlacementId = null;
        int? siteId = null;
        if (spatialGuids.Site is { } siteGuid)
        {
            int placement = PlaceSpatial(null, mapped ? shiftedSite : IfcTransform.Translation(siteOrigin));
            sitePlacementId = placement;
            siteId = w.Add("IFCSITE",
                $"{StepWriter.Str(siteGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(SiteName)},{StepWriter.Str(SiteDescription)},$,{StepWriter.Ref(placement)},$,{StepWriter.Str(SiteLongName)},.ELEMENT.,{siteLatitude},{siteLongitude},{siteElevation},{StepWriter.Str(SiteLandTitleNumber)},$");
        }

        int buildingPlacementId = PlaceSpatial(buildingUnderSite ? sitePlacementId : null,
            mapped ? buildingLocalFrame : buildingUnderSite ? IfcTransform.Translation(-siteOrigin) : IfcTransform.Identity);
        string buildingRefHeight = WriteOptionalLength(BuildingElevationOfRefHeight);
        if (!BuildingDatumAtZero && !(checkedMap is not null && _mapBuildingPlacement.HasValue) && buildingRefHeight != "$")
        {
            buildingRefHeight = "$";
            saveWarnings.Add("Omitted IfcBuilding.ElevationOfRefHeight because the source building datum frame cannot be preserved.");
        }
        int buildingId = w.Add("IFCBUILDING",
            $"{StepWriter.Str(spatialGuids.Building)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(BuildingName)},{StepWriter.Str(BuildingDescription)},$,{StepWriter.Ref(buildingPlacementId)},$,{StepWriter.Str(BuildingLongName)},.ELEMENT.,{buildingRefHeight},{WriteOptionalLength(BuildingElevationOfTerrain)},$");

        string projectChildren = siteId is int projectSite ? StepWriter.Ref(projectSite) : StepWriter.Ref(buildingId);
        if (siteId.HasValue && BuildingOutsideSite) projectChildren += $",{StepWriter.Ref(buildingId)}";
        w.Add("IFCRELAGGREGATES",
            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(projectId)},({projectChildren})");
        if (siteId is int buildingSite && !BuildingOutsideSite)
            w.Add("IFCRELAGGREGATES",
                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(buildingSite)},({StepWriter.Ref(buildingId)})");

        int PlaceSpatial(int? parent, IfcTransform frame) => w.Add("IFCLOCALPLACEMENT",
            $"{(parent is int id ? StepWriter.Ref(id) : "$")},{StepWriter.Ref(WriteMapPlacement(w, frame, worldPlacement3dId))}");

        // 4. Materials Cache
        var styleCache = new Dictionary<SurfaceStyleKey, int>();
        var sharedSweepProfiles = new Dictionary<IfcProfileDef, int>(ProfileDefinitionComparer.Instance);

        // 5. Type products: catalogue entries, then types that only an occurrence refers to.
        var typeWriteWarnings = new List<string>();
        var typeIdMap = new Dictionary<IfcTypeProduct, (int Id, string Entity, string Tail)>();
        var typesByGuid = new Dictionary<string, List<(IfcTypeProduct Type, IEnumerable<IfcPropertySet> Sets, List<string> Warnings)>>(StringComparer.Ordinal);
        TypeAssociationComparison? typeAssociations = null;
        void WriteType(IfcTypeProduct type)
        {
            if (typeIdMap.ContainsKey(type)) return;
            // Reject invalid authored sets before IFC2x3 comparison reduces them to their materials.
            if (type.MaterialProfileSet is { UnsupportedMemberId: null } profiles) RequireMaterialProfiles(profiles);
            var warnings = new List<string>();
            var (entity, tail) = GetTypeProductAttributes(type, warnings);
            AddTypeDefinitionWarnings(w, type, warnings, writtenOtherUnits);
            var sets = WrittenTypePropertySets(type, warnings, writtenOtherUnits);
            string guid;
            if (type.GlobalId is { } assigned)
            {
                guid = assigned;
                if (!typesByGuid.TryGetValue(guid, out var sameGuid)) typesByGuid.Add(guid, sameGuid = []);
                foreach (var (previous, previousSets, reported) in sameGuid)
                {
                    var written = typeIdMap[previous];
                    if (entity != written.Entity || tail != written.Tail
                        || !TypeDefinitionsAgree(previous, previousSets, type, sets, writtenOtherUnits,
                            typeAssociations ??= new TypeAssociationComparison(this))) continue;
                    typeWriteWarnings.AddRange(warnings.Except(reported));
                    typeIdMap[type] = written;
                    return;
                }
                if (!productGuids.Add(guid))
                {
                    warnings.Add($"Type '{type.Name}' ({entity}): written with a new GlobalId, because {(sameGuid.Count > 0 ? "a type with a different definition" : "another object")} has '{guid}'.");
                    int suffix = sameGuid.Count;
                    do
                        guid = IfcGuid.FromKey(FormattableString.Invariant($"type-replacement:{type.GlobalId}:{++suffix}"));
                    while (originalTypeGuids.Contains(guid) || !productGuids.Add(guid));
                }
                sameGuid.Add((type, sets, warnings));
            }
            else
            {
                do { guid = IfcGuid.NewGuid(); }
                while (originalTypeGuids.Contains(guid) || !productGuids.Add(guid));
            }
            typeWriteWarnings.AddRange(warnings);
            typeIdMap[type] = (WriteTypeProduct(w, type, guid, entity, tail, ownerHistoryId, sets, writtenOtherUnits), entity, tail);
        }
        foreach (var type in typesToWrite) WriteType(type);
        var writtenTypes = new Dictionary<int, IfcTypeProduct>();
        foreach (var (type, written) in typeIdMap) writtenTypes.TryAdd(written.Id, type);
        // Keep the terrain's original ID only if no spatial object, occurrence or type took it.
        bool terrainKeepsSiteGuid = SiteGlobalId is { } terrainGuid &&
            Storeys.Any(storey => storey.Elements.Any(SharesSiteIdentity)) && productGuids.Add(terrainGuid);
        // 6. Storeys & Elements
        var storeyIds = new List<int>();
        var typeToElementsMap = new Dictionary<int, List<int>>();
        var elementEntityMap = new Dictionary<IfcElement, int>();
        var elementPlacementMap = new Dictionary<IfcElement, int>();
        var writtenPortHosts = new Dictionary<IfcElement, (int Id, string Type)>();
        Dictionary<int, int>? assignedMaterialTypeIds = null;
        HashSet<IfcElement>? slabsWithWrittenBody = null;
        var pendingFillings = new List<(int OpeningId, IfcElement Filling)>();
        void TrackPortHost(IfcElement element, int occurrenceId) =>
            writtenPortHosts[element] = (occurrenceId, w.EntityAt(w.EntityCount - 1).Type);

        // Call immediately after writing the occurrence: AddIfcProduct may have chosen a different STEP class.
        void TrackTypeAssignment(IfcElement element, int occurrenceId, List<int>? deferredStyleItems)
        {
            if (element.TypeProduct is not { } type) return;
            string occurrenceClass = w.EntityAt(w.EntityCount - 1).Type;
            var (typeId, typeClass, _) = typeIdMap[type];
            if (!CanAssignProductType(Schema, occurrenceClass, typeClass))
            {
                if (deferredStyleItems is { Count: > 0 } && element.GetEffectiveMaterial() is { } appearance)
                {
                    int styleId = GetOrCreateSurfaceStyle(w, appearance, styleCache);
                    foreach (int item in deferredStyleItems) WriteBodyStyle(w, item, styleId, appearance);
                }
                typeWriteWarnings.Add($"Omitted type assignment for '{element.Name}': written {occurrenceClass} cannot use {typeClass} '{type.Name}'.");
                return;
            }
            if (!typeToElementsMap.TryGetValue(typeId, out var related))
                typeToElementsMap[typeId] = related = [];
            related.Add(occurrenceId);
            if (element.MaterialIsInherited || element.MaterialLayerSet is not null || Schema == IfcSchema.Ifc2x3 &&
                (element.MaterialProfileSet is not null || element.MaterialConstituentSet is { Constituents.Count: 0 }))
                (assignedMaterialTypeIds ??= [])[occurrenceId] = typeId;
        }
        (int Id, string Entity, string Tail)? WrittenType(IfcElement element) =>
            element.TypeProduct is { } type ? typeIdMap[type] : null;
        int WriteOccurrence(IfcElement element, string entity, string guid, int placementId, int shapeId, List<int>? deferredStyleItems)
        {
            int id = AddIfcProduct(w, entity, guid, ownerHistoryId, element, placementId, shapeId, saveWarnings, WrittenType(element));
            TrackPortHost(element, id);
            if (Schema == IfcSchema.Ifc4 && shapeId > 0 && element.MaterialLayerSet?.LayerSetDirection == ".AXIS3." &&
                writtenPortHosts[element].Type == "IFCSLAB")
                (slabsWithWrittenBody ??= []).Add(element);
            TrackTypeAssignment(element, id, deferredStyleItems);
            return id;
        }
        int nextCollision = 2;

        string ProductGuid(IfcElement element, string domain)
        {
            string generated;
            if (element.GlobalId is { } assigned)
            {
                if (!SharesSiteIdentity(element) || terrainKeepsSiteGuid)
                    return assigned;
                generated = IfcGuid.FromKey("site-terrain:" + assigned);
            }
            else
            {
                generated = IfcGuid.FromElementId(element.Id, domain);
                if (duplicatedProductIds.Contains((element.Id, domain)) || productGuids.Contains(generated))
                    generated = IfcGuid.FromKey(domain + ":" + element.DuplicateIdentity);
            }
            while (!productGuids.Add(generated))
                generated = IfcGuid.FromElementId(element.Id, domain + ":" + (nextCollision++).ToString(CultureInfo.InvariantCulture));
            if (element.GlobalId is not null)
                saveWarnings.Add($"IfcSite geometry: written as a separate object with GlobalId '{generated}' because another object keeps '{element.GlobalId}'.");
            return generated;
        }

        bool useTessellation = (Schema == IfcSchema.Ifc4 && UseTessellationInIfc4);
        var materialProfileDefIds = new Dictionary<(IfcProfileDef Profile, IfcVector3? Reference, bool IsCurve), int>();
        int MaterialProfileDefId(IfcMaterialProfile member)
        {
            var key = (member.Profile, member.ProfileXAxis, member.IsCurveProfile);
            if (!materialProfileDefIds.TryGetValue(key, out int id))
            {
                if (member.IsCurveProfile || member.ProfileXAxis is not null || !sharedSweepProfiles.TryGetValue(member.Profile, out id))
                    id = WriteMaterialProfileDef(w, member);
                materialProfileDefIds.Add(key, id);
            }
            return id;
        }
        IfcMaterialProfileSet? CanonicalProfileSet(IfcElement element, IfcMaterialProfileSet? set) =>
            set is not null && ReferenceEquals(set, element.TypeProduct?.MaterialProfileSet) && WrittenType(element) is { } output
                ? writtenTypes[output.Id].MaterialProfileSet ?? set : set;
        int WriteBody(IfcElement element, out List<int>? deferredStyleItems, int? sharedProfile = null)
        {
            // A written type link supplies the inherited appearance; the import snapshot is only a fallback.
            // The final occurrence class (and therefore the validity of the link) is known after writing the body.
            deferredStyleItems = element.SurfaceMaterial is null && element.MaterialIsInherited && element.TypeProduct is not null &&
                element.GetEffectiveMaterial() is not null ? [] : null;
            return WriteElementShape(w, element, bodySubContextId, styleCache, useTessellation, sharedSweepProfiles, sharedProfile, deferredStyleItems);
        }
        int WriteShape(IfcElement element, out List<int>? deferredStyleItems)
        {
            int? sharedProfile = null;
            IfcMaterialProfileSet? set = null;
            if (Schema == IfcSchema.Ifc4)
            {
                set = element.MaterialProfileSet?.ForProfileSet;
                if (set is null && element.MaterialLayerSet is null && element.MaterialConstituentSet is null && element.AssignedMaterial is null && element.RetainedMaterialList is null)
                    set = element.TypeProduct?.MaterialProfileSet;
                if (set is { UnsupportedMemberId: null, OmittedCompositeProfile: false, MaterialProfiles: { Count: 1 } members } && element.Solid is { } sweep)
                {
                    var original = members[0].Profile;
                    if (ReferenceEquals(original, sweep.Profile) || original.Source is { } originalSource && ReferenceEquals(originalSource, sweep.Profile.Source) || original.SourceProfile is { } source && source == sweep.Profile.SourceProfile)
                    {
                        var written = CanonicalProfileSet(element, set)!.MaterialProfiles[0];
                        if (!written.IsCurveProfile && ((ReferenceEquals(sweep.Profile, written.Profile) && written.ProfileXAxis is null) ||
                            (typeAssociations ??= new TypeAssociationComparison(this)).ProfileValuesAgree(sweep.Profile, written)))
                            sharedProfile = MaterialProfileDefId(written);
                    }
                }
            }
            int shape = WriteBody(element, out deferredStyleItems, sharedProfile);
            if (shape > 0 && sharedProfile is null && set is { UnsupportedMemberId: null, OmittedCompositeProfile: false } &&
                (set.CompositeProfile is not null || element.TypeProduct is not null && element.Solid is { } body && set.MaterialProfiles.Any(member =>
                    member.Profile.SourceProfile is { } source && source == body.Profile.SourceProfile)))
            {
                if (element.Solid is null && element.RevolvedSolid is null && element.BooleanResult is null && element.Mesh is not null)
                    saveWarnings.Add($"Element '{element.Name}': the body is written as a mesh and cannot share {(set.CompositeProfile is null ? "a swept profile" : "the composite profile")} with material profile set '{set.Name}'.");
                else
                    saveWarnings.Add($"Element '{element.Name}': the body and material profile set '{set.Name}' are written without a shared swept profile.");
            }
            return shape;
        }


        var siteElementIds = new List<int>();
        var buildingElementIds = new List<int>();
        var storeyPlacementIds = new int[Storeys.Count];
        var spatialFrames = mapped ? new Dictionary<int, (IfcTransform World, string Label, int BakedAxis)>() : null;
        var buildingWorldFrame = IfcTransform.Identity;
        if (spatialFrames is not null)
        {
            var writtenContext = MapPlacementAsWritten(contextFrame);
            buildingWorldFrame = buildingUnderSite
                ? writtenContext.Multiply(siteAsWritten).Multiply(buildingLocalAsWritten)
                : writtenContext.Multiply(buildingLocalAsWritten);
            if (sitePlacementId is int sitePlacement)
                spatialFrames.Add(sitePlacement, (writtenContext.Multiply(siteAsWritten), "site", 0));
            spatialFrames.Add(buildingPlacementId, (buildingWorldFrame, "building", 0));
        }
        for (int sIdx = 0; sIdx < Storeys.Count; sIdx++)
        {
            var storey = Storeys[sIdx];
            var storeyFrame = mapped ? MapSpatialPlacement(storey.ImportedMapPlacement, buildingFrame, contextFrame) : IfcTransform.Identity;
            var storeyLocalFrame = mapped ? MapPlacementRelativeTo(buildingFrame, storeyFrame) : IfcTransform.Identity;
            storeyPlacementIds[sIdx] = PlaceSpatial(buildingPlacementId, storeyLocalFrame);
            if (spatialFrames is not null)
            {
                var localAsWritten = MapPlacementAsWritten(storeyLocalFrame);
                string label = $"storey '{storey.Name}'";
                if (checkedMap is not null)
                    CheckWrittenMapDatum(storeyFrame, buildingAsWritten.Multiply(localAsWritten), spatialShift,
                        checkedMap, label);
                spatialFrames.Add(storeyPlacementIds[sIdx], (buildingWorldFrame.Multiply(localAsWritten), label, 0));
            }
        }

        // The one resolution of the spatial element that an element is saved in: its containment relation and, unless it
        // fills an opening, its placement parent follow it. An element read from the site or building is contained
        // there again while it stays in the storey it was put in.
        ImportedSpatialContainer WrittenContainer(SpatialElement entry) =>
            !entry.IsWritten || (entry.Container == ImportedSpatialContainer.Site && siteId is null)
                ? ImportedSpatialContainer.None : entry.Container;
        int ContainerPlacement(ImportedSpatialContainer container, int storeyPlacementId) => container switch
        {
            ImportedSpatialContainer.Site when sitePlacementId is int sitePlacement => sitePlacement,
            ImportedSpatialContainer.Building => buildingPlacementId,
            _ => storeyPlacementId,
        };

        int? siteElementAxisId = null;
        int BakedProductAxis(int parentPlacementId)
        {
            if (spatialFrames is null)
                return parentPlacementId == sitePlacementId ? siteElementAxisId ??= TranslatedPlacement(-siteOrigin) : worldPlacement3dId;
            // Only actual products need the inverse. An empty hierarchy may have a finite datum with no finite inverse.
            var frame = spatialFrames[parentPlacementId];
            if (frame.BakedAxis == 0)
            {
                var parent = frame.World;
                var inverse = MapPlacementRelativeTo(parent, IfcTransform.Identity);
                var reopened = parent.Multiply(MapPlacementAsWritten(inverse));
                if (!MapVectorsMatch(reopened.Origin, IfcVector3.Zero, MapToleranceMetres / LengthUnit.MetresPerUnit())
                    || !MapVectorsMatch(reopened.X, IfcVector3.UnitX, MapAxisTolerance)
                    || !MapVectorsMatch(reopened.Y, IfcVector3.UnitY, MapAxisTolerance)
                    || !MapVectorsMatch(reopened.Z, IfcVector3.UnitZ, MapAxisTolerance))
                    throw new InvalidDataException($"Cannot write the georeferenced product placement on {frame.Label} without moving its geometry or ports.");
                frame.BakedAxis = WriteMapPlacement(w, inverse, worldPlacement3dId);
                spatialFrames[parentPlacementId] = frame;
            }
            return frame.BakedAxis;
        }

        int Place(IfcElement product, int parentPlacementId, int? axisPlacementId = null)
        {
            if (!elementPlacementMap.TryGetValue(product, out int placementId))
                elementPlacementMap[product] = placementId = w.Add("IFCLOCALPLACEMENT",
                    $"{StepWriter.Ref(parentPlacementId)},{StepWriter.Ref(axisPlacementId ?? worldPlacement3dId)}");
            return placementId;
        }

        // An element is placed relative to its container, but one that fills an opening relative to that opening, which is
        // relative to its host. The host may come later, so climb to the first placed or unfilling host and place down from
        // it. Each filling is climbed once, so elements that fill each other's openings end at a container.
        var climbed = new Stack<(IfcElement Filling, IfcOpeningElement Opening)>();
        int PlaceElement(IfcElement element, int parentPlacementId)
        {
            while (!elementPlacementMap.ContainsKey(element) && openingOfFilling.Remove(element, out var filled))
            {
                climbed.Push((element, filled.Opening));
                (element, parentPlacementId) = (filled.Host,
                    ContainerPlacement(WrittenContainer(filled.Root), storeyPlacementIds[filled.StoreyIndex]));
            }
            // Only the root needs compensation. Openings and fillings inherit the compensated frame.
            if (!elementPlacementMap.TryGetValue(element, out int placementId))
                placementId = Place(element, parentPlacementId, BakedProductAxis(parentPlacementId));
            while (climbed.TryPop(out var next))
                placementId = Place(next.Filling, Place(next.Opening, placementId));
            return placementId;
        }

        var pendingOpeningHosts = new Queue<(IfcElement Host, int EntityId, int PlacementId)>();
        for (int sIdx = 0; sIdx < Storeys.Count; sIdx++)
        {
            var storey = Storeys[sIdx];
            int storeyPlacementId = storeyPlacementIds[sIdx];
            int storeyId = w.Add("IFCBUILDINGSTOREY",
                $"{StepWriter.Str(storey.GlobalId ?? IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(storey.Name)},$,$,{StepWriter.Ref(storeyPlacementId)},$,$,.ELEMENT.,{(storey.ElevationOmitted ? "$" : StepWriter.RealRoundTrip(storey.Elevation))}");
            storeyIds.Add(storeyId);

            var storeyElementIds = new List<int>(storey.Elements.Count);
            // A space is a spatial structure element: it decomposes the storey instead of being contained in it
            var storeySpaceIds = new List<int>(storey.Spaces.Count);

            foreach (var entry in ElementsForSave(storey, inheritedContainment))
            {
                var (element, importedContainer, _, _) = entry;
                var writtenContainer = WrittenContainer(entry);
                int prodPlacementId = PlaceElement(element, ContainerPlacement(writtenContainer, storeyPlacementId));

                int prodShapeId = WriteShape(element, out var deferredStyleItems);

                string elemGuid = ProductGuid(element, "IfcIO");
                string ifcType = ProductTypeForWrite(element);

                int elemId = WriteOccurrence(element, ifcType, elemGuid, prodPlacementId, prodShapeId, deferredStyleItems);
                var containerIds = writtenContainer switch
                {
                    ImportedSpatialContainer.Site => siteElementIds,
                    ImportedSpatialContainer.Building => buildingElementIds,
                    _ => storeyElementIds,
                };
                if (importedContainer != ImportedSpatialContainer.None && writtenContainer == ImportedSpatialContainer.None)
                {
                    if (importedContainer == ImportedSpatialContainer.Unsupported)
                        saveWarnings.Add($"Element '{element.Name}' is saved in storey '{storey.Name}' because its source spatial container is not supported for export.");
                    else
                    {
                        bool containerIsSite = importedContainer == ImportedSpatialContainer.Site;
                        string sourceContainer = containerIsSite ? "site" : "building";
                        string reason = containerIsSite && siteId is null
                            ? "the model writes no site" : "the model writes only one site and one building";
                        saveWarnings.Add($"Element '{element.Name}' is saved in storey '{storey.Name}' instead of its {sourceContainer}, because {reason}.");
                    }
                }
                containerIds.Add(elemId);
                elementEntityMap[element] = elemId;

                // Openings (voids) and fillings
                if (element.Openings.Count > 0) pendingOpeningHosts.Enqueue((element, elemId, prodPlacementId));
                while (pendingOpeningHosts.TryDequeue(out var host))
                {
                    foreach (var opening in host.Host.Openings)
                    {
                        int openPlacementId = Place(opening, host.PlacementId);
                        int openShapeId = WriteBody(opening, out var deferredOpeningStyles);

                        string openGuid = ProductGuid(opening, "IfcIO-Opening");
                        bool isVoidingFeature = string.Equals(opening.IfcType, "IFCVOIDINGFEATURE", StringComparison.OrdinalIgnoreCase);
                        // IfcRelFillsElement requires an IfcOpeningElement, not an arbitrary subtraction feature.
                        bool keepFeature = isVoidingFeature && Schema == IfcSchema.Ifc4 && openShapeId > 0 && opening.Filling is null;
                        if (isVoidingFeature && !keepFeature)
                            saveWarnings.Add($"IfcVoidingFeature '{opening.Name}' was saved as IfcOpeningElement because its schema, body or filling cannot be retained as a voiding feature.");
                        int openElemId = AddIfcProduct(w, keepFeature ? "IFCVOIDINGFEATURE" : "IFCOPENINGELEMENT", openGuid,
                            ownerHistoryId, opening, openPlacementId, openShapeId, saveWarnings, writeSubtractionFeature: true);
                        TrackPortHost(opening, openElemId);
                        TrackTypeAssignment(opening, openElemId, deferredOpeningStyles);
                        elementEntityMap[opening] = openElemId;

                        w.Add("IFCRELVOIDSELEMENT",
                            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(host.EntityId)},{StepWriter.Ref(openElemId)}");

                        WritePropertyAndQuantitySets(w, opening, openElemId, ownerHistoryId, writtenOtherUnits);

                        if (opening.Filling is { } filling)
                        {
                            if (elementEntityMap.TryGetValue(filling, out int existingId))
                            {
                                WriteFillingRelation(openElemId, existingId);
                                continue;
                            }

                            // Let the element loop write a storey member in its own storey, even if it comes later.
                            storeyElements ??= AllElements.ToHashSet();
                            if (storeyElements.Contains(filling))
                            {
                                pendingFillings.Add((openElemId, filling));
                                continue;
                            }

                            int fillPlacementId = Place(filling, openPlacementId);
                            int fillShapeId = WriteShape(filling, out var deferredFillingStyles);

                            string fillGuid = ProductGuid(filling, "IfcIO-Filling");
                            string fillType = ProductTypeForWrite(filling);
                            int fillElemId = WriteOccurrence(filling, fillType, fillGuid, fillPlacementId, fillShapeId, deferredFillingStyles);
                            containerIds.Add(fillElemId);
                            elementEntityMap[filling] = fillElemId;
                            // A filling that only its opening holds has its property and quantity sets written here
                            WritePropertyAndQuantitySets(w, filling, fillElemId, ownerHistoryId, writtenOtherUnits);

                            WriteFillingRelation(openElemId, fillElemId);
                            if (filling.Openings.Count > 0) pendingOpeningHosts.Enqueue((filling, fillElemId, fillPlacementId));
                        }
                    }
                }

                // Property sets & Quantity sets
                WritePropertyAndQuantitySets(w, element, elemId, ownerHistoryId, writtenOtherUnits);
            }

            // Spaces within this storey
            for (int spIdx = 0; spIdx < storey.Spaces.Count; spIdx++)
            {
                var space = storey.Spaces[spIdx];
                int spacePlacementId = w.Add("IFCLOCALPLACEMENT",
                    $"{StepWriter.Ref(storeyPlacementId)},{StepWriter.Ref(BakedProductAxis(storeyPlacementId))}");

                int spaceShapeId = 0;
                List<int>? deferredSpaceStyles = null;
                if (space.GetEffectiveMesh() is not null)
                {
                    spaceShapeId = WriteBody(space, out deferredSpaceStyles);
                }
                string spaceShapeRef = spaceShapeId > 0 ? StepWriter.Ref(spaceShapeId) : "$";

                string spaceGuid = ProductGuid(space, "IfcIO-Space");
                // IFC2X3 InteriorOrExteriorSpace and IFC4 PredefinedType both have INTERNAL, EXTERNAL and NOTDEFINED; an
                // IFC4 space keeps the type it was read with unless its classification was changed
                var importedType = Schema == IfcSchema.Ifc4 ? space.ImportedIfc4PredefinedType : null;
                string intExt = importedType is not null && (importedType != ".USERDEFINED." || space.ObjectType is not null)
                    ? importedType
                    : space.InteriorOrExteriorSpace switch
                    {
                        IfcInternalOrExternal.External => ".EXTERNAL.",
                        IfcInternalOrExternal.NotDefined => ".NOTDEFINED.",
                        _ => ".INTERNAL.",
                    };

                int spaceId = w.Add("IFCSPACE",
                    $"{StepWriter.Str(spaceGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(space.Name)},{StepWriter.Str(space.Description)},{StepWriter.Str(space.ObjectType)},{StepWriter.Ref(spacePlacementId)},{spaceShapeRef},{StepWriter.Str(space.LongName ?? space.Name)},.ELEMENT.,{intExt},{StepWriter.Real(storey.Elevation)}");
                if (space.Ports.Count > 0)
                {
                    if (Schema == IfcSchema.Ifc4) TrackPortHost(space, spaceId);
                    else saveWarnings.Add($"IFC ports and connections on space '{space.Name}' are not written: IFC2x3 requires the port host to be an IfcElement.");
                }
                TrackTypeAssignment(space, spaceId, deferredSpaceStyles);

                storeySpaceIds.Add(spaceId);
                elementEntityMap[space] = spaceId;
                elementPlacementMap[space] = spacePlacementId;

                WritePropertyAndQuantitySets(w, space, spaceId, ownerHistoryId, writtenOtherUnits);
            }

            if (storeyElementIds.Count > 0)
            {
                w.Add("IFCRELCONTAINEDINSPATIALSTRUCTURE",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(storeyElementIds.Select(StepWriter.Ref))},{StepWriter.Ref(storeyId)}");
            }

            if (storeySpaceIds.Count > 0)
            {
                w.Add("IFCRELAGGREGATES",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(storeyId)},{StepWriter.List(storeySpaceIds.Select(StepWriter.Ref))}");
            }
        }

        foreach (var (openingId, filling) in pendingFillings)
            WriteFillingRelation(openingId, elementEntityMap[filling]);

        // Space boundaries: the bounding element may be on a later storey than the space
        var writtenVirtualTargets = new Dictionary<IfcVirtualBoundaryTarget, int>(ReferenceEqualityComparer.Instance);
        foreach (var space in AllSpaces)
        {
            if (elementEntityMap.TryGetValue(space, out int spaceId))
            {
                if (space.OmittedBoundaryWarnings is { } warnings) saveWarnings.AddRange(warnings);
                foreach (var boundary in space.Boundaries)
                {
                    string boundName = string.IsNullOrEmpty(boundary.Name) ? "SpaceBoundary" : boundary.Name;
                    bool isVirtual = boundary.PhysicalOrVirtual == IfcPhysicalOrVirtual.Virtual;
                    int? relatedElemId = null;
                    if (boundary.RelatedBuildingElement is { } related && writtenPortHosts.TryGetValue(related, out var written))
                    {
                        // IFC2x3 WR1 accepts only a virtual element (or omission) for a virtual boundary.
                        // IFC4 CorrectPhysOrVirt also accepts an opening.
                        bool valid = isVirtual
                            ? written.Type == "IFCVIRTUALELEMENT" || (Schema == IfcSchema.Ifc4 && written.Type == "IFCOPENINGELEMENT")
                            : written.Type != "IFCSPACE" && (written.Type != "IFCVIRTUALELEMENT" ||
                                boundary.PhysicalOrVirtual == IfcPhysicalOrVirtual.NotDefined);
                        if (valid) relatedElemId = written.Id;
                        else
                        {
                            saveWarnings.Add($"Boundary '{boundName}' of space '{space.Name}' cannot reference written {written.Type} in {Schema}.");
                            if (!isVirtual) continue;
                        }
                    }
                    if (relatedElemId is null && boundary.ImportedVirtualTarget is { } target &&
                        virtualTargetGuids.TryGetValue(target, out string? targetGuid) &&
                        boundary.RelatedBuildingElement is null && boundary.PhysicalOrVirtual != IfcPhysicalOrVirtual.Physical)
                    {
                        if (!writtenVirtualTargets.TryGetValue(target, out int virtualId))
                        {
                            virtualId = w.Add("IFCVIRTUALELEMENT",
                                $"{StepWriter.Str(targetGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(target.Name)},{StepWriter.Str(target.Description)},{StepWriter.Str(target.ObjectType)},$,$,{StepWriter.Str(target.Tag)}");
                            writtenVirtualTargets.Add(target, virtualId);
                        }
                        relatedElemId = virtualId;
                    }
                    if (relatedElemId is null)
                    {
                        // IFC2x3 permits omission for virtual and unclassified boundaries only; IFC4 requires an element.
                        if (boundary.PhysicalOrVirtual == IfcPhysicalOrVirtual.Physical || (Schema == IfcSchema.Ifc4 && !isVirtual))
                        {
                            saveWarnings.Add($"Boundary '{boundName}' of space '{space.Name}' is not written: {Schema} requires a bounding element for this boundary.");
                            continue;
                        }
                        if (Schema == IfcSchema.Ifc4)
                            relatedElemId = w.Add("IFCVIRTUALELEMENT",
                                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(boundName)},$,$,$,$,$");
                    }
                    string relatedRef = relatedElemId.HasValue ? StepWriter.Ref(relatedElemId.Value) : "$";
                    string physVirt = boundary.PhysicalOrVirtual switch
                    {
                        IfcPhysicalOrVirtual.Virtual => ".VIRTUAL.",
                        IfcPhysicalOrVirtual.NotDefined => ".NOTDEFINED.",
                        _ => ".PHYSICAL.",
                    };
                    string intExtBound = boundary.InternalOrExternal switch
                    {
                        IfcInternalOrExternal.External => ".EXTERNAL.",
                        IfcInternalOrExternal.NotDefined => ".NOTDEFINED.",
                        _ => ".INTERNAL.",
                    };
                    if (boundary.ImportedExternalKind is { } externalKind)
                    {
                        if (Schema == IfcSchema.Ifc4) intExtBound = externalKind;
                        else saveWarnings.Add($"Boundary '{boundName}' of space '{space.Name}': {externalKind} is written as {intExtBound} in {Schema}.");
                    }

                    string? connectionGeometry = boundary.ImportedConnectionGeometryId is int geometryId
                        ? $"connection geometry #{geometryId}" : boundary.ConnectionGeometry is not null ? "connection geometry" : null;
                    if (connectionGeometry is not null)
                        saveWarnings.Add($"Boundary '{boundName}' of space '{space.Name}': {connectionGeometry} is not written.");
                    w.Add("IFCRELSPACEBOUNDARY",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(boundName)},{StepWriter.Str(boundary.Description)},{StepWriter.Ref(spaceId)},{relatedRef},$,{physVirt},{intExtBound}");
                }
            }
        }

        void WriteFillingRelation(int openingId, int fillingId) => w.Add("IFCRELFILLSELEMENT",
            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(openingId)},{StepWriter.Ref(fillingId)}");

        // 7. RelDefinesByType
        foreach (var (typeEntityId, elemIds) in typeToElementsMap)
        {
            w.Add("IFCRELDEFINESBYTYPE",
                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(elemIds.Select(StepWriter.Ref))},{StepWriter.Ref(typeEntityId)}");
        }
        if (Schema == IfcSchema.Ifc4)
        {
            var declared = typeIdMap.Where(pair => pair.Key.DeclaredInProject).Select(pair => pair.Value.Id).Distinct().ToArray();
            if (declared.Length > 0)
                w.Add("IFCRELDECLARES", $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(projectId)},{StepWriter.List(declared.Select(StepWriter.Ref))}");
        }

        WriteClassifications(w,
            elementEntityMap.Select(e => (e.Key.Classifications, e.Value))
                .Concat(writtenTypes.Select(t => (t.Value.Classifications, t.Key))),
            ownerHistoryId);

        if (storeyIds.Count > 0)
        {
            w.Add("IFCRELAGGREGATES",
                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(buildingId)},{StepWriter.List(storeyIds.Select(StepWriter.Ref))}");
        }

        foreach (var (containedIds, containerId) in new[] { (siteElementIds, siteId), (buildingElementIds, buildingId) })
        {
            if (containedIds.Count > 0 && containerId is int container)
                w.Add("IFCRELCONTAINEDINSPATIALSTRUCTURE",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(containedIds.Select(StepWriter.Ref))},{StepWriter.Ref(container)}");
        }

        // 8. Systems and Groups
        void WriteGroupDefinitions(IfcGroup group, int id)
        {
            WriteOccurrencePropertySets(w, group.PropertySets, id, ownerHistoryId, writtenOtherUnits);
            if (group.OmittedQuantitySetNames is { } names)
                foreach (string name in names)
                    saveWarnings.Add($"Group '{group.Name}': quantity set '{name}' is not written.");
        }

        foreach (var sys in Systems)
        {
            string sysGuid = sys.GlobalId ?? IfcGuid.NewGuid();
            int sysId = (Schema == IfcSchema.Ifc4)
                ? w.Add("IFCDISTRIBUTIONSYSTEM", $"{StepWriter.Str(sysGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(sys.Name)},{StepWriter.Str(sys.Description)},{StepWriter.Str(sys.SystemType)},$,.NOTDEFINED.")
                : w.Add("IFCSYSTEM", $"{StepWriter.Str(sysGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(sys.Name)},{StepWriter.Str(sys.Description)},{StepWriter.Str(sys.SystemType)}");
            WriteGroupDefinitions(sys, sysId);

            var memberIds = new List<int>();
            foreach (var elem in sys.Elements)
            {
                if (elementEntityMap.TryGetValue(elem, out int memberId))
                {
                    memberIds.Add(memberId);
                }
            }

            if (memberIds.Count > 0)
            {
                w.Add("IFCRELASSIGNSTOGROUP",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(memberIds.Select(StepWriter.Ref))},$,{StepWriter.Ref(sysId)}");
            }
        }

        foreach (var grp in Groups)
        {
            string grpGuid = grp.GlobalId ?? IfcGuid.NewGuid();
            int grpId = w.Add("IFCGROUP",
                $"{StepWriter.Str(grpGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(grp.Name)},{StepWriter.Str(grp.Description)},$");
            WriteGroupDefinitions(grp, grpId);

            var memberIds = new List<int>();
            foreach (var elem in grp.Elements)
            {
                if (elementEntityMap.TryGetValue(elem, out int memberId))
                {
                    memberIds.Add(memberId);
                }
            }

            if (memberIds.Count > 0)
            {
                w.Add("IFCRELASSIGNSTOGROUP",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(memberIds.Select(StepWriter.Ref))},$,{StepWriter.Ref(grpId)}");
            }
        }

        // Zones (IFCZONE)
        foreach (var zone in Zones)
        {
            string zoneGuid = zone.GlobalId ?? IfcGuid.NewGuid();
            int zoneId = w.Add("IFCZONE",
                $"{StepWriter.Str(zoneGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(zone.Name)},{StepWriter.Str(zone.Description)},{StepWriter.Str(zone.ZoneType)}{(Schema == IfcSchema.Ifc4 ? ",$" : "")}");
            WriteGroupDefinitions(zone, zoneId);

            var spaceMemberIds = new List<int>();
            foreach (var space in zone.Spaces)
            {
                if (elementEntityMap.TryGetValue(space, out int sId))
                {
                    spaceMemberIds.Add(sId);
                }
            }

            if (spaceMemberIds.Count > 0)
            {
                w.Add("IFCRELASSIGNSTOGROUP",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(spaceMemberIds.Select(StepWriter.Ref))},$,{StepWriter.Ref(zoneId)}");
            }
        }

        // 4D Construction Work Schedules (IFCWORKSCHEDULE, IFCTASK, IFCTASKTIME, IFCRELASSIGNSTOPROCESS, IFCRELSEQUENCE)
        // A task in several schedules is written once, with its declaration, nesting and sequences, and assigned to each
        var taskEntityMap = new Dictionary<Model.Sequence.IfcTask, (int Id, double? DurationSeconds)>();
        // IFC2X3 dates are IFCDATEANDTIME entities, shared by equal dates
        var dates = new Ifc2x3Dates(w);
        var declaredTaskIds = new HashSet<int>();
        var nestedTasks = new HashSet<Model.Sequence.IfcTask>();
        static string Measure(double? seconds) => seconds is double value ? StepWriter.RealRoundTrip(value) : "$";
        // An IFC2X3 time control belongs to one assignment, so a task in several schedules gets one in each
        int Ifc2x3TimeControl(Model.Sequence.IfcTaskTime time, double? durationSeconds)
        {
            string Date(DateTime? value, int index) => dates.ScheduleRef(value, time.Ifc2x3Dates, index);
            var status = time.Ifc2x3Status;
            string critical = status?.IsCritical is bool flag ? (flag ? ".T." : ".F.") : "$";
            string completion = time.Completion is > 0 and var ratio && double.IsFinite(ratio) ? StepWriter.RealRoundTrip(ratio) : "$";
            return w.Add("IFCSCHEDULETIMECONTROL",
                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(time.Name)},$,$," +
                $"{Date(time.ActualStartDate, 5)},{Date(time.EarlyStartDate, 6)},{Date(time.LateStartDate, 7)},{Date(time.PlannedStartDate, 8)}," +
                $"{Date(time.ActualFinishDate, 9)},{Date(time.EarlyFinishDate, 10)},{Date(time.LateFinishDate, 11)},{Date(time.PlannedFinishDate, 12)}," +
                $"{Measure(durationSeconds)},{Measure(status?.ActualDuration)},{Measure(status?.RemainingTime)},{Measure(status?.FreeFloat)},{Measure(status?.TotalFloat)}," +
                $"{critical},{dates.SelectRef(status?.StatusTime)},{Measure(status?.StartFloat)},{Measure(status?.FinishFloat)},{completion}");
        }
        foreach (var ws in WorkSchedules)
        {
            string wsGuid = ws.GlobalId ?? IfcGuid.NewGuid();
            string wsStartStr = ws.StartTime.HasValue ? StepWriter.Str(Ifc4DateTime(ws.StartTime.Value)) : "$";
            string wsFinStr = ws.FinishTime.HasValue ? StepWriter.Str(Ifc4DateTime(ws.FinishTime.Value)) : "$";
            // Both schemas require a start time: without one, the earliest planned task start or else the creation date
            DateTime? earliestStart = ws.AllTasks.Select(t => t.Time?.PlannedStartDate).Where(d => d.HasValue).MinBy(d => Instant(d!.Value));
            string ifc4Start = ScheduleDate(ws.StartTime ?? earliestStart ?? ws.CreationDate);
            string totalFloat = ws.TotalFloat is { } wsFloat ? StepWriter.Str(System.Xml.XmlConvert.ToString(wsFloat)) : "$";
            string? controlType = ws.Ifc2x3ControlType;
            if (Schema == IfcSchema.Ifc2x3 && controlType == ".USERDEFINED." && string.IsNullOrWhiteSpace(ws.Ifc2x3UserDefinedControlType))
            {
                saveWarnings.Add($"The user-defined work control type of schedule '{ws.Name}' is omitted because it has no UserDefinedControlType label.");
                controlType = null;
            }
            string Ifc2x3ScheduleDate(DateTime? value, int index, DateTime? fallback = null) =>
                dates.ScheduleRef(value, ws.Ifc2x3Dates, index, fallback);
            int wsId = (Schema == IfcSchema.Ifc4)
                ? w.Add("IFCWORKSCHEDULE", $"{StepWriter.Str(wsGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(ws.Name)},{StepWriter.Str(ws.Description)},{StepWriter.Str(ws.Ifc4ObjectType)},$,{StepWriter.Str(Ifc4DateTime(ws.CreationDate))},$,$,$,{totalFloat},{ifc4Start},{wsFinStr},{ws.Ifc4PredefinedType ?? "$"}")
                : w.Add("IFCWORKSCHEDULE", $"{StepWriter.Str(wsGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(ws.Name)},{StepWriter.Str(ws.Description)},$,{StepWriter.Str(ws.Ifc2x3Identifier ?? string.Empty)},{Ifc2x3ScheduleDate(ws.CreationDate, 6)},$,{StepWriter.Str(ws.Ifc2x3Purpose)},{Measure(ws.Ifc2x3DurationSeconds)},{Measure(ws.Ifc2x3TotalFloatSeconds ?? ws.TotalFloat?.TotalSeconds)},{Ifc2x3ScheduleDate(ws.StartTime, 11, earliestStart ?? ws.CreationDate)},{Ifc2x3ScheduleDate(ws.FinishTime, 12)},{controlType ?? "$"},{StepWriter.Str(ws.Ifc2x3UserDefinedControlType)}");

            foreach (var task in ws.AllTasks)
            {
                if (taskEntityMap.TryGetValue(task, out var writtenTask))
                {
                    // IFC2X3 assigns the task to this schedule too, with a time control of its own for the same time
                    if (Schema == IfcSchema.Ifc2x3)
                        w.Add("IFCRELASSIGNSTASKS",
                            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(writtenTask.Id)}),$,{StepWriter.Ref(wsId)}," +
                            $"{(task.Time is { } sharedTime ? StepWriter.Ref(Ifc2x3TimeControl(sharedTime, writtenTask.DurationSeconds)) : "$")}");
                    continue;
                }
                string tGuid = task.GlobalId ?? IfcGuid.NewGuid();
                // IFC4 has no safety task type; it is written as user-defined, named in ObjectType
                string tTypeStr = task.TaskType == Model.Sequence.IfcTaskType.Safety ? ".USERDEFINED." : $".{task.TaskType.ToString().ToUpperInvariant()}.";
                // A user-defined task needs ObjectType: its imported label, or a name the model gives it
                string taskObjectType = task.TaskType switch
                {
                    Model.Sequence.IfcTaskType.Safety => StepWriter.Str("SAFETY"),
                    Model.Sequence.IfcTaskType.UserDefined => StepWriter.Str(task.Ifc4ObjectType ?? "USERDEFINED"),
                    _ => "$",
                };
                string? explicitDuration = task.Time?.ScheduleDuration;
                if (Schema == IfcSchema.Ifc4 && explicitDuration is not null && !Model.Sequence.IfcLagTime.IsValidDuration(explicitDuration))
                    throw new InvalidOperationException($"Task '{task.Name}' has an invalid ScheduleDuration. Expected an IFC duration, such as PT2H or P1M.");
                bool keepIfc2x3Timing = Schema == IfcSchema.Ifc2x3 && task.Time?.Ifc2x3DurationEdited != true && task.Ifc2x3ImportedTiming == task.CurrentTiming;
                // Do not turn inferred dates into a stored duration that could override an imported IFC4 flag on reopen
                bool keepIfc4Flag = Schema == IfcSchema.Ifc4 && task.ImportedIsMilestone is not null;
                TimeSpan? fixedDuration = explicitDuration is not null ? Model.Sequence.IfcLagTime.ReadFixedDuration(explicitDuration)
                    : keepIfc2x3Timing && task.Time?.Ifc2x3DurationNotImported == true ? null
                    : keepIfc4Flag ? (task.Time?.Duration == task.Time?.Ifc4InferredDuration ? null : task.Time?.Duration)
                    : task.Time?.Duration ?? Model.Sequence.IfcTaskTime.DurationBetween(task.Time?.PlannedStartDate, task.Time?.PlannedFinishDate);
                double? durationSeconds = null;
                if (Schema == IfcSchema.Ifc2x3)
                    durationSeconds = explicitDuration is not null ? ReadIfc2x3DurationSeconds(explicitDuration, fixedDuration)
                        : task.Time?.UneditedIfc2x3DurationSeconds ?? fixedDuration?.TotalSeconds;
                if (Schema == IfcSchema.Ifc2x3 && explicitDuration is not null && durationSeconds is null)
                    saveWarnings.Add($"The duration '{explicitDuration}' of task '{task.Name}' is omitted because IFC2X3 requires a fixed number of seconds.");
                // IFC2X3's explicit flag is independent of the duration until the task's timing is edited. Otherwise an
                // explicit duration decides, and a task whose time gives none keeps the IFC4 flag it was read with.
                bool isMilestone = keepIfc2x3Timing && task.ImportedIsMilestone is bool kept ? kept
                    : explicitDuration is not null ? task.Time!.IsMilestone
                    : durationSeconds is double seconds ? seconds == 0
                    : fixedDuration is null ? Schema == IfcSchema.Ifc4 && task.ImportedIsMilestone == true
                    : fixedDuration == TimeSpan.Zero;
                string isMileStr = isMilestone ? ".T." : ".F.";

                int? timeId = null;
                if (task.Time is not null)
                {
                    string pStart = task.Time.PlannedStartDate.HasValue ? StepWriter.Str(Ifc4DateTime(task.Time.PlannedStartDate.Value)) : "$";
                    string pFin = task.Time.PlannedFinishDate.HasValue ? StepWriter.Str(Ifc4DateTime(task.Time.PlannedFinishDate.Value)) : "$";
                    string aStart = task.Time.ActualStartDate.HasValue ? StepWriter.Str(Ifc4DateTime(task.Time.ActualStartDate.Value)) : "$";
                    string aFin = task.Time.ActualFinishDate.HasValue ? StepWriter.Str(Ifc4DateTime(task.Time.ActualFinishDate.Value)) : "$";
                    // Completion is a positive ratio in both schemas: a task not started has none
                    string compStr = task.Time.Completion is > 0 and var completion && double.IsFinite(completion) ? StepWriter.RealRoundTrip(completion) : "$";

                    if (Schema == IfcSchema.Ifc4)
                    {
                        string duration = explicitDuration is not null ? StepWriter.Str(explicitDuration)
                            : fixedDuration is { } span ? StepWriter.Str(System.Xml.XmlConvert.ToString(span)) : "$";
                        timeId = w.Add("IFCTASKTIME",
                            $"{StepWriter.Str(task.Time.Name)},$,$,{task.Time.Ifc4DurationType ?? "$"},{duration},{pStart},{pFin},{ScheduleDate(task.Time.EarlyStartDate)},{ScheduleDate(task.Time.EarlyFinishDate)},{ScheduleDate(task.Time.LateStartDate)},{ScheduleDate(task.Time.LateFinishDate)},$,$,$,$,$,{aStart},{aFin},$,{compStr}");
                    }
                    else
                    {
                        timeId = Ifc2x3TimeControl(task.Time, durationSeconds);
                    }
                }

                string timeRef = timeId.HasValue ? StepWriter.Ref(timeId.Value) : "$";
                string prioStr = task.Priority.HasValue ? StepWriter.Number(task.Priority.Value) : "$";
                string? ifc2x3ObjectType = task.Ifc2x3ObjectType is { } sourceType && sourceType.Type == task.TaskType
                    ? sourceType.Label : task.TaskType.ToString().ToUpperInvariant();
                int taskId = (Schema == IfcSchema.Ifc4)
                    ? w.Add("IFCTASK", $"{StepWriter.Str(tGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(task.Name)},{StepWriter.Str(task.Description)},{taskObjectType},{StepWriter.Str(task.Identification)},$,{StepWriter.Str(task.Status)},$,{isMileStr},{prioStr},{timeRef},{tTypeStr}")
                    : w.Add("IFCTASK", $"{StepWriter.Str(tGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(task.Name)},{StepWriter.Str(task.Description)},{StepWriter.Str(ifc2x3ObjectType)},{StepWriter.Str(task.Identification ?? string.Empty)},{StepWriter.Str(task.Status)},$,{isMileStr},{prioStr}");

                taskEntityMap[task] = (taskId, durationSeconds);
                // IFC2X3 assigns each task, with its time if it has one, to the schedule in a relation of its own
                if (Schema == IfcSchema.Ifc2x3)
                    w.Add("IFCRELASSIGNSTASKS",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(taskId)}),$,{StepWriter.Ref(wsId)},{timeRef}");

                // Assign elements via IFCRELASSIGNSTOPROCESS
                var assignedElemIds = new List<int>();
                foreach (var el in task.AssignedElements)
                {
                    if (elementEntityMap.TryGetValue(el, out int elId))
                    {
                        assignedElemIds.Add(elId);
                    }
                }
                if (assignedElemIds.Count > 0)
                {
                    w.Add("IFCRELASSIGNSTOPROCESS",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(assignedElemIds.Select(StepWriter.Ref))},$,{StepWriter.Ref(taskId)},$");
                }
            }

            // IFC4 declares the root tasks in the project and assigns them to the schedule
            var scheduleTaskIds = ws.RootTasks.Select(task => taskEntityMap[task].Id).Distinct().ToList();
            if (Schema == IfcSchema.Ifc4 && scheduleTaskIds.Count > 0)
            {
                var undeclared = scheduleTaskIds.Where(declaredTaskIds.Add).ToList();
                if (undeclared.Count > 0)
                    w.Add("IFCRELDECLARES",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(projectId)},{StepWriter.List(undeclared.Select(StepWriter.Ref))}");
                w.Add("IFCRELASSIGNSTOCONTROL",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(scheduleTaskIds.Select(StepWriter.Ref))},$,{StepWriter.Ref(wsId)}");
            }

            // Subtasks, which the reader takes from IFCRELNESTS
            foreach (var task in ws.AllTasks)
            {
                var subTaskIds = task.SubTasks.Where(taskEntityMap.ContainsKey).Select(sub => taskEntityMap[sub].Id).ToList();
                if (subTaskIds.Count > 0 && nestedTasks.Add(task) && taskEntityMap.TryGetValue(task, out var parentTask))
                {
                    w.Add("IFCRELNESTS",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(parentTask.Id)},{StepWriter.List(subTaskIds.Select(StepWriter.Ref))}");
                }
            }
        }

        // Sequence relationships (IFCRELSEQUENCE)
        var sequencedTasks = new HashSet<Model.Sequence.IfcTask>();
        foreach (var ws in WorkSchedules)
        {
            foreach (var task in ws.AllTasks)
            {
                if (!sequencedTasks.Add(task) || !taskEntityMap.TryGetValue(task, out var predecessor)) continue;
                int relProcId = predecessor.Id;

                foreach (var succ in task.Successors)
                {
                    if (taskEntityMap.TryGetValue(succ.RelatedProcess, out var successor))
                    {
                        int succId = successor.Id;
                        string seqEnum = succ.SequenceType switch
                        {
                            Model.Sequence.IfcSequenceType.StartToStart => ".START_START.",
                            Model.Sequence.IfcSequenceType.StartToFinish => ".START_FINISH.",
                            Model.Sequence.IfcSequenceType.FinishToFinish => ".FINISH_FINISH.",
                            _ => ".FINISH_START."
                        };
                        if (Schema == IfcSchema.Ifc4)
                        {
                            string lagRef = "$";
                            if (succ.Lag is { } lag)
                            {
                                string lagType = lag.DurationType switch
                                {
                                    Model.Sequence.IfcLagDurationType.ElapsedTime => ".ELAPSEDTIME.",
                                    Model.Sequence.IfcLagDurationType.WorkTime => ".WORKTIME.",
                                    _ => ".NOTDEFINED.",
                                };
                                string value = lag.Duration is { } duration
                                    ? $"IFCDURATION({StepWriter.Str(duration)})"
                                    : $"IFCRATIOMEASURE({StepWriter.RealRoundTrip(lag.Ratio!.Value)})";
                                lagRef = StepWriter.Ref(w.Add("IFCLAGTIME", $"$,$,$,{value},{lagType}"));
                            }

                            w.Add("IFCRELSEQUENCE",
                                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,{StepWriter.Str(succ.Description)},{StepWriter.Ref(relProcId)},{StepWriter.Ref(succId)},{lagRef},{seqEnum},$");
                        }
                        else
                        {
                            // IFC2X3 requires the lag, as elapsed seconds, and has no user-defined sequence
                            double? lag = Ifc2x3Lag(predecessor.DurationSeconds, succ, out string? unwritable);
                            if (unwritable is not null)
                                saveWarnings.Add($"The lag from task '{task.Name}' to '{succ.RelatedProcess.Name}' is written as no lag, since {unwritable}.");
                            string seq2x3 = succ.SequenceType is Model.Sequence.IfcSequenceType.UserDefined or Model.Sequence.IfcSequenceType.NotDefined ? ".NOTDEFINED." : seqEnum;
                            w.Add("IFCRELSEQUENCE",
                                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,{StepWriter.Str(succ.Description)},{StepWriter.Ref(relProcId)},{StepWriter.Ref(succId)},{StepWriter.RealRoundTrip(lag ?? 0)},{seq2x3}");
                        }
                    }
                }
            }
        }

        // 5D Cost Schedules & Cost Items (IFCCOSTSCHEDULE, IFCCOSTITEM, IFCCOSTVALUE, IFCRELASSIGNSTOCONTROL, IFCRELNESTS)
        int? costMetreId = LengthUnit == IfcLengthUnit.Metre ? lengthUnitId : null;
        int? costKilogramId = null;
        int? costSecondId = null;
        var contextCountUnits = new Dictionary<string, int>(StringComparer.Ordinal);
        int ContextCountUnit(string name)
        {
            if (contextCountUnits.TryGetValue(name, out int unit)) return unit;
            int dimensions = w.Add("IFCDIMENSIONALEXPONENTS", "0,0,0,0,0,0,0");
            unit = w.Add("IFCCONTEXTDEPENDENTUNIT", $"{StepWriter.Ref(dimensions)},.USERDEFINED.,{StepWriter.Str(name)}");
            contextCountUnits.Add(name, unit);
            return unit;
        }
        string ContextBasis(double denominator, int unit, string measure = "IFCCOUNTMEASURE") =>
            StepWriter.Ref(w.Add("IFCMEASUREWITHUNIT", $"{measure}({StepWriter.RealRoundTrip(denominator)}),{StepWriter.Ref(unit)}"));
        var sourceCostUnitIds = new Dictionary<SourceCostUnit, int>();
        // A cost item in several schedules is written once, with its nesting, and assigned to each
        var itemEntityMap = new Dictionary<Model.Cost.IfcCostItem, int>();
        // An item in a schedule of rates is priced per unit of its basis in every schedule it is in
        var catalogueItems = CostSchedules.Where(s => s.ScheduleType == Model.Cost.IfcCostScheduleType.ScheduleOfRates)
            .SelectMany(s => s.AllCostItems).ToHashSet();
        if (Schema == IfcSchema.Ifc4)
        {
            var implicitRateCurrencies = new Dictionary<Model.Cost.IfcCostItem, string>();
            foreach (var schedule in CostSchedules)
                foreach (var item in schedule.AllCostItems)
                {
                    if (!item.UnitRate.HasValue || item.ExplicitRateCurrency is not null) continue;
                    if (!implicitRateCurrencies.TryAdd(item, schedule.Currency) &&
                        !implicitRateCurrencies[item].Equals(schedule.Currency, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Cost item '{item.Name}' is shared by schedules with different currencies. Set its UnitRateCurrency before saving IFC4.");
                }
        }
        var nestedCostItems = new HashSet<Model.Cost.IfcCostItem>();
        var costScheduleIdentifiers = Schema == IfcSchema.Ifc2x3
            ? CostSchedules.Select(schedule => schedule.Ifc2x3Identification).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : null;
        foreach (var cs in CostSchedules)
        {
            string csGuid = cs.GlobalId ?? IfcGuid.NewGuid();
            string csIdentifier = cs.Ifc2x3Identification ?? csGuid;
            if (costScheduleIdentifiers is not null && cs.Ifc2x3Identification is null)
                for (int suffix = 1; !costScheduleIdentifiers.Add(csIdentifier); suffix++)
                    csIdentifier = string.Create(CultureInfo.InvariantCulture, $"{csGuid}-{suffix}");
            string ifc2x3Update = Schema != IfcSchema.Ifc2x3 ? "$" :
                cs.Ifc2x3Update.Retained ? dates.SelectRef(cs.Ifc2x3Update.Source) : dates.Ref(cs.UpdateDate);
            int csId = (Schema == IfcSchema.Ifc4)
                ? w.Add("IFCCOSTSCHEDULE", $"{StepWriter.Str(csGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(cs.Name)},{StepWriter.Str(cs.Description)},{Ifc4CostScheduleObjectType(cs)},$,{Ifc4CostScheduleType(cs.ScheduleType)},{StepWriter.Str(cs.Status)},$,{StepWriter.Str(Ifc4DateTime(cs.UpdateDate))}")
                : w.Add("IFCCOSTSCHEDULE", $"{StepWriter.Str(csGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(cs.Name)},{StepWriter.Str(cs.Description)},{Ifc4CostScheduleObjectType(cs)},$,$,$,{StepWriter.Str(cs.Status)},$,{ifc2x3Update},{StepWriter.Str(csIdentifier)},{Ifc4CostScheduleType(cs.ScheduleType)}");

            // Neither schema has a schedule currency attribute.
            string? scheduleCurrency = string.IsNullOrWhiteSpace(cs.Currency) ? projectCurrency : cs.Currency;
            if (scheduleCurrency is not null && scheduleCurrency != projectCurrency)
            {
                int property = w.Add("IFCPROPERTYSINGLEVALUE", $"'Currency',$,IFCLABEL({StepWriter.Str(scheduleCurrency)}),$");
                int set = w.Add("IFCPROPERTYSET",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(CostSchedulePropertySetName)},$,({StepWriter.Ref(property)})");
                w.Add("IFCRELDEFINESBYPROPERTIES",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(csId)}),{StepWriter.Ref(set)}");
            }
            var csItemIds = new List<int>();

            foreach (var item in cs.AllCostItems)
            {
                if (itemEntityMap.TryGetValue(item, out int writtenItemId))
                {
                    if (cs.RootCostItems.Contains(item)) csItemIds.Add(writtenItemId);
                    continue;
                }
                string ciGuid = item.GlobalId ?? IfcGuid.NewGuid();
                if (item.Ifc2x3IncompatibleQuantityUnits)
                    throw new InvalidOperationException($"Cost item '{item.Name}' has incompatible quantity units that cannot be written back.");
                if (Schema == IfcSchema.Ifc2x3 && (item.Ifc2x3UnrepresentableQuantity || item.Quantity is double quantityValue && !double.IsFinite(quantityValue)))
                    throw new InvalidOperationException($"Cost item '{item.Name}' has a quantity that cannot be written as a finite IFC2X3 measure.");

                // Cost values are IFCCOSTVALUE: IFC4 lists them on the item, IFC2X3 associates them with it. IFC2X3 has
                // eight attributes and requires CostType where IFC4 has Category. IFC4 multiplies
                // the values by the item's quantities if it lists any, so it lists them only for a unit rate without
                // other values; otherwise the values are totals, as the model's, and the quantity and rate are defined
                // on the item.
                bool ifc4 = Schema == IfcSchema.Ifc4;
                var contextRate = ifc4 || item.Ifc2x3ContextRate?.Unit != item.UnitBasis ? null : item.Ifc2x3ContextRate;
                var physicalContext = !ifc4 && item.Ifc2x3PhysicalQuantityUnit?.Name == item.UnitBasis ? item.Ifc2x3PhysicalQuantityUnit : null;
                int NamedUnit(Model.Cost.Ifc2x3PhysicalContextUnit named)
                {
                    int dimensions = w.Add("IFCDIMENSIONALEXPONENTS", named.Dimensions);
                    return w.Add("IFCCONTEXTDEPENDENTUNIT", $"{StepWriter.Ref(dimensions)},{named.UnitType},{StepWriter.Str(named.Name)}");
                }
                int? physicalContextUnit = physicalContext is { } physical ? NamedUnit(physical) : null;
                string? contextLabel = (contextRate is { PhysicalMeasure: null } countRate ? countRate.Unit : null) ??
                    (!ifc4 && item.Ifc2x3QuantityContextUnit == item.UnitBasis ? item.Ifc2x3QuantityContextUnit : null);
                int? contextCountUnit = contextLabel is not null ? ContextCountUnit(contextLabel) : null;
                bool pricedAsRead = item.Ifc2x3PricedQuantity == (item.Quantity, item.UnitBasis);
                var sourceQuantities = !ifc4 && pricedAsRead && item.Ifc2x3SourceQuantities is { UsesNamedUnit: true } exactNamed
                    ? exactNamed : item.UnitBasis is null && item.Quantity.HasValue
                        ? (ifc4 ? item.Ifc4SourceQuantities : item.Ifc2x3SourceQuantities) : null;
                if (sourceQuantities is { UsesNamedUnit: false } && item.Quantity != sourceQuantities.RawTotal)
                    throw new InvalidOperationException($"Cost item '{item.Name}' has original quantities with no common writable scale. Set a unit basis with the new quantity.");
                string QuantityType() => sourceQuantities?.Rows[0].Kind ?? physicalContext?.QuantityType ??
                    (contextCountUnit.HasValue ? "IFCQUANTITYCOUNT" : QuantityKindOfLabel(item.UnitBasis) ?? "IFCQUANTITYCOUNT");
                // An item built with sub-items totals them, written as a roll-up of every category; one read from IFC4
                // keeps its own values and its roll-up, if it has one
                bool aggregate = ifc4 && item.SubCostItems.Count > 0 && !item.Ifc4BillsOwnValues;
                string rateCurrency = item.ExplicitRateCurrency ?? cs.Currency;
                bool rateTimesQuantity = !aggregate && item.CostValues.Count == 0 && item.UnitRate.HasValue && item.Quantity.HasValue &&
                    item.UnitRateBilled;
                double? directRollupQuantity = ifc4 ? item.DirectRollupQuantity : null;
                bool rateWithoutQuantity = ifc4 && !aggregate && item.CostValues.Count == 0 && item.UnitRate.HasValue && !item.Quantity.HasValue;
                var sourceQuote = rateWithoutQuantity && item.Ifc4StandaloneQuote is { } quote &&
                    item.UnitRate == quote.Rate && item.UnitBasis == quote.Label ? item.Ifc4StandaloneQuote : null;
                // Keep an unchanged native quote, or write a newly authored catalogue price per unit of its basis.
                bool standaloneRate = sourceQuote.HasValue || (rateWithoutQuantity && catalogueItems.Contains(item) &&
                    item.UnitBasis?.Trim().ToLowerInvariant() is "m" or "lm" or "m2" or "sqm" or "m3" or "cum" or "kg" or "s");
                const string costValueType = "IFCCOSTVALUE";
                string costValueTail = ifc4 ? ",$,$,$" : ",$";
                string Money(double amount, string? currency)
                {
                    if (!ifc4 && !double.IsFinite(amount))
                        throw new InvalidOperationException($"Cost item '{item.Name}' has a monetary value that cannot be written as a finite IFC2X3 measure.");
                    // With no project monetary unit, IfcIO can recover a bare amount's currency from its schedule.
                    if (!string.IsNullOrWhiteSpace(currency) && !IsMonetaryUnit(currency) &&
                        !currency.Equals(projectCurrency, StringComparison.OrdinalIgnoreCase))
                    {
                        string fallback = projectCurrency is null && currency.Equals(scheduleCurrency, StringComparison.OrdinalIgnoreCase)
                            ? "IfcIO records it only in the schedule's currency property"
                            : $"it may read back in {projectCurrency ?? "USD"}";
                        saveWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                            $"An amount of {amount} {currency} of cost item '{item.Name}' is written without a monetary unit, which IFC2X3 does not define for this currency; {fallback}."));
                    }
                    return !IsMonetaryUnit(currency) || currency!.Equals(projectCurrency, StringComparison.OrdinalIgnoreCase)
                        ? $"IFCMONETARYMEASURE({StepWriter.RealRoundTrip(amount)})"
                        : StepWriter.Ref(w.Add("IFCMEASUREWITHUNIT", $"IFCMONETARYMEASURE({StepWriter.RealRoundTrip(amount)}),{StepWriter.Ref(MonetaryUnit(currency))}"));
                }
                var appliedValIds = new List<int>();
                // A basis of length, area or volume, in metres, square metres or cubic metres
                string Basis(string? label, double quantity) => label?.Trim().ToLowerInvariant() switch
                {
                    "m" or "lm" => StepWriter.Ref(w.Add("IFCMEASUREWITHUNIT", $"IFCLENGTHMEASURE({StepWriter.RealRoundTrip(quantity)}),{StepWriter.Ref(costMetreId ??= WriteLengthUnit(w, IfcLengthUnit.Metre))}")),
                    "m2" or "sqm" => StepWriter.Ref(w.Add("IFCMEASUREWITHUNIT", $"IFCAREAMEASURE({StepWriter.RealRoundTrip(quantity)}),{StepWriter.Ref(areaUnitId)}")),
                    "m3" or "cum" => StepWriter.Ref(w.Add("IFCMEASUREWITHUNIT", $"IFCVOLUMEMEASURE({StepWriter.RealRoundTrip(quantity)}),{StepWriter.Ref(volumeUnitId)}")),
                    "kg" => StepWriter.Ref(w.Add("IFCMEASUREWITHUNIT", $"IFCMASSMEASURE({StepWriter.RealRoundTrip(quantity)}),{StepWriter.Ref(costKilogramId ??= w.Add("IFCSIUNIT", "*,.MASSUNIT.,.KILO.,.GRAM."))}")),
                    "s" => StepWriter.Ref(w.Add("IFCMEASUREWITHUNIT", $"IFCTIMEMEASURE({StepWriter.RealRoundTrip(quantity)}),{StepWriter.Ref(costSecondId ??= w.Add("IFCSIUNIT", "*,.TIMEUNIT.,$,.SECOND."))}")),
                    _ => "$",
                };
                if (aggregate) appliedValIds.Add(w.Add("IFCCOSTVALUE", "$,$,$,$,$,$,'*',$,$,$"));
                if (ifc4)
                    foreach (var (name, description, category, applicableDate, fixedUntilDate, condition) in item.Ifc4Rollups)
                        appliedValIds.Add(w.Add("IFCCOSTVALUE", $"{StepWriter.Str(name)},{StepWriter.Str(description)},$,$,{StepWriter.Str(applicableDate)},{StepWriter.Str(fixedUntilDate)},{StepWriter.Str(category)},{StepWriter.Str(condition)},$,$"));
                if (!aggregate)
                {
                    foreach (var cv in item.CostValues)
                    {
                        string category = ifc4 ? StepWriter.Str(cv.Category) : StepWriter.Str(cv.Category ?? cv.Currency);
                        string basis = "$";
                        // IFC2X3 would price the item's quantity by a kept basis of its kind, which the model does not
                        if (cv.Ifc4BasisQuantity is double basisQuantity && (ifc4 || cv.IsCatalogueRate || item.Quantity is null || pricedAsRead))
                        {
                            var namedUnit = cv.Ifc2x3NamedBasisUnit?.Name == cv.UnitBasis ? cv.Ifc2x3NamedBasisUnit : null;
                            string? basisKind = cv.Ifc4ContextCountBasis ? "IFCQUANTITYCOUNT" : namedUnit?.QuantityType ?? QuantityKindOfLabel(cv.UnitBasis);
                            bool differentNamedUnit = cv.Ifc4ContextCountBasis && item.UnitBasis is { } countName && countName != cv.UnitBasis ||
                                namedUnit is not null && physicalContext is not null &&
                                (namedUnit.Name != physicalContext.Name || namedUnit.Dimensions != physicalContext.Dimensions);
                            if (!ifc4 && cv.IsCatalogueRate && (item.Quantity.HasValue || sourceQuantities is not null) &&
                                basisKind == QuantityType() && !differentNamedUnit)
                                throw new InvalidOperationException($"Cost item '{item.Name}' has an informational rate that would price its quantity in IFC2X3. Remove the matching quantity or the informational rate before saving.");
                            if (cv.Ifc4ContextCountBasis && cv.UnitBasis is { Length: > 0 } name)
                                basis = ContextBasis(basisQuantity, ContextCountUnit(name));
                            else if (namedUnit is not null) basis = ContextBasis(basisQuantity, NamedUnit(namedUnit), namedUnit.Measure);
                            else basis = Basis(cv.UnitBasis, basisQuantity);
                        }
                        double amount;
                        if (ifc4 && cv.Ifc4ListedQuoteRequired)
                        {
                            if (cv.Ifc4ListedQuote is not { } localQuote || WriteListedQuoteAmount(item, cv, localQuote) is not double price)
                                throw new InvalidOperationException($"Cost item '{item.Name}' has a local price that cannot be written with its original unit basis.");
                            amount = price;
                            basis = StepWriter.Ref(w.Add("IFCMEASUREWITHUNIT", $"{localQuote.Measure},{StepWriter.Ref(WriteSourceCostUnit(w, localQuote.Unit, sourceCostUnitIds))}"));
                        }
                        else
                        {
                            // These model values are already extended; a listed summary quantity extends them on readback.
                            amount = directRollupQuantity is double direct ? (direct == 0 ? 0 : cv.Amount / direct) : cv.Amount;
                            if (item.Ifc4SourceQuantities is not null && directRollupQuantity.HasValue &&
                                (!double.IsFinite(amount) || amount == 0 && cv.Amount != 0))
                                throw new InvalidOperationException($"Cost item '{item.Name}' has a local amount that cannot be written per original summary quantity.");
                        }
                        if (!ifc4 && sourceQuantities is not null && pricedAsRead && cv.Ifc2x3ExactBilledBasis is { } exact &&
                            cv.Amount == exact.Extended && cv.UnitBasis == exact.Label)
                        {
                            amount = exact.Amount;
                            int unit = WriteSourceCostUnit(w, exact.Unit, sourceCostUnitIds);
                            basis = StepWriter.Ref(w.Add("IFCMEASUREWITHUNIT", $"{exact.Measure},{StepWriter.Ref(unit)}"));
                        }
                        else if (!ifc4 && cv.Ifc2x3BilledBasis is { } source && cv.Amount == source.Extended && cv.UnitBasis == source.Label &&
                            pricedAsRead &&
                            (source.PhysicalMeasure is null || physicalContextUnit.HasValue && item.Quantity.HasValue))
                        {
                            amount = source.Amount;
                            basis = source.PhysicalMeasure is { } measure ? ContextBasis(source.Quantity, physicalContextUnit!.Value, measure)
                                : source.ContextCount ? ContextBasis(source.Quantity, ContextCountUnit(source.Label)) : Basis(source.Label, source.Quantity);
                        }
                        string applicable = ifc4 ? StepWriter.Str(cv.Ifc4ApplicableDate) : dates.SelectRef(cv.Ifc2x3ApplicableDate);
                        string fixedUntil = ifc4 ? StepWriter.Str(cv.Ifc4FixedUntilDate) : dates.SelectRef(cv.Ifc2x3FixedUntilDate);
                        string tail = ifc4 ? $",{StepWriter.Str(cv.Ifc4Condition)},$,$" : $",{StepWriter.Str(cv.Ifc2x3Condition)}";
                        appliedValIds.Add(w.Add(costValueType,
                            $"{StepWriter.Str(cv.Name)},$,{Money(amount, cv.Currency)},{basis},{applicable},{fixedUntil},{category}{tail}"));
                    }
                }
                // IFC2X3 bills every associated value, so it gives the rate as one only where the model bills it, or
                // where nothing else prices the item
                bool ifc2x3RateValue = !ifc4 && item.CostValues.Count == 0 && (item.SubCostItems.Count == 0 || item.Ifc4RateBilled);
                bool rateAsValue = ifc4 ? rateTimesQuantity || standaloneRate : ifc2x3RateValue;
                if (item.UnitRate.HasValue && rateAsValue)
                {
                    if (!ifc4 && sourceQuantities is not null)
                        throw new InvalidOperationException($"Cost item '{item.Name}' has a new rate for original quantities with no common writable scale. Set a unit basis with the quantity before saving.");
                    double amount = sourceQuote?.Amount ?? item.UnitRate.Value;
                    string? description = sourceQuote is { } sourceRate ? sourceRate.Description : item.UnitBasis;
                    if (directRollupQuantity is double direct && direct != 0) amount *= item.Quantity!.Value / direct;
                    string basis;
                    if (contextRate is { } source && (physicalContextUnit ?? contextCountUnit) is int contextUnit)
                    {
                        double denominator = source.Denominator;
                        double price = amount == source.NormalizedRate ? source.Amount : amount * denominator;
                        // A public rate edit can outgrow the original denominator. Keep the same unit, priced per one.
                        if (!double.IsFinite(price) || price == 0 && amount != 0) denominator = 1;
                        else amount = price;
                        basis = ContextBasis(denominator, contextUnit, source.PhysicalMeasure ?? "IFCCOUNTMEASURE");
                    }
                    else if (physicalContextUnit is int physicalUnit && physicalContext is { } physicalBasis)
                        basis = ContextBasis(1, physicalUnit, physicalBasis.Measure);
                    else basis = standaloneRate || !ifc4 ? Basis(item.UnitBasis, sourceQuote?.BasisQuantity ?? 1) : "$";
                    // A native IFC2X3 value needs an explicit basis even for a rate per count.
                    if (!ifc4 && basis == "$")
                        basis = ContextBasis(1, contextCountUnit ??= ContextCountUnit(string.IsNullOrWhiteSpace(item.UnitBasis) ? "count" : item.UnitBasis));
                    appliedValIds.Add(w.Add(costValueType,
                        $"{StepWriter.Str("UnitRate")},{StepWriter.Str(description)},{Money(amount, rateCurrency)},{basis},$,$,'UnitRate'{costValueTail}"));
                }

                // Quantities (IFCQUANTITY*)
                var qtyValIds = new List<int>();
                List<int>? definedQuantityIds = null;
                // IFC4 multiplies listed values by listed quantities. List them to extend a rate or roll-up, or
                // when there is no price; otherwise attach them as informational quantities.
                bool unpriced = ifc4 && !aggregate && item.Ifc4Rollups.Count == 0 && item.CostValues.Count == 0 && !item.UnitRate.HasValue;
                bool listQuantities = !ifc4 || rateTimesQuantity || unpriced || directRollupQuantity.HasValue;
                if (sourceQuantities is not null)
                {
                    WriteSourceCostQuantities(w, sourceQuantities, listQuantities ? qtyValIds : (definedQuantityIds = []),
                        ifc4 && listQuantities, sourceCostUnitIds, ifc4);
                }
                else if (item.Quantity.HasValue)
                {
                    if (ifc4 && item.Ifc4UnsupportedQuantityUnits)
                        throw new InvalidOperationException($"Cost item '{item.Name}' has quantity units that cannot be written to IFC4.");
                    string qtyType = QuantityType();
                    if (!ifc4 && qtyType == "IFCQUANTITYCOUNT" && !string.IsNullOrWhiteSpace(item.UnitBasis))
                        contextCountUnit ??= ContextCountUnit(item.UnitBasis);
                    string unit;
                    if (ifc4 && item.Ifc4QuantityContextUnit is { } contextUnit)
                    {
                        qtyType = contextUnit.Kind;
                        int dimensions = w.Add("IFCDIMENSIONALEXPONENTS", contextUnit.Dimensions);
                        unit = StepWriter.Ref(w.Add("IFCCONTEXTDEPENDENTUNIT", $"{StepWriter.Ref(dimensions)},{contextUnit.UnitType},{StepWriter.Str(contextUnit.Name)}"));
                    }
                    else
                    {
                        unit = physicalContextUnit is int physicalUnit ? StepWriter.Ref(physicalUnit) : qtyType switch
                        {
                            "IFCQUANTITYLENGTH" => StepWriter.Ref(costMetreId ??= WriteLengthUnit(w, IfcLengthUnit.Metre)),
                            "IFCQUANTITYWEIGHT" => StepWriter.Ref(costKilogramId ??= w.Add("IFCSIUNIT", "*,.MASSUNIT.,.KILO.,.GRAM.")),
                            "IFCQUANTITYTIME" => StepWriter.Ref(costSecondId ??= w.Add("IFCSIUNIT", "*,.TIMEUNIT.,$,.SECOND.")),
                            _ => contextCountUnit is int countUnit ? StepWriter.Ref(countUnit) : "$",
                        };
                    }
                    if (item.Ifc4QuantityContextUnit is null && directRollupQuantity.HasValue &&
                        item.Ifc4DirectRollupQuantity is { Raw: not 0 } source && source.Raw != source.Canonical)
                    {
                        var (type, measure, canonicalUnit, dimensions) = qtyType switch
                        {
                            "IFCQUANTITYLENGTH" => ("LENGTH", "LENGTH", unit, "1,0,0,0,0,0,0"),
                            "IFCQUANTITYAREA" => ("AREA", "AREA", StepWriter.Ref(areaUnitId), "2,0,0,0,0,0,0"),
                            "IFCQUANTITYVOLUME" => ("VOLUME", "VOLUME", StepWriter.Ref(volumeUnitId), "3,0,0,0,0,0,0"),
                            "IFCQUANTITYWEIGHT" => ("MASS", "MASS", unit, "0,1,0,0,0,0,0"),
                            "IFCQUANTITYTIME" => ("TIME", "TIME", unit, "0,0,1,0,0,0,0"),
                            _ => (null, null, null, null),
                        };
                        if (type is not null && source.Canonical / source.Raw is var factor && factor > 0 && double.IsFinite(factor))
                        {
                            int dim = w.Add("IFCDIMENSIONALEXPONENTS", dimensions!);
                            int conversion = w.Add("IFCMEASUREWITHUNIT", $"IFC{measure}MEASURE({StepWriter.RealRoundTrip(factor)}),{canonicalUnit}");
                            unit = StepWriter.Ref(w.Add("IFCCONVERSIONBASEDUNIT", $"{StepWriter.Ref(dim)},.{type}UNIT.,'Cost quantity unit',{StepWriter.Ref(conversion)}"));
                        }
                    }
                    string formula = ifc4 ? ",$" : "";
                    string quantity = StepWriter.RealRoundTrip(directRollupQuantity ?? item.Quantity.Value);
                    string? description = ifc4 ? item.Ifc4QuantityDescription ?? (item.Ifc4BillsOwnValues ? null : item.UnitBasis) : item.Ifc2x3QuantityDescription;
                    int qId = w.Add(qtyType, $"{StepWriter.Str("Quantity")},{StepWriter.Str(description)},{unit},{quantity}{formula}");
                    if (listQuantities) qtyValIds.Add(qId);
                    else definedQuantityIds = [qId];
                }

                string costValuesArg = appliedValIds.Count > 0 ? StepWriter.List(appliedValIds.Select(StepWriter.Ref)) : "$";
                string quantitiesArg = qtyValIds.Count > 0 ? StepWriter.List(qtyValIds.Select(StepWriter.Ref)) : "$";

                int ciId = (Schema == IfcSchema.Ifc4)
                    ? w.Add("IFCCOSTITEM", $"{StepWriter.Str(ciGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(item.Name)},{StepWriter.Str(item.Description)},$,{StepWriter.Str(item.CostCode)},$,{costValuesArg},{quantitiesArg}")
                    // IFC2X3 has no identification on a cost item; the code goes in ObjectType
                    : w.Add("IFCCOSTITEM", $"{StepWriter.Str(ciGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(item.Name)},{StepWriter.Str(item.Description)},{StepWriter.Str(item.CostCode)}");

                itemEntityMap[item] = ciId;

                if (definedQuantityIds is not null)
                {
                    int qtoId = w.Add("IFCELEMENTQUANTITY",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},'Quantity',$,$,{StepWriter.List(definedQuantityIds.Select(StepWriter.Ref))}");
                    w.Add("IFCRELDEFINESBYPROPERTIES",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(ciId)}),{StepWriter.Ref(qtoId)}");
                }
                if (item.UnitRate.HasValue && !rateAsValue)
                {
                    if (!IsMonetaryUnit(rateCurrency) && !string.IsNullOrWhiteSpace(rateCurrency) &&
                        !rateCurrency.Equals(projectCurrency, StringComparison.OrdinalIgnoreCase))
                        saveWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                            $"The unit rate {item.UnitRate.Value} {rateCurrency} of cost item '{item.Name}' is written without its currency, which IFC2X3 has no monetary unit for, so it reads back in {projectCurrency ?? "USD"}."));
                    string rateUnit = IsMonetaryUnit(rateCurrency) ? StepWriter.Ref(MonetaryUnit(rateCurrency)) : "$";
                    var rateProps = new List<int>
                    {
                        w.Add("IFCPROPERTYSINGLEVALUE", $"'UnitRate',$,IFCMONETARYMEASURE({StepWriter.RealRoundTrip(item.UnitRate.Value)}),{rateUnit}"),
                    };
                    if (item.UnitBasis is not null) rateProps.Add(w.Add("IFCPROPERTYSINGLEVALUE", $"'UnitBasis',$,IFCLABEL({StepWriter.Str(item.UnitBasis)}),$"));
                    int psetId = w.Add("IFCPROPERTYSET",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(CostItemPropertySetName)},$,{StepWriter.List(rateProps.Select(StepWriter.Ref))}");
                    w.Add("IFCRELDEFINESBYPROPERTIES",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(ciId)}),{StepWriter.Ref(psetId)}");
                }

                if (cs.RootCostItems.Contains(item))
                {
                    csItemIds.Add(ciId);
                }

                if (Schema == IfcSchema.Ifc2x3)
                {
                    // Values are associated with the item, and quantities defined on it as an element quantity
                    foreach (int valueId in appliedValIds)
                        w.Add("IFCRELASSOCIATESAPPLIEDVALUE",
                            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(ciId)}),{StepWriter.Ref(valueId)}");
                    if (qtyValIds.Count > 0)
                    {
                        int qtoId = w.Add("IFCELEMENTQUANTITY",
                            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},'Quantity',$,$,{StepWriter.List(qtyValIds.Select(StepWriter.Ref))}");
                        w.Add("IFCRELDEFINESBYPROPERTIES",
                            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(ciId)}),{StepWriter.Ref(qtoId)}");
                    }
                }

                // Assigned elements
                var assignedElemIds = new List<int>();
                foreach (var el in item.AssignedElements)
                {
                    if (elementEntityMap.TryGetValue(el, out int elId))
                    {
                        assignedElemIds.Add(elId);
                    }
                }
                if (assignedElemIds.Count > 0)
                {
                    w.Add("IFCRELASSIGNSTOCONTROL",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(assignedElemIds.Select(StepWriter.Ref))},$,{StepWriter.Ref(ciId)}");
                }
            }

            // Sub-cost items via IFCRELNESTS
            foreach (var item in cs.AllCostItems)
            {
                if (item.SubCostItems.Count > 0 && nestedCostItems.Add(item) && itemEntityMap.TryGetValue(item, out int parentCiId))
                {
                    var subCiIds = item.SubCostItems.Where(s => itemEntityMap.ContainsKey(s)).Select(s => itemEntityMap[s]).ToList();
                    if (subCiIds.Count > 0)
                    {
                        w.Add("IFCRELNESTS",
                            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(parentCiId)},{StepWriter.List(subCiIds.Select(StepWriter.Ref))}");
                    }
                }
            }

            if (csItemIds.Count > 0)
            {
                // IFC2X3 has a subtype for the items of a cost schedule
                w.Add(Schema == IfcSchema.Ifc2x3 ? "IFCRELSCHEDULESCOSTITEMS" : "IFCRELASSIGNSTOCONTROL",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(csItemIds.Select(StepWriter.Ref))},$,{StepWriter.Ref(csId)}");
            }
        }

        // 9. Material Layers & Profiles
        var materialEntityMap = new Dictionary<IfcMaterial, int>();
        int WriteMaterial(IfcMaterial material)
        {
            if (materialEntityMap.TryGetValue(material, out int existing)) return existing;
            int id = w.Add("IFCMATERIAL", MaterialArgs(material));
            materialEntityMap.Add(material, id);
            if ((material.R, material.G, material.B, material.Alpha) != (0.8, 0.8, 0.8, 1.0))
            {
                int style = GetOrCreateSurfaceStyle(w, material, styleCache);
                int item = w.Add("IFCSTYLEDITEM", $"$,({StepWriter.Ref(style)}),$");
                int representation = w.Add("IFCSTYLEDREPRESENTATION",
                    $"{StepWriter.Ref(mainContextId)},'Style','Material',({StepWriter.Ref(item)})");
                w.Add("IFCMATERIALDEFINITIONREPRESENTATION", $"$,$,({StepWriter.Ref(representation)}),{StepWriter.Ref(id)}");
            }
            return id;
        }

        var materialListIds = new Dictionary<IReadOnlyList<IfcMaterial>, int>(ReferenceEqualityComparer.Instance);
        int WriteMaterialList(IReadOnlyList<IfcMaterial> materials)
        {
            if (!materialListIds.TryGetValue(materials, out int id))
                materialListIds[materials] = id = w.Add("IFCMATERIALLIST", StepWriter.List(materials.Select(WriteMaterial).Select(StepWriter.Ref)));
            return id;
        }

        foreach (var material in Materials) WriteMaterial(material);
        // A profile set that cannot be written whole keeps its materials as a constituent set, or a list in IFC2X3.
        var reducedProfileSets = new Dictionary<IfcMaterialProfileSet, IfcMaterialConstituentSet>();
        bool CanWriteProfiles(IfcMaterialProfileSet profiles) => Schema == IfcSchema.Ifc4 && IsCompleteProfileSet(profiles);
        IfcMaterialConstituentSet ReduceProfileSet(IfcMaterialProfileSet profiles)
        {
            if (reducedProfileSets.TryGetValue(profiles, out var reduced)) return reduced;
            reduced = ProfileInventory(profiles);
            string reason = Schema != IfcSchema.Ifc4 ? "IFC2X3 has no material profile sets"
                : profiles.OmittedCompositeProfile ? "its composite profile cannot be retained"
                : $"its member #{profiles.UnsupportedMemberId} is missing or unsupported";
            var omittedLabels = ProfileMembers(profiles).Where(member => member.Material is null)
                .SelectMany(member => new[] { member.Name, member.Category })
                .Where(label => !string.IsNullOrWhiteSpace(label)).Distinct(StringComparer.Ordinal).ToArray();
            string labelWarning = omittedLabels.Length == 0 ? "" :
                $" IDS labels from profiles without a material were omitted: {string.Join(", ", omittedLabels.Select(label => $"'{label}'"))}.";
            saveWarnings.Add($"Material profile set '{profiles.Name}' is not written because {reason}; its elements keep only the materials.{labelWarning}");
            reducedProfileSets.Add(profiles, reduced);
            return reduced;
        }

        string? MaterialAssociationRestriction(string targetClass) => targetClass switch
        {
            // IFC2x3 WR21 and IFC4 NoVoidElement exclude subtraction features and virtual elements.
            // IFC4 AllowedElements is narrower than IFC2x3 WR22; it excludes spatial objects and their types.
            "IFCOPENINGELEMENT" or "IFCVOIDINGFEATURE" => "IFC does not allow material associations with subtraction features",
            "IFCVIRTUALELEMENT" => "IFC does not allow material associations with virtual elements",
            "IFCSPACE" or "IFCSPACETYPE" or "IFCSPATIALZONETYPE" or "IFCPROXY" when Schema == IfcSchema.Ifc4 =>
                $"IFC4 does not allow material associations with {targetClass}",
            _ => null,
        };
        bool CanAssociateMaterial(string targetClass, string targetName, string? materialName)
        {
            if (MaterialAssociationRestriction(targetClass) is not { } reason) return true;
            string material = materialName is null ? "Material" : $"Material '{materialName}'";
            saveWarnings.Add($"{material} on {targetClass} '{targetName}' is not associated: {reason}.");
            return false;
        }
        string MaterialTargetClass(IfcElement element) => element is IfcSpace ? "IFCSPACE" : writtenPortHosts[element].Type;

        // The occurrence's inherited assignment is an import snapshot, not a direct override. Only use it
        // as a fallback if the type link is not written, regardless of how the type's material has changed.
        bool KeepsInheritedMaterial(IfcElement element, int occurrenceId) =>
            element.MaterialIsInherited && assignedMaterialTypeIds?.ContainsKey(occurrenceId) == true;

        var constituentSetMap = new Dictionary<(IfcMaterialConstituentSet Set, bool AsList), int>();
        var profileMaterialMap = new Dictionary<IfcMaterialProfileSet, int?>();
        var directProfileSets = new HashSet<IfcMaterialProfileSet>();
        foreach (var profiles in MaterialProfileSets)
            if (!CanWriteProfiles(profiles)) ReduceProfileSet(profiles);

        foreach (var (element, id) in elementEntityMap)
        {
            if (element.OmittedMaterialWarnings is { } materialWarnings) saveWarnings.AddRange(materialWarnings);
            if (element.MaterialLayerSet is not null || KeepsInheritedMaterial(element, id)) continue;
            var profileUsage = element.ActiveMaterialProfileSet;
            if (profileUsage is not null && CanWriteProfiles(profileUsage.ForProfileSet)) continue;
            if (profileUsage is null && element.MaterialConstituentSet is null && element.AssignedMaterial is null) continue;
            if (!CanAssociateMaterial(MaterialTargetClass(element), element.Name,
                profileUsage?.ForProfileSet.Name ?? element.MaterialConstituentSet?.Name ?? element.AssignedMaterial?.Name)) continue;
            var profileSet = CanonicalProfileSet(element, profileUsage?.ForProfileSet);
            IfcMaterialConstituentSet? set;
            if (profileSet is not null)
            {
                directProfileSets.Add(profileSet);
                set = ReduceProfileSet(profileSet);
                if (Schema == IfcSchema.Ifc2x3 && set.Constituents.Count == 0)
                {
                    RequireNoInheritedMaterials(element, id, profileSet.Name);
                    continue;
                }
                // IFC4 permits an omitted constituent list. Keep the direct association even without materials.
            }
            else
            {
                set = element.GetActiveMaterialConstituentSet(Schema);
                if (element.MaterialConstituentSet is { FromTaperedProfileUsage: true } inventory)
                    saveWarnings.Add($"The tapered material profile usage of '{element.Name}' cannot be written; only its material inventory is retained" +
                        (inventory.ProfileLabelsWithoutMaterial.Count == 0 ? "." : $", without {inventory.ProfileLabelsWithoutMaterial.Count} profiles that have no material."));
                if (set is null && element.AssignedMaterial is null && element.MaterialConstituentSet is { } omittedSet)
                {
                    RequireNoInheritedMaterials(element, id, omittedSet.Name ?? "constituent set");
                    continue;
                }
            }
            int matId;
            if (Schema == IfcSchema.Ifc2x3 && profileSet is not null && IsCompleteProfileSet(profileSet) &&
                !element.MaterialIsInherited && WrittenType(element) is not null && ProfileSetMaterialId(profileSet) is int fallback)
                matId = fallback;
            else if (set is not null)
                matId = WriteConstituentSet(set, profileUsage is null, keepList: element.ImportedSchema == IfcSchema.Ifc4 &&
                    ReferenceEquals(set, element.ImportedMaterialList) && set.Constituents.Count > 0 && !HasConstituentDetails(set));
            else if (element.AssignedMaterial is { } material)
                matId = WriteMaterial(material);
            else
                continue;
            w.Add("IFCRELASSOCIATESMATERIAL",
                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(id)}),{StepWriter.Ref(matId)}");
        }

        int? WriteProfileInventory(IfcMaterialProfileSet profiles)
        {
            var inventory = ReduceProfileSet(profiles);
            return inventory.Constituents.Count == 0 ? null : WriteConstituentSet(inventory, false);
        }

        static bool HasConstituentDetails(IfcMaterialConstituentSet set) => set.Name is not null || set.Description is not null ||
            set.Constituents.Any(c => c.Name is not null || c.Description is not null ||
                c.Category is not null || c.Fraction is not null || c.InvalidFractionOmitted);

        int WriteConstituentSet(IfcMaterialConstituentSet set, bool reportOmittedDetails, bool keepList = false)
        {
            bool asList = Schema == IfcSchema.Ifc2x3 || keepList;
            if (constituentSetMap.TryGetValue((set, asList), out int matId)) return matId;
            if (asList)
            {
                // Reduced profile sets already report the loss of their details.
                if (reportOmittedDetails && Schema == IfcSchema.Ifc2x3 && HasConstituentDetails(set))
                    saveWarnings.Add($"Material constituent set '{set.Name}' is written as a material list in IFC2X3; its set and constituent details are omitted.");
                matId = w.Add("IFCMATERIALLIST",
                    StepWriter.List(set.Constituents.Select(c => StepWriter.Ref(WriteMaterial(c.Material)))));
            }
            else
            {
                var constituentIds = new List<int>(set.Constituents.Count);
                foreach (var constituent in set.Constituents)
                {
                    string fractionValue = "$";
                    if (constituent.Fraction is double fraction)
                    {
                        if (!double.IsFinite(fraction) || fraction < 0 || fraction > 1)
                            throw new InvalidDataException($"Material constituent '{constituent.Name}' must have a finite fraction between 0 and 1, or omit it.");
                        fractionValue = StepWriter.RealRoundTrip(fraction);
                    }
                    else if (constituent.InvalidFractionOmitted)
                    {
                        saveWarnings.Add($"The fraction of material constituent '{constituent.Name}' is omitted because it is not between 0 and 1.");
                    }
                    constituentIds.Add(w.Add("IFCMATERIALCONSTITUENT",
                        $"{StepWriter.Str(constituent.Name)},{StepWriter.Str(constituent.Description)},{StepWriter.Ref(WriteMaterial(constituent.Material))},{fractionValue},{StepWriter.Str(constituent.Category)}"));
                }
                string members = constituentIds.Count == 0 ? "$" : StepWriter.List(constituentIds.Select(StepWriter.Ref));
                matId = w.Add("IFCMATERIALCONSTITUENTSET",
                    $"{StepWriter.Str(set.Name)},{StepWriter.Str(set.Description)},{members}");
            }
            constituentSetMap[(set, asList)] = matId;
            return matId;
        }

        // A material on its own, or several as an IFCMATERIALLIST
        int? WriteMaterials(IReadOnlyList<IfcMaterial> materials) => materials.Count switch
        {
            0 => null,
            1 => WriteMaterial(materials[0]),
            _ => WriteMaterialList(materials),
        };

        // What an association with a layer set relates to: the set, or its materials when IFC2X3 can write none of its layers
        var layerSetMap = new Dictionary<IfcMaterialLayerSet, (int? Id, bool IsSet)>();
        var typedLayerSets = new HashSet<IfcMaterialLayerSet>(writtenTypes.Values.Select(type => type.MaterialLayerSet).OfType<IfcMaterialLayerSet>());
        if (Schema == IfcSchema.Ifc2x3)
            foreach (var element in elementEntityMap.Keys)
                if (element.MaterialLayerSet is { } usage && WrittenType(element) is not null) typedLayerSets.Add(usage.ForLayerSet);
        (int? Id, bool IsSet) LayerSetDefinition(IfcMaterialLayerSet ls)
        {
            if (layerSetMap.TryGetValue(ls, out var existing)) return existing;
            if (ls.UnsupportedMemberIds is { Count: > 0 } unsupported)
            {
                string members = string.Join(", ", unsupported.Select(id => $"#{id}"));
                if (ls.Layers.Count == 0)
                {
                    var materials = ls.UnsupportedMemberMaterials?.Distinct().ToArray() ?? [];
                    int? inventory;
                    if (Schema == IfcSchema.Ifc4 && materials.Length > 1)
                    {
                        var set = new IfcMaterialConstituentSet { Name = ls.AssignedLayerSetName, Description = ls.Description };
                        foreach (var material in materials) set.Constituents.Add(new() { Material = material });
                        inventory = WriteConstituentSet(set, false);
                    }
                    else inventory = WriteMaterials(materials);
                    saveWarnings.Add($"Material layer set '{ls.LayerSetName}' is not written: incomplete layer set or usage with no supported layers ({members})." +
                        (inventory is not null ? " Only its materials are retained." : ""));
                    return layerSetMap[ls] = (inventory, false);
                }
                saveWarnings.Add($"Material layer set '{ls.LayerSetName}' is written without missing or unsupported layers {members}.");
            }
            if (ls.Layers.Count == 0)
                throw new InvalidDataException($"Cannot write material layer set '{ls.LayerSetName}': at least one layer is required.");
            if (Schema == IfcSchema.Ifc2x3 && !typedLayerSets.Contains(ls) && ls.Layers.All(layer => double.IsFinite(layer.LayerThickness) && layer.LayerThickness >= 0) &&
                ls.Layers.Any(layer => layer.LayerThickness == 0))
            {
                saveWarnings.Add($"Material layer set '{ls.LayerSetName}' cannot retain its layer details in IFC2X3 because layer thickness must be positive; only assigned materials are retained.");
                var materials = LayerMaterials(ls.Layers);
                return layerSetMap[ls] = (materials.Length == 0 ? null : WriteMaterialList(materials), false);
            }
            var layers = WrittenLayers(ls);
            if (Schema == IfcSchema.Ifc2x3 && layers.Any(layer => !(layer.LayerThickness > 0) || !double.IsFinite(layer.LayerThickness)))
                throw new InvalidDataException($"Cannot write material layer set '{ls.LayerSetName}': IFC2x3 requires positive finite layer thicknesses.");
            int omitted = ls.Layers.Count - layers.Count;
            int? fallback = layers.Count == 0 ? WriteMaterials(LayerMaterials(ls.Layers)) : null;
            if (omitted > 0)
                saveWarnings.Add($"Material layer set '{ls.LayerSetName}': {omitted} zero-thickness layer(s) omitted, which IFC2x3 does not allow."
                    + (layers.Count != 0 ? "" : fallback is not null ? " Its materials are written without the set."
                        : " There is no material to associate."));
            if (layers.Count == 0)
                return layerSetMap[ls] = (fallback, false);
            var layerIds = new List<int>();
            foreach (var layer in layers)
            {
                if (Schema == IfcSchema.Ifc4)
                {
                    if (layer.LayerThickness < 0 || !double.IsFinite(layer.LayerThickness))
                        throw new InvalidDataException($"Cannot write material layer set '{ls.LayerSetName}': IFC4 requires nonnegative finite layer thicknesses.");
                    if (layer.Priority is < 0 or > 100)
                        throw new InvalidDataException($"Cannot write material layer set '{ls.LayerSetName}': IFC4 layer priority must be between 0 and 100 when specified.");
                }
                int? matId = (layer.MaterialOmitted || layer.HasMaterialPlaceholder) ? null : WriteMaterial(layer.Material);
                var (entity, args) = MaterialLayerRecord(matId, layer);
                layerIds.Add(w.Add(entity, args));
            }
            if (Schema != IfcSchema.Ifc4 && layers.Any(layer => layer.EdgeOffsets is not null))
                saveWarnings.Add($"The edge offsets of material layer set '{ls.LayerSetName}' are omitted because IFC2X3 has none.");
            return layerSetMap[ls] = (w.Add("IFCMATERIALLAYERSET", MaterialLayerSetArgs(layerIds, ls)), true);
        }
        foreach (var ls in MaterialLayerSets) LayerSetDefinition(ls);

        (IfcTypeProduct? Type, IReadOnlyList<IfcMaterial> Materials) WrittenInheritedMaterials(int occurrenceId)
        {
            if (assignedMaterialTypeIds is null || !assignedMaterialTypeIds.TryGetValue(occurrenceId, out int typeId))
                return (null, []);
            var inherited = writtenTypes[typeId];
            if (MaterialAssociationRestriction(typeIdMap[inherited].Entity) is not null) return (null, []);
            IReadOnlyList<IfcMaterial> materials = inherited.MaterialLayerSet is { } layers
                ? Schema == IfcSchema.Ifc4 ? LayerMaterials(layers.Layers) : DowngradedLayerMaterials(layers)
                // Includes unsupported members, which a reduced set writes too.
                : inherited.MaterialProfileSet is { } profiles ? ReadProfileInventory(profiles).Select(member => member.Material).Distinct().ToArray()
                : inherited.Material is { } material ? [material] : inherited.RetainedMaterialList ?? inherited.MaterialConstituentSet?.Constituents.Select(member => member.Material).ToArray() ?? [];
            return (inherited, materials);
        }
        void RequireNoInheritedMaterials(IfcElement elem, int occurrenceId, string overrideName)
        {
            var (inherited, materials) = WrittenInheritedMaterials(occurrenceId);
            if (materials.Count > 0)
                throw new InvalidDataException($"Element '{elem.Name}': IFC2x3 cannot keep the material-free override '{overrideName}'. " +
                    $"Omitting it would inherit {string.Join(", ", materials.Select(material => $"'{material.Name}'"))} from type '{inherited!.Name}'.");
        }

        var omittedExtents = new HashSet<IfcMaterialLayerSet>();
        var materialUsageWarnings = new HashSet<string>(StringComparer.Ordinal);
        int lostLayerPlanes = 0;
        string? lostLayerPlanesOf = null;
        Dictionary<IfcMaterialLayerSet, int>? emptyLayerOverrides = null;
        foreach (var (elem, elemId) in elementEntityMap)
        {
            if (elem.MaterialLayerSet is not null && !KeepsInheritedMaterial(elem, elemId) &&
                CanAssociateMaterial(MaterialTargetClass(elem), elem.Name, elem.MaterialLayerSet.ForLayerSet.LayerSetName))
            {
                var usage = elem.MaterialLayerSet;
                var layerSet = usage.ForLayerSet;
                // A coalesced type has just one material definition. Do not change an independent override.
                if (elem.TypeProduct is { } type && ReferenceEquals(type.MaterialLayerSet, layerSet)
                    && writtenTypes[typeIdMap[type].Id].MaterialLayerSet is { } writtenSet)
                    layerSet = writtenSet;
                var (definition, isSet) = LayerSetDefinition(layerSet);
                if (definition is not int materialId)
                {
                    if (Schema == IfcSchema.Ifc2x3)
                    {
                        RequireNoInheritedMaterials(elem, elemId, layerSet.LayerSetName);
                        continue;
                    }
                    if (WrittenInheritedMaterials(elemId).Materials.Count == 0) continue;
                    // IFC4 permits an omitted constituent list; keep the direct, material-free override.
                    emptyLayerOverrides ??= [];
                    if (!emptyLayerOverrides.TryGetValue(layerSet, out materialId))
                        emptyLayerOverrides[layerSet] = materialId = WriteConstituentSet(
                            new() { Name = layerSet.AssignedLayerSetName, Description = layerSet.Description }, false);
                }

                if (usage.LengthNormalizationWarning is { } warning && materialUsageWarnings.Add(warning)) saveWarnings.Add(warning);
                bool writeUsage = isSet && !usage.IsBareSet;
                string extent = "$";
                if (writeUsage && usage.ReferenceExtent is double value)
                {
                    if (Schema == IfcSchema.Ifc4 && double.IsFinite(value) && value > 0) extent = StepWriter.RealRoundTrip(value);
                    else if (omittedExtents.Add(usage.ForLayerSet))
                        saveWarnings.Add($"The reference extent of material layer set '{usage.ForLayerSet.LayerSetName}' is omitted because " +
                            (Schema == IfcSchema.Ifc2x3 ? "IFC2X3 has none." : "it is not a positive number."));
                }
                if (writeUsage)
                {
                    // AXIS3 slab usage is measured from the swept profile when a body is written.
                    bool lostPlanes = ReferenceEquals(usage, elem.LayerUsageWithLostPlanes) || (slabsWithWrittenBody?.Contains(elem) == true
                        ? elem.Solid is null
                        : elem.LocalAxesMirrored);
                    if (lostPlanes && lostLayerPlanes++ == 0) lostLayerPlanesOf = elem.Name;
                }
                int assignmentId = writeUsage ? w.Add("IFCMATERIALLAYERSETUSAGE",
                    $"{StepWriter.Ref(materialId)},{usage.LayerSetDirection},{usage.DirectionSense},{StepWriter.RealRoundTrip(usage.OffsetFromReferenceLine)}{(Schema == IfcSchema.Ifc4 ? "," + extent : "")}") : materialId;
                w.Add("IFCRELASSOCIATESMATERIAL",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(elemId)}),{StepWriter.Ref(assignmentId)}");
            }
        }

        if (lostLayerPlanes > 0)
            saveWarnings.Add($"The layer set usage of '{lostLayerPlanesOf}'{(lostLayerPlanes > 1 ? $" and {lostLayerPlanes - 1} more" : "")} keeps its values, but the saved file does not preserve the placement, Axis representation or swept reference plane that its offsets depend on.");

        var profileSetMap = new Dictionary<IfcMaterialProfileSet, int>();
        int ProfileSetId(IfcMaterialProfileSet ps)
        {
            if (profileSetMap.TryGetValue(ps, out int existing)) return existing;
            RequireMaterialProfiles(ps);
            var mpIds = new List<int>();
            foreach (var mp in ps.MaterialProfiles)
            {
                if (mp.Profile is IfcArbitraryClosedProfileDef polygon && !CanWriteMaterialProfile(polygon))
                    throw new InvalidDataException($"Material profile set '{ps.Name}' contains a profile without a complete polygon boundary.");
                int matId = mp.Material is null ? 0 : WriteMaterial(mp.Material);
                int profDefId = MaterialProfileDefId(mp);
                if (mp.Priority is null && mp.OmittedPrioritySourceId is int sourceId)
                    saveWarnings.Add($"The priority of material profile #{sourceId} is omitted because it is not an integer between 0 and 100.");
                string matRef = matId > 0 ? StepWriter.Ref(matId) : "$";
                int mpId = w.Add("IFCMATERIALPROFILE",
                    MaterialProfileArgs(mp, matRef, StepWriter.Ref(profDefId)));
                mpIds.Add(mpId);
            }
            string compositeRef = "$";
            if (ps.CompositeProfile is { } composite && CompositeProfileMembers(ps) is { } members)
            {
                string children = StepWriter.List(composite.Profiles.Select(id => StepWriter.Ref(MaterialProfileDefId(members[id]))));
                compositeRef = StepWriter.Ref(w.Add("IFCCOMPOSITEPROFILEDEF",
                    $"{(composite.IsCurveProfile ? ".CURVE." : ".AREA.")},{StepWriter.Str(composite.Name)},{children},{StepWriter.Str(composite.Label)}"));
            }
            else if (ps.CompositeProfile is not null || ps.OmittedCompositeProfile)
                saveWarnings.Add($"Material profile set '{ps.Name}': its composite profile does not match the writable material profiles and is omitted.");
            int psId = w.Add("IFCMATERIALPROFILESET",
                $"{StepWriter.Str(ps.Name)},{StepWriter.Str(ps.Description)},{StepWriter.List(mpIds.Select(StepWriter.Ref))},{compositeRef}");
            profileSetMap[ps] = psId;
            return psId;
        }
        // IFC2X3 has neither material profiles nor their sets: a profile set's material is written as the material, and
        // several as an IFCMATERIALLIST
        int? ProfileSetMaterialId(IfcMaterialProfileSet ps)
        {
            if (profileMaterialMap.TryGetValue(ps, out int? existing)) return existing;
            RequireMaterialProfiles(ps);
            int? id = WriteMaterials(ProfileSetMaterials(ps));
            if (id is null)
                saveWarnings.Add($"Material profile set '{ps.Name}' has no material, so its associations are omitted: IFC2x3 has no profile sets.");
            profileMaterialMap[ps] = id;
            return id;
        }
        if (Schema == IfcSchema.Ifc4)
            foreach (var ps in MaterialProfileSets.Where(CanWriteProfiles)) ProfileSetId(ps);

        foreach (var (elem, elemId) in elementEntityMap)
        {
            if (elem.ActiveMaterialProfileSet is { } active && !KeepsInheritedMaterial(elem, elemId) && CanWriteProfiles(active.ForProfileSet) &&
                CanAssociateMaterial(MaterialTargetClass(elem), elem.Name, active.ForProfileSet.Name))
            {
                var usage = active;
                if (usage.LengthNormalizationWarning is { } warning && materialUsageWarnings.Add(warning)) saveWarnings.Add($"Element '{elem.Name}': {warning}");
                var profileSet = CanonicalProfileSet(elem, usage.ForProfileSet)!;
                int relatingId;
                // As for layer sets, the public usage object can represent a bare association until alignment is set.
                if (usage.IsBareSet && usage.ReferenceExtent is null)
                    relatingId = ProfileSetId(profileSet);
                else
                {
                    int psId = ProfileSetId(profileSet);
                    if (usage.StoredCardinalPoint is <= 0)
                        throw new InvalidDataException($"Element '{elem.Name}': material profile usage requires a positive cardinal point when specified.");
                    string cardinal = usage.StoredCardinalPoint?.ToString(CultureInfo.InvariantCulture) ?? "$";
                    string extent = "$";
                    if (usage.ReferenceExtent is double length)
                    {
                        if (!(length > 0) || !double.IsFinite(length))
                            throw new InvalidDataException($"Element '{elem.Name}': material profile usage requires a positive finite reference extent.");
                        extent = StepWriter.RealRoundTrip(length);
                    }
                    relatingId = w.Add("IFCMATERIALPROFILESETUSAGE",
                        $"{StepWriter.Ref(psId)},{cardinal},{extent}");
                }
                w.Add("IFCRELASSOCIATESMATERIAL",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(elemId)}),{StepWriter.Ref(relatingId)}");
            }
        }

        // A type's material: IFC associates a material layer or profile set with the type, and its usage with each
        // occurrence
        // Types that share a GlobalId and agree on their material are written as one entity, associated once
        foreach (var (typeId, type) in writtenTypes)
        {
            if (type.MaterialLayerSet is null && type.MaterialProfileSet is null &&
                type.Material is null && type.RetainedMaterialList is null && type.MaterialConstituentSet is null) continue;
            if (!CanAssociateMaterial(typeIdMap[type].Entity, type.Name,
                type.MaterialLayerSet?.LayerSetName ?? type.MaterialProfileSet?.Name ?? type.Material?.Name)) continue;
            int? definition = type.MaterialLayerSet is { } typeLayers ? LayerSetDefinition(typeLayers).Id
                : type.MaterialProfileSet is { } typeProfiles
                    ? Schema == IfcSchema.Ifc4
                        ? CanWriteProfiles(typeProfiles) ? ProfileSetId(typeProfiles) : WriteProfileInventory(typeProfiles)
                        : !IsCompleteProfileSet(typeProfiles) || !directProfileSets.Contains(typeProfiles)
                            ? WriteProfileInventory(typeProfiles) : ProfileSetMaterialId(typeProfiles)
                : type.Material is { } typeMaterial ? WriteMaterial(typeMaterial)
                : type.RetainedMaterialList is { } list ? type.ImportedMaterialList is { } sourceList && list.SequenceEqual(sourceList.Constituents.Select(member => member.Material)) ? WriteConstituentSet(sourceList, false, keepList: true) : WriteMaterialList(list)
                : type.MaterialConstituentSet is { } constituents && (Schema == IfcSchema.Ifc4 || constituents.Constituents.Count > 0)
                    ? WriteConstituentSet(constituents, reportOmittedDetails: true)
                : null;
            if (definition is int definitionId)
                w.Add("IFCRELASSOCIATESMATERIAL",
                    $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(typeId)}),{StepWriter.Ref(definitionId)}");
        }

        // 10. MEP Distribution Ports & Network Connectivity
        var portEntityMap = new Dictionary<IfcDistributionPort, int>();
        var nestedPortIds = new List<int>();
        var importedNests = new Dictionary<IfcDistributionPort.Nest, List<int>>();
        foreach (var (elem, (hostElemId, writtenHostType)) in writtenPortHosts)
        {
            if (elem.Ports.Count > 0)
            {
                int hostPlacementId = elementPlacementMap[elem];
                bool writesDistributionHost = Schema == IfcSchema.Ifc4 && IfcProductOccurrences.IsIfc4DistributionElement(writtenHostType);
                foreach (var port in elem.Ports)
                {
                    string portPlacement = port.HasPlacement ? WritePortPlacement(w, port, hostPlacementId) : "$";

                    string flowDir = port.FlowDirection switch
                    {
                        IfcFlowDirection.Source => ".SOURCE.",
                        IfcFlowDirection.Sink => ".SINK.",
                        IfcFlowDirection.SourceAndSink => ".SOURCEANDSINK.",
                        _ => ".NOTDEFINED.",
                    };

                    string? portGuid = port.GlobalId;
                    if (portGuid is null)
                    {
                        do { portGuid = IfcGuid.NewGuid(); } while (!productGuids.Add(portGuid));
                    }
                    // IFC2x3 attaches every port with IfcRelConnectsPortToElement. IFC4 connects a port only when it is dynamically
                    // attached to a distribution element that is written as one, since IfcRelConnectsPortToElement takes that
                    // host type. Fixed ports and ports on elements written as a non-distribution class, such as a proxy,
                    // are nested.
                    bool dynamicAttachment = port.Attachment == IfcPortAttachment.Connected;
                    if (Schema == IfcSchema.Ifc4 && dynamicAttachment && !writesDistributionHost)
                        saveWarnings.Add($"Dynamic attachment of IFC port '{port.Name}' on '{elem.Name}' ({elem.IfcType}) is written as fixed nesting because the host is written as {writtenHostType}, not a distribution element.");
                    bool connect = Schema != IfcSchema.Ifc4 || (dynamicAttachment && writesDistributionHost);
                    string? objectType = port.SystemType;
                    string typeArgs = "";
                    if (Schema == IfcSchema.Ifc4)
                    {
                        objectType = port.ObjectType;
                        string? systemType = IfcDistributionSchema.SystemTypeName(port.SystemType);
                        // A free-text system label from the legacy layout belongs in ObjectType, not in an enum slot.
                        if (systemType is null && !string.IsNullOrEmpty(port.SystemType) && objectType is null)
                        {
                            objectType = port.SystemType;
                            systemType = "USERDEFINED";
                        }
                        typeArgs = $",{IfcDistributionSchema.EnumOrUnset(IfcDistributionSchema.PortTypeName(port.PredefinedType))},{IfcDistributionSchema.EnumOrUnset(systemType)}";
                    }
                    else if (port.ObjectType is not null && (string.IsNullOrEmpty(port.SystemType) ||
                        IfcDistributionSchema.SystemTypeName(port.SystemType) == "USERDEFINED"))
                    {
                        objectType = port.ObjectType;
                    }
                    string portArgs = $"{StepWriter.Str(portGuid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(port.Name)},{StepWriter.Str(port.Description)},{StepWriter.Str(objectType)},{portPlacement},$,{flowDir}{typeArgs}";
                    int portId = w.Add("IFCDISTRIBUTIONPORT", portArgs);
                    portEntityMap[port] = portId;

                    if (connect)
                        w.Add("IFCRELCONNECTSPORTTOELEMENT",
                            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(portId)},{StepWriter.Ref(hostElemId)}");
                    else if (!dynamicAttachment && port.ImportedNest is { } nest)
                    {
                        if (!importedNests.TryGetValue(nest, out var ids)) importedNests.Add(nest, ids = []);
                        ids.Add(portId);
                    }
                    else
                        nestedPortIds.Add(portId);
                }
                foreach (var (nest, ids) in importedNests) WritePortNest(hostElemId, ids, nest);
                importedNests.Clear();
                if (nestedPortIds.Count > 0) WritePortNest(hostElemId, nestedPortIds);
                nestedPortIds.Clear();
            }
        }

        void WritePortNest(int hostId, List<int> ids, IfcDistributionPort.Nest? nest = null)
        {
            string? guid = nest?.GlobalId;
            if (string.IsNullOrEmpty(guid) || !productGuids.Add(guid))
            {
                do { guid = IfcGuid.NewGuid(); } while (!productGuids.Add(guid));
            }
            string ownerRef = nest is { HasOwnerHistory: false } ? "$" : StepWriter.Ref(ownerHistoryId);
            w.Add("IFCRELNESTS",
                $"{StepWriter.Str(guid)},{ownerRef},{StepWriter.Str(nest?.Name)},{StepWriter.Str(nest?.Description)},{StepWriter.Ref(hostId)},{StepWriter.List(ids.Select(StepWriter.Ref))}");
        }

        var relatingPorts = new HashSet<int>();
        var relatedPorts = new HashSet<int>();
        var repeatedRoles = new Dictionary<int, (string Name, bool ConnectedTo, bool ConnectedFrom)>();
        var connectedPairs = new HashSet<(int, int)>();
        var flexibleLinks = new List<(int Relating, int Related, string RelatingName, string RelatedName)>();
        foreach (var (port, id) in portEntityMap)
        {
            var links = port.Connections;
            for (int i = 0; i < links.Count; i++)
            {
                var link = links[i];
                if (ReferenceEquals(link.Relating, port) && portEntityMap.TryGetValue(link.Related, out int relatedId))
                    DirectPortLink(id, relatedId, port, link.Related, link);
            }
        }
        // A peer set through ConnectedPort is directed like a ConnectPorts link, so both resolve together.
        foreach (var (port, id) in portEntityMap)
        {
            if (port.Connections.Count != 0 || port.ConnectedPort is not { } peer ||
                !portEntityMap.TryGetValue(peer, out int peerId)) continue;
            if (connectedPairs.Add((Math.Min(id, peerId), Math.Max(id, peerId))))
                DirectPortLink(id, peerId, port, peer);
        }
        if (flexibleLinks.Count > 0) WriteFlexiblePortLinks();
        foreach (var (_, (name, connectedTo, connectedFrom)) in repeatedRoles)
        {
            string roles = connectedTo && connectedFrom ? "ConnectedTo and ConnectedFrom" : connectedTo ? "ConnectedTo" : "ConnectedFrom";
            saveWarnings.Add($"IFC port '{name}' exceeds IFC's limit of one relationship per role ({roles}); all links are written.");
        }

        void DirectPortLink(int id, int peerId, IfcDistributionPort port, IfcDistributionPort peer,
            IfcDistributionPort.Connection? link = null)
        {
            int order = link is { Imported: true } ? -1 : PortFlowOrder(port).CompareTo(PortFlowOrder(peer));
            if (order == 0) flexibleLinks.Add((id, peerId, port.Name, peer.Name));
            else if (order < 0) WritePortLink(id, peerId, port.Name, peer.Name, link);
            else WritePortLink(peerId, id, peer.Name, port.Name);
        }

        void WriteFlexiblePortLinks()
        {
            var incident = new Dictionary<int, List<int>>();
            var written = new bool[flexibleLinks.Count];
            var queued = new bool[flexibleLinks.Count];
            var expanded = new HashSet<int>();
            var pending = new Queue<(int Index, bool Reverse)>();
            for (int i = 0; i < flexibleLinks.Count; i++)
            {
                var (relating, related, _, _) = flexibleLinks[i];
                AddIncident(relating, i);
                AddIncident(related, i);
            }
            for (int i = 0; i < flexibleLinks.Count; i++)
            {
                var (relating, related, _, _) = flexibleLinks[i];
                if (relatingPorts.Contains(relating) || relatedPorts.Contains(related)) Enqueue(i, true);
                else if (relatedPorts.Contains(relating) || relatingPorts.Contains(related)) Enqueue(i, false);
            }

            // First propagate roles forced by fixed links. A flexible path or cycle with no fixed
            // endpoints can start in its preferred direction; every subsequent edge has a forced role.
            WritePending();
            for (int i = 0; i < flexibleLinks.Count; i++)
            {
                if (written[i]) continue;
                Enqueue(i, false);
                WritePending();
            }

            int TakenRoles(int relating, int related) =>
                (relatingPorts.Contains(relating) ? 1 : 0) + (relatedPorts.Contains(related) ? 1 : 0);

            void Enqueue(int index, bool reverse)
            {
                if (written[index] || queued[index]) return;
                queued[index] = true;
                pending.Enqueue((index, reverse));
            }

            void AddIncident(int port, int index)
            {
                if (!incident.TryGetValue(port, out var indexes)) incident[port] = indexes = [];
                indexes.Add(index);
            }

            void Expand(int port)
            {
                if (!expanded.Add(port) || !incident.TryGetValue(port, out var indexes)) return;
                foreach (int index in indexes)
                    Enqueue(index, flexibleLinks[index].Relating == port);
            }

            void WritePending()
            {
                while (pending.TryDequeue(out var next))
                {
                    queued[next.Index] = false;
                    if (written[next.Index]) continue;
                    var (relating, related, relatingName, relatedName) = flexibleLinks[next.Index];
                    int taken = TakenRoles(relating, related);
                    int reverseTaken = TakenRoles(related, relating);
                    if (reverseTaken < taken || next.Reverse && reverseTaken == taken)
                        (relating, related, relatingName, relatedName) = (related, relating, relatedName, relatingName);
                    bool relatingHadRole = relatingPorts.Contains(relating) || relatedPorts.Contains(relating);
                    bool relatedHadRole = relatingPorts.Contains(related) || relatedPorts.Contains(related);
                    WritePortLink(relating, related, relatingName, relatedName);
                    written[next.Index] = true;
                    // Only a port that first acquires a role can force the direction of its incident links.
                    if (!relatingHadRole) Expand(relating);
                    if (!relatedHadRole) Expand(related);
                }
            }
        }

        void WritePortLink(int relating, int related, string relatingName, string relatedName, IfcDistributionPort.Connection? link = null)
        {
            if (relating == related)
                throw new InvalidDataException($"Invalid IFC port connection '{relatingName}' to '{relatedName}': a port cannot connect to itself.");
            if (!relatingPorts.Add(relating))
                repeatedRoles[relating] = (relatingName, true, repeatedRoles.GetValueOrDefault(relating).ConnectedFrom);
            if (!relatedPorts.Add(related))
                repeatedRoles[related] = (relatedName, repeatedRoles.GetValueOrDefault(related).ConnectedTo, true);
            string realizingRef = "$";
            if (link is { RealizingElementSourceId: int sourceId } imported)
            {
                if (imported.RealizingElement is { } element and not IfcSpace && writtenPortHosts.TryGetValue(element, out var written))
                    realizingRef = StepWriter.Ref(written.Id);
                else
                {
                    string label = imported.RealizingElement is { } missing ? $"'{missing.Name}' (source #{sourceId})" : $"source #{sourceId}";
                    saveWarnings.Add($"IFC port connection '{relatingName}' to '{relatedName}' omits RealizingElement {label} because that occurrence was not written as an IfcElement.");
                }
            }
            w.Add("IFCRELCONNECTSPORTS",
                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(relating)},{StepWriter.Ref(related)},{realizingRef}");
        }

        TypeProductWriteWarnings = typeWriteWarnings.AsReadOnly();
        return w;
    }

    internal void EnsureWritableSchema()
    {
        if (IsIfc4x3Subset)
            throw new NotSupportedException("IFC4X3 is supported for subset import only. Rewriting it as IFC is not supported.");
        if (Schema is not (IfcSchema.Ifc2x3 or IfcSchema.Ifc4))
            throw new NotSupportedException($"Writing IFC schema '{Schema}' is not supported.");
        if ((UnsupportedPortNestingId ??
            ReachableOccurrences.Select(element => element.UnsupportedPortNestingId).FirstOrDefault(nest => nest.HasValue)) is int id)
            throw new NotSupportedException($"Cannot export IFC port-to-port nesting in source IfcRelNests #{id}: only ports attached to elements are supported.");
    }

    // A STEP REAL needs a decimal point: "2" and "1E-05" read as an INTEGER or an invalid token. FromReal writes
    // G15 text, so a whole or tiny value comes without one. The text is normalized as text, never through a double,
    // so a caller's exact digits ("9007199254740993", "1.E-324") are kept. Blanks around the number are dropped, a
    // valid REAL is returned as the same string, and text that is not a number is written as is.
    private static string StepReal(string value)
    {
        ReadOnlySpan<char> token = value.AsSpan().Trim();
        int i = 0;
        int signLength = token.Length > 0 && token[0] is ('+' or '-') ? 1 : 0;
        i += signLength;
        int wholeStart = i;
        while (i < token.Length && char.IsAsciiDigit(token[i])) i++;
        int wholeLength = i - wholeStart;
        bool hasPoint = i < token.Length && token[i] == '.';
        if (hasPoint) i++;
        int fractionStart = i;
        while (i < token.Length && char.IsAsciiDigit(token[i])) i++;
        int fractionLength = i - fractionStart;
        if (wholeLength == 0 && fractionLength == 0) return value;

        int exponentMark = i;
        if (i < token.Length)
        {
            if (token[i] is not ('e' or 'E')) return value;
            i++;
            if (i < token.Length && token[i] is ('+' or '-')) i++;
            int exponentDigits = i;
            while (i < token.Length && char.IsAsciiDigit(token[i])) i++;
            if (i == exponentDigits || i != token.Length) return value;
        }

        bool valid = wholeLength > 0 && hasPoint && (exponentMark == token.Length || token[exponentMark] == 'E');
        if (valid && token.Length == value.Length) return value;

        // At most two characters are added (a leading 0 and the point), so the result is built in one buffer and
        // allocated once.
        Span<char> buffer = token.Length + 2 <= 256 ? stackalloc char[token.Length + 2] : new char[token.Length + 2];
        int length = 0;
        token[..signLength].CopyTo(buffer);
        length += signLength;
        if (wholeLength > 0)
        {
            token.Slice(wholeStart, wholeLength).CopyTo(buffer[length..]);
            length += wholeLength;
        }
        else
        {
            buffer[length++] = '0';
        }
        buffer[length++] = '.';
        token.Slice(fractionStart, fractionLength).CopyTo(buffer[length..]);
        length += fractionLength;
        if (exponentMark < token.Length)
        {
            buffer[length++] = 'E';
            token[(exponentMark + 1)..].CopyTo(buffer[length..]);
            length += token.Length - exponentMark - 1;
        }
        return new string(buffer[..length]);
    }

    private static string? PropertyUnitType(string? nominalType) => nominalType switch
    {
        "IFCLENGTHMEASURE" or "IFCPOSITIVELENGTHMEASURE" or "IFCNONNEGATIVELENGTHMEASURE" => ".LENGTHUNIT.",
        "IFCAREAMEASURE" => ".AREAUNIT.",
        "IFCVOLUMEMEASURE" => ".VOLUMEUNIT.",
        "IFCPLANEANGLEMEASURE" or "IFCPOSITIVEPLANEANGLEMEASURE" => ".PLANEANGLEUNIT.",
        _ => null,
    };

    // The attributes after a type's eighth when the schema declares that many and none refers to another entity.
    private static string[]? ImportedTypeTail(StepEntity type, IfcSchema schema)
    {
        if (!IfcTypeAttributes.TryGetTail(schema, type.Type, out string declared) ||
            declared.Count(c => c == ',') != type.Arguments.Count - 8)
            return null;
        var tail = new string[type.Arguments.Count - 8];
        for (int i = 8; i < type.Arguments.Count; i++)
        {
            var raw = type.GetToken(i);
            // A string may hold a #; any other value with one refers to an entity
            if (!raw.StartsWith("'") && raw.Contains('#')) return null;
            tail[i - 8] = raw.StartsWith("'") ? StepWriter.Str(StepEntity.DecodeString(raw, type.Revision)) : raw.ToString();
        }
        return tail;
    }

    // For the occurrence classes this writer emits, IFC4's CorrectTypeAssigned (or CorrectStyleAssigned for
    // doors and windows) requires the matching type. IFC2X3 has no such rule.
    private static bool CanAssignProductType(IfcSchema schema, string occurrence, string type) => occurrence switch
    {
        _ when schema == IfcSchema.Ifc2x3 => true,
        "IFCOPENINGELEMENT" => false, // No writable IFC4 opening type.
        _ when type == occurrence + "TYPE" => true,
        "IFCBUILDINGELEMENTPROXY" => false,
        // A generic occurrence, such as a flow terminal, also takes the types of its IFC4 subclasses.
        _ => type.EndsWith("TYPE", StringComparison.Ordinal) && IfcOccurrenceAttributes.Fallback(IfcSchema.Ifc2x3, type[..^4]) == occurrence,
    };

    private (string Entity, string Tail) GetTypeProductAttributes(IfcTypeProduct type, List<string> warnings)
    {
        string entity = type.IfcType.ToUpperInvariant();
        // IFC4 ADD2 TC1 permits importing the deprecated styles, but not exporting them, even as catalogue entries.
        entity = (Schema, entity) switch
        {
            (IfcSchema.Ifc2x3, "IFCDOORTYPE") => "IFCDOORSTYLE",
            (IfcSchema.Ifc2x3, "IFCWINDOWTYPE") => "IFCWINDOWSTYLE",
            (IfcSchema.Ifc4, "IFCDOORSTYLE") => "IFCDOORTYPE",
            (IfcSchema.Ifc4, "IFCWINDOWSTYLE") => "IFCWINDOWTYPE",
            _ => entity,
        };
        // IfcTypeProduct is concrete in the EXPRESS table, but IFC4 forbids instantiating it directly.
        bool bareIfc4Type = Schema == IfcSchema.Ifc4 && entity == "IFCTYPEPRODUCT";
        if (!IfcTypeAttributes.TryGetLayout(Schema, entity, out var target) || bareIfc4Type)
        {
            string reason = bareIfc4Type ? "IFC4 forbids instantiating bare IfcTypeProduct" : $"{Schema} has no such type";
            warnings.Add($"Type '{type.Name}' ({entity}): written as IFCBUILDINGELEMENTPROXYTYPE because {reason}.");
            entity = "IFCBUILDINGELEMENTPROXYTYPE";
            IfcTypeAttributes.TryGetLayout(Schema, entity, out target);
        }
        if (type.ImportedTail is not { } imported || type.ImportedEntity is not { } source || type.ImportedSchema is not { } sourceSchema)
            return (entity, target.Defaults);
        if (sourceSchema == Schema && source == entity)
            return (entity, WriteImportedTypeTail(type, entity, imported, warnings));

        IfcTypeAttributes.TryGetLayout(sourceSchema, source, out var original);
        if (imported.Length == 0) return (entity, target.Defaults);
        string[] fields = target.Defaults.Split(',');
        bool relatedClasses = source == entity || (source, entity) is
            ("IFCDOORSTYLE", "IFCDOORTYPE") or ("IFCDOORTYPE", "IFCDOORSTYLE") or
            ("IFCWINDOWSTYLE", "IFCWINDOWTYPE") or ("IFCWINDOWTYPE", "IFCWINDOWSTYLE");
        for (int i = 0; i < imported.Length; i++)
        {
            string value = imported[i];
            if (value == StepWriter.Null) continue;
            string attribute = original.Attributes[i].Name;
            string mappedAttribute = (source, entity, attribute) switch
            {
                ("IFCWINDOWSTYLE", "IFCWINDOWTYPE", "OperationType") => "PartitioningType",
                ("IFCWINDOWTYPE", "IFCWINDOWSTYLE", "PartitioningType") => "OperationType",
                _ => attribute,
            };
            // ElementType is inherited with the same meaning on the fallback proxy. Other same-named
            // attributes (in particular PredefinedType) do not describe the same classification there.
            int index = relatedClasses || attribute == "ElementType"
                ? Array.FindIndex(target.Attributes, field => field.Name == mappedAttribute) : -1;
            if (index >= 0 && target.Attributes[index].Tokens is { } tokens && (tokens == "string"
                ? value.StartsWith('\'') : !value.Contains('|') && tokens.Contains($"|{value}|", StringComparison.OrdinalIgnoreCase)))
                fields[index + 1] = tokens == "string" ? value : value.ToUpperInvariant();
            else if (!value.Equals(".NOTDEFINED.", StringComparison.OrdinalIgnoreCase))
                warnings.Add($"Type '{type.Name}' ({source}): omitted {attribute} when writing {entity} in {Schema}.");
        }
        if (Schema == IfcSchema.Ifc4)
        {
            // CorrectPredefinedType also requires ElementType when the mapped enumeration is USERDEFINED.
            int predefined = Array.FindIndex(target.Attributes, field => field.Name == "PredefinedType") + 1;
            int label = Array.FindIndex(target.Attributes, field => field.Name == "ElementType") + 1;
            if (predefined > 0 && label > 0 && fields[predefined] == ".USERDEFINED." && fields[label] == StepWriter.Null)
            {
                fields[predefined] = ".NOTDEFINED.";
                warnings.Add($"Type '{type.Name}' ({source}): omitted USERDEFINED PredefinedType when writing {entity} in {Schema} because ElementType is missing.");
            }
        }
        return (entity, string.Join(',', fields));
    }

    private static string? WrittenTypeTag(IfcTypeProduct type) => type.Tag ?? (type.ImportedSchema is null ? type.Name : null);

    private bool TypeDefinitionsAgree(IfcTypeProduct first, IEnumerable<IfcPropertySet> firstSets,
        IfcTypeProduct second, IEnumerable<IfcPropertySet> secondSets, Dictionary<string, (string Type, string Arguments)> writtenOtherUnits,
        TypeAssociationComparison associations)
    {
        if (first.Name != second.Name || first.Description != second.Description ||
            first.ApplicableOccurrence != second.ApplicableOccurrence || WrittenTypeTag(first) != WrittenTypeTag(second)
            || !associations.Agree(first, second)) return false;

        // HasPropertySets and HasProperties are unordered sets. Compare written values and their effective units,
        // not generated references.
        IEnumerable<string> PropertySets(IEnumerable<IfcPropertySet> sets) => sets.Select(pset => TypePropertySetDefinition(pset, writtenOtherUnits))
            .Order(StringComparer.Ordinal);
        return PropertySets(firstSets).SequenceEqual(PropertySets(secondSets), StringComparer.Ordinal);
    }

    private void AddTypeDefinitionWarnings(StepWriter w, IfcTypeProduct type, List<string> warnings, Dictionary<string, (string Type, string Arguments)> writtenOtherUnits)
    {
        foreach (string definition in type.OmittedDefinitionData ?? [])
            warnings.Add($"Type '{type.Name}': omitted {definition}.");
        foreach (var pset in type.PropertySets)
        {
            foreach (string property in pset.OmittedProperties ?? [])
                warnings.Add($"Type '{type.Name}', property set '{pset.Name}': omitted {property}.");
            var pending = new Stack<IfcComplexProperty>(pset.Properties.OfType<IfcComplexProperty>());
            var visited = new HashSet<IfcComplexProperty>();
            while (pending.TryPop(out var complex))
            {
                if (!visited.Add(complex)) continue;
                foreach (string child in complex.OmittedChildren ?? [])
                    warnings.Add($"Type '{type.Name}', property set '{pset.Name}', complex property '{complex.Name}': omitted {child}.");
                foreach (var nested in complex.Properties.OfType<IfcComplexProperty>()) pending.Push(nested);
            }

            foreach (var property in pset.Properties.OfType<IfcPropertySingleValue>())
            {
                string? original = property.ImportedNominalType;
                string fallback = PropertyFallbackType(property);
                if (property.ImportedValue is not null && original != fallback
                    && WriteImportedValue(w, property.Nominal, writtenOtherUnits, allowEdit: false) is null)
                    warnings.Add($"Type '{type.Name}', property set '{pset.Name}': wrote '{property.Name}' as {fallback} instead of {original ?? "an omitted nominal value"}.");
            }
        }
    }

    private string TypePropertySetDefinition(IfcPropertySet pset, Dictionary<string, (string Type, string Arguments)> writtenOtherUnits) =>
        $"{StepWriter.Str(pset.Name)},{StepWriter.Str(pset.Description)},{StepWriter.List(pset.Properties.Select(property => PropertyDefinition(property, writtenOtherUnits)).Order(StringComparer.Ordinal))}";

    private IEnumerable<IfcPropertySet> WrittenTypePropertySets(IfcTypeProduct type, List<string> warnings, Dictionary<string, (string Type, string Arguments)> writtenOtherUnits)
    {
        var populated = type.PropertySets.Where(pset => pset.Properties.Count > 0);
        if (Schema != IfcSchema.Ifc4) return populated;

        // IfcTypeObject.UniquePropertySetNames applies to IFC4. Reserve authored names before assigning any new ones.
        var groups = populated.ToLookup(pset => pset.Name, StringComparer.Ordinal);
        if (groups.All(group => group.Count() == 1)) return populated;

        var names = groups.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var result = new List<IfcPropertySet>();
        int suffix = 0;
        foreach (var group in groups.OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            if (group.Count() == 1)
            {
                result.Add(group.First());
                continue;
            }
            var sets = group.OrderBy(pset => TypePropertySetDefinition(pset, writtenOtherUnits), StringComparer.Ordinal).ToArray();
            var first = sets[0];
            var combined = new IfcPropertySet(first.Name) { Description = first.Description };
            combined.Properties.AddRange(first.Properties);
            result.Add(combined);
            var byName = new Dictionary<string, IfcProperty>(StringComparer.Ordinal);
            foreach (var property in first.Properties) byName.TryAdd(property.Name, property);

            foreach (var set in sets.Skip(1))
            {
                bool descriptionsAgree = set.Description == combined.Description;
                var conflict = set.Properties.FirstOrDefault(property => byName.TryGetValue(property.Name, out var prior) &&
                    (property.GetType() != prior.GetType()
                     || property is IfcPropertySingleValue single && prior is IfcPropertySingleValue priorSingle
                        && (single.ImportedNominalType != priorSingle.ImportedNominalType || single.ImportedStepValue != priorSingle.ImportedStepValue
                            || single.ImportedUnitFactor != priorSingle.ImportedUnitFactor)
                     || PropertyDefinition(property, writtenOtherUnits) != PropertyDefinition(prior, writtenOtherUnits)));
                if (descriptionsAgree && conflict is null)
                {
                    foreach (var property in set.Properties)
                        if (byName.TryAdd(property.Name, property)) combined.Properties.Add(property);
                    continue;
                }
                // Do not pick a winning value or description. Keep the conflicting set intact under a unique name.
                string name;
                do name = FormattableString.Invariant($"IfcIO_TypePropertySet_{++suffix}");
                while (!names.Add(name));
                var renamed = new IfcPropertySet(name) { Description = set.Description };
                renamed.Properties.AddRange(set.Properties);
                result.Add(renamed);
                string reason = descriptionsAgree ? $"conflicting property '{conflict!.Name}'" : "different descriptions";
                warnings.Add($"Type '{type.Name}': renamed duplicate property set '{set.Name}' to '{name}' for IFC4 because of {reason}.");
            }
        }
        return result;
    }

    private int WriteTypeProduct(StepWriter w, IfcTypeProduct type, string guid, string entity, string tail, int ownerHistoryId,
        IEnumerable<IfcPropertySet> sets, Dictionary<string, (string Type, string Arguments)> writtenOtherUnits)
    {
        var psetIds = new List<int>();
        foreach (var pset in sets)
            if (WritePropertySet(w, pset, ownerHistoryId, writtenOtherUnits) is int psetId)
                psetIds.Add(psetId);
        string psets = psetIds.Count > 0 ? StepWriter.List(psetIds.Select(StepWriter.Ref)) : "$";
        return w.Add(entity,
            $"{StepWriter.Str(guid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(type.Name)},{StepWriter.Str(type.Description)},{StepWriter.Str(type.ApplicableOccurrence)},{psets},$,{StepWriter.Str(WrittenTypeTag(type))}{tail}");
    }

    private static string PropertyFallbackType(IfcPropertySingleValue property) => property.Type switch
    {
        "IfcInteger" => "IFCINTEGER",
        "IfcReal" => "IFCREAL",
        "IfcBoolean" => "IFCBOOLEAN",
        _ => "IFCTEXT",
    };

    // The property as the writer would write it, with canonical identities in place of generated references.
    private string PropertyDefinition(IfcProperty property, Dictionary<string, (string Type, string Arguments)> writtenOtherUnits)
    {
        var scratch = new StepWriter();
        if (WriteProperty(scratch, property, [], writtenOtherUnits) is not int id) return "";
        return DescribePropertyRecord(scratch, id);
    }

    private static string DescribePropertyRecord(StepWriter scratch, int id)
    {
        var entities = new Dictionary<int, (string Type, string Args)>();
        for (int i = 0; i < scratch.EntityCount; i++)
        {
            var (entityId, type, args) = scratch.EntityAt(i);
            entities[entityId] = (type, args);
        }
        // Compute heights of the reachable records once. Then give each distinct definition at a height a
        // canonical ID in sorted order, using only IDs from lower heights. This compares the values even when
        // the inputs share different records, without copying a child's entire definition into every parent.
        var heights = new Dictionary<int, int>();
        var levels = new SortedDictionary<int, List<int>>();
        Visit(id);
        var ids = new Dictionary<int, int>();
        var definition = new System.Text.StringBuilder();
        int next = 0;
        foreach (var level in levels.Values)
        {
            string? previous = null;
            foreach (var (entityId, record) in level.Select(entityId => (entityId, Normalize(entityId, child => ids[child])))
                .OrderBy(entry => entry.Item2, StringComparer.Ordinal))
            {
                if (record != previous)
                {
                    previous = record;
                    next++;
                    definition.Append(record.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(record);
                }
                ids.Add(entityId, next);
            }
        }
        return definition.ToString(); // The root is the only record at the greatest height.

        int Visit(int entityId)
        {
            if (heights.TryGetValue(entityId, out int height)) return height;
            Normalize(entityId, child => { height = Math.Max(height, Visit(child) + 1); return 0; });
            heights.Add(entityId, height);
            if (!levels.TryGetValue(height, out var level)) levels.Add(height, level = []);
            level.Add(entityId);
            return height;
        }

        // Sort only the SET attributes, never list or table values.
        string Normalize(int entityId, Func<int, int> reference)
        {
            var (type, args) = entities[entityId];
            var text = new System.Text.StringBuilder(type).Append('(');
            for (int i = 0; i < args.Length; i++)
            {
                char c = args[i];
                if (c == '\'')
                {
                    // A string, with '' for a quote inside it
                    int end = i + 1;
                    while (end < args.Length && !(args[end] == '\'' && (end + 1 >= args.Length || args[end + 1] != '\'')))
                        end += args[end] == '\'' ? 2 : 1;
                    text.Append(args, i, end - i + 1);
                    i = end;
                }
                else if (c == '(' && (type == "IFCCOMPLEXPROPERTY" || (type == "IFCDERIVEDUNIT" && i == 0)))
                {
                    int close = args.IndexOf(')', i + 1);
                    var members = args[(i + 1)..close].Split(',').Select(member => reference(
                        int.Parse(member.AsSpan(1), CultureInfo.InvariantCulture))).Order();
                    text.Append('(').AppendJoin(',', members.Select(member => $"#{member.ToString(CultureInfo.InvariantCulture)}")).Append(')');
                    i = close;
                }
                else if (c == '#')
                {
                    int end = i + 1;
                    while (end < args.Length && char.IsAsciiDigit(args[end])) end++;
                    int child = reference(int.Parse(args.AsSpan(i + 1, end - i - 1), CultureInfo.InvariantCulture));
                    text.Append('#').Append(child.ToString(CultureInfo.InvariantCulture));
                    i = end - 1;
                }
                else text.Append(c);
            }
            return text.Append(')').ToString();
        }
    }

    private int? WritePropertySet(StepWriter w, IfcPropertySet pset, int ownerHistoryId, Dictionary<string, (string Type, string Arguments)> writtenOtherUnits)
    {
        var propIds = new List<int>(pset.Properties.Count);
        foreach (var prop in pset.Properties)
            if (WriteProperty(w, prop, [], writtenOtherUnits) is int propId) propIds.Add(propId);
        // IfcPropertySet.HasProperties is SET [1:?] in both writable schemas.
        if (propIds.Count == 0) return null;

        return w.Add("IFCPROPERTYSET",
            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(pset.Name)},{StepWriter.Str(pset.Description)},{StepWriter.List(propIds.Select(StepWriter.Ref))}");
    }

    // One IFCRELASSOCIATESCLASSIFICATION per target, relating every product and type that refers to it.
    private void WriteClassifications(StepWriter w,
        IEnumerable<(List<IfcClassificationReference> Classifications, int EntityId)> entities, int ownerHistoryId)
    {
        var related = new Dictionary<IfcClassificationReference, List<int>>();
        var seen = new HashSet<(IfcClassificationReference, int)>();
        foreach (var (classifications, entityId) in entities)
        {
            foreach (var reference in classifications)
            {
                if (!related.TryGetValue(reference, out var ids)) related[reference] = ids = [];
                // Types that share a GlobalId are written as one entity, which is related once.
                if (seen.Add((reference, entityId))) ids.Add(entityId);
            }
        }

        var writeTarget = ClassificationTargetWriter(w.Add, () => w.HasFullSchemaClassification = true);
        foreach (var (reference, ids) in related)
        {
            int referenceId = writeTarget(reference);
            w.Add("IFCRELASSOCIATESCLASSIFICATION",
                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.List(ids.Select(StepWriter.Ref))},{StepWriter.Ref(referenceId)}");
        }
    }

    private Func<IfcClassificationReference, int> ClassificationTargetWriter(Func<string, string, int> add, Action requireFullSchema)
    {
        bool ifc4 = Schema == IfcSchema.Ifc4;
        var systems = new Dictionary<IfcClassification, int>();
        var items = new Dictionary<IfcClassificationReference, int>();
        return WriteTarget;

        int WriteTarget(IfcClassificationReference reference)
        {
            if (reference.HasInModelNotationItems)
                throw new InvalidOperationException("Cannot save an IFC2x3 classification notation linked to an in-model classification item hierarchy.");
            if (reference.IsSystemAssociation)
            {
                if (!ifc4) throw new InvalidOperationException("IFC2x3 cannot associate a product directly with a classification system.");
                if (reference.ParentReference is not null || reference.Classification is not { } system)
                    throw new InvalidOperationException("A direct classification association requires a classification system.");
                return WriteSystem(system);
            }
            if (reference.NotationFacets is { } facets)
            {
                if (ifc4) throw new InvalidOperationException("IFC4 cannot represent an IFC2x3 classification notation.");
                if (facets.Count == 0) throw new InvalidOperationException("A classification notation requires at least one facet.");
                requireFullSchema();
                return add("IFCCLASSIFICATIONNOTATION", StepWriter.List(facets.Select(facet =>
                    StepWriter.Ref(add("IFCCLASSIFICATIONNOTATIONFACET", StepWriter.Str(facet))))));
            }
            if (items.TryGetValue(reference, out int id)) return id;

            // Walk to an already emitted ancestor or to the source, then write parents before children.
            var pending = new List<IfcClassificationReference>();
            var visited = new HashSet<IfcClassificationReference>();
            var item = reference;
            string source;
            while (!items.TryGetValue(item, out id))
            {
                if (!visited.Add(item)) throw new InvalidOperationException("Classification source cycle.");
                if (item.IsSystemAssociation || item.NotationFacets is not null)
                    throw new InvalidOperationException("The parent of a classification item must itself be an item reference.");
                if (item.Identification is null && item.Location is null && item.Name is null)
                    throw new InvalidOperationException("A classification item needs an identification, location or name.");
                pending.Add(item);
                if (item.ParentReference is not { } parent) break;
                if (!ifc4) throw new InvalidOperationException("IFC2x3 cannot represent parent classification references.");
                item = parent;
            }
            if (id != 0) source = StepWriter.Ref(id);
            else source = item.Classification is { } system ? StepWriter.Ref(WriteSystem(system)) : "$";
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                item = pending[i];
                string common = $"{StepWriter.Str(item.Location)},{StepWriter.Str(item.Identification)},{StepWriter.Str(item.Name)},{source}";
                id = add("IFCCLASSIFICATIONREFERENCE", ifc4 ? $"{common},{StepWriter.Str(item.Description)},{StepWriter.Str(item.Sort)}" : common);
                items.Add(item, id);
                source = StepWriter.Ref(id);
            }
            return id;
        }

        int WriteSystem(IfcClassification system)
        {
            if (systems.TryGetValue(system, out int id)) return id;
            string date = ifc4 ? StepWriter.Str(system.EditionDate) : WriteClassificationCalendarDate(add, requireFullSchema, system.EditionDate);
            string tokens = system.ReferenceTokens.Count == 0 ? "$" : StepWriter.List(system.ReferenceTokens.Select(StepWriter.Str));
            // IFC2x3 requires both source and edition.
            id = ifc4
                ? add("IFCCLASSIFICATION", $"{StepWriter.Str(system.Source)},{StepWriter.Str(system.Edition)},{date},{StepWriter.Str(system.Name)},{StepWriter.Str(system.Description)},{StepWriter.Str(system.Location)},{tokens}")
                : add("IFCCLASSIFICATION", $"{StepWriter.Str(system.Source ?? string.Empty)},{StepWriter.Str(system.Edition ?? string.Empty)},{date},{StepWriter.Str(system.Name)}");
            systems.Add(system, id);
            return id;
        }
    }

    private static IfcClassificationReference? ReadClassificationReference(StepFile step, int id, IfcSchema schema,
        Dictionary<int, IfcClassification> systems, Dictionary<int, IfcClassificationReference> references,
        HashSet<int> classificationItemFacets)
    {
        if (references.TryGetValue(id, out var cached)) return cached;
        var entity = step.Find(id);
        if (entity is null) return null;
        bool ifc2x3 = schema == IfcSchema.Ifc2x3;
        if (!ifc2x3 && entity.Type.Equals("IFCCLASSIFICATION", StringComparison.OrdinalIgnoreCase))
            return references[id] = new IfcClassificationReference
            {
                IsSystemAssociation = true,
                Classification = ReadClassification(step, entity, schema, systems),
            };
        if (ifc2x3 && entity.Type.Equals("IFCCLASSIFICATIONNOTATION", StringComparison.OrdinalIgnoreCase))
        {
            var facets = new List<string>();
            bool hasInModelItems = false;
            foreach (int facetId in entity.GetTokenRefList(0, requireAll: true))
            {
                var facet = step.Find(facetId);
                if (facet is null || !facet.Type.Equals("IFCCLASSIFICATIONNOTATIONFACET", StringComparison.OrdinalIgnoreCase)
                    || facet.GetTokenString(0) is not { } value)
                    throw new InvalidDataException($"Invalid classification notation facet #{facetId}.");
                facets.Add(value);
                hasInModelItems |= classificationItemFacets.Contains(facetId);
            }
            if (facets.Count == 0) throw new InvalidDataException($"Classification notation #{id} has no facets.");
            return references[id] = new IfcClassificationReference
            {
                NotationFacets = facets.AsReadOnly(),
                HasInModelNotationItems = hasInModelItems,
            };
        }
        if (!entity.Type.Equals("IFCCLASSIFICATIONREFERENCE", StringComparison.OrdinalIgnoreCase)) return null;

        // Iterative so even long, shared IFC4 chains can be read without recursion or repeated traversal.
        var pending = new List<StepEntity>();
        var visited = new HashSet<int>();
        IfcClassification? system = null;
        IfcClassificationReference? parent = null;
        while (!references.TryGetValue(entity.Id, out parent))
        {
            if (!visited.Add(entity.Id)) throw new InvalidDataException($"Classification source cycle at #{entity.Id}.");
            pending.Add(entity);
            var sourceToken = entity.GetToken(3);
            if (sourceToken is "" or "$" or "*") break;
            var source = step.Find(StepEntity.ParseRef(sourceToken));
            if (source is not null && source.Type.Equals("IFCCLASSIFICATION", StringComparison.OrdinalIgnoreCase))
            {
                system = ReadClassification(step, source, schema, systems);
                break;
            }
            if (ifc2x3 || source is null || !source.Type.Equals("IFCCLASSIFICATIONREFERENCE", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Invalid classification source for #{entity.Id}.");
            entity = source;
        }
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            entity = pending[i];
            parent = new IfcClassificationReference
            {
                Location = entity.GetTokenString(0),
                Identification = entity.GetTokenString(1),
                Name = entity.GetTokenString(2),
                Description = ifc2x3 ? null : entity.GetTokenString(4),
                Sort = ifc2x3 ? null : entity.GetTokenString(5),
                Classification = system,
                ParentReference = parent,
            };
            references.Add(entity.Id, parent);
            system = null;
        }
        return references[id];
    }

    private static IfcClassification ReadClassification(StepFile step, StepEntity entity, IfcSchema schema,
        Dictionary<int, IfcClassification> systems)
    {
        if (systems.TryGetValue(entity.Id, out var system)) return system;
        bool ifc2x3 = schema == IfcSchema.Ifc2x3;
        system = new IfcClassification
        {
            Name = entity.GetTokenString(3) ?? string.Empty,
            Source = entity.GetTokenString(0),
            Edition = entity.GetTokenString(1),
            EditionDate = ifc2x3 ? ReadClassificationCalendarDate(step, entity) : entity.GetTokenString(2),
            Description = ifc2x3 ? null : entity.GetTokenString(4),
            Location = ifc2x3 ? null : entity.GetTokenString(5),
        };
        var tokens = entity.GetToken(6);
        if (!ifc2x3 && tokens is not ("" or "$" or "*"))
        {
            if (tokens.Length < 3 || tokens[0] != '(' || tokens[^1] != ')')
                throw new InvalidDataException($"Invalid classification reference tokens on #{entity.Id}.");
            foreach (string item in StepEntity.ParseArguments(tokens[1..^1].ToString()))
            {
                var token = StepWriter.TrimSeparators(item);
                if (token.Length < 2 || token[0] != '\'' || token[^1] != '\'')
                    throw new InvalidDataException($"Invalid classification reference token on #{entity.Id}.");
                system.ReferenceTokens.Add(StepEntity.DecodeString(token, entity.Revision)!);
            }
        }
        systems[entity.Id] = system;
        return system;
    }

    private static string? ReadClassificationCalendarDate(StepFile step, StepEntity system)
    {
        var token = system.GetToken(2);
        if (token is "" or "$" or "*") return null;
        var date = step.Find(StepEntity.ParseRef(token));
        if (date is null || !date.Type.Equals("IFCCALENDARDATE", StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(date.GetToken(0), NumberStyles.Integer, CultureInfo.InvariantCulture, out int day)
            || !int.TryParse(date.GetToken(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int month)
            || !int.TryParse(date.GetToken(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int year)
            || !IsClassificationCalendarDate(year, month, day))
            throw new InvalidDataException($"Invalid classification edition date on #{system.Id}.");
        return FormattableString.Invariant($"{year:D4}-{month:D2}-{day:D2}");
    }

    private static string WriteClassificationCalendarDate(Func<string, string, int> add, Action requireFullSchema, string? date)
    {
        if (date is null) return "$";
        var text = date.AsSpan();
        if (text.Length < 10 || text[^6] != '-' || text[^3] != '-'
            || !int.TryParse(text[..^6], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int year)
            || !int.TryParse(text[^5..^3], NumberStyles.None, CultureInfo.InvariantCulture, out int month)
            || !int.TryParse(text[^2..], NumberStyles.None, CultureInfo.InvariantCulture, out int day)
            || !IsClassificationCalendarDate(year, month, day))
            throw new InvalidOperationException("The classification edition date cannot be written as an IFC2x3 calendar date.");
        requireFullSchema();
        return StepWriter.Ref(add("IFCCALENDARDATE", FormattableString.Invariant($"{day},{month},{year}")));
    }

    private static bool IsClassificationCalendarDate(int year, int month, int day) =>
        month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(2000 + year % 400, month);

    private void WriteOccurrencePropertySets(StepWriter w, List<IfcPropertySet> sets, int entityId, int ownerHistoryId,
        Dictionary<string, (string Type, string Arguments)> writtenOtherUnits)
    {
        foreach (var pset in sets)
        {
            if (WritePropertySet(w, pset, ownerHistoryId, writtenOtherUnits) is not int psetId) continue;

            w.Add("IFCRELDEFINESBYPROPERTIES",
                $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(entityId)}),{StepWriter.Ref(psetId)}");
        }
    }

    private void WritePropertyAndQuantitySets(StepWriter w, IfcElement element, int entityId, int ownerHistoryId, Dictionary<string, (string Type, string Arguments)> writtenOtherUnits)
    {
        WriteOccurrencePropertySets(w, element.PropertySets, entityId, ownerHistoryId, writtenOtherUnits);

        // Quantity sets
        if (element.QuantitySets.Count > 0)
        {
            string formula = Schema == IfcSchema.Ifc4 ? ",$" : "";
            foreach (var qset in element.QuantitySets)
            {
                var qIds = new List<int>();
                foreach (var q in qset.Quantities)
                {
                    int qId = q switch
                    {
                         IfcQuantityLength ql => w.Add("IFCQUANTITYLENGTH",
                             $"{StepWriter.Str(ql.Name)},{StepWriter.Str(ql.Description)},$,{StepWriter.RealQuantity(ql.LengthValue)}{formula}"),
                        IfcQuantityArea qa => w.Add("IFCQUANTITYAREA",
                            $"{StepWriter.Str(qa.Name)},{StepWriter.Str(qa.Description)},$,{StepWriter.RealQuantity(qa.AreaValue)}{formula}"),
                        IfcQuantityVolume qv => w.Add("IFCQUANTITYVOLUME",
                            $"{StepWriter.Str(qv.Name)},{StepWriter.Str(qv.Description)},$,{StepWriter.RealQuantity(qv.VolumeValue)}{formula}"),
                        IfcQuantityCount qc => w.Add("IFCQUANTITYCOUNT",
                            $"{StepWriter.Str(qc.Name)},{StepWriter.Str(qc.Description)},$,{StepWriter.Real(qc.CountValue)}{formula}"),
                        IfcQuantityWeight qw => w.Add("IFCQUANTITYWEIGHT",
                            $"{StepWriter.Str(qw.Name)},{StepWriter.Str(qw.Description)},$,{StepWriter.Real(qw.WeightValue)}{formula}"),
                        _ => -1,
                    };
                    if (qId > 0) qIds.Add(qId);
                }

                if (qIds.Count > 0)
                {
                    int qsetId = w.Add("IFCELEMENTQUANTITY",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(qset.Name)},{StepWriter.Str(qset.Description)},{StepWriter.Str(qset.MethodOfMeasurement)},{StepWriter.List(qIds.Select(StepWriter.Ref))}");

                    w.Add("IFCRELDEFINESBYPROPERTIES",
                        $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,({StepWriter.Ref(entityId)}),{StepWriter.Ref(qsetId)}");
                }
            }
        }
    }

    private HashSet<(int Id, string Domain)> ReserveProductIdentities(HashSet<string> guids, List<IfcElement> unlistedOpeningHosts)
    {
        var generatedIds = new HashSet<(int Id, string Domain)>();
        var duplicates = new HashSet<(int Id, string Domain)>();
        void Reserve(string? guid)
        {
            if (guid is not null) guids.Add(guid);
        }

        void Product(IfcElement element, string domain)
        {
            if (element.GlobalId is { } guid) Reserve(guid);
            else if (!generatedIds.Add((element.Id, domain))) duplicates.Add((element.Id, domain));
        }
        // Reserve port identities on every host the writer emits before it chooses any nest ID.
        void Ports(IfcElement host)
        {
            foreach (var port in host.Ports) Reserve(port.GlobalId);
        }
        void Openings(IfcElement host)
        {
            foreach (var opening in host.Openings)
            {
                Product(opening, "IfcIO-Opening");
                Ports(opening);
                if (opening.Filling is not { } filling) continue;
                Product(filling, "IfcIO-Filling");
                Ports(filling);
            }
        }

        foreach (var group in Groups) Reserve(group.GlobalId);
        foreach (var system in Systems) Reserve(system.GlobalId);
        foreach (var zone in Zones) Reserve(zone.GlobalId);
        foreach (var schedule in WorkSchedules)
        {
            Reserve(schedule.GlobalId);
            foreach (var task in schedule.AllTasks) Reserve(task.GlobalId);
        }
        foreach (var schedule in CostSchedules)
        {
            Reserve(schedule.GlobalId);
            foreach (var item in schedule.AllCostItems) Reserve(item.GlobalId);
        }
        foreach (var storey in Storeys)
        {
            Reserve(storey.GlobalId);
            foreach (var element in storey.Elements)
            {
                // The kept site's terrain gets its GlobalId reserved only after the site has taken it or not
                if (!SharesSiteIdentity(element)) Product(element, "IfcIO");
                Ports(element);
                Openings(element);
            }
            foreach (var space in storey.Spaces)
            {
                Product(space, "IfcIO-Space");
                if (Schema == IfcSchema.Ifc4) Ports(space);
            }
        }
        foreach (var host in unlistedOpeningHosts) Openings(host);
        return duplicates;
    }

    /// <summary>Parses an existing IFC STEP file (.ifc or .ifczip) from disk into a structured model.</summary>
    public static IfcModel Open(string path) => Open(path, options: null);

    /// <summary>Parses an IFC file from disk with the specified read options.</summary>
    public static IfcModel Open(string path, IfcReadOptions? options)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.EndsWith(".ifczip", StringComparison.OrdinalIgnoreCase))
        {
            using var fs = File.OpenRead(path);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("The .ifczip archive does not contain an .ifc file.");
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Open(reader, Path.GetFileNameWithoutExtension(path), options);
        }

        using var fileStream = File.OpenRead(path);
        using var fileReader = new StreamReader(fileStream, Encoding.UTF8);
        return Open(fileReader, Path.GetFileNameWithoutExtension(path), options);
    }

    /// <summary>Parses an existing IFC STEP physical file or stream into a structured model.</summary>
    public static IfcModel Open(Stream stream, string? modelName = null) => Open(stream, modelName, options: null);

    /// <summary>Parses an IFC byte stream with the specified read options.</summary>
    public static IfcModel Open(Stream stream, string? modelName, IfcReadOptions? options)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 65536, leaveOpen: true);
        return Open(reader, modelName, options);
    }

    /// <summary>Parses an existing IFC STEP stream into a structured model with storeys, elements, properties, and meshes.</summary>
    public static IfcModel Open(TextReader reader, string? modelName = null) => Open(reader, modelName, options: null);

    /// <summary>Parses an IFC text stream with the specified read options.</summary>
    public static IfcModel Open(TextReader reader, string? modelName, IfcReadOptions? options)
    {
        ArgumentNullException.ThrowIfNull(reader);

        var step = StepReader.ReadForImport(reader);
        var schema = ReadSchema(step);

        var model = new IfcModel
        {
            ProjectName = modelName ?? step.FileName ?? "Imported IFC Project",
            Schema = schema,
            SourceSchemaIdentifier = step.Schema,
        };
        model.Storeys.Clear(); // Clear default storey

        // 1. Locate the project for its unit assignment and spatial metadata.
        var projectEntity = step.IndexedOfType("IFCPROJECT").FirstOrDefault();

        // 1b. Units: geometry is kept in model length units. A unit without an IfcLengthUnit
        // counterpart (e.g. centimetres) is converted to metres while reading.
        var projectUnitToken = projectEntity is null ? default : projectEntity.GetToken(8);
        var projectAssignment = step.Find(StepEntity.ParseRef(projectUnitToken));
        var assignment = projectAssignment ?? step.IndexedOfType("IFCUNITASSIGNMENT").FirstOrDefault();
        double? fileMetresPerUnit = ParseProjectUnitFactor(step, assignment, ".LENGTHUNIT.", out _);
        double geometryScale = 1.0;
        if (fileMetresPerUnit.HasValue)
        {
            var knownUnit = ToLengthUnit(fileMetresPerUnit.Value);
            model.LengthUnit = knownUnit ?? IfcLengthUnit.Metre;
            if (knownUnit is null) geometryScale = fileMetresPerUnit.Value;
        }
        double radiansPerAngleUnit = ParseProjectUnitFactor(step, assignment, ".PLANEANGLEUNIT.", out var angleUnit) ?? 1.0;
        bool isDegree = IsDegreeFactor(radiansPerAngleUnit)
            && string.Equals(angleUnit?.GetString(2)?.Trim(), "DEGREE", StringComparison.OrdinalIgnoreCase);
        model.AngleUnit = isDegree ? IfcPlaneAngleUnit.Degree : IfcPlaneAngleUnit.Radian;
        if (options?.LegacyIfcIoRevolvedAnglesInRadians == true)
            radiansPerAngleUnit = 1.0;
        else if (isDegree)
            // Recognized degrees use one continuous conversion, including at 360°.
            radiansPerAngleUnit = Math.PI / 180.0;

        var projectContext = FindModelContext(projectEntity?.GetTokenRefList(7)
            .Select(id => step.Find(id)).OfType<StepEntity>() ?? []);
        var contextList = projectEntity is null ? default : projectEntity.GetToken(7);
        bool contextsAbsent = contextList.IsEmpty || contextList.SequenceEqual("$")
            || (contextList.Length >= 2 && contextList[0] == '(' && contextList[^1] == ')'
                && StepWriter.TrimSeparators(contextList[1..^1]).IsEmpty);
        // Keep reading geometry in files with an absent project context list, but never attach an unbound operation.
        var geometryContext = contextsAbsent ? FindModelContext(step.IndexedOfType("IFCGEOMETRICREPRESENTATIONCONTEXT")) : projectContext;
        var worldFrame = geometryContext is null ? IfcTransform.Identity
            : ParseAxis2Placement(step, geometryContext.GetTokenRef(4), preserveExplicitReference: true);
        model.HasModelMapConversion = projectContext is not null && step.IndexedOfType("IFCMAPCONVERSION")
            .Any(conversion => conversion.GetTokenRef(0) == projectContext.Id);
        var (retainedSiteId, retainedBuildingId) = ReadSpatialContext(model, step, projectEntity, geometryContext, geometryScale);

        // 2. Parse Storeys
        var storeyMap = new Dictionary<int, IfcBuildingStorey>();
        foreach (var sEnt in step.IndexedOfType("IFCBUILDINGSTOREY"))
        {
            var storey = new IfcBuildingStorey
            {
                Name = sEnt.GetString(2) ?? $"Level {sEnt.Id}",
                Elevation = (sEnt.GetReal(9) ?? 0.0) * geometryScale,
                ElevationOmitted = sEnt.GetReal(9) is null,
                GlobalId = sEnt.GetString(0),
            };
            model.RegisterStorey(storey);
            storeyMap[sEnt.Id] = storey;
        }

        if (model.Storeys.Count == 0)
        {
            var defStorey = new IfcBuildingStorey { Name = "Level 1", Elevation = 0.0, IsSyntheticImportFallback = true };
            model.RegisterStorey(defStorey);
        }

        // 3. Parse Materials & Styles
        var (geomToMaterialMap, materialAppearances) = ReadSurfaceStyles(step);

        var productTypes = GetProductImportTypes(step, schema);
        // 4. Resolve direct containment before inheriting it through decomposition.
        var elementToContainer = new Dictionary<int, int>();
        foreach (var relSpatial in step.IndexedOfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"))
        {
            int? containerId = StepEntity.ParseRef(relSpatial.GetToken(5));
            if (containerId is not { } container || step.FindType(container) is null) continue;
            bool isStorey = storeyMap.ContainsKey(container);
            // A storey takes precedence if a malformed file lists an element in more than one container.
            // An unsupported container still blocks inheritance from the product's assembly host.
            foreach (int id in relSpatial.GetTokenRefList(4))
                if (isStorey) elementToContainer[id] = container;
                else elementToContainer.TryAdd(id, container);
        }
        // Elements contained directly in a site or a building have no storey. They are put in the first storey, and
        // remember their container so that saving can contain them there again. The model writes only one site and one
        // building of the file, so another site or building is only remembered as a remapping warning.
        var inheritedContainers = InheritContainers(step, storeyMap.Keys, elementToContainer, productTypes, retainedSiteId);

        // 5. Parse Property Sets and Quantity Sets
        var propertyAssignment = projectAssignment;
        var projectUnitFactors = PropertyUnitTypes
            .ToDictionary(type => type, type => ReadProjectUnitFactors(step, propertyAssignment, type, schema));
        // A degree factor that is π/180 rounded to its own precision is read as the degree IfcIO writes, so it does not
        // change an unedited angle's number. Any other declared factor converts as written
        var writtenDegree = PropertyDecimal.Parse(StepWriter.RealRoundTrip(DegreeInRadians))!.Value;
        PropertyDecimal? ReadAsDegree(PropertyDecimal? factor) =>
            isDegree && factor is { } declared && declared.IsRoundingOf(writtenDegree) ? writtenDegree : factor;
        var copiedUnitAssignment = ParseCopiedUnitRef(projectUnitToken) is null ? null : propertyAssignment;
        // Units of other measure kinds, copied once each, so that the properties that share a unit share its copy. An
        // IFC4 project without units declares none, so its properties' measures have no default unit
        bool noProjectUnits = schema != IfcSchema.Ifc2x3 && projectUnitToken.SequenceEqual("$");
        var projectOtherUnits = new Dictionary<string, (bool Found, ImportedPropertyUnit? Unit)>();
        var explicitOtherUnits = new Dictionary<(int?, string?), ImportedPropertyUnit?>();
        ImportedPropertyUnit? CopyOtherUnit(int? id, string? unitType)
        {
            if (!explicitOtherUnits.TryGetValue((id, unitType), out var copied))
                explicitOtherUnits[(id, unitType)] = copied = ReadImportedPropertyUnit(step, id, unitType, schema);
            return copied;
        }
        (bool Found, ImportedPropertyUnit? Unit) ProjectOtherUnit(string unitType)
        {
            if (!projectOtherUnits.TryGetValue(unitType, out var projectUnit))
                projectOtherUnits[unitType] = projectUnit = noProjectUnits
                    ? (true, null) : ReadProjectOtherUnit(step, copiedUnitAssignment, unitType, schema, id => CopyOtherUnit(id, unitType));
            return projectUnit;
        }
        // A value as read with the unit attribute that applies to it: a property's or a table column's own Unit, the
        // Unit of the enumeration that an enumerated value refers to, or "$" for the project unit
        IfcValue ReadPropertyValue(ReadOnlySpan<char> token, ReadOnlySpan<char> unitToken, Iso8859Revision revision, bool exposeType = true)
        {
            // StepReader has already replaced comments with separators; print control directives around the
            // value and its literal separate tokens too
            string? rawVal = token.IsEmpty || token is "$" or "*" ? null : token.ToString();
            int typeEnd = rawVal?.IndexOf('(') ?? -1;
            string? nominalType = typeEnd > 0 ? StepWriter.TrimSeparators(rawVal.AsSpan(0, typeEnd)).ToString().ToUpperInvariant() : null;
            string value = ExtractNominalValue(rawVal, revision);
            PropertyDecimal? unitFactor = null;
            bool hasExplicitUnit = !unitToken.SequenceEqual("$");
            int? unitId = StepEntity.ParseRef(unitToken);
            bool canKeepUnit = !hasExplicitUnit;
            bool unitUnresolved = false;
            ImportedPropertyUnit? ownUnit = null;
            if (OtherMeasureUnitType(nominalType, schema) is { } otherUnitType)
            {
                if (hasExplicitUnit)
                {
                    ownUnit = CopyOtherUnit(ParseCopiedUnitRef(unitToken), otherUnitType);
                    canKeepUnit = ownUnit is not null;
                }
                else
                {
                    var projectUnit = ProjectOtherUnit(otherUnitType);
                    ownUnit = projectUnit.Unit;
                    canKeepUnit = projectUnit.Found;
                }
                unitUnresolved = !canKeepUnit;
            }
            else if (PropertyUnitType(nominalType) is { } unitType)
            {
                unitFactor = hasExplicitUnit
                    ? ReadPropertyUnitFactor(step, step.Find(unitId), unitType, schema, allowZeroOffset: false)
                    : projectUnitFactors[unitType].PropertyFactor;
                if (unitType == ".PLANEANGLEUNIT." && (!hasExplicitUnit || (angleUnit is not null && unitId == angleUnit.Id)))
                    unitFactor = ReadAsDegree(unitFactor);
                canKeepUnit = unitFactor.HasValue;
                unitUnresolved = !canKeepUnit && (hasExplicitUnit || (!noProjectUnits && !projectUnitFactors[unitType].IsAbsent));
                if (unitUnresolved)
                {
                    // The scale reader handles standard units. Preserve a dimension-checked derived or affine
                    // unit as an override so IDS can evaluate its graph, and save with the original nominal.
                    var copied = hasExplicitUnit ? CopyOtherUnit(ParseCopiedUnitRef(unitToken), unitType) : ProjectOtherUnit(unitType).Unit;
                    if (copied is not null && copied.Records.Any(record => record.Type is "IFCDERIVEDUNIT"
                        or "IFCCONVERSIONBASEDUNITWITHOFFSET"))
                    {
                        ownUnit = copied;
                        canKeepUnit = true;
                        unitUnresolved = false;
                    }
                }
            }
            else if (hasExplicitUnit && nominalType is "IFCNUMERICMEASURE" or "IFCCOUNTMEASURE" or "IFCCONTEXTDEPENDENTMEASURE" or "IFCREAL" or "IFCINTEGER")
            {
                // The explicit IfcUnit supplies the meaning of this number; its wrapper says nothing about dimensions.
                ownUnit = CopyOtherUnit(ParseCopiedUnitRef(unitToken), null);
                canKeepUnit = ownUnit is not null;
                unitUnresolved = !canKeepUnit;
            }
            return new IfcValue
            {
                Value = value,
                Type = exposeType ? PropertyValueType(nominalType) : "IfcText",
                ImportedNominalType = nominalType,
                ImportedStepValue = canKeepUnit && nominalType is not null
                    ? ReadImportedPropertyLiteral(rawVal!.AsSpan(typeEnd + 1), nominalType, value, schema, revision) : null,
                ImportedValue = value,
                ImportedSchema = schema,
                ImportedUnitFactor = unitFactor,
                ImportedUnit = ownUnit,
                ImportedUnitUnresolved = unitUnresolved,
            };
        }

        void ReadPropertyValues(List<IfcValue> target, StepEntity entity, int index, ReadOnlySpan<char> unitToken)
        {
            if (entity.GetRawList(index) is not { } items) return;
            foreach (string item in items) target.Add(ReadPropertyValue(item, unitToken, entity.Revision));
        }

        // Enumerations are read once each, so that the properties that refer to one share it
        var enumerations = new Dictionary<int, IfcPropertyEnumeration>();
        IfcPropertyEnumeration ReadEnumeration(StepEntity entity)
        {
            if (enumerations.TryGetValue(entity.Id, out var enumeration)) return enumeration;
            enumeration = new IfcPropertyEnumeration { Name = entity.GetTokenString(0) ?? string.Empty };
            ReadPropertyValues(enumeration.Values, entity, 1, entity.GetToken(2));
            return enumerations[entity.Id] = enumeration;
        }

        // Reuse the property for each STEP id, but do not follow back edges. Check the full depth even when the
        // subtree was already read through a shallower path.
        var openComplexProperties = new HashSet<int>();
        var readProperties = new Dictionary<int, (IfcProperty Property, int Height)>();
        IfcProperty? ReadProperty(StepEntity? entity, int depth, out int height)
        {
            height = 0;
            if (entity is null || openComplexProperties.Contains(entity.Id)) return null;
            if (readProperties.TryGetValue(entity.Id, out var saved))
            {
                height = saved.Height;
                CheckDepth(depth + height);
                return saved.Property;
            }
            if (entity.Type.Equals("IFCCOMPLEXPROPERTY", StringComparison.OrdinalIgnoreCase)) CheckDepth(depth + 1);
            var property = ReadPropertyRecord(entity, depth, out height);
            if (property is not null) readProperties.Add(entity.Id, (property, height));
            return property;

            void CheckDepth(int total)
            {
                if (total > MaxComplexPropertyDepth)
                    throw new InvalidDataException($"Cannot read property #{entity.Id}: complex property depth exceeds {MaxComplexPropertyDepth}.");
            }
        }

        IfcProperty? ReadPropertyRecord(StepEntity entity, int depth, out int height)
        {
            height = 0;
            string name = entity.GetTokenString(0) ?? "Property";
            string? description = entity.GetTokenString(1);
            switch (entity.Type.ToUpperInvariant())
            {
                case "IFCPROPERTYSINGLEVALUE":
                    return IfcPropertySingleValue.FromNominal(name, description, ReadPropertyValue(entity.GetToken(2), entity.GetToken(3), entity.Revision, exposeType: false));
                case "IFCPROPERTYENUMERATEDVALUE":
                {
                    var reference = step.Find(StepEntity.ParseRef(entity.GetToken(3))) is { } found
                        && found.Type.Equals("IFCPROPERTYENUMERATION", StringComparison.OrdinalIgnoreCase) ? found : null;
                    var enumerated = new IfcPropertyEnumeratedValue
                    {
                        Name = name,
                        Description = description,
                        Enumeration = reference is null ? null : ReadEnumeration(reference),
                    };
                    ReadPropertyValues(enumerated.Values, entity, 2, reference is null ? "$" : reference.GetToken(2));
                    return enumerated;
                }
                case "IFCPROPERTYLISTVALUE":
                {
                    var list = new IfcPropertyListValue { Name = name, Description = description, DeclaredUnit = ReadDeclaredUnit(3) };
                    ReadPropertyValues(list.Values, entity, 2, entity.GetToken(3));
                    return list;
                }
                case "IFCPROPERTYBOUNDEDVALUE":
                {
                    IfcValue? ReadBound(int index)
                    {
                        var token = entity.GetToken(index);
                        return token.IsEmpty || token is "$" or "*" ? null : ReadPropertyValue(token, entity.GetToken(4), entity.Revision);
                    }
                    return new IfcPropertyBoundedValue
                    {
                        Name = name,
                        Description = description,
                        UpperBound = ReadBound(2),
                        LowerBound = ReadBound(3),
                        SetPoint = schema != IfcSchema.Ifc2x3 ? ReadBound(5) : null,
                        DeclaredUnit = ReadDeclaredUnit(4),
                    };
                }
                case "IFCPROPERTYTABLEVALUE":
                {
                    var table = new IfcPropertyTableValue
                    {
                        Name = name,
                        Description = description,
                        Expression = entity.GetTokenString(4),
                        CurveInterpolation = schema == IfcSchema.Ifc2x3 ? null : ReadEnumerationName(entity.GetToken(7)),
                        DeclaredDefiningUnit = ReadDeclaredUnit(5),
                        DeclaredDefinedUnit = ReadDeclaredUnit(6),
                    };
                    ReadPropertyValues(table.DefiningValues, entity, 2, entity.GetToken(5));
                    ReadPropertyValues(table.DefinedValues, entity, 3, entity.GetToken(6));
                    return table;
                }
                case "IFCCOMPLEXPROPERTY":
                {
                    openComplexProperties.Add(entity.Id);
                    height = 1;
                    var complex = new IfcComplexProperty { Name = name, Description = description, UsageName = entity.GetTokenString(2) ?? string.Empty };
                    foreach (int nestedId in entity.GetTokenRefList(3))
                    {
                        if (openComplexProperties.Contains(nestedId)) continue; // A pruned back edge is not an unsupported property.
                        var child = step.Find(nestedId);
                        if (ReadProperty(child, depth + 1, out int nestedHeight) is not { } nested)
                        {
                            (complex.OmittedChildren ??= []).Add(OmittedProperty(child, nestedId));
                            continue;
                        }
                        complex.Properties.Add(nested);
                        height = Math.Max(height, 1 + nestedHeight);
                    }
                    openComplexProperties.Remove(entity.Id);
                    return complex;
                }
                default:
                    return null;
            }

            ImportedPropertyUnit? ReadDeclaredUnit(int index) => schema == IfcSchema.Ifc4
                && ParseCopiedUnitRef(entity.GetToken(index)) is int id ? CopyOtherUnit(id, null) : null;
        }

        static string OmittedProperty(StepEntity? entity, int id) => entity is null
            ? $"missing property #{id}" : $"{entity.Type} '{entity.GetTokenString(0)}' (#{id})";

        var psetMap = new Dictionary<int, IfcPropertySet>();
        foreach (var psetEnt in step.IndexedOfType("IFCPROPERTYSET"))
        {
            string psetName = psetEnt.GetTokenString(2) ?? "PropertySet";
            var pset = new IfcPropertySet(psetName) { Description = psetEnt.GetTokenString(3) };
            foreach (int pId in psetEnt.GetTokenRefList(4))
            {
                var propertyEntity = step.Find(pId);
                if (ReadProperty(propertyEntity, 0, out _) is { } property) pset.Properties.Add(property);
                else (pset.OmittedProperties ??= []).Add(OmittedProperty(propertyEntity, pId));
            }
            psetMap[psetEnt.Id] = pset;
        }

        var qsetMap = new Dictionary<int, IfcQuantitySet>();
        var quantityWarnings = new List<string>();
        var siUnit = new PropertyDecimal(1, 0);
        bool noProjectAssignment = projectEntity is null || projectUnitToken.SequenceEqual("$");
        var projectAreaFactor = QuantityDefaultFactor(".AREAUNIT.");
        var projectVolumeFactor = QuantityDefaultFactor(".VOLUMEUNIT.");
        var (declaredLengthFactor, _, noDeclaredLength) = projectUnitFactors[".LENGTHUNIT."];
        // When geometry is converted to metres, use the original STEP unit factor for occurrence lengths too.
        bool convertOccurrenceLengths = geometryScale != 1;
        PropertyDecimal? occurrenceLengthFactor = convertOccurrenceLengths ? declaredLengthFactor
            : noProjectAssignment || noDeclaredLength || (declaredLengthFactor.HasValue && fileMetresPerUnit.HasValue) ? siUnit : null;
        convertOccurrenceLengths |= !occurrenceLengthFactor.HasValue;
        foreach (var qsetEnt in step.IndexedOfType("IFCELEMENTQUANTITY"))
        {
            string qsetName = qsetEnt.GetString(2) ?? "BaseQuantities";
            string? desc = qsetEnt.GetString(3);
            string? method = qsetEnt.GetString(4);
            var qset = new IfcQuantitySet(qsetName, desc, method);
            var qIds = qsetEnt.GetRefList(5);

            foreach (int qId in qIds)
            {
                var qEnt = step.Find(qId);
                if (qEnt is null) continue;

                string qName = qEnt.GetString(0) ?? "Quantity";
                string? qDesc = qEnt.GetString(1);
                if (qEnt.Type is "IFCQUANTITYAREA" or "IFCQUANTITYVOLUME")
                {
                    bool isArea = qEnt.Type == "IFCQUANTITYAREA";
                    string unitType = isArea ? ".AREAUNIT." : ".VOLUMEUNIT.";
                    var unitToken = qEnt.GetToken(2);
                    bool usesDefault = unitToken.SequenceEqual("$");
                    int? explicitUnitId = StepEntity.ParseRef(unitToken);
                    var factor = usesDefault ? (isArea ? projectAreaFactor : projectVolumeFactor)
                        : ReadPropertyUnitFactor(step, step.Find(explicitUnitId), unitType, schema);
                    if (ReadSiQuantity(qEnt.GetToken(3), factor) is double siValue)
                    {
                        if (isArea) qset.AddArea(qName, siValue, qDesc);
                        else qset.AddVolume(qName, siValue, qDesc);
                    }
                    else
                    {
                        string unitSource = usesDefault ? $"project {unitType}"
                            : explicitUnitId is int id ? $"unit #{id}" : "invalid explicit unit";
                        quantityWarnings.Add($"Omitted {qEnt.Type} #{qId}: cannot express its value in SI using {unitSource}.");
                    }
                    continue;
                }
                double val = qEnt.GetReal(3) ?? 0.0;

                if (qEnt.Type.Equals("IFCQUANTITYLENGTH", StringComparison.OrdinalIgnoreCase))
                {
                    double? metresPerQuantityUnit = qEnt.GetRef(2) is int unitId
                        ? PositiveUnitFactor(step, step.Find(unitId), ".LENGTHUNIT.")
                        : fileMetresPerUnit;
                    if (metresPerQuantityUnit is double metres)
                        val *= metres / model.LengthUnit.MetresPerUnit();
                    qset.AddLength(qName, val, qDesc);
                }
                else if (qEnt.Type.Equals("IFCQUANTITYCOUNT", StringComparison.OrdinalIgnoreCase))
                {
                    qset.AddCount(qName, val, qDesc);
                }
                else if (qEnt.Type.Equals("IFCQUANTITYWEIGHT", StringComparison.OrdinalIgnoreCase))
                {
                    qset.AddWeight(qName, val, qDesc);
                }
            }
            if (qset.Quantities.Count > 0) qsetMap[qsetEnt.Id] = qset;
        }
        model.QuantityImportWarnings = quantityWarnings.AsReadOnly();

        PropertyDecimal? QuantityDefaultFactor(string unitType)
        {
            var (factor, _, isAbsent) = projectUnitFactors[unitType];
            return noProjectAssignment || isAbsent ? siUnit : factor;
        }

        var elementPropertySets = new Dictionary<int, List<IfcPropertySet>>();
        var elementQuantitySets = new Dictionary<int, List<IfcQuantitySet>>();
        var groupQuantityNames = new Dictionary<int, HashSet<string>>();
        foreach (var relProps in step.IndexedOfType("IFCRELDEFINESBYPROPERTIES"))
        {
            var elemIds = relProps.GetTokenRefList(4);
            if (relProps.GetTokenRef(5) is int propDefId)
                AttachDefinition(propDefId, elemIds);
            else if (schema != IfcSchema.Ifc2x3)
                foreach (int id in relProps.GetTypedRefList(5, "IFCPROPERTYSETDEFINITIONSET"))
                    AttachDefinition(id, elemIds);
        }

        void AttachDefinition(int propDefId, List<int> elemIds)
        {
            if (psetMap.TryGetValue(propDefId, out var pset))
            {
                foreach (int eId in elemIds)
                {
                    if (!elementPropertySets.TryGetValue(eId, out var list))
                    {
                        list = [];
                        elementPropertySets[eId] = list;
                    }
                    list.Add(pset);
                }
            }
            else if (step.Find(propDefId) is { Type: "IFCELEMENTQUANTITY" } quantityDefinition)
            {
                qsetMap.TryGetValue(propDefId, out var qset);
                string? quantityName = qset?.Name;
                foreach (int eId in elemIds)
                {
                    if (step.Find(eId) is { Type: "IFCGROUP" or "IFCSYSTEM" or "IFCDISTRIBUTIONSYSTEM" or "IFCZONE" })
                    {
                        // An assignment can be lost even when none of its quantities could be decoded.
                        if (!groupQuantityNames.TryGetValue(eId, out var names))
                            groupQuantityNames[eId] = names = new(StringComparer.Ordinal);
                        names.Add(quantityName ??= quantityDefinition.GetString(2) ?? "BaseQuantities");
                    }
                    if (qset is null) continue;
                    if (!elementQuantitySets.TryGetValue(eId, out var qlist))
                    {
                        qlist = [];
                        elementQuantitySets[eId] = qlist;
                    }
                    qlist.Add(qset);
                }
            }
        }

        // 6. Parse Elements & Meshes (meshes are resolved into world coordinates)
        var geometry = new GeometryReadContext(
            step,
            geomToMaterialMap,
            IfcTransform.Scale(geometryScale).Multiply(worldFrame),
            radiansPerAngleUnit,
            schema,
            omitUnsupportedPlacements: schema == IfcSchema.Ifc4x3,
            keepParametric: geometryScale == 1.0,
            legacyIfcIoLShapePositionIsCorner: options?.LegacyIfcIoLShapePositionIsCorner == true);
        if (schema == IfcSchema.Ifc4)
        {
            // Spatial placements belong to the receiving model, even if its map operation is assigned later.
            model._mapConversionWorldFrame = worldFrame with { Origin = worldFrame.Origin * geometryScale };
            var conversion = model.ReadMapConversion(step, projectContext?.Id, geometryScale, geometry.GeometryWarnings);
            if (conversion is not null)
                model.SetImportedMapConversion(conversion, model._mapConversionWorldFrame);
            model.ReadMapSpatialPlacements(step, retainedSiteId, retainedBuildingId, storeyMap, geometryScale,
                conversion is null ? null : geometry.GeometryWarnings);
        }
        foreach (var materialProfile in step.IndexedOfType("IFCMATERIALPROFILE"))
            if (materialProfile.GetTokenRef(3) is int profileId) geometry.MaterialLinkedProfiles.TryAdd(profileId, new object());
        var defaultStorey = model.Storeys[0];
        IfcBuildingStorey ImportStorey(int? containerId, string? containerType)
        {
            int? storeyId = containerId;
            if (containerId is int room && containerType == "IFCSPACE")
                storeyId = elementToContainer.TryGetValue(room, out int roomStorey) ? roomStorey : null;
            return storeyId is int spatialId && storeyMap.TryGetValue(spatialId, out var storey) ? storey : defaultStorey;
        }
        var allElementsMap = new Dictionary<int, IfcElement>();
        var hostsWithoutBody = FindVoidHosts(step, productTypes);
        hostsWithoutBody.UnionWith(FindPortHosts(step, productTypes));
        foreach (var relation in step.IndexedOfType("IFCRELCONNECTSPORTS"))
            if (StepEntity.ParseRef(relation.GetToken(6)) is int realizingId) hostsWithoutBody.Add(realizingId);

        foreach (var entity in step.InFileOrder(productTypes.ContainsKey))
        {
            var occurrence = productTypes[entity.Type];
            int? shapeDefId = entity.GetRef(6);
            if (occurrence.NeedsBody && !hostsWithoutBody.Contains(entity.Id) && !HasBodyRepresentation(step, shapeDefId)) continue;

            string globalId = entity.GetTokenString(0) ?? IfcGuid.NewGuid();
            string name = entity.GetString(2) ?? entity.Type;
            string? description = entity.GetTokenString(3);
            string? tag = occurrence.TagIndex >= 0 ? entity.GetString(occurrence.TagIndex) : null;

            int? containerId = elementToContainer.TryGetValue(entity.Id, out int id) ? id : null;
            string? containerType = step.FindType(containerId);
            var targetStorey = ImportStorey(containerId, containerType);

            bool isSpace = entity.Type.Equals("IFCSPACE", StringComparison.OrdinalIgnoreCase);
            bool isOpening = occurrence.IsOpening;

            IfcElement element;
            if (isOpening)
            {
                element = new IfcOpeningElement
                {
                    Id = entity.Id,
                    Name = name,
                    IfcType = entity.Type,
                    GlobalId = globalId,
                    Tag = tag,
                };
            }
            else if (isSpace)
            {
                string? longName = entity.GetString(7);
                string? spaceObjectType = DecodeStepLabel(entity.GetRaw(4), entity.Revision);
                // Argument 9 is InteriorOrExteriorSpace in IFC2X3 and PredefinedType in IFC4. Earlier IfcIO versions
                // wrote the classification at 8 and the composition at 9. Other IFC4 space types, and an omitted one,
                // read as not defined.
                // Spaces and the print control directives \N\ and \F\ around a token only separate it
                string? compositionToken = TrimStepSeparators(entity.GetRaw(8))?.ToUpperInvariant();
                string classificationToken = TrimStepSeparators(entity.GetRaw(9))?.ToUpperInvariant() ?? "$";
                if (classificationToken is ".ELEMENT." or ".COMPLEX." or ".PARTIAL." &&
                    compositionToken is ".INTERNAL." or ".EXTERNAL." or ".NOTDEFINED.")
                    classificationToken = compositionToken;
                var classification = classificationToken switch
                {
                    ".INTERNAL." => IfcInternalOrExternal.Internal,
                    ".EXTERNAL." => IfcInternalOrExternal.External,
                    _ => IfcInternalOrExternal.NotDefined,
                };
                var space = new IfcSpace
                {
                    Id = entity.Id,
                    Name = name,
                    LongName = longName ?? name,
                    ObjectType = spaceObjectType,
                    InteriorOrExteriorSpace = classification,
                    // Only a declared IfcSpaceTypeEnum value, or an omitted one, is kept; a user-defined type only with
                    // an ObjectType that is a valid IfcLabel (empty included)
                    ImportedIfc4PredefinedType = model.Schema == IfcSchema.Ifc4
                        && (classificationToken is "$" or ".SPACE." or ".PARKING." or ".GFA." or ".INTERNAL." or ".EXTERNAL." or ".NOTDEFINED."
                            || classificationToken == ".USERDEFINED." && spaceObjectType is not null)
                        ? classificationToken : null,
                    IfcType = entity.Type,
                    GlobalId = globalId,
                    Tag = description,
                };
                element = space;
            }
            else
            {
                element = new IfcElement
                {
                    Id = entity.Id,
                    Name = name,
                    IfcType = entity.Type,
                    GlobalId = globalId,
                    Tag = tag,
                };
            }

            element.Description = description;
            if (!isSpace) element.ObjectType = entity.GetTokenString(4);

            // Link property sets and quantity sets
            if (elementPropertySets.TryGetValue(entity.Id, out var psets))
            {
                element.PropertySets.AddRange(psets);
            }
            if (elementQuantitySets.TryGetValue(entity.Id, out var qsets))
            {
                element.QuantitySets.AddRange(qsets);

                if (element is IfcSpace spaceElem)
                {
                    foreach (var qs in qsets)
                    {
                        var area = qs.GetArea("GrossFloorArea") ?? qs.GetArea("NetFloorArea") ?? qs.GetArea("GrossArea");
                        if (area.HasValue && spaceElem.GrossFloorArea <= 0) spaceElem.GrossFloorArea = area.Value;

                        var netArea = qs.GetArea("NetFloorArea");
                        if (netArea.HasValue && spaceElem.NetFloorArea <= 0) spaceElem.NetFloorArea = netArea.Value;

                        var height = qs.GetLength("Height") ?? qs.GetLength("ClearHeight");
                        if (height.HasValue && spaceElem.Height <= 0) spaceElem.Height = height.Value;

                        var vol = qs.GetVolume("GrossVolume") ?? qs.GetVolume("NetVolume");
                        if (vol.HasValue && spaceElem.GrossVolume <= 0) spaceElem.GrossVolume = vol.Value;
                    }
                }
            }

            // Parse Mesh / Solid Geometry
            if (shapeDefId.HasValue && ResolveObjectPlacement(geometry, entity.GetTokenRef(5)) is { } placement)
            {
                BeginElementImport(geometry);
                var mesh = ParseGeometry(geometry, shapeDefId.Value, name, placement, out var mat, out var solid, out var revSolid,
                    out var boolResult, out var booleanMeshFallback, out var refinableSweep, bodyOnly: occurrence.NeedsBody,
                    LocalPlacementFrame(geometry, entity.GetTokenRef(5)));
                EndElementImport(geometry, entity, globalId, name, hasGeometry: mesh is not null);
                if (refinableSweep is not null) geometry.SweepRefinements.Add((element, refinableSweep, placement));
                element.BooleanMeshFallback = booleanMeshFallback;
                element.SetBooleanDisplay(boolResult, mesh, current: true);
                if (solid is not null)
                {
                    element.Solid = solid;
                }
                if (revSolid is not null)
                {
                    element.RevolvedSolid = revSolid;
                }
                if (mat is not null)
                {
                    element.SurfaceMaterial = mat;
                }
            }
            else if (shapeDefId.HasValue)
            {
                model.UnsupportedPlacementCount++;
            }

            if (!isSpace && ImportedOccurrenceTail(entity, element, schema, projectAreaFactor, convertOccurrenceLengths,
                occurrenceLengthFactor) is { } tail)
            {
                element.ImportedEntity = entity.Type.ToUpperInvariant();
                element.ImportedSchema = schema;
                element.ImportedTail = tail;
                if (WrittenClass(element.ImportedEntity) is "IFCDOOR" or "IFCWINDOW")
                    element.ImportedLocalAxesChanged = LocalFrame(geometry, entity.GetRef(5)) is not { IsTranslationOnly: true };
            }
            allElementsMap[entity.Id] = element;
            if (isSpace)
            {
                targetStorey.Spaces.Add((IfcSpace)element);
            }
            else if (!isOpening)
            {
                targetStorey.Elements.Add(element);
                // The retained site's body is read as an element, which that site contains.
                bool isSiteBody = entity.Id == retainedSiteId;
                if (isSiteBody) model._siteTerrain = element;
                else if (containerId is null)
                {
                    element.CanInheritFillingContainer = true;
                    element.ImportedContainerStorey = targetStorey;
                }
                var container = isSiteBody ? ImportedSpatialContainer.Site : containerType switch
                {
                    "IFCSITE" => ImportedSpatialContainer.Site,
                    "IFCBUILDING" => ImportedSpatialContainer.Building,
                    null or "IFCBUILDINGSTOREY" or "IFCSPACE" => ImportedSpatialContainer.None,
                    _ => ImportedSpatialContainer.Unsupported,
                };
                if (container != ImportedSpatialContainer.None)
                {
                    element.ImportedContainer = container;
                    element.ImportedContainerIsWritten = container switch
                    {
                        ImportedSpatialContainer.Site => isSiteBody || containerId == retainedSiteId,
                        ImportedSpatialContainer.Building => containerId == retainedBuildingId,
                        _ => false,
                    };
                    element.ImportedContainerStorey = targetStorey;
                }
            }
        }

        // The schema table describes concrete descendants of IfcTypeProduct, not process or resource types.
        // For read-only IFC4X3, inspect the common IFC4 type classes as a subset.
        var productTypeSchema = schema == IfcSchema.Ifc4x3 ? IfcSchema.Ifc4 : schema;
        var typeUnitFactors = projectUnitFactors.ToDictionary(pair => pair.Key, pair => pair.Value.ScaleFactor);
        var typeMap = new Dictionary<int, IfcTypeProduct>();
        foreach (string entityType in step.IndexedTypeNames)
        {
            if (!IfcTypeAttributes.TryGetTail(productTypeSchema, entityType, out _)) continue;
            foreach (var typeEnt in step.IndexedOfType(entityType))
            {
                var type = new IfcTypeProduct
                {
                    Name = typeEnt.GetTokenString(2) ?? string.Empty,
                    IfcType = typeEnt.Type.ToUpperInvariant(),
                    GlobalId = typeEnt.GetTokenString(0),
                    Description = typeEnt.GetTokenString(3),
                    ApplicableOccurrence = typeEnt.GetTokenString(4),
                    Tag = typeEnt.GetTokenString(7),
                    ImportedEntity = typeEnt.Type.ToUpperInvariant(),
                    ImportedSchema = schema,
                    ImportedTail = ImportedTypeTail(typeEnt, schema),
                    ImportedUnitFactors = typeUnitFactors,
                };
                foreach (int psetId in typeEnt.GetTokenRefList(5))
                {
                    if (psetMap.TryGetValue(psetId, out var pset)) type.PropertySets.Add(pset);
                    else (type.OmittedDefinitionData ??= []).Add($"unsupported property set definition #{psetId}");
                }
                if (!typeEnt.GetToken(6).SequenceEqual("$"))
                    (type.OmittedDefinitionData ??= []).Add("type representation maps");
                if (elementPropertySets.TryGetValue(typeEnt.Id, out var related))
                    foreach (var pset in related)
                        if (!type.PropertySets.Contains(pset)) type.PropertySets.Add(pset);
                typeMap[typeEnt.Id] = type;
                model.TypeProducts.Add(type);
            }
        }
        if (schema != IfcSchema.Ifc2x3)
        {
            foreach (var declaration in step.IndexedOfType("IFCRELDECLARES"))
            {
                int? contextId = StepEntity.ParseRef(declaration.GetToken(4));
                var context = step.Find(contextId);
                foreach (int id in declaration.GetTokenRefList(5))
                {
                    if (!typeMap.TryGetValue(id, out var declaredType)) continue;
                    if (projectEntity is not null && contextId == projectEntity.Id) declaredType.DeclaredInProject = true;
                    else (declaredType.OmittedDefinitionData ??= []).Add(context is null
                        ? $"declaration #{declaration.Id} with missing context"
                        : $"declaration #{declaration.Id} in {context.Type} #{context.Id}");
                }
            }
        }

        foreach (var relType in step.IndexedOfType("IFCRELDEFINESBYTYPE"))
        {
            if (StepEntity.ParseRef(relType.GetToken(5)) is not int id || !typeMap.TryGetValue(id, out var type)) continue;
            foreach (int objectId in relType.GetTokenRefList(4))
                if (allElementsMap.TryGetValue(objectId, out var typed) && typed.TypeProduct is null) typed.TypeProduct = type;
        }

        // 7. Parse Voids (IFCRELVOIDSELEMENT) and Fillings (IFCRELFILLSELEMENT)
        foreach (var relVoids in step.IndexedOfType("IFCRELVOIDSELEMENT"))
        {
            int? hostId = relVoids.GetRef(4);
            int? openId = relVoids.GetRef(5);
            if (hostId.HasValue && openId.HasValue &&
                allElementsMap.TryGetValue(hostId.Value, out var hostElem) &&
                allElementsMap.TryGetValue(openId.Value, out var openElem) &&
                openElem is IfcOpeningElement opening)
            {
                if (!hostElem.Openings.Contains(opening))
                {
                    hostElem.Openings.Add(opening);
                }
            }
        }

        // Refine standalone sweeps only after all required geometry has been charged. Optional
        // display detail must not exhaust the budget needed by a later product or Boolean.
        foreach (var (element, sweep, placement) in geometry.SweepRefinements)
        {
            if (element.TakesPartInCut) continue;
            var refined = ParseSweptSolid(geometry, sweep, element.Name, out _, out _, placement, refineSweep: true);
            if (refined is not { TriangleCount: > 0 }) continue;
            geometry.ChargeVertices(refined.Vertices.Count);
            if (SweepSurvivesPlacement(refined, null)) element.Mesh = refined;
        }
        geometry.SweepRefinements.Clear();

        foreach (var relFills in step.IndexedOfType("IFCRELFILLSELEMENT"))
        {
            int? openId = relFills.GetRef(4);
            int? fillId = relFills.GetRef(5);
            if (openId.HasValue && fillId.HasValue &&
                allElementsMap.TryGetValue(openId.Value, out var openElem) &&
                openElem is IfcOpeningElement opening &&
                allElementsMap.TryGetValue(fillId.Value, out var fillElem))
            {
                opening.Filling = fillElem;
            }
        }

        // The inheritance walk records ancestors before descendants. Unsupported intermediate products
        // still pass on their nearest imported host, but a direct assignment starts a new chain.
        var filled = allElementsMap.Values.SelectMany(element => element.Openings).Select(opening => opening.Filling).ToHashSet();
        var inheritedContainersHost = new Dictionary<int, IfcElement>();
        foreach (var (childId, parentId) in inheritedContainers)
        {
            var parent = allElementsMap.GetValueOrDefault(parentId);
            if (parent is null or IfcSpace or IfcOpeningElement)
                parent = inheritedContainersHost.GetValueOrDefault(parentId);
            if (allElementsMap.GetValueOrDefault(childId) is { } child and not IfcSpace and not IfcOpeningElement)
            {
                child.CanInheritFillingContainer = true;
                bool fills = step.Find(parentId) is { } above && productTypes.TryGetValue(above.Type, out var aboveType)
                    && aboveType.IsOpening;
                int? containerId = elementToContainer.TryGetValue(childId, out int id) ? id : null;
                child.ImportedContainerStorey ??= ImportStorey(containerId, step.FindType(containerId));
                if (fills)
                {
                    // InheritContainers gave it the host's container. The opening it is in gives that again at save
                    // time, so none is left for when it is taken out.
                    if (filled.Contains(child))
                    {
                        child.ImportedContainer = ImportedSpatialContainer.None;
                        child.ImportedContainerIsWritten = false;
                        continue;
                    }
                }
                if (parent is not null) model._inheritedContainers.Add((child, parent));
            }
            else if (parent is not null) inheritedContainersHost[childId] = parent;
        }

        // Classifications (IFCRELASSOCIATESCLASSIFICATION) of elements, openings, spaces and element types.
        var classificationSystems = new Dictionary<int, IfcClassification>();
        var classificationReferences = new Dictionary<int, IfcClassificationReference>();
        var classificationMemberships = new HashSet<(int ProductId, int TargetId)>();
        var classificationItemFacets = new HashSet<int>();
        if (schema == IfcSchema.Ifc2x3)
            foreach (var item in step.IndexedOfType("IFCCLASSIFICATIONITEM"))
                if (item.GetTokenRef(0) is int facetId) classificationItemFacets.Add(facetId);
        foreach (var relClass in step.IndexedOfType("IFCRELASSOCIATESCLASSIFICATION"))
        {
            int? referenceId = relClass.GetTokenRef(5);
            IfcClassificationReference? reference = null;
            foreach (int objectId in relClass.GetTokenRefList(4))
            {
                var classifications = allElementsMap.TryGetValue(objectId, out var classified) ? classified.Classifications
                    : typeMap.TryGetValue(objectId, out var classifiedType) ? classifiedType.Classifications : null;
                if (classifications is null) continue;
                if (referenceId is not int targetId ||
                    (reference ??= ReadClassificationReference(step, targetId, schema, classificationSystems, classificationReferences, classificationItemFacets)) is not { } target)
                {
                    foreach (int typeId in relClass.GetTokenRefList(4))
                        if (typeMap.TryGetValue(typeId, out var unreadType))
                            (unreadType.OmittedDefinitionData ??= []).Add($"type classification association #{relClass.Id}");
                    break;
                }
                if (classificationMemberships.Add((objectId, targetId)))
                    classifications.Add(target);
            }
        }

        // 8. Parse Space Boundaries (IFCRELSPACEBOUNDARY)
        var virtualTargets = new Dictionary<int, IfcVirtualBoundaryTarget>();
        foreach (var relBound in step.IndexedOfType("IFCRELSPACEBOUNDARY"))
        {
            int? spaceId = relBound.GetTokenRef(4);
            int? relElemId = relBound.GetTokenRef(5);
            if (spaceId.HasValue && allElementsMap.TryGetValue(spaceId.Value, out var spaceElem) && spaceElem is IfcSpace targetSpace)
            {
                IfcElement? relElem = null;
                if (relElemId.HasValue && allElementsMap.TryGetValue(relElemId.Value, out var boundElem))
                {
                    relElem = boundElem;
                }

                string bName = relBound.GetString(2) ?? "Boundary";
                string? bDesc = relBound.GetString(3);
                var physVirtToken = relBound.GetToken(7);
                string intExt = relBound.GetToken(8).ToString().ToUpperInvariant();
                string? externalKind = schema == IfcSchema.Ifc4 && intExt is ".EXTERNAL_EARTH." or ".EXTERNAL_WATER." or ".EXTERNAL_FIRE."
                    ? intExt : null;

                var bound = new IfcSpaceBoundary
                {
                    Name = bName,
                    Description = bDesc,
                    PhysicalOrVirtual = physVirtToken.Equals(".VIRTUAL.", StringComparison.OrdinalIgnoreCase)
                        ? IfcPhysicalOrVirtual.Virtual
                        : physVirtToken.Equals(".NOTDEFINED.", StringComparison.OrdinalIgnoreCase)
                            ? IfcPhysicalOrVirtual.NotDefined : IfcPhysicalOrVirtual.Physical,
                    InternalOrExternal = intExt switch
                    {
                        ".EXTERNAL." or ".EXTERNAL_EARTH." or ".EXTERNAL_WATER." or ".EXTERNAL_FIRE." => IfcInternalOrExternal.External,
                        ".NOTDEFINED." => IfcInternalOrExternal.NotDefined,
                        _ => IfcInternalOrExternal.Internal,
                    },
                    ImportedExternalKind = externalKind,
                    RelatedBuildingElement = relElem,
                    ImportedConnectionGeometryId = relBound.GetTokenRef(6),
                };
                if (relElem is null && bound.PhysicalOrVirtual != IfcPhysicalOrVirtual.Physical &&
                    step.Find(relElemId) is { Type: "IFCVIRTUALELEMENT" } virtualElement)
                {
                    if (!virtualTargets.TryGetValue(virtualElement.Id, out var target))
                    {
                        target = new IfcVirtualBoundaryTarget(virtualElement.GetTokenString(0) ?? IfcGuid.NewGuid(),
                            virtualElement.GetTokenString(2), virtualElement.GetTokenString(3), virtualElement.GetTokenString(4),
                            virtualElement.GetTokenString(7));
                        virtualTargets.Add(virtualElement.Id, target);
                    }
                    bound.ImportedVirtualTarget = target;
                }
                targetSpace.Boundaries.Add(bound);
            }
        }

        if (schema != IfcSchema.Ifc2x3)
        {
            RecordOmittedBoundaryLevel("IFCRELSPACEBOUNDARY1STLEVEL", "IfcRelSpaceBoundary1stLevel");
            RecordOmittedBoundaryLevel("IFCRELSPACEBOUNDARY2NDLEVEL", "IfcRelSpaceBoundary2ndLevel");
        }

        void RecordOmittedBoundaryLevel(string entityType, string label)
        {
            foreach (var relation in step.IndexedOfType(entityType))
            {
                if (relation.GetTokenRef(4) is not int id || !allElementsMap.TryGetValue(id, out var owner) ||
                    owner is not IfcSpace space) continue;
                string? name = relation.GetTokenString(2);
                (space.OmittedBoundaryWarnings ??= []).Add(
                    $"Source {label} #{relation.Id} '{name}' of space '{space.Name}' is not written: first- and second-level space boundaries are not supported.");
            }
        }

        // 9. Parse Systems & Groups (IFCSYSTEM, IFCDISTRIBUTIONSYSTEM, IFCGROUP, IFCRELASSIGNSTOGROUP)
        var groupMap = new Dictionary<int, IfcGroup>();

        foreach (var sysEnt in step.IndexedOfType("IFCSYSTEM").Concat(step.IndexedOfType("IFCDISTRIBUTIONSYSTEM")))
        {
            string sysGuid = sysEnt.GetString(0) ?? IfcGuid.NewGuid();
            string sysName = sysEnt.GetString(2) ?? "System";
            string? sysDesc = sysEnt.GetString(3);
            string sysType = sysEnt.GetString(4) ?? "HVAC";

            var sys = new IfcSystem
            {
                Name = sysName,
                Description = sysDesc,
                SystemType = sysType,
                GlobalId = sysGuid,
            };
            model.Systems.Add(sys);
            groupMap[sysEnt.Id] = sys;
        }

        foreach (var grpEnt in step.IndexedOfType("IFCGROUP"))
        {
            if (groupMap.ContainsKey(grpEnt.Id)) continue;

            string grpGuid = grpEnt.GetString(0) ?? IfcGuid.NewGuid();
            string grpName = grpEnt.GetString(2) ?? "Group";
            string? grpDesc = grpEnt.GetString(3);

            var grp = new IfcGroup
            {
                Name = grpName,
                Description = grpDesc,
                GlobalId = grpGuid,
            };
            model.Groups.Add(grp);
            groupMap[grpEnt.Id] = grp;
        }

        foreach (var zoneEnt in step.IndexedOfType("IFCZONE"))
        {
            string zoneGuid = zoneEnt.GetString(0) ?? IfcGuid.NewGuid();
            string zName = zoneEnt.GetString(2) ?? "Zone";
            string? zDesc = zoneEnt.GetString(3);
            string? zType = zoneEnt.GetString(4);

            var zone = new IfcZone(zName, zType)
            {
                GlobalId = zoneGuid,
                Description = zDesc,
            };
            model.Zones.Add(zone);
            groupMap[zoneEnt.Id] = zone;
        }

        foreach (var (groupId, group) in groupMap)
        {
            if (elementPropertySets.TryGetValue(groupId, out var sets)) group.PropertySets.AddRange(sets);
            if (groupQuantityNames.TryGetValue(groupId, out var quantityNames))
                group.OmittedQuantitySetNames = quantityNames.ToArray();
        }

        foreach (var relGroup in step.IndexedOfType("IFCRELASSIGNSTOGROUP"))
        {
            int? groupId = relGroup.GetRef(6);
            if (groupId.HasValue && groupMap.TryGetValue(groupId.Value, out var targetGroup))
            {
                var memberIds = relGroup.GetRefList(4);
                foreach (int mId in memberIds)
                {
                    if (allElementsMap.TryGetValue(mId, out var elem))
                    {
                        if (targetGroup is IfcZone z && elem is IfcSpace sp)
                        {
                            z.AddSpace(sp);
                        }
                        else if (!targetGroup.Elements.Contains(elem))
                        {
                            targetGroup.Elements.Add(elem);
                        }
                    }
                }
            }
        }

        model.ReadWorkSchedules(step, allElementsMap, assignment);

        // 9c. Parse 5D Cost Schedules & Cost Items (IFCCOSTSCHEDULE, IFCCOSTITEM, IFCAPPLIEDVALUE, IFCRELASSIGNSTOCONTROL, IFCRELNESTING)
        var costItemMap = new Dictionary<int, Model.Cost.IfcCostItem>();
        var ifc4CostEntities = new List<StepEntity>();
        var cachedRollups = new List<CachedCostRollup>();
        // Earlier IfcIO exports gave amounts in their schedule's currency when the project named none; those amounts
        // take it once the schedules are read
        bool noProjectCurrency = ProjectCurrency(step, assignment) is null;
        var legacyAmounts = new List<(int ItemId, Model.Cost.IfcCostValue Value)>();
        var costWarnings = new List<string>();
        // Values and quantities of IFC2X3 items and earlier IfcIO exports, gathered from every relation before reading
        var pendingCosts = new Dictionary<int, (List<StepEntity> Values, List<StepEntity> Quantities, HashSet<int> LegacyRates)>();
        (List<StepEntity> Values, List<StepEntity> Quantities, HashSet<int> LegacyRates) Pending(int itemId) =>
            pendingCosts.TryGetValue(itemId, out var pending) ? pending : pendingCosts[itemId] = ([], [], []);
        string projectCurrency = ProjectCurrency(step, assignment) ?? "USD";
        foreach (var ciEnt in step.IndexedOfType("IFCCOSTITEM"))
        {
            string ciGuid = ciEnt.GetString(0) ?? IfcGuid.NewGuid();
            string ciName = ciEnt.GetString(2) ?? "Cost Item";
            string? ciDesc = ciEnt.GetString(3);
            // An IFC2X3 cost item has five attributes and no identification; IfcIO writes the code in ObjectType
            string? ciCode = ciEnt.Arguments.Count == 5 ? ciEnt.GetString(4) : ciEnt.GetString(5);

            var ci = new Model.Cost.IfcCostItem(ciName, ciCode)
            {
                GlobalId = ciGuid,
                Description = ciDesc
            };

            if (model.Schema == IfcSchema.Ifc4 && ciEnt.Arguments.Count == 9)
            {
                ifc4CostEntities.Add(ciEnt);
                costItemMap[ciEnt.Id] = ci;
                continue;
            }

            // Earlier IfcIO exports wrote an 8-argument IFC4 item without PredefinedType, with totals and a unit rate
            const int valuesIndex = 6;
            var own = Pending(ciEnt.Id);
            foreach (int vRef in ciEnt.GetRefList(valuesIndex))
            {
                if (step.Find(vRef) is not { } vEnt || !IsAppliedValue(vEnt)) continue;
                own.Values.Add(vEnt);
                if (ciEnt.Arguments.Count == 8 && IsLegacyCostRate(vEnt)) own.LegacyRates.Add(vRef);
            }

            foreach (int qRef in ciEnt.GetRefList(valuesIndex + 1))
            {
                if (step.Find(qRef) is { } qEnt) own.Quantities.Add(qEnt);
            }

            costItemMap[ciEnt.Id] = ci;
        }
        var costScheduleEntities = step.IndexedOfType("IFCCOSTSCHEDULE");
        var scheduleCurrencies = ReadCostScheduleCurrencies(step, costScheduleEntities.Select(e => e.Id).ToHashSet());
        foreach (var csEnt in costScheduleEntities)
        {
            string csGuid = csEnt.GetString(0) ?? IfcGuid.NewGuid();
            string csName = csEnt.GetString(2) ?? "Cost Schedule";
            string? csDesc = csEnt.GetString(3);
            // ObjectType names a user-defined schedule type; earlier IfcIO exports wrote the currency there
            string? objectType = csEnt.GetString(4);
            // IFC2X3 has 13 attributes, as did earlier IfcIO IFC4 exports.
            bool thirteen = csEnt.Arguments.Count >= 13;
            bool legacy = HasLegacyCostScheduleLayout(csEnt, model.Schema);
            // The legacy currency was text, independent of the currencies IFC2X3 can write as monetary units.
            string? explicitCurrency = scheduleCurrencies.GetValueOrDefault(csEnt.Id);
            bool currencyInObjectType = legacy && !string.IsNullOrWhiteSpace(objectType);
            string csCurrency = explicitCurrency ?? (currencyInObjectType ? objectType!.Trim() : projectCurrency);
            var cs = new Model.Cost.IfcCostSchedule(csName, csCurrency)
            {
                GlobalId = csGuid,
                Description = csDesc,
                ObjectType = currencyInObjectType ? null : objectType,
                Ifc2x3Identification = model.Schema == IfcSchema.Ifc2x3 && thirteen ? csEnt.GetString(11) : null,
                Status = csEnt.GetString(thirteen ? 8 : 7),
            };
            if (ReadScheduleDate(step, csEnt, thirteen ? 10 : 9) is { } updateDate) cs.UpdateDate = updateDate;
            if (model.Schema == IfcSchema.Ifc2x3 && thirteen)
            {
                var original = ReadIfc2x3DateSelect(step, csEnt.GetRef(10));
                if (original is not null || csEnt.GetRaw(10) is null) cs.Ifc2x3Update = (original, true);
            }

            string? typeRaw = csEnt.GetRaw(thirteen ? 12 : 6);
            if (!string.IsNullOrWhiteSpace(typeRaw))
            {
                string cleanType = typeRaw.Trim('.').Replace("_", "");
                if (Enum.TryParse<Model.Cost.IfcCostScheduleType>(cleanType, true, out var parsedType) && Enum.IsDefined(parsedType))
                {
                    cs.ScheduleType = parsedType == Model.Cost.IfcCostScheduleType.UserDefined && !legacy
                        ? LegacyNamedCostScheduleType(objectType) ?? parsedType : parsedType;
                }
            }

            model.CostSchedules.Add(cs);
        }

        // Connect sub-items via IFCRELNESTS, or IFCRELNESTING as earlier IfcIO exports wrote it. The breakdown is a tree:
        // an item nested a second time, or under one of its own sub-items, keeps its first place.
        var costParents = new Dictionary<int, int>();
        foreach (var relNest in step.IndexedOfType("IFCRELNESTS").Concat(step.IndexedOfType("IFCRELNESTING")))
        {
            int? parentRef = relNest.GetRef(4);
            if (parentRef.HasValue && costItemMap.TryGetValue(parentRef.Value, out var parentItem))
            {
                foreach (int childRef in relNest.GetRefList(5))
                {
                    if (!costItemMap.TryGetValue(childRef, out var childItem) || costParents.TryGetValue(childRef, out int existing) && existing == parentRef.Value)
                        continue;
                    if (costParents.ContainsKey(childRef) || HasTaskAncestor(parentRef.Value, childRef, costParents))
                    {
                        costWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                            $"{relNest.Type} #{relNest.Id}: cost item #{childRef} not nested under #{parentRef.Value}, it would {(costParents.ContainsKey(childRef) ? "have two parents" : "contain itself")}."));
                        continue;
                    }
                    costParents.Add(childRef, parentRef.Value);
                    parentItem.SubCostItems.Add(childItem);
                }
            }
        }

        foreach (var entity in ifc4CostEntities)
            ReadIfc4CostItemValues(step, entity, costItemMap[entity.Id], assignment, projectCurrency, cachedRollups, costWarnings);
        ReadIfc4CostItemProperties(step, costItemMap, assignment, projectCurrency, costWarnings, readQuantities: model.Schema == IfcSchema.Ifc4);

        // Connect control assignments via IFCRELASSIGNSTOCONTROL, and IFC2X3 schedule items via IFCRELSCHEDULESCOSTITEMS
        foreach (var relCtrl in InFileOrder(step, "IFCRELASSIGNSTOCONTROL", "IFCRELSCHEDULESCOSTITEMS"))
        {
            var ctrlRef = relCtrl.GetRef(6);
            if (!ctrlRef.HasValue) continue;

            string? ctrlGuid = step.Find(ctrlRef.Value)?.GetString(0);

            // Connect to cost schedule
            var cs = model.CostSchedules.Find(s => s.GlobalId == ctrlGuid);
            if (cs is not null)
            {
                foreach (var rId in relCtrl.GetRefList(4))
                {
                    if (costItemMap.TryGetValue(rId, out var item) && !cs.RootCostItems.Contains(item))
                    {
                        cs.RootCostItems.Add(item);
                    }
                }
                continue;
            }

            // Connect elements or applied values/quantities to cost item
            if (costItemMap.TryGetValue(ctrlRef.Value, out var costItem))
            {
                foreach (var rId in relCtrl.GetRefList(4))
                {
                    // A line priced by another item, such as a row of a schedule of rates, keeps only its own values
                    if (costItemMap.ContainsKey(rId))
                    {
                        costWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                            $"IFCCOSTITEM #{rId}: its price from cost item #{ctrlRef.Value} through {relCtrl.Type} #{relCtrl.Id} not imported, the item keeps only its own values."));
                    }
                    else if (allElementsMap.TryGetValue(rId, out var el))
                    {
                        costItem.AssignElement(el);
                    }
                    else
                    {
                        var relatedEnt = step.Find(rId);
                        if (relatedEnt is null) continue;
                        var pending = Pending(ctrlRef.Value);
                        if (IsAppliedValue(relatedEnt))
                        {
                            pending.Values.Add(relatedEnt);
                            if (relCtrl.Type == "IFCRELASSIGNSTOCONTROL" && step.Find(ctrlRef.Value)?.Arguments.Count == 6 && IsLegacyCostRate(relatedEnt))
                                pending.LegacyRates.Add(rId);
                        }
                        else pending.Quantities.Add(relatedEnt);
                    }
                }
            }
        }

        // IFC2X3 associates cost values with an item and defines its quantities as an element quantity
        foreach (var relValue in step.IndexedOfType("IFCRELASSOCIATESAPPLIEDVALUE"))
        {
            if (step.Find(relValue.GetRef(5)) is not { } value || !IsAppliedValue(value)) continue;
            foreach (int rId in relValue.GetRefList(4))
                if (costItemMap.ContainsKey(rId)) Pending(rId).Values.Add(value);
        }

        // IFC4 element quantities on a cost item were read with its values
        foreach (var relDefines in model.Schema == IfcSchema.Ifc2x3 ? step.IndexedOfType("IFCRELDEFINESBYPROPERTIES") : [])
        {
            if (step.Find(relDefines.GetRef(5)) is not { Type: "IFCELEMENTQUANTITY" } qto) continue;
            foreach (int itemId in relDefines.GetRefList(4).Where(costItemMap.ContainsKey))
                foreach (int qId in qto.GetRefList(5))
                    if (step.Find(qId) is { } quantity) Pending(itemId).Quantities.Add(quantity);
        }

        foreach (var (itemId, pending) in pendingCosts)
            ReadCostItemValues(step, assignment, costItemMap[itemId], itemId, pending.Values.DistinctBy(value => value.Id).ToList(), pending.Quantities.DistinctBy(quantity => quantity.Id).ToList(), pending.LegacyRates, projectCurrency, costWarnings, model.Schema,
                noProjectCurrency ? legacyAmounts : null);

        MarkCatalogueRates(model.CostSchedules);
        ResolveLegacyCostCurrencies(model.CostSchedules, costItemMap, legacyAmounts, costWarnings);
        // Only IFC4 items collect cached roll-ups
        ReportCachedCostRollups(step, costItemMap, cachedRollups, projectCurrency, costWarnings);
        ReportMixedCostCurrencies(model.CostSchedules, costItemMap, costWarnings);

        // 10. Parse Materials & Composite Systems (IFCMATERIAL, IFCMATERIALLAYER, IFCMATERIALLAYERSET, IFCMATERIALLAYERSETUSAGE)
        var materialMap = new Dictionary<int, IfcMaterial>();
        foreach (var matEnt in step.IndexedOfType("IFCMATERIAL"))
        {
            string name = matEnt.GetTokenString(0) ?? "Material";
            var material = materialAppearances.TryGetValue(matEnt.Id, out var appearance)
                ? new IfcMaterial { Name = name, R = appearance.R, G = appearance.G, B = appearance.B, Alpha = appearance.Alpha }
                : new IfcMaterial { Name = name };
            material.Description = matEnt.GetTokenString(1);
            material.Category = matEnt.GetTokenString(2);
            model.Materials.Add(material);
            materialMap.Add(matEnt.Id, material);
        }

        var materialLists = new Dictionary<int, IReadOnlyList<IfcMaterial>>();
        foreach (var list in step.IndexedOfType("IFCMATERIALLIST"))
        {
            var ids = list.GetTokenRefList(0, requireAll: true);
            if (ids.Count != 0 && ids.All(materialMap.ContainsKey))
                materialLists.Add(list.Id, ids.Select(id => materialMap[id]).ToArray());
        }

        static int? ReadPriority(StepEntity entity, int index) =>
            int.TryParse(entity.GetToken(index), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;
        var layerMap = new Dictionary<int, IfcMaterialLayer>();
        foreach (var layEnt in step.IndexedOfType("IFCMATERIALLAYER").Concat(step.IndexedOfType("IFCMATERIALLAYERWITHOFFSETS")))
        {
            if (!IfcGeometryScaling.TryScaleLength(layEnt.GetTokenReal(1) ?? 0, geometryScale, out double thick))
                continue;
            (string Direction, double Start, double End)? offsets = null;
            if (layEnt.Type == "IFCMATERIALLAYERWITHOFFSETS")
            {
                var direction = layEnt.GetToken(7).ToString().ToUpperInvariant();
                var list = layEnt.GetToken(8);
                if (direction is not (".AXIS1." or ".AXIS2." or ".AXIS3.") || list.Length < 2 || list[0] != '(' || list[^1] != ')')
                    continue;
                var values = StepEntity.ParseArguments(list[1..^1].ToString());
                if (values.Count != 2 || !TryOffset(values[0], out double start) || !TryOffset(values[1], out double end))
                    continue;
                if (!IfcGeometryScaling.TryScaleLength(start, geometryScale, out double scaledStart) ||
                    !IfcGeometryScaling.TryScaleLength(end, geometryScale, out double scaledEnd))
                    continue;
                offsets = (direction, scaledStart, scaledEnd);

                static bool TryOffset(string token, out double value) =>
                    double.TryParse(StepWriter.TrimSeparators(token), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
            }
            int? matId = StepEntity.ParseRef(layEnt.GetToken(0));
            var material = matId.HasValue ? materialMap.GetValueOrDefault(matId.Value) : null;
            if (material is null && !layEnt.GetToken(0).SequenceEqual("$")) continue;
            var ventilation = layEnt.GetToken(2);
            bool isVent = ventilation.Equals(".T.", StringComparison.OrdinalIgnoreCase);
            string? lName = layEnt.GetTokenString(3);
            string? lDesc = layEnt.GetTokenString(4);
            layerMap[layEnt.Id] = new IfcMaterialLayer(material ?? new IfcMaterial { Name = IfcMaterialLayer.PlaceholderName }, thick, isVent, lName)
            {
                Description = lDesc,
                Category = layEnt.GetTokenString(5),
                Priority = ReadPriority(layEnt, 6),
                HasMaterialPlaceholder = material is null,
                EdgeOffsets = offsets,
                RetainedVentilationToken = ventilation.Equals(".U.", StringComparison.OrdinalIgnoreCase) ? ".U." :
                    ventilation is "$" or "" ? "$" : null,
            };
        }

        var layerSetMap = new Dictionary<int, IfcMaterialLayerSet>();
        var omittedLayerSets = new Dictionary<int, int>();
        foreach (var lsEnt in step.IndexedOfType("IFCMATERIALLAYERSET"))
        {
            var layIds = lsEnt.GetTokenRefList(0, requireAll: true);
            string? lsName = lsEnt.GetTokenString(1);
            string? lsDesc = lsEnt.GetTokenString(2);
            var ls = new IfcMaterialLayerSet { Description = lsDesc };
            if (lsName is not null) ls.LayerSetName = lsName;
            foreach (int id in layIds)
            {
                if (layerMap.TryGetValue(id, out var layer)) ls.Layers.Add(layer);
                else
                {
                    (ls.UnsupportedMemberIds ??= []).Add(id);
                    if (step.Find(id) is { Type: "IFCMATERIALLAYER" or "IFCMATERIALLAYERWITHOFFSETS" } omitted &&
                        StepEntity.ParseRef(omitted.GetToken(0)) is int materialId && materialMap.TryGetValue(materialId, out var material))
                        (ls.UnsupportedMemberMaterials ??= []).Add(material);
                }
            }
            if (layIds.Count == 0) ls.UnsupportedMemberIds = [lsEnt.Id];
            if (ls.UnsupportedMemberIds is not null) omittedLayerSets[lsEnt.Id] = lsEnt.Id;
            layerSetMap[lsEnt.Id] = ls;
            model.MaterialLayerSets.Add(ls);
        }

        var layerSetUsageMap = new Dictionary<int, IfcMaterialLayerSetUsage>();
        foreach (var usageEnt in step.IndexedOfType("IFCMATERIALLAYERSETUSAGE"))
        {
            int? lsId = StepEntity.ParseRef(usageEnt.GetToken(0));
            if (lsId.HasValue && layerSetMap.TryGetValue(lsId.Value, out var ls))
            {
                string dir = usageEnt.GetToken(1).ToString();
                if (dir is "$" or "*" or "") dir = ".AXIS2.";
                string sense = usageEnt.GetToken(2).ToString();
                if (sense is "$" or "*" or "") sense = ".POSITIVE.";
                if (usageEnt.GetTokenReal(3) is not double storedOffset)
                {
                    omittedLayerSets.Add(usageEnt.Id, lsId.Value);
                    continue;
                }
                if (!IfcGeometryScaling.TryScaleLength(storedOffset, geometryScale, out double offset))
                {
                    layerSetUsageMap[usageEnt.Id] = new IfcMaterialLayerSetUsage(ls)
                    {
                        IsBareSet = true,
                        LengthNormalizationWarning = $"The alignment of material layer usage #{usageEnt.Id} was not retained because its offset cannot be represented in the normalized length unit.",
                    };
                    continue;
                }
                var usage = new IfcMaterialLayerSetUsage(ls, offset, dir, sense);
                if (usageEnt.GetTokenReal(4) is double extent)
                {
                    if (IfcGeometryScaling.TryScaleLength(extent, geometryScale, out double scaledExtent))
                        usage.ReferenceExtent = scaledExtent;
                    else
                        usage.LengthNormalizationWarning = $"The reference extent of material layer usage #{usageEnt.Id} is omitted because it cannot be represented in the normalized length unit.";
                }
                if (ls.UnsupportedMemberIds is not null) omittedLayerSets[usageEnt.Id] = lsId.Value;
                layerSetUsageMap[usageEnt.Id] = usage;
            }
            else
                omittedLayerSets.Add(usageEnt.Id, lsId ?? usageEnt.Id);
        }

        // 11. Parse Material Profile Sets (IFCMATERIALPROFILE, IFCMATERIALPROFILESET, IFCMATERIALPROFILESETUSAGE)
        var materialProfileMap = new Dictionary<int, IfcMaterialProfile>();
        var unsupportedProfileMaterials = new Dictionary<int, (IfcMaterial? Material, string? Name, string? Category)>();
        foreach (var mpEnt in step.IndexedOfType("IFCMATERIALPROFILE").Concat(step.IndexedOfType("IFCMATERIALPROFILEWITHOFFSETS")))
        {
            string? mpName = mpEnt.GetTokenString(0);
            string? category = mpEnt.GetTokenString(5);
            int? matId = StepEntity.ParseRef(mpEnt.GetToken(2));
            int? profId = StepEntity.ParseRef(mpEnt.GetToken(3));
            IfcMaterial? mat = (matId.HasValue && materialMap.TryGetValue(matId.Value, out var m)) ? m : null;
            var prof = ReadMaterialProfile(geometry, profId, geometryScale, out var reference, out bool isCurve);
            if (mpEnt.Type == "IFCMATERIALPROFILEWITHOFFSETS")
                prof = null; // The offsets cannot be kept, so the set must not be written as ordinary profiles.
            if (!mpEnt.GetToken(2).SequenceEqual("$") && mat is null) prof = null;
            if (prof is not null && CanWriteMaterialProfile(prof))
            {
                int? priority = ReadPriority(mpEnt, 4);
                if (priority is < 0 or > 100) priority = null;
                materialProfileMap[mpEnt.Id] = new IfcMaterialProfile(prof, mat, mpName)
                {
                    Category = category,
                    ProfileXAxis = reference,
                    IsCurveProfile = isCurve,
                    Description = mpEnt.GetTokenString(1),
                    Priority = priority,
                    OmittedPrioritySourceId = priority is null && !mpEnt.GetToken(4).SequenceEqual("$") ? mpEnt.Id : null,
                };
            }
            else
                unsupportedProfileMaterials[mpEnt.Id] = (mat, mpName, category);
        }

        var profileSetMap = new Dictionary<int, IfcMaterialProfileSet>();
        var omittedProfileSets = new Dictionary<int, int>();
        foreach (var psEnt in step.IndexedOfType("IFCMATERIALPROFILESET"))
        {
            string psName = psEnt.GetTokenString(0) ?? "Material Profile Set";
            string? psDesc = psEnt.GetTokenString(1);
            var mpIds = psEnt.GetTokenRefList(2, requireAll: true);
            var ps = new IfcMaterialProfileSet(psName)
            {
                Description = psDesc,
                UnsupportedMemberId = mpIds.Count == 0 ? psEnt.Id : null,
            };
            foreach (int id in mpIds)
            {
                if (materialProfileMap.TryGetValue(id, out var profile)) ps.MaterialProfiles.Add(profile);
                else
                {
                    ps.UnsupportedMemberId ??= id;
                    if (unsupportedProfileMaterials.TryGetValue(id, out var material)) ps.UnsupportedMemberMaterials.Add(material);
                }
            }
            ps.CompositeProfile = ReadMaterialCompositeProfile(geometry, psEnt, ps.MaterialProfiles);
            ps.OmittedCompositeProfile = ps.CompositeProfile is null && !psEnt.GetToken(3).SequenceEqual("$");
            if (ps.UnsupportedMemberId is not null) omittedProfileSets[psEnt.Id] = psEnt.Id;
            profileSetMap[psEnt.Id] = ps;
            model.MaterialProfileSets.Add(ps);
        }

        var profileSetUsageMap = new Dictionary<int, IfcMaterialProfileSetUsage>();
        foreach (var usageEnt in step.IndexedOfType("IFCMATERIALPROFILESETUSAGE"))
        {
            int? psId = StepEntity.ParseRef(usageEnt.GetToken(0));
            if (psId.HasValue && profileSetMap.TryGetValue(psId.Value, out var ps))
            {
                bool hasCardinalPoint = int.TryParse(usageEnt.GetToken(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value);
                var usage = new IfcMaterialProfileSetUsage(ps, hasCardinalPoint ? value : 5)
                {
                    CardinalPointOmitted = !hasCardinalPoint,
                };
                if (usageEnt.GetTokenReal(2) is double extent)
                {
                    if (extent > 0 && IfcGeometryScaling.TryScaleLength(extent, geometryScale, out double scaledExtent))
                        usage.ReferenceExtent = scaledExtent;
                    else if (extent <= 0)
                        usage.LengthNormalizationWarning = $"The reference extent of material profile usage #{usageEnt.Id} is omitted because it is not a positive number.";
                    else
                        usage.LengthNormalizationWarning = $"The reference extent of material profile usage #{usageEnt.Id} is omitted because it cannot be represented in the normalized length unit.";
                }
                if (ps.UnsupportedMemberId is not null) omittedProfileSets[usageEnt.Id] = psId.Value;
                profileSetUsageMap[usageEnt.Id] = usage;
            }
            else
                omittedProfileSets.Add(usageEnt.Id, psId ?? usageEnt.Id);
        }

        string MaterialOmission(int associationId, int materialId) =>
            omittedLayerSets.TryGetValue(materialId, out int layerSetId)
                ? $"material association #{associationId} with unsupported or incomplete layer set or usage (set #{layerSetId})"
                : omittedProfileSets.TryGetValue(materialId, out int profileSetId)
                    ? $"material association #{associationId} with unsupported or incomplete profile set or usage (set #{profileSetId})"
                    : $"material association #{associationId} with unsupported {step.Find(materialId)?.Type ?? "material definition"} #{materialId}";

        // 12. Parse Material Associations (IFCRELASSOCIATESMATERIAL)
        // Several materials of one element: IFC4 constituent sets, and the material lists of both schemas
        var constituentSetMap = new Dictionary<int, IfcMaterialConstituentSet>();
        foreach (var setEnt in step.IndexedOfType("IFCMATERIALCONSTITUENTSET"))
        {
            var set = new IfcMaterialConstituentSet { Name = setEnt.GetTokenString(0), Description = setEnt.GetTokenString(1) };
            foreach (int constituentId in setEnt.GetTokenRefList(2))
            {
                if (step.Find(constituentId) is { } constituent &&
                    constituent.Type.Equals("IFCMATERIALCONSTITUENT", StringComparison.OrdinalIgnoreCase) &&
                    StepEntity.ParseRef(constituent.GetToken(2)) is int materialId && materialMap.TryGetValue(materialId, out var material))
                {
                    double? fraction = constituent.GetTokenReal(3);
                    bool invalidFraction = fraction is double value && (!double.IsFinite(value) || value < 0 || value > 1);
                    var member = new IfcMaterialConstituent
                    {
                        Name = constituent.GetTokenString(0),
                        Description = constituent.GetTokenString(1),
                        Material = material,
                        Fraction = invalidFraction ? null : fraction,
                        Category = constituent.GetTokenString(4),
                    };
                    if (invalidFraction) member.InvalidFractionOmitted = true;
                    set.Constituents.Add(member);
                }
            }
            constituentSetMap[setEnt.Id] = set;
        }
        foreach (var listEnt in step.IndexedOfType("IFCMATERIALLIST"))
        {
            var set = new IfcMaterialConstituentSet();
            foreach (int materialId in listEnt.GetTokenRefList(0))
                if (materialMap.TryGetValue(materialId, out var material))
                    set.Constituents.Add(new IfcMaterialConstituent { Material = material });
            constituentSetMap[listEnt.Id] = set;
        }
        foreach (var taper in step.IndexedOfType("IFCMATERIALPROFILESETUSAGETAPERING"))
        {
            int? startId = StepEntity.ParseRef(taper.GetToken(0));
            int? endId = StepEntity.ParseRef(taper.GetToken(3));
            var inventory = new IfcMaterialConstituentSet { FromTaperedProfileUsage = true };
            if (startId is int start && profileSetMap.TryGetValue(start, out var startSet))
            {
                inventory.Name = startSet.Name;
                inventory.Description = startSet.Description;
                AddInventory(startSet);
            }
            if (endId is int end && endId != startId && profileSetMap.TryGetValue(end, out var endSet)) AddInventory(endSet);

            void AddInventory(IfcMaterialProfileSet profiles)
            {
                inventory.Constituents.AddRange(ReadProfileInventory(profiles));
                inventory.ProfileLabelsWithoutMaterial.AddRange(ProfileMembers(profiles)
                    .Where(member => member.Material is null).Select(member => (member.Name, member.Category)));
            }
            constituentSetMap[taper.Id] = inventory;
        }

        var typeRelations = step.IndexedOfType("IFCRELDEFINESBYTYPE");
        bool inheritsMaterials = typeRelations.Any();
        var occurrenceMaterialIds = new HashSet<int>();
        var typeMaterialIds = new Dictionary<int, int>();
        bool ApplyMaterialAssociation(IfcElement elem, int elementId, int materialId)
        {
            if (layerSetUsageMap.TryGetValue(materialId, out var lu))
            {
                elem.MaterialLayerSet = lu;
                if (lu.ForLayerSet.Layers.Count > 0 && !lu.IsBareSet && !KeepsLayerPlanes(geometry, step.Find(elementId), elem.Mesh, lu))
                    elem.LayerUsageWithLostPlanes = lu;
            }
            else if (layerSetMap.TryGetValue(materialId, out var lset))
            {
                elem.MaterialLayerSet = new IfcMaterialLayerSetUsage(lset) { IsBareSet = true };
            }
            else if (profileSetUsageMap.TryGetValue(materialId, out var pu))
            {
                elem.MaterialProfileSet = pu;
            }
            else if (profileSetMap.TryGetValue(materialId, out var pset))
            {
                elem.MaterialProfileSet = new IfcMaterialProfileSetUsage(pset) { IsBareSet = true };
            }
            else if (materialMap.TryGetValue(materialId, out var directMat))
            {
                elem.Material = directMat;
            }
            else if (constituentSetMap.TryGetValue(materialId, out var constituents))
            {
                elem.MaterialConstituentSet = constituents;
                if (step.Find(materialId)?.Type == "IFCMATERIALLIST" && (schema == IfcSchema.Ifc4 || elem.TypeProduct is not null))
                    elem.ImportedMaterialList = constituents;
            }
            else return false;
            return true;
        }
        foreach (var relMat in step.IndexedOfType("IFCRELASSOCIATESMATERIAL"))
        {
            var elemIds = relMat.GetTokenRefList(4);
            int? matRelId = StepEntity.ParseRef(relMat.GetToken(5));
            if (!matRelId.HasValue) continue;

            foreach (int eId in elemIds)
            {
                if (typeMap.TryGetValue(eId, out var materialType))
                {
                    // A type takes a set; a usage associated with a type gives the set it uses
                    if (layerSetUsageMap.TryGetValue(matRelId.Value, out var typeUsage) && typeUsage.ForLayerSet.Layers.Count > 0)
                        materialType.MaterialLayerSet = typeUsage.ForLayerSet;
                    else if (layerSetMap.TryGetValue(matRelId.Value, out var typeLayers) && typeLayers.Layers.Count > 0)
                        materialType.MaterialLayerSet = typeLayers;
                    else if (profileSetUsageMap.TryGetValue(matRelId.Value, out var typeProfileUsage))
                        materialType.MaterialProfileSet = typeProfileUsage.ForProfileSet;
                    else if (profileSetMap.TryGetValue(matRelId.Value, out var typeProfiles) &&
                        (typeProfiles.MaterialProfiles.Count > 0 || typeProfiles.UnsupportedMemberMaterials.Any(member => member.Material is not null)))
                        materialType.MaterialProfileSet = typeProfiles;
                    else if (materialLists.TryGetValue(matRelId.Value, out var typeMaterials))
                    {
                        materialType.RetainedMaterialList = typeMaterials;
                        materialType.ImportedMaterialList = constituentSetMap.GetValueOrDefault(matRelId.Value);
                    }
                    else if (materialMap.TryGetValue(matRelId.Value, out var typeMaterial))
                        materialType.Material = typeMaterial;
                    else if (constituentSetMap.TryGetValue(matRelId.Value, out var set) && step.Find(matRelId.Value)?.Type == "IFCMATERIALCONSTITUENTSET")
                        materialType.MaterialConstituentSet = set;
                    else
                        (materialType.OmittedDefinitionData ??= []).Add("type " + MaterialOmission(relMat.Id, matRelId.Value));
                    if (inheritsMaterials && (materialType.MaterialLayerSet is not null || materialType.MaterialProfileSet is not null ||
                        materialType.Material is not null || materialType.RetainedMaterialList is not null || materialType.MaterialConstituentSet is not null))
                        typeMaterialIds[eId] = matRelId.Value;
                }
                else if (allElementsMap.TryGetValue(eId, out var elem))
                {
                    // An explicit occurrence assignment blocks inheritance, even if its SELECT arm is unsupported.
                    if (inheritsMaterials) occurrenceMaterialIds.Add(eId);
                    if (!ApplyMaterialAssociation(elem, eId, matRelId.Value))
                        (elem.OmittedMaterialWarnings ??= []).Add($"Element '{elem.Name}': omitted {MaterialOmission(relMat.Id, matRelId.Value)}.");
                }
                else if (inheritsMaterials)
                    typeMaterialIds[eId] = matRelId.Value;
            }
        }

        // Expose the inherited material on the occurrence for inspection, without turning it into a direct assignment.
        if (typeMaterialIds.Count > 0)
        {
            foreach (var relation in typeRelations)
            {
                if (StepEntity.ParseRef(relation.GetToken(5)) is not int typeId || !typeMaterialIds.TryGetValue(typeId, out int materialId))
                    continue;

                var inheritedLayers = typeMap.GetValueOrDefault(typeId)?.MaterialLayerSet;
                foreach (int id in relation.GetTokenRefList(4))
                    if (!occurrenceMaterialIds.Contains(id) && allElementsMap.TryGetValue(id, out var element))
                    {
                        if (inheritedLayers is not null)
                            element.MaterialLayerSet = new(inheritedLayers) { IsBareSet = true };
                        else if (!ApplyMaterialAssociation(element, id, materialId)) continue;
                        element.MarkInheritedMaterial();
                    }
            }
        }

        if (constituentSetMap.Count > 0)
            ReportConstituentShapeAspectLoss(geometry, model.Schema, allElementsMap);

        // 13. Parse MEP Distribution Ports & Network Connectivity
        var portMap = new Dictionary<int, IfcDistributionPort>();
        var portPlacementWarnings = new Dictionary<int, string>();
        var scopedPortPlacementWarnings = new HashSet<int>();
        HashSet<IfcElement>? portHosts = null;
        void RecordPortPlacementWarning(int portId, IfcElement? host)
        {
            if (host is null || !portPlacementWarnings.TryGetValue(portId, out string? warning)) return;
            if (!(portHosts ??= model.ReachableOccurrences.ToHashSet()).Contains(host)) return;
            host.AddUnimportedPortWarning(warning);
            scopedPortPlacementWarnings.Add(portId);
        }
        foreach (var portEnt in step.IndexedOfType("IFCDISTRIBUTIONPORT"))
        {
            string? PortString(int index)
            {
                var token = portEnt.GetToken(index);
                return token.IsEmpty ? null : StepEntity.DecodeString(token, portEnt.Revision);
            }

            string portGuid = PortString(0) ?? IfcGuid.NewGuid();
            string portName = PortString(2) ?? "Port";
            string? desc = PortString(3);
            // Earlier IfcIO IFC4 output used the eight-field IFC2x3 layout with a system label in ObjectType.
            bool hasNativeTypes = model.Schema == IfcSchema.Ifc4x3 ||
                (model.Schema == IfcSchema.Ifc4 && portEnt.Arguments.Count != 8);
            string? objectType = PortString(4);
            string? sysType = hasNativeTypes ? IfcDistributionSchema.EnumName(portEnt.GetToken(9)) : objectType;
            string? predefinedType = hasNativeTypes ? IfcDistributionSchema.EnumName(portEnt.GetToken(8)) : null;
            var placementToken = portEnt.GetToken(5);
            bool hasPlacement = placementToken is not ([] or ['$']);
            var resolvedPlacement = !hasPlacement ? IfcTransform.Identity
                : StepEntity.ParseRef(placementToken) is int placementId
                    ? ResolveObjectPlacement(geometry, placementId, requireComplete: true) : null;
            if (resolvedPlacement is not { } portPlacement)
            {
                model.UnsupportedPlacementCount++;
                string warning = $"IFC port '{portName}' (#{portEnt.Id}) and its connections are omitted because its placement chain is unsupported.";
                portPlacementWarnings.Add(portEnt.Id, warning);
                geometry.GeometryWarnings.Add(warning);
                continue;
            }
            var pos = portPlacement.Origin;
            var dir = NormalizeDirection(portPlacement.Z) ?? IfcVector3.UnitZ;

            string? rawFlow = portEnt.GetRaw(7);
            var flow = IfcFlowDirection.NotDefined;
            if (rawFlow?.Contains(".SOURCEANDSINK.", StringComparison.OrdinalIgnoreCase) == true)
                flow = IfcFlowDirection.SourceAndSink;
            else if (rawFlow?.Contains(".SOURCE.", StringComparison.OrdinalIgnoreCase) == true)
                flow = IfcFlowDirection.Source;
            else if (rawFlow?.Contains(".SINK.", StringComparison.OrdinalIgnoreCase) == true)
                flow = IfcFlowDirection.Sink;

            var port = new IfcDistributionPort(portName, flow, pos, dir, sysType)
            {
                Id = portEnt.Id,
                GlobalId = portGuid,
                Description = desc,
                ObjectType = hasNativeTypes ? objectType : null,
                PredefinedType = predefinedType,
                HasPlacement = hasPlacement,
                // Resolved axes carry the model's length scale.
                ReferenceDirection = hasPlacement ? NormalizeDirection(portPlacement.X) : null,
            };
            portMap[portEnt.Id] = port;
        }

        foreach (var relPortElem in step.IndexedOfType("IFCRELCONNECTSPORTTOELEMENT"))
        {
            int? portId = StepEntity.ParseRef(relPortElem.GetToken(4));
            int? elemId = StepEntity.ParseRef(relPortElem.GetToken(5));
            if (portId.HasValue && elemId.HasValue &&
                allElementsMap.TryGetValue(elemId.Value, out var hostElem))
            {
                RecordPortPlacementWarning(portId.Value, hostElem);
                if (!portMap.TryGetValue(portId.Value, out var port)) continue;
                port.HostElement = hostElem;
                // In IFC2x3 this relation is ordinary containment, not evidence of dynamic attachment.
                if (model.Schema != IfcSchema.Ifc2x3) port.Attachment = IfcPortAttachment.Connected;
                if (!hostElem.Ports.Contains(port))
                {
                    hostElem.Ports.Add(port);
                }
            }
        }

        // IFC4 nests ports in their element instead; a port that is already on an element stays there
        foreach (var nesting in step.IndexedOfType("IFCRELNESTS"))
        {
            if (StepEntity.ParseRef(nesting.GetToken(4)) is not int hostId || !allElementsMap.TryGetValue(hostId, out var hostElem))
                continue;
            IfcDistributionPort.Nest? nest = null;
            bool hasNonPortMembers = false;
            foreach (int memberId in nesting.GetTokenRefList(5))
            {
                RecordPortPlacementWarning(memberId, hostElem);
                if (!portMap.TryGetValue(memberId, out var port))
                {
                    if (model.Schema == IfcSchema.Ifc4 && !hasNonPortMembers && step.Find(memberId) is { } member)
                        hasNonPortMembers = !member.Type.Equals("IFCDISTRIBUTIONPORT", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (port.HostElement is not null) continue;
                port.HostElement = hostElem;
                port.Attachment = IfcPortAttachment.Nested;
                port.ImportedNest = nest ??= new(nesting.GetTokenString(0), nesting.GetTokenString(2), nesting.GetTokenString(3),
                    nesting.GetTokenRef(1).HasValue);
                hostElem.Ports.Add(port);
            }
            if (nest is not null && hasNonPortMembers)
                hostElem.AddUnimportedPortWarning($"IFC port nest on '{hostElem.Name}' (source IfcRelNests #{nesting.Id}) is only partly preserved: non-port members are not written in the nest.");
        }
        if (model.Schema == IfcSchema.Ifc4) RecordUnimportedPortNests(step, model, allElementsMap, portMap);

        foreach (var relPorts in step.IndexedOfType("IFCRELCONNECTSPORTS"))
        {
            int? portId1 = StepEntity.ParseRef(relPorts.GetToken(4));
            int? portId2 = StepEntity.ParseRef(relPorts.GetToken(5));
            if (!portId1.HasValue || !portId2.HasValue) continue;
            var portA = portMap.GetValueOrDefault(portId1.Value);
            var portB = portMap.GetValueOrDefault(portId2.Value);
            if (portA is not null && portB is not null)
            {
                int? realizingId = StepEntity.ParseRef(relPorts.GetToken(6));
                var realizingElement = realizingId is int elementId ? allElementsMap.GetValueOrDefault(elementId) : null;
                portA.AddConnection(portB, imported: true, realizingElement, realizingId);
            }
            else
            {
                // The omitted connection also affects the other endpoint's host if it survives extraction.
                RecordPortPlacementWarning(portId1.Value, portB?.HostElement);
                RecordPortPlacementWarning(portId2.Value, portA?.HostElement);
            }
        }
        if (portPlacementWarnings.Count > scopedPortPlacementWarnings.Count)
            model.UnimportedPortWarnings = model.UnimportedPortWarnings.Concat(portPlacementWarnings
                .Where(entry => !scopedPortPlacementWarnings.Contains(entry.Key)).Select(entry => entry.Value)).ToArray();

        model._reservedElementIds.UnionWith(allElementsMap.Keys);
        model.BooleanImportWarnings = geometry.BooleanWarnings.Order(StringComparer.Ordinal).ToArray();
        model.CostImportWarnings = costWarnings.ToArray();
        model.GeometryImportWarnings = geometry.GeometryWarnings.Order(StringComparer.Ordinal).ToArray();
        string? sourceName = modelName ?? step.FileName;
        model.SkippedRepresentationItems = Array.AsReadOnly(geometry.SkippedItems
            .Select(item => item with { SourceName = sourceName }).ToArray());
        model.RepresentationImportSummary = new IfcRepresentationImportSummary(
            geometry.ElementsWithGeometry, geometry.ElementsWithSkippedItems, geometry.ImportedItems,
            geometry.SkippedItemCounts.Values.Sum(), geometry.MissingRepresentations,
            new SortedDictionary<string, int>(geometry.SkippedItemCounts, StringComparer.Ordinal));
        if (geometry.RepresentationWarnings.Count > 0)
            model.RepresentationImportWarnings = Array.AsReadOnly(geometry.RepresentationWarnings
                .OrderBy(item => item.RepresentationId).ThenBy(item => item.ItemId)
                .Select(item => item with { SourceName = sourceName }).ToArray());
        return model;
    }

    private static IfcSchema ReadSchema(StepFile step)
    {
        if (step.SchemaIdentifiers.Count > 1)
            throw new NotSupportedException($"Multiple IFC schema identifiers are not supported: {string.Join(", ", step.SchemaIdentifiers)}.");
        if (string.IsNullOrWhiteSpace(step.Schema))
            throw new InvalidDataException("The STEP file does not declare an IFC schema in FILE_SCHEMA.");
        string? name = SchemaName(step.Schema);
        if (string.Equals(name, "IFC2X3", StringComparison.OrdinalIgnoreCase)) return IfcSchema.Ifc2x3;
        if (string.Equals(name, "IFC4", StringComparison.OrdinalIgnoreCase)) return IfcSchema.Ifc4;
        if (IsIfc4x3Identifier(step.Schema)) return IfcSchema.Ifc4x3;
        throw new NotSupportedException($"IFC schema '{step.Schema}' is not supported.");
    }

    // IfcLabel is STRING(255): one STEP string literal, so a reference, a number or two strings are not a label
    // The decoded text of a raw attribute that is one STEP string literal, with only token separators (spaces and the
    // print control directives \N\ and \F\) around it, every directive inside complete and every character it
    // encodes a Unicode scalar value, and at most 255 characters as IfcLabel allows; otherwise null
    private static string? DecodeStepLabel(string? raw, Iso8859Revision revision)
    {
        if (raw is null) return null;
        int start = SkipStepSeparators(raw, 0);
        if (start >= raw.Length || raw[start] != '\'') return null;
        int i = start + 1;
        char page = 'A';
        while (true)
        {
            if (i >= raw.Length) return null;
            char c = raw[i];
            if (c == '\'')
            {
                // A doubled apostrophe stands for one; a single one closes the literal
                if (i + 1 < raw.Length && raw[i + 1] == '\'') { i += 2; continue; }
                break;
            }
            if (c == '\\')
            {
                // Every backslash starts a complete directive, so a malformed one is not a label
                int length = StepDirectiveLength(raw, i);
                if (length == 0) return null;
                if (raw[i + 1] == 'P') page = raw[i + 2];
                // \S\c stands for byte c + 128 of the part the last \Pc\ selected, part 1 until then
                else if (raw[i + 1] == 'S' && StepWriter.Iso8859Character(page, (byte)(raw[i + 3] + 128), revision) is null) return null;
                i += length;
                continue;
            }
            i++;
        }
        if (SkipStepSeparators(raw, i + 1) != raw.Length) return null;
        string label = StepEntity.DecodeString(raw.AsSpan(start, i + 1 - start), revision)!;
        return label.EnumerateRunes().Count() <= 255 ? label : null;
    }

    // The raw attribute without the token separators around it, or null when it is omitted
    private static string? TrimStepSeparators(string? raw)
    {
        if (raw is null) return null;
        int start = SkipStepSeparators(raw, 0), end = raw.Length;
        while (end > start)
        {
            if (raw[end - 1] is ' ' or '\t' or '\r' or '\n') end--;
            else if (end - start >= 3 && (string.CompareOrdinal(raw, end - 3, @"\N\", 0, 3) == 0 || string.CompareOrdinal(raw, end - 3, @"\F\", 0, 3) == 0)) end -= 3;
            else break;
        }
        return raw[start..end];
    }

    private static int SkipStepSeparators(string raw, int index)
    {
        while (index < raw.Length)
        {
            if (raw[index] is ' ' or '\t' or '\r' or '\n') index++;
            else if (string.CompareOrdinal(raw, index, @"\N\", 0, 3) == 0 || string.CompareOrdinal(raw, index, @"\F\", 0, 3) == 0) index += 3;
            else break;
        }
        return index;
    }

    // The length of a STEP string directive that starts at a backslash, or 0 when it is not complete or encodes no
    // Unicode scalar value: \\, \S\c, \Pc\, \X\hh, \X2\ with whole groups of four hexadecimal digits forming
    // well-paired UTF-16, \X4\ with whole groups of eight up to U+10FFFF outside the surrogates, each ended by \X0\,
    // and \N\ or \F\
    private static int StepDirectiveLength(string raw, int start)
    {
        bool At(int index, string text) => string.CompareOrdinal(raw, start + index, text, 0, text.Length) == 0;
        long? Hex(int index, int count)
        {
            if (start + index + count > raw.Length) return null;
            long value = 0;
            for (int k = 0; k < count; k++)
            {
                char digit = raw[start + index + k];
                if (!char.IsAsciiHexDigit(digit)) return null;
                value = value * 16 + (char.IsAsciiDigit(digit) ? digit - '0' : (digit | 0x20) - 'a' + 10);
            }
            return value;
        }
        if (At(1, "\\")) return 2;
        if (At(1, "N\\") || At(1, "F\\")) return 3;
        if (At(1, "S\\") && start + 3 < raw.Length && raw[start + 3] is >= ' ' and <= '~') return 4;
        if (At(1, "P") && start + 3 < raw.Length && raw[start + 2] is >= 'A' and <= 'I' && raw[start + 3] == '\\') return 4;
        if (At(1, "X\\") && Hex(3, 2) is not null) return 5;
        if ((At(1, "X2\\") || At(1, "X4\\")) &&
            StepWriter.ReadExtended(raw.AsSpan(start), requireValidScalars: true, output: null, out int length))
            return length;
        return 0;
    }

    private static bool IsIfc4x3Identifier(string? identifier) =>
        identifier is not null && SchemaName(identifier)?.ToUpperInvariant() is "IFC4X3" or "IFC4X3_ADD1" or "IFC4X3_ADD2";

    private static string? SchemaName(string identifier)
    {
        // Part 21 allows a numeric object identifier after the exact EXPRESS schema name.
        int brace = identifier.IndexOf('{');
        if (brace < 0) return identifier;
        if (brace == 0 || !identifier.EndsWith('}')) return null;
        string[] arcs = identifier[(brace + 1)..^1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (arcs.Length < 2 || arcs[0] is not ("0" or "1" or "2") || arcs.Any(arc => !arc.All(char.IsAsciiDigit)))
            return null;
        if (arcs[0] != "2" && (!int.TryParse(arcs[1], NumberStyles.None, CultureInfo.InvariantCulture, out int second) || second > 39))
            return null;
        return identifier[..brace].TrimEnd(' ');
    }

    private static void WriteBodyStyle(StepWriter w, int item, int styleId, IfcMaterial appearance) =>
        w.Add("IFCSTYLEDITEM", $"{StepWriter.Ref(item)},({StepWriter.Ref(styleId)}),{StepWriter.Str(appearance.Name)}");

    private int WriteElementShape(StepWriter w, IfcElement element, int bodySubContextId, Dictionary<SurfaceStyleKey, int> styleCache,
        bool useTessellation, Dictionary<IfcProfileDef, int> sharedSweepProfiles, int? sharedProfile, List<int>? deferredStyleItems)
    {
        if (element.BooleanMeshFallback is IfcBooleanMeshFallback.Complete or IfcBooleanMeshFallback.Incomplete && element.BooleanResult is null)
            throw new InvalidDataException($"Element '{element.Name}' has a Boolean body that cannot be written without losing operands.");

        var appearance = deferredStyleItems is null ? element.GetEffectiveMaterial() : null;
        int? styleId = appearance is null ? null : GetOrCreateSurfaceStyle(w, appearance, styleCache);
        void StyleItem(int item)
        {
            if (styleId is int style) WriteBodyStyle(w, item, style, appearance!);
            else deferredStyleItems?.Add(item);
        }

        if (element.Solid is { } solid)
        {
            int solidGeomId = WriteExtrudedAreaSolid(w, solid, sharedProfile ?? SharedProfileId(solid.Profile));
            StyleItem(solidGeomId);
            int shapeRepId = w.Add("IFCSHAPEREPRESENTATION",
                $"{StepWriter.Ref(bodySubContextId)},'Body','SweptSolid',({StepWriter.Ref(solidGeomId)})");
            return w.Add("IFCPRODUCTDEFINITIONSHAPE",
                $"$,$,({StepWriter.Ref(shapeRepId)})");
        }

        if (element.RevolvedSolid is { } revolution && CanWriteRevolution(revolution))
        {
            int solidGeomId = WriteRevolvedAreaSolid(w, revolution);
            StyleItem(solidGeomId);
            int shapeRepId = w.Add("IFCSHAPEREPRESENTATION",
                $"{StepWriter.Ref(bodySubContextId)},'Body','SweptSolid',({StepWriter.Ref(solidGeomId)})");
            return w.Add("IFCPRODUCTDEFINITIONSHAPE",
                $"$,$,({StepWriter.Ref(shapeRepId)})");
        }

        if (element.BooleanResult is not null)
        {
            int solidGeomId = WriteBooleanResult(w, element.BooleanResult, useTessellation, SharedProfileId);
            StyleItem(solidGeomId);
            string repType = CanWriteClipping(element.BooleanResult) ? "Clipping" : "CSG";
            int shapeRepId = w.Add("IFCSHAPEREPRESENTATION",
                $"{StepWriter.Ref(bodySubContextId)},'Body',{StepWriter.Str(repType)},({StepWriter.Ref(solidGeomId)})");
            return w.Add("IFCPRODUCTDEFINITIONSHAPE",
                $"$,$,({StepWriter.Ref(shapeRepId)})");
        }

        var mesh = element.Mesh ?? element.RevolvedSolid?.ToMesh();
        if (mesh is not null && mesh.Vertices.Count >= 3 && mesh.Indices.Count >= 3)
        {
            var (repType, geomIds) = WriteBodyMesh(w, mesh, useTessellation && element.IfcType != "IFCVIRTUALELEMENT");

            if (styleId.HasValue || deferredStyleItems is not null)
                foreach (int geomId in geomIds) StyleItem(geomId);

            int shapeRepId = w.Add("IFCSHAPEREPRESENTATION",
                $"{StepWriter.Ref(bodySubContextId)},'Body',{StepWriter.Str(repType)},{StepWriter.List(geomIds.Select(StepWriter.Ref))}");
            return w.Add("IFCPRODUCTDEFINITIONSHAPE",
                $"$,$,({StepWriter.Ref(shapeRepId)})");
        }

        return 0;

        int? SharedProfileId(IfcProfileDef profile)
        {
            if (Schema != IfcSchema.Ifc4 || element.ActiveMaterialProfileSet?.ForProfileSet.MaterialProfiles.Any(
                member => !member.IsCurveProfile && member.ProfileXAxis is null && ProfileDefinitionComparer.Instance.Equals(member.Profile, profile)) != true)
                return null;
            if (!sharedSweepProfiles.TryGetValue(profile, out int id))
            {
                id = WriteProfileDef(w, profile, preservePrecision: true);
                sharedSweepProfiles.Add(profile, id);
            }
            return id;
        }
    }

    private static IEnumerable<IfcMaterialConstituent> ReadProfileInventory(IfcMaterialProfileSet profiles)
    {
        foreach (var (material, name, category) in ProfileMembers(profiles))
        {
            if (material is not null)
                yield return new IfcMaterialConstituent { Name = name, Material = material, Category = category };
        }
    }

    private static IEnumerable<(IfcMaterial? Material, string? Name, string? Category)> ProfileMembers(IfcMaterialProfileSet profiles) =>
        profiles.MaterialProfiles.Select(profile => (profile.Material, profile.Name, profile.Category)).Concat(profiles.UnsupportedMemberMaterials);

    private int WriteProfileDef(StepWriter w, IfcProfileDef profile, bool preservePrecision = false, IfcVector3? profileXAxis = null,
        bool materialCurve = false)
    {
        bool ifc2x3 = Schema == IfcSchema.Ifc2x3;
        string profileType = materialCurve ? ".CURVE." : ".AREA.";
        // Swept profiles, including Boolean operands, and material profiles must not change dimensions when written.
        string Real(double value) => preservePrecision ? StepWriter.RealRoundTrip(value) : StepWriter.Real(value);
        string Placement(IfcVector3 position, double rotationRadians = 0, bool exactOffset = false)
        {
            // Position is mandatory on IfcParameterizedProfileDef in IFC2x3.
            double offsetTolerance = exactOffset || preservePrecision ? 0 : 1e-9;
            bool hasOffset = Math.Abs(position.X) > offsetTolerance || Math.Abs(position.Y) > offsetTolerance;
            bool hasRotation = profileXAxis.HasValue || rotationRadians != 0.0;
            if (!ifc2x3 && !hasOffset && !hasRotation) return "$";
            int point = w.Add("IFCCARTESIANPOINT", StepWriter.List(FormatOffset(position.X), FormatOffset(position.Y)));
            string direction = hasRotation
                ? StepWriter.Ref(w.Add("IFCDIRECTION", StepWriter.List(
                    StepWriter.RealRoundTrip(profileXAxis?.X ?? Math.Cos(rotationRadians)),
                    StepWriter.RealRoundTrip(profileXAxis?.Y ?? Math.Sin(rotationRadians)))))
                : "$";
            return StepWriter.Ref(w.Add("IFCAXIS2PLACEMENT2D", $"{StepWriter.Ref(point)},{direction}"));

            string FormatOffset(double value) => exactOffset ? StepWriter.RealRoundTrip(value) : Real(value);
        }

        // Omitting a zero radius represents a sharp corner where IFC2x3 requires a positive measure.
        string Fillet(double? radius, bool roundTrip = false)
        {
            if (radius is not double value || ifc2x3 && value == 0) return "$";
            string formatted = roundTrip ? StepWriter.RealRoundTrip(value) : Real(value);
            return value > 0 && formatted == "0."
                ? value.ToString("0.0##############E+0", CultureInfo.InvariantCulture)
                : formatted;
        }

        if (profile is IfcRectangleProfileDef rect)
        {
            profileXAxis ??= rect.ProfileXAxis;
            return w.Add("IFCRECTANGLEPROFILEDEF", $"{profileType},{StepWriter.Str(rect.ProfileName)},{Placement(rect.Position)},{Real(rect.XDim)},{Real(rect.YDim)}");
        }
        if (profile is IfcRectangleHollowProfileDef hollow)
        {
            if (!hollow.HasValidDimensions || !hollow.HasValidPlacement)
                throw new InvalidDataException("Hollow rectangle profile dimensions, corner radii and placement must be valid.");

            return w.Add("IFCRECTANGLEHOLLOWPROFILEDEF",
                $"{profileType},{StepWriter.Str(hollow.ProfileName)},{Placement(hollow.Position, hollow.RotationRadians, exactOffset: true)},{StepWriter.RealRoundTrip(hollow.XDim)},{StepWriter.RealRoundTrip(hollow.YDim)},{StepWriter.RealRoundTrip(hollow.WallThickness)},{Fillet(hollow.InnerFilletRadius, roundTrip: true)},{Fillet(hollow.OuterFilletRadius, roundTrip: true)}");
        }
        if (profile is IfcRoundedRectangleProfileDef rounded)
        {
            if (!rounded.HasValidDimensions || !rounded.HasValidPlacement)
                throw new InvalidDataException("Rounded rectangle profile dimensions, radius and placement must be valid.");

            string position = Placement(rounded.Position, rounded.RotationRadians, exactOffset: true);
            return w.Add("IFCROUNDEDRECTANGLEPROFILEDEF",
                $"{profileType},{StepWriter.Str(rounded.ProfileName)},{position},{StepWriter.RealRoundTrip(rounded.XDim)},{StepWriter.RealRoundTrip(rounded.YDim)},{StepWriter.RealRoundTrip(rounded.RoundingRadius)}");
        }
        if (profile is IfcCircleHollowProfileDef tube)
        {
            if (!tube.IsValid)
                throw new InvalidDataException("Circular hollow profile requires a positive radius, a wall thinner than the radius and a finite placement.");

            return w.Add("IFCCIRCLEHOLLOWPROFILEDEF",
                $"{profileType},{StepWriter.Str(tube.ProfileName)},{Placement(tube.Position, tube.RotationRadians, exactOffset: true)},{StepWriter.RealRoundTrip(tube.Radius)},{StepWriter.RealRoundTrip(tube.WallThickness)}");
        }
        if (profile is IfcCircleProfileDef circ)
        {
            return w.Add("IFCCIRCLEPROFILEDEF", $"{profileType},{StepWriter.Str(circ.ProfileName)},{Placement(circ.Position)},{Real(circ.Radius)}");
        }
        if (profile is IfcEllipseProfileDef ellipse)
        {
            if (!ellipse.HasValidSemiAxes)
                throw new InvalidDataException("Ellipse profile semi-axes must be positive finite numbers.");
            if (!ellipse.HasValidPlacement)
                throw new InvalidDataException("Ellipse profile centre and rotation must be finite.");

            return w.Add("IFCELLIPSEPROFILEDEF", $"{profileType},{StepWriter.Str(ellipse.ProfileName)},{Placement(ellipse.Position, ellipse.RotationRadians)},{StepWriter.RealRoundTrip(ellipse.SemiAxis1)},{StepWriter.RealRoundTrip(ellipse.SemiAxis2)}");
        }
        if (profile is IfcTrapeziumProfileDef trapezium)
        {
            if (!trapezium.HasValidDimensions)
                throw new InvalidDataException("Trapezium profile dimensions must be positive finite numbers.");
            if (!trapezium.HasValidPlacement)
                throw new InvalidDataException("Trapezium profile offset and placement must be finite.");

            string position = Placement(trapezium.Position, trapezium.RotationRadians, exactOffset: true);
            return w.Add("IFCTRAPEZIUMPROFILEDEF", $"{profileType},{StepWriter.Str(trapezium.ProfileName)},{position},{StepWriter.RealRoundTrip(trapezium.BottomXDim)},{StepWriter.RealRoundTrip(trapezium.TopXDim)},{StepWriter.RealRoundTrip(trapezium.YDim)},{StepWriter.RealRoundTrip(trapezium.TopXOffset)}");
        }

        if (profile is IfcCenterLineProfileDef strip)
        {
            if (!strip.IsValid)
                throw new InvalidDataException("Centerline profile requires a simple open 2D polyline and valid constant thickness.");

            var points = strip.CurvePoints.Select(point => w.Add("IFCCARTESIANPOINT",
                StepWriter.List(StepWriter.RealRoundTrip(point.X), StepWriter.RealRoundTrip(point.Y)))).ToArray();
            int curve = w.Add("IFCPOLYLINE", StepWriter.List(points.Select(StepWriter.Ref)));
            return w.Add("IFCCENTERLINEPROFILEDEF",
                $"{profileType},{StepWriter.Str(strip.ProfileName)},{StepWriter.Ref(curve)},{StepWriter.RealRoundTrip(strip.Thickness)}");
        }
        if (profile is IfcArbitraryClosedProfileDef poly)
        {
            var points = poly.CurvePoints;
            int count = points.Count;
            // The model can close the profile implicitly; IFC requires an explicit closing segment.
            while (count > 1 && points[0].X == points[count - 1].X && points[0].Y == points[count - 1].Y) count--;
            var ptIds = new List<int>(count + 1);
            for (int i = 0; i < count; i++)
            {
                var pt = points[i];
                ptIds.Add(w.Add("IFCCARTESIANPOINT", StepWriter.List(
                    StepWriter.RealRoundTrip(pt.X), StepWriter.RealRoundTrip(pt.Y))));
            }
            if (ptIds.Count > 0) ptIds.Add(ptIds[0]);
            int polyLineId = w.Add("IFCPOLYLINE", StepWriter.List(ptIds.Select(StepWriter.Ref)));
            return w.Add("IFCARBITRARYCLOSEDPROFILEDEF", $"{profileType},{StepWriter.Str(poly.ProfileName)},{StepWriter.Ref(polyLineId)}");
        }
        if (profile is IfcTShapeProfileDef tee)
        {
            if (!CanWriteSweptProfile(tee, Schema))
                throw new InvalidDataException("T-profile dimensions, placement and root fillet must be valid.");

            string centre = ifc2x3
                ? "," + (tee.CentreOfGravityInY is double offset ? StepWriter.RealRoundTrip(offset) : "$")
                : "";
            string position = Placement(tee.Position, tee.RotationRadians, exactOffset: true);
            string fillet = tee.FilletRadius is double radius && (!ifc2x3 || radius > 0) ? StepWriter.RealRoundTrip(radius) : "$";
            return w.Add("IFCTSHAPEPROFILEDEF",
                $"{profileType},{StepWriter.Str(tee.ProfileName)},{position},{StepWriter.RealRoundTrip(tee.Depth)},{StepWriter.RealRoundTrip(tee.FlangeWidth)},{StepWriter.RealRoundTrip(tee.WebThickness)},{StepWriter.RealRoundTrip(tee.FlangeThickness)},{fillet},$,$,$,${centre}");
        }

        if (profile is IfcAsymmetricIShapeProfileDef asymmetric)
        {
            if (!CanWriteSweptProfile(asymmetric, Schema))
                throw new InvalidDataException("Asymmetric I-profile dimensions, placement and flange modifiers must be valid for the target schema.");

            string position = Placement(asymmetric.Position, asymmetric.RotationRadians, exactOffset: true);
            if (ifc2x3)
            {
                static string Radius(double? value) => value is > 0 ? StepWriter.RealRoundTrip(value.Value) : "$";
                string centre = asymmetric.CentreOfGravityInY is double offset ? StepWriter.RealRoundTrip(offset) : "$";
                return w.Add("IFCASYMMETRICISHAPEPROFILEDEF",
                    $"{profileType},{StepWriter.Str(asymmetric.ProfileName)},{position},{StepWriter.RealRoundTrip(asymmetric.BottomFlangeWidth)}," +
                    $"{StepWriter.RealRoundTrip(asymmetric.OverallDepth)},{StepWriter.RealRoundTrip(asymmetric.WebThickness)}," +
                    $"{StepWriter.RealRoundTrip(asymmetric.BottomFlangeThickness)},{Radius(asymmetric.BottomFlangeFilletRadius)}," +
                    $"{StepWriter.RealRoundTrip(asymmetric.TopFlangeWidth)},{StepWriter.RealRoundTrip(asymmetric.TopFlangeThickness)},{Radius(asymmetric.TopFlangeFilletRadius)},{centre}");
            }

            static string Modifier(double? value) => value is double v ? StepWriter.RealRoundTrip(v) : "$";
            return w.Add("IFCASYMMETRICISHAPEPROFILEDEF",
                $"{profileType},{StepWriter.Str(asymmetric.ProfileName)},{position},{StepWriter.RealRoundTrip(asymmetric.BottomFlangeWidth)}," +
                $"{StepWriter.RealRoundTrip(asymmetric.OverallDepth)},{StepWriter.RealRoundTrip(asymmetric.WebThickness)}," +
                $"{StepWriter.RealRoundTrip(asymmetric.BottomFlangeThickness)},{Modifier(asymmetric.BottomFlangeFilletRadius)}," +
                $"{StepWriter.RealRoundTrip(asymmetric.TopFlangeWidth)},{StepWriter.RealRoundTrip(asymmetric.TopFlangeThickness)}," +
                $"{Modifier(asymmetric.TopFlangeFilletRadius)},{Modifier(asymmetric.BottomFlangeEdgeRadius)}," +
                $"{Modifier(asymmetric.BottomFlangeSlope)},{Modifier(asymmetric.TopFlangeEdgeRadius)},{Modifier(asymmetric.TopFlangeSlope)}");
        }

        if (profile is IfcIShapeProfileDef ishape)
        {
            // Validation reports a radius that does not fit, but it must not block saving a file that was read with it.
            // STEP cannot hold a non-finite radius, so that one is omitted, matching the sharp mesh.
            double? filletRadius = ishape.FilletRadius is double radius && double.IsFinite(radius) ? radius : null;

            // FlangeEdgeRadius and FlangeSlope are present only in IFC4.
            string flange = ifc2x3 ? "" : ",$,$";
            return w.Add("IFCISHAPEPROFILEDEF",
                $"{profileType},{StepWriter.Str(ishape.ProfileName)},{Placement(ishape.Position)},{Real(ishape.OverallWidth)},{Real(ishape.OverallDepth)},{Real(ishape.WebThickness)},{Real(ishape.FlangeThickness)},{Fillet(filletRadius)}{flange}");
        }
        if (profile is IfcLShapeProfileDef lshape)
        {
            // CentreOfGravityInX/Y are present only in IFC2x3.
            string centre = ifc2x3 ? ",$,$" : "";
            var origin = lshape.Position + IfcLShapeProfileDef.CentreOffset(lshape.Width, lshape.Depth);
            // Match I-sections: keep finite invalid radii for validation, omit non-finite values that STEP cannot hold.
            double? filletRadius = lshape.FilletRadius is double radius && double.IsFinite(radius) ? radius : null;
            return w.Add("IFCLSHAPEPROFILEDEF",
                $"{profileType},{StepWriter.Str(lshape.ProfileName)},{Placement(origin, exactOffset: true)},{StepWriter.RealRoundTrip(lshape.Depth)},{StepWriter.RealRoundTrip(lshape.Width)},{StepWriter.RealRoundTrip(lshape.Thickness)},{Fillet(filletRadius, roundTrip: true)},$,${centre}");
        }
        if (profile is IfcUShapeProfileDef ushape)
        {
            var centre = ushape.Position + IfcUShapeProfileDef.CentreOffset(ushape.FlangeWidth, ushape.RotationRadians);
            if (!ushape.HasValidPlacement || !double.IsFinite(centre.X) || !double.IsFinite(centre.Y))
                throw new InvalidDataException("U-profile centre and rotation must be finite.");

            // EdgeRadius and FlangeSlope exist in both schemas, CentreOfGravityInX only in IFC2x3.
            string centreOfGravity = ifc2x3 ? ",$" : "";
            double? filletRadius = ushape.FilletRadius is double radius && double.IsFinite(radius) ? radius : null;
            return w.Add("IFCUSHAPEPROFILEDEF",
                $"{profileType},{StepWriter.Str(ushape.ProfileName)},{Placement(centre, ushape.RotationRadians, exactOffset: true)},{StepWriter.RealRoundTrip(ushape.Depth)},{StepWriter.RealRoundTrip(ushape.FlangeWidth)},{StepWriter.RealRoundTrip(ushape.WebThickness)},{StepWriter.RealRoundTrip(ushape.FlangeThickness)},{Fillet(filletRadius, roundTrip: true)},$,${centreOfGravity}");
        }

        if (profile is IfcZShapeProfileDef zed)
        {
            if (!zed.HasValidDimensions || !zed.HasValidPlacement || !zed.HasValidFillet)
                throw new InvalidDataException("Z-profile dimensions, placement and root fillet must be valid.");

            string position = Placement(zed.Position, zed.RotationRadians, exactOffset: true);
            string fillet = zed.FilletRadius is double radius && (!ifc2x3 || radius > 0) ? StepWriter.RealRoundTrip(radius) : "$";
            return w.Add("IFCZSHAPEPROFILEDEF",
                $"{profileType},{StepWriter.Str(zed.ProfileName)},{position},{StepWriter.RealRoundTrip(zed.Depth)},{StepWriter.RealRoundTrip(zed.FlangeWidth)},{StepWriter.RealRoundTrip(zed.WebThickness)},{StepWriter.RealRoundTrip(zed.FlangeThickness)},{fillet},$");
        }

        if (profile is IfcCShapeProfileDef channel)
        {
            if (!CanWriteSweptProfile(channel, Schema))
                throw new InvalidDataException("C-channel dimensions, lips, fillet and placement must be valid for the selected schema.");

            string centre = ifc2x3
                ? "," + (channel.CentreOfGravityInX is double offset ? StepWriter.RealRoundTrip(offset) : "$")
                : "";
            string position = Placement(channel.Position, channel.RotationRadians, exactOffset: true);
            string fillet = channel.InternalFilletRadius is double radius ? StepWriter.RealRoundTrip(radius) : "$";
            return w.Add("IFCCSHAPEPROFILEDEF",
                $"{profileType},{StepWriter.Str(channel.ProfileName)},{position},{StepWriter.RealRoundTrip(channel.Depth)},{StepWriter.RealRoundTrip(channel.Width)},{StepWriter.RealRoundTrip(channel.WallThickness)},{StepWriter.RealRoundTrip(channel.Girth)},{fillet}{centre}");
        }

        if (profile is IfcArbitraryProfileDefWithVoids voided)
        {
            if (voided.TriangulatedCap is null)
                throw new InvalidDataException("Profile with voids requires a simple exterior and enclosed, nonintersecting holes.");

            int WriteLoop(IReadOnlyList<IfcVector3> loop)
            {
                var points = loop.Select(p => w.Add("IFCCARTESIANPOINT",
                    StepWriter.List(StepWriter.RealRoundTrip(p.X), StepWriter.RealRoundTrip(p.Y)))).ToList();
                points.Add(points[0]);
                return w.Add("IFCPOLYLINE", StepWriter.List(points.Select(StepWriter.Ref)));
            }

            int outer = WriteLoop(voided.OuterBoundary);
            var holes = voided.InnerBoundaries.Select(WriteLoop).Select(StepWriter.Ref).ToArray();
            return w.Add("IFCARBITRARYPROFILEDEFWITHVOIDS",
                $"{profileType},{StepWriter.Str(voided.ProfileName)},{StepWriter.Ref(outer)},{StepWriter.List(holes)}");
        }


        throw new NotSupportedException($"Profile type {profile.GetType().Name} is not supported.");
    }

    private int WriteBooleanResult(StepWriter w, IfcBooleanResult csg, bool useTessellation,
        Func<IfcProfileDef, int?> sharedProfileId)
    {
        int firstId = 0;
        if (csg.FirstSolid is { } firstSolid)
            firstId = WriteExtrudedAreaSolid(w, firstSolid, sharedProfileId(firstSolid.Profile));
        else if (csg.FirstRevolved is { } revolution && CanWriteRevolution(revolution))
            firstId = WriteRevolvedAreaSolid(w, revolution);
        else if ((csg.FirstMesh ?? csg.FirstRevolved?.ToMesh()) is { } firstMesh)
            firstId = WriteBooleanMesh(w, firstMesh, useTessellation);
        else if (csg.FirstBoolean is { } firstBoolean)
            firstId = WriteBooleanResult(w, firstBoolean, useTessellation, sharedProfileId);

        int secondId = 0;
        if (csg.SecondHalfSpace is not null)
        {
            var hs = csg.SecondHalfSpace;
            var plane = hs.BaseSurface;
            int locPtId = w.Add("IFCCARTESIANPOINT", StepWriter.List(StepWriter.RealRoundTrip(plane.Location.X), StepWriter.RealRoundTrip(plane.Location.Y), StepWriter.RealRoundTrip(plane.Location.Z)));
            int axisDirId = WriteDirection(w, plane.Normal);
            int refDirId = WriteDirection(w, FirstProjAxis(plane.Normal.Normalized(), null));
            int pl3dId = w.Add("IFCAXIS2PLACEMENT3D", $"{StepWriter.Ref(locPtId)},{StepWriter.Ref(axisDirId)},{StepWriter.Ref(refDirId)}");
            int planeId = w.Add("IFCPLANE", StepWriter.Ref(pl3dId));
            string flag = hs.AgreementFlag ? ".T." : ".F.";
            secondId = w.Add("IFCHALFSPACESOLID", $"{StepWriter.Ref(planeId)},{flag}");
        }
        else if (csg.SecondSolid is { } secondSolid)
        {
            secondId = WriteExtrudedAreaSolid(w, secondSolid, sharedProfileId(secondSolid.Profile));
        }
        else if (csg.SecondRevolved is { } secondRevolved && CanWriteRevolution(secondRevolved))
        {
            secondId = WriteRevolvedAreaSolid(w, secondRevolved);
        }
        else if ((csg.SecondMesh ?? csg.SecondRevolved?.ToMesh()) is { } secondMesh)
        {
            secondId = WriteBooleanMesh(w, secondMesh, useTessellation);
        }
        else if (csg.SecondBoolean is { } secondBoolean)
        {
            secondId = WriteBooleanResult(w, secondBoolean, useTessellation, sharedProfileId);
        }

        string op = csg.Operator switch
        {
            IfcBooleanOperator.Union => ".UNION.",
            IfcBooleanOperator.Intersection => ".INTERSECTION.",
            _ => ".DIFFERENCE.",
        };

        if (firstId == 0 || secondId == 0)
            throw new InvalidDataException("Cannot write a Boolean result without both operands.");

        string entityType = CanWriteClipping(csg) ? "IFCBOOLEANCLIPPINGRESULT" : "IFCBOOLEANRESULT";
        return w.Add(entityType, $"{op},{StepWriter.Ref(firstId)},{StepWriter.Ref(secondId)}");
    }

    private int WriteExtrudedAreaSolid(StepWriter w, IfcExtrudedAreaSolid solid, int? sweptProfileId = null)
    {
        int profileId = sweptProfileId ?? WriteProfileDef(w, solid.Profile, preservePrecision: true);
        var frame = solid.GetProfileFrame();
        int solidPtId = w.Add("IFCCARTESIANPOINT", StepWriter.List(StepWriter.RealRoundTrip(solid.Position.X),
            StepWriter.RealRoundTrip(solid.Position.Y), StepWriter.RealRoundTrip(solid.Position.Z)));
        string axis = "$", refDirection = "$";
        if (frame.Z != IfcVector3.UnitZ)
        {
            axis = StepWriter.Ref(WriteDirection(w, frame.Z, preservePrecision: true));
            refDirection = StepWriter.Ref(WriteDirection(w, frame.X, preservePrecision: true));
        }
        int solidPlacementId = w.Add("IFCAXIS2PLACEMENT3D", $"{StepWriter.Ref(solidPtId)},{axis},{refDirection}");
        int dirId = WriteDirection(w, IfcVector3.UnitZ);

        return w.Add("IFCEXTRUDEDAREASOLID", $"{StepWriter.Ref(profileId)},{StepWriter.Ref(solidPlacementId)},{StepWriter.Ref(dirId)},{StepWriter.RealRoundTrip(solid.Depth)}");
    }

    private static int WriteDirection(StepWriter w, IfcVector3 direction, bool preservePrecision = false)
    {
        string Real(double value) => preservePrecision ? StepWriter.RealRoundTrip(value) : StepWriter.RealExact(value);
        return w.Add("IFCDIRECTION", StepWriter.List(Real(direction.X), Real(direction.Y), Real(direction.Z)));
    }

    // The value a reader gets back for a component written by WriteDirection.
    private static double AsWritten(double component) =>
        double.Parse(StepWriter.RealExact(component), CultureInfo.InvariantCulture);

    private static string WritePortPlacement(StepWriter w, IfcDistributionPort port, int hostPlacementId)
    {
        var direction = port.Direction;
        if (!double.IsFinite(direction.X) || !double.IsFinite(direction.Y) || !double.IsFinite(direction.Z))
            throw new InvalidDataException($"Distribution port '{port.Name}' direction must be finite.");
        var position = port.Position;
        if (!double.IsFinite(position.X) || !double.IsFinite(position.Y) || !double.IsFinite(position.Z))
            throw new InvalidDataException($"Distribution port '{port.Name}' position must be finite.");

        int ptId = w.Add("IFCCARTESIANPOINT", StepWriter.List(StepWriter.RealRoundTrip(position.X), StepWriter.RealRoundTrip(position.Y), StepWriter.RealRoundTrip(position.Z)));
        string axis = "$", refDirection = "$";
        if (NormalizeDirection(direction) is { } unitAxis)
        {
            axis = StepWriter.Ref(WriteDirection(w, unitAxis));
            // Choose the reference from the axis a reader gets back: rounding can move it across a default-axis limit.
            var readAxis = new IfcVector3(AsWritten(unitAxis.X), AsWritten(unitAxis.Y), AsWritten(unitAxis.Z)).Normalized();
            refDirection = StepWriter.Ref(WriteDirection(w, FirstProjAxis(readAxis, port.ReferenceDirection)));
        }
        int frameId = w.Add("IFCAXIS2PLACEMENT3D", $"{StepWriter.Ref(ptId)},{axis},{refDirection}");
        // Written hosts have identity placements, so the port frame uses its world coordinates relative to the host.
        return StepWriter.Ref(w.Add("IFCLOCALPLACEMENT", $"{StepWriter.Ref(hostPlacementId)},{StepWriter.Ref(frameId)}"));
    }

    internal static bool CanWriteRevolution(IfcRevolvedAreaSolid solid) =>
        solid.Axis.Location.Z == solid.Position.Z && solid.Axis.Axis.Z == 0 && solid.Axis.Axis != IfcVector3.Zero;

    // These profiles have schema-specific restrictions beyond matching the local mesh.
    internal static bool CanWriteSweptProfile(IfcProfileDef profile, IfcSchema schema)
    {
        bool ifc2x3 = schema == IfcSchema.Ifc2x3;
        return profile switch
        {
            IfcAsymmetricIShapeProfileDef section => section.IsValidFor(ifc2x3) && section.HasSupportedModifiers(ifc2x3),
            IfcCShapeProfileDef channel => channel.HasValidDimensions && channel.HasValidPlacement && channel.HasValidFillet &&
                (!ifc2x3 || channel.HasValidCentre && channel.InternalFilletRadius != 0),
            IfcTShapeProfileDef tee => tee.HasValidDimensions && tee.HasValidPlacement && tee.HasValidFillet &&
                (!ifc2x3 || tee.HasValidCentre),
            _ => true,
        };
    }

    private static bool CanWriteClipping(IfcBooleanResult result) =>
        result.Operator == IfcBooleanOperator.Difference && result.SecondHalfSpace is not null
        && (result.FirstSolid is not null || result.FirstRevolved is { } revolution && CanWriteRevolution(revolution)
            || result.FirstBoolean is { } firstBoolean && CanWriteClipping(firstBoolean));

    private int WriteRevolvedAreaSolid(StepWriter w, IfcRevolvedAreaSolid solid)
    {
        if (solid.Profile.HasVoids)
            throw new NotSupportedException("Revolving a profile with voids is not supported.");

        int profileId = WriteProfileDef(w, solid.Profile, preservePrecision: true);
        static string Real(double value) => StepWriter.RealRoundTrip(value);
        int solidPtId = w.Add("IFCCARTESIANPOINT", StepWriter.List(Real(solid.Position.X), Real(solid.Position.Y), Real(solid.Position.Z)));
        int solidPlacementId = w.Add("IFCAXIS2PLACEMENT3D", $"{StepWriter.Ref(solidPtId)},$,$");

        // The authored axis is absolute; IFC expresses it relative to Position.
        var axisLocation = solid.Axis.Location - solid.Position;
        int axisLocPtId = w.Add("IFCCARTESIANPOINT", StepWriter.List(Real(axisLocation.X), Real(axisLocation.Y), Real(axisLocation.Z)));
        var directionRatios = solid.Axis.DirectionRatios;
        int axisDirId = w.Add("IFCDIRECTION", StepWriter.List(StepWriter.RealRoundTrip(directionRatios.X),
            StepWriter.RealRoundTrip(directionRatios.Y), StepWriter.RealRoundTrip(directionRatios.Z)));
        int axisPlacementId = w.Add("IFCAXIS1PLACEMENT", $"{StepWriter.Ref(axisLocPtId)},{StepWriter.Ref(axisDirId)}");

        bool fullTurn = solid.IsFullRevolution;
        double angle = AngleUnit == IfcPlaneAngleUnit.Degree
            ? (fullTurn ? 360.0 : solid.Angle * (180.0 / Math.PI))
            : (fullTurn ? Math.Tau : solid.Angle);
        return w.Add("IFCREVOLVEDAREASOLID", $"{StepWriter.Ref(profileId)},{StepWriter.Ref(solidPlacementId)},{StepWriter.Ref(axisPlacementId)},{Real(angle)}");
    }

    // Most readers still materialise their meshes at each placement. A mirrored I-section instead
    // uses the composed frame while its vertices are still local. In either case the flag keeps
    // instance-dependent geometry and diagnostics out of the reusable map cache.
    private sealed class GeometryPlacementPath(IfcTransform origin, IfcTransform target, GeometryPlacementPath? enclosing)
    {
        public IfcTransform Origin { get; } = origin;
        public IfcTransform Target { get; } = target;
        public GeometryPlacementPath? Enclosing { get; } = enclosing;
        public GeometryPlacementPath? BooleanResultPlacement { get; init; }
        public List<IfcBoundingBox> DeferredTaperSeams { get; } = [];
        public bool HasRebasedTaper { get; set; }
        public bool ValidateTaperExportOperands { get; init; }
        public bool UnsafeTaperExportOperand { get; set; }
        private GeometryFrame? _composedFrame;
        public GeometryFrame ComposedFrame => _composedFrame ??= Enclosing is { } outer
            ? outer.ComposedFrame.Append(Target).Append(Origin) : CompensatedOrigin ?? new(Origin);

        /// <summary><see cref="Origin"/> of a product placement with retained rounding residuals, used by composed frames.</summary>
        public GeometryFrame? CompensatedOrigin { get; init; }

        /// <summary>Approximately what rounding removed from the product origin; only its size is meaningful.</summary>
        public IfcVector3 OriginError => CompensatedOrigin is { } exact
            ? exact.Frame.Origin - Origin.Origin + exact.OriginError : IfcVector3.Zero;

        /// <summary>Whether a product Body with several items composes its ordinary sweeps with the residual too.</summary>
        public bool ComposeProductSweeps { get; init; }

        public IfcMesh PlaceInWorld(IfcMesh mesh)
        {
            for (GeometryPlacementPath? path = this; path is not null; path = path.Enclosing)
                mesh = path.Target.ApplyTo(path.Origin.ApplyTo(mesh));
            return mesh;
        }

        /// <summary>The product placement while reading the product's own items; null inside a representation map.</summary>
        public IfcTransform? ProductPlacement => Enclosing is null ? Origin : null;
        public bool RequiresInstanceValidation { get; private set; }
        public int PlacementRejections { get; private set; }
        public (int Id, string Kind) LastPlacementRejection { get; private set; }

        public void RejectPlacedOperand(int itemId, string kind)
        {
            PlacementRejections++;
            LastPlacementRejection = (itemId, kind);
        }

        public void MarkInstanceDependent()
        {
            for (GeometryPlacementPath? path = this; path is not null && !path.RequiresInstanceValidation; path = path.Enclosing)
                path.RequiresInstanceValidation = true;
        }

        public void RestorePlacementRejections(int count, (int Id, string Kind) last)
        {
            PlacementRejections = count;
            LastPlacementRejection = last;
        }
    }

    private readonly record struct GeometryFrame(IfcTransform Frame, IfcVector3 OriginError = default)
    {
        private ExactFrameOrigin? ExactOrigin { get; init; }
        public IfcTransform Transform => ExactOrigin is not null ? Frame : Frame with { Origin = Frame.Origin + OriginError };

        public GeometryFrame Append(IfcTransform inner)
        {
            var offset = Frame.ApplyVector(inner.Origin);
            var sum = Frame.Origin + offset;
            // Retain a small translation between large opposing offsets until the complete
            // frame is ready. The section vertices themselves never carry the large origin.
            // The outer linear part also multiplies the inner origin, so that product is kept too.
            var productError = OffsetRoundoff(inner.Origin, offset);
            var linear = Frame.Multiply(inner with { Origin = IfcVector3.Zero });
            if (ExactOrigin is { } exact && IsFiniteOffset(offset) && IsFiniteOffset(productError))
                return offset == IfcVector3.Zero && productError == IfcVector3.Zero
                    ? this with { Frame = linear with { Origin = Frame.Origin } }
                    : exact.Add(offset, productError).ToFrame(linear);

            var error = new IfcVector3(
                Residual(Frame.Origin.X, offset.X, sum.X) + productError.X,
                Residual(Frame.Origin.Y, offset.Y, sum.Y) + productError.Y,
                Residual(Frame.Origin.Z, offset.Z, sum.Z) + productError.Z);
            var (high, low) = IfcExtrudedAreaSolid.ErrorFreeSum(sum, OriginError);
            var (tail, spill) = IfcExtrudedAreaSolid.ErrorFreeSum(low, error);
            // Keep the allocation-free two-part representation until two residuals cannot be
            // combined. A later placement can cancel both larger terms and expose the spill.
            if (spill != IfcVector3.Zero && IsFiniteOffset(high) && IsFiniteOffset(low) && IsFiniteOffset(error))
                return new ExactFrameOrigin(high).Add(low, error).ToFrame(linear);
            return new(linear with { Origin = high }, tail);
        }

        private static bool IsFiniteOffset(IfcVector3 v) =>
            double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

        // Finite binary64 offsets are integer multiples of 2^-1074. Keep their exact sum
        // only on the spill path, projecting it back to the two mesh-origin parts as needed.
        private sealed class ExactFrameOrigin(BigInteger x, BigInteger y, BigInteger z)
        {
            private const int MinExponent = -1074;

            public ExactFrameOrigin(IfcVector3 high) : this(Units(high.X), Units(high.Y), Units(high.Z)) { }

            public ExactFrameOrigin Add(IfcVector3 a, IfcVector3 b) =>
                new(x + Units(a.X) + Units(b.X), y + Units(a.Y) + Units(b.Y), z + Units(a.Z) + Units(b.Z));

            public GeometryFrame ToFrame(IfcTransform linear)
            {
                var high = new IfcVector3(Round(x), Round(y), Round(z));
                var low = new IfcVector3(Tail(x, high.X), Tail(y, high.Y), Tail(z, high.Z));
                return new(linear with { Origin = high }, low)
                {
                    ExactOrigin = low == IfcVector3.Zero && IsFiniteOffset(high) ? null : this,
                };
            }

            private static BigInteger Units(double value)
            {
                if (value == 0) return default;
                int exponent = Math.Max(MinExponent, Math.ILogB(value) - 52);
                return new BigInteger((long)Math.ScaleB(value, -exponent)) << (exponent - MinExponent);
            }

            private static double Tail(BigInteger units, double high) =>
                double.IsFinite(high) ? Round(units - Units(high)) : 0;

            private static double Round(BigInteger units)
            {
                var magnitude = BigInteger.Abs(units);
                int shift = Math.Max(0, (int)magnitude.GetBitLength() - 53);
                var mantissa = magnitude >> shift;
                if (shift > 0)
                {
                    var remainder = magnitude - (mantissa << shift);
                    var half = BigInteger.One << (shift - 1);
                    if (remainder > half || (remainder == half && !mantissa.IsEven)) mantissa++;
                }
                return Math.CopySign(Math.ScaleB((double)mantissa, shift + MinExponent), units.Sign);
            }
        }

        // Exact difference between Frame.ApplyVector(v) and its rounded value, per component.
        private IfcVector3 OffsetRoundoff(IfcVector3 v, IfcVector3 rounded) => new(
            DotRoundoff(Frame.X.X, v.X, Frame.Y.X, v.Y, Frame.Z.X, v.Z, rounded.X),
            DotRoundoff(Frame.X.Y, v.X, Frame.Y.Y, v.Y, Frame.Z.Y, v.Z, rounded.Y),
            DotRoundoff(Frame.X.Z, v.X, Frame.Y.Z, v.Y, Frame.Z.Z, v.Z, rounded.Z));

        // Each product is split into its rounded value and exact error (FMA), then summed with compensation.
        private static double DotRoundoff(double a0, double b0, double a1, double b1, double a2, double b2, double rounded)
        {
            double p0 = a0 * b0, p1 = a1 * b1, p2 = a2 * b2;
            Span<double> terms = [p0, Math.FusedMultiplyAdd(a0, b0, -p0), p1, Math.FusedMultiplyAdd(a1, b1, -p1),
                p2, Math.FusedMultiplyAdd(a2, b2, -p2)];
            double total = 0, compensation = 0;
            foreach (double term in terms)
            {
                double next = total + term;
                compensation += Math.Abs(total) >= Math.Abs(term) ? (total - next) + term : (term - next) + total;
                total = next;
            }
            return (total - rounded) + compensation;
        }

        private static double Residual(double a, double b, double sum) =>
            Math.Abs(a) >= Math.Abs(b) ? (a - sum) + b : (b - sum) + a;
    }

    /// <summary>State shared while reading product geometry: caches for placements and mapped representations.</summary>
    private sealed class GeometryReadContext(
        StepFile step, Dictionary<int, IfcMaterial> geomToMaterialMap, IfcTransform root, double radiansPerAngleUnit,
        IfcSchema schema, bool omitUnsupportedPlacements, bool keepParametric, bool legacyIfcIoLShapePositionIsCorner)
    {
        public StepFile Step { get; } = step;
        public object ProfileSource { get; } = new();
        public Dictionary<int, IfcMaterial> GeomToMaterialMap { get; } = geomToMaterialMap;

        /// <summary>Unit scale applied after the world coordinate system of the model context.</summary>
        public IfcTransform Root { get; } = root;
        public double RadiansPerAngleUnit { get; } = radiansPerAngleUnit;
        public IfcSchema Schema { get; } = schema;
        public bool OmitUnsupportedPlacements { get; } = omitUnsupportedPlacements;
        public bool LegacyIfcIoLShapePositionIsCorner { get; } = legacyIfcIoLShapePositionIsCorner;

        /// <summary>False when geometry is rescaled to metres: parametric solids stay in file units and would disagree with LengthUnit.</summary>
        public bool KeepParametric { get; } = keepParametric;
        // Only profiles referenced by a material need shared identity with their sweeps.
        public Dictionary<int, object> MaterialLinkedProfiles { get; } = [];
        public Dictionary<int, (IfcTransform World, bool Complete)> Placements { get; } = [];
        /// <summary>Whether the chain from a placement holds only local placements.</summary>
        public Dictionary<int, bool> LocalPlacementChains { get; } = [];
        /// <summary>Composed frame of each local placement, including its rounding residual; null for a chain that is not purely local.</summary>
        public Dictionary<int, GeometryFrame?> LocalPlacementFrames { get; } = [];
        public Dictionary<int, (IfcMesh? Mesh, IfcMaterial? Material, bool Incomplete, ItemImportLog Log, IfcMesh? HiddenArea)> MappedRepresentations { get; } = [];
        public Dictionary<int, Dictionary<int, (IfcMesh Mesh, IfcMaterial? Material, bool Incomplete, IfcMesh? HiddenArea)>> PlacementDependentMapStaticItems { get; } = [];
        /// <summary>The void triangles of each terrain network that hides any triangle; empty when it only has holes.</summary>
        public Dictionary<int, IfcMesh> HiddenTerrainAreas { get; } = [];
        public Dictionary<int, IfcMesh> SweptDiskSources { get; } = [];
        public HashSet<int> MapsInProgress { get; } = [];
        public Dictionary<int, bool> BooleanContainsTaper { get; } = [];
        public Dictionary<int, IfcVector3> BooleanSourceGrid { get; } = [];
        public Dictionary<int, IfcBoundingBox> BooleanSourceBounds { get; } = [];
        // A revolved operand built for source bounds is consumed by its first actual use.
        public Dictionary<int, (IfcMesh Mesh, IfcRevolvedAreaSolid? Solid)> BooleanRevolvedSources { get; } = [];
        public Dictionary<int, IfcBoundingBox> BooleanPointListBounds { get; } = [];
        public HashSet<int> DisjointBooleanDifferences { get; } = [];
        public HashSet<string> BooleanWarnings { get; } = [];
        public HashSet<string> GeometryWarnings { get; } = [];
        public HashSet<IfcRepresentationImportWarning> RepresentationWarnings { get; } = [];
        public Dictionary<int, IfcVector3?[]> CartesianPointLists { get; } = [];
        public Dictionary<int, (bool HasAxis, List<List<IfcVector3>>? Curves)> ShapeAxes { get; } = [];
        public Dictionary<int, List<IfcVector3>?> AxisCurvePoints { get; } = [];
        public List<(IfcElement Element, StepEntity Sweep, IfcTransform Placement)> SweepRefinements { get; } = [];

        /// <summary>Why an item was left out, by STEP ID, for the readers that know.</summary>
        public Dictionary<int, string> SkipReasons { get; } = [];

        /// <summary>Items read and left out for the product, or the representation map, being read.</summary>
        public ItemImportLog? ItemLog { get; set; }

        public List<IfcSkippedRepresentationItem> SkippedItems { get; } = [];
        public SortedDictionary<string, int> SkippedItemCounts { get; } = new(StringComparer.Ordinal);
        public int ElementsWithGeometry { get; set; }
        public int ElementsWithSkippedItems { get; set; }
        public int ImportedItems { get; set; }
        public int MissingRepresentations { get; set; }

        /// <summary>
        /// Cap on vertices materialised while reading nested mapped items and Boolean bodies.
        /// </summary>
        public long VertexBudget { get; } = MinVertexBudget + (VerticesPerEntity * (long)step.EntityCount);

        private long _materialisedVertices;
        private long _remainingBooleanNodes = 256 + 8L * step.EntityCount;

        public void ChargeBooleanNode(int id)
        {
            if (_remainingBooleanNodes-- <= 0)
                throw new InvalidDataException($"Boolean operands at #{id} exceed the model-wide expansion limit.");
        }

        public void ChargeVertices(int count)
        {
            CheckVertexBudget(count);
            _materialisedVertices += count;
        }

        public void CheckVertexBudget(long count)
        {
            if (!CanMaterialiseVertices(count))
            {
                throw new InvalidDataException(
                    $"IFC geometry expands to more than {VertexBudget} vertices (limit for {Step.EntityCount} entities); check for nested mapped items or Boolean results.");
            }
        }

        public bool CanMaterialiseVertices(long count) => count <= int.MaxValue && _materialisedVertices + count <= VertexBudget;
    }

    private const int MaxMappingDepth = 64;
    private const long MinVertexBudget = 1_000_000;
    private const long VerticesPerEntity = 256;

    /// <summary>Parametric form of the first body item, with a residual placement for a rebased Boolean.</summary>
    private readonly record struct ParametricBody(IfcExtrudedAreaSolid? Solid, IfcRevolvedAreaSolid? Revolved,
        IfcBooleanResult? Boolean, IfcTransform? BooleanPlacement = null, bool WriteBooleanAsMesh = false,
        StepEntity? RefinableSweep = null);

    /// <summary>
    /// Reads the product shape into one world-space mesh (all items of the body representation merged).
    /// Parametric outputs are kept only when they represent the complete body in model coordinates.
    /// </summary>
    private static IfcMesh? ParseGeometry(
        GeometryReadContext ctx,
        int shapeDefId,
        string meshName,
        IfcTransform placement,
        out IfcMaterial? material,
        out IfcExtrudedAreaSolid? solid,
        out IfcRevolvedAreaSolid? revolvedSolid,
        out IfcBooleanResult? booleanResult,
        out IfcBooleanMeshFallback booleanMeshFallback,
        out StepEntity? refinableSweep,
        bool bodyOnly,
        GeometryFrame? compensatedPlacement = null)
    {
        material = null;
        solid = null;
        revolvedSolid = null;
        booleanResult = null;
        booleanMeshFallback = IfcBooleanMeshFallback.None;
        refinableSweep = null;
        var shapeDef = ctx.Step.Find(shapeDefId);
        if (shapeDef is null) return null;

        var reps = new List<StepEntity>();
        foreach (int id in shapeDef.GetRefList(2))
        {
            var representation = ctx.Step.Find(id);
            if (representation is null)
            {
                ctx.RepresentationWarnings.Add(new(id, null, null));
                ctx.ItemLog?.AddSkipped(MissingRepresentation(id));
            }
            else if (representation.Type.Equals("IFCSHAPEREPRESENTATION", StringComparison.OrdinalIgnoreCase))
            {
                reps.Add(representation);
            }
        }

        // A complete Body-FallBack can replace an incomplete Body, but not vice versa.
        // Never substitute e.g. Clearance for Body on newly discovered products.
        static bool IsBody(StepEntity rep) => string.Equals(rep.GetString(1), "Body", StringComparison.OrdinalIgnoreCase);
        static bool IsFallback(StepEntity rep) => string.Equals(rep.GetString(1), "Body-FallBack", StringComparison.OrdinalIgnoreCase);
        var fallbacks = reps.Where(IsFallback);
        bool hasFallback = reps.Any(IsFallback);
        var candidates = reps.Where(IsBody).Concat(fallbacks);
        if (!bodyOnly) candidates = candidates.Concat(reps.Where(rep => !IsBody(rep) && !IsFallback(rep)));
        (IfcMesh Mesh, IfcMaterial? Material, ParametricBody? Parametric, bool HasBoolean, bool Incomplete)? selected = null, incompleteBody = null;
        ItemImportLog? selectedLog = null, incompleteBodyLog = null;
        var elementLog = ctx.ItemLog;
        var placementPath = new GeometryPlacementPath(placement, IfcTransform.Identity, null)
        {
            CompensatedOrigin = compensatedPlacement,
            // Items of one Body must meet at the same coordinates, so they share the residual only when there are several.
            ComposeProductSweeps = reps.Where(IsBody).Sum(rep => rep.GetRefList(3).Count) > 1,
        };
        var voids = new List<IfcMesh>();
        foreach (var rep in candidates)
        {
            if (incompleteBody is not null && !IsBody(rep) && !IsFallback(rep)) break;
            IfcMaterial? repMaterial = null;
            var repLog = ctx.ItemLog = new ItemImportLog();
            var mesh = ParseRepresentationItems(ctx, rep, meshName, placementPath, ref repMaterial,
                out var parametric, out bool hasBoolean, out bool incomplete, out _, out var hiddenArea);
            ctx.ItemLog = elementLog;
            // Every representation that was read lists its skipped items; only the one that supplies the mesh counts as imported.
            elementLog?.AddSkipped(repLog);
            if (mesh is null) continue;

            // A representation that stands in for one with voids must not fill them.
            if (voids.Count > 0 && CutVoids(ctx, mesh, voids) is var cut && !ReferenceEquals(cut, mesh))
            {
                if (cut.TriangleCount == 0) continue;
                (mesh, parametric) = (cut, null);
            }

            if (incomplete && hasFallback && (IsBody(rep) || IsFallback(rep)))
            {
                if (incompleteBody is null) incompleteBodyLog = repLog;
                incompleteBody ??= (mesh, repMaterial, parametric, hasBoolean, incomplete);
                if (hiddenArea is { TriangleCount: > 0 }) voids.Add(hiddenArea);
                continue;
            }
            selected = (mesh, repMaterial, parametric, hasBoolean, incomplete);
            selectedLog = repLog;
            break;
        }

        if ((selected ?? incompleteBody) is not { } chosen) return null;
        // A complete, deliberately invisible TIN (including a mapped TIN) prevents
        // substitution of another representation but contributes no product geometry.
        if (chosen.Mesh.TriangleCount == 0 && !chosen.HasBoolean && !chosen.Incomplete) return null;
        refinableSweep = chosen.Parametric?.RefinableSweep;
        if (elementLog is not null) elementLog.ImportedItems += (selectedLog ?? incompleteBodyLog)?.ImportedItems ?? 0;
        material = chosen.Material;
        booleanResult = chosen.Parametric is { WriteBooleanAsMesh: false, Boolean: { HasReducedOperands: false } completeBoolean }
            ? completeBoolean : null;
        if (booleanResult is null && (selectedLog ?? incompleteBodyLog)?.HasBooleanPreview == true)
            booleanMeshFallback = chosen.HasBoolean ? IfcBooleanMeshFallback.Incomplete : IfcBooleanMeshFallback.PreviewOnly;
        else if (chosen.HasBoolean && booleanResult is null)
            booleanMeshFallback = chosen.Incomplete ? IfcBooleanMeshFallback.Incomplete : IfcBooleanMeshFallback.Complete;
        // The items already carry the product placement (see ParseRepresentationItems). A retained solid stores only
        // the translation, so keep it when the mesh used nothing more than that translation.
        if (chosen.Parametric is { } body && ctx.KeepParametric && placement.IsExactTranslation)
        {
            solid = body.Solid;
            if (solid is not null) solid.Position += placement.Origin;
            revolvedSolid = body.Revolved;
            if (revolvedSolid is not null)
            {
                revolvedSolid.Position += placement.Origin;
                revolvedSolid.Axis.Location += placement.Origin;
            }
        }

        var booleanPlacement = chosen.Parametric?.BooleanPlacement ?? placement;
        if (booleanResult is not null && !booleanPlacement.IsExactIdentity)
            PlaceBooleanOperands(booleanResult, booleanPlacement);
        var world = chosen.Mesh;
        return IfcMesh.Create(world.Id, meshName, world.Vertices, world.Indices);
    }

    /// <summary>
    /// Merges all readable items of a shape representation. Ordinary map meshes stay in representation
    /// coordinates; product bodies and maps containing a composed item are returned in world coordinates.
    /// </summary>
    private static IfcMesh? ParseRepresentationItems(
        GeometryReadContext ctx,
        StepEntity? repEnt,
        string meshName,
        GeometryPlacementPath placementPath,
        ref IfcMaterial? material,
        out ParametricBody? parametric,
        out bool hasBoolean,
        out bool incomplete,
        out bool inWorldFrame,
        out IfcMesh? hiddenArea,
        Dictionary<int, (IfcMesh Mesh, IfcMaterial? Material, bool Incomplete, IfcMesh? HiddenArea)>? staticItems = null)
    {
        parametric = null;
        hasBoolean = false;
        incomplete = false;
        hiddenArea = null;
        inWorldFrame = placementPath.ProductPlacement is not null;
        if (repEnt is null) return null;

        var itemIds = repEnt.GetRefList(3);
        var parts = new List<(IfcMesh Mesh, bool Placed)>(itemIds.Count);
        var hiddenParts = new List<(IfcMesh Mesh, bool Placed)>();
        IfcMesh? invisibleTin = null;
        for (int i = 0; i < itemIds.Count; i++)
        {
            int itemId = itemIds[i];
            var itemEnt = ctx.Step.Find(itemId);
            if (itemEnt is null)
            {
                incomplete = true;
                var missing = new IfcRepresentationImportWarning(repEnt.Id, itemId, null);
                ctx.RepresentationWarnings.Add(missing);
                ctx.ItemLog?.AddSkipped(SkipRecord(ctx, repEnt, itemId, null, missing));
                continue;
            }

            IfcMaterial? itemMaterial;
            IfcMesh? mesh;
            ParametricBody? itemParametric = null;
            IfcMesh? itemHidden;
            bool itemIncomplete, reusedStaticItem = false, placed = false;
            if (staticItems is not null && staticItems.TryGetValue(i, out var cached))
            {
                (mesh, itemMaterial, itemIncomplete, itemHidden) = cached;
                reusedStaticItem = true;
            }
            else
            {
                itemMaterial = ctx.GeomToMaterialMap.GetValueOrDefault(itemId);
                mesh = ParseRepresentationItem(ctx, itemEnt, meshName, placementPath, ref itemMaterial, out itemParametric, out itemIncomplete, out placed, out itemHidden);
                if (staticItems is not null && !placed && mesh is not null && (mesh.TriangleCount > 0 || itemHidden is not null) &&
                    !itemEnt.Type.Equals("IFCMAPPEDITEM", StringComparison.OrdinalIgnoreCase) &&
                    !itemEnt.Type.Equals("IFCEXTRUDEDAREASOLIDTAPERED", StringComparison.OrdinalIgnoreCase) &&
                    !IsTaperedRevolution(itemEnt) &&
                    !IsAsymmetricExtrusion(ctx.Step, itemEnt) && !IsMirroredProfileExtrusion(ctx.Step, itemEnt) &&
                    !IsPlacementDependentCompositeExtrusion(ctx.Step, itemEnt) &&
                    !IsSweptDiskEntity(itemEnt) && !IsBooleanEntity(itemEnt))
                    staticItems.Add(i, (mesh, itemMaterial, itemIncomplete, itemHidden));
            }
            // Hidden triangles count even when the item or the representation is otherwise unreadable.
            if (itemHidden is not null)
            {
                // Each occurrence materialises its own placed copy of the voids, like the visible mesh.
                if (!reusedStaticItem) ctx.ChargeVertices(itemHidden.Vertices.Count);
                hiddenParts.Add((itemHidden, placed));
                inWorldFrame |= placed;
            }
            if (mesh is null)
            {
                incomplete = true;
                var skipped = SkippedItemWarning(repEnt.Id, itemEnt, ctx.Step);
                ctx.RepresentationWarnings.Add(skipped);
                ctx.ItemLog?.AddSkipped(SkipRecord(ctx, repEnt, itemId, itemEnt, skipped));
                continue;
            }
            if (mesh.TriangleCount == 0 && !itemIncomplete && itemHidden is not null)
            {
                invisibleTin ??= mesh;
                continue;
            }
            bool noTriangles = mesh.TriangleCount == 0 && (itemParametric?.Boolean is not { } boolean || !HasBooleanBase(boolean));
            if (noTriangles)
            {
                // Preserve incomplete Boolean metadata, but report that it contributed no geometry.
                var empty = SkippedItemWarning(repEnt.Id, itemEnt, ctx.Step);
                ctx.RepresentationWarnings.Add(empty);
                ctx.ItemLog?.AddSkipped(SkipRecord(ctx, repEnt, itemId, itemEnt, empty, "the item produced no triangles"));
                incomplete = true;
            }
            else if (ctx.ItemLog is { } log && !itemEnt.Type.Equals("IFCMAPPEDITEM", StringComparison.OrdinalIgnoreCase))
            {
                log.ImportedItems++;
            }
            incomplete |= itemIncomplete;
            material ??= itemMaterial;
            // Boolean and swept-disk readers already charge their source meshes.
            // Reused source items were already charged; each mapped instance is still charged
            // when its transformed mesh is consumed by the enclosing representation.
            if (!reusedStaticItem && itemParametric?.Boolean is null && !IsSweptDiskEntity(itemEnt))
                ctx.ChargeVertices(mesh.Vertices.Count);
            hasBoolean |= itemParametric is { Boolean: not null, WriteBooleanAsMesh: false };
            parametric = parts.Count == 0 ? itemParametric : null;
            if (itemIds.Count != 1 && parametric is { RefinableSweep: not null } multiItemBody)
                parametric = multiItemBody with { RefinableSweep = null };
            parts.Add((mesh, placed));
            inWorldFrame |= placed;
        }

        bool worldFrame = inWorldFrame;
        IfcMesh InResultFrame((IfcMesh Mesh, bool Placed) part) =>
            worldFrame && !part.Placed ? placementPath.PlaceInWorld(part.Mesh) : part.Mesh;
        if (hiddenParts.Count > 0) hiddenArea = Concatenate(meshName, hiddenParts.ConvertAll(InResultFrame));

        if (parts.Count == 0)
        {
            // An incomplete body with a void keeps an empty mesh, so that the void reaches the fallback selection.
            if (incomplete && hiddenArea is { TriangleCount: > 0 }) return invisibleTin ?? IfcMesh.Create(repEnt.Id, meshName, [], []);
            return incomplete ? null : invisibleTin;
        }
        return Concatenate(meshName, parts.ConvertAll(InResultFrame));

        static bool HasBooleanBase(IfcBooleanResult result)
        {
            while (!result.SeparatedAfterPlacementRejection && result.FirstBoolean is { } child) result = child;
            return result.SeparatedAfterPlacementRejection || result.FirstMesh is { TriangleCount: > 0 }
                || result.FirstSolid is not null || result.FirstRevolved is not null;
        }
    }

    private static IfcRepresentationImportWarning SkippedItemWarning(int representationId, StepEntity item, StepFile step)
    {
        var warning = new IfcRepresentationImportWarning(representationId, item.Id, item.Type);
        // Extrusions and revolutions, including their tapered subtypes, start with SweptArea.
        if (item.Type.ToUpperInvariant() is not ("IFCEXTRUDEDAREASOLID" or "IFCEXTRUDEDAREASOLIDTAPERED"
            or "IFCREVOLVEDAREASOLID" or "IFCREVOLVEDAREASOLIDTAPERED") || item.GetRef(0) is not int profileId)
            return warning;

        warning = warning with { SweptProfileId = profileId };
        string? profileType = step.Find(profileId)?.Type.ToUpperInvariant();
        if (profileType is null) return warning;

        // Include profile definitions from IFC2x3, IFC4 and IFC4.3 even if the mesher cannot read them.
        return profileType is "IFCPROFILEDEF" or "IFCPARAMETERIZEDPROFILEDEF"
            or "IFCARBITRARYCLOSEDPROFILEDEF" or "IFCARBITRARYOPENPROFILEDEF" or "IFCARBITRARYPROFILEDEFWITHVOIDS"
            or "IFCASYMMETRICISHAPEPROFILEDEF" or "IFCCENTERLINEPROFILEDEF" or "IFCCOMPOSITEPROFILEDEF"
            or "IFCCIRCLEPROFILEDEF" or "IFCCIRCLEHOLLOWPROFILEDEF" or "IFCELLIPSEPROFILEDEF"
            or "IFCCRANERAILASHAPEPROFILEDEF" or "IFCCRANERAILFSHAPEPROFILEDEF" or "IFCCSHAPEPROFILEDEF"
            or "IFCDERIVEDPROFILEDEF" or "IFCMIRROREDPROFILEDEF" or "IFCOPENCROSSPROFILEDEF"
            or "IFCISHAPEPROFILEDEF" or "IFCLSHAPEPROFILEDEF" or "IFCTSHAPEPROFILEDEF"
            or "IFCUSHAPEPROFILEDEF" or "IFCZSHAPEPROFILEDEF"
            or "IFCRECTANGLEPROFILEDEF" or "IFCRECTANGLEHOLLOWPROFILEDEF" or "IFCROUNDEDRECTANGLEPROFILEDEF"
            or "IFCTRAPEZIUMPROFILEDEF"
            ? warning with { SweptProfileType = profileType }
            : warning with { HasInvalidSweptProfileReference = true };
    }

    /// <summary>Reads one representation item in representation or world coordinates.</summary>
    private static IfcMesh? ParseRepresentationItem(
        GeometryReadContext ctx,
        StepEntity itemEnt,
        string meshName,
        GeometryPlacementPath placementPath,
        ref IfcMaterial? material,
        out ParametricBody? parametric,
        out bool incomplete,
        out bool inWorldFrame,
        out IfcMesh? hiddenArea)
    {
        parametric = null;
        incomplete = false;
        inWorldFrame = false;
        hiddenArea = null;
        var step = ctx.Step;

        // Tapered revolutions keep local vertices until all ordinary placements are composed.
        if (IsTaperedRevolution(itemEnt))
        {
            inWorldFrame = true;
            return ParseTaperedRevolution(ctx, itemEnt, meshName, placementPath, composePlacement: true);
        }

        // A/B. Meshes (Brep / TriangulatedFaceSet / surface models)
        var mesh = ParseMeshEntity(ctx, itemEnt, meshName, placementPath, ref incomplete);
        // A terrain network keeps its hidden triangles even when nothing else of it could be read.
        hiddenArea = ctx.HiddenTerrainAreas.GetValueOrDefault(itemEnt.Id);
        if (mesh is not null) return mesh;

        // Import composite extrusions as disconnected mesh components, not a single parametric loop.
        if (itemEnt.Type.Equals("IFCEXTRUDEDAREASOLID", StringComparison.OrdinalIgnoreCase) &&
            step.Find(itemEnt.GetRef(0)) is { } composite &&
            composite.Type.Equals("IFCCOMPOSITEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
            return ParseCompositeExtrusion(ctx, itemEnt, composite, meshName, placementPath, out inWorldFrame);

        // C/D. IFCEXTRUDEDAREASOLID / IFCREVOLVEDAREASOLID: meshed in the product's frame when the product is being read.
        bool composed = UsesComposedMirroredSectionExtrusion(step, itemEnt);
        if (composed) placementPath.MarkInstanceDependent();
        // A product Body with several items composes every sweep with the rounding residual of its origin,
        // so that the items meet at the same coordinates. Rounding noise below 1e-9 is ignored.
        bool residualProduct = placementPath.ProductPlacement is not null && placementPath.ComposeProductSweeps &&
            placementPath.OriginError.Length > 1e-9;
        var swept = ParseSweptSolid(ctx, itemEnt, meshName, out var extruded, out var revolved,
            placementPath.ProductPlacement, !composed && placementPath.Enclosing is not null ? placementPath : null,
            composed || residualProduct ? placementPath.ComposedFrame : null);
        if (swept is not null)
        {
            inWorldFrame = composed || placementPath.ProductPlacement is not null;
            if (extruded is not null || revolved is not null)
                parametric = new ParametricBody(extruded, revolved, null, RefinableSweep:
                    revolved is not null || extruded is not null && UsesExtrusionSegments(extruded.Profile) ? itemEnt : null);
            return swept;
        }

        // E. IFCBOOLEANRESULT / IFCBOOLEANCLIPPINGRESULT
        if (IsBooleanEntity(itemEnt))
        {
            var anchor = FindBooleanLocalSectionOrigin(ctx, itemEnt, placementPath, [], [], []);
            // A disjoint union can drop every datum component. Tapered
            // results still need an explicit final placement and validation.
            bool containsTaper = BooleanContainsTaper(ctx, itemEnt);
            if (anchor is null && containsTaper)
                anchor = IfcVector3.Zero;
            BooleanRebase? rebase = anchor is { } datum ? RebaseBoolean(placementPath, datum) : null;
            var remaining = rebase?.Remaining ?? placementPath;
            // Operands are evaluated before product placement. A discarded cutter need
            // not be representable in the final product frame; only the result must be.
            var evaluationPath = rebase is null ? remaining :
                new GeometryPlacementPath(IfcTransform.Identity, IfcTransform.Identity, null) { BooleanResultPlacement = remaining, ValidateTaperExportOperands = containsTaper };
            int previousRejections = evaluationPath.PlacementRejections;
            int previousSeams = evaluationPath.DeferredTaperSeams.Count;
            var boolRes = ParseBooleanResult(ctx, itemEnt, [], evaluationPath, rebase?.Translation, ref incomplete);
            var deferredSeams = evaluationPath.DeferredTaperSeams.Skip(previousSeams).ToArray();
            evaluationPath.DeferredTaperSeams.RemoveRange(previousSeams, deferredSeams.Length);
            if (evaluationPath.PlacementRejections != previousRejections)
            {
                // A collapsed operand makes the Boolean unsupported. It is not an empty cutter.
                var (id, kind) = evaluationPath.LastPlacementRejection;
                ctx.SkipReasons[itemEnt.Id] = string.Create(CultureInfo.InvariantCulture,
                    $"{kind} operand #{id} collapsed or lost precision after placement");
                return null;
            }
            if (itemEnt.GetRef(1) is int firstOperand)
                material ??= ctx.GeomToMaterialMap.GetValueOrDefault(firstOperand);
            bool unevaluated = false;
            var booleanMesh = boolRes.ToMesh(meshName, ctx.ChargeVertices, warning =>
            {
                unevaluated = true;
                ctx.BooleanWarnings.Add(warning);
            }, allowEmptyBoundedClip: evaluationPath.HasRebasedTaper);
            boolRes.LostOperandsOnImport = incomplete;
            // Only the evaluated local mesh can prove an end seam was removed.
            // A bounding-box separation is conservative, including the side faces
            // incident on the two original caps. Do not serialize an unsafe operand.
            bool removedSeams = deferredSeams.Length != 0 && !unevaluated && !incomplete && boolRes.HasRequiredOperands() &&
                (booleanMesh.TriangleCount == 0 || deferredSeams.All(seam =>
                    AreSeparated(seam, booleanMesh.BoundingBox, IfcVector3.Zero)));
            if (deferredSeams.Length != 0 && !removedSeams)
                return RejectGeometryItem(ctx, itemEnt, "the tapered revolution operand seam collapsed or could not be separated from the Boolean result after placement");
            // A locally degenerate triangulation must not exempt a nonempty
            // tapered Boolean from the placement checks. Repair only bounded
            // collinear slivers; otherwise report the unsupported result.
            bool repairedSlivers = false;
            if (evaluationPath.HasRebasedTaper && booleanMesh.TriangleCount > 0 &&
                !SweepSurvivesPlacement(booleanMesh, null))
            {
                if (RetriangulatePlacedBooleanSlivers(booleanMesh, booleanMesh, IfcTransform.Identity) is not { } repairedLocal)
                    return RejectGeometryItem(ctx, itemEnt, "the local tapered Boolean result has degenerate faces that cannot be safely repaired");
                booleanMesh = repairedLocal;
                repairedSlivers = true;
            }
            var placedBoolean = rebase is null ? booleanMesh : remaining.Origin.ApplyTo(booleanMesh);
            var referenceWinding = placedBoolean.Indices;
            // Boolean tessellation can introduce tiny edges at cut/facet intersections.
            // Their relative roundoff at site coordinates is not evidence of a lost solid.
            bool localSolid = rebase is not null && SweepSurvivesPlacement(booleanMesh, null);
            if (removedSeams && booleanMesh.TriangleCount > 0 && (!localSolid ||
                IfcMeshTopology.GetParts(booleanMesh.Vertices.Count, booleanMesh.Indices).Any(part => !part.Closed)))
                return RejectGeometryItem(ctx, itemEnt, "the Boolean result after removing the tapered seam is not a closed solid");
            if (localSolid && !SweepSurvivesPlacement(placedBoolean, null))
            {
                if (!evaluationPath.HasRebasedTaper ||
                    RetriangulatePlacedBooleanSlivers(booleanMesh, placedBoolean, remaining.Origin) is not { } repaired)
                    return RejectGeometryItem(ctx, itemEnt, "the Boolean result collapsed or lost precision after placement");
                placedBoolean = repaired;
                repairedSlivers = true;
            }
            if (evaluationPath.HasRebasedTaper && localSolid &&
                !BooleanPlacementPreservesVolume(booleanMesh, placedBoolean, referenceWinding, remaining.Origin))
                return RejectGeometryItem(ctx, itemEnt, "the Boolean result changed volume materially after placement");
            if (evaluationPath.HasRebasedTaper && localSolid)
            {
                var separation = CheckBooleanComponentSeparation(booleanMesh, placedBoolean, referenceWinding, remaining.Origin);
                if (separation == BooleanSeparation.Lost)
                    return RejectGeometryItem(ctx, itemEnt, "the Boolean result lost separation between components after placement");
                if (separation == BooleanSeparation.BudgetExceeded)
                    return RejectGeometryItem(ctx, itemEnt, "the Boolean result exceeded the component separation check budget after placement");
            }
            // An unevaluated operation leaves an operand that is not the solid the IFC describes,
            // including an open intermediate that a parent Boolean cannot combine. Report the item.
            if (evaluationPath.HasRebasedTaper && unevaluated)
                return RejectGeometryItem(ctx, itemEnt, "the tapered Boolean has an operand that could not be evaluated as a closed solid");
            // Re-evaluating a saved tessellated taper against a half-space
            // can change BSP triangulation or move its plane. Preserve the
            // successfully evaluated closed result rather than a different tree.
            // Every shell must be a closed exterior. Edge pairing alone also accepts an
            // inward-facing shell, which is a void and not a standalone solid.
            bool closedBoolean = placedBoolean.TriangleCount > 0 && localSolid && HasOnlyClosedOutwardParts(placedBoolean);
            bool unsafeTaperOperand = evaluationPath.UnsafeTaperExportOperand;
            if (unsafeTaperOperand && (unevaluated || incomplete || !boolRes.HasRequiredOperands() ||
                (placedBoolean.TriangleCount > 0 && !closedBoolean)))
                return RejectGeometryItem(ctx, itemEnt, "the tapered Boolean has an unsafe export operand and no closed evaluated result");
            // A half-space clip alone does not make the export unsafe. Write the evaluated
            // mesh when it is a closed solid; otherwise keep the Boolean tree as for other operands.
            bool halfSpaceClip = !unsafeTaperOperand && evaluationPath.HasRebasedTaper && HasBooleanHalfSpace(boolRes);
            bool evaluatedClip = halfSpaceClip && !unevaluated && !incomplete && boolRes.HasRequiredOperands();
            // A polygonal bounded half-space cannot be written in the Boolean tree, so its
            // evaluated mesh is the export. A verified empty result has no geometry to write.
            bool boundedClip = halfSpaceClip && HasBoundedBooleanHalfSpace(boolRes);
            if (boundedClip && !(evaluatedClip && (closedBoolean || placedBoolean.TriangleCount == 0)))
                return RejectGeometryItem(ctx, itemEnt, "the tapered Boolean with a polygonal bounded half-space has no closed or empty evaluated result");
            bool halfSpaceMeshExport = evaluatedClip && (boundedClip || closedBoolean);
            inWorldFrame = rebase is not null;
            // A removed operand may not be representable in the written IFC. Keep normal
            // Boolean trees parametric, but write the evaluated mesh for a reduced tree
            // or repaired triangulation.
            parametric = new ParametricBody(null, null, boolRes, rebase?.Remaining.Origin,
                WriteBooleanAsMesh: unsafeTaperOperand || halfSpaceMeshExport || removedSeams || repairedSlivers || (boolRes.HasReducedOperands && !unevaluated && !incomplete && boolRes.HasRequiredOperands()));
            // A missing operand can leave a preview without raising an evaluation warning. It makes the body
            // incomplete, so a complete Body-FallBack can take its place. A failed evaluation alone does not.
            incomplete |= !boolRes.HasRequiredOperands();
            // Keep the preview status even when a multi-item body or map drops the Boolean tree.
            if (ctx.ItemLog is { } log && (incomplete || unevaluated ||
                !parametric.Value.WriteBooleanAsMesh && boolRes.HasCurvedOperand))
                log.HasBooleanPreview = true;
            return placedBoolean;
        }

        // F. IFCMAPPEDITEM: MappingTarget * MappingOrigin * mapped representation.
        if (itemEnt.Type.Equals("IFCMAPPEDITEM", StringComparison.OrdinalIgnoreCase))
        {
            int? mapId = itemEnt.GetRef(0);
            if (!mapId.HasValue)
            {
                ctx.SkipReasons[itemEnt.Id] = "the item has no mapping source";
                return null;
            }

            var target = ParseCartesianTransformationOperator(step, itemEnt.GetRef(1));
            var (mapMesh, mapMaterial, mapIncomplete, mapInWorldFrame, mapHidden) = ParseMappedRepresentation(ctx, mapId.Value, meshName, target, placementPath);
            incomplete = mapIncomplete;
            material ??= mapMaterial;
            hiddenArea = mapInWorldFrame || mapHidden is null ? mapHidden : target.ApplyTo(mapHidden);
            if (mapMesh is null)
            {
                ctx.SkipReasons[itemEnt.Id] = string.Create(CultureInfo.InvariantCulture,
                    $"the representation map #{mapId.Value} is missing, not an IfcRepresentationMap, or has no readable items");
                return null;
            }
            inWorldFrame = mapInWorldFrame;
            return mapInWorldFrame ? mapMesh : target.ApplyTo(mapMesh);
        }

        return null;
    }

    private static bool IsAsymmetricExtrusion(StepFile step, StepEntity item) =>
        item.Type.Equals("IFCEXTRUDEDAREASOLID", StringComparison.OrdinalIgnoreCase) &&
        step.Find(item.GetRef(0)) is { } profile && profile.Type.Equals("IFCASYMMETRICISHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase);

    private static bool IsMirroredProfileExtrusion(StepFile step, StepEntity item) =>
        item.Type.Equals("IFCEXTRUDEDAREASOLID", StringComparison.OrdinalIgnoreCase) &&
        step.Find(item.GetRef(0)) is { } profile && IsMirroredProfileDefinition(profile);

    private static bool IsSharpMirroredAngleOrTeeSweep(StepFile step, StepEntity item)
    {
        if (!item.Type.Equals("IFCEXTRUDEDAREASOLID", StringComparison.OrdinalIgnoreCase) ||
            step.Find(item.GetRef(0)) is not { } profile || !IsMirroredProfileDefinition(profile) ||
            step.Find(profile.GetRef(2)) is not { } parent)
            return false;

        int radius = parent.Type.ToUpperInvariant() switch
        {
            "IFCTSHAPEPROFILEDEF" => 7,
            "IFCLSHAPEPROFILEDEF" => 6,
            _ => -1,
        };
        return radius >= 0 && (parent.IsNullParameter(radius) || parent.GetTokenReal(radius) == 0);
    }

    private static bool UsesComposedMirroredSectionExtrusion(StepFile step, StepEntity item) =>
        item.Type.Equals("IFCEXTRUDEDAREASOLID", StringComparison.OrdinalIgnoreCase) &&
        step.Find(item.GetRef(0)) is { } profile && UsesComposedMirroredSectionFrame(step, profile);

    /// <summary>
    /// Meshes a swept solid and returns its parametric form only when the public solid can reproduce that geometry.
    /// The mesh is in representation coordinates, or in the product's when <paramref name="product"/> is given.
    /// </summary>
    /// <param name="ctx">The STEP file, geometry budgets and project units.</param>
    /// <param name="ent">The IfcExtrudedAreaSolid or IfcRevolvedAreaSolid entity.</param>
    /// <param name="meshName">The name given to the returned mesh.</param>
    /// <param name="extruded">The equivalent parametric extrusion, in representation coordinates, if any.</param>
    /// <param name="revolved">The equivalent parametric revolution, in representation coordinates, if any.</param>
    /// <param name="product">The product placement to compose before any vertex is formed, or null to stay in representation coordinates.</param>
    /// <param name="uncomposedPlacement">Enclosing placement applied after meshing inside a map or Boolean.</param>
    /// <param name="composedFrame">Enclosing frame used before forming local mirrored section vertices.</param>
    /// <param name="reportPrecisionLoss">Reports a material edge change while forming vertices in a temporary Boolean datum.</param>
    private static IfcMesh? ParseSweptSolid(
        GeometryReadContext ctx,
        StepEntity ent,
        string meshName,
        out IfcExtrudedAreaSolid? extruded,
        out IfcRevolvedAreaSolid? revolved,
        IfcTransform? product = null,
        GeometryPlacementPath? uncomposedPlacement = null,
        GeometryFrame? composedFrame = null, Action? reportPrecisionLoss = null, bool refineSweep = false)
    {
        extruded = null;
        revolved = null;
        bool isExtruded = ent.Type.Equals("IFCEXTRUDEDAREASOLID", StringComparison.OrdinalIgnoreCase);
        if (!isExtruded && !ent.Type.Equals("IFCREVOLVEDAREASOLID", StringComparison.OrdinalIgnoreCase)) return null;

        var step = ctx.Step;
        var profileEntity = step.Find(ent.GetRef(0));
        bool mirrored = profileEntity is not null && IsMirroredProfileDefinition(profileEntity);
        bool composedMirroredSection = mirrored && UsesComposedMirroredSectionFrame(step, profileEntity!);
        IfcProfileDef? profile;
        IfcTransform profileRotation;
        if (mirrored)
        {
            // Only the untapered extrusion path supports the implicit mirror operator.
            if (!isExtruded || !HasValidMirroredExtrusion(step, ent))
                return null;
            string name = profileEntity!.GetString(1) ?? "Profile";
            if (composedMirroredSection)
            {
                if (ReadMirroredLocalSection(ctx, profileEntity) is not { } section)
                    return null;
                // Keep the corners local. The frame includes a reflection, so the simplified
                // solid cannot represent it; the mesh path composes it with the actual sweep frame.
                profile = new IfcArbitraryClosedProfileDef(section.Outer, name);
                profileRotation = section.Frame;
            }
            else
            {
                profileRotation = IfcTransform.Identity;
                profile = ParseDerivedOrMirroredProfile(ctx, profileEntity, name);
            }
        }
        else
        {
            profile = isExtruded
                ? ParseMaterialLinkedProfile(ctx, ent.GetRef(0), out profileRotation)
                : ParseProfile(ctx, ent.GetRef(0), out profileRotation);
        }
        if (profile is null) return null;

        var sweepPlacement = composedMirroredSection
            ? ReadComposedMirroredSectionSweepPlacement(step, StepEntity.ParseRef(ent.GetToken(1)))
            : ParseAxis2Placement(step, ent.GetRef(1));
        if (sweepPlacement is not { } position) return null;
        var productFrame = product ?? IfcTransform.Identity;
        int segments = refineSweep ? IfcGeometryScaling.ConvertedSweepSegments : IfcGeometryScaling.BaseProfileSegments;
        int radialSegments = refineSweep ? IfcGeometryScaling.ConvertedSweepSegments : IfcGeometryScaling.BaseRevolutionSegments;
        if (refineSweep)
        {
            // The eligible extrusions have two rings of the same boundary. A revolution has
            // at most one vertex per point per ring, including the end ring of a partial turn.
            if (isExtruded && !UsesExtrusionSegments(profile)) return null;
            long upperBound = (isExtruded ? 2L : radialSegments + 1L) * profile.GetLocalBoundaryPoints(segments).Count;
            if (!ctx.CanMaterialiseVertices(upperBound)) return null;
        }
        if (isExtruded)
        {
            double depth = ent.GetTokenReal(3) ?? 0.0;
            var direction = ParseOptionalDirection(step, ent.GetRef(2)) ?? IfcVector3.UnitZ;
            // A residual-compensated product frame must also reach the untransformed fast path.
            if (direction == IfcVector3.UnitZ && profileRotation.IsIdentity && composedFrame is null)
            {
                var solid = new IfcExtrudedAreaSolid(profile, depth, position.Origin, position.Z);
                var frame = solid.GetProfileFrame();
                if ((frame.X - position.X).Length <= 1e-9 && (frame.Y - position.Y).Length <= 1e-9)
                {
                    var mesh = CheckWrappedExtrusion(solid.ToMesh(segments, meshName, productFrame, reportPrecisionLoss));
                    if (mesh is not null)
                    {
                        if (profileEntity is not null) profile.SourceProfile = (ctx.ProfileSource, profileEntity.Id);
                        extruded = solid;
                    }
                    return mesh;
                }
            }

            // IFC keeps the profile in the XY plane of Position. Sweep along local Z, then shear Z onto ExtrudedDirection.
            var shear = new IfcTransform(IfcVector3.UnitX, IfcVector3.UnitY, direction, IfcVector3.Zero);
            var precisionFrame = composedFrame ?? (reportPrecisionLoss is not null ? new GeometryFrame(productFrame) : null);
            var composedPlacement = precisionFrame?.Append(position).Append(shear).Append(profileRotation);
            var meshFrame = composedPlacement?.Frame ?? productFrame.Multiply(position).Multiply(shear).Multiply(profileRotation);
            var meshError = composedPlacement?.OriginError ?? IfcVector3.Zero;
            var extrusion = new IfcExtrudedAreaSolid(profile, depth).ToMesh(segments, meshName, meshFrame, reportPrecisionLoss, meshError);
            if (reportPrecisionLoss is not null && composedPlacement is { } exact &&
                !IfcExtrudedAreaSolid.PreservesTranslationOffset(extrusion,
                    IfcExtrudedAreaSolid.TranslationRoundoff(exact.Frame.Origin, exact.OriginError, exact.Transform.Origin)))
                reportPrecisionLoss();
            return CheckWrappedExtrusion(extrusion);
        }

        double angle = ent.GetReal(3) is double fileAngle ? fileAngle * ctx.RadiansPerAngleUnit : Math.Tau;
        var axis = ParseAxis1Placement(step, ent.GetRef(2));
        if (profile.HasVoids) return null;
        if (position.IsTranslationOnly && profileRotation.IsIdentity)
        {
            axis.Location += position.Origin;
            revolved = new IfcRevolvedAreaSolid(profile, angle, position.Origin, axis);
            return PlaceRevolution(revolved.ToMesh(segments, radialSegments, meshName));
        }

        if (!profileRotation.IsIdentity)
            profile = new IfcArbitraryClosedProfileDef(profile.GetBoundaryPoints().Select(profileRotation.Apply), profile.ProfileName);
        return PlaceRevolution(position.ApplyTo(new IfcRevolvedAreaSolid(profile, angle, IfcVector3.Zero, axis).ToMesh(segments, radialSegments, meshName)));

        IfcMesh PlaceRevolution(IfcMesh mesh)
        {
            var placed = productFrame.ApplyTo(mesh);
            if (reportPrecisionLoss is not null &&
                !IfcExtrudedAreaSolid.TranslationPreservesEdges(placed.Vertices, mesh.Indices, i => mesh.Vertices[i], origin: productFrame.Origin))
                reportPrecisionLoss();
            return placed;
        }

        IfcMesh? CheckWrappedExtrusion(IfcMesh mesh)
        {
            if (!mirrored && (profile is not IfcAsymmetricIShapeProfileDef || uncomposedPlacement is null)) return mesh;
            // Validate the actual materialised mesh and any transforms still to be applied.
            uncomposedPlacement?.MarkInstanceDependent();
            if (SweepSurvivesPlacement(mesh, uncomposedPlacement)) return mesh;
            ctx.ChargeVertices(mesh.Vertices.Count);
            string kind = mirrored
                ? IsMirroredAngleDefinition(step, profileEntity!) ? "mirrored angle extrusion"
                    : IsMirroredZedDefinition(step, profileEntity!) ? "mirrored Z-section extrusion"
                    : IsMirroredLippedChannelDefinition(step, profileEntity!) ? "mirrored C-section extrusion"
                    : IsMirroredTeeDefinition(step, profileEntity!) ? "mirrored T-section extrusion"
                    : IsMirroredRectangleDefinition(step, profileEntity!) ? "mirrored rectangle extrusion"
                    : IsMirroredTrapeziumDefinition(step, profileEntity!) ? "mirrored trapezium extrusion"
                    : IsMirroredISectionDefinition(step, profileEntity!) ? "mirrored I-section extrusion" : "mirrored channel extrusion"
                : "asymmetric I-section extrusion";
            uncomposedPlacement?.RejectPlacedOperand(ent.Id, kind);
            return RejectGeometryItem(ctx, ent, $"the {kind} collapsed before or after placement (degenerate triangles or no finite volume)");
        }
    }

    private static void ReportConstituentShapeAspectLoss(GeometryReadContext geometry, IfcSchema schema,
        Dictionary<int, IfcElement> elements)
    {
        var step = geometry.Step;
        var aspects = step.IndexedOfType("IFCSHAPEASPECT")
            .Select(aspect => (aspect.Id, Owner: step.Find(StepEntity.ParseRef(aspect.GetToken(4))), Name: aspect.GetTokenString(1)))
            .Where(aspect => aspect.Owner is not null && !string.IsNullOrEmpty(aspect.Name)).ToArray();
        if (aspects.Length == 0) return;

        var byOwner = aspects.ToLookup(aspect => aspect.Owner!.Id);
        bool hasMappedAspects = aspects.Any(aspect => aspect.Owner!.Type.Equals("IFCREPRESENTATIONMAP", StringComparison.OrdinalIgnoreCase));
        var namesBySet = new Dictionary<IfcMaterialConstituentSet, HashSet<string>>();
        var visitedMaps = new HashSet<(int, IfcMaterialConstituentSet)>();
        var matchedAspects = new HashSet<int>();
        var pendingMaps = new Stack<int>();
        foreach (var (id, element) in elements)
        {
            if (element.GetActiveMaterialConstituentSet(schema) is not { } set ||
                step.Find(id) is not { } product ||
                step.Find(StepEntity.ParseRef(product.GetToken(6))) is not { } shape ||
                !shape.Type.Equals("IFCPRODUCTDEFINITIONSHAPE", StringComparison.OrdinalIgnoreCase)) continue;

            if (!namesBySet.TryGetValue(set, out var names))
            {
                names = set.Constituents.Select(member => member.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
                namesBySet.Add(set, names);
            }
            if (names.Count == 0) continue;
            MatchAspects(shape.Id, names);
            if (!hasMappedAspects) continue;

            // Check each map against the effective set of an occurrence that actually instantiates it.
            foreach (int representationId in shape.GetTokenRefList(2)) QueueMaps(representationId);
            while (pendingMaps.TryPop(out int mapId))
            {
                if (!visitedMaps.Add((mapId, set)) || step.Find(mapId) is not { } map ||
                    !map.Type.Equals("IFCREPRESENTATIONMAP", StringComparison.OrdinalIgnoreCase)) continue;

                MatchAspects(mapId, names);
                if (StepEntity.ParseRef(map.GetToken(1)) is int representationId) QueueMaps(representationId);
            }
        }

        foreach (var aspect in aspects)
            if (matchedAspects.Contains(aspect.Id))
                geometry.GeometryWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"IFCSHAPEASPECT #{aspect.Id} '{aspect.Name}': the named shape group is not retained; material constituent export preserves the material inventory only, not links to body parts."));

        void MatchAspects(int owner, HashSet<string> names)
        {
            foreach (var aspect in byOwner[owner])
                if (names.Contains(aspect.Name!)) matchedAspects.Add(aspect.Id);
        }

        void QueueMaps(int representationId)
        {
            if (step.Find(representationId) is not { } representation) return;
            foreach (int itemId in representation.GetTokenRefList(3))
                if (step.Find(itemId) is { } item && item.Type.Equals("IFCMAPPEDITEM", StringComparison.OrdinalIgnoreCase) &&
                    StepEntity.ParseRef(item.GetToken(0)) is int mapId) pendingMaps.Push(mapId);
        }
    }

    private static bool UsesExtrusionSegments(IfcProfileDef profile) => profile is
        IfcCircleProfileDef or IfcEllipseProfileDef or IfcRoundedRectangleProfileDef or
        IfcAsymmetricIShapeProfileDef { HasFillets: true } or IfcIShapeProfileDef { FilletRadius: > 0 } or
        IfcLShapeProfileDef { FilletRadius: > 0 } or IfcUShapeProfileDef { FilletRadius: > 0 } or
        IfcTShapeProfileDef { FilletRadius: > 0 } or IfcZShapeProfileDef { FilletRadius: > 0 };

    /// <summary>Reads an IfcRepresentationMap once, in the coordinates of the mapping (MappingOrigin applied).</summary>
    /// <remarks>
    /// Ordinary maps reuse the source mesh and log. Swept disks, scaled voided tapers and asymmetric I-section extrusions are
    /// validated per placement, since a rejection depends on the actual instance coordinates.
    /// A swept disk's unplaced source mesh is cached separately.
    /// </remarks>
    private static (IfcMesh? Mesh, IfcMaterial? Material, bool Incomplete, bool InWorldFrame, IfcMesh? HiddenArea) ParseMappedRepresentation(
        GeometryReadContext ctx, int mapId, string meshName, IfcTransform target, GeometryPlacementPath enclosing)
    {
        if (ctx.MappedRepresentations.TryGetValue(mapId, out var cached))
        {
            ctx.ItemLog?.Add(cached.Log);
            return (cached.Mesh, cached.Material, cached.Incomplete, false, cached.HiddenArea);
        }

        var mapEnt = ctx.Step.Find(mapId);
        if (mapEnt is null || !mapEnt.Type.Equals("IFCREPRESENTATIONMAP", StringComparison.OrdinalIgnoreCase))
        {
            return (null, null, true, false, null);
        }

        if (ctx.MapsInProgress.Count >= MaxMappingDepth)
        {
            throw new InvalidDataException($"IFC representation map #{mapId} is nested more than {MaxMappingDepth} levels deep.");
        }

        if (!ctx.MapsInProgress.Add(mapId))
        {
            throw new InvalidDataException($"IFC representation map #{mapId} maps itself (IfcMappedItem cycle).");
        }

        IfcMaterial? material = null;
        var outerLog = ctx.ItemLog;
        var mapLog = ctx.ItemLog = new ItemImportLog();
        var origin = ParseAxis2Placement(ctx.Step, mapEnt.GetRef(0));
        var placementPath = new GeometryPlacementPath(origin, target, enclosing);
        var staticItems = ctx.PlacementDependentMapStaticItems.GetValueOrDefault(mapId) ?? [];
        var mesh = ParseRepresentationItems(ctx, ctx.Step.Find(mapEnt.GetRef(1)), meshName, placementPath,
            ref material, out _, out _, out bool incomplete, out bool inWorldFrame, out var hiddenArea, staticItems);
        ctx.ItemLog = outerLog;
        outerLog?.Add(mapLog);
        var placed = mesh is null || inWorldFrame ? mesh : origin.ApplyTo(mesh);
        var placedHidden = hiddenArea is null || inWorldFrame ? hiddenArea : origin.ApplyTo(hiddenArea);

        ctx.MapsInProgress.Remove(mapId);
        if (!placementPath.RequiresInstanceValidation)
            ctx.MappedRepresentations[mapId] = (placed, material, incomplete, mapLog, placedHidden);
        else if (staticItems.Count > 0)
            ctx.PlacementDependentMapStaticItems[mapId] = staticItems;
        return (placed, material, incomplete, inWorldFrame, placedHidden);
    }

    // The writer puts every product at the world origin. An offset stays meaningful only if its layers lie on the same planes there.
    private static bool KeepsLayerPlanes(GeometryReadContext ctx, StepEntity? element, IfcMesh? body, IfcMaterialLayerSetUsage usage)
    {
        string direction = usage.LayerSetDirection;
        int? placementId = element?.GetTokenRef(5);
        if (direction is not (".AXIS1." or ".AXIS2." or ".AXIS3.") ||
            LocalFrame(ctx, placementId) is not { } frame) return false;
        var (axis, world) = Axes(direction);
        var tilt = world - axis;
        double originOffset = Math.Abs(IfcVector3.Dot(frame.Origin, world));
        if (!(tilt.Length <= 1e-9 && originOffset <= 1e-6)) return false;
        // Turning about the stack axis can still reverse or rotate a layer's edge offsets.
        foreach (var layer in usage.ForLayerSet.Layers)
        {
            if (layer.EdgeOffsets is not { } offsets || (offsets.Start == 0 && offsets.End == 0)) continue;
            var (edgeAxis, worldEdgeAxis) = Axes(offsets.Direction);
            if (!((edgeAxis - worldEdgeAxis).Length <= 1e-9)) return false;
        }
        // The offset is measured from the element's reference line, which a wall can give as its Axis representation.
        var curves = ReadShapeAxes(ctx, element?.GetTokenRef(6), out bool hasAxis);
        if (!hasAxis)
        {
            if (tilt == IfcVector3.Zero) return true;
            if (body is not { BoundingBox: { IsEmpty: false } bounds }) return false;
            // Bound the difference between the old and new signed plane coordinates over the world-space body.
            var min = bounds.Min - frame.Origin;
            var max = bounds.Max - frame.Origin;
            return originOffset + Math.Abs(tilt.X) * Math.Max(Math.Abs(min.X), Math.Abs(max.X))
                                + Math.Abs(tilt.Y) * Math.Max(Math.Abs(min.Y), Math.Abs(max.Y))
                                + Math.Abs(tilt.Z) * Math.Max(Math.Abs(min.Z), Math.Abs(max.Z)) <= 1e-6;
        }
        if (curves is not { Count: > 0 }) return false;
        // A rotation below the angular tolerance still moves a distant reference point off the written plane.
        if (ResolveObjectPlacement(ctx, placementId) is not { } placement) return false;
        foreach (var curve in curves)
            foreach (var point in curve)
                if (!(Math.Abs(IfcVector3.Dot(placement.Apply(point), world)) <= 1e-6)) return false;
        return true;

        (IfcVector3 Local, IfcVector3 World) Axes(string axisDirection) => axisDirection switch
        {
            ".AXIS1." => (frame.X, IfcVector3.UnitX),
            ".AXIS3." => (frame.Z, IfcVector3.UnitZ),
            _ => (frame.Y, IfcVector3.UnitY),
        };
    }

    // The most points an Axis is inspected with; a longer one stays unknown.
    private const int MaxAxisPoints = 65536;

    private static List<List<IfcVector3>>? ReadShapeAxes(GeometryReadContext ctx, int? shapeId, out bool hasAxis)
    {
        if (shapeId is int id && ctx.ShapeAxes.TryGetValue(id, out var cached))
        {
            hasAxis = cached.HasAxis;
            return cached.Curves;
        }
        var curves = ReadShapeAxesCore(ctx, shapeId, out hasAxis);
        if (shapeId is int key) ctx.ShapeAxes[key] = (hasAxis, curves);
        return curves;
    }

    private static List<List<IfcVector3>>? ReadShapeAxesCore(GeometryReadContext ctx, int? shapeId, out bool hasAxis)
    {
        hasAxis = false;
        if (ctx.Step.Find(shapeId) is not { } shape ||
            !shape.Type.Equals("IFCPRODUCTDEFINITIONSHAPE", StringComparison.OrdinalIgnoreCase)) return null;
        List<List<IfcVector3>>? curves = null;
        int pointCount = 0;
        foreach (int repId in shape.GetRefList(2))
        {
            if (ctx.Step.Find(repId) is not { } rep ||
                !rep.Type.Equals("IFCSHAPEREPRESENTATION", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(rep.GetString(1), "Axis", StringComparison.OrdinalIgnoreCase)) continue;
            hasAxis = true;
            foreach (int itemId in rep.GetRefList(3))
            {
                // An Axis item can be shared by distinct representations and product shapes.
                if (!ctx.AxisCurvePoints.TryGetValue(itemId, out var itemPoints))
                    ctx.AxisCurvePoints[itemId] = itemPoints = ReadCurvePoints(ctx, ctx.Step.Find(itemId));
                if (itemPoints is not { Count: >= 2 } || pointCount + itemPoints.Count > MaxAxisPoints) return null;
                pointCount += itemPoints.Count;
                (curves ??= []).Add(itemPoints);
            }
        }
        return curves;
    }

    private static List<IfcVector3>? ReadCurvePoints(GeometryReadContext ctx, StepEntity? curve)
    {
        if (curve is null) return null;
        if (curve.Type.Equals("IFCPOLYLINE", StringComparison.OrdinalIgnoreCase))
        {
            if (curve.GetToken(0).Count(',') >= MaxAxisPoints || ReadReferenceList(curve, 0) is not { Count: >= 2 } ids) return null;
            var points = new List<IfcVector3>(ids.Count);
            foreach (int id in ids)
            {
                if (!TryReadAxisPoint(ctx.Step.Find(id), out var point)) return null;
                points.Add(point);
            }
            return points;
        }
        if (!curve.Type.Equals("IFCINDEXEDPOLYCURVE", StringComparison.OrdinalIgnoreCase) || ctx.Schema == IfcSchema.Ifc2x3 ||
            ctx.Step.Find(curve.GetRef(0)) is not { } list) return null;
        bool is2D = list.Type.Equals("IFCCARTESIANPOINTLIST2D", StringComparison.OrdinalIgnoreCase);
        if (!is2D && !list.Type.Equals("IFCCARTESIANPOINTLIST3D", StringComparison.OrdinalIgnoreCase)) return null;
        // Bounded before decoding, and not charged to the vertex budget: the bodies are read by now, and a check that only
        // chooses a warning must not fail the import.
        if (list.GetToken(0).Count(',') >= MaxAxisPoints * (is2D ? 2 : 3) ||
            ReadCartesianPointList(ctx, list.Id, is2D, charge: false) is not { Length: >= 2 } coordinates ||
            coordinates.Any(point => point is null)) return null;
        if (curve.IsNullParameter(1)) return coordinates.Select(point => point!.Value).ToList();
        return ReadIndexedLinearCurve(curve, coordinates, maxPoints: MaxAxisPoints);
    }

    private static bool TryReadAxisPoint(StepEntity? point, out IfcVector3 value)
    {
        value = default;
        if (point is null || !point.Type.Equals("IFCCARTESIANPOINT", StringComparison.OrdinalIgnoreCase)) return false;
        var coordinates = ParseStepList(point.GetRaw(0));
        double x = 0, y = 0, z = 0;
        if (coordinates.Count is not (2 or 3) || !TryCoordinate(coordinates[0], out x) || !TryCoordinate(coordinates[1], out y) ||
            (coordinates.Count == 3 && !TryCoordinate(coordinates[2], out z))) return false;
        value = new IfcVector3(x, y, z);
        return true;

        static bool TryCoordinate(string token, out double coordinate) =>
            double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out coordinate) && double.IsFinite(coordinate);
    }

    // A product's local axes, without the import unit scale, and origin in the world. The chain is checked first: a
    // grid or linear placement is not resolved, so its frame is unknown, and so is that of a cycle, which only a
    // body-less product opens with.
    private static IfcTransform? LocalFrame(GeometryReadContext ctx, int? placementId)
    {
        var chain = new HashSet<int>();
        bool local = true;
        for (int? id = placementId; id is int current;)
        {
            if (ctx.LocalPlacementChains.TryGetValue(current, out bool known))
            {
                local = known;
                break;
            }
            if (ctx.Step.Find(current) is not { } entity || !entity.Type.Equals("IFCLOCALPLACEMENT", StringComparison.OrdinalIgnoreCase) ||
                !chain.Add(current))
            {
                local = false;
                break;
            }
            id = entity.GetTokenRef(0);
        }
        foreach (int id in chain) ctx.LocalPlacementChains[id] = local;
        if (!local || ResolveObjectPlacement(ctx, placementId, requireComplete: true) is not { } frame) return null;
        return new IfcTransform(frame.X.Normalized(), frame.Y.Normalized(), frame.Z.Normalized(), frame.Origin);
    }

    /// <summary>Resolves an IfcObjectPlacement (PlacementRelTo chain) into a world transform in model length units.</summary>
    private static IfcTransform? ResolveObjectPlacement(GeometryReadContext ctx, int? placementId, bool requireComplete = false)
        => ResolveObjectPlacement(ctx.Step, ctx.Schema, ctx.Root, ctx.Placements, placementId,
            ctx.OmitUnsupportedPlacements, requireComplete);

    private static IfcTransform? ResolveObjectPlacement(StepFile step, IfcSchema schema, IfcTransform root,
        Dictionary<int, (IfcTransform World, bool Complete)> placements, int? placementId,
        bool omitUnsupportedPlacements, bool requireComplete)
    {
        // Walk up to a resolved or root placement, then compose downwards (iterative: chains may be deep).
        var chain = new List<(int PlacementId, int? AxisId)>();
        var visited = new HashSet<int>();
        var world = root;
        bool complete = true;
        for (int? id = placementId; id.HasValue;)
        {
            if (placements.TryGetValue(id.Value, out var cached))
            {
                if (requireComplete && !cached.Complete) return null;
                (world, complete) = cached;
                break;
            }

            var ent = step.Find(id.Value);
            int? axisId;
            if (ent is not null && ent.Type.Equals("IFCLOCALPLACEMENT", StringComparison.OrdinalIgnoreCase))
            {
                axisId = ent.GetTokenRef(1);
            }
            else if (schema == IfcSchema.Ifc4x3 && ent is not null &&
                ent.Type.Equals("IFCLINEARPLACEMENT", StringComparison.OrdinalIgnoreCase) &&
                step.Find(ent.GetTokenRef(2)) is { } cartesian &&
                cartesian.Type.Equals("IFCAXIS2PLACEMENT3D", StringComparison.OrdinalIgnoreCase) &&
                step.Find(cartesian.GetTokenRef(0)) is { } location &&
                location.Type.Equals("IFCCARTESIANPOINT", StringComparison.OrdinalIgnoreCase))
            {
                // IFC4X3 CartesianPosition is the optional local-coordinate fallback for RelativePlacement.
                // Compose this axis with PlacementRelTo just as for IfcLocalPlacement.
                axisId = cartesian.Id;
            }
            else
            {
                // Curve-only linear and grid placements are still unsupported.
                if (omitUnsupportedPlacements || requireComplete) return null;
                complete = false;
                break;
            }
            if (!visited.Add(id.Value))
            {
                throw new InvalidDataException($"IFC placement #{id.Value} is relative to itself (PlacementRelTo cycle).");
            }

            chain.Add((ent.Id, axisId));
            id = ent.GetTokenRef(0);
        }

        for (int i = chain.Count - 1; i >= 0; i--)
        {
            world = world.Multiply(ParseAxis2Placement(step, chain[i].AxisId, preserveExplicitReference: true));
            placements[chain[i].PlacementId] = (world, complete);
        }
        return world;
    }

    /// <summary>3D geometry context whose WorldCoordinateSystem anchors absolute placements.</summary>
    private static StepEntity? FindModelContext(IEnumerable<StepEntity> contexts)
    {
        StepEntity? fallback = null;
        foreach (var context in contexts)
        {
            if (context.Type != "IFCGEOMETRICREPRESENTATIONCONTEXT"
                || !int.TryParse(context.GetToken(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int dimension)
                || dimension != 3) continue;
            string? type = context.GetTokenString(1);
            if (string.Equals(type, "Model", StringComparison.OrdinalIgnoreCase)) return context;
            if (!string.Equals(type, "Plan", StringComparison.OrdinalIgnoreCase)) fallback ??= context;
        }
        return fallback;
    }

    /// <summary>IfcAxis2Placement3D / IfcAxis2Placement2D as a rigid transform (identity when absent).</summary>
    private static IfcTransform ParseAxis2Placement(StepFile step, int? placementId, bool preserveExplicitReference = false)
    {
        var ent = step.Find(placementId);
        if (ent is null) return IfcTransform.Identity;

        bool is2D = ent.Type.Equals("IFCAXIS2PLACEMENT2D", StringComparison.OrdinalIgnoreCase);
        if (!is2D && !ent.Type.Equals("IFCAXIS2PLACEMENT3D", StringComparison.OrdinalIgnoreCase))
            return IfcTransform.Identity;

        int dimensions = is2D ? 2 : 3;
        var point = step.Find(ent.GetTokenRef(0));
        var location = ReadProfileVector(point, "IFCCARTESIANPOINT", dimensions) ?? ParseCoordinates(point);
        if (is2D)
        {
            var x2 = FirstProjAxis(IfcVector3.UnitZ, ReadDirection(1));
            return new IfcTransform(x2, IfcVector3.Cross(IfcVector3.UnitZ, x2), IfcVector3.UnitZ, location);
        }

        var axis = step.Find(ent.GetTokenRef(1));
        var reference = step.Find(ent.GetTokenRef(2));
        var z = ReadDirection(1) ?? IfcVector3.UnitZ;
        var refDirection = ReadDirection(2);
        var x = preserveExplicitReference && reference is not null
            ? ProjectPlacementReference(z, refDirection, axis, reference)
            : FirstProjAxis(z, refDirection);
        return new IfcTransform(x, IfcVector3.Cross(z, x), z, location);

        IfcVector3? ReadDirection(int index)
        {
            int? id = ent.GetTokenRef(index);
            return ReadCompositeDirection(step, id, dimensions) ?? ParseOptionalDirection(step, id);
        }
    }

    /// <summary>
    /// IfcCartesianTransformationOperator (2D/3D, uniform and non-uniform) as an affine transform.
    /// Y follows Z x X and is reversed when Axis2 points the other way (mirroring).
    /// </summary>
    private static IfcTransform ParseCartesianTransformationOperator(StepFile step, int? operatorId)
    {
        var ent = step.Find(operatorId);
        if (ent is null) return IfcTransform.Identity;

        bool is3D = ent.Type.Contains("3D", StringComparison.OrdinalIgnoreCase);
        bool nonUniform = ent.Type.EndsWith("NONUNIFORM", StringComparison.OrdinalIgnoreCase);
        var axis1 = ParseOptionalDirection(step, ent.GetRef(0));
        var axis2 = ParseOptionalDirection(step, ent.GetRef(1));
        var origin = ParseCoordinates(step.Find(ent.GetRef(2)));
        double scale = ent.GetReal(3) ?? 1.0;

        var z = IfcVector3.UnitZ;
        double scaleY = scale, scaleZ = scale;
        if (is3D)
        {
            z = ParseOptionalDirection(step, ent.GetRef(4)) ?? IfcVector3.UnitZ;
            if (nonUniform)
            {
                scaleY = ent.GetReal(5) ?? scale;
                scaleZ = ent.GetReal(6) ?? scale;
            }
        }
        else if (nonUniform)
        {
            scaleY = ent.GetReal(4) ?? scale;
        }

        var x = FirstProjAxis(z, axis1);
        var y = IfcVector3.Cross(z, x);
        // IfcSecondProjAxis: in 3D an omitted Axis2 is (0,1,0); the side of Z x X it lies on decides mirroring.
        var yReference = axis2 ?? (is3D ? IfcVector3.UnitY : null);
        if (yReference.HasValue && IfcVector3.Dot(yReference.Value, y) < 0) y = -y;
        return new IfcTransform(x * scale, y * scaleY, z * scaleZ, origin);
    }

    /// <summary>IFC IfcFirstProjAxis: the reference direction projected onto the plane normal to <paramref name="z"/>.</summary>
    private static IfcVector3 FirstProjAxis(IfcVector3 z, IfcVector3? reference)
    {
        // Defaulted reference: (1,0,0), or (0,1,0) when Z is (1,0,0). A reference parallel to Z is invalid: use the default.
        var defaultReference = (z - IfcVector3.UnitX).Length < 1e-9 ? IfcVector3.UnitY : IfcVector3.UnitX;
        foreach (var candidate in new[] { reference ?? defaultReference, defaultReference, IfcVector3.UnitY })
        {
            var x = (candidate - (z * IfcVector3.Dot(candidate, z))).Normalized();
            if (x != IfcVector3.Zero) return x;
        }
        return IfcVector3.UnitY;
    }

    private static IfcVector3? ParseOptionalDirection(StepFile step, int? id) =>
        NormalizeDirection(ParseCoordinates(step.Find(id)));

    internal static double ReopenProfileRotation(double angle)
    {
        if (angle == 0) return 0;
        // A STEP profile direction is normalized on read and again by the 2D placement.
        var direction = NormalizeDirection(new(Math.Cos(angle), Math.Sin(angle), 0)) ?? IfcVector3.UnitX;
        var x = direction.Normalized();
        return Math.Atan2(x.Y, x.X);
    }

    private static IfcVector3? NormalizeDirection(IfcVector3 direction)
    {
        double scale = Math.Max(Math.Abs(direction.X), Math.Max(Math.Abs(direction.Y), Math.Abs(direction.Z)));
        if (scale == 0 || !double.IsFinite(scale)) return null;
        // Direction ratios are scale-free, including values too small or large to normalize directly.
        return new IfcVector3(direction.X / scale, direction.Y / scale, direction.Z / scale).Normalized();
    }

    /// <summary>Coordinates of an IfcCartesianPoint or IfcDirection; missing components are 0.</summary>
    private static IfcVector3 ParseCoordinates(StepEntity? ent)
    {
        if (ent is null) return IfcVector3.Zero;
        var list = ent.GetToken(0);
        if (list.Length < 2 || list[0] != '(' || list[^1] != ')') return IfcVector3.Zero;
        var parts = StepEntity.ParseArguments(list[1..^1].ToString());
        double Component(int i) =>
            i < parts.Count && double.TryParse(StepWriter.TrimSeparators(parts[i]), NumberStyles.Float,
                CultureInfo.InvariantCulture, out double v) ? v : 0.0;
        return new IfcVector3(Component(0), Component(1), Component(2));
    }

    private static int WriteLengthUnit(StepWriter w, IfcLengthUnit unit) => unit switch
    {
        IfcLengthUnit.Millimetre => w.Add("IFCSIUNIT", "*,.LENGTHUNIT.,.MILLI.,.METRE."),
        IfcLengthUnit.Metre => w.Add("IFCSIUNIT", "*,.LENGTHUNIT.,$,.METRE."),
        IfcLengthUnit.Foot or IfcLengthUnit.Inch => WriteImperialLengthUnit(w, unit),
        _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, "Unsupported IFC length unit."),
    };

    private static int WriteImperialLengthUnit(StepWriter w, IfcLengthUnit unit)
    {
        int metre = w.Add("IFCSIUNIT", "*,.LENGTHUNIT.,$,.METRE.");
        int dimensions = w.Add("IFCDIMENSIONALEXPONENTS", "1,0,0,0,0,0,0");
        int factor = w.Add("IFCMEASUREWITHUNIT", $"IFCLENGTHMEASURE({StepWriter.Real(unit.MetresPerUnit())}),{StepWriter.Ref(metre)}");
        string name = unit == IfcLengthUnit.Foot ? "FOOT" : "INCH";
        return w.Add("IFCCONVERSIONBASEDUNIT", $"{StepWriter.Ref(dimensions)},.LENGTHUNIT.,'{name}',{StepWriter.Ref(factor)}");
    }

    private static bool IsDegreeFactor(double radiansPerAngleUnit)
    {
        const double radiansPerDegree = Math.PI / 180.0;
        return Math.Abs(radiansPerAngleUnit - radiansPerDegree) <= radiansPerDegree * 1e-6;
    }

    private static int WritePlaneAngleUnit(StepWriter w, IfcPlaneAngleUnit unit)
    {
        int radianId = w.Add("IFCSIUNIT", "*,.PLANEANGLEUNIT.,$,.RADIAN.");
        if (unit == IfcPlaneAngleUnit.Radian) return radianId;
        if (unit != IfcPlaneAngleUnit.Degree)
            throw new ArgumentOutOfRangeException(nameof(unit), unit, "Unsupported IFC plane angle unit.");
        int dimensions = w.Add("IFCDIMENSIONALEXPONENTS", "0,0,0,0,0,0,0");
        int factor = w.Add("IFCMEASUREWITHUNIT", $"IFCPLANEANGLEMEASURE({StepWriter.RealRoundTrip(DegreeInRadians)}),{StepWriter.Ref(radianId)}");
        return w.Add("IFCCONVERSIONBASEDUNIT", $"{StepWriter.Ref(dimensions)},.PLANEANGLEUNIT.,'DEGREE',{StepWriter.Ref(factor)}");
    }

    /// <summary>Metres or radians per project length or plane angle unit. Null when absent or unrecognised.</summary>
    private static double? ParseProjectUnitFactor(StepFile step, StepEntity? assignment, string unitType, out StepEntity? unit)
    {
        unit = FindProjectUnit(step, assignment, unitType);
        return PositiveUnitFactor(step, unit, unitType);
    }

    private static StepEntity? FindProjectUnit(StepFile step, StepEntity? assignment, string unitType) =>
        assignment?.GetTokenRefList(0).Select(id => step.Find(id))
            .FirstOrDefault(u => u is not null && u.GetToken(1).Equals(unitType, StringComparison.OrdinalIgnoreCase));

    private static double? PositiveUnitFactor(StepFile step, StepEntity? unit, string unitType) =>
        ParseUnitFactor(step, unit, unitType, 0) is double value && double.IsFinite(value) && value > 0 ? value : null;

    /// <summary>Factor of a named unit relative to metres, square/cubic metres, kilograms, seconds or radians.</summary>
    private static double? ParseUnitFactor(StepFile step, StepEntity? unit, string unitType, int depth)
    {
        if (unit is null || depth > 8 || !unit.GetToken(1).Equals(unitType, StringComparison.OrdinalIgnoreCase))
            return null;

        if (unit.Type.Equals("IFCSIUNIT", StringComparison.OrdinalIgnoreCase))
        {
            double? factor = ReadSiUnitPrefix(unit, unitType)?.Factor;
            return unitType switch
            {
                ".AREAUNIT." => factor * factor,
                ".VOLUMEUNIT." => factor * factor * factor,
                // The SI unit of mass is the gram with its prefix; the factor is relative to the kilogram
                ".MASSUNIT." => factor * 0.001,
                _ => factor,
            };
        }

        if (unit.Type.Equals("IFCCONVERSIONBASEDUNIT", StringComparison.OrdinalIgnoreCase)
            || unit.Type.Equals("IFCCONVERSIONBASEDUNITWITHOFFSET", StringComparison.OrdinalIgnoreCase) && ReadTokenReal(unit, 4) == 0)
        {
            var measure = step.Find(StepEntity.ParseRef(unit.GetToken(3)));
            if (measure is null || !measure.Type.Equals("IFCMEASUREWITHUNIT", StringComparison.OrdinalIgnoreCase)) return null;
            if (!double.TryParse(ExtractNominalValue(measure.GetToken(0).ToString()), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || !double.IsFinite(value) || value <= 0) return null;
            return value * ParseUnitFactor(step, step.Find(StepEntity.ParseRef(measure.GetToken(1))), unitType, depth + 1);
        }

        return null;
    }

    private static (double Factor, int Exponent)? ReadSiUnitPrefix(StepEntity unit, string unitType)
    {
        string baseUnit = unitType switch
        {
            ".LENGTHUNIT." => ".METRE.",
            ".AREAUNIT." => ".SQUARE_METRE.",
            ".VOLUMEUNIT." => ".CUBIC_METRE.",
            ".MASSUNIT." => ".GRAM.",
            ".TIMEUNIT." => ".SECOND.",
            _ => ".RADIAN.",
        };
        if (!unit.GetToken(3).Equals(baseUnit, StringComparison.OrdinalIgnoreCase)) return null;
        var prefix = unit.GetToken(2);
        if (prefix.IsEmpty || prefix.SequenceEqual("$") || prefix.SequenceEqual("*")) return (1.0, 0);
        return SiPrefix(prefix.Trim('.').ToString().ToUpperInvariant());
    }

    internal static (double Factor, int Exponent)? SiPrefix(string? prefix) => prefix switch
    {
        null => (1.0, 0),
        "EXA" => (1e18, 18),
        "PETA" => (1e15, 15),
        "TERA" => (1e12, 12),
        "GIGA" => (1e9, 9),
        "MEGA" => (1e6, 6),
        "KILO" => (1e3, 3),
        "HECTO" => (1e2, 2),
        "DECA" => (1e1, 1),
        "DECI" => (1e-1, -1),
        "CENTI" => (1e-2, -2),
        "MILLI" => (1e-3, -3),
        "MICRO" => (1e-6, -6),
        "NANO" => (1e-9, -9),
        "PICO" => (1e-12, -12),
        "FEMTO" => (1e-15, -15),
        "ATTO" => (1e-18, -18),
        _ => null,
    };

    private static IfcLengthUnit? ToLengthUnit(double metresPerUnit)
    {
        foreach (var unit in new[] { IfcLengthUnit.Millimetre, IfcLengthUnit.Metre, IfcLengthUnit.Foot, IfcLengthUnit.Inch })
        {
            if (Math.Abs(metresPerUnit - unit.MetresPerUnit()) <= 1e-9 * unit.MetresPerUnit()) return unit;
        }
        return null;
    }

    private static IfcMesh? ParseMeshEntity(GeometryReadContext ctx, StepEntity itemEnt, string meshName,
        GeometryPlacementPath placementPath, ref bool incomplete)
    {
        // IFCFACETEDBREP (one closed shell), IFCFACEBASEDSURFACEMODEL (connected face sets), IFCSHELLBASEDSURFACEMODEL (shells)
        bool isBrep = itemEnt.Type.Equals("IFCFACETEDBREP", StringComparison.OrdinalIgnoreCase);
        if (isBrep ||
            itemEnt.Type.Equals("IFCFACEBASEDSURFACEMODEL", StringComparison.OrdinalIgnoreCase) ||
            itemEnt.Type.Equals("IFCSHELLBASEDSURFACEMODEL", StringComparison.OrdinalIgnoreCase))
            return ParseFacetedShells(ctx, itemEnt, meshName, isBrep, ref incomplete);

        if (itemEnt.Type.Equals("IFCTRIANGULATEDFACESET", StringComparison.OrdinalIgnoreCase) ||
            itemEnt.Type.Equals("IFCTRIANGULATEDIRREGULARNETWORK", StringComparison.OrdinalIgnoreCase))
            return ParseTriangulatedFaceSet(ctx, itemEnt, meshName, ref incomplete);
        if (itemEnt.Type.Equals("IFCPOLYGONALFACESET", StringComparison.OrdinalIgnoreCase))
            return ParsePolygonalFaceSet(ctx, itemEnt, meshName, ref incomplete);
        if (IsSweptDiskEntity(itemEnt))
            return ParseSweptDisk(ctx, itemEnt, meshName, placementPath);
        if (itemEnt.Type.Equals("IFCFACETEDBREPWITHVOIDS", StringComparison.OrdinalIgnoreCase))
            return ParseFacetedBrepWithVoids(ctx, itemEnt, meshName, ref incomplete);
        if (itemEnt.Type.Equals("IFCADVANCEDBREP", StringComparison.OrdinalIgnoreCase)
            || itemEnt.Type.Equals("IFCADVANCEDBREPWITHVOIDS", StringComparison.OrdinalIgnoreCase))
        {
            var mesh = ParseAdvancedBrep(ctx, itemEnt, meshName, out bool omittedGeometry);
            incomplete |= omittedGeometry;
            return mesh;
        }
        if (itemEnt.Type.Equals("IFCEXTRUDEDAREASOLIDTAPERED", StringComparison.OrdinalIgnoreCase))
            return ParseTaperedExtrusion(ctx, itemEnt, meshName, placementPath);
        if (IsTaperedRevolution(itemEnt))
            return ParseTaperedRevolution(ctx, itemEnt, meshName, placementPath);

        return null;
    }

    private static List<string> ParseStepList(string? raw) =>
        raw is { Length: >= 2 } && raw[0] == '(' && raw[^1] == ')'
            && !raw.AsSpan(1, raw.Length - 2).TrimEnd().EndsWith(",", StringComparison.Ordinal)
            ? StepEntity.ParseArguments(raw[1..^1]) : [];

    private const int MaxBooleanDepth = 64;

    private static bool IsBooleanEntity(StepEntity entity) =>
        entity.Type.Equals("IFCBOOLEANRESULT", StringComparison.OrdinalIgnoreCase)
        || entity.Type.Equals("IFCBOOLEANCLIPPINGRESULT", StringComparison.OrdinalIgnoreCase);

    private static IfcBooleanResult ParseBooleanResult(GeometryReadContext ctx, StepEntity itemEnt, HashSet<int> active,
        GeometryPlacementPath placementPath, IfcTransform? rebase, ref bool incomplete)
    {
        if (active.Contains(itemEnt.Id))
            throw new InvalidDataException($"Boolean operand cycle at #{itemEnt.Id}.");
        if (active.Count >= MaxBooleanDepth)
            throw new InvalidDataException($"Boolean operands at #{itemEnt.Id} exceed the depth limit ({MaxBooleanDepth}).");
        ctx.ChargeBooleanNode(itemEnt.Id);
        active.Add(itemEnt.Id);

        var step = ctx.Step;
        var op = itemEnt.GetRaw(0)?.ToUpperInvariant() switch
        {
            ".DIFFERENCE." => IfcBooleanOperator.Difference,
            ".UNION." => IfcBooleanOperator.Union,
            ".INTERSECTION." => IfcBooleanOperator.Intersection,
            _ => throw new InvalidDataException($"Boolean #{itemEnt.Id} has an invalid operator."),
        };

        int? firstOpId = itemEnt.GetRef(1);
        int? secondOpId = itemEnt.GetRef(2);

        var boolResult = new IfcBooleanResult { Operator = op, SourceId = itemEnt.Id };
        int rejectionsBefore = placementPath.PlacementRejections;
        var lastBefore = placementPath.LastPlacementRejection;
        bool firstRejected = false;
        bool secondRejected = false;

        if (step.Find(firstOpId) is { } firstEnt)
        {
            if (IsBooleanEntity(firstEnt))
            {
                boolResult.FirstBoolean = ParseBooleanResult(ctx, firstEnt, active, placementPath, rebase, ref incomplete);
            }
            else
            {
                (boolResult.FirstSolid, boolResult.FirstRevolved, boolResult.FirstMesh, boolResult.FirstEvaluationMesh, boolResult.FirstBounds) =
                    ReadBooleanOperand(ctx, firstEnt, placementPath, rebase, keepRevolvedMesh: false, ref incomplete);
                if (boolResult.FirstSolid is null && boolResult.FirstRevolved is null && boolResult.FirstMesh is not null && IsBakedCurvedSweep(firstEnt))
                    boolResult.FirstBakedSweep = boolResult.FirstMesh;
            }
            firstRejected = placementPath.PlacementRejections != rejectionsBefore;
        }

        if (step.Find(secondOpId) is { } secondEnt)
        {
            int secondRejectionsBefore = placementPath.PlacementRejections;
            if (IsBooleanEntity(secondEnt))
            {
                boolResult.SecondBoolean = ParseBooleanResult(ctx, secondEnt, active, placementPath, rebase, ref incomplete);
            }
            else if (secondEnt.Type.Equals("IFCHALFSPACESOLID", StringComparison.OrdinalIgnoreCase)
                || secondEnt.Type.Equals("IFCBOXEDHALFSPACE", StringComparison.OrdinalIgnoreCase))
            {
                // The enclosure of a boxed half-space only narrows the search; it does not change the result.
                boolResult.SecondHalfSpace = ParseHalfSpaceSolid(step, secondEnt.Id);
                boolResult.HasValidHalfSpaceSource = IsValidAxis2Placement3D(step,
                    FindBaseSurfacePlacement(step, secondEnt.GetTokenRef(0)));
                if (rebase is { } translation && boolResult.SecondHalfSpace?.BaseSurface is { } plane)
                    boolResult.SecondHalfSpace.BaseSurface = new IfcPlane(translation.Apply(plane.Location), plane.Normal);
            }
            else if (secondEnt.Type.Equals("IFCPOLYGONALBOUNDEDHALFSPACE", StringComparison.OrdinalIgnoreCase))
            {
                boolResult.SecondBoundedHalfSpace = ParsePolygonalBoundedHalfSpace(ctx, secondEnt);
                if (rebase is { } translation) boolResult.SecondBoundedHalfSpace?.Place(translation);
            }
            else
            {
                (boolResult.SecondSolid, boolResult.SecondRevolved, boolResult.SecondMesh, boolResult.SecondEvaluationMesh, boolResult.SecondBounds) =
                    ReadBooleanOperand(ctx, secondEnt, placementPath, rebase, keepRevolvedMesh: true, ref incomplete);
                if (boolResult.SecondSolid is null && boolResult.SecondRevolved is null && boolResult.SecondMesh is not null && IsBakedCurvedSweep(secondEnt))
                    boolResult.SecondBakedSweep = boolResult.SecondMesh;
            }
            secondRejected = placementPath.PlacementRejections != secondRejectionsBefore;
        }

        bool irrelevantRejection = op switch
        {
            IfcBooleanOperator.Difference => secondRejected && !firstRejected,
            IfcBooleanOperator.Intersection => firstRejected || secondRejected,
            _ => false,
        };
        if (irrelevantRejection && (ctx.DisjointBooleanDifferences.Contains(itemEnt.Id) ||
            (rebase is { IsExactIdentity: false } && BooleanOperandsAreSeparated(boolResult, rebase))))
        {
            // A disjoint difference is its host; a disjoint intersection is empty. The
            // rejected geometry contributes to neither, even inside a larger Boolean.
            placementPath.RestorePlacementRejections(rejectionsBefore, lastBefore);
            boolResult.SeparatedAfterPlacementRejection = true;
            active.Remove(itemEnt.Id);
            return boolResult;
        }

        if (HasUnreadableOutline(boolResult.FirstSolid) ||
            (boolResult.FirstSolid is null && boolResult.FirstRevolved is null && boolResult.FirstMesh is null && boolResult.FirstBoolean is null))
            WarnSkipped("first", firstOpId);
        if (HasUnreadableOutline(boolResult.SecondSolid) ||
            (boolResult.SecondHalfSpace is null && boolResult.SecondBoundedHalfSpace is null && boolResult.SecondSolid is null
            && boolResult.SecondRevolved is null && boolResult.SecondMesh is null && boolResult.SecondBoolean is null))
            WarnSkipped("second", secondOpId);

        active.Remove(itemEnt.Id);
        return boolResult;

        static bool HasUnreadableOutline(IfcExtrudedAreaSolid? operand) =>
            operand?.Profile is IfcArbitraryClosedProfileDef profile &&
            profile.CurvePoints.All(point => point == IfcVector3.Zero);

        bool IsBakedCurvedSweep(StepEntity operand) => IsSweptDiskEntity(operand) || IsTaperedRevolution(operand) ||
            operand.Type.ToUpperInvariant() switch
            {
                "IFCREVOLVEDAREASOLID" => true,
                // The reflected frame requires a mesh, but its flat faces are exact.
                "IFCEXTRUDEDAREASOLID" when IsSharpMirroredAngleOrTeeSweep(step, operand) => false,
                "IFCEXTRUDEDAREASOLID" or "IFCEXTRUDEDAREASOLIDTAPERED" =>
                    step.Find(operand.GetRef(0))?.Type.ToUpperInvariant() is not ("IFCRECTANGLEPROFILEDEF" or
                        "IFCTRAPEZIUMPROFILEDEF" or "IFCARBITRARYCLOSEDPROFILEDEF" or "IFCARBITRARYPROFILEDEFWITHVOIDS" or
                        "IFCCENTERLINEPROFILEDEF"),
                _ => false,
            };

        void WarnSkipped(string operand, int? id)
        {
            var entity = step.Find(id);
            string description = entity is not null ? $"{entity.Type} #{entity.Id}" : id.HasValue ? $"missing entity #{id}" : "missing reference";
            ctx.BooleanWarnings.Add($"Boolean #{itemEnt.Id}: skipped {operand} operand ({description}).");
        }
    }

    private static bool HasBoundedBooleanHalfSpace(IfcBooleanResult result) =>
        result.SecondBoundedHalfSpace is not null ||
        result.FirstBoolean is { } first && HasBoundedBooleanHalfSpace(first) ||
        result.SecondBoolean is { } second && HasBoundedBooleanHalfSpace(second);

    /// <summary>True when every edge-connected shell is closed and oriented outward (positive signed volume).</summary>
    private static bool HasOnlyClosedOutwardParts(IfcMesh mesh)
    {
        foreach (var part in IfcMeshTopology.GetParts(mesh.Vertices.Count, mesh.Indices))
        {
            if (!part.Closed || part.Indices.Count < 3) return false;
            var origin = mesh.Vertices[part.Indices[0]];
            double volume = 0;
            for (int i = 0; i + 2 < part.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[part.Indices[i]] - origin;
                var b = mesh.Vertices[part.Indices[i + 1]] - origin;
                var c = mesh.Vertices[part.Indices[i + 2]] - origin;
                volume += IfcVector3.Dot(a, IfcVector3.Cross(b, c));
            }
            if (volume <= 0) return false;
        }
        return true;
    }

    private static bool HasBooleanHalfSpace(IfcBooleanResult result) =>
        result.SecondHalfSpace is not null || result.SecondBoundedHalfSpace is not null ||
        result.FirstBoolean is { } first && HasBooleanHalfSpace(first) ||
        result.SecondBoolean is { } second && HasBooleanHalfSpace(second);

    private static void PlaceBooleanOperands(IfcBooleanResult result, IfcTransform placement)
    {
        // The exporter writes identity product placements, so both operands need the same world transform.
        bool firstBaked = result.FirstBakedSweep is not null && result.FirstBakedSweep == result.FirstMesh;
        bool secondBaked = result.SecondBakedSweep is not null && result.SecondBakedSweep == result.SecondMesh;
        if (placement.IsExactTranslation)
        {
            if (result.FirstSolid is { } first) first.Position += placement.Origin;
            if (result.SecondSolid is { } second) second.Position += placement.Origin;
            if (result.FirstRevolved is { } revolved)
            {
                revolved.Position += placement.Origin;
                revolved.Axis.Location += placement.Origin;
            }
            if (result.SecondRevolved is { } secondRevolved)
            {
                secondRevolved.Position += placement.Origin;
                secondRevolved.Axis.Location += placement.Origin;
            }
        }
        else
        {
            firstBaked |= result.FirstRevolved is not null || result.FirstSolid is { } first && !IfcBooleanResult.HasStraightProfile(first.Profile);
            secondBaked |= result.SecondRevolved is not null || result.SecondSolid is { } second && !IfcBooleanResult.HasStraightProfile(second.Profile);
            result.FirstMesh ??= result.FirstSolid?.ToMesh() ?? result.FirstRevolved?.ToMesh();
            result.SecondMesh ??= result.SecondSolid?.ToMesh() ?? result.SecondRevolved?.ToMesh();
            result.FirstSolid = null;
            result.FirstRevolved = null;
            result.SecondSolid = null;
            result.SecondRevolved = null;
        }
        if (result.FirstMesh is { } firstMesh) result.FirstMesh = placement.ApplyTo(firstMesh);
        if (result.SecondMesh is { } secondMesh) result.SecondMesh = placement.ApplyTo(secondMesh);
        if (firstBaked) result.FirstBakedSweep = result.FirstMesh;
        if (secondBaked) result.SecondBakedSweep = result.SecondMesh;

        if (result.SecondHalfSpace?.BaseSurface is { } plane)
            result.SecondHalfSpace.BaseSurface = new IfcPlane(placement.Apply(plane.Location), placement.ApplyVector(plane.Normal));
        result.SecondBoundedHalfSpace?.Place(placement);
        if (result.FirstBoolean is { } firstBoolean) PlaceBooleanOperands(firstBoolean, placement);
        if (result.SecondBoolean is { } secondBoolean) PlaceBooleanOperands(secondBoolean, placement);
    }

    private static IfcPlane? ParsePlane(StepFile step, int? planeId)
    {
        if (FindBaseSurfacePlacement(step, planeId) is not { } placementEntity
            || !placementEntity.Type.Equals("IFCAXIS2PLACEMENT3D", StringComparison.OrdinalIgnoreCase)
            || step.Find(placementEntity.GetTokenRef(0)) is not { } point
            || !point.Type.Equals("IFCCARTESIANPOINT", StringComparison.OrdinalIgnoreCase)) return null;

        var placement = ParseAxis2Placement(step, placementEntity.Id);
        return new IfcPlane(placement.Origin, placement.Z);
    }

    private static IfcHalfSpaceSolid? ParseHalfSpaceSolid(StepFile step, int? halfSpaceId)
    {
        if (!halfSpaceId.HasValue) return null;
        var hsEnt = step.Find(halfSpaceId.Value);
        if (hsEnt is null) return null;

        var plane = ParsePlane(step, hsEnt.GetTokenRef(0));
        if (plane is null) return null;
        var agreement = hsEnt.GetToken(1);
        if (agreement.Equals(".T.", StringComparison.OrdinalIgnoreCase))
            return new IfcHalfSpaceSolid(plane, agreementFlag: true);
        if (agreement.Equals(".F.", StringComparison.OrdinalIgnoreCase))
            return new IfcHalfSpaceSolid(plane, agreementFlag: false);
        return null;
    }

    private static IfcProfileDef? ParseMaterialLinkedProfile(GeometryReadContext ctx, int? profileId, out IfcTransform rotation)
    {
        // Every user gets its own profile, so that editing one body does not change the others.
        var profile = ParseProfile(ctx, profileId, out rotation);
        if (profile is not null && ctx.MaterialLinkedProfiles.TryGetValue(profileId!.Value, out var source)) profile.Source = source;
        return profile;
    }

    private static IfcProfileDef? ParseProfile(GeometryReadContext ctx, int? profileId, out IfcTransform rotation) =>
        ParseProfile(ctx, ctx.Step.Find(profileId), out rotation);

    private static IfcProfileDef? ParseProfile(GeometryReadContext ctx, StepEntity? profEnt, out IfcTransform rotation,
        bool allowMaterialCurve = false)
    {
        var step = ctx.Step;
        rotation = IfcTransform.Identity;
        if (profEnt is null) return null;

        string pName = profEnt.GetTokenString(1) ?? "Profile";
        // Material reads can decode the same section dimensions from a CURVE profile. Sweep reads are unchanged.
        bool isArea = allowMaterialCurve || profEnt.GetToken(0).Equals(".AREA.", StringComparison.OrdinalIgnoreCase);
        bool Omitted(int index) => profEnt.GetToken(index).SequenceEqual("$");
        if (profEnt.Type.Equals("IFCDERIVEDPROFILEDEF", StringComparison.OrdinalIgnoreCase))
            return ParseDerivedOrMirroredProfile(ctx, profEnt, pName);

        if (profEnt.Type.Equals("IFCARBITRARYCLOSEDPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            // An unreadable outline has no mesh. Keep a zero-area section so a Boolean
            // can retain the operand and be saved; the Boolean reader reports the loss.
            IfcArbitraryClosedProfileDef UnreadableOutline() => new(Enumerable.Repeat(IfcVector3.Zero, 4), pName);

            int? curveId = profEnt.GetTokenRef(2);
            var curve = step.Find(curveId);
            if (isArea && curve is not null && IsEntity(curve, "IFCCOMPOSITECURVE"))
                curve = ReadCompositeProfileConic(ctx, curve) ?? curve;
            if (curve?.Type.Equals("IFCCIRCLE", StringComparison.OrdinalIgnoreCase) == true)
            {
                // A full 2D circle is equivalent to a circle profile; the reference direction
                // does not change the enclosed area, but the centre must be kept.
                if (!isArea || curve.GetTokenReal(1) is not double radius || !Positive(radius) ||
                    !HasValidCompositePlacement(step, curve, 0, dimensions: 2, allowOmitted: false))
                    return UnreadableOutline();
                var centre = ParseAxis2Placement(step, curve.GetTokenRef(0)).Origin;
                return new IfcCircleProfileDef(radius, centre, pName);
            }
            if (curve?.Type.Equals("IFCELLIPSE", StringComparison.OrdinalIgnoreCase) == true)
            {
                if (!isArea || curve.GetTokenReal(1) is not double semiAxis1 || !Positive(semiAxis1) ||
                    curve.GetTokenReal(2) is not double semiAxis2 || !Positive(semiAxis2) ||
                    !HasValidCompositePlacement(step, curve, 0, dimensions: 2, allowOmitted: false))
                    return UnreadableOutline();
                var conicPlacement = ParseAxis2Placement(step, curve.GetTokenRef(0));
                // The profile itself carries the direction, just like a native IfcEllipseProfileDef.
                return new IfcEllipseProfileDef(semiAxis1, semiAxis2, conicPlacement.Origin, pName,
                    Math.Atan2(conicPlacement.X.Y, conicPlacement.X.X));
            }
            if (curve?.Type.Equals("IFCINDEXEDPOLYCURVE", StringComparison.OrdinalIgnoreCase) == true)
            {
                if (curve.GetBool(2) == true ||
                    ReadCartesianPointList(ctx, curve.GetRef(0), is2D: true) is not { Length: >= 3 } points ||
                    ReadIndexedLinearCurve(curve, points) is not { Count: >= 3 } ring)
                    return null;

                if (ring[0] != ring[^1])
                {
                    // Validate the implicit closing edge before keeping a profile that can be written back.
                    if (ring.Count > IfcFaceTriangulator.MaxFaceVertices ||
                        IfcFaceTriangulator.Triangulate(ring, [new(Enumerable.Range(0, ring.Count).ToArray(), true)],
                            strictPolygon: true) is not { } cap || cap.Count != (ring.Count - 2) * 3)
                        return null;
                    ring.Add(ring[0]);
                }
                else if (ring.Count < 4) return null;

                return new IfcArbitraryClosedProfileDef(ring, pName);
            }

            if (isArea && curve?.Type.Equals("IFCCOMPOSITECURVE", StringComparison.OrdinalIgnoreCase) == true)
                return ReadCompositeProfileRing(step, curve) is { } compositeRing
                    ? new IfcArbitraryClosedProfileDef(compositeRing, pName) : UnreadableOutline();

            if (curve?.Type.Equals("IFCPOLYLINE", StringComparison.OrdinalIgnoreCase) != true)
                return UnreadableOutline();

            // Ordinary sweeps have their own meshing budget, not the strict face-ring limit.
            int remaining = int.MaxValue;
            if (ReadClosedProfilePolyline(step, curveId, ref remaining, ordinarySweep: true) is not { } boundary)
                return null;
            boundary.Add(boundary[0]);
            return new IfcArbitraryClosedProfileDef(boundary, pName);
        }

        if (profEnt.Type.Equals("IFCCENTERLINEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            if (!isArea ||
                profEnt.GetTokenReal(3) is not double thickness || step.Find(profEnt.GetRef(2)) is not { } curve)
                return null;

            List<IfcVector3> points;
            if (curve.Type.Equals("IFCPOLYLINE", StringComparison.OrdinalIgnoreCase))
            {
                if (ReadCompleteRefs(curve, 0) is not { Count: >= 2 and <= IfcCenterLineProfileDef.MaxCurvePoints } refs)
                    return null;

                points = new List<IfcVector3>(refs.Count);
                foreach (int pointId in refs)
                {
                    if (ReadProfileVector(step.Find(pointId), "IFCCARTESIANPOINT", dimensions: 2) is not { } point)
                        return null;
                    points.Add(point);
                }
            }
            else
            {
                if (ctx.Schema == IfcSchema.Ifc2x3 || !curve.Type.Equals("IFCINDEXEDPOLYCURVE", StringComparison.OrdinalIgnoreCase) ||
                    (!curve.IsNullParameter(2) && curve.GetBool(2) != false) ||
                    ReadCartesianPointList(ctx, curve.GetRef(0), is2D: true) is not { Length: >= 2 } coordinates ||
                    (curve.IsNullParameter(1) && coordinates.Length > IfcCenterLineProfileDef.MaxCurvePoints) ||
                    ReadIndexedLinearCurve(curve, coordinates) is not { Count: >= 2 and <= IfcCenterLineProfileDef.MaxCurvePoints } linear)
                    return null;
                points = linear;
            }

            var strip = new IfcCenterLineProfileDef(points, thickness, pName);
            return strip.IsValid ? strip : null;
        }

        var placement = ParseAxis2Placement(step, StepEntity.ParseRef(profEnt.GetToken(2)));
        var pos2d = placement.Origin;
        // The parameterized profile already includes its offset. Rotate about that offset, not about (0,0).
        rotation = placement.Multiply(IfcTransform.Translation(-pos2d));
        if (profEnt.Type.Equals("IFCRECTANGLEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            double xDim = profEnt.GetTokenReal(3) ?? 0.0;
            double yDim = profEnt.GetTokenReal(4) ?? 0.0;
            var rectangle = new IfcRectangleProfileDef(xDim, yDim, pos2d, pName);
            // A rotation below the near-identity tolerance would otherwise be dropped from parametric sweeps.
            if (rotation.IsTranslationOnly && !rotation.IsExactTranslation)
            {
                rectangle.ProfileXAxis = placement.X;
                rotation = IfcTransform.Identity;
            }
            return rectangle;
        }

        if (profEnt.Type.Equals("IFCRECTANGLEHOLLOWPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            if (!isArea ||
                (!Omitted(6) && profEnt.GetTokenReal(6) is null) ||
                (!Omitted(7) && profEnt.GetTokenReal(7) is null) ||
                !HasValidCompositePlacement(step, profEnt, 2, dimensions: 2, allowOmitted: ctx.Schema != IfcSchema.Ifc2x3))
                return null;

            var hollow = new IfcRectangleHollowProfileDef(profEnt.GetTokenReal(3) ?? 0, profEnt.GetTokenReal(4) ?? 0,
                profEnt.GetTokenReal(5) ?? 0, pos2d, pName, Math.Atan2(placement.X.Y, placement.X.X))
            {
                InnerFilletRadius = profEnt.GetTokenReal(6),
                OuterFilletRadius = profEnt.GetTokenReal(7),
            };
            rotation = IfcTransform.Identity;
            return hollow.HasValidDimensions && hollow.HasValidPlacement ? hollow : null;
        }

        if (profEnt.Type.Equals("IFCROUNDEDRECTANGLEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            // Keep the authored profile orientation in the profile, not in an extra mesh transform.
            rotation = IfcTransform.Identity;
            return new IfcRoundedRectangleProfileDef(profEnt.GetTokenReal(3) ?? 0.0, profEnt.GetTokenReal(4) ?? 0.0,
                profEnt.GetTokenReal(5) ?? 0.0, pos2d, pName, Math.Atan2(placement.X.Y, placement.X.X));
        }

        if (profEnt.Type.Equals("IFCCIRCLEHOLLOWPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            if (!isArea ||
                !HasValidCompositePlacement(step, profEnt, 2, dimensions: 2, allowOmitted: ctx.Schema != IfcSchema.Ifc2x3))
                return null;

            rotation = IfcTransform.Identity;
            var tube = new IfcCircleHollowProfileDef(profEnt.GetTokenReal(3) ?? 0.0, profEnt.GetTokenReal(4) ?? 0.0,
                pos2d, pName, Math.Atan2(placement.X.Y, placement.X.X));
            return tube.IsValid ? tube : null;
        }

        if (profEnt.Type.Equals("IFCCIRCLEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            double radius = profEnt.GetTokenReal(3) ?? 0.0;
            return new IfcCircleProfileDef(radius, pos2d, pName);
        }

        if (profEnt.Type.Equals("IFCELLIPSEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            double semiAxis1 = profEnt.GetTokenReal(3) ?? 0.0;
            double semiAxis2 = profEnt.GetTokenReal(4) ?? 0.0;
            // The ellipse retains its own orientation; do not apply the profile rotation twice.
            rotation = IfcTransform.Identity;
            return new IfcEllipseProfileDef(semiAxis1, semiAxis2, pos2d, pName,
                Math.Atan2(placement.X.Y, placement.X.X));
        }

        if (profEnt.Type.Equals("IFCTRAPEZIUMPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            if (!isArea ||
                !HasValidCompositePlacement(step, profEnt, 2, dimensions: 2, allowOmitted: ctx.Schema != IfcSchema.Ifc2x3) ||
                profEnt.GetTokenReal(6) is not double topOffset)
                return null;

            var trapezium = new IfcTrapeziumProfileDef(profEnt.GetTokenReal(3) ?? 0.0, profEnt.GetTokenReal(4) ?? 0.0,
                profEnt.GetTokenReal(5) ?? 0.0, topOffset, pos2d, pName, Math.Atan2(placement.X.Y, placement.X.X));
            rotation = IfcTransform.Identity;
            return trapezium.HasValidDimensions && trapezium.HasValidPlacement ? trapezium : null;
        }

        if (profEnt.Type.Equals("IFCTSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            bool ifc2x3 = ctx.Schema == IfcSchema.Ifc2x3;
            if (!isArea ||
                !HasValidCompositePlacement(step, profEnt, 2, dimensions: 2, allowOmitted: !ifc2x3))
                return null;

            if (ifc2x3 && !Omitted(12) && profEnt.GetTokenReal(12) is null)
                return null;

            // Root fillets are supported; edge radii and web or flange taper are not.
            if (!Omitted(7) && profEnt.GetTokenReal(7) is null) return null;
            for (int i = 8; i <= 11; i++)
                if (!Omitted(i) && profEnt.GetTokenReal(i) != 0) return null;

            var tee = new IfcTShapeProfileDef(profEnt.GetTokenReal(3) ?? 0, profEnt.GetTokenReal(4) ?? 0,
                profEnt.GetTokenReal(5) ?? 0, profEnt.GetTokenReal(6) ?? 0, pos2d, pName, Math.Atan2(placement.X.Y, placement.X.X))
            {
                CentreOfGravityInY = ifc2x3 ? profEnt.GetTokenReal(12) : null,
                FilletRadius = profEnt.GetTokenReal(7),
            };
            rotation = IfcTransform.Identity;
            return tee.HasValidDimensions && tee.HasValidPlacement && tee.HasValidCentre && tee.HasValidFillet ? tee : null;
        }

        if (profEnt.Type.Equals("IFCASYMMETRICISHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            bool ifc2x3 = ctx.Schema == IfcSchema.Ifc2x3;
            if (!isArea ||
                !HasValidCompositePlacement(step, profEnt, 2, dimensions: 2, allowOmitted: !ifc2x3) ||
                (!Omitted(7) && profEnt.GetTokenReal(7) is null) ||
                (!Omitted(10) && profEnt.GetTokenReal(10) is null) || !ifc2x3 && (!Sharp(11) || !Sharp(12) || !Sharp(13) || !Sharp(14)) ||
                ifc2x3 && !Omitted(11) && profEnt.GetTokenReal(11) is null)
                return null;

            bool Sharp(int i) => Omitted(i) || profEnt.GetTokenReal(i) == 0;

            double bottomFlangeThickness = profEnt.GetTokenReal(6) ?? 0;
            bool topFlangeThicknessOmitted = Omitted(9);
            if (!topFlangeThicknessOmitted && profEnt.GetTokenReal(9) is null)
                return null;

            double? Modifier(int i) => Omitted(i) ? null : profEnt.GetTokenReal(i);
            var asymmetric = new IfcAsymmetricIShapeProfileDef
            {
                ProfileName = pName,
                Position = pos2d,
                RotationRadians = Math.Atan2(placement.X.Y, placement.X.X),
                BottomFlangeWidth = profEnt.GetTokenReal(3) ?? 0,
                OverallDepth = profEnt.GetTokenReal(4) ?? 0,
                WebThickness = profEnt.GetTokenReal(5) ?? 0,
                BottomFlangeThickness = bottomFlangeThickness,
                BottomFlangeFilletRadius = Modifier(7),
                TopFlangeWidth = profEnt.GetTokenReal(8) ?? 0,
                // IFC2x3 inherits the bottom flange thickness; IFC4 defines no default.
                TopFlangeThickness = topFlangeThicknessOmitted
                    ? (ifc2x3 ? bottomFlangeThickness : 0)
                    : profEnt.GetTokenReal(9)!.Value,
                TopFlangeFilletRadius = ifc2x3 && Omitted(10) ? Modifier(7) : Modifier(10),
                BottomFlangeEdgeRadius = ifc2x3 ? null : Modifier(11),
                BottomFlangeSlope = ifc2x3 ? null : Modifier(12),
                TopFlangeEdgeRadius = ifc2x3 ? null : Modifier(13),
                TopFlangeSlope = ifc2x3 ? null : Modifier(14),
                CentreOfGravityInY = ifc2x3 ? profEnt.GetTokenReal(11) : null,
            };
            rotation = IfcTransform.Identity;
            return asymmetric.IsValidFor(ifc2x3) && asymmetric.HasSupportedModifiers(ifc2x3) ? asymmetric : null;
        }

        if (profEnt.Type.Equals("IFCISHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            double overallWidth = profEnt.GetTokenReal(3) ?? 0.0;
            double overallDepth = profEnt.GetTokenReal(4) ?? 0.0;
            double webThickness = profEnt.GetTokenReal(5) ?? 0.0;
            double flangeThickness = profEnt.GetTokenReal(6) ?? 0.0;
            double? filletRadius = profEnt.GetTokenReal(7);
            var ishape = new IfcIShapeProfileDef(overallWidth, overallDepth, webThickness, flangeThickness, filletRadius, pos2d, pName);
            if (!ishape.HasValidFillet)
                ctx.GeometryWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{profEnt.Type} #{profEnt.Id}: partially supported, the fillet radius does not fit between the web and flanges, so the section has sharp corners."));
            return ishape;
        }

        if (profEnt.Type.Equals("IFCLSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            double depth = profEnt.GetTokenReal(3) ?? 0.0;
            double width = profEnt.GetTokenReal(4) ?? depth;
            double thickness = profEnt.GetTokenReal(5) ?? 0.0;
            double? filletRadius = profEnt.GetTokenReal(6);
            // Standard IFC rotates about the centre. Legacy IfcIO placements and rotations use the corner.
            var corner = ctx.LegacyIfcIoLShapePositionIsCorner ? pos2d
                : pos2d - IfcLShapeProfileDef.CentreOffset(width, depth);
            var lshape = new IfcLShapeProfileDef(depth, width, thickness, filletRadius, corner, pName);
            if (!lshape.HasValidFillet)
                ctx.GeometryWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{profEnt.Type} #{profEnt.Id}: partially supported, the fillet radius does not fit between the legs, so the section has sharp corners."));
            return lshape;
        }

        if (profEnt.Type.Equals("IFCUSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            double depth = profEnt.GetTokenReal(3) ?? 0.0;
            double flangeWidth = profEnt.GetTokenReal(4) ?? 0.0;
            double webThickness = profEnt.GetTokenReal(5) ?? 0.0;
            double flangeThickness = profEnt.GetTokenReal(6) ?? 0.0;
            double? filletRadius = profEnt.GetTokenReal(7);
            double angle = Math.Atan2(placement.X.Y, placement.X.X);
            var webPosition = pos2d - IfcUShapeProfileDef.CentreOffset(flangeWidth, angle);
            rotation = IfcTransform.Identity;
            var section = new IfcUShapeProfileDef(depth, flangeWidth, webThickness, flangeThickness, filletRadius, webPosition, pName)
            {
                RotationRadians = angle,
            };
            if (!section.HasValidFillet)
                ctx.GeometryWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{profEnt.Type} #{profEnt.Id}: partially supported, the fillet radius does not fit between the web and flanges, so the section has sharp corners."));
            return section;
        }

        if (profEnt.Type.Equals("IFCZSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            if (!isArea ||
                (!Omitted(7) && profEnt.GetTokenReal(7) is null) ||
                (!Omitted(8) && profEnt.GetTokenReal(8) != 0) ||
                !HasValidCompositePlacement(step, profEnt, 2, dimensions: 2, allowOmitted: ctx.Schema != IfcSchema.Ifc2x3))
                return null;

            var zed = new IfcZShapeProfileDef(profEnt.GetTokenReal(3) ?? 0, profEnt.GetTokenReal(4) ?? 0,
                profEnt.GetTokenReal(5) ?? 0, profEnt.GetTokenReal(6) ?? 0, pos2d, pName, Math.Atan2(placement.X.Y, placement.X.X))
            {
                FilletRadius = profEnt.GetTokenReal(7),
            };
            rotation = IfcTransform.Identity;
            return zed.HasValidDimensions && zed.HasValidPlacement && zed.HasValidFillet ? zed : null;
        }

        if (profEnt.Type.Equals("IFCCSHAPEPROFILEDEF", StringComparison.OrdinalIgnoreCase))
        {
            bool ifc2x3 = ctx.Schema == IfcSchema.Ifc2x3;
            double? radius = profEnt.GetTokenReal(7);
            if (!isArea ||
                (!Omitted(7) && radius is null) ||
                ifc2x3 && !Omitted(8) && profEnt.GetTokenReal(8) is null ||
                !HasValidCompositePlacement(step, profEnt, 2, dimensions: 2, allowOmitted: !ifc2x3))
                return null;

            var channel = new IfcCShapeProfileDef(profEnt.GetTokenReal(3) ?? 0, profEnt.GetTokenReal(4) ?? 0,
                profEnt.GetTokenReal(5) ?? 0, profEnt.GetTokenReal(6) ?? 0, pos2d, pName, Math.Atan2(placement.X.Y, placement.X.X))
            {
                CentreOfGravityInX = ifc2x3 ? profEnt.GetTokenReal(8) : null,
                // Legacy files may spell the absent positive length as zero. Unlike IFC4,
                // that means the sharp outline previously imported by IfcIO.
                InternalFilletRadius = ifc2x3 && radius == 0 ? null : radius,
            };
            rotation = IfcTransform.Identity;
            return channel.HasValidDimensions && channel.HasValidPlacement && channel.HasValidCentre && channel.HasValidFillet ? channel : null;
        }

        if (profEnt.Type.Equals("IFCARBITRARYPROFILEDEFWITHVOIDS", StringComparison.OrdinalIgnoreCase))
            return ParseProfileWithVoids(ctx, profEnt, pName);

        return null;
    }

    private static IfcAxis1Placement ParseAxis1Placement(StepFile step, int? axisPlacementId)
    {
        if (!axisPlacementId.HasValue) return new IfcAxis1Placement();
        var ent = step.Find(axisPlacementId.Value);
        if (ent is null) return new IfcAxis1Placement();

        int? locId = ent.GetRef(0);
        int? dirId = ent.GetRef(1);

        var loc = ParseCoordinates(step.Find(locId));
        var directionRatios = ParseCoordinates(step.Find(dirId));
        return NormalizeDirection(directionRatios) is { } dir
            ? new IfcAxis1Placement(loc, dir, directionRatios)
            : new IfcAxis1Placement(loc, IfcVector3.UnitZ);
    }

    private static string ExtractNominalValue(string? rawVal, Iso8859Revision revision = Iso8859Revision.Current)
    {
        if (string.IsNullOrWhiteSpace(rawVal) || rawVal == "$" || rawVal == "*") return string.Empty;

        int p1 = rawVal.IndexOf('(');
        int p2 = rawVal.LastIndexOf(')');
        if (p1 >= 0 && p2 > p1)
        {
            string inner = StepWriter.TrimSeparators(rawVal.AsSpan(p1 + 1, p2 - p1 - 1)).ToString();
            if (inner.StartsWith('\'') && inner.EndsWith('\'') && inner.Length >= 2)
            {
                return StepWriter.Unescape(inner.AsSpan(1, inner.Length - 2), requireValidEscapes: false, revision) ?? inner[1..^1];
            }
            return StepWriter.Unescape(inner, requireValidEscapes: false, revision) ?? inner;
        }

        return StepWriter.Unescape(rawVal, requireValidEscapes: false, revision) ?? rawVal;
    }

    // Preserve metadata-only imports for the original set of supported occurrences.
    private static readonly HashSet<string> ProductsImportedWithoutBody = new(StringComparer.OrdinalIgnoreCase)
    {
        "IFCWALL", "IFCWALLSTANDARDCASE", "IFCWALLELEMENTEDCASE",
        "IFCSLAB", "IFCSLABSTANDARDCASE", "IFCSLABELEMENTEDCASE",
        "IFCCOLUMN", "IFCCOLUMNSTANDARDCASE", "IFCBEAM", "IFCBEAMSTANDARDCASE",
        "IFCWINDOW", "IFCWINDOWSTANDARDCASE", "IFCDOOR", "IFCDOORSTANDARDCASE",
        "IFCFOOTING", "IFCREINFORCINGBAR", "IFCSTAIR", "IFCSTAIRFLIGHT", "IFCRAILING", "IFCROOF",
        "IFCMEMBER", "IFCMEMBERSTANDARDCASE", "IFCPLATE", "IFCPLATESTANDARDCASE",
        "IFCCOVERING", "IFCFURNISHINGELEMENT", "IFCOPENINGELEMENT", "IFCSPACE", "IFCBUILDINGELEMENTPROXY",
        // Generic IFC2x3 flow classes and the supported typed IFC4 distribution occurrences.
        "IFCFLOWSEGMENT", "IFCFLOWFITTING", "IFCFLOWTERMINAL", "IFCFLOWCONTROLLER",
        "IFCFLOWMOVINGDEVICE", "IFCFLOWSTORAGEDEVICE", "IFCFLOWTREATMENTDEVICE", "IFCENERGYCONVERSIONDEVICE",
        "IFCDISTRIBUTIONCHAMBERELEMENT", "IFCDISTRIBUTIONCONTROLELEMENT",
        "IFCPIPESEGMENT", "IFCDUCTSEGMENT", "IFCPIPEFITTING", "IFCDUCTFITTING",
    };

    private readonly record struct ProductImportInfo(int TagIndex, bool IsOpening, bool NeedsBody);

    private static List<(int Child, int Parent)> InheritContainers(StepFile step, IEnumerable<int> storeyIds, Dictionary<int, int> assignments,
        Dictionary<string, ProductImportInfo> productTypes, int? retainedSiteId)
    {
        var children = new Dictionary<int, List<int>>();
        foreach (var rel in step.IndexedOfType("IFCRELAGGREGATES"))
        {
            if (StepEntity.ParseRef(rel.GetToken(4)) is not int parent) continue;
            if (!children.TryGetValue(parent, out var group)) children[parent] = group = [];
            group.AddRange(rel.GetTokenRefList(5));
        }

        foreach (var rel in step.IndexedOfType("IFCRELNESTS"))
        {
            // Port, task, and cost-item nesting is handled separately. Only product occurrences inherit a container here.
            if (step.Find(StepEntity.ParseRef(rel.GetToken(4))) is not { } parent || !productTypes.ContainsKey(parent.Type)) continue;
            foreach (int id in rel.GetTokenRefList(5))
            {
                if (step.Find(id) is not { } child || !productTypes.ContainsKey(child.Type)) continue;
                AddChild(parent.Id, id);
            }
        }
        // An opening does not have spatial containment of its own. Carry its void host's container through
        // to its filling; explicit containment still takes precedence.
        foreach (var rel in step.IndexedOfType("IFCRELVOIDSELEMENT"))
            if (step.Find(rel.GetTokenRef(4)) is { } host && productTypes.ContainsKey(host.Type) &&
                step.Find(rel.GetTokenRef(5)) is { } opening && productTypes.TryGetValue(opening.Type, out var type) && type.IsOpening)
                AddChild(host.Id, opening.Id);
        foreach (var rel in step.IndexedOfType("IFCRELFILLSELEMENT"))
            if (step.Find(rel.GetTokenRef(4)) is { } opening && productTypes.TryGetValue(opening.Type, out var type) && type.IsOpening &&
                step.Find(rel.GetTokenRef(5)) is { } filling && productTypes.ContainsKey(filling.Type))
                AddChild(opening.Id, filling.Id);

        void AddChild(int parent, int child)
        {
            if (!children.TryGetValue(parent, out var group)) children[parent] = group = [];
            group.Add(child);
        }
        var inherited = new List<(int Child, int Parent)>();
        if (children.Count == 0) return inherited;
        var pending = new Queue<int>();

        foreach (int id in assignments.Keys)
            if (children.ContainsKey(id)) pending.Enqueue(id);
        foreach (int id in storeyIds)
            if (children.ContainsKey(id) && assignments.TryAdd(id, id)) pending.Enqueue(id);

        while (pending.TryDequeue(out int parent))
        {
            int container = assignments[parent];
            foreach (int child in children[parent])
            {
                if (!assignments.TryAdd(child, container)) continue;
                inherited.Add((child, parent));
                if (children.ContainsKey(child)) pending.Enqueue(child);
            }
        }

        // An assembly that no container reaches starts in the first storey, and its parts follow it there too. The
        // decomposition of the project, site and building is the spatial structure, not an assembly.
        var structure = step.IndexedOfType("IFCPROJECT").Concat(step.IndexedOfType("IFCSITE"))
            .Concat(step.IndexedOfType("IFCBUILDING")).Select(entity => entity.Id).ToHashSet();
        var parts = children.Where(group => !structure.Contains(group.Key)).SelectMany(group => group.Value).ToHashSet();
        foreach (int id in children.Keys.Where(id => !assignments.ContainsKey(id) && !structure.Contains(id) && !parts.Contains(id)))
            pending.Enqueue(id);
        var reached = new HashSet<int>();
        // The retained site's body is read as an element, so its own products follow it as the parts of an assembly do.
        if (retainedSiteId is int site && children.TryGetValue(site, out var siteParts))
            foreach (int id in siteParts)
                if (!assignments.ContainsKey(id) && !structure.Contains(id) && step.Find(id) is { Type: not "IFCSPACE" } part
                    && productTypes.ContainsKey(part.Type) && reached.Add(id))
                {
                    inherited.Add((id, site));
                    if (children.ContainsKey(id)) pending.Enqueue(id);
                }
        while (pending.TryDequeue(out int parent))
        {
            foreach (int child in children[parent])
            {
                if (assignments.ContainsKey(child) || !reached.Add(child)) continue;
                inherited.Add((child, parent));
                if (children.ContainsKey(child)) pending.Enqueue(child);
            }
        }
        return inherited;
    }

    private static HashSet<int> FindVoidHosts(StepFile step, Dictionary<string, ProductImportInfo> productTypes)
    {
        var hosts = new HashSet<int>();
        foreach (var relation in step.IndexedOfType("IFCRELVOIDSELEMENT"))
        {
            if (step.Find(relation.GetRef(4)) is { } host
                && productTypes.TryGetValue(host.Type, out var hostType) && hostType.TagIndex == 7
                && step.Find(relation.GetRef(5)) is { } opening
                && productTypes.TryGetValue(opening.Type, out var occurrence) && occurrence.IsOpening
                && (!occurrence.NeedsBody || HasBodyRepresentation(step, opening.GetRef(6))))
                hosts.Add(host.Id);
        }
        return hosts;
    }

    private static HashSet<int> FindPortHosts(StepFile step, Dictionary<string, ProductImportInfo> productTypes)
    {
        var hosts = new HashSet<int>();
        void AddHost(int? hostId, int? portId)
        {
            if (step.Find(hostId) is { } host
                && productTypes.ContainsKey(host.Type)
                && step.Find(portId) is { } port && port.Type.Equals("IFCDISTRIBUTIONPORT", StringComparison.OrdinalIgnoreCase))
                hosts.Add(host.Id);
        }
        foreach (var relation in step.IndexedOfType("IFCRELCONNECTSPORTTOELEMENT"))
            AddHost(StepEntity.ParseRef(relation.GetToken(5)), StepEntity.ParseRef(relation.GetToken(4)));
        foreach (var relation in step.IndexedOfType("IFCRELNESTS"))
        {
            if (StepEntity.ParseRef(relation.GetToken(4)) is not int hostId) continue;
            foreach (int partId in relation.GetTokenRefList(5))
                AddHost(hostId, partId);
        }
        return hosts;
    }

    private static Dictionary<string, ProductImportInfo> GetProductImportTypes(StepFile step, IfcSchema schema)
    {
        var productTypes = new Dictionary<string, ProductImportInfo>(StringComparer.OrdinalIgnoreCase);
        // Classify each STEP type once, then visit the entities in their original order.
        foreach (string type in step.IndexedTypeNames)
        {
            if (ProductsImportedWithoutBody.Contains(type))
                productTypes.Add(type, new(7, type.Equals("IFCOPENINGELEMENT", StringComparison.OrdinalIgnoreCase), NeedsBody: false));
            else if (IfcProductOccurrences.TryGetInfo(schema, type, out int tagIndex, out bool subtracts))
                productTypes.Add(type, new(tagIndex, subtracts, NeedsBody: true));
        }
        return productTypes;
    }

    private static bool HasBodyRepresentation(StepFile step, int? shapeId)
    {
        if (step.Find(shapeId) is not { } shape
            || !shape.Type.Equals("IFCPRODUCTDEFINITIONSHAPE", StringComparison.OrdinalIgnoreCase)) return false;

        foreach (int repId in shape.GetRefList(2))
        {
            if (step.Find(repId) is { } rep
                && rep.Type.Equals("IFCSHAPEREPRESENTATION", StringComparison.OrdinalIgnoreCase)
                && string.Equals(rep.GetString(1), "Body", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static int WriteMeshTriangulatedFaceSet(StepWriter w, IReadOnlyList<IfcVector3> vertices, int[] indices, bool closed)
    {
        var coords = new StringBuilder();
        for (int v = 0; v < vertices.Count; v++)
        {
            if (v > 0) coords.Append(',');
            var pt = vertices[v];
            coords.Append('(')
                  .Append(StepWriter.RealRoundTrip(pt.X)).Append(',')
                  .Append(StepWriter.RealRoundTrip(pt.Y)).Append(',')
                  .Append(StepWriter.RealRoundTrip(pt.Z)).Append(')');
        }

        int pointListId = w.Add("IFCCARTESIANPOINTLIST3D", $"({coords})");

        var coordIndex = new StringBuilder();
        int triCount = indices.Length / 3;
        for (int i = 0; i < triCount; i++)
        {
            if (i > 0) coordIndex.Append(',');
            coordIndex.Append('(')
                      .Append(indices[i * 3] + 1).Append(',')
                      .Append(indices[i * 3 + 1] + 1).Append(',')
                      .Append(indices[i * 3 + 2] + 1).Append(')');
        }

        return w.Add("IFCTRIANGULATEDFACESET", $"{StepWriter.Ref(pointListId)},$,{(closed ? ".T." : ".F.")},({coordIndex}),$");
    }

    private static int WriteMeshShell(StepWriter w, IReadOnlyList<IfcVector3> vertices, List<int> indices, bool closed)
    {
        var pointIds = new Dictionary<int, int>();
        int PointId(int index)
        {
            if (pointIds.TryGetValue(index, out int id)) return id;
            var pt = vertices[index];
            return pointIds[index] = w.Add("IFCCARTESIANPOINT",
                StepWriter.List(StepWriter.RealRoundTrip(pt.X), StepWriter.RealRoundTrip(pt.Y), StepWriter.RealRoundTrip(pt.Z)));
        }

        var faceIds = new List<int>(indices.Count / 3);
        for (int i = 0; i <= indices.Count - 3; i += 3)
        {
            int i0 = indices[i];
            int i1 = indices[i + 1];
            int i2 = indices[i + 2];

            int loopId = w.Add("IFCPOLYLOOP",
                StepWriter.List(StepWriter.Ref(PointId(i0)), StepWriter.Ref(PointId(i1)), StepWriter.Ref(PointId(i2))));
            int boundId = w.Add("IFCFACEOUTERBOUND", $"{StepWriter.Ref(loopId)},.T.");
            faceIds.Add(w.Add("IFCFACE", StepWriter.List(StepWriter.Ref(boundId))));
        }

        return w.Add(closed ? "IFCCLOSEDSHELL" : "IFCOPENSHELL", StepWriter.List(faceIds.Select(StepWriter.Ref)));
    }

    private readonly record struct SurfaceStyleKey(string Name, double R, double G, double B, double Alpha);

    private int GetOrCreateSurfaceStyle(StepWriter w, IfcMaterial mat, Dictionary<SurfaceStyleKey, int> cache)
    {
        var key = new SurfaceStyleKey(mat.Name, mat.R, mat.G, mat.B, mat.Alpha);
        if (cache.TryGetValue(key, out int existingId))
        {
            return existingId;
        }

        int colorId = w.Add("IFCCOLOURRGB",
            $"$,{StepWriter.Real(mat.R)},{StepWriter.Real(mat.G)},{StepWriter.Real(mat.B)}");
        string colour = StepWriter.Ref(colorId);
        int shadingId = mat.Alpha == 1.0
            ? w.Add("IFCSURFACESTYLESHADING", Schema == IfcSchema.Ifc2x3 ? colour : $"{colour},$")
            : w.Add("IFCSURFACESTYLERENDERING", $"{colour},{StepWriter.Real(1.0 - mat.Alpha)},$,$,$,$,$,$,.NOTDEFINED.");
        int styleId = w.Add("IFCSURFACESTYLE",
            $"{StepWriter.Str(mat.Name)},.BOTH.,({StepWriter.Ref(shadingId)})");

        if (Schema == IfcSchema.Ifc2x3)
            styleId = w.Add("IFCPRESENTATIONSTYLEASSIGNMENT", $"({StepWriter.Ref(styleId)})");
        cache[key] = styleId;
        return styleId;
    }

    private static string ProductTypeForWrite(IfcElement element)
    {
        string? type = element.IfcType;
        if (string.IsNullOrEmpty(type)) return ClassifyElement(element.Name, element.Material?.Name);

        return type;
    }

    // IFC2X3 has neither a layer's name and description nor a layer set's description; IFC4 adds both, and a layer's
    // category and priority.
    private (string Entity, string Arguments) MaterialLayerRecord(int? materialId, IfcMaterialLayer layer)
    {
        string ventilation = layer.RetainedVentilationToken ?? (layer.IsVentilated ? ".T." : ".F.");
        string common = $"{(materialId is int id ? StepWriter.Ref(id) : "$")},{StepWriter.RealRoundTrip(layer.LayerThickness)},{ventilation}";
        if (Schema != IfcSchema.Ifc4) return ("IFCMATERIALLAYER", common);
        string args = $"{common},{StepWriter.Str(layer.Name)},{StepWriter.Str(layer.Description)},{StepWriter.Str(layer.Category)},{layer.Priority?.ToString(CultureInfo.InvariantCulture) ?? "$"}";
        if (layer.EdgeOffsets is not { } offsets) return ("IFCMATERIALLAYER", args);
        string values = StepWriter.List(StepWriter.RealRoundTrip(offsets.Start), StepWriter.RealRoundTrip(offsets.End));
        return ("IFCMATERIALLAYERWITHOFFSETS", $"{args},{offsets.Direction},{values}");
    }

    private string MaterialLayerSetArgs(List<int> layerIds, IfcMaterialLayerSet layerSet)
    {
        string common = $"{StepWriter.List(layerIds.Select(StepWriter.Ref))},{StepWriter.Str(layerSet.AssignedLayerSetName)}";
        return Schema == IfcSchema.Ifc4 ? $"{common},{StepWriter.Str(layerSet.Description)}" : common;
    }

    private int AddIfcProduct(
        StepWriter w,
        string ifcType,
        string guid,
        int ownerHistoryId,
        IfcElement element,
        int placementId,
        int shapeId,
        List<string> saveWarnings,
        (int Id, string Entity, string Tail)? type = null,
        bool writeSubtractionFeature = false)
    {
        string entityName = WrittenClass(ifcType.ToUpperInvariant());
        if (!writeSubtractionFeature && entityName is "IFCOPENINGELEMENT" or "IFCVOIDINGFEATURE")
            entityName = "IFCBUILDINGELEMENTPROXY";
        bool ifc4 = Schema == IfcSchema.Ifc4;
        bool keepTail = element.ImportedSchema == Schema && element.ImportedTail is not null &&
            (element.ImportedEntity == entityName ||
                element.ImportedEntity is { } importedEntity &&
                (importedEntity == entityName + "STANDARDCASE" || importedEntity == entityName + "ELEMENTEDCASE" ||
                    entityName == "IFCOPENINGELEMENT" && importedEntity == "IFCOPENINGSTANDARDCASE"));
        string? retainedTail = keepTail ? WrittenOccurrenceTail(element, entityName, type, saveWarnings) : null;
        if (retainedTail is null && !IfcOccurrenceAttributes.TryGetTail(Schema, entityName, out _))
        {
            if (entityName is "IFCELEMENTASSEMBLY" or "IFCSURFACEFEATURE")
                saveWarnings.Add($"{entityName} '{element.Name}' was saved as IFCBUILDINGELEMENTPROXY because element aggregation is not written.");
            else if (IfcOccurrenceAttributes.Marks(Schema, entityName) is not null)
                saveWarnings.Add($"{entityName} '{element.Name}' was saved as IFCBUILDINGELEMENTPROXY because its required occurrence attributes could not be written.");
            entityName = IfcOccurrenceAttributes.Fallback(Schema, entityName) ?? "IFCBUILDINGELEMENTPROXY";
        }
        // Open also keeps bodiless hosts of the openings and ports written for this occurrence.
        if (shapeId <= 0 && !ProductsImportedWithoutBody.Contains(entityName) &&
            element.Openings.Count == 0 && element.Ports.Count == 0)
        {
            entityName = "IFCBUILDINGELEMENTPROXY";
            retainedTail = null;
        }
        string shapeRef = shapeId > 0 ? StepWriter.Ref(shapeId) : StepWriter.Null;
        string tag = element.Tag ?? element.Id.ToString(CultureInfo.InvariantCulture);
        string commonArgs = $"{StepWriter.Str(guid)},{StepWriter.Ref(ownerHistoryId)},{StepWriter.Str(element.Name)},{StepWriter.Str(element.Description)},{StepWriter.Str(element.ObjectType)},{StepWriter.Ref(placementId)},{shapeRef},{StepWriter.Str(tag)}";
        if (retainedTail is not null) return w.Add(entityName, commonArgs + retainedTail);

        // In IFC4 a type that sets the predefined type sets it for its occurrences.
        string Predefined(string value) => WrittenTypeSupplies(entityName, type, "PredefinedType") ? StepWriter.Null : value;
        return entityName switch
        {
            "IFCWALL" => w.Add("IFCWALL", ifc4 ? $"{commonArgs},$" : commonArgs),
            "IFCSLAB" => w.Add("IFCSLAB", $"{commonArgs},{Predefined(".FLOOR.")}"),
            "IFCCOLUMN" => w.Add("IFCCOLUMN", ifc4 ? $"{commonArgs},$" : commonArgs),
            "IFCBEAM" => w.Add("IFCBEAM", ifc4 ? $"{commonArgs},$" : commonArgs),
            "IFCWINDOW" => w.Add("IFCWINDOW", ifc4 ? $"{commonArgs},$,$,$,$,$" : $"{commonArgs},$,$"),
            "IFCDOOR" => w.Add("IFCDOOR", ifc4 ? $"{commonArgs},$,$,$,$,$" : $"{commonArgs},$,$"),
            "IFCFOOTING" => w.Add("IFCFOOTING", $"{commonArgs},{Predefined(".FOOTING_BEAM.")}"),
            "IFCRAILING" => w.Add("IFCRAILING", $"{commonArgs},{Predefined(".GUARDRAIL.")}"),
            "IFCSTAIR" => w.Add("IFCSTAIR", $"{commonArgs},{Predefined(".STRAIGHT_RUN_STAIR.")}"),
            "IFCROOF" => w.Add("IFCROOF", $"{commonArgs},{Predefined(".FLAT_ROOF.")}"),
            "IFCOPENINGELEMENT" => w.Add("IFCOPENINGELEMENT", ifc4 ? $"{commonArgs},.OPENING." : commonArgs),
            "IFCVIRTUALELEMENT" => w.Add("IFCVIRTUALELEMENT", commonArgs),
            "IFCBUILDINGELEMENTPROXY" => w.Add("IFCBUILDINGELEMENTPROXY", ifc4
                ? $"{commonArgs},{Predefined(".NOTDEFINED.")}"
                : $"{commonArgs},.ELEMENT."),
            _ => AddSchemaProduct(w, entityName, commonArgs),
        };
    }

    // This writer does not emit the axis and restricted representations of standard cases or the parts of
    // elemented cases. The ordinary parent has the same attributes after Tag.
    private static string WrittenClass(string entity)
    {
        foreach (string suffix in (ReadOnlySpan<string>)["STANDARDCASE", "ELEMENTEDCASE"])
        {
            if (!entity.EndsWith(suffix, StringComparison.Ordinal) || entity.Length == suffix.Length + 3) continue;
            return entity[..^suffix.Length];
        }
        return entity;
    }

    // Other classes use their schema defaults for the attributes after Tag.
    private int AddSchemaProduct(StepWriter w, string entity, string commonArgs)
    {
        if (entity != "IFCBUILDINGELEMENTPROXY" && IfcOccurrenceAttributes.TryGetTail(Schema, entity, out string tail))
            return w.Add(entity, commonArgs + tail);
        return w.Add("IFCBUILDINGELEMENTPROXY", Schema == IfcSchema.Ifc4
            ? $"{commonArgs},.NOTDEFINED."
            : $"{commonArgs},.ELEMENT.");
    }

    internal static double? ReadSiQuantity(ReadOnlySpan<char> token, PropertyDecimal? factor)
    {
        // Scale the STEP decimal before rounding to binary64; the raw value or factor alone can overflow.
        if (factor is not { } scale || !IsPropertyReal(token, out _) && !IsPropertyInteger(token)) return null;
        return PropertyDecimal.Parse(token)?.Multiply(scale).DivideAndRound(new PropertyDecimal(1, 0));
    }

    private static bool HasRequiredReinforcementMeasures(string entity) =>
        entity.Equals("IFCREINFORCINGBAR", StringComparison.OrdinalIgnoreCase) ||
        entity.Equals("IFCREINFORCINGMESH", StringComparison.OrdinalIgnoreCase) ||
        entity.Equals("IFCTENDON", StringComparison.OrdinalIgnoreCase);

    private bool WrittenTypeSupplies(string occurrenceEntity, (int Id, string Entity, string Tail)? type, string attribute)
    {
        if (Schema != IfcSchema.Ifc4 || type is not { } written || written.Tail.Length == 0 ||
            !CanAssignProductType(Schema, occurrenceEntity, written.Entity) ||
            !IfcTypeAttributes.TryGetLayout(Schema, written.Entity, out var layout))
            return false;
        int index = Array.FindIndex(layout.Attributes, field => field.Name == attribute);
        if (index < 0) return false;
        var fields = StepEntity.ParseArguments(written.Tail[1..]);
        return index < fields.Count && fields[index] != StepWriter.Null &&
            !fields[index].Equals(".NOTDEFINED.", StringComparison.OrdinalIgnoreCase);
    }

    // The enumerations besides PredefinedType that an IFC4 occurrence and its type both declare, with the positions
    // after Tag of the value and of the label that names a user-defined one (-1 when there is none).
    private static (string Attribute, int Value, int Label)? TypedEnumeration(string entity) => entity switch
    {
        "IFCDOOR" => ("OperationType", 3, 4),
        "IFCWINDOW" => ("PartitioningType", 3, 4),
        "IFCREINFORCINGBAR" => ("BarSurface", 5, -1),
        _ => null,
    };

    // Door operations and window partitionings are read along the product's local axes: a door's +Y determines
    // which side it opens (including rolling up), and window panels are laid out on X and Z.
    private static bool DependsOnLocalAxes(string value) => value.ToUpperInvariant() is not
        ("$" or ".NOTDEFINED." or ".REVOLVING." or ".SINGLE_PANEL.");

    private string? WrittenOccurrenceTail(IfcElement element, string entityName,
        (int Id, string Entity, string Tail)? type, List<string> saveWarnings)
    {
        string tail = element.ImportedTail!;
        if (Schema == IfcSchema.Ifc2x3 && entityName == "IFCBUILDINGELEMENTPROXY" &&
            (tail.Equals(",.COMPLEX.", StringComparison.OrdinalIgnoreCase) ||
                tail.Equals(",.PARTIAL.", StringComparison.OrdinalIgnoreCase)))
        {
            saveWarnings.Add($"{entityName} '{element.Name}' was saved with CompositionType .ELEMENT. instead of {tail[1..]} because element aggregation is not written.");
            return ",.ELEMENT.";
        }
        bool clearPredefined = WrittenTypeSupplies(entityName, type, "PredefinedType");
        bool missingLabel = string.IsNullOrWhiteSpace(element.ObjectType) &&
            tail.Contains(".USERDEFINED.", StringComparison.OrdinalIgnoreCase);
        var typed = Schema == IfcSchema.Ifc4 ? TypedEnumeration(entityName) : null;
        if (!clearPredefined && !missingLabel && typed is null) return tail;
        var marks = IfcOccurrenceAttributes.Marks(Schema, element.ImportedEntity!)!;
        missingLabel &= marks.AsSpan().ContainsAny('P', 'p');
        clearPredefined &= marks.AsSpan().ContainsAny('P', 'p');
        if (!clearPredefined && !missingLabel && typed is null) return tail;

        var fields = StepEntity.ParseArguments(tail[1..]);
        bool changed = false;
        if (missingLabel)
        {
            for (int i = 0; i < marks.Length; i++)
                if (marks[i] is 'P' or 'p' && fields[i].Equals(".USERDEFINED.", StringComparison.OrdinalIgnoreCase))
                {
                    fields[i] = marks[i] == 'P' ? StepWriter.Null : ".NOTDEFINED.";
                    changed = true;
                }
        }
        if (clearPredefined)
        {
            for (int i = 0; i < marks.Length; i++)
                if (marks[i] is 'P' or 'p' && fields[i] != StepWriter.Null)
                {
                    fields[i] = StepWriter.Null;
                    changed = true;
                }
        }
        if (typed is var (attribute, value, label))
        {
            bool supplied = WrittenTypeSupplies(entityName, type, attribute);
            bool misaligned = !supplied && (element.ImportedLocalAxesChanged || element.LocalAxesMirrored) && DependsOnLocalAxes(fields[value]);
            if (misaligned)
                saveWarnings.Add($"{entityName} '{element.Name}' was saved without {attribute} {fields[value]} because the saved placement does not keep the local axes it is read along.");
            if (supplied || misaligned)
            {
                fields[value] = StepWriter.Null;
                if (label >= 0) fields[label] = StepWriter.Null;
                changed = true;
            }
        }
        return changed ? "," + string.Join(',', fields) : tail;
    }

    // Copy only self-contained attributes after Tag. Areas are saved in square metres; a mass, force or pressure
    // has no written unit. IFC2X3 reinforcement needs its required measures and a label for a custom tendon type.
    private static string? ImportedOccurrenceTail(StepEntity element, IfcElement occurrence, IfcSchema schema,
        PropertyDecimal? areaFactor, bool convertLengths, PropertyDecimal? lengthFactor)
    {
        if (IfcOccurrenceAttributes.Marks(schema, element.Type) is not { Length: > 0 } marks || marks.Length != element.ArgumentCount - 8)
            return null;
        bool requiredMeasures = schema == IfcSchema.Ifc2x3 && HasRequiredReinforcementMeasures(element.Type);
        bool isBar = requiredMeasures && element.Type.Equals("IFCREINFORCINGBAR", StringComparison.OrdinalIgnoreCase);
        var tail = new StringBuilder();
        for (int i = 8; i < marks.Length + 8; i++)
        {
            char mark = marks[i - 8];
            var value = element.GetToken(i);
            if (value.IsEmpty || value.SequenceEqual("*")) value = StepWriter.Null;
            if (value[0] != '\'' && value.Contains('#')) return null;
            if (mark == 'l' || mark == 'L' && (convertLengths || requiredMeasures))
            {
                double? measure = ReadSiQuantity(value, lengthFactor);
                if (measure is > 0 and double converted)
                    value = StepWriter.RealQuantity(converted);
                else if (mark == 'L')
                    value = StepWriter.Null;
                else
                    return null;
            }
            else if (requiredMeasures && mark is 'P' or 'p')
            {
                string role = value.ToString().ToUpperInvariant();
                if (role == ".USERDEFINED.")
                {
                    occurrence.ObjectType = DecodeStepLabel(element.GetRaw(4), element.Revision);
                    if (string.IsNullOrWhiteSpace(occurrence.ObjectType))
                    {
                        if (!isBar) return null;
                        role = ".NOTDEFINED.";
                    }
                }
                else if (isBar && role == "$")
                    role = ".NOTDEFINED.";
                else if (role != ".NOTDEFINED." && !(isBar
                    ? role is ".MAIN." or ".SHEAR." or ".LIGATURE." or ".STUD." or ".PUNCHING." or ".EDGE." or ".RING."
                    : role is ".STRAND." or ".WIRE." or ".BAR." or ".COATED."))
                    return null;
                value = role;
            }
            else if (value[0] == '\'')
                value = StepWriter.Str(StepEntity.DecodeString(value, element.Revision));
            else if (mark is 'P' or 'p' && value.Equals(".USERDEFINED.", StringComparison.OrdinalIgnoreCase))
                occurrence.ObjectType = DecodeStepLabel(element.GetRaw(4), element.Revision);
            else if (mark == 'U')
                value = StepWriter.Null;
            else if (mark == 'a' || mark == 'A' && !value.SequenceEqual(StepWriter.Null))
            {
                double? area = ReadSiQuantity(value, areaFactor);
                if (mark == 'a' && area is not >= 0) return null;
                value = area is { } squareMetres ? StepWriter.RealQuantity(squareMetres) : StepWriter.Null;
            }
            tail.Append(',').Append(value);
        }
        return tail.ToString();
    }

    public static string ClassifyElement(string name, string? materialName = null)
    {
        string target = $"{name} {materialName}";

        if (ContainsAny(target, "проем", "отверстие", "opening", "cutout", "void"))
            return "IFCOPENINGELEMENT";
        if (ContainsAny(target, "стена", "стены", "wall", "walls"))
            return "IFCWALL";
        if (ContainsAny(target, "перекрытие", "перекрытия", "плита", "плиты", "floor", "floors", "slab", "slabs"))
            return "IFCSLAB";
        if (ContainsAny(target, "колонна", "колонны", "column", "columns"))
            return "IFCCOLUMN";
        if (ContainsAny(target, "балка", "балки", "beam", "beams", "ригель"))
            return "IFCBEAM";
        if (ContainsAny(target, "арматур", "rebar", "стержень", "каркас"))
            return "IFCREINFORCINGBAR";
        if (ContainsAny(target, "окно", "окна", "window", "windows"))
            return "IFCWINDOW";
        if (ContainsAny(target, "дверь", "двери", "door", "doors"))
            return "IFCDOOR";
        if (ContainsAny(target, "фундамент", "ростверк", "foundation", "footing"))
            return "IFCFOOTING";
        if (ContainsAny(target, "лестница", "лестницы", "stair", "stairs"))
            return "IFCSTAIR";
        if (ContainsAny(target, "ограждение", "ограждения", "railing", "railings", "перила"))
            return "IFCRAILING";
        if (ContainsAny(target, "кровля", "крыша", "roof", "roofs"))
            return "IFCROOF";
        if (ContainsAny(target, "труба", "трубы", "pipe", "pipes"))
            return "IFCPIPESEGMENT";
        if (ContainsAny(target, "воздуховод", "воздуховоды", "duct", "ducts"))
            return "IFCDUCTSEGMENT";

        return "IFCBUILDINGELEMENTPROXY";
    }

    private static string DeriveTypeProduct(string name)
    {
        string elemType = ClassifyElement(name);
        return elemType switch
        {
            "IFCWALL" => "IFCWALLTYPE",
            "IFCSLAB" => "IFCSLABTYPE",
            "IFCCOLUMN" => "IFCCOLUMNTYPE",
            "IFCBEAM" => "IFCBEAMTYPE",
            "IFCREINFORCINGBAR" => "IFCREINFORCINGBARTYPE",
            "IFCWINDOW" => "IFCWINDOWSTYLE",
            "IFCDOOR" => "IFCDOORSTYLE",
            "IFCFOOTING" => "IFCFOOTINGTYPE",
            "IFCRAILING" => "IFCRAILINGTYPE",
            "IFCSTAIR" => "IFCSTAIRFLIGHTTYPE",
            "IFCROOF" => "IFCROOFTYPE",
            "IFCPIPESEGMENT" => "IFCPIPESEGMENTTYPE",
            "IFCDUCTSEGMENT" => "IFCDUCTSEGMENTTYPE",
            _ => "IFCBUILDINGELEMENTPROXYTYPE",
        };
    }

    private static bool ContainsAny(string text, params string[] needles)
    {
        for (int i = 0; i < needles.Length; i++)
        {
            if (text.Contains(needles[i], StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
