using IfcIO.Core;
using IfcIO.Model;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static List<IfcAuthoredPortConnection> UnorderedPortConnections(
        IEnumerable<IfcDistributionPort> ports, Func<IfcDistributionPort, bool> includes)
    {
        var links = new List<IfcAuthoredPortConnection>();
        var manualPairs = new HashSet<IfcAuthoredPortConnection>();
        foreach (var port in ports)
        {
            foreach (var link in port.AuthoredConnections)
                if (ReferenceEquals(port, link.First) && includes(link.Second)) links.Add(link);
            if (port.ManualPeer is { } peer && includes(peer) && !manualPairs.Contains(new(peer, port)))
            {
                var link = new IfcAuthoredPortConnection(port, peer);
                manualPairs.Add(link);
                links.Add(link);
            }
        }
        return links;
    }

    private static bool?[]? ResolveAuthoredPortDirections(List<IfcAuthoredPortConnection> links, Func<IfcDistributionPort, bool> includes)
    {
        // At most one incoming and one outgoing link are allowed. Once one edge of an authored path
        // or cycle is oriented, the rest are forced. Try both directions without changing the model.
        var incident = new Dictionary<IfcDistributionPort, List<int>>();
        for (int i = 0; i < links.Count; i++)
        {
            var (first, second) = links[i];
            if (ReferenceEquals(first, second) || !Add(first, i) || !Add(second, i)) return null;
        }

        var forwards = new bool?[links.Count];
        var pending = new Stack<(int Index, bool Forward)>();
        var trial = new List<int>();
        for (int i = 0; i < links.Count; i++)
        {
            if (forwards[i].HasValue || TryDirection(i, true)) continue;
            foreach (int index in trial) forwards[index] = null;
            if (!TryDirection(i, false)) return null;
        }
        return forwards;

        bool Add(IfcDistributionPort port, int index)
        {
            if (!incident.TryGetValue(port, out var indices)) incident[port] = indices = new List<int>(2);
            indices.Add(index);
            return indices.Count <= 2;
        }

        bool TryDirection(int start, bool direction)
        {
            pending.Clear();
            trial.Clear();
            pending.Push((start, direction));
            while (pending.TryPop(out var item))
            {
                var (index, forward) = item;
                if (forwards[index] is bool already)
                {
                    if (already != forward) return false;
                    continue;
                }
                var (first, second) = links[index];
                forwards[index] = forward;
                trial.Add(index);
                if (!UseRole(first, index, outgoing: forward) || !UseRole(second, index, outgoing: !forward)) return false;
            }
            return true;
        }

        bool UseRole(IfcDistributionPort port, int index, bool outgoing)
        {
            if (port.FlowDirection == (outgoing ? IfcFlowDirection.Sink : IfcFlowDirection.Source)) return false;
            var fixedPeer = outgoing ? port.OutgoingPort : port.IncomingPort;
            if (fixedPeer is not null && includes(fixedPeer)) return false;
            var adjacent = incident[port];
            if (adjacent.Count == 2)
            {
                int next = adjacent[0] == index ? adjacent[1] : adjacent[0];
                pending.Push((next, ReferenceEquals(links[next].First, port) != outgoing));
            }
            return true;
        }
    }

    private void ReadPortConnections(StepFile step, Dictionary<int, IfcDistributionPort> ports,
        Dictionary<int, IfcElement> elements)
    {
        foreach (var relation in step.IndexedOfType("IFCRELCONNECTSPORTS"))
        {
            int? fromId = StepEntity.ParseRef(relation.GetToken(4));
            int? toId = StepEntity.ParseRef(relation.GetToken(5));
            IfcElement? realizingElement = null;
            if (StepEntity.ParseRef(relation.GetToken(6)) is int realizingId
                && (!elements.TryGetValue(realizingId, out realizingElement) || realizingElement is IfcSpace))
            {
                _unretainedPortRelationship ??= $"Cannot retain the realizing element #{realizingId} of port connection #{relation.Id}.";
            }
            if (fromId is int from && ports.TryGetValue(from, out var relating)
                && toId is int to && ports.TryGetValue(to, out var related)
                && relating.TryConnectTo(related, realizingElement) && relating.HostElement is not null && related.HostElement is not null)
                continue;
            _unretainedPortRelationship ??= $"Cannot retain port connection #{relation.Id}: it lacks a supported endpoint or repeats a port endpoint role.";
        }
    }

    private static void WritePortConnections(StepWriter writer, Dictionary<IfcDistributionPort, int> ports,
        Dictionary<IfcElement, int> elements, int ownerHistoryId)
    {
        void Write(int from, int to, string realizing = "$") => writer.Add("IFCRELCONNECTSPORTS",
            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(from)},{StepWriter.Ref(to)},{realizing}");

        foreach (var (port, from) in ports)
        {
            if (port.OutgoingPort is not { } related || !ports.TryGetValue(related, out int to)) continue;
            string realizing = port.OutgoingRealizingElement is { } element && elements.TryGetValue(element, out int elementId)
                ? StepWriter.Ref(elementId) : "$";
            Write(from, to, realizing);
        }

        var links = UnorderedPortConnections(ports.Keys, ports.ContainsKey);
        if (links.Count == 0) return;
        var forwards = ResolveAuthoredPortDirections(links, ports.ContainsKey)
            ?? throw new NotSupportedException("Cannot write authored port connections: the current flow directions and existing STEP links leave no compatible endpoint roles.");
        for (int i = 0; i < links.Count; i++)
        {
            var (first, second) = links[i];
            if (forwards[i] == true) Write(ports[first], ports[second]);
            else Write(ports[second], ports[first]);
        }
    }
}
