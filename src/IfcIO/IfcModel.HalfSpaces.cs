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
            || ReadBoundary2D(ctx, step.Find(entity.GetRef(3))) is not { Count: >= 3 } boundary)
            return null;

        return new IfcPolygonalBoundedHalfSpace(halfSpace, ParseAxis2Placement(step, position.Id), boundary);
    }

    private static List<IfcVector3>? ReadBoundary2D(GeometryReadContext ctx, StepEntity? curve)
    {
        if (curve is null) return null;
        var points = new List<IfcVector3>();
        if (curve.Type.Equals("IFCPOLYLINE", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadReferenceList(curve, 0) is not { Count: >= 3 } ids) return null;
            foreach (int id in ids)
            {
                var point = ctx.Step.Find(id);
                if (point is null || !point.Type.Equals("IFCCARTESIANPOINT", StringComparison.OrdinalIgnoreCase)
                    || ReadCoordinates(point.GetRaw(0)) is not { } xy) return null;
                points.Add(xy);
            }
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
            if (ReadCoordinates(tuples[i]) is not { } xy) return null;
            coordinates[i] = xy;
        }

        if (curve.IsNullParameter(1))
        {
            points.AddRange(coordinates);
            return points;
        }

        // Only straight segments: arcs (IfcArcIndex) are not sampled here.
        foreach (string segment in ParseStepList(curve.GetRaw(1)))
        {
            const string lineIndex = "IFCLINEINDEX";
            if (!segment.StartsWith(lineIndex, StringComparison.OrdinalIgnoreCase)) return null;
            var wrapper = ParseStepList(segment[lineIndex.Length..].TrimStart());
            if (wrapper.Count != 1) return null;
            foreach (string token in ParseStepList(wrapper[0]))
            {
                if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
                    || index <= 0 || index > coordinates.Length) return null;
                // Consecutive segments share their end points; the ring builder drops the repeats.
                points.Add(coordinates[index - 1]);
            }
        }
        return points;

        // Reads "(x,y)" or "(x,y,z)" and keeps x and y.
        static IfcVector3? ReadCoordinates(string? raw)
        {
            var values = ParseStepList(raw);
            if (values.Count is < 2 or > 3
                || !double.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                || !double.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                || !double.IsFinite(x) || !double.IsFinite(y)) return null;
            return new IfcVector3(x, y, 0);
        }
    }
}
