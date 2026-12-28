using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    /// <summary>
    /// Reads an IfcPolygonalBoundedHalfSpace: the base plane in object coordinates, and a closed 2D boundary in the XY
    /// plane of its Position. Returns null when the boundary is not an IfcPolyline or a linear IfcIndexedPolyCurve.
    /// </summary>
    private static IfcPolygonalBoundedHalfSpace? ParsePolygonalBoundedHalfSpace(GeometryReadContext ctx, StepEntity entity)
    {
        var step = ctx.Step;
        if (ParseHalfSpaceSolid(step, entity.Id) is not { } halfSpace
            || step.Find(entity.GetRef(2)) is not { } position
            || !position.Type.Equals("IFCAXIS2PLACEMENT3D", StringComparison.OrdinalIgnoreCase)
            || ReadBoundary2D(ctx, step.Find(entity.GetRef(3)), out bool closed2D) is not { Count: >= 3 } boundary)
            return null;

        return new IfcPolygonalBoundedHalfSpace(halfSpace, ParseAxis2Placement(step, position.Id), boundary)
        {
            HasClosed2DSource = closed2D,
        };
    }

    /// <param name="closed2D">True when the curve is continuous, ends where it starts and has only 2D points.</param>
    private static List<IfcVector3>? ReadBoundary2D(GeometryReadContext ctx, StepEntity? curve, out bool closed2D)
    {
        closed2D = false;
        if (curve is null) return null;
        var points = new List<IfcVector3>();
        bool planar = true, continuous = true;
        if (curve.Type.Equals("IFCPOLYLINE", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadReferenceList(curve, 0) is not { Count: >= 3 } ids) return null;
            foreach (int id in ids)
            {
                var point = ctx.Step.Find(id);
                if (point is null || !point.Type.Equals("IFCCARTESIANPOINT", StringComparison.OrdinalIgnoreCase)
                    || ReadCoordinates(point.GetRaw(0), ref planar) is not { } xy) return null;
                points.Add(xy);
            }
            closed2D = planar && points[0] == points[^1];
            return points;
        }

        if (!curve.Type.Equals("IFCINDEXEDPOLYCURVE", StringComparison.OrdinalIgnoreCase)
            || ctx.Step.Find(curve.GetRef(0)) is not { } list
            || !list.Type.Equals("IFCCARTESIANPOINTLIST2D", StringComparison.OrdinalIgnoreCase)) return null;

        var tuples = ParseStepList(list.GetRaw(0));
        ctx.ChargeVertices(tuples.Count);
        var coordinates = new IfcVector3[tuples.Count];
        for (int i = 0; i < tuples.Count; i++)
        {
            if (ReadCoordinates(tuples[i], ref planar) is not { } xy) return null;
            coordinates[i] = xy;
        }

        if (curve.IsNullParameter(1))
        {
            points.AddRange(coordinates);
            closed2D = planar && points.Count > 0 && points[0] == points[^1];
            return points;
        }

        // Only straight segments: arcs (IfcArcIndex) are not sampled here.
        int firstIndex = 0, lastIndex = 0;
        bool anySegment = false, validSegments = true;
        foreach (string segment in ParseStepList(curve.GetRaw(1)))
        {
            const string lineIndex = "IFCLINEINDEX";
            if (!segment.StartsWith(lineIndex, StringComparison.OrdinalIgnoreCase)) return null;
            var wrapper = ParseStepList(segment[lineIndex.Length..].TrimStart());
            if (wrapper.Count != 1) return null;
            var indices = new List<int>();
            foreach (string token in ParseStepList(wrapper[0]))
            {
                if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
                    || index <= 0 || index > coordinates.Length) return null;
                indices.Add(index);
            }
            // The Consecutive rule joins segments by point index, and requires at least two indices per segment.
            if (indices.Count < 2) validSegments = false;
            if (indices.Count > 0)
            {
                if (!anySegment) firstIndex = indices[0];
                else if (indices[0] != lastIndex) continuous = false;
                lastIndex = indices[^1];
                anySegment = true;
            }
            // Consecutive segments share their end points; the ring builder drops the repeats.
            foreach (int index in indices) points.Add(coordinates[index - 1]);
        }
        closed2D = planar && continuous && validSegments && anySegment && firstIndex == lastIndex;
        return points;

        // Reads "(x,y)" or "(x,y,z)" and keeps x and y; a third value clears planar.
        static IfcVector3? ReadCoordinates(string? raw, ref bool planar)
        {
            var values = ParseStepList(raw);
            planar &= values.Count == 2;
            if (values.Count is < 2 or > 3
                || !double.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                || !double.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                || !double.IsFinite(x) || !double.IsFinite(y)) return null;
            return new IfcVector3(x, y, 0);
        }
    }
}
