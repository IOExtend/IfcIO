namespace IfcIO.Geometry;

public sealed partial class IfcBooleanResult
{
    internal bool HasCurvedOperand => FirstRevolved is not null || SecondRevolved is not null ||
        FirstBakedSweep is not null || SecondBakedSweep is not null ||
        FirstSolid is { } first && !HasStraightProfile(first.Profile) ||
        SecondSolid is { } second && !HasStraightProfile(second.Profile) ||
        FirstBoolean?.HasCurvedOperand == true || SecondBoolean?.HasCurvedOperand == true;

    internal static bool HasStraightProfile(IfcProfileDef profile) => profile is IfcRectangleProfileDef or
        IfcTrapeziumProfileDef or IfcArbitraryClosedProfileDef or IfcArbitraryProfileDefWithVoids or IfcCenterLineProfileDef or
        IfcRectangleHollowProfileDef { InnerFilletRadius: null or 0, OuterFilletRadius: null or 0 } or
        IfcIShapeProfileDef { FilletRadius: null or 0 } or IfcLShapeProfileDef { FilletRadius: null or 0 } or
        IfcUShapeProfileDef { FilletRadius: null or 0 } or IfcTShapeProfileDef { FilletRadius: null or 0 } or
        IfcZShapeProfileDef { FilletRadius: null or 0 } or IfcCShapeProfileDef { InternalFilletRadius: null };

    /// <summary>Choose the chord count before evaluating any node: a parent can cut a sweep in a child.</summary>
    private sealed class SweepConversion
    {
        private const int MaxSegments = 512;
        private const double RadialRoundoff = 1.0 / (1L << 40);
        private readonly Dictionary<IfcExtrudedAreaSolid, int> _segments = [];
        private readonly Dictionary<IfcExtrudedAreaSolid, IfcMesh> _meshes = [];
        private int _remaining = IfcMeshBoolean.PolygonBudget;
        public HashSet<IfcBooleanResult> Separated { get; } = [];
        private string? _failure;

        private int Segments(IfcExtrudedAreaSolid solid) => _segments.GetValueOrDefault(solid, ConversionSweepSegments);

        public IfcMesh Mesh(IfcExtrudedAreaSolid solid)
        {
            if (!_meshes.TryGetValue(solid, out var mesh))
                _meshes.Add(solid, mesh = solid.ToMesh(Segments(solid)));
            return mesh;
        }

        private sealed record Operand(IfcMesh? Mesh = null, IfcExtrudedAreaSolid? Linear = null,
            EllipticSweep? Sweep = null, bool Uncertified = false);

        public string? Prepare(IfcBooleanResult root)
        {
            Visit(root);
            return _failure;
        }

        private List<Operand> Visit(IfcBooleanResult node)
        {
            if (_failure is not null) return [];
            var left = ReadOperand(node.FirstSolid, node.FirstRevolved, node.FirstMesh, node.FirstBoolean, node.FirstBakedSweep);
            if (node.SeparatedAfterPlacementRejection && node.Operator != IfcBooleanOperator.Union)
                return node.Operator == IfcBooleanOperator.Intersection ? [] : left;
            if (node.SecondHalfSpace is not null || node.SecondBoundedHalfSpace is not null)
            {
                if (node.Operator != IfcBooleanOperator.Union)
                {
                    foreach (var operand in left)
                    {
                        if (operand.Uncertified || operand.Sweep is not null &&
                            (node.SecondBoundedHalfSpace is not null || !ResolvePlane(operand.Sweep, node.SecondHalfSpace!.BaseSurface)))
                            Fail(node);
                    }
                }
                return left;
            }
            var right = ReadOperand(node.SecondSolid, node.SecondRevolved, node.SecondMesh, node.SecondBoolean, node.SecondBakedSweep);
            if (!left.Any(NeedsCheck) && !right.Any(NeedsCheck))
            {
                left.AddRange(right);
                return left;
            }
            bool separated = left.Count > 0 && right.Count > 0;
            var boreClearances = new List<(EllipticSweep Sweep, double Radius)>();
            foreach (var a in left)
            foreach (var b in right)
            {
                if (_failure is not null) return [];
                if (--_remaining < 0) { Fail(node); return []; }
                if (a.Uncertified || b.Uncertified)
                {
                    // No reliable chord error bound for these finite cuts. In particular,
                    // the imported mesh of a revolved operand is not a separation proof.
                    if (node.Operator != IfcBooleanOperator.Union || a.Sweep is not null || b.Sweep is not null) Fail(node);
                    separated = false;
                }
                else if (a.Sweep is { } first && b.Sweep is { } second)
                {
                    if (!ResolveSweepPair(first, second, boreClearances, out bool disjoint)) Fail(node);
                    separated &= disjoint;
                }
                else if (a.Sweep is { } sweep)
                {
                    if (!ResolveMesh(sweep, b.Linear is { } straight ? Mesh(straight) : b.Mesh!, boreClearances, out bool disjoint)) Fail(node);
                    separated &= disjoint;
                }
                else if (b.Sweep is { } otherSweep)
                {
                    if (!ResolveMesh(otherSweep, a.Linear is { } straight ? Mesh(straight) : a.Mesh!, boreClearances, out bool disjoint)) Fail(node);
                    separated &= disjoint;
                }
                else separated = false;
            }
            if (separated && node.Operator != IfcBooleanOperator.Union)
            {
                Separated.Add(node);
                return node.Operator == IfcBooleanOperator.Intersection ? [] : left;
            }
            // Only a bore that participates in mesh evaluation needs to keep its
            // clearance after tessellation. A wholly disjoint cutter skips mesh evaluation.
            foreach (var clearance in boreClearances)
                if (!Require(clearance.Sweep, clearance.Radius)) Fail(node);

            // Either child's boundary can survive a cut (the second as an inward wall).
            // Keep the leaves separate, including the operands of a union used as a cutter.
            left.AddRange(right);
            return left;

            static bool NeedsCheck(Operand operand) => operand.Sweep is not null || operand.Uncertified;
        }

        private void Fail(IfcBooleanResult node)
        {
            string label = node.SourceId is int id ? $"Boolean #{id}" : "Boolean";
            _failure ??= $"{label}: sweep tessellation cannot resolve the operation within the evaluation or refinement limit.";
        }

        private List<Operand> ReadOperand(IfcExtrudedAreaSolid? solid, IfcRevolvedAreaSolid? revolved, IfcMesh? mesh,
            IfcBooleanResult? nested, IfcMesh? bakedSweep)
        {
            if (solid is not null)
            {
                if (EllipticSweep.Create(solid) is { } sweep) return [new(Sweep: sweep)];
                return HasStraightProfile(solid.Profile) ? [new(Linear: solid)] : [new(Uncertified: true)];
            }
            if (revolved is not null || mesh is not null && mesh == bakedSweep) return [new(Uncertified: true)];
            if (mesh is null && nested is not null) return Visit(nested);
            return mesh is { TriangleCount: > 0 } ? [new(Mesh: mesh)] : [];
        }

        private bool Require(EllipticSweep sweep, double criticalRadius)
        {
            if (!double.IsFinite(criticalRadius)) return false;
            for (int n = Segments(sweep.Solid); n <= MaxSegments; n *= 2)
            {
                if (criticalRadius >= Math.Cos(Math.PI / n) - RadialRoundoff) continue;
                _segments[sweep.Solid] = n;
                return true;
            }
            return false;
        }

        private bool ResolvePlane(EllipticSweep sweep, IfcPlane plane)
        {
            var normal = plane.Normal.Normalized();
            double centre = IfcVector3.Dot(sweep.Frame.Origin - plane.Location, normal);
            double rise = IfcVector3.Dot(sweep.Frame.Z, normal) * sweep.Solid.Depth;
            double radius = double.Hypot(IfcVector3.Dot(sweep.Frame.X, normal) * sweep.A,
                IfcVector3.Dot(sweep.Frame.Y, normal) * sweep.B);
            if (!double.IsFinite(centre) || !double.IsFinite(rise) || !double.IsFinite(radius)) return false;
            if (radius == 0) return true; // No chord error along the sweep axis.
            // Each analytic cap projects to [-radius, radius]. Test both the outside and bore
            // on both caps; between caps the plane offsets vary linearly with depth.
            double critical = 0;
            if (!AddCritical(Math.Abs(centre), radius, ref critical) || !AddCritical(Math.Abs(centre + rise), radius, ref critical))
                return false;
            if (sweep.Bore > 0 && (!AddCritical(Math.Abs(centre), radius * sweep.Bore, ref critical) ||
                !AddCritical(Math.Abs(centre + rise), radius * sweep.Bore, ref critical))) return false;
            return Require(sweep, critical);
        }

        private bool ResolveSweepPair(EllipticSweep a, EllipticSweep b,
            List<(EllipticSweep Sweep, double Radius)> boreClearances, out bool disjoint)
        {
            var (amin, amax) = a.Bounds();
            var (bmin, bmax) = b.Bounds();
            double margin = Math.ScaleB(Math.Max(1, Math.Max(amax.Length, bmax.Length) + Math.Max(amin.Length, bmin.Length)), -42);
            disjoint = amax.X < bmin.X - margin || bmax.X < amin.X - margin || amax.Y < bmin.Y - margin ||
                bmax.Y < amin.Y - margin || amax.Z < bmin.Z - margin || bmax.Z < amin.Z - margin;
            // An annulus can be separated even when its box encloses the other sweep.
            // Prove clearance from the entire other extrusion to the bore, not just
            // a gap between the tessellated surfaces.
            disjoint = disjoint || InBore(a, b) || InBore(b, a);
            return disjoint || InMaterial(a, b) || InMaterial(b, a);

            bool InBore(EllipticSweep ring, EllipticSweep other)
            {
                if (ring.Bore <= 0 || !Parallel(ring, other)) return false;
                double reach = Reach(ring, other).Max / ring.Bore;
                if (!(reach < 1 - RadialRoundoff) && !ring.FitsCoaxialBore(other)) return false;
                boreClearances.Add((ring, reach));
                return true;
            }

            bool InMaterial(EllipticSweep host, EllipticSweep other)
            {
                if (!Parallel(host, other)) return false;
                var (min, max) = Reach(host, other);
                return (host.Bore == 0 || min > host.Bore + RadialRoundoff) && Require(host, max);
            }

            static bool Parallel(EllipticSweep host, EllipticSweep other) =>
                host.Frame.Z == other.Frame.Z || host.Frame.Z == -other.Frame.Z;

            static (double Min, double Max) Reach(EllipticSweep ring, EllipticSweep other)
            {
                var centre = ring.Project(other.Frame.Origin);
                double offset = Radius(centre), radial = Math.Max(other.A, other.B) / Math.Min(ring.A, ring.B);
                return (offset - radial, offset + radial);
            }
        }

        private bool ResolveMesh(EllipticSweep sweep, IfcMesh mesh,
            List<(EllipticSweep Sweep, double Radius)> boreClearances, out bool disjoint)
        {
            disjoint = false;
            if (mesh.TriangleCount == 0 || mesh.Indices.Count % 3 != 0 || mesh.Vertices.Count > _remaining ||
                (_remaining -= mesh.TriangleCount) < 0 || mesh.Indices.Any(i => (uint)i >= (uint)mesh.Vertices.Count)) return false;
            var box = IfcBoundingBox.FromPoints(mesh.Vertices);
            if (sweep.HasCardinalSeparation(box))
            {
                disjoint = true;
                return true;
            }
            var points = mesh.Vertices.Select(sweep.Project).ToArray();
            if (points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))) return false;
            var (min, max) = IfcBoundingBox.FromPoints(points);
            double worldSize = Math.Max(MaxAbs(sweep.Solid.Position), Math.Max(MaxAbs(sweep.Frame.Origin),
                Math.Max(MaxAbs(box.Min), MaxAbs(box.Max))));
            double axialMargin = Math.ScaleB(Math.Max(worldSize, sweep.Solid.Depth), -42);
            if (max.Z < -axialMargin || min.Z > sweep.Solid.Depth + axialMargin)
            {
                disjoint = true;
                return true;
            }
            // A fixed unit-circle tolerance could certify points whose placed frame has
            // already lost more precision than a chord. Reject those ambiguous placements.
            double radialMargin = Math.Max(RadialRoundoff, Math.ScaleB(worldSize, -42) / Math.Min(sweep.A, sweep.B));
            if (!double.IsFinite(radialMargin) || radialMargin >= 1e-4) return false;

            double nearest = double.PositiveInfinity, farthest = 0;
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = points[mesh.Indices[i]];
                var b = points[mesh.Indices[i + 1]];
                var c = points[mesh.Indices[i + 2]];
                nearest = Math.Min(nearest, Radius(TriangleNearest(a, b, c)));
                farthest = Math.Max(farthest, Math.Max(Radius(a), Math.Max(Radius(b), Radius(c))));
            }
            // The projection of the faces covers the projection of the solid. This also
            // proves separation for a planar cutter whose box overlaps the analytic circle.
            if (nearest > 1 + radialMargin)
            {
                disjoint = true;
                return true;
            }
            if (sweep.Bore > 0 && farthest + radialMargin < sweep.Bore)
            {
                disjoint = true;
                boreClearances.Add((sweep, (farthest + radialMargin) / sweep.Bore));
                return true;
            }

            // In ellipse-normalized coordinates the analytic boundary has radius 1 and
            // the inscribed polygon contains the disk of radius cos(pi/n). A contact may
            // appear/disappear at a vertex, an edge minimum, or a projected face minimum.
            // Check all of them, including new edges at the caps. A large contact elsewhere
            // cannot vouch for these features. Clipping uses the analytic axial bounds.
            var nearChords = new List<(double X, double Y, double Margin)>();
            double initialInradius = Math.Cos(Math.PI / Segments(sweep.Solid));
            Span<IfcVector3> triangle = stackalloc IfcVector3[3];
            Span<IfcVector3> bottom = stackalloc IfcVector3[4];
            Span<IfcVector3> clipped = stackalloc IfcVector3[5];
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                for (int j = 0; j < 3; j++) triangle[j] = points[mesh.Indices[i + j]];
                int count = ClipAxially(triangle, bottom, 0, keepAbove: true);
                count = ClipAxially(bottom[..count], clipped, sweep.Solid.Depth, keepAbove: false);
                var face = clipped[..count];
                for (int j = 0; j < face.Length; j++)
                {
                    if (!Check(face[j]) || !Check(EdgeNearest(face[j], face[(j + 1) % count]))) return false;
                }
                for (int j = 1; j + 1 < face.Length; j++)
                    if (!Check(TriangleNearest(face[0], face[j], face[j + 1]))) return false;
            }

            for (int n = Segments(sweep.Solid); n <= MaxSegments; n *= 2)
            {
                double inradius = Math.Cos(Math.PI / n);
                bool resolved = true;
                foreach (var point in nearChords)
                {
                    double turn = Math.Atan2(point.Y, point.X) / Math.Tau * n;
                    var (sin, cos) = double.SinCosPi(2 * (Math.Floor(turn) + 0.5) / n);
                    if (point.X * cos + point.Y * sin >= inradius - point.Margin)
                    {
                        resolved = false;
                        break;
                    }
                }
                if (!resolved) continue;
                _segments[sweep.Solid] = n;
                return true;
            }
            return false;

            bool Check(IfcVector3 point) => CheckBoundary(point, 1) &&
                (sweep.Bore <= 0 || CheckBoundary(point, sweep.Bore));

            bool CheckBoundary(IfcVector3 point, double radius)
            {
                double ratio = Radius(point) / radius;
                double margin = radialMargin / radius;
                if (!double.IsFinite(ratio)) return false;
                if (ratio < initialInradius - margin || ratio > 1 + margin) return true;
                // When the phase-independent bound is inconclusive, test the actual
                // chord at this extremum. This keeps cuts near a sample direction.
                nearChords.Add((point.X / radius, point.Y / radius, margin));
                return --_remaining >= 0;
            }
        }

        private static double MaxAbs(IfcVector3 p) => Math.Max(Math.Abs(p.X), Math.Max(Math.Abs(p.Y), Math.Abs(p.Z)));

        private static bool AddCritical(double distance, double boundary, ref double critical)
        {
            double ratio = distance / boundary;
            if (!double.IsFinite(ratio)) return false;
            if (ratio > 1 + RadialRoundoff) return true;
            critical = Math.Max(critical, ratio);
            return true;
        }

        private static int ClipAxially(ReadOnlySpan<IfcVector3> source, Span<IfcVector3> target, double z, bool keepAbove)
        {
            if (source.IsEmpty) return 0;
            var a = source[^1];
            bool aInside = keepAbove ? a.Z >= z : a.Z <= z;
            int count = 0;
            foreach (var b in source)
            {
                bool bInside = keepAbove ? b.Z >= z : b.Z <= z;
                if (aInside != bInside && a.Z != z && b.Z != z)
                {
                    var p = a + (b - a) * ((z - a.Z) / (b.Z - a.Z));
                    target[count++] = new(p.X, p.Y, z);
                }
                if (bInside) target[count++] = b;
                a = b;
                aInside = bInside;
            }
            return count;
        }

        private static double Radius(IfcVector3 p) => double.Hypot(p.X, p.Y);

        private static IfcVector3 EdgeNearest(IfcVector3 a, IfcVector3 b)
        {
            double x = b.X - a.X, y = b.Y - a.Y;
            double length = double.Hypot(x, y);
            if (length == 0) return a;
            x /= length;
            y /= length;
            double t = -(a.X * x + a.Y * y);
            if (t <= 0) return a;
            if (t >= length) return b;
            double cross = a.X * y - a.Y * x;
            return new(cross * y, -cross * x, 0);
        }

        private static IfcVector3 TriangleNearest(IfcVector3 a, IfcVector3 b, IfcVector3 c)
        {
            static double Cross(IfcVector3 p, IfcVector3 q) => p.X * q.Y - p.Y * q.X;
            double ab = Cross(a, b), bc = Cross(b, c), ca = Cross(c, a);
            if (ab >= 0 && bc >= 0 && ca >= 0 && ab + bc + ca > 0 || ab <= 0 && bc <= 0 && ca <= 0 && ab + bc + ca < 0)
                return IfcVector3.Zero;
            var u = EdgeNearest(a, b);
            var v = EdgeNearest(b, c);
            var w = EdgeNearest(c, a);
            if (Radius(u) > Radius(v)) u = v;
            return Radius(u) <= Radius(w) ? u : w;
        }
    }

    private sealed record EllipticSweep(IfcExtrudedAreaSolid Solid, IfcTransform Frame, double A, double B, double Bore, bool Centred)
    {
        public static EllipticSweep? Create(IfcExtrudedAreaSolid solid)
        {
            var (a, b, bore, centre, rotation) = solid.Profile switch
            {
                IfcCircleProfileDef circle => (circle.Radius, circle.Radius, 0d, circle.Position, 0d),
                IfcCircleHollowProfileDef ring when ring.IsValid => (ring.Radius, ring.Radius,
                    (ring.Radius - ring.WallThickness) / ring.Radius, ring.Position, ring.RotationRadians),
                IfcEllipseProfileDef ellipse when ellipse.HasValidSemiAxes && ellipse.HasValidPlacement =>
                    (ellipse.SemiAxis1, ellipse.SemiAxis2, 0d, ellipse.Position, ellipse.RotationRadians),
                _ => (0d, 0d, 0d, IfcVector3.Zero, 0d),
            };
            if (!(a > 0) || !double.IsFinite(a) || !(solid.Depth > 0) || !double.IsFinite(solid.Depth) ||
                !double.IsFinite(centre.X) || !double.IsFinite(centre.Y)) return null;
            var (sin, cos) = Math.SinCos(rotation);
            var frame = solid.GetProfileFrame().Multiply(new(new(cos, sin, 0), new(-sin, cos, 0),
                IfcVector3.UnitZ, new(centre.X, centre.Y, 0)));
            if (!double.IsFinite(frame.Origin.X) || !double.IsFinite(frame.Origin.Y) || !double.IsFinite(frame.Origin.Z)) return null;
            return new(solid, frame, a, b, bore, centre.X == 0 && centre.Y == 0);
        }

        public IfcVector3 Project(IfcVector3 p)
        {
            var d = p - Frame.Origin;
            return new(IfcVector3.Dot(d, Frame.X) / A, IfcVector3.Dot(d, Frame.Y) / B, IfcVector3.Dot(d, Frame.Z));
        }

        public IfcBoundingBox Bounds()
        {
            var x = Frame.X * A;
            var y = Frame.Y * B;
            var r = new IfcVector3(double.Hypot(x.X, y.X), double.Hypot(x.Y, y.Y), double.Hypot(x.Z, y.Z));
            var a = Frame.Origin;
            var b = a + Frame.Z * Solid.Depth;
            return new(new IfcVector3(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)) - r,
                new IfcVector3(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z)) + r);
        }

        // Exact cardinal support planes: include external tangency, without treating a
        // tolerance-sized penetration as separation. TwoSum accounts for a rounded bound.
        public bool HasCardinalSeparation(IfcBoundingBox box) =>
            Centred && (Along(box, Frame.X, A) || Along(box, Frame.Y, B) || Along(box, Frame.Z, Solid.Depth, axial: true));

        public bool FitsCoaxialBore(EllipticSweep other)
        {
            if (!Centred || !other.Centred || Solid.Profile is not IfcCircleHollowProfileDef tube || other.A != other.B) return false;
            var axis = Frame.Z;
            var offset = Frame.Origin - other.Frame.Origin;
            bool coaxial = Math.Abs(axis.X) == 1 && offset.Y == 0 && offset.Z == 0 ||
                Math.Abs(axis.Y) == 1 && offset.X == 0 && offset.Z == 0 ||
                Math.Abs(axis.Z) == 1 && offset.X == 0 && offset.Y == 0;
            return coaxial && AtOrAbove(A, other.A, tube.WallThickness);
        }

        private bool Along(IfcBoundingBox box, IfcVector3 axis, double extent, bool axial = false)
        {
            if (axis == IfcVector3.UnitX || axis == -IfcVector3.UnitX) return Test(Frame.Origin.X, axis.X, box.Min.X, box.Max.X);
            if (axis == IfcVector3.UnitY || axis == -IfcVector3.UnitY) return Test(Frame.Origin.Y, axis.Y, box.Min.Y, box.Max.Y);
            if (axis == IfcVector3.UnitZ || axis == -IfcVector3.UnitZ) return Test(Frame.Origin.Z, axis.Z, box.Min.Z, box.Max.Z);
            return false;

            bool Test(double origin, double sign, double min, double max) =>
                AtOrAbove(min, origin, axial && sign < 0 ? 0 : extent) ||
                AtOrAbove(-max, -origin, axial && sign > 0 ? 0 : extent);
        }

        private static bool AtOrAbove(double value, double origin, double extent)
        {
            double bound = origin + extent;
            if (!double.IsFinite(bound)) return false;
            if (value != bound) return value > bound;
            return (Math.Abs(origin) >= extent ? (origin - bound) + extent : (extent - bound) + origin) <= 0;
        }
    }
}
