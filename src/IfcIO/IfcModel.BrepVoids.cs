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
    private static IfcMesh? ParseFacetedBrepWithVoids(GeometryReadContext ctx, StepEntity item, string meshName, ref bool incomplete)
    {
        var step = ctx.Step;
        if (step.Find(item.GetRef(0)) is not { } outerShell)
            return RejectGeometryItem(ctx, item, "the outer shell is missing");
        if (ReadFacetedReferences(ctx, item, outerShell, 0, ref incomplete) is not { Count: > 0 } outerFaces
            || ParseFacetedFaces(ctx, item, outerFaces, meshName, ref incomplete, outerShell.Id) is not { } outer)
            return RejectGeometryItem(ctx, item, $"the outer shell #{outerShell.Id} has no readable faces");

        var voids = new List<IfcMesh>();
        var seen = new HashSet<int> { outerShell.Id };
        var unreadable = new List<int>();
        foreach (int voidId in ReadFacetedReferences(ctx, item, item, 1, ref incomplete, reportEmpty: true))
        {
            if (!seen.Add(voidId)) continue;
            if (step.Find(voidId) is { } shell && ReadFacetedReferences(ctx, item, shell, 0, ref incomplete) is { Count: > 0 } voidFaces
                && ParseFacetedFaces(ctx, item, voidFaces, meshName, ref incomplete, voidId) is { } mesh)
                voids.Add(mesh);
            else
                unreadable.Add(voidId);
        }

        if (unreadable.Count > 0)
            ReportFacetedOmission(ctx, item,
                $"imported without {unreadable.Count} void shell(s) that have no readable faces ({string.Join(", ", unreadable.Select(id => $"#{id}"))})", ref incomplete);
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
    private static double SignedShellVolume(IfcMesh mesh) => SignedShellVolume(mesh.Vertices, mesh.Indices);

    private static double SignedShellVolume(IReadOnlyList<IfcVector3> vertices, IReadOnlyList<int> indices)
    {
        // Measure from a point of the shell so far-from-origin models do not lose precision.
        var origin = indices.Count > 0 ? vertices[indices[0]] : IfcVector3.Zero;
        double sum = 0;
        for (int i = 0; i + 2 < indices.Count; i += 3)
        {
            var a = vertices[indices[i]] - origin;
            var b = vertices[indices[i + 1]] - origin;
            var c = vertices[indices[i + 2]] - origin;
            sum += IfcVector3.Dot(a, IfcVector3.Cross(b, c));
        }
        return sum / 6.0;
    }
}
