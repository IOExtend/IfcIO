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

        var shells = parts.Select(p => WriteMeshShell(w, mesh.Vertices, p.Indices, p.Closed)).ToList();
        if (!closed)
            return ("SurfaceModel", [w.Add("IFCSHELLBASEDSURFACEMODEL", StepWriter.List(shells.Select(StepWriter.Ref)))]);

        var owners = FindFacetedVoidOwners(mesh, parts);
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

    private static int[] FindFacetedVoidOwners(IfcMesh mesh, List<IfcMeshTopology.MeshPart> parts)
    {
        var owners = new int[parts.Count];
        Array.Fill(owners, -1);
        if (parts.Count < 2) return owners;
        var vertices = mesh.Vertices;
        var volumes = parts.Select(p => SignedShellVolume(vertices, p.Indices)).ToArray();
        if (!volumes.Any(v => v < 0)) return owners;
        var outward = Enumerable.Range(0, parts.Count).Where(i => volumes[i] > 0 && double.IsFinite(volumes[i]))
            .OrderBy(i => volumes[i]).ToArray();
        var bounds = parts.Select(part =>
        {
            var first = vertices[part.Indices[0]];
            var box = new IfcBoundingBox(first, first);
            foreach (int index in part.Indices)
                box = EncloseBoth(box, new(vertices[index], vertices[index]));
            return box;
        }).ToArray();
        int budget = 8_000_000;
        for (int i = 0; i < parts.Count; i++)
        {
            if (!(volumes[i] < 0) || !double.IsFinite(volumes[i])) continue;
            foreach (int shell in outward)
            {
                if (--budget < 0) throw VoidWorkLimit();
                if (volumes[shell] <= -volumes[i] || !StrictlyContains(bounds[shell], bounds[i])) continue;
                var indices = parts[shell].Indices;
                budget -= indices.Count / 3;
                if (budget < 0) throw VoidWorkLimit();
                // Bounds alone cannot establish containment in a concave shell. Of the shells
                // enclosing this void, the smallest is its owner (there may be solid islands).
                if (!EnclosesPoint(vertices, indices, vertices[parts[i].Indices[0]])) continue;
                owners[i] = shell;
                break;
            }
        }

        if (owners.Any(i => i >= 0))
        {
            // For disjoint connected boundaries, one interior sample proves containment of the
            // whole shell. Reject contacting boundaries rather than writing an invalid void.
            var separation = CheckBooleanFaceSeparation(mesh, mesh, IfcTransform.Identity, (a, b) =>
                owners[a] == b || owners[b] == a || (owners[a] >= 0 && owners[a] == owners[b]));
            if (separation == BooleanSeparation.BudgetExceeded) throw VoidWorkLimit();
            if (separation == BooleanSeparation.Lost)
                throw new InvalidDataException("Cannot write a faceted void that touches its outer shell or another void.");
        }
        return owners;

        static InvalidDataException VoidWorkLimit() => new("Faceted void classification exceeds the work limit.");

        static bool StrictlyContains(IfcBoundingBox outer, IfcBoundingBox inner) =>
            outer.Min.X < inner.Min.X && outer.Min.Y < inner.Min.Y && outer.Min.Z < inner.Min.Z &&
            outer.Max.X > inner.Max.X && outer.Max.Y > inner.Max.Y && outer.Max.Z > inner.Max.Z;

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
