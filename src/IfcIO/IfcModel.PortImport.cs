using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    // Spaces, openings and the elements that fill openings carry ports too.
    internal IEnumerable<IfcElement> PortHosts => AllElements.Concat(AllSpaces).Concat(AllOpenings)
        .Concat(AllOpenings.Select(o => o.Filling).OfType<IfcElement>());

    // Ports nested in another port, or in an object that is not imported such as an element type, cannot be kept. Each
    // such nest is recorded on the imported occurrences whose export would lose it, so that an extracted model carries
    // it only with them.
    private static void RecordUnimportedPortNests(StepFile step, IfcModel model,
        Dictionary<int, IfcElement> elementsById, Dictionary<int, IfcDistributionPort> ports)
    {
        bool IsPort(int id) => step.Find(id)?.Type.Equals("IFCDISTRIBUTIONPORT", StringComparison.OrdinalIgnoreCase) == true;
        var nests = new List<(int RelationId, int OwnerId, List<int> PortIds)>();
        foreach (var nesting in step.IndexedOfType("IFCRELNESTS"))
        {
            if (StepEntity.ParseRef(nesting.GetToken(4)) is not int ownerId || elementsById.ContainsKey(ownerId)) continue;
            var portIds = nesting.GetTokenRefList(5).FindAll(IsPort);
            if (portIds.Count > 0) nests.Add((nesting.Id, ownerId, portIds));
        }
        if (nests.Count == 0) return;

        // From a port to the element or port that holds it, and from a type to its occurrences.
        var above = new Dictionary<int, List<int>>();
        void Link(int id, int holder)
        {
            if (!above.TryGetValue(id, out var holders)) above[id] = holders = [];
            holders.Add(holder);
        }
        foreach (var relation in step.IndexedOfType("IFCRELCONNECTSPORTTOELEMENT"))
            if (StepEntity.ParseRef(relation.GetToken(4)) is int portId && StepEntity.ParseRef(relation.GetToken(5)) is int elementId)
                Link(portId, elementId);
        foreach (var nesting in step.IndexedOfType("IFCRELNESTS"))
            if (StepEntity.ParseRef(nesting.GetToken(4)) is int holderId)
                foreach (int id in nesting.GetTokenRefList(5))
                    if (IsPort(id)) Link(id, holderId);
        foreach (var relation in step.IndexedOfType("IFCRELDEFINESBYTYPE"))
            if (StepEntity.ParseRef(relation.GetToken(5)) is int typeId)
                foreach (int id in relation.GetTokenRefList(4))
                    Link(typeId, id);

        var hosts = model.PortHosts.ToHashSet();
        var visited = new HashSet<int>();
        var pending = new Stack<int>();
        var omittedNests = new Dictionary<int, List<int>>();
        var warnings = new List<string>();
        int? refused = null;
        bool carried = false;
        foreach (var (relationId, ownerId, portIds) in nests)
        {
            if (IsPort(ownerId))
            {
                refused ??= relationId;
                pending.Push(ownerId);
                foreach (int id in portIds) pending.Push(id);
                while (pending.TryPop(out int id))
                {
                    if (!visited.Add(id)) continue;
                    if (elementsById.TryGetValue(id, out var element))
                    {
                        if (!hosts.Contains(element)) continue;
                        element.UnsupportedPortNestingId ??= relationId;
                        carried = true;
                    }
                    else if (above.TryGetValue(id, out var holders))
                    {
                        foreach (int holder in holders) pending.Push(holder);
                    }
                }
            }
            else if (portIds.Exists(id => !ports.TryGetValue(id, out var port) || port.HostElement is null))
            {
                if (!omittedNests.TryGetValue(ownerId, out var relationIds)) omittedNests[ownerId] = relationIds = [];
                relationIds.Add(relationId);
            }
        }

        // One object may nest its ports in several relations: its one warning names them all.
        foreach (var (ownerId, relationIds) in omittedNests)
        {
            if (step.Find(ownerId) is not { } owner) continue;
            string warning = $"Ports nested in {owner.Type} '{owner.GetString(2)}' by source IfcRelNests {string.Join(", ", relationIds.Select(id => $"#{id}"))} are not written: the port nesting on that object is not imported.";
            bool held = false;
            foreach (int id in above.GetValueOrDefault(ownerId) ?? [])
            {
                if (!elementsById.TryGetValue(id, out var element) || !hosts.Contains(element)) continue;
                element.AddUnimportedPortWarning(warning);
                held = true;
            }
            if (!held) warnings.Add(warning);
        }

        // With no occurrence to carry them, the refusal and the warnings stay with the model as a whole.
        if (!carried) model.UnsupportedPortNestingId = refused;
        model.UnimportedPortWarnings = warnings;
    }
}
