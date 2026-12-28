using IfcIO.Core;
using IfcIO.Model;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static (IfcDistributionPort From, IfcDistributionPort To, bool FixedDirection) OrientAuthoredPortConnection(
        IfcDistributionPort first, IfcDistributionPort second)
    {
        bool forward = first.FlowDirection != IfcFlowDirection.Sink && second.FlowDirection != IfcFlowDirection.Source;
        bool reverse = second.FlowDirection != IfcFlowDirection.Sink && first.FlowDirection != IfcFlowDirection.Source;
        return reverse && !forward ? (second, first, true) : (first, second, forward && !reverse);
    }

    private void ReadPortConnections(StepFile step, Dictionary<int, IfcDistributionPort> ports)
    {
        foreach (var relation in step.IndexedOfType("IFCRELCONNECTSPORTS"))
        {
            int? fromId = StepEntity.ParseRef(relation.GetToken(4));
            int? toId = StepEntity.ParseRef(relation.GetToken(5));
            if (fromId is int from && ports.TryGetValue(from, out var relating)
                && toId is int to && ports.TryGetValue(to, out var related)
                && relating.TryConnectTo(related) && relating.HostElement is not null && related.HostElement is not null)
                continue;
            _unretainedPortRelationship ??= $"Cannot retain port connection #{relation.Id}: it lacks a supported endpoint or repeats a port endpoint role.";
        }
    }

    private static void WritePortConnections(StepWriter writer, Dictionary<IfcDistributionPort, int> ports, int ownerHistoryId)
    {
        void Write(int from, int to) => writer.Add("IFCRELCONNECTSPORTS",
            $"{StepWriter.Str(IfcGuid.NewGuid())},{StepWriter.Ref(ownerHistoryId)},$,$,{StepWriter.Ref(from)},{StepWriter.Ref(to)},$");

        HashSet<int>? usedFrom = null;
        HashSet<int>? usedTo = null;
        bool hasManual = ports.Keys.Any(port => port.ManualPeer is not null);
        if (hasManual)
        {
            usedFrom = [];
            usedTo = [];
        }
        foreach (var (port, from) in ports)
        {
            if (port.OutgoingPort is not { } related || !ports.TryGetValue(related, out int to)) continue;
            Write(from, to);
            usedFrom?.Add(from);
            usedTo?.Add(to);
        }
        if (usedFrom is null || usedTo is null) return;

        // The legacy setter can establish a pair from either or both sides. Only those pairs are unordered.
        var manualPairs = new HashSet<(int, int)>();
        foreach (var (port, portId) in ports)
        {
            if (port.ManualPeer is not { } peer || !ports.TryGetValue(peer, out int peerId)
                || !manualPairs.Add((Math.Min(portId, peerId), Math.Max(portId, peerId)))) continue;
            var (fromPort, _, fixedDirection) = OrientAuthoredPortConnection(port, peer);
            int from = ReferenceEquals(fromPort, port) ? portId : peerId;
            int to = from == portId ? peerId : portId;
            if (!fixedDirection && (usedFrom.Contains(from) || usedTo.Contains(to))) (from, to) = (to, from);
            if (from == to || !usedFrom.Add(from) || !usedTo.Add(to))
                throw new NotSupportedException($"Cannot write the connection from '{port.Name}' to '{peer.Name}': the port endpoint roles are already occupied or identical.");
            Write(from, to);
        }
    }
}
