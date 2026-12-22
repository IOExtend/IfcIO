using System.Numerics;
using System.Runtime.CompilerServices;
using IfcIO.Geometry;

namespace IfcIO.Clash;

/// <summary>
/// Orientation tests with exact signs and dot products with a small error, for the clearance test. The orientation tests
/// first use floating point with Shewchuk's error bound and fall back to exact integer arithmetic when the sign is in
/// doubt, so they judge the input coordinates exactly as given.
/// </summary>
internal static class RobustGeometry
{
    internal const double Epsilon = 1.1102230246251565e-16; // 2^-53, half the distance from 1 to the next double.
    private const double Orient2DBound = (3.0 + 16.0 * Epsilon) * Epsilon;
    private const double Orient3DBound = (7.0 + 56.0 * Epsilon) * Epsilon;

    // The error bounds hold while the permanent, the sum of the absolute products, is far from underflow and overflow.
    private const double SafeMin = 1e-250;
    private const double SafeMax = 1e250;
    private const double Underflow = 1e-322; // More than twice the smallest subnormal number.

    /// <summary>
    /// The sign of det[x - o, y - o, z - o]: positive when <paramref name="z"/> is on the side of the plane through o, x
    /// and y that cross(x - o, y - o) points to, zero when the four points lie in one plane. <paramref name="value"/> is
    /// the determinant in floating point, for interpolation.
    /// </summary>
    public static int Orient3D(IfcVector3 o, IfcVector3 x, IfcVector3 y, IfcVector3 z, out double value)
    {
        double ax = x.X - o.X, ay = x.Y - o.Y, az = x.Z - o.Z;
        double bx = y.X - o.X, by = y.Y - o.Y, bz = y.Z - o.Z;
        double cx = z.X - o.X, cy = z.Y - o.Y, cz = z.Z - o.Z;
        double bycz = by * cz, bzcy = bz * cy, bzcx = bz * cx, bxcz = bx * cz, bxcy = bx * cy, bycx = by * cx;
        value = ax * (bycz - bzcy) + ay * (bzcx - bxcz) + az * (bxcy - bycx);

        double permanent = Math.Abs(ax) * (Math.Abs(bycz) + Math.Abs(bzcy))
            + Math.Abs(ay) * (Math.Abs(bzcx) + Math.Abs(bxcz))
            + Math.Abs(az) * (Math.Abs(bxcy) + Math.Abs(bycx));
        if (permanent >= SafeMin && permanent <= SafeMax)
        {
            // A product that underflows is off by at most the smallest subnormal number, times the third factor.
            double bound = Orient3DBound * permanent + Underflow * (Math.Abs(ax) + Math.Abs(ay) + Math.Abs(az) + 1);
            if (value > bound) return 1;
            if (-value > bound) return -1;
        }
        else if (permanent == 0 && NoUnderflow(ax, ay, az, bx, by, bz, cx, cy, cz))
        {
            // Then every product is zero because a difference is exactly zero, and so is the determinant.
            return 0;
        }

        return ExactOrient3D(o, x, y, z);
    }

    /// <summary>
    /// The sign of (q - p) × (r - p) in the plane: positive when p, q, r turn counterclockwise, zero when they lie on
    /// one line. <paramref name="value"/> is the cross product in floating point.
    /// </summary>
    public static int Orient2D(double pu, double pv, double qu, double qv, double ru, double rv, out double value)
    {
        double ax = qu - pu, ay = qv - pv, bx = ru - pu, by = rv - pv;
        double left = ax * by, right = ay * bx;
        value = left - right;

        double permanent = Math.Abs(left) + Math.Abs(right);
        if (permanent >= SafeMin && permanent <= SafeMax)
        {
            double bound = Orient2DBound * permanent + Underflow;
            if (value > bound) return 1;
            if (-value > bound) return -1;
        }
        else if (permanent == 0 && NoUnderflow(ax, ay, bx, by))
        {
            return 0;
        }

        return ExactOrient2D(pu, pv, qu, qv, ru, rv);
    }

    /// <summary>
    /// The sum of x[i] * y[i], as accurate as if it were computed in twice the precision and then rounded (the Dot2
    /// algorithm of Ogita, Rump and Oishi). Each product and each addition keeps its rounding error.
    /// </summary>
    public static double Dot(ReadOnlySpan<double> x, ReadOnlySpan<double> y)
    {
        double p = x[0] * y[0];
        double s = Math.FusedMultiplyAdd(x[0], y[0], -p);
        for (int i = 1; i < x.Length; i++)
        {
            double h = x[i] * y[i];
            double r = Math.FusedMultiplyAdd(x[i], y[i], -h);
            double sum = p + h;
            double z = sum - p;
            double q = (p - (sum - z)) + (h - z);
            p = sum;
            s += q + r;
        }
        return p + s;
    }

    /// <summary>
    /// b - a + u * t - v * s, with every product and sum keeping its rounding error, so the result is as accurate as
    /// if it were computed in twice the precision and then rounded.
    /// </summary>
    public static double Combine(double b, double a, double u, double t, double v, double s)
    {
        // Knuth's TwoSum and the fused multiply-add give each sum and product with its exact error.
        double x = b - a;
        double z = x - b;
        double error = (b - (x - z)) + (-a - z);

        double p = u * t;
        error += Math.FusedMultiplyAdd(u, t, -p);
        double y = x + p;
        z = y - x;
        error += (x - (y - z)) + (p - z);

        double q = -v * s;
        error += Math.FusedMultiplyAdd(-v, s, -q);
        double w = y + q;
        z = w - y;
        error += (y - (w - z)) + (q - z);

        return w + error;
    }

    /// <summary>
    /// The length of the vector, scaled by its largest component first so that squaring a tiny or huge component
    /// cannot underflow or overflow.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Norm(IfcVector3 v)
    {
        double squared = v.X * v.X + v.Y * v.Y + v.Z * v.Z;
        return squared >= 1e-290 && squared <= 1e290 ? Math.Sqrt(squared) : ScaledNorm(v);
    }

    private static double ScaledNorm(IfcVector3 v)
    {
        double m = Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));
        if (!(m > 0) || double.IsInfinity(m)) return m;
        double x = v.X / m, y = v.Y / m, z = v.Z / m;
        return m * Math.Sqrt(x * x + y * y + z * z);
    }

    /// <summary>
    /// The sign of |p - q|² - tolerance², exactly: the rounded length decides when it is clearly away from the
    /// tolerance, and exact integer arithmetic otherwise.
    /// </summary>
    public static int CompareDistance(IfcVector3 p, IfcVector3 q, double tolerance)
    {
        double length = Norm(p - q);
        double margin = 1e-12 * (length + Math.Abs(tolerance));
        if (length < tolerance - margin) return -1;
        if (length > tolerance + margin) return 1;
        var v = ToIntegers([p.X, p.Y, p.Z, q.X, q.Y, q.Z, tolerance]);
        if (v is null) return 1;
        BigInteger dx = v[0] - v[3], dy = v[1] - v[4], dz = v[2] - v[5];
        return (dx * dx + dy * dy + dz * dz).CompareTo(v[6] * v[6]);
    }

    /// <summary>
    /// The point where the segment from p to q meets the plane through a, b and c, computed exactly and then rounded.
    /// The segment must cross the plane, with its ends not both in it.
    /// </summary>
    public static IfcVector3 SegmentPlanePoint(IfcVector3 p, IfcVector3 q, IfcVector3 a, IfcVector3 b, IfcVector3 c)
    {
        var v = ToIntegers([p.X, p.Y, p.Z, q.X, q.Y, q.Z, a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z], out int scale);
        if (v is null) return (p + q) * 0.5;
        var (P, Q, A, B, C) = (Vec(v, 0), Vec(v, 3), Vec(v, 6), Vec(v, 9), Vec(v, 12));
        var n = BigVec.Cross(B - A, C - A);
        BigInteger dp = BigVec.Dot(n, P - A), dq = BigVec.Dot(n, Q - A);
        return Weighted(P, Q, dp, dq, scale);
    }

    /// <summary>
    /// The point where the segment from p to q crosses the line through c and d, both lying in one plane, computed
    /// exactly from the signed areas in the coordinate plane that leaves out the axis <paramref name="drop"/>.
    /// </summary>
    public static IfcVector3 SegmentLinePoint(IfcVector3 p, IfcVector3 q, IfcVector3 c, IfcVector3 d, int drop)
    {
        var v = ToIntegers([p.X, p.Y, p.Z, q.X, q.Y, q.Z, c.X, c.Y, c.Z, d.X, d.Y, d.Z], out int scale);
        if (v is null) return (p + q) * 0.5;
        var (P, Q, C, D) = (Vec(v, 0), Vec(v, 3), Vec(v, 6), Vec(v, 9));
        BigInteger dp = Area(C, D, P, drop), dq = Area(C, D, Q, drop);
        return Weighted(P, Q, dp, dq, scale);

        static BigInteger Area(BigVec c, BigVec d, BigVec r, int drop)
        {
            var (cu, cv) = c.Project(drop);
            var (du, dv) = d.Project(drop);
            var (ru, rv) = r.Project(drop);
            return (du - cu) * (rv - cv) - (dv - cv) * (ru - cu);
        }
    }

    /// <summary>
    /// True when two triangles that do not touch are at most <paramref name="tolerance"/> apart, decided exactly. The
    /// shortest distance is between a vertex and the inside of the other face or between two edges, and each candidate
    /// is compared with the tolerance through squared integer quantities, with no square root or division.
    /// </summary>
    public static bool GapWithin(IfcVector3 a0, IfcVector3 a1, IfcVector3 a2, IfcVector3 b0, IfcVector3 b1, IfcVector3 b2,
        double tolerance)
    {
        var v = ToIntegers([a0.X, a0.Y, a0.Z, a1.X, a1.Y, a1.Z, a2.X, a2.Y, a2.Z,
            b0.X, b0.Y, b0.Z, b1.X, b1.Y, b1.Z, b2.X, b2.Y, b2.Z, tolerance]);
        if (v is null || v[18].Sign < 0) return false;
        BigVec[] a = [Vec(v, 0), Vec(v, 3), Vec(v, 6)];
        BigVec[] b = [Vec(v, 9), Vec(v, 12), Vec(v, 15)];
        var t2 = v[18] * v[18];

        for (int i = 0; i < 3; i++)
        {
            if (VertexFaceWithin(a[i], b[0], b[1], b[2], t2) || VertexFaceWithin(b[i], a[0], a[1], a[2], t2)) return true;
        }
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                if (SegmentsWithin(a[i], a[(i + 1) % 3], b[j], b[(j + 1) % 3], t2)) return true;
            }
        }
        return false;
    }

    private static bool VertexFaceWithin(BigVec p, BigVec t0, BigVec t1, BigVec t2, BigInteger tolerance2)
    {
        var n = BigVec.Cross(t1 - t0, t2 - t0);
        var nn = BigVec.Dot(n, n);
        if (nn.IsZero) return false;
        if (BigVec.Dot(BigVec.Cross(t1 - t0, n), p - t0).Sign > 0
            || BigVec.Dot(BigVec.Cross(t2 - t1, n), p - t1).Sign > 0
            || BigVec.Dot(BigVec.Cross(t0 - t2, n), p - t2).Sign > 0)
        {
            return false;
        }
        var offset = BigVec.Dot(n, p - t0);
        return offset * offset <= tolerance2 * nn;
    }

    private static bool SegmentsWithin(BigVec p1, BigVec q1, BigVec p2, BigVec q2, BigInteger tolerance2)
    {
        if (PointSegmentWithin(p1, p2, q2, tolerance2) || PointSegmentWithin(q1, p2, q2, tolerance2)
            || PointSegmentWithin(p2, p1, q1, tolerance2) || PointSegmentWithin(q2, p1, q1, tolerance2))
        {
            return true;
        }

        var d1 = q1 - p1;
        var d2 = q2 - p2;
        var n = BigVec.Cross(d1, d2);
        var nn = BigVec.Dot(n, n);
        if (nn.IsZero) return false;
        var r = p2 - p1;
        var s = BigVec.Dot(BigVec.Cross(r, d2), n);
        var t = BigVec.Dot(BigVec.Cross(r, d1), n);
        if (s.Sign < 0 || s > nn || t.Sign < 0 || t > nn) return false;
        var offset = BigVec.Dot(r, n);
        return offset * offset <= tolerance2 * nn;
    }

    private static bool PointSegmentWithin(BigVec p, BigVec a, BigVec b, BigInteger tolerance2)
    {
        var d = b - a;
        var w = p - a;
        var dd = BigVec.Dot(d, d);
        var t = BigVec.Dot(w, d);
        if (dd.IsZero || t.Sign <= 0) return BigVec.Dot(w, w) <= tolerance2;
        if (t >= dd)
        {
            var e = p - b;
            return BigVec.Dot(e, e) <= tolerance2;
        }
        var c = BigVec.Cross(d, w);
        return BigVec.Dot(c, c) <= tolerance2 * dd;
    }

    private static BigVec Vec(BigInteger[] v, int i) => new(v[i], v[i + 1], v[i + 2]);

    /// <summary>(Q·dp - P·dq) / (dp - dq), the point of the segment where a quantity that is dp at P and dq at Q is zero.</summary>
    private static IfcVector3 Weighted(BigVec p, BigVec q, BigInteger dp, BigInteger dq, int scale)
    {
        var den = dp - dq;
        if (den.IsZero) return new IfcVector3(ToDouble(p.X, 1, scale), ToDouble(p.Y, 1, scale), ToDouble(p.Z, 1, scale));
        return new IfcVector3(
            ToDouble(q.X * dp - p.X * dq, den, scale),
            ToDouble(q.Y * dp - p.Y * dq, den, scale),
            ToDouble(q.Z * dp - p.Z * dq, den, scale));
    }

    /// <summary>num / den × 2^scale as a double, within one unit in the last place.</summary>
    private static double ToDouble(BigInteger num, BigInteger den, int scale)
    {
        if (num.IsZero) return 0;
        int sign = num.Sign * den.Sign;
        num = BigInteger.Abs(num);
        den = BigInteger.Abs(den);
        int shift = 64 - (int)(num.GetBitLength() - den.GetBitLength());
        var quotient = shift >= 0 ? (num << shift) / den : num / (den << -shift);
        return sign * Math.ScaleB((double)quotient, scale - shift);
    }

    /// <summary>A vector of integers, for the exact tests.</summary>
    private readonly record struct BigVec(BigInteger X, BigInteger Y, BigInteger Z)
    {
        public static BigVec operator -(BigVec a, BigVec b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public static BigInteger Dot(BigVec a, BigVec b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static BigVec Cross(BigVec a, BigVec b) =>
            new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

        public (BigInteger U, BigInteger V) Project(int drop) => drop switch
        {
            0 => (Y, Z),
            1 => (Z, X),
            _ => (X, Y),
        };
    }

    /// <summary>n · (p - a), computed from the coordinates of p and a without first rounding their difference.</summary>
    public static double Offset(IfcVector3 n, IfcVector3 p, IfcVector3 a) =>
        Dot([n.X, n.Y, n.Z, n.X, n.Y, n.Z], [p.X, p.Y, p.Z, -a.X, -a.Y, -a.Z]);

    /// <summary>
    /// The sign of n · (p - a). The rounded sum decides when it is far enough from zero for its error bound, and the
    /// compensated one otherwise.
    /// </summary>
    public static int OffsetSign(IfcVector3 n, IfcVector3 p, IfcVector3 a)
    {
        double x1 = n.X * p.X, y1 = n.Y * p.Y, z1 = n.Z * p.Z, x2 = n.X * a.X, y2 = n.Y * a.Y, z2 = n.Z * a.Z;
        double value = ((x1 + y1) + z1) - ((x2 + y2) + z2);
        double bound = 8 * Epsilon * (Math.Abs(x1) + Math.Abs(y1) + Math.Abs(z1) + Math.Abs(x2) + Math.Abs(y2) + Math.Abs(z2));
        if (value > bound) return 1;
        if (-value > bound) return -1;
        return Math.Sign(Offset(n, p, a));
    }

    /// <summary>True when each value is zero or large enough that a product of up to three of them cannot underflow.</summary>
    private static bool NoUnderflow(params ReadOnlySpan<double> values)
    {
        foreach (double d in values)
        {
            if (d != 0 && !(Math.Abs(d) >= 1e-90)) return false;
        }
        return true;
    }

    private static int ExactOrient3D(IfcVector3 o, IfcVector3 x, IfcVector3 y, IfcVector3 z)
    {
        Span<double> values = [o.X, o.Y, o.Z, x.X, x.Y, x.Z, y.X, y.Y, y.Z, z.X, z.Y, z.Z];
        var v = ToIntegers(values);
        if (v is null) return 0;
        BigInteger ax = v[3] - v[0], ay = v[4] - v[1], az = v[5] - v[2];
        BigInteger bx = v[6] - v[0], by = v[7] - v[1], bz = v[8] - v[2];
        BigInteger cx = v[9] - v[0], cy = v[10] - v[1], cz = v[11] - v[2];
        return (ax * (by * cz - bz * cy) + ay * (bz * cx - bx * cz) + az * (bx * cy - by * cx)).Sign;
    }

    private static int ExactOrient2D(double pu, double pv, double qu, double qv, double ru, double rv)
    {
        Span<double> values = [pu, pv, qu, qv, ru, rv];
        var v = ToIntegers(values);
        if (v is null) return 0;
        return ((v[2] - v[0]) * (v[5] - v[1]) - (v[3] - v[1]) * (v[4] - v[0])).Sign;
    }

    /// <summary>
    /// The values as integers on one scale: each double is an integer times a power of two, and all are multiplied by
    /// the power of two that makes the smallest of those powers one. Null when a value is not finite.
    /// </summary>
    private static BigInteger[]? ToIntegers(ReadOnlySpan<double> values) => ToIntegers(values, out _);

    private static BigInteger[]? ToIntegers(ReadOnlySpan<double> values, out int scale)
    {
        scale = 0;
        Span<long> mantissas = stackalloc long[values.Length];
        Span<int> exponents = stackalloc int[values.Length];
        int minExponent = int.MaxValue;
        for (int i = 0; i < values.Length; i++)
        {
            double d = values[i];
            if (!double.IsFinite(d)) return null;
            long bits = BitConverter.DoubleToInt64Bits(d);
            int exponent = (int)((bits >> 52) & 0x7FF);
            long mantissa = bits & 0xF_FFFF_FFFF_FFFFL;
            if (exponent == 0) exponent = 1;
            else mantissa |= 1L << 52;
            exponent -= 1075;
            mantissas[i] = bits < 0 ? -mantissa : mantissa;
            exponents[i] = exponent;
            if (mantissa != 0) minExponent = Math.Min(minExponent, exponent);
        }

        if (minExponent == int.MaxValue) minExponent = 0;
        scale = minExponent;
        var result = new BigInteger[values.Length];
        for (int i = 0; i < values.Length; i++)
            result[i] = mantissas[i] == 0 ? BigInteger.Zero : new BigInteger(mantissas[i]) << (exponents[i] - minExponent);
        return result;
    }
}
