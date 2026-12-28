using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO.Patch;

public static partial class IfcPatch
{
    // Output inventories are shared by all inputs.
    private sealed class CopyOutput(IfcModel target)
    {
        internal int NextId = 1;
        internal IfcLengthUnit LengthUnit => target.LengthUnit;
        internal IfcSchema Schema => target.Schema;
        internal readonly HashSet<string> GlobalIds = new(StringComparer.Ordinal);
        internal readonly List<IfcElement> Replacements = [];
        internal readonly List<IfcDistributionPort> PortReplacements = [];
        internal readonly List<IfcGroup> Groups = [];
        private readonly HashSet<IfcMaterialLayerSet> _layerSets = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<IfcMaterialProfileSet> _profileSets = new(ReferenceEqualityComparer.Instance);

        internal void RegisterMaterials(IfcElement element)
        {
            if (element.MaterialLayerSet is { ForLayerSet: var layers } && _layerSets.Add(layers))
                target.MaterialLayerSets.Add(layers);
            if (element.MaterialProfileSet is { ForProfileSet: var profiles } && _profileSets.Add(profiles))
                target.MaterialProfileSets.Add(profiles);
        }

        internal void Finish()
        {
            var groupReplacements = new List<IfcGroup>();
            foreach (var group in Groups)
                if (string.IsNullOrEmpty(group.GlobalId) || !GlobalIds.Add(group.GlobalId)) groupReplacements.Add(group);

            AssignReplacementGlobalIds(GlobalIds, Replacements);
            foreach (var port in PortReplacements) port.GlobalId = NewId();
            foreach (var group in groupReplacements) group.GlobalId = NewId();
        }

        private string NewId()
        {
            string id;
            do { id = IfcGuid.NewGuid(); }
            while (!GlobalIds.Add(id));
            return id;
        }
    }

    // Each occurrence of an input needs its own remap, even when the same model object is passed twice. The scale
    // converts the input's lengths to the output's length unit.
    private sealed class ModelCopy(IfcModel sourceModel, CopyOutput output, double scale = 1)
    {
        private readonly Dictionary<IfcElement, IfcElement> _elements = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<IfcDistributionPort, IfcDistributionPort> _ports = new(ReferenceEqualityComparer.Instance);
        private readonly List<(IfcOpeningElement Opening, IfcElement Filling)> _fillings = [];
        private readonly List<(IfcSpace Source, IfcSpace Copy)> _spaces = [];

        // The elements that the sources' storeys list. A filling among them is copied as that storey's element; any other
        // filling is held only by its opening and is copied with it.
        private readonly HashSet<IfcElement> _listed = new(
            sourceModel.AllElements, ReferenceEqualityComparer.Instance);

        private IfcElement CopyProduct(IfcElement source)
        {
            if (sourceModel.LengthUnit != output.LengthUnit)
            {
                string? retainedData = source switch
                {
                    IfcSpace => "space",
                    IfcOpeningElement => "opening and its filling",
                    _ when source.Ports.Count != 0 || source.MaterialLayerSet is not null || source.MaterialProfileSet is not null
                        => "ports or material layer/profile usages",
                    _ => null,
                };
                if (retainedData is not null)
                    throw new NotSupportedException(
                        $"Cannot merge {retainedData} for '{source.Name}' from length unit {sourceModel.LengthUnit} into {output.LengthUnit}.");
            }
            IfcModel.CheckCopiedPortHost(source, output.Schema);
            var copy = scale == 1
                ? CloneElement(source, output.NextId++, output.GlobalIds, output.Replacements)
                : ScaledClone(source, output.NextId++, output.GlobalIds, output.Replacements, scale, output.Schema);
            output.RegisterMaterials(copy);
            return copy;
        }

        // Copies an element of a storey, or a space, with its openings and ports
        internal IfcElement Copy(IfcElement source)
        {
            if (_elements.TryGetValue(source, out var existing)) return existing;
            var copy = CopyProduct(source);
            _elements[source] = copy;
            foreach (var opening in source.Openings)
            {
                var openingCopy = (IfcOpeningElement)Copy(opening);
                if (opening.Filling is { } filling)
                {
                    if (_listed.Contains(filling)) _fillings.Add((openingCopy, filling));
                    else openingCopy.Filling = Copy(filling);
                }
                copy.Openings.Add(openingCopy);
            }
            foreach (var port in source.Ports)
            {
                var portCopy = new IfcDistributionPort
                {
                    Id = port.Id,
                    Name = port.Name,
                    Description = port.Description,
                    GlobalId = port.GlobalId,
                    FlowDirection = port.FlowDirection,
                    SystemType = port.SystemType,
                    ObjectType = port.ObjectType,
                    PredefinedType = port.PredefinedType,
                    Position = port.Position,
                    Direction = port.Direction,
                    PlacementReferenceDirection = port.PlacementReferenceDirection,
                    HasOmittedPlacement = port.HasOmittedPlacement,
                    FixedNest = port.FixedNest,
                    FixedNestOrder = port.FixedNestOrder,
                    HostElement = copy,
                };
                _ports[port] = portCopy;
                if (string.IsNullOrEmpty(portCopy.GlobalId) || !output.GlobalIds.Add(portCopy.GlobalId)) output.PortReplacements.Add(portCopy);
                copy.Ports.Add(portCopy);
            }
            if (source is IfcSpace space) _spaces.Add((space, (IfcSpace)copy));
            return copy;
        }

        // Links the copies once every element of this input is copied. Fillings, connected
        // ports, space boundaries and group members that were not copied are left out.
        internal void Finish(IfcModel target, bool keepEmptyGroups)
        {
            foreach (var (opening, filling) in _fillings)
                opening.Filling = _elements.GetValueOrDefault(filling);
            foreach (var (source, copy) in _ports)
            {
                if (source.OutgoingPort is { } related && _ports.TryGetValue(related, out var relatedCopy))
                    copy.TryConnectTo(relatedCopy, source.OutgoingRealizingElement is { } realizing ? _elements.GetValueOrDefault(realizing) : null);
                if (source.ManualPeer is { } manual && _ports.TryGetValue(manual, out var manualCopy))
                    copy.SetManualPeer(manualCopy);
                foreach (var link in source.AuthoredConnections)
                    if (ReferenceEquals(link.First, source) && _ports.TryGetValue(link.Second, out var peerCopy))
                        copy.AddAuthoredConnection(peerCopy);
            }
            foreach (var (source, copy) in _spaces)
            {
                foreach (var boundary in source.Boundaries)
                {
                    IfcElement? related = null;
                    if (boundary.RelatedBuildingElement is { } element && !_elements.TryGetValue(element, out related)) continue;
                    copy.Boundaries.Add(new IfcSpaceBoundary
                    {
                        Name = boundary.Name,
                        Description = boundary.Description,
                        PhysicalOrVirtual = boundary.PhysicalOrVirtual,
                        InternalOrExternal = boundary.InternalOrExternal,
                        RelatedBuildingElement = related,
                        ConnectionGeometry = boundary.ConnectionGeometry,
                    });
                }
            }

            CopyGroups(sourceModel.Groups, target.Groups, group => new IfcGroup(group.Name, group.Description), keepEmptyGroups);
            CopyGroups(sourceModel.Systems, target.Systems, system => new IfcSystem(system.Name, system.SystemType)
            {
                Description = system.Description,
                PredefinedType = system.PredefinedType,
            }, keepEmptyGroups);
            CopyGroups(sourceModel.Zones, target.Zones, zone => new IfcZone(zone.Name, zone.ZoneType) { Description = zone.Description },
                keepEmptyGroups);
        }

        private void CopyGroups<T>(List<T> sources, List<T> targets, Func<T, T> create, bool keepEmpty) where T : IfcGroup
        {
            foreach (var group in sources)
            {
                var copy = create(group);
                copy.GlobalId = group.GlobalId;
                foreach (var element in group.Elements)
                    if (_elements.TryGetValue(element, out var member)) copy.Elements.Add(member);
                if (group is IfcZone zone && copy is IfcZone zoneCopy)
                    foreach (var space in zone.Spaces)
                        if (_elements.TryGetValue(space, out var member)) zoneCopy.Spaces.Add((IfcSpace)member);
                // An extract keeps a group only when it keeps one of its members; a merge keeps every group
                if (!keepEmpty && copy.Elements.Count == 0 && copy is not IfcZone { Spaces.Count: > 0 }) continue;
                foreach (var pset in group.PropertySets) copy.PropertySets.Add(ClonePropertySet(pset));
                output.Groups.Add(copy);
                targets.Add(copy);
            }
        }
    }
}
