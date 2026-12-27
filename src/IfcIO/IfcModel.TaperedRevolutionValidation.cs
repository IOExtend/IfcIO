using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    // In each angular wedge use a projective chart (1/r, axial/r) on each
    // boundary ray. The angular coordinate is v/u in the wedge bisector frame.
    // Both boundary rays have the same cosine to the bisector, so their chart
    // coordinates have the same common scale. Every triangle edge intersects
    // an interior ray in a point that moves linearly in this chart. The slice
    // has eight vertices: four corresponding corner edges and four diagonals.
    // Prove that every pair of slice segments is separated throughout the wedge.
    private static bool TaperedRevolutionSectionsAreSimple(IfcVector3[] start, IfcVector3[] end, int sections, double angle, bool positive, double expectedVolume)
    {
        var left = new IfcVector3[8];
        var right = new IfcVector3[8];
        var wedge = new IfcVector3[8];
        double volume = 0;
        double cosine = Math.Cos(angle / sections), sine = Math.Sin(angle / sections);
        for (int section = 0; section < sections; section++)
        {
            double t0 = (double)section / sections, t1 = (double)(section + 1) / sections;
            for (int i = 0; i < 4; i++)
            {
                var p = (1 - t0) * start[i] + t0 * end[i];
                var q = (1 - t1) * start[i] + t1 * end[i];
                var a = Chart(p);
                var b = Chart(q);
                wedge[i] = p;
                wedge[i + 4] = new(q.X * cosine, q.Y, -q.X * sine);
                left[2 * i] = left[2 * i + 1] = a;
                right[2 * i] = b;
                right[(2 * i + 7) % 8] = b;
            }
            if (!left.Concat(right).All(p => double.IsFinite(p.X) && double.IsFinite(p.Y))) return false;
            for (int i = 0; i < 8; i++)
            {
                for (int j = i + 1; j < 8; j++)
                {
                    int a = i, b = (i + 1) % 8, c = j, d = (j + 1) % 8;
                    if (b == c || d == a)
                    {
                        if (d == a) (a, b, c, d) = (c, d, a, b);
                        // Adjacent segments may be collinear, but must continue
                        // forward rather than overlap or double back.
                        if (Orientation(a, b, d) != 0 || CoefficientSign(b, a, b, d, useDot: true) < 0)
                            continue;
                    }
                    else if (Separates(a, b, c, d) || Separates(c, d, a, b) ||
                        FixedSeparator(a, b, c, d))
                        continue;
                    return false;
                }
            }
            // Check the faceted volume too. A very thin moving profile can
            // be simple but badly distorted by the diagonals. Sum each closed
            // wedge in its own local coordinates, independent of placement.
            double sixVolume = 0;
            AddVolume(0, 1, 2); AddVolume(0, 2, 3);
            AddVolume(4, 6, 5); AddVolume(4, 7, 6);
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                AddVolume(i, i + 4, j + 4); AddVolume(i, j + 4, j);
            }
            volume += (positive ? sixVolume : -sixVolume) / 6;
            void AddVolume(int a, int b, int c) =>
                sixVolume += IfcVector3.Dot(wedge[a] - wedge[0], IfcVector3.Cross(wedge[b] - wedge[0], wedge[c] - wedge[0]));
        }
        return double.IsFinite(expectedVolume) && expectedVolume > 0 &&
            double.IsFinite(volume) && Math.Abs(volume - expectedVolume) <= expectedVolume * 0.01;

        static IfcVector3 Chart(IfcVector3 p) => new(1 / Math.Abs(p.X), p.Y / Math.Abs(p.X), 0);

        int Orientation(int a, int b, int c) => CoefficientSign(a, b, a, c, useDot: false);

        int CoefficientSign(int a, int b, int c, int d, bool useDot)
        {
            // The determinant of two moving segment vectors is quadratic in t.
            // Its Bernstein coefficients enclose it for 0 <= t <= 1, and a
            // nonzero coefficient makes the sign strict at every interior t.
            var u = left[b] - left[a]; var v = left[d] - left[c];
            var p = right[b] - right[a]; var q = right[d] - right[c];
            double f0 = Product(u, v), f1 = 0.5 * Product(u, q) + 0.5 * Product(p, v), f2 = Product(p, q);
            if (!double.IsFinite(f0) || !double.IsFinite(f1) || !double.IsFinite(f2)) return 0;
            if (f0 >= 0 && f1 >= 0 && f2 >= 0 && (f0 > 0 || f1 > 0 || f2 > 0)) return 1;
            if (f0 <= 0 && f1 <= 0 && f2 <= 0 && (f0 < 0 || f1 < 0 || f2 < 0)) return -1;
            return 0;

            double Product(IfcVector3 x, IfcVector3 y) => useDot ? IfcVector3.Dot(x, y) : IfcVector3.Cross(x, y).Z;
        }

        bool Separates(int a, int b, int c, int d)
        {
            int sign = Orientation(a, b, c);
            return sign != 0 && sign == Orientation(a, b, d);
        }

        bool FixedSeparator(int a, int b, int c, int d)
        {
            if (SeparatesAlong(IfcVector3.UnitX) || SeparatesAlong(IfcVector3.UnitY)) return true;
            // An alternate fixed axis can certify disjoint segments when the
            // supporting infinite lines intersect outside their finite lengths.
            int[] ids = [a, b, c, d];
            for (int i = 0; i < ids.Length; i++)
                for (int j = i + 1; j < ids.Length; j++)
                {
                    var u = left[ids[i]] - left[ids[j]];
                    var v = right[ids[i]] - right[ids[j]];
                    if (Candidate(u) || Candidate(v) || Candidate((u + v) * 0.5)) return true;
                }
            return false;

            bool Candidate(IfcVector3 v) => SeparatesAlong(v) || SeparatesAlong(new(-v.Y, v.X, 0));

            bool SeparatesAlong(IfcVector3 axis)
            {
                if (axis == IfcVector3.Zero) return false;
                int side = GapSign(a, c, axis);
                return side != 0 && side == GapSign(a, d, axis) &&
                    side == GapSign(b, c, axis) && side == GapSign(b, d, axis);
            }
        }

        int GapSign(int a, int b, IfcVector3 axis)
        {
            double x = IfcVector3.Dot(left[b] - left[a], axis);
            double y = IfcVector3.Dot(right[b] - right[a], axis);
            if (!double.IsFinite(x) || !double.IsFinite(y)) return 0;
            if (x >= 0 && y >= 0 && (x > 0 || y > 0)) return 1;
            if (x <= 0 && y <= 0 && (x < 0 || y < 0)) return -1;
            return 0;
        }
    }
}
