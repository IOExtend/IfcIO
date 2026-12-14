using System.Collections.ObjectModel;

namespace IfcIO.Geometry;

/// <summary>A constant-thickness strip along an open, simple 2D polyline, with mitered bends and flat ends.</summary>
public sealed class IfcCenterLineProfileDef : IfcProfileDef
{
    internal const int MaxCurvePoints = 256;
    private readonly ReadOnlyCollection<IfcVector3> _boundary = Array.AsReadOnly(Array.Empty<IfcVector3>());

    public IReadOnlyList<IfcVector3> CurvePoints { get; }
    public double Thickness { get; }
    internal bool IsValid => _boundary.Count != 0 && ProfileType == "AREA";
    internal double Area { get; }

    public IfcCenterLineProfileDef(IReadOnlyList<IfcVector3> points, double thickness, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(points);
        Thickness = thickness;
        ProfileName = name;
        CurvePoints = points.Count <= MaxCurvePoints ? Array.AsReadOnly(points.ToArray()) : [];
        if (CreateStrip(CurvePoints, thickness) is { } strip)
        {
            _boundary = Array.AsReadOnly(strip.Boundary);
            Area = strip.Area;
        }
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16) => IsValid ? _boundary : [];

    private static (IfcVector3[] Boundary, double Area)? CreateStrip(IReadOnlyList<IfcVector3> points, double thickness)
    {
        if (points.Count < 2 || !double.IsFinite(thickness) || thickness <= 0 ||
            points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || p.Z != 0) ||
            points[0] == points[^1])
            return null;

        var offsets = new IfcVector3[points.Count - 1];
        var directions = new IfcVector3[offsets.Length];
        double half = thickness * 0.5;
        double area = 0;
        for (int i = 0; i < offsets.Length; i++)
        {
            var edge = points[i + 1] - points[i];
            double length = double.Hypot(edge.X, edge.Y);
            if (!double.IsFinite(length) || length <= 0) return null;
            directions[i] = new(edge.X / length, edge.Y / length, 0);
            offsets[i] = new(-directions[i].Y, directions[i].X, 0);
            area += length * thickness;
        }
        if (!double.IsFinite(area) || area <= 0) return null;

        var origin = points[0];
        var local = points.Select(p => p - origin).ToArray();
        if (local.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) return null;
        var localScale = local.Max(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)));
        var normalized = local.Select(p => new IfcVector3(p.X / localScale, p.Y / localScale, 0)).ToArray();
        for (int i = 0; i + 1 < normalized.Length; i++)
            for (int j = i + 2; j + 1 < normalized.Length; j++)
                if (Intersects(normalized[i], normalized[i + 1], normalized[j], normalized[j + 1]))
                    return null;

        var ring = new IfcVector3[points.Count * 2];
        for (int i = 0; i < points.Count; i++)
        {
            IfcVector3 offset;
            if (i == 0) offset = offsets[0] * half;
            else if (i == points.Count - 1) offset = offsets[^1] * half;
            else
            {
                double denominator = 1 + IfcVector3.Dot(offsets[i - 1], offsets[i]);
                if (denominator <= 1e-12) return null; // Reversed/nearly reversed path has no stable miter.
                offset = (offsets[i - 1] + offsets[i]) * (half / denominator);
            }

            ring[i] = points[i] - offset;
            ring[ring.Length - 1 - i] = points[i] + offset;
        }

        if (ring.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)) || ring.Distinct().Count() != ring.Length)
            return null;
        // Reject bends where a thick offset doubles back even if the resulting outline is simple.
        for (int i = 0; i < directions.Length; i++)
        {
            if (IfcVector3.Dot(ring[i + 1] - ring[i], directions[i]) <= 0 ||
                IfcVector3.Dot(ring[ring.Length - 2 - i] - ring[ring.Length - 1 - i], directions[i]) <= 0)
                return null;
        }

        int[] indices = Enumerable.Range(0, ring.Length).ToArray();
        return IfcFaceTriangulator.Triangulate(ring, [new(indices, true)], strictPolygon: true) is { Count: > 0 }
            ? (ring, area) : null;
    }

    private static bool Intersects(IfcVector3 a, IfcVector3 b, IfcVector3 c, IfcVector3 d)
    {
        double abC = IfcVector3.Cross(b - a, c - a).Z, abD = IfcVector3.Cross(b - a, d - a).Z;
        double cdA = IfcVector3.Cross(d - c, a - c).Z, cdB = IfcVector3.Cross(d - c, b - c).Z;
        return Math.Sign(abC) * Math.Sign(abD) < 0 && Math.Sign(cdA) * Math.Sign(cdB) < 0 ||
            abC == 0 && Within(a, b, c) || abD == 0 && Within(a, b, d) ||
            cdA == 0 && Within(c, d, a) || cdB == 0 && Within(c, d, b);

        static bool Within(IfcVector3 p, IfcVector3 q, IfcVector3 r) =>
            r.X >= Math.Min(p.X, q.X) && r.X <= Math.Max(p.X, q.X) &&
            r.Y >= Math.Min(p.Y, q.Y) && r.Y <= Math.Max(p.Y, q.Y);
    }
}
