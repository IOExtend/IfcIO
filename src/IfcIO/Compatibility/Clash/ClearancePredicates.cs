using System.Numerics;
using IfcIO.Geometry;

namespace IfcIO.Clash;

/// <summary>Filtered determinants of the original binary64 coordinates, for the clearance narrow phase only.</summary>
internal static class ClearancePredicates
{
    // The error of the rounded differences, products and sums is bounded by a small multiple of 2^-53
    // times the sum of the absolute products. Use a stricter filter than a sign test needs because the
    // magnitudes also give distances. Outside the safe product range, use the exact path as well.
    private const double MagnitudeFilter = 1e-5;

    public static double Orient(IfcVector3 a, IfcVector3 b, IfcVector3 c, IfcVector3 p) =>
        Triple(new(a, b), new(a, c), new(a, p));

    public static double Triple(Delta a, Delta b, Delta c)
    {
        var u = a.Value;
        var v = b.Value;
        var w = c.Value;
        double yz = v.Y * w.Z, zy = v.Z * w.Y;
        double zx = v.Z * w.X, xz = v.X * w.Z;
        double xy = v.X * w.Y, yx = v.Y * w.X;
        double value = u.X * (yz - zy) + u.Y * (zx - xz) + u.Z * (xy - yx);
        double permanent = Math.Abs(u.X) * (Math.Abs(yz) + Math.Abs(zy))
                         + Math.Abs(u.Y) * (Math.Abs(zx) + Math.Abs(xz))
                         + Math.Abs(u.Z) * (Math.Abs(xy) + Math.Abs(yx));
        if (Reliable(value, permanent, u, v, w)) return value;
        return ExactVector.Dot(a.Exact, ExactVector.Cross(b.Exact, c.Exact)).ToDouble();
    }

    public static IfcVector3 Cross(Delta a, Delta b) => new(Minor(a, b, 0), Minor(a, b, 1), Minor(a, b, 2));

    public static double Minor(Delta a, Delta b, int drop)
    {
        int i = (drop + 1) % 3, j = (drop + 2) % 3;
        double left = Component(a.Value, i) * Component(b.Value, j);
        double right = Component(a.Value, j) * Component(b.Value, i);
        double value = left - right;
        if (Reliable(value, Math.Abs(left) + Math.Abs(right), a.Value, b.Value, default)) return value;
        return (a.ExactComponent(i) * b.ExactComponent(j) - a.ExactComponent(j) * b.ExactComponent(i)).ToDouble();
    }

    public static double CrossDot(Delta a, Delta b, IfcVector3 normal, Delta c, Delta d)
    {
        var cross = Cross(c, d);
        double value = IfcVector3.Dot(normal, cross);
        double permanent = Math.Abs(normal.X * cross.X) + Math.Abs(normal.Y * cross.Y) + Math.Abs(normal.Z * cross.Z);
        // Each filtered minor has relative error below 1e-10 for normal results. Include this in the dot filter.
        if (double.IsNormal(permanent) && Math.Abs(value) > 1e-9 * permanent) return value;
        return ExactVector.Dot(ExactVector.Cross(a.Exact, b.Exact), ExactVector.Cross(c.Exact, d.Exact)).ToDouble();
    }

    public static double Dot(Delta a, Delta b)
    {
        var u = a.Value;
        var v = b.Value;
        double x = u.X * v.X, y = u.Y * v.Y, z = u.Z * v.Z;
        double value = x + y + z;
        if (Reliable(value, Math.Abs(x) + Math.Abs(y) + Math.Abs(z), u, v, default)) return value;
        return ExactVector.Dot(a.Exact, b.Exact).ToDouble();
    }

    private static bool Reliable(double value, double permanent, IfcVector3 a, IfcVector3 b, IfcVector3 c) =>
        (permanent == 0 || Math.Abs(value) > MagnitudeFilter * permanent)
        && Safe(a.X) && Safe(a.Y) && Safe(a.Z) && Safe(b.X) && Safe(b.Y) && Safe(b.Z) && Safe(c.X) && Safe(c.Y) && Safe(c.Z);

    private static bool Safe(double value) => value == 0 || Math.Abs(value) is >= 1e-100 and <= 1e100;

    private static double Component(IfcVector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    internal readonly struct Delta(IfcVector3 from, IfcVector3 to)
    {
        public IfcVector3 Value { get; } = to - from;

        internal Dyadic ExactComponent(int i)
        {
            double start = Component(from, i), end = Component(to, i);
            return start == end ? default : Dyadic.FromDouble(end) - Dyadic.FromDouble(start);
        }

        internal ExactVector Exact => new(ExactComponent(0), ExactComponent(1), ExactComponent(2));
    }

    internal readonly record struct ExactVector(Dyadic X, Dyadic Y, Dyadic Z)
    {
        public static Dyadic Dot(ExactVector a, ExactVector b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;

        public static ExactVector Cross(ExactVector a, ExactVector b) =>
            new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    }

    // Finite doubles are integers times powers of two. Align their exponents to add without rounding.
    internal readonly record struct Dyadic(BigInteger Significand, int Exponent)
    {
        public int Sign => Significand.Sign;

        public static Dyadic FromDouble(double value)
        {
            if (value == 0) return default;
            long bits = BitConverter.DoubleToInt64Bits(value);
            int exponent = (int)((bits >> 52) & 0x7ff);
            long significand = (bits & 0x000f_ffff_ffff_ffffL) | (exponent == 0 ? 0 : 1L << 52);
            return new(bits < 0 ? -significand : significand, Math.Max(1, exponent) - 1075);
        }

        public static Dyadic operator +(Dyadic a, Dyadic b)
        {
            if (a.Sign == 0) return b;
            if (b.Sign == 0) return a;
            int exponent = Math.Min(a.Exponent, b.Exponent);
            return new((a.Significand << (a.Exponent - exponent)) + (b.Significand << (b.Exponent - exponent)), exponent);
        }

        public static Dyadic operator -(Dyadic a, Dyadic b) => a + new Dyadic(-b.Significand, b.Exponent);
        public static Dyadic operator *(Dyadic a, Dyadic b) => new(a.Significand * b.Significand, a.Exponent + b.Exponent);

        public double ToDouble()
        {
            if (Sign == 0) return 0;
            var magnitude = BigInteger.Abs(Significand);
            // Scale after conversion so a long significand does not overflow before its exponent is applied.
            int shift = Math.Max(0, (int)magnitude.GetBitLength() - 60);
            return Sign * Math.ScaleB((double)(magnitude >> shift), Exponent + shift);
        }
    }
}
