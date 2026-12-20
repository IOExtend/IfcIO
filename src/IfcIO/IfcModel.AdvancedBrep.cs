using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    /// <summary>Arc and circle edges are cut into pieces that span at most one turn divided by this.</summary>
    private const int AdvancedBrepSegmentsPerTurn = 24;

    /// <summary>
    /// Meshes an <c>IfcAdvancedBrep</c> or <c>IfcAdvancedBrepWithVoids</c>. Faces on an <c>IfcPlane</c>,
    /// <c>IfcCylindricalSurface</c> or <c>IfcConicalSurface</c> are tessellated on their surface, with straight,
    /// circular and elliptical edges. Faces on any other surface are triangulated as the polygon of their bounds,
    /// and edges on any other curve become straight chords. Such an item is partially supported: it is imported
    /// and reported in <see cref="GeometryImportWarnings"/>. An item without any readable face fails.
    /// </summary>
    private static IfcMesh? ParseAdvancedBrep(GeometryReadContext ctx, StepEntity item, string meshName, out bool incomplete)
    {
        incomplete = true;
        var step = ctx.Step;
        if (step.Find(item.GetRef(0)) is not { } outerShell)
            return RejectGeometryItem(ctx, item, "the outer shell is missing");

        var reader = new AdvancedBrepReader(ctx, item, meshName);
        if (reader.ReadShell(outerShell) is not { } outer)
            return RejectGeometryItem(ctx, item, $"no face of the outer shell #{outerShell.Id} could be tessellated");

        var voids = new List<IfcMesh>();
        var seen = new HashSet<int> { outerShell.Id };
        int unreadable = 0;
        if (item.Type.Equals("IFCADVANCEDBREPWITHVOIDS", StringComparison.OrdinalIgnoreCase))
        {
            foreach (int voidId in item.GetRefList(1))
            {
                if (!seen.Add(voidId)) continue;
                if (step.Find(voidId) is { } shell && reader.ReadShell(shell) is { } mesh) voids.Add(mesh);
                else unreadable++;
            }
        }

        reader.Describe(unreadable);
        incomplete = reader.HasOmittedFaces || unreadable > 0;
        return CombineShellsWithVoids(item.Id, meshName, outer, voids);
    }

    /// <summary>One loop of face bound points with the declared orientation applied.</summary>
    private readonly record struct AdvancedFaceLoop(List<IfcVector3> Points, bool IsOuter);

    /// <summary>Welds the triangles of one shell by exact vertex coordinates.</summary>
    private sealed class AdvancedShellBuilder
    {
        private readonly Dictionary<IfcVector3, int> _index = [];

        public List<IfcVector3> Vertices { get; } = [];
        public List<int> Indices { get; } = [];

        public void AddTriangle(IfcVector3 a, IfcVector3 b, IfcVector3 c)
        {
            int i = Vertex(a), j = Vertex(b), k = Vertex(c);
            if (i == j || j == k || k == i) return;
            Indices.Add(i);
            Indices.Add(j);
            Indices.Add(k);
        }

        private int Vertex(IfcVector3 point)
        {
            if (_index.TryGetValue(point, out int existing)) return existing;
            _index.Add(point, Vertices.Count);
            Vertices.Add(point);
            return Vertices.Count - 1;
        }
    }

    /// <summary>Reads the shells of one advanced brep and counts how faithfully its faces were read.</summary>
    private sealed class AdvancedBrepReader
    {
        private readonly GeometryReadContext _ctx;
        private readonly StepFile _step;
        private readonly StepEntity _item;
        private readonly string _meshName;
        private readonly Dictionary<int, List<IfcVector3>?> _edges = [];
        private readonly SortedSet<string> _approximatedSurfaces = new(StringComparer.Ordinal);
        private readonly SortedSet<string> _approximatedCurves = new(StringComparer.Ordinal);
        private int _faces, _approximatedFaces, _omittedFaces, _approximatedEdges;

        public bool HasOmittedFaces => _omittedFaces > 0;

        public AdvancedBrepReader(GeometryReadContext ctx, StepEntity item, string meshName)
        {
            _ctx = ctx;
            _step = ctx.Step;
            _item = item;
            _meshName = meshName;
        }

        public IfcMesh? ReadShell(StepEntity shell)
        {
            var builder = new AdvancedShellBuilder();
            foreach (int faceId in shell.GetRefList(0))
            {
                _faces++;
                ReadFace(_step.Find(faceId), builder);
                _ctx.CheckVertexBudget(builder.Vertices.Count);
            }
            return builder.Indices.Count == 0 ? null : IfcMesh.Create(_item.Id, _meshName, builder.Vertices, builder.Indices);
        }

        /// <summary>Reports faces and edges that were approximated or left out, and void shells that were dropped.</summary>
        public void Describe(int unreadableVoids = 0)
        {
            var parts = new List<string>();
            if (_approximatedFaces > 0)
                parts.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{_approximatedFaces} of {_faces} faces on {string.Join(", ", _approximatedSurfaces)} were tessellated as the polygon of their bounds"));
            if (_omittedFaces > 0)
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{_omittedFaces} of {_faces} faces could not be read and were left out"));
            if (_approximatedEdges > 0)
                parts.Add(string.Create(CultureInfo.InvariantCulture,
                    $"straight chords replace {_approximatedEdges} edge{(_approximatedEdges == 1 ? "" : "s")} on {string.Join(", ", _approximatedCurves)}"));
            if (unreadableVoids > 0)
                parts.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{unreadableVoids} void shell{(unreadableVoids == 1 ? "" : "s")} could not be read and {(unreadableVoids == 1 ? "was" : "were")} left out"));
            if (parts.Count > 0)
                _ctx.GeometryWarnings.Add($"{_item.Type} #{_item.Id}: partially supported, {string.Join("; ", parts)}.");
        }

        private void ReadFace(StepEntity? face, AdvancedShellBuilder builder)
        {
            if (face is null || !(face.Type.Equals("IFCADVANCEDFACE", StringComparison.OrdinalIgnoreCase)
                || face.Type.Equals("IFCFACESURFACE", StringComparison.OrdinalIgnoreCase))
                || ReadLoops(face) is not { } loops)
            {
                _omittedFaces++;
                return;
            }

            var surface = _step.Find(face.GetRef(1));
            bool sameSense = face.GetBool(2) ?? true;
            string surfaceType = surface?.Type.ToUpperInvariant() ?? "a missing surface";
            int before = builder.Indices.Count;
            bool exact = surfaceType switch
            {
                "IFCPLANE" => TessellatePlane(loops, ParseAxis2Placement(_step, surface!.GetRef(0)).Z, sameSense, builder),
                "IFCCYLINDRICALSURFACE" => TessellateRuled(loops, ParseAxis2Placement(_step, surface!.GetRef(0)),
                    surface.GetReal(1) ?? double.NaN, 0, sameSense, builder),
                "IFCCONICALSURFACE" => surface!.GetReal(2) is double semiAngle
                    && Math.Abs(semiAngle * _ctx.RadiansPerAngleUnit) < Math.PI / 2 - 1e-6
                    && TessellateRuled(loops, ParseAxis2Placement(_step, surface.GetRef(0)),
                        surface.GetReal(1) ?? double.NaN, Math.Tan(semiAngle * _ctx.RadiansPerAngleUnit), sameSense, builder),
                _ => false,
            };
            if (exact && builder.Indices.Count > before) return;

            // Keep the face as the polygon of its bounds, whatever surface it lies on.
            if (TriangulateLoops(loops, out var points, out var triangles))
            {
                for (int i = 0; i + 2 < triangles.Count; i += 3)
                    builder.AddTriangle(points[triangles[i]], points[triangles[i + 1]], points[triangles[i + 2]]);
                if (builder.Indices.Count > before)
                {
                    _approximatedFaces++;
                    _approximatedSurfaces.Add(surface is null ? surfaceType : surface.Type);
                    return;
                }
            }
            _omittedFaces++;
        }

        private List<AdvancedFaceLoop>? ReadLoops(StepEntity face)
        {
            var loops = new List<AdvancedFaceLoop>();
            foreach (int boundId in face.GetRefList(0))
            {
                var bound = _step.Find(boundId);
                if (bound is null || bound.GetBool(1) is not bool orientation
                    || _step.Find(bound.GetRef(0)) is not { } loop) return null;

                List<IfcVector3>? points;
                if (loop.Type.Equals("IFCEDGELOOP", StringComparison.OrdinalIgnoreCase)) points = ReadEdgeLoop(loop);
                else if (loop.Type.Equals("IFCPOLYLOOP", StringComparison.OrdinalIgnoreCase)) points = ReadPolyLoop(loop);
                else return null;
                if (points is not { Count: >= 3 }) return null;

                if (!orientation) points.Reverse();
                loops.Add(new AdvancedFaceLoop(points, bound.Type.Equals("IFCFACEOUTERBOUND", StringComparison.OrdinalIgnoreCase)));
            }
            return loops.Count == 0 ? null : loops;
        }

        private List<IfcVector3>? ReadPolyLoop(StepEntity loop)
        {
            if (ReadReferenceList(loop, 0) is not { } ids) return null;
            var points = new List<IfcVector3>(ids.Count);
            foreach (int id in ids)
            {
                if (!TryReadFacetedPoint(_step.Find(id), out var point)) return null;
                points.Add(point);
            }
            return points;
        }

        private List<IfcVector3>? ReadEdgeLoop(StepEntity loop)
        {
            var segments = new List<List<IfcVector3>>();
            foreach (int orientedId in loop.GetRefList(0))
            {
                var oriented = _step.Find(orientedId);
                if (oriented is null || !oriented.Type.Equals("IFCORIENTEDEDGE", StringComparison.OrdinalIgnoreCase)
                    || oriented.GetBool(3) is not bool forward || EdgePoints(_step.Find(oriented.GetRef(2))) is not { } edge)
                    return null;

                var segment = new List<IfcVector3>(edge);
                if (!forward) segment.Reverse();
                segments.Add(segment);
            }
            if (segments.Count == 0) return null;

            // Join consecutive edges at their shared vertex, which two vertex entities may place slightly apart.
            var box = IfcBoundingBox.FromPoints(segments.SelectMany(s => s).ToArray());
            double tolerance = Math.Max(1e-12, 1e-6 * box.Size.Length);
            var points = new List<IfcVector3>();
            foreach (var segment in segments)
            {
                if (points.Count > 0)
                {
                    if ((points[^1] - segment[0]).Length > tolerance) return null;
                    segment.RemoveAt(0);
                }
                points.AddRange(segment);
            }
            if ((points[^1] - points[0]).Length > tolerance) return null;
            points.RemoveAt(points.Count - 1);
            return points;
        }

        /// <summary>The points of an edge from its start vertex to its end vertex, shared by every face that uses it.</summary>
        private List<IfcVector3>? EdgePoints(StepEntity? edge)
        {
            if (edge is null) return null;
            if (!_edges.TryGetValue(edge.Id, out var points))
            {
                points = ComputeEdgePoints(edge);
                _edges.Add(edge.Id, points);
            }
            return points;
        }

        private List<IfcVector3>? ComputeEdgePoints(StepEntity edge)
        {
            bool isCurve = edge.Type.Equals("IFCEDGECURVE", StringComparison.OrdinalIgnoreCase);
            if (!isCurve && !edge.Type.Equals("IFCEDGE", StringComparison.OrdinalIgnoreCase)) return null;
            if (!TryReadVertex(edge.GetRef(0), out var start) || !TryReadVertex(edge.GetRef(1), out var end)) return null;
            if (!isCurve) return [start, end];

            var curve = _step.Find(edge.GetRef(2));
            bool sameSense = edge.GetBool(3) ?? true;
            switch (curve?.Type.ToUpperInvariant())
            {
                case "IFCLINE":
                    return [start, end];
                case "IFCCIRCLE" or "IFCELLIPSE":
                    if (ArcPoints(curve, start, end, sameSense) is { } arc) return arc;
                    break;
                case "IFCPOLYLINE":
                    if (PolylinePoints(curve, start, end, sameSense) is { } polyline) return polyline;
                    break;
            }

            _approximatedEdges++;
            _approximatedCurves.Add(curve?.Type ?? "a missing curve");
            return [start, end];
        }

        private bool TryReadVertex(int? vertexId, out IfcVector3 point)
        {
            point = default;
            return _step.Find(vertexId) is { } vertex && vertex.Type.Equals("IFCVERTEXPOINT", StringComparison.OrdinalIgnoreCase)
                && TryReadFacetedPoint(_step.Find(vertex.GetRef(0)), out point);
        }

        private List<IfcVector3>? PolylinePoints(StepEntity curve, IfcVector3 start, IfcVector3 end, bool sameSense)
        {
            if (ReadReferenceList(curve, 0) is not { Count: >= 2 } ids) return null;
            var points = new List<IfcVector3>(ids.Count);
            foreach (int id in ids)
            {
                if (!TryReadFacetedPoint(_step.Find(id), out var point)) return null;
                points.Add(point);
            }
            if (!sameSense) points.Reverse();

            // Only the stretch between the vertices belongs to the edge; ends on the vertices keep faces watertight.
            double tolerance = 1e-6 * Math.Max((end - start).Length, 1e-12) + 1e-9;
            if ((points[0] - start).Length > tolerance || (points[^1] - end).Length > tolerance) return null;
            points[0] = start;
            points[^1] = end;
            return points;
        }

        private List<IfcVector3>? ArcPoints(StepEntity conic, IfcVector3 start, IfcVector3 end, bool sameSense)
        {
            bool circle = conic.Type.Equals("IFCCIRCLE", StringComparison.OrdinalIgnoreCase);
            double a = conic.GetReal(1) ?? double.NaN;
            double b = circle ? a : conic.GetReal(2) ?? double.NaN;
            if (!(a > 0) || !(b > 0) || !double.IsFinite(a) || !double.IsFinite(b)) return null;

            var frame = ParseAxis2Placement(_step, conic.GetRef(0));
            double Angle(IfcVector3 p) => Math.Atan2(
                IfcVector3.Dot(p - frame.Origin, frame.Y) / b, IfcVector3.Dot(p - frame.Origin, frame.X) / a);

            double direction = sameSense ? 1 : -1;
            double first = Angle(start);
            double sweep = direction * (Angle(end) - first);
            sweep -= Math.Tau * Math.Floor(sweep / Math.Tau);
            if ((end - start).Length <= 1e-7 * Math.Max(a, b)) sweep = Math.Tau;
            else if (sweep < 1e-9) return null;

            int count = Math.Max(1, (int)Math.Ceiling(sweep / (Math.Tau / AdvancedBrepSegmentsPerTurn) - 1e-9));
            var points = new List<IfcVector3>(count + 1) { start };
            for (int i = 1; i < count; i++)
            {
                double angle = first + direction * sweep * i / count;
                points.Add(frame.Origin + frame.X * (a * Math.Cos(angle)) + frame.Y * (b * Math.Sin(angle)));
            }
            points.Add(end);
            return points;
        }

        /// <summary>Triangulates the loops as one polygon with holes, ignoring the surface the face lies on.</summary>
        private static bool TriangulateLoops(
            List<AdvancedFaceLoop> loops, out List<IfcVector3> points, out List<int> triangles)
        {
            points = [];
            var bounds = new List<IfcFaceTriangulator.Bound>(loops.Count);
            foreach (var loop in loops)
            {
                var indices = new int[loop.Points.Count];
                for (int i = 0; i < indices.Length; i++) indices[i] = points.Count + i;
                points.AddRange(loop.Points);
                bounds.Add(new IfcFaceTriangulator.Bound(indices, loop.IsOuter));
            }
            triangles = IfcFaceTriangulator.Triangulate(points, bounds) ?? [];
            return triangles.Count > 0;
        }

        private static bool TessellatePlane(
            List<AdvancedFaceLoop> loops, IfcVector3 normal, bool sameSense, AdvancedShellBuilder builder)
        {
            if (!TriangulateLoops(loops, out var points, out var triangles)) return false;

            // The face normal is the plane normal, reversed when SameSense is false; wind the triangles to match.
            var expected = sameSense ? normal : -normal;
            double agreement = 0;
            for (int i = 0; i + 2 < triangles.Count; i += 3)
            {
                var a = points[triangles[i]];
                agreement += IfcVector3.Dot(IfcVector3.Cross(points[triangles[i + 1]] - a, points[triangles[i + 2]] - a), expected);
            }
            bool reverse = agreement < 0;
            for (int i = 0; i + 2 < triangles.Count; i += 3)
                builder.AddTriangle(points[triangles[i]], points[triangles[i + (reverse ? 2 : 1)]], points[triangles[i + (reverse ? 1 : 2)]]);
            return true;
        }

        /// <summary>
        /// Tessellates a face on a cylinder or cone (both ruled along the axis): the bounds are unwrapped into
        /// (angle, height) space and triangulated there with Delaunay edges, so each triangle joins vertices of
        /// the bounds that are close in angle and the flat triangles follow the curved surface. No vertex is
        /// added, so neighbouring faces share their bound edges exactly.
        /// </summary>
        private static bool TessellateRuled(
            List<AdvancedFaceLoop> loops, IfcTransform frame, double radius, double tanSemiAngle,
            bool sameSense, AdvancedShellBuilder builder)
        {
            if (!(radius > 0) || !double.IsFinite(radius) || !double.IsFinite(tanSemiAngle)) return false;

            var unwrapped = new List<(double[] U, double[] V)>(loops.Count);
            double radiusSum = 0;
            int radiusCount = 0;
            foreach (var loop in loops)
            {
                int count = loop.Points.Count;
                var u = new double[count];
                var v = new double[count];
                double firstAngle = 0, previousAngle = 0;
                for (int i = 0; i < count; i++)
                {
                    var d = loop.Points[i] - frame.Origin;
                    double x = IfcVector3.Dot(d, frame.X), y = IfcVector3.Dot(d, frame.Y);
                    v[i] = IfcVector3.Dot(d, frame.Z);
                    double rho = Math.Sqrt(x * x + y * y), expected = radius + v[i] * tanSemiAngle;
                    // The bounds must lie on the surface, away from its axis, or the angle is meaningless.
                    if (!double.IsFinite(rho) || !double.IsFinite(v[i]) || expected <= 1e-9 * radius || rho <= 1e-9 * radius
                        || Math.Abs(rho - expected) > 1e-4 * radius + 1e-9) return false;

                    radiusSum += rho;
                    radiusCount++;
                    double angle = Math.Atan2(y, x);
                    if (i == 0) firstAngle = u[i] = angle;
                    else u[i] = u[i - 1] + Wrap(angle - previousAngle);
                    previousAngle = angle;
                }
                // A bound that winds around the axis has no area in (angle, height) space.
                if (Math.Abs(u[^1] + Wrap(firstAngle - previousAngle) - u[0]) > Math.PI) return false;
                unwrapped.Add((u, v));
            }

            // The angle is periodic: bring every bound to the turn of the outer one.
            int reference = Math.Max(0, loops.FindIndex(loop => loop.IsOuter));
            double referenceU = unwrapped[reference].U.Average();
            var points = new List<IfcVector3>();
            var uv = new List<(double U, double V)>();
            var bounds = new List<IfcFaceTriangulator.Bound>(loops.Count);
            var boundaryEdges = new HashSet<long>();
            for (int l = 0; l < loops.Count; l++)
            {
                var (u, v) = unwrapped[l];
                double shift = l == reference ? 0 : Math.Tau * Math.Round((referenceU - u.Average()) / Math.Tau);
                var indices = new int[u.Length];
                for (int i = 0; i < u.Length; i++)
                {
                    indices[i] = points.Count;
                    points.Add(loops[l].Points[i]);
                    uv.Add((u[i] + shift, v[i]));
                }
                for (int i = 0; i < indices.Length; i++) boundaryEdges.Add(EdgeKey(indices[i], indices[(i + 1) % indices.Length]));
                bounds.Add(new IfcFaceTriangulator.Bound(indices, loops[l].IsOuter));
            }

            // Angle times the mean radius approximates arc length. Squeeze the axis direction to about one angular
            // step, so Delaunay edges join vertices that are close in angle instead of far across the surface.
            double scale = radiusSum / radiusCount;
            double step = scale * Math.Tau / AdvancedBrepSegmentsPerTurn;
            double heightExtent = uv.Max(p => p.V) - uv.Min(p => p.V);
            double heightScale = heightExtent > step ? step / heightExtent : 1;
            var flat = uv.Select(p => new IfcVector3(p.U * scale, p.V * heightScale, 0)).ToArray();
            if (IfcFaceTriangulator.Triangulate(flat, bounds) is not { } triangles) return false;
            FlipToDelaunay(flat, triangles, boundaryEdges);

            // The surface normal (the outward side, reversed when SameSense is false) decides the winding.
            double agreement = 0;
            for (int i = 0; i + 2 < triangles.Count; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                double u = (uv[a].U + uv[b].U + uv[c].U) / 3;
                var outward = frame.X * Math.Cos(u) + frame.Y * Math.Sin(u) - frame.Z * tanSemiAngle;
                agreement += IfcVector3.Dot(IfcVector3.Cross(points[b] - points[a], points[c] - points[a]), outward);
            }
            bool reverse = sameSense ? agreement < 0 : agreement > 0;
            for (int i = 0; i + 2 < triangles.Count; i += 3)
                builder.AddTriangle(points[triangles[i]], points[triangles[i + (reverse ? 2 : 1)]], points[triangles[i + (reverse ? 1 : 2)]]);
            return true;
        }

        private static double Wrap(double angle) => angle - Math.Tau * Math.Round(angle / Math.Tau);

        private static long EdgeKey(int a, int b) => ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);

        /// <summary>
        /// Flips inner edges of a triangulation until it is Delaunay in the plane, so that the long, thin triangles
        /// an ear-clipping triangulation of a rectangle produces become short ones between the two sides. Every
        /// vertex stays where it is; the edges in <paramref name="fixedEdges"/> are never flipped.
        /// </summary>
        private static void FlipToDelaunay(IfcVector3[] p, List<int> triangles, HashSet<long> fixedEdges)
        {
            static double Orient(IfcVector3 a, IfcVector3 b, IfcVector3 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

            // Work with counter-clockwise triangles; the caller orients the final winding.
            double area = 0;
            for (int t = 0; t + 2 < triangles.Count; t += 3)
                area += Orient(p[triangles[t]], p[triangles[t + 1]], p[triangles[t + 2]]);
            if (area < 0)
                for (int t = 0; t + 2 < triangles.Count; t += 3)
                    (triangles[t + 1], triangles[t + 2]) = (triangles[t + 2], triangles[t + 1]);

            double extent = Math.Max(p.Max(v => v.X) - p.Min(v => v.X), p.Max(v => v.Y) - p.Min(v => v.Y));
            double tolerance = 1e-10 * extent * extent;
            double inCircleTolerance = 1e-10 * extent * extent * extent * extent;
            for (int pass = 0; pass < 64; pass++)
            {
                var owner = new Dictionary<long, int>(triangles.Count);
                for (int t = 0; t + 2 < triangles.Count; t += 3)
                    for (int e = 0; e < 3; e++)
                        owner[((long)triangles[t + e] << 32) | (uint)triangles[t + (e + 1) % 3]] = t;

                var changed = new HashSet<int>();
                for (int t = 0; t + 2 < triangles.Count; t += 3)
                {
                    for (int e = 0; e < 3 && !changed.Contains(t); e++)
                    {
                        int i = triangles[t + e], j = triangles[t + (e + 1) % 3], k = triangles[t + (e + 2) % 3];
                        if (fixedEdges.Contains(EdgeKey(i, j)) || !owner.TryGetValue(((long)j << 32) | (uint)i, out int other)
                            || changed.Contains(other)) continue;

                        int l = -1;
                        for (int c = 0; c < 3; c++)
                            if (triangles[other + c] != i && triangles[other + c] != j) l = triangles[other + c];

                        // l inside the circle through i, j, k, and the quad i, l, j, k convex: replace diagonal i-j by k-l.
                        var (a, b, d) = (p[i] - p[l], p[j] - p[l], p[k] - p[l]);
                        double inside = (a.X * a.X + a.Y * a.Y) * (b.X * d.Y - d.X * b.Y)
                            - (b.X * b.X + b.Y * b.Y) * (a.X * d.Y - d.X * a.Y)
                            + (d.X * d.X + d.Y * d.Y) * (a.X * b.Y - b.X * a.Y);
                        if (inside <= inCircleTolerance || Orient(p[i], p[l], p[k]) <= tolerance || Orient(p[l], p[j], p[k]) <= tolerance)
                            continue;

                        (triangles[t], triangles[t + 1], triangles[t + 2]) = (i, l, k);
                        (triangles[other], triangles[other + 1], triangles[other + 2]) = (l, j, k);
                        changed.Add(t);
                        changed.Add(other);
                    }
                }
                if (changed.Count == 0) break;
            }
        }
    }
}
