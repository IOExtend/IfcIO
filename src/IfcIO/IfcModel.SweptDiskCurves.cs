using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private const int MaxDirectrixDepth = 8;
    // Count expanded pieces before trimming or simplification; repeated composite members count each time.
    private const int MaxDirectrixPieces = 65_536;

    /// <summary>
    /// Reads a swept disk directrix: <c>IfcPolyline</c>, <c>IfcIndexedPolyCurve</c> with line and arc segments (IFC4 and
    /// later), <c>IfcTrimmedCurve</c> of an <c>IfcLine</c> or <c>IfcCircle</c>, and <c>IfcCompositeCurve</c> of those.
    /// Anything else, or a curve that is not a connected 3D path, reads as null.
    /// </summary>
    private static IfcDirectrix? ReadDirectrixCurve(GeometryReadContext ctx, StepEntity curve, double tolerance,
        HashSet<int> active, ref int remainingPieces)
    {
        // A cyclic or very deep composite curve is not a curve; do not recurse into it.
        if (remainingPieces == 0 || active.Count >= MaxDirectrixDepth || !active.Add(curve.Id)) return null;
        try
        {
            if (IsEntity(curve, "IFCPOLYLINE"))
                return ReadLinearPieces(ctx, curve, polygonal: false, ref remainingPieces);
            if (IsEntity(curve, "IFCINDEXEDPOLYCURVE"))
                return ctx.Schema == IfcSchema.Ifc2x3 ? null : ReadIndexedDirectrix(ctx, curve, tolerance, ref remainingPieces);
            if (IsEntity(curve, "IFCTRIMMEDCURVE"))
            {
                remainingPieces--;
                return ReadTrimmedDirectrix(ctx, curve);
            }
            if (IsEntity(curve, "IFCCOMPOSITECURVE")) return ReadCompositeDirectrix(ctx, curve, tolerance, active, ref remainingPieces);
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
    private static IfcDirectrix? ReadIndexedDirectrix(GeometryReadContext ctx, StepEntity curve, double tolerance, ref int remainingPieces)
    {
        if (ReadCartesianPointList(ctx, curve.GetRef(0)) is not { Length: >= 2 } coordinates
            || (!curve.IsNullParameter(2) && curve.GetBool(2) != false)) return null;

        const string lineIndex = "IFCLINEINDEX", arcIndex = "IFCARCINDEX";
        if (curve.IsNullParameter(1) || curve.GetRaw(1)?.Contains(arcIndex, StringComparison.OrdinalIgnoreCase) != true)
            return ReadIndexedLinearCurve(curve, coordinates, maxPoints: remainingPieces + 1) is { } points
                ? LinePieces(points, ref remainingPieces) : null;

        var pieces = new List<IfcDirectrixPiece>();
        int lastIndex = -1;
        var segments = ParseStepList(curve.GetRaw(1));
        if (segments.Count == 0 || segments.Count > remainingPieces) return null;
        foreach (string segment in segments)
        {
            bool arc = segment.StartsWith(arcIndex, StringComparison.OrdinalIgnoreCase);
            if (!arc && !segment.StartsWith(lineIndex, StringComparison.OrdinalIgnoreCase)) return null;
            var wrapper = ParseStepList(segment[(arc ? arcIndex : lineIndex).Length..].TrimStart());
            if (wrapper.Count != 1) return null;
            var indices = ParseStepList(wrapper[0]);
            if (remainingPieces == 0 || (arc ? indices.Count != 3 : indices.Count < 2 || indices.Count - 1 > remainingPieces)) return null;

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
                remainingPieces--;
                pieces.Add(new IfcDirectrixPiece(parameter, parameter + 1, corners[0], corners[2], through));
                continue;
            }
            int legs = corners.Length - 1;
            if (legs > remainingPieces) return null;
            remainingPieces -= legs;
            for (int i = 0; i < legs; i++)
                pieces.Add(new IfcDirectrixPiece(parameter + i, parameter + i + 1, corners[i], corners[i + 1], null));
        }
        return IfcDirectrix.Create(pieces);
    }

    /// <summary>
    /// A composite curve. Its parameter accumulates the parametric length of each segment's curve, so segment
    /// <c>k</c> starts where segment <c>k - 1</c> ends. A segment with <c>SameSense = .F.</c> is walked backwards.
    /// Consecutive segments must meet.
    /// </summary>
    private static IfcDirectrix? ReadCompositeDirectrix(GeometryReadContext ctx, StepEntity curve, double tolerance,
        HashSet<int> active, ref int remainingPieces)
    {
        if (ReadReferenceList(curve, 0) is not { Count: >= 1 } segmentIds || segmentIds.Count > remainingPieces) return null;
        var parts = new List<IfcDirectrix>(segmentIds.Count);
        double offset = 0;
        string? lastTransition = null;
        foreach (int segmentId in segmentIds)
        {
            if (ctx.Step.Find(segmentId) is not { } segment || !IsEntity(segment, "IFCCOMPOSITECURVESEGMENT")
                || segment.GetBool(1) is not bool sameSense
                || ctx.Step.Find(segment.GetRef(2)) is not { } parent
                || ReadDirectrixCurve(ctx, parent, tolerance, active, ref remainingPieces) is not { } part
                || (sameSense ? part : part.Reversed())?.ShiftedTo(offset) is not { } shifted) return null;

            offset = shifted.End;
            if (parts.Count > 0 && (parts[^1].EndPoint - shifted.StartPoint).Length > tolerance) return null;
            parts.Add(shifted);
            lastTransition = segment.GetRaw(0);
        }
        // A continuous final transition declares an IFC composite closed. Snap only its declared seam,
        // just as internal joins meet within tolerance. An interior trim must not snap to that seam.
        bool closeSeam = lastTransition?.ToUpperInvariant() is ".CONTINUOUS." or ".CONTSAMEGRADIENT." or ".CONTSAMEGRADIENTSAMECURVATURE."
            && (parts[0].StartPoint - parts[^1].EndPoint).Length <= tolerance;
        return IfcDirectrix.Join(parts, closeSeam);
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
        double? Parameter(DirectrixTrim trim) => !UsePoint(trim, pointFirst) ? trim.Parameter
            : trim.Point is { } point ? IfcVector3.Dot(point - origin, unit) / magnitude : null;
        if (Parameter(trim1) is not double t1 || Parameter(trim2) is not double t2 || !double.IsFinite(t1) || !double.IsFinite(t2)
            || t1 == t2) return null;

        // The parameter runs from 0 at the first trim to the distance between the trims at the second.
        return IfcDirectrix.Create([new IfcDirectrixPiece(0, Math.Abs(t2 - t1),
            origin + unit * (magnitude * t1), origin + unit * (magnitude * t2), null)]);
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
            double x = IfcVector3.Dot(offset, frame.X), y = IfcVector3.Dot(offset, frame.Y);
            return double.IsFinite(x) && double.IsFinite(y) && (x != 0 || y != 0) ? Math.Atan2(y, x) : null;
        }
        if (Angle(trim1) is not double a1 || Angle(trim2) is not double a2
            || !double.IsFinite(a1) || !double.IsFinite(a2)) return null;

        // Walk from Trim1 to Trim2 in the sense given. Equal angles close the circle.
        // A trim spans at most one turn, so wrapping in the opposite sense only takes one addition.
        // Subtract parameters before converting the span, so a large common angle does not
        // magnify conversion roundoff in the difference.
        double parameterSpan = !UsePoint(trim1, pointFirst) && !UsePoint(trim2, pointFirst)
            ? trim2.Parameter.GetValueOrDefault() - trim1.Parameter.GetValueOrDefault() : double.NaN;
        double delta = double.IsFinite(parameterSpan) ? parameterSpan * radiansPerUnit : a2 - a1;
        double sweep = senseAgrees ? delta : -delta;
        double magnitude = Math.Abs(sweep);
        if (!double.IsFinite(sweep) || magnitude > Math.Tau + 1e-9) return null;
        // A decimal angle-unit conversion can round a full turn down a few ulps. Recognize
        // it before wrapping a negative sweep, without applying the geometric merge tolerance.
        double roundoff = 8 * (Math.Tau - Math.BitDecrement(Math.Tau));
        bool fullParameterTurn = double.IsFinite(parameterSpan) && Math.Abs(magnitude - Math.Tau) <= roundoff;
        if (fullParameterTurn || sweep == 0 || magnitude >= Math.Tau) sweep = Math.Tau;
        else if (sweep < 0) sweep += Math.Tau;

        var arc = new IfcDirectrixArc(frame.Origin, frame.X, frame.Y, radius,
            Math.Atan2(Math.Sin(a1), Math.Cos(a1)), senseAgrees ? sweep : -sweep);
        var from = arc.At(0);
        // Keep the declared span when snapping the angle, so an explicit EndParam can still reach the seam.
        double end = fullParameterTurn ? Math.Abs(parameterSpan) : sweep / radiansPerUnit;
        return IfcDirectrix.Create([new IfcDirectrixPiece(0, end, from, sweep == Math.Tau ? from : arc.At(1), arc)]);
    }

    // A trim given both ways follows the master representation; a trim given one way follows what it has.
    private static bool UsePoint(DirectrixTrim trim, bool pointFirst) =>
        pointFirst ? trim.Point is not null : trim.Parameter is null;

    /// <summary>The trims of a trimmed curve: <c>(IFCPARAMETERVALUE(1.5))</c>, <c>(#12)</c> or both.</summary>
    private static DirectrixTrim? ReadTrim(GeometryReadContext ctx, string? raw, bool planar = false)
    {
        const string parameterValue = "IFCPARAMETERVALUE";
        var items = ParseStepList(raw);
        if (items.Count is < 1 or > 2) return null;
        double? parameter = null;
        IfcVector3? point = null;
        foreach (string token in items)
        {
            // Print controls may stand between an item, its type name and its number.
            string item = StepWriter.TrimSeparators(token).ToString();
            if (item.StartsWith('#'))
            {
                if (point is not null || !int.TryParse(item.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                    return null;
                if (planar) point = ReadProfileVector(ctx.Step.Find(id), "IFCCARTESIANPOINT", dimensions: 2);
                else if (TryReadFacetedPoint(ctx.Step.Find(id), out var value)) point = value;
                if (point is null) return null;
            }
            else if (item.StartsWith(parameterValue, StringComparison.OrdinalIgnoreCase))
            {
                var inner = ParseStepList(StepWriter.TrimSeparators(item.AsSpan(parameterValue.Length)).ToString());
                if (parameter is not null || inner.Count != 1
                    || !double.TryParse(StepWriter.TrimSeparators(inner[0]), NumberStyles.Float, CultureInfo.InvariantCulture,
                        out double value)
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
