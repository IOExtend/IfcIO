using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private const int MaxDirectrixDepth = 8;

    /// <summary>
    /// Reads a swept disk directrix: <c>IfcPolyline</c>, <c>IfcIndexedPolyCurve</c> with line and arc segments (IFC4 and
    /// later), <c>IfcTrimmedCurve</c> of an <c>IfcLine</c> or <c>IfcCircle</c>, and <c>IfcCompositeCurve</c> of those.
    /// Anything else, or a curve that is not a connected 3D path, reads as null.
    /// </summary>
    private static IfcDirectrix? ReadDirectrixCurve(GeometryReadContext ctx, StepEntity curve, double tolerance, HashSet<int> active)
    {
        // A cyclic or very deep composite curve is not a curve; do not recurse into it.
        if (active.Count >= MaxDirectrixDepth || !active.Add(curve.Id)) return null;
        try
        {
            if (IsEntity(curve, "IFCPOLYLINE"))
                return ReadLinearDirectrix(ctx, curve, polygonal: false) is { } points ? LinePieces(points) : null;
            if (IsEntity(curve, "IFCINDEXEDPOLYCURVE"))
                return ctx.Schema == IfcSchema.Ifc2x3 ? null : ReadIndexedDirectrix(ctx, curve, tolerance);
            if (IsEntity(curve, "IFCTRIMMEDCURVE")) return ReadTrimmedDirectrix(ctx, curve);
            if (IsEntity(curve, "IFCCOMPOSITECURVE")) return ReadCompositeDirectrix(ctx, curve, tolerance, active);
            return null;
        }
        finally
        {
            active.Remove(curve.Id);
        }
    }

    private static bool IsEntity(StepEntity? entity, string type) =>
        entity is not null && entity.Type.Equals(type, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An <c>IfcIndexedPolyCurve</c> whose segments may be line indices and three-point arc indices. Every straight
    /// leg and every arc takes one unit of parameter. An arc whose three points are collinear is read as the
    /// polyline through them, as the schema asks.
    /// </summary>
    private static IfcDirectrix? ReadIndexedDirectrix(GeometryReadContext ctx, StepEntity curve, double tolerance)
    {
        if (ReadCartesianPointList(ctx, curve.GetRef(0)) is not { Length: >= 2 } coordinates
            || (!curve.IsNullParameter(2) && curve.GetBool(2) != false)) return null;

        const string lineIndex = "IFCLINEINDEX", arcIndex = "IFCARCINDEX";
        if (curve.IsNullParameter(1) || curve.GetRaw(1)?.Contains(arcIndex, StringComparison.OrdinalIgnoreCase) != true)
            return ReadIndexedLinearCurve(curve, coordinates) is { } points ? LinePieces(points) : null;

        var pieces = new List<IfcDirectrixPiece>();
        int lastIndex = -1;
        foreach (string segment in ParseStepList(curve.GetRaw(1)))
        {
            bool arc = segment.StartsWith(arcIndex, StringComparison.OrdinalIgnoreCase);
            if (!arc && !segment.StartsWith(lineIndex, StringComparison.OrdinalIgnoreCase)) return null;
            var wrapper = ParseStepList(segment[(arc ? arcIndex : lineIndex).Length..].TrimStart());
            if (wrapper.Count != 1) return null;
            var indices = ParseStepList(wrapper[0]);
            if (arc ? indices.Count != 3 : indices.Count < 2) return null;

            var corners = new IfcVector3[indices.Count];
            for (int i = 0; i < indices.Count; i++)
            {
                if (!int.TryParse(indices[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int index)
                    || index <= 0 || index > coordinates.Length || coordinates[index - 1] is not IfcVector3 point)
                    return null;
                if (i == 0 && lastIndex != -1 && index != lastIndex) return null; // Segments must be connected.
                lastIndex = index;
                corners[i] = point;
            }

            double parameter = pieces.Count == 0 ? 0 : pieces[^1].End;
            if (arc && IfcDirectrixArc.Through(corners[0], corners[1], corners[2]) is { } through
                && IfcVector3.Cross(corners[1] - corners[0], corners[2] - corners[0]).Length > tolerance * (corners[2] - corners[0]).Length)
            {
                pieces.Add(new IfcDirectrixPiece(parameter, parameter + 1, corners[0], corners[2], through));
                continue;
            }
            for (int i = 0; i + 1 < corners.Length; i++)
                pieces.Add(new IfcDirectrixPiece(parameter + i, parameter + i + 1, corners[i], corners[i + 1], null));
        }
        return IfcDirectrix.Create(pieces);
    }

    /// <summary>
    /// A composite curve. Its parameter accumulates the parametric length of each segment's curve, so segment
    /// <c>k</c> starts where segment <c>k - 1</c> ends. A segment with <c>SameSense = .F.</c> is walked backwards.
    /// Consecutive segments must meet.
    /// </summary>
    private static IfcDirectrix? ReadCompositeDirectrix(GeometryReadContext ctx, StepEntity curve, double tolerance, HashSet<int> active)
    {
        if (ReadReferenceList(curve, 0) is not { Count: >= 1 } segmentIds) return null;
        var parts = new List<IfcDirectrix>(segmentIds.Count);
        double offset = 0;
        foreach (int segmentId in segmentIds)
        {
            if (ctx.Step.Find(segmentId) is not { } segment || !IsEntity(segment, "IFCCOMPOSITECURVESEGMENT")
                || segment.GetBool(1) is not bool sameSense
                || ctx.Step.Find(segment.GetRef(2)) is not { } parent
                || ReadDirectrixCurve(ctx, parent, tolerance, active) is not { } part) return null;

            if (!sameSense) part = part.Reversed();
            part = part.Remapped(offset, offset + (part.End - part.Start));
            offset = part.End;
            if (parts.Count > 0 && (parts[^1].EndPoint - part.StartPoint).Length > tolerance) return null;
            parts.Add(part);
        }
        return IfcDirectrix.Join(parts);
    }

    /// <summary>One trim of an <c>IfcTrimmedCurve</c>: a parameter value, a point, or both.</summary>
    private readonly record struct DirectrixTrim(double? Parameter, IfcVector3? Point);

    /// <summary>
    /// An <c>IfcTrimmedCurve</c> of an <c>IfcLine</c> or <c>IfcCircle</c>. The trimmed curve starts at Trim1 and ends
    /// at Trim2; <c>SenseAgreement</c> chooses between the two arcs of a circle. Its parameter runs from 0 at Trim1
    /// to the distance between the trims in the basis curve's own parameter (angles in the project plane angle unit).
    /// </summary>
    private static IfcDirectrix? ReadTrimmedDirectrix(GeometryReadContext ctx, StepEntity curve)
    {
        if (ctx.Step.Find(curve.GetRef(0)) is not { } basis
            || ReadTrim(ctx, curve.GetRaw(1)) is not { } trim1 || ReadTrim(ctx, curve.GetRaw(2)) is not { } trim2
            || curve.GetBool(3) is not bool senseAgrees) return null;

        // The master representation decides which form wins when both are given.
        bool pointFirst = string.Equals(curve.GetRaw(4), ".CARTESIAN.", StringComparison.OrdinalIgnoreCase);
        if (IsEntity(basis, "IFCLINE")) return TrimLine(ctx, basis, trim1, trim2, pointFirst);
        if (IsEntity(basis, "IFCCIRCLE")) return TrimCircle(ctx, basis, trim1, trim2, senseAgrees, pointFirst);
        return null;
    }

    private static IfcDirectrix? TrimLine(GeometryReadContext ctx, StepEntity line, DirectrixTrim trim1, DirectrixTrim trim2, bool pointFirst)
    {
        var step = ctx.Step;
        if (!TryReadFacetedPoint(step.Find(line.GetRef(0)), out var origin)
            || step.Find(line.GetRef(1)) is not { } vector || !IsEntity(vector, "IFCVECTOR")
            || vector.GetReal(1) is not double magnitude || !double.IsFinite(magnitude) || magnitude <= 0
            || !TryReadTriple(step.Find(vector.GetRef(0)), "IFCDIRECTION", out var orientation)
            || NormalizeDirection(orientation) is not { } unit) return null;

        // IfcLine is Pnt + t * Dir, with the direction scaled to the vector's magnitude.
        var direction = unit * magnitude;
        double? Parameter(DirectrixTrim trim) => !UsePoint(trim, pointFirst) ? trim.Parameter
            : trim.Point is { } point ? IfcVector3.Dot(point - origin, direction) / IfcVector3.Dot(direction, direction) : null;
        if (Parameter(trim1) is not double t1 || Parameter(trim2) is not double t2 || !double.IsFinite(t1) || !double.IsFinite(t2)
            || t1 == t2) return null;

        // The parameter runs from 0 at the first trim to the distance between the trims at the second.
        return IfcDirectrix.Create([new IfcDirectrixPiece(0, Math.Abs(t2 - t1), origin + direction * t1, origin + direction * t2, null)]);
    }

    private static IfcDirectrix? TrimCircle(GeometryReadContext ctx, StepEntity circle, DirectrixTrim trim1, DirectrixTrim trim2,
        bool senseAgrees, bool pointFirst)
    {
        var step = ctx.Step;
        // The directrix of a swept disk is a 3D curve: a circle in a 2D placement has no place in space.
        double radiansPerUnit = ctx.RadiansPerAngleUnit;
        if (circle.GetReal(1) is not double radius || !double.IsFinite(radius) || radius <= 0
            || step.Find(circle.GetRef(0)) is not { } placement || !IsEntity(placement, "IFCAXIS2PLACEMENT3D")
            || !double.IsFinite(radiansPerUnit) || radiansPerUnit <= 0) return null;
        var frame = ParseAxis2Placement(step, placement.Id);

        // Angles in radians about the circle's own axes. Parameter values are in project angle units.
        double? Angle(DirectrixTrim trim)
        {
            if (!UsePoint(trim, pointFirst)) return trim.Parameter * radiansPerUnit;
            if (trim.Point is not { } point) return null;
            var offset = point - frame.Origin;
            return Math.Atan2(IfcVector3.Dot(offset, frame.Y), IfcVector3.Dot(offset, frame.X));
        }
        if (Angle(trim1) is not double a1 || Angle(trim2) is not double a2
            || !double.IsFinite(a1) || !double.IsFinite(a2)) return null;

        // Walk from Trim1 to Trim2 in the sense given. Equal angles close the circle.
        double sweep = senseAgrees ? a2 - a1 : a1 - a2;
        while (sweep <= 0) sweep += Math.Tau;
        if (sweep > Math.Tau + 1e-9) return null;
        sweep = Math.Min(sweep, Math.Tau);

        var arc = new IfcDirectrixArc(frame.Origin, frame.X, frame.Y, radius, a1, senseAgrees ? sweep : -sweep);
        return IfcDirectrix.Create([new IfcDirectrixPiece(0, sweep / radiansPerUnit, arc.At(0), arc.At(1), arc)]);
    }

    // A trim given both ways follows the master representation; a trim given one way follows what it has.
    private static bool UsePoint(DirectrixTrim trim, bool pointFirst) =>
        pointFirst ? trim.Point is not null : trim.Parameter is null;

    /// <summary>The trims of a trimmed curve: <c>(IFCPARAMETERVALUE(1.5))</c>, <c>(#12)</c> or both.</summary>
    private static DirectrixTrim? ReadTrim(GeometryReadContext ctx, string? raw)
    {
        const string parameterValue = "IFCPARAMETERVALUE";
        var items = ParseStepList(raw);
        if (items.Count is < 1 or > 2) return null;
        double? parameter = null;
        IfcVector3? point = null;
        foreach (string item in items)
        {
            if (item.StartsWith('#'))
            {
                if (point is not null || !int.TryParse(item.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                    || !TryReadFacetedPoint(ctx.Step.Find(id), out var value)) return null;
                point = value;
            }
            else if (item.StartsWith(parameterValue, StringComparison.OrdinalIgnoreCase))
            {
                var inner = ParseStepList(item[parameterValue.Length..].TrimStart());
                if (parameter is not null || inner.Count != 1
                    || !double.TryParse(inner[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                    || !double.IsFinite(value)) return null;
                parameter = value;
            }
            else
            {
                return null;
            }
        }
        return new DirectrixTrim(parameter, point);
    }

    private static bool TryReadTriple(StepEntity? entity, string type, out IfcVector3 value)
    {
        value = default;
        if (entity is null || !IsEntity(entity, type) || ParseStepList(entity.GetRaw(0)) is not { Count: 3 } parts) return false;
        var numbers = new double[3];
        for (int i = 0; i < 3; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i])
                || !double.IsFinite(numbers[i])) return false;
        }
        value = new IfcVector3(numbers[0], numbers[1], numbers[2]);
        return true;
    }
}
