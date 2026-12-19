namespace IfcIO.Geometry;

/// <summary>
/// A circular arc in 3D: <c>Center + Radius * (cos(a) * U + sin(a) * V)</c>, where the angle <c>a</c> runs from
/// <see cref="StartAngle"/> over <see cref="Sweep"/> (negative for clockwise about <c>U x V</c>).
/// </summary>
internal sealed record IfcDirectrixArc(
    IfcVector3 Center, IfcVector3 U, IfcVector3 V, double Radius, double StartAngle, double Sweep)
{
    internal IfcVector3 At(double fraction) => Center + Offset(StartAngle + Sweep * fraction) * Radius;

    internal IfcVector3 TangentAt(double fraction)
    {
        double angle = StartAngle + Sweep * fraction;
        var tangent = U * -Math.Sin(angle) + V * Math.Cos(angle);
        return (Sweep < 0 ? -tangent : tangent).Normalized();
    }

    internal IfcDirectrixArc Reversed() => this with { StartAngle = StartAngle + Sweep, Sweep = -Sweep };

    private IfcVector3 Offset(double angle) => U * Math.Cos(angle) + V * Math.Sin(angle);

    /// <summary>The circle through three points, traversed from the first through the second to the third.</summary>
    internal static IfcDirectrixArc? Through(IfcVector3 first, IfcVector3 middle, IfcVector3 last)
    {
        var b = middle - first;
        var c = last - first;
        var normal = IfcVector3.Cross(b, c);
        double area2 = IfcVector3.Dot(normal, normal);
        double scale = Math.Max(IfcVector3.Dot(b, b), IfcVector3.Dot(c, c));
        if (!double.IsFinite(area2) || area2 <= 1e-18 * scale * scale) return null; // Collinear or repeated points.

        var toCenter = IfcVector3.Cross(c * IfcVector3.Dot(b, b) - b * IfcVector3.Dot(c, c), normal) * (0.5 / area2);
        var center = first + toCenter;
        double radius = toCenter.Length;
        if (!double.IsFinite(radius) || radius <= 0) return null;

        var u = (first - center) * (1 / radius);
        var v = IfcVector3.Cross(normal.Normalized(), u);
        var end = last - center;
        double sweep = Math.Atan2(IfcVector3.Dot(end, v), IfcVector3.Dot(end, u));
        if (sweep <= 0) sweep += Math.Tau;
        return new IfcDirectrixArc(center, u, v, radius, 0, sweep);
    }
}

/// <summary>
/// One straight leg or circular arc of a directrix, over the slice [<see cref="Start"/>, <see cref="End"/>]
/// of the curve's parameter domain.
/// </summary>
internal readonly record struct IfcDirectrixPiece(
    double Start, double End, IfcVector3 From, IfcVector3 To, IfcDirectrixArc? Arc)
{
    internal IfcVector3 At(double fraction) =>
        fraction <= 0 ? From : fraction >= 1 ? To : Arc is null ? From * (1 - fraction) + To * fraction : Arc.At(fraction);

    internal IfcVector3 TangentAt(double fraction) =>
        Arc is null ? (To - From).Normalized() : Arc.TangentAt(Math.Clamp(fraction, 0, 1));
}

/// <summary>
/// A bounded 3D curve made of lines and circular arcs with a continuous, increasing parameter domain, as used for
/// the directrix of a swept disk. Each straight leg of a polyline spans one unit of parameter, and each segment of
/// a composite curve spans one unit, as in IFC.
/// </summary>
internal sealed class IfcDirectrix
{
    /// <summary>Number of chords an arc of a full turn is flattened into.</summary>
    internal const int ArcSegmentsPerTurn = 24;

    private readonly IfcDirectrixPiece[] _pieces;

    private IfcDirectrix(IfcDirectrixPiece[] pieces) => _pieces = pieces;

    internal double Start => _pieces[0].Start;

    internal double End => _pieces[^1].End;

    /// <summary>Validates and wraps pieces that follow each other along an increasing parameter domain.</summary>
    internal static IfcDirectrix? Create(IEnumerable<IfcDirectrixPiece> pieces)
    {
        var array = pieces.ToArray();
        if (array.Length == 0) return null;
        for (int i = 0; i < array.Length; i++)
        {
            var piece = array[i];
            if (!double.IsFinite(piece.Start) || !double.IsFinite(piece.End) || piece.End <= piece.Start
                || !IsFinite(piece.From) || !IsFinite(piece.To)
                || (i > 0 && piece.Start != array[i - 1].End)) return null;
        }
        return new IfcDirectrix(array);
    }

