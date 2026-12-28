using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static (string Type, List<int> Ids) WriteBodyMesh(StepWriter w, IfcMesh mesh, bool tessellate)
    {
        var parts = IfcMeshTopology.GetParts(mesh.Vertices.Count, mesh.Indices);
        if (parts.Count == 0) throw new InvalidDataException("Cannot write a mesh without valid triangles.");

        bool closed = parts.All(part => part.Closed);
        if (tessellate)
            return ("Tessellation", [WriteMeshTriangulatedFaceSet(w, mesh.Vertices, parts.SelectMany(p => p.Indices).ToArray(), closed)]);

        var owners = closed ? FindFacetedVoidOwners(mesh, parts) : null;
        var shells = parts.Select(p => WriteMeshShell(w, mesh.Vertices, p.Indices, p.Closed)).ToList();
        if (owners is null)
            return ("SurfaceModel", [w.Add("IFCSHELLBASEDSURFACEMODEL", StepWriter.List(shells.Select(StepWriter.Ref)))]);

        var voids = Enumerable.Range(0, shells.Count).Where(i => owners[i] >= 0).ToLookup(i => owners[i], i => shells[i]);
        var solids = new List<int>();
        for (int i = 0; i < shells.Count; i++)
        {
            if (owners[i] >= 0) continue;
            string outer = StepWriter.Ref(shells[i]);
            solids.Add(voids.Contains(i)
                ? w.Add("IFCFACETEDBREPWITHVOIDS", $"{outer},{StepWriter.List(voids[i].Select(StepWriter.Ref))}")
                : w.Add("IFCFACETEDBREP", outer));
        }
        return ("Brep", solids);
    }

    /// <summary>
    /// Lost when rounding to the coordinates of the scaled mesh, which has the same shells, flattened a closed one or
    /// brought a void into contact with another shell; BudgetExceeded when that could not be decided.
    /// </summary>
    // shortcut: a detail of a shell as thin as the rounding of its coordinates may still flatten; compare faces when it matters.
    internal static BooleanSeparation CheckScaledShells(IfcMesh mesh, IfcMesh scaled, double? uniformScale = null)
    {
        var parts = IfcMeshTopology.GetParts(mesh.Vertices.Count, mesh.Indices);
        var scaledParts = IfcMeshTopology.GetParts(scaled.Vertices.Count, scaled.Indices);
        var volumes = new double[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            volumes[i] = SignedShellVolume(mesh.Vertices, parts[i].Indices);
            // The volume of a flat shell is a rounding error with either sign: it has nothing to lose and is no void.
            if (Math.Abs(volumes[i]) <= 1e-12 * Math.Pow(Box(mesh.Vertices, parts[i].Indices).Size.Length, 3)) volumes[i] = 0;
            if (!parts[i].Closed || volumes[i] == 0) continue;
            double after = SignedShellVolume(scaled.Vertices, scaledParts[i].Indices);
            if (after == 0 || (after < 0) != (volumes[i] < 0)) return BooleanSeparation.Lost;
        }
        // An open shell bounds no void.
        if (parts.Count < 2 || parts.Any(part => !part.Closed) || !volumes.Any(v => v < 0)) return BooleanSeparation.Preserved;
        if (uniformScale is { } factor && ScaledExactly(mesh.Vertices, scaled.Vertices, factor)) return BooleanSeparation.Preserved;
        return CheckRoundedVoids(mesh, scaled, scaledParts, volumes);
    }

    // Multiplication by a binary power only changes the exponent, except at underflow or
    // overflow. Require every scaled coordinate to be finite and recoverable before omitting contact detection.
    private static bool ScaledExactly(IReadOnlyList<IfcVector3> source, IReadOnlyList<IfcVector3> scaled, double factor)
    {
        double magnitude = Math.Abs(factor);
        if (!(magnitude > 0) || !double.IsFinite(magnitude)) return false;
        int power = Math.ILogB(magnitude);
        if (magnitude != Math.ScaleB(1, power) || source.Count != scaled.Count) return false;
        for (int i = 0; i < source.Count; i++)
        {
            var before = source[i];
            var after = scaled[i];
            if (!Exact(before.X, after.X) || !Exact(before.Y, after.Y) || !Exact(before.Z, after.Z)) return false;
        }
        return true;

        bool Exact(double before, double after) => double.IsFinite(after) && before * factor == after &&
            Math.ScaleB(factor < 0 ? -after : after, -power) == before;
    }

    // A void can leave its shell, or meet another, only through contact between their faces. Contact that rounding
    // brought is damage; contact that the source already has is not.
    private static BooleanSeparation CheckRoundedVoids(IfcMesh source, IfcMesh rounded,
        List<IfcMeshTopology.MeshPart> parts, double[] volumes)
    {
        var vertices = rounded.Vertices;
        int faceCount = parts.Sum(part => part.Indices.Count / 3);
        // Both grow with the mesh. Long faces overlap many boxes far from them, so the fixed part is generous.
        long budget = 32_000_000 + 64L * faceCount;
        long exactBudget = 250_000 + 2L * faceCount;

        // A void lies strictly inside the box of its outer shell; a stray inward shell elsewhere is not one.
        var sourceBounds = parts.Select(part => Box(source.Vertices, part.Indices)).ToArray();
        var bounds = parts.Select(part => Box(vertices, part.Indices)).ToArray();
        if (ShellTree(i => volumes[i] > 0, sourceBounds) is not { } outward) return BooleanSeparation.Preserved;
        var cavities = new bool[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            if (!(volumes[i] < 0)) continue;
            Visit(outward.Faces, outward.Root, sourceBounds[i], shell =>
            {
                if (volumes[shell] > -volumes[i] && StrictlyContains(sourceBounds[shell], sourceBounds[i])) cavities[i] = true;
            });
            if (budget < 0) return BooleanSeparation.BudgetExceeded;
        }

        if (!cavities.Any(cavity => cavity) || ShellTree(i => volumes[i] > 0 || cavities[i], bounds) is not { } neighbours)
            return BooleanSeparation.Preserved;
        var trees = new Dictionary<int, (BooleanFace[] Faces, BooleanFaceNode Root)>();
        var candidates = new List<int>();
        for (int i = 0; i < parts.Count; i++)
        {
            if (!cavities[i]) continue;
            candidates.Clear();
            // A void must stay clear of outward islands as well as its possible owners and
            // other voids. Check each pair of cavities only once.
            Visit(neighbours.Faces, neighbours.Root, bounds[i], shell =>
            {
                if ((!cavities[shell] || shell > i) && !Disjoint(bounds[i], bounds[shell])) candidates.Add(shell);
            });
            if (budget < 0) return BooleanSeparation.BudgetExceeded;
            var (faces, root) = Tree(i);
            foreach (int other in candidates)
            {
                var (otherFaces, otherRoot) = Tree(other);
                var result = Check(faces, root, otherFaces, otherRoot);
                if (result != BooleanSeparation.Preserved) return result;
            }
        }
        return budget < 0 ? BooleanSeparation.BudgetExceeded : BooleanSeparation.Preserved;

        BooleanSeparation Check(BooleanFace[] first, BooleanFaceNode f, BooleanFace[] second, BooleanFaceNode g)
        {
            if (--budget < 0) return BooleanSeparation.BudgetExceeded;
            if (Disjoint(f.Bounds, g.Bounds)) return BooleanSeparation.Preserved;
            if (f.Left is not null && (g.Left is null || f.Count >= g.Count))
            {
                var result = Check(first, f.Left, second, g);
                return result == BooleanSeparation.Preserved ? Check(first, f.Right!, second, g) : result;
            }
            if (g.Left is not null)
            {
                var result = Check(first, f, second, g.Left);
                return result == BooleanSeparation.Preserved ? Check(first, f, second, g.Right!) : result;
            }
            for (int i = f.Start; i < f.Start + f.Count; i++)
                for (int j = g.Start; j < g.Start + g.Count; j++)
                {
                    if (--budget < 0) return BooleanSeparation.BudgetExceeded;
                    var a = first[i]; var b = second[j];
                    if (Disjoint(a.Bounds, b.Bounds)) continue;
                    var origin = vertices[a.A];
                    if (FacesSeparated(a, b, k => vertices[k] - origin)) continue;
                    if (--exactBudget < 0) return BooleanSeparation.BudgetExceeded;
                    if (ExactlySeparated(a, b, source.Vertices) && !ExactlySeparated(a, b, vertices))
                        return BooleanSeparation.Lost;
                }
            return BooleanSeparation.Preserved;
        }

        (BooleanFace[] Faces, BooleanFaceNode Root)? ShellTree(Func<int, bool> include, IfcBoundingBox[] boxes)
        {
            var shells = Enumerable.Range(0, parts.Count).Where(include).Select(i => new BooleanFace(i, i, i, boxes[i])).ToArray();
            return shells.Length == 0 ? null : (shells, BuildFaceTree(shells, 0, shells.Length));
        }

        void Visit(BooleanFace[] shells, BooleanFaceNode node, IfcBoundingBox box, Action<int> visit)
        {
            if (--budget < 0 || Disjoint(node.Bounds, box)) return;
            if (node.Left is not null)
            {
                Visit(shells, node.Left, box, visit);
                Visit(shells, node.Right!, box, visit);
                return;
            }
            for (int i = node.Start; i < node.Start + node.Count; i++) visit(shells[i].A);
        }

        (BooleanFace[] Faces, BooleanFaceNode Root) Tree(int part)
        {
            if (trees.TryGetValue(part, out var cached)) return cached;
            var indices = parts[part].Indices;
            var faces = new BooleanFace[indices.Count / 3];
            for (int i = 0; i < faces.Length; i++)
            {
                int a = indices[3 * i], b = indices[3 * i + 1], c = indices[3 * i + 2];
                faces[i] = new(a, b, c, Box(vertices, [a, b, c]));
            }
            return trees[part] = (faces, BuildFaceTree(faces, 0, faces.Length));
        }
    }

    private static IfcBoundingBox Box(IReadOnlyList<IfcVector3> points, List<int> indices)
    {
        var box = new IfcBoundingBox(points[indices[0]], points[indices[0]]);
        foreach (int index in indices) box = EncloseBoth(box, new(points[index], points[index]));
        return box;
    }

    private static bool StrictlyContains(IfcBoundingBox outer, IfcBoundingBox inner) =>
        outer.Min.X < inner.Min.X && outer.Min.Y < inner.Min.Y && outer.Min.Z < inner.Min.Z &&
        outer.Max.X > inner.Max.X && outer.Max.Y > inner.Max.Y && outer.Max.Z > inner.Max.Z;

    private static int[] FindFacetedVoidOwners(IfcMesh mesh, List<IfcMeshTopology.MeshPart> parts)
    {
        var owners = FindVoidOwners(mesh, parts) ?? throw VoidWorkLimit();
        if (owners.Any(i => i >= 0))
        {
            // For disjoint connected boundaries, one interior sample proves containment of the
            // whole shell. A void in contact with its outer shell or another void would be invalid.
            var separation = CheckBooleanFaceSeparation(mesh, mesh, IfcTransform.Identity, parts, owners);
            if (separation == BooleanSeparation.BudgetExceeded) throw VoidWorkLimit();
            if (separation == BooleanSeparation.Lost)
                throw new InvalidDataException($"Cannot write mesh '{mesh.Name}': a void touches its outer shell or another void.");
        }
        return owners;

        InvalidDataException VoidWorkLimit() =>
            new($"Cannot write mesh '{mesh.Name}': faceted void classification exceeded the work limit.");
    }

    // The enclosing shell of each inward shell, -1 for the others, or null when the work limit is exceeded.
    private static int[]? FindVoidOwners(IfcMesh mesh, List<IfcMeshTopology.MeshPart> parts)
    {
        var owners = new int[parts.Count];
        Array.Fill(owners, -1);
        if (parts.Count < 2) return owners;
        var vertices = mesh.Vertices;
        var volumes = parts.Select(p => SignedShellVolume(vertices, p.Indices)).ToArray();
        if (!volumes.Any(v => v < 0)) return owners;
        var bounds = parts.Select(part =>
        {
            var first = vertices[part.Indices[0]];
            var box = new IfcBoundingBox(first, first);
            foreach (int index in part.Indices)
                box = EncloseBoth(box, new(vertices[index], vertices[index]));
            return box;
        }).ToArray();
        // The tree holds whole shells, not faces: only those around a void are candidates for its owner.
        var outward = Enumerable.Range(0, parts.Count).Where(i => volumes[i] > 0 && double.IsFinite(volumes[i]))
            .Select(i => new BooleanFace(i, i, i, bounds[i])).ToArray();
        if (outward.Length == 0) return owners;
        var tree = BuildFaceTree(outward, 0, outward.Length);
        int budget = 8_000_000;
        var candidates = new List<int>();
        for (int i = 0; i < parts.Count; i++)
        {
            if (!(volumes[i] < 0) || !double.IsFinite(volumes[i])) continue;
            candidates.Clear();
            FindCandidates(tree, i);
            if (budget < 0) return null;
            foreach (int shell in candidates.OrderBy(shell => volumes[shell]))
            {
                var indices = parts[shell].Indices;
                budget -= indices.Count / 3;
                if (budget < 0) return null;
                // Bounds alone cannot establish containment in a concave shell. Of the shells
                // enclosing this void, the smallest is its owner (there may be solid islands).
                if (!EnclosesPoint(vertices, indices, vertices[parts[i].Indices[0]])) continue;
                owners[i] = shell;
                break;
            }
        }

        return owners;

        void FindCandidates(BooleanFaceNode node, int cavity)
        {
            budget--;
            if (!StrictlyContains(node.Bounds, bounds[cavity])) return;
            if (node.Left is not null)
            {
                FindCandidates(node.Left, cavity);
                FindCandidates(node.Right!, cavity);
                return;
            }
            for (int i = node.Start; i < node.Start + node.Count; i++)
            {
                int shell = outward[i].A;
                if (volumes[shell] > -volumes[cavity] && StrictlyContains(bounds[shell], bounds[cavity])) candidates.Add(shell);
            }
        }

        static bool EnclosesPoint(IReadOnlyList<IfcVector3> vertices, List<int> indices, IfcVector3 point)
        {
            // Sum the oriented solid angles of the triangles seen from the sample.
            // A closed exterior covers the unit sphere once from the inside and zero times from outside.
            double angle = 0;
            for (int i = 0; i < indices.Count; i += 3)
            {
                var a = Direction(vertices[indices[i]] - point);
                var b = Direction(vertices[indices[i + 1]] - point);
                var c = Direction(vertices[indices[i + 2]] - point);
                angle += 2 * Math.Atan2(IfcVector3.Dot(a, IfcVector3.Cross(b, c)),
                    1 + IfcVector3.Dot(a, b) + IfcVector3.Dot(b, c) + IfcVector3.Dot(c, a));
            }
            return angle > 2 * Math.PI;

            static IfcVector3 Direction(IfcVector3 v)
            {
                double max = AbsMax(v);
                return max > 0 ? new IfcVector3(v.X / max, v.Y / max, v.Z / max).Normalized() : IfcVector3.Zero;
            }
        }
    }

    private static int WriteBooleanMesh(StepWriter w, IfcMesh mesh, bool tessellate)
    {
        var parts = IfcMeshTopology.GetParts(mesh.Vertices.Count, mesh.Indices);
        if (parts.Count == 0 || parts.Any(part => !part.Closed))
            throw new InvalidDataException("A Boolean mesh operand must be closed.");
        if (tessellate)
            return WriteMeshTriangulatedFaceSet(w, mesh.Vertices, parts.SelectMany(p => p.Indices).ToArray(), true);
        if (parts.Count != 1)
            throw new InvalidDataException("A faceted Boolean mesh operand must have one connected shell.");
        return w.Add("IFCFACETEDBREP", StepWriter.Ref(WriteMeshShell(w, mesh.Vertices, parts[0].Indices, true)));
    }
}
