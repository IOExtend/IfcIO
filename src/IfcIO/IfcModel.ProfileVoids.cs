using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static IfcArbitraryProfileDefWithVoids? ParseProfileWithVoids(StepFile step, StepEntity entity, string name)
    {
        if (!string.Equals(entity.GetRaw(0), ".AREA.", StringComparison.OrdinalIgnoreCase)) return null;

        int remaining = IfcFaceTriangulator.MaxFaceVertices;
        if (ReadLoop(entity.GetRef(2)) is not { } outer ||
            ReadCompleteRefs(entity, 3) is not { Count: > 0 } innerRefs)
            return null;

        var holes = new List<List<IfcVector3>>();
        foreach (int id in innerRefs)
        {
            if (ReadLoop(id) is not { } hole) return null;
            holes.Add(hole);
        }
        var profile = new IfcArbitraryProfileDefWithVoids(outer, holes, name);
        return profile.TriangulatedCap is not null ? profile : null;

        List<IfcVector3>? ReadLoop(int? id)
        {
            var curve = step.Find(id);
            if (curve is null || !curve.Type.Equals("IFCPOLYLINE", StringComparison.OrdinalIgnoreCase) ||
                ReadCompleteRefs(curve, 0) is not { Count: >= 4 } ids || ids.Count - 1 > remaining)
                return null;

            var points = new List<IfcVector3>(ids.Count);
            foreach (int pointId in ids)
            {
                var point = step.Find(pointId);
                if (point is null || !point.Type.Equals("IFCCARTESIANPOINT", StringComparison.OrdinalIgnoreCase) ||
                    point.GetRaw(0) is not { Length: >= 2 } raw || raw[0] != '(' || raw[^1] != ')')
                    return null;
                var coords = StepEntity.ParseArguments(raw[1..^1]);
                if (coords.Count != 2 ||
                    !double.TryParse(coords[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                    !double.TryParse(coords[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
                    !double.IsFinite(x) || !double.IsFinite(y))
                    return null;
                points.Add(new(x, y, 0));
            }
            if (points[0] != points[^1]) return null;
            points.RemoveAt(points.Count - 1);
            remaining -= points.Count;
            return points;
        }

        static List<int>? ReadCompleteRefs(StepEntity record, int index)
        {
            var refs = record.GetRefList(index);
            if (record.GetRaw(index) is not { Length: >= 2 } raw || raw[0] != '(' || raw[^1] != ')' ||
                StepEntity.ParseArguments(raw[1..^1]).Count != refs.Count)
                return null;
            return refs;
        }
    }
}
