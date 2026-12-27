using IfcIO.Core;
using IfcIO.Model;

namespace IfcIO.Patch;

public static partial class IfcPatch
{
    // The copies made by one Extract or Merge, by their source, so that openings, ports, space boundaries and groups
    // refer to the copies
    private sealed class ModelCopy(IEnumerable<IfcModel> sources)
    {
        internal int NextId = 1;
        internal readonly HashSet<string> GlobalIds = new(StringComparer.Ordinal);
        internal readonly List<IfcElement> Replacements = [];
        internal readonly Dictionary<IfcElement, IfcElement> Elements = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<IfcDistributionPort, IfcDistributionPort> _ports = new(ReferenceEqualityComparer.Instance);
        private readonly List<IfcDistributionPort> _portReplacements = [];
        private readonly List<(IfcOpeningElement Opening, IfcElement Filling)> _fillings = [];
        private readonly List<(IfcSpace Source, IfcSpace Copy)> _spaces = [];

        // The elements that the sources' storeys list. A filling among them is copied as that storey's element; any other
        // filling is held only by its opening and is copied with it.
        private readonly HashSet<IfcElement> _listed = new(
            sources.SelectMany(model => model.Storeys).SelectMany(storey => storey.Elements), ReferenceEqualityComparer.Instance);

        // Copies an element of a storey, or a space, with its openings and ports
        internal IfcElement Copy(IfcElement source)
        {
            var copy = CloneElement(source, NextId++, GlobalIds, Replacements);
            Elements[source] = copy;
            foreach (var opening in source.Openings)
            {
                var openingCopy = (IfcOpeningElement)CloneElement(opening, NextId++, GlobalIds, Replacements);
                if (opening.Filling is { } filling)
                {
                    if (_listed.Contains(filling)) _fillings.Add((openingCopy, filling));
                    else openingCopy.Filling = CloneElement(filling, NextId++, GlobalIds, Replacements);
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
                    Position = port.Position,
                    Direction = port.Direction,
                    HostElement = copy,
                };
                _ports[port] = portCopy;
                if (string.IsNullOrEmpty(portCopy.GlobalId) || !GlobalIds.Add(portCopy.GlobalId)) _portReplacements.Add(portCopy);
                copy.Ports.Add(portCopy);
            }
            if (source is IfcSpace space) _spaces.Add((space, (IfcSpace)copy));
            return copy;
        }

        // Links the copies once every element is copied, and gives repeated GlobalIds new values. Fillings, connected
        // ports, space boundaries and group members that were not copied are left out.
        internal void Finish(IEnumerable<IfcModel> groupSources, IfcModel target, bool keepEmptyGroups)
        {
            foreach (var (opening, filling) in _fillings)
                opening.Filling = Elements.GetValueOrDefault(filling);
            foreach (var (source, copy) in _ports)
                copy.ConnectedPort = source.ConnectedPort is { } connected ? _ports.GetValueOrDefault(connected) : null;
            foreach (var (source, copy) in _spaces)
            {
                foreach (var boundary in source.Boundaries)
                {
                    IfcElement? related = null;
                    if (boundary.RelatedBuildingElement is { } element && !Elements.TryGetValue(element, out related)) continue;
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

            foreach (var model in groupSources)
            {
                CopyGroups(model.Groups, target.Groups, group => new IfcGroup(group.Name, group.Description), keepEmptyGroups);
                CopyGroups(model.Systems, target.Systems, system => new IfcSystem(system.Name, system.SystemType)
                {
                    Description = system.Description,
                    PredefinedType = system.PredefinedType,
                }, keepEmptyGroups);
                CopyGroups(model.Zones, target.Zones, zone => new IfcZone(zone.Name, zone.ZoneType) { Description = zone.Description },
                    keepEmptyGroups);
            }

            AssignReplacementGlobalIds(GlobalIds, Replacements);
            foreach (var port in _portReplacements)
            {
                string id;
                do { id = IfcGuid.NewGuid(); }
                while (!GlobalIds.Add(id));
                port.GlobalId = id;
            }
        }

        private void CopyGroups<T>(List<T> sources, List<T> targets, Func<T, T> create, bool keepEmpty) where T : IfcGroup
        {
            foreach (var group in sources)
            {
                var copy = create(group);
                copy.GlobalId = group.GlobalId;
                foreach (var element in group.Elements)
                    if (Elements.TryGetValue(element, out var member)) copy.Elements.Add(member);
                if (group is IfcZone zone && copy is IfcZone zoneCopy)
                    foreach (var space in zone.Spaces)
                        if (Elements.TryGetValue(space, out var member)) zoneCopy.Spaces.Add((IfcSpace)member);
                // An extract keeps a group only when it keeps one of its members; a merge keeps every group
                if (!keepEmpty && copy.Elements.Count == 0 && copy is not IfcZone { Spaces.Count: > 0 }) continue;
                foreach (var pset in group.PropertySets) copy.PropertySets.Add(ClonePropertySet(pset));
                targets.Add(copy);
            }
        }
    }
}
