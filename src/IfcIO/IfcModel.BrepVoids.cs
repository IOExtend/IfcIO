using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    /// <summary>
    /// Meshes an <c>IfcFacetedBrepWithVoids</c>: the faces of the outer shell and of every void shell are
    /// triangulated like those of an <c>IfcFacetedBrep</c> and merged into one mesh. A void shell that cannot
    /// be read is left out and reported in <see cref="GeometryImportWarnings"/>; an unreadable outer shell
    /// fails the item.
    /// </summary>
    private static IfcMesh? ParseFacetedBrepWithVoids(GeometryReadContext ctx, StepEntity item, string meshName)
    {
        var step = ctx.Step;
        if (step.Find(item.GetRef(0)) is not { } outerShell)
            return RejectGeometryItem(ctx, item, "the outer shell is missing");
        if (ParseFacetedFaces(step, item, outerShell.GetRefList(0), meshName) is not { } outer)
            return RejectGeometryItem(ctx, item, $"the outer shell #{outerShell.Id} has no readable faces");

        var voids = new List<IfcMesh>();
        var seen = new HashSet<int> { outerShell.Id };
        var unreadable = new List<int>();
        foreach (int voidId in item.GetRefList(1))
        {
            if (!seen.Add(voidId)) continue;
            if (step.Find(voidId) is { } shell && ParseFacetedFaces(step, item, shell.GetRefList(0), meshName) is { } mesh)
                voids.Add(mesh);
            else
                unreadable.Add(voidId);
        }

        if (unreadable.Count > 0)
            ctx.GeometryWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"{item.Type} #{item.Id}: imported without {unreadable.Count} void shell(s) that have no readable faces ({string.Join(", ", unreadable.Select(id => $"#{id}"))})."));
        return CombineShellsWithVoids(item.Id, meshName, outer, voids);
    }

    /// <summary>
    /// Merges the mesh of an outer shell with the meshes of its void shells. IFC defines the normals of the
    /// outer shell to point away from the solid and those of a void shell to point into the void, so each
    /// closed void must wind opposite to the outer shell. Writers do not all follow this, so a void whose
    /// enclosed volume has the same sign as the outer shell's is reversed. A void with no measurable volume,
    /// such as an open shell, keeps its authored winding.
    /// </summary>
    private static IfcMesh CombineShellsWithVoids(int id, string meshName, IfcMesh outer, List<IfcMesh> voids)
    {
        if (voids.Count == 0) return outer;

        double outerSign = SignedShellVolume(outer) < 0 ? -1 : 1;
        var vertices = new List<IfcVector3>(outer.Vertices.Count + voids.Sum(v => v.Vertices.Count));
        var indices = new List<int>(outer.Indices.Count + voids.Sum(v => v.Indices.Count));
        vertices.AddRange(outer.Vertices);
        indices.AddRange(outer.Indices);

        foreach (var shell in voids)
        {
            double extent = shell.BoundingBox.Size.Length;
            double volume = SignedShellVolume(shell);
            bool reverse = Math.Abs(volume) > 1e-12 * extent * extent * extent && volume * outerSign > 0;
            int offset = vertices.Count;
            vertices.AddRange(shell.Vertices);
            for (int i = 0; i + 2 < shell.Indices.Count; i += 3)
            {
                indices.Add(shell.Indices[i] + offset);
                indices.Add(shell.Indices[i + (reverse ? 2 : 1)] + offset);
                indices.Add(shell.Indices[i + (reverse ? 1 : 2)] + offset);
            }
        }
        return IfcMesh.Create(id, meshName, vertices, indices);
    }

    /// <summary>Volume enclosed by a shell, positive when its normals point away from the enclosed region.</summary>
    private static double SignedShellVolume(IfcMesh mesh)
    {
        // Measure from a point of the shell so far-from-origin models do not lose precision.
        var origin = mesh.Vertices.Count > 0 ? mesh.Vertices[0] : IfcVector3.Zero;
        double sum = 0;
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]] - origin;
            var b = mesh.Vertices[mesh.Indices[i + 1]] - origin;
            var c = mesh.Vertices[mesh.Indices[i + 2]] - origin;
            sum += IfcVector3.Dot(a, IfcVector3.Cross(b, c));
        }
        return sum / 6.0;
    }
}
