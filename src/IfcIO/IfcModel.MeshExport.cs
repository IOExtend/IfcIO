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
        return closed
            ? ("Brep", shells.Select(id => w.Add("IFCFACETEDBREP", StepWriter.Ref(id))).ToList())
            : ("SurfaceModel", [w.Add("IFCSHELLBASEDSURFACEMODEL", StepWriter.List(shells.Select(StepWriter.Ref)))]);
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