    /// <summary>The same curve walked the other way; the parameter domain keeps its extent and increases.</summary>
    internal IfcDirectrix Reversed()
    {
        double sum = Start + End;
        var reversed = new IfcDirectrixPiece[_pieces.Length];
        for (int i = 0; i < _pieces.Length; i++)
        {
            var piece = _pieces[^(i + 1)];
            reversed[i] = new IfcDirectrixPiece(sum - piece.End, sum - piece.Start, piece.To, piece.From, piece.Arc?.Reversed());
        }
        // Equal boundaries must stay equal after the arithmetic above.
        reversed[0] = reversed[0] with { Start = Start };
        reversed[^1] = reversed[^1] with { End = End };
        return new IfcDirectrix(reversed);
    }

    /// <summary>The same curve with its parameter domain mapped linearly onto [<paramref name="start"/>, <paramref name="end"/>].</summary>
    internal IfcDirectrix Remapped(double start, double end)
    {
        double scale = (end - start) / (End - Start);
        double origin = Start;
        var mapped = new IfcDirectrixPiece[_pieces.Length];
        for (int i = 0; i < _pieces.Length; i++)
        {
            var piece = _pieces[i];
            mapped[i] = piece with
            {
                Start = i == 0 ? start : start + (piece.Start - origin) * scale,
                End = i == _pieces.Length - 1 ? end : start + (piece.End - origin) * scale,
            };
        }
        return new IfcDirectrix(mapped);
    }

    /// <summary>Joins curves that are already on consecutive parameter ranges.</summary>
    internal static IfcDirectrix? Join(IEnumerable<IfcDirectrix> parts) => Create(parts.SelectMany(part => part._pieces));

    internal IfcVector3 StartPoint => _pieces[0].From;

    internal IfcVector3 EndPoint => _pieces[^1].To;

    /// <summary>
    /// Flattens the part of the curve between two parameters into a path. Points closer than
    /// <paramref name="tolerance"/> are merged and redundant points on a straight run are dropped.
    /// <paramref name="checkPointCount"/> sees the number of points as they are produced, so a budget can stop a
    /// runaway expansion.
    /// </summary>
    internal List<IfcVector3>? Sample(double start, double end, double tolerance, Action<int> checkPointCount,
        out IfcVector3 startTangent, out IfcVector3 endTangent)
    {
        startTangent = endTangent = IfcVector3.Zero;
        var builder = new IfcPathBuilder(tolerance, checkPointCount);
        bool first = true;
        foreach (var piece in _pieces)
        {
            double from = Math.Max(start, piece.Start), to = Math.Min(end, piece.End);
            if (to <= from) continue;
            double span = piece.End - piece.Start;
            double f0 = (from - piece.Start) / span, f1 = (to - piece.Start) / span;
            if (first) startTangent = piece.TangentAt(f0);
            first = false;
            endTangent = piece.TangentAt(f1);

            int steps = piece.Arc is null ? 1 : ArcSteps(Math.Abs(piece.Arc.Sweep) * (f1 - f0));
            for (int step = 0; step <= steps; step++)
            {
                double f = step == 0 ? f0 : step == steps ? f1 : f0 + (f1 - f0) * step / steps;
                builder.Add(piece.At(f));
            }
        }
        return builder.Points.Count >= 2 ? builder.Points : null;
    }

    /// <summary>Chords needed to flatten an arc of the given angle.</summary>
    internal static int ArcSteps(double sweep) =>
        Math.Clamp((int)Math.Ceiling(sweep * ArcSegmentsPerTurn / Math.Tau - 1e-9), 1, ArcSegmentsPerTurn);

    private static bool IsFinite(IfcVector3 p) => double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);
}

/// <summary>Collects a path: repeated points collapse and a point on the straight line through the previous two replaces the last.</summary>
internal sealed class IfcPathBuilder(double tolerance, Action<int> checkPointCount)
{
    internal List<IfcVector3> Points { get; } = [];

    internal void Add(IfcVector3 point)
    {
        var points = Points;
        if (points.Count > 0 && (point - points[^1]).Length <= tolerance) return;
        if (points.Count >= 2)
        {
            var incoming = (points[^1] - points[^2]).Normalized();
            var outgoing = (point - points[^1]).Normalized();
            if (IfcVector3.Dot(incoming, outgoing) > 0
                && IfcVector3.Cross(incoming, outgoing).Length <= 1e-12)
            {
                points[^1] = point;
                return;
            }
        }
        points.Add(point);
        checkPointCount(points.Count);
    }
}
