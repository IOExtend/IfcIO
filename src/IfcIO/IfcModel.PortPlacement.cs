using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static string WritePortPlacement(StepWriter writer, IfcDistributionPort port, int hostPlacementId)
    {
        if (port.HasOmittedPlacement) return "$";

        var direction = port.Direction;
        if (!double.IsFinite(direction.X) || !double.IsFinite(direction.Y) || !double.IsFinite(direction.Z))
            throw new InvalidDataException($"Distribution port '{port.Name}' direction must be finite.");

        int pointId = writer.Add("IFCCARTESIANPOINT", StepWriter.List(StepWriter.RealRoundTrip(port.Position.X),
            StepWriter.RealRoundTrip(port.Position.Y), StepWriter.RealRoundTrip(port.Position.Z)));
        string axis = "$", reference = "$";
        // A zero direction gives no axis: the reader's default applies. For an authored direction,
        // choose X using the rounded Z a reader sees, so a save cannot move Z across a FirstProjAxis limit.
        if (NormalizeDirection(direction) is { } unitAxis)
        {
            axis = StepWriter.Ref(WriteDirection(writer, unitAxis));
            var refAxis = port.PlacementReferenceDirection ?? FirstProjAxis(
                new IfcVector3(AsWritten(unitAxis.X), AsWritten(unitAxis.Y), AsWritten(unitAxis.Z)).Normalized(), null);
            reference = StepWriter.Ref(WriteDirection(writer, refAxis));
        }

        int frameId = writer.Add("IFCAXIS2PLACEMENT3D", $"{StepWriter.Ref(pointId)},{axis},{reference}");
        // The writer uses an identity placement for the host; the port frame is already in model coordinates.
        return StepWriter.Ref(writer.Add("IFCLOCALPLACEMENT", $"{StepWriter.Ref(hostPlacementId)},{StepWriter.Ref(frameId)}"));
    }
}