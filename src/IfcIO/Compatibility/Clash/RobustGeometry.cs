using System.Numerics;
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
    private static BigInteger[]? ToIntegers(ReadOnlySpan<double> values)
    {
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

        var result = new BigInteger[values.Length];
        for (int i = 0; i < values.Length; i++)
            result[i] = mantissas[i] == 0 ? BigInteger.Zero : new BigInteger(mantissas[i]) << (exponents[i] - minExponent);
        return result;
    }
}
