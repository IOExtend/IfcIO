using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static IfcMesh? ParseCompositeExtrusion(
        GeometryReadContext ctx, StepEntity extrusion, StepEntity composite, string meshName)
    {
        // Limit pairwise separation checks to a practical number of children.
        const int maxProfiles = 256;
        if (!IsArea(composite) ||
            ReadCompleteRefs(composite, 2) is not { Count: >= 2 and <= maxProfiles } refs ||
            refs.Distinct().Count() != refs.Count ||
            extrusion.GetReal(3) is not double depth || !double.IsFinite(depth) || depth <= 0 ||
            ParseOptionalDirection(ctx.Step, extrusion.GetRef(2)) is not { } direction || direction.Z == 0)
            return null;

        var position = ParseAxis2Placement(ctx.Step, extrusion.GetRef(1));
        var shear = new IfcTransform(IfcVector3.UnitX, IfcVector3.UnitY, direction, IfcVector3.Zero);
        var transform = position.Multiply(shear);
        var vertices = new List<IfcVector3>();
        var indices = new List<int>();
        var sections = new List<IfcBoundingBox>();
        foreach (int id in refs)
        {
            if (ctx.Step.Find(id) is not { } child || !IsArea(child))
                return null;

            IReadOnlyList<IfcVector3> outer;
            IfcArbitraryProfileDefWithVoids.Cap? cap = null;
            if (child.Type.Equals("IFCARBITRARYCLOSEDPROFILEDEF", StringComparison.OrdinalIgnoreCase))
            {
                int remaining = IfcFaceTriangulator.MaxFaceVertices;
                if (ReadClosedProfilePolyline(ctx.Step, child.GetRef(2), ref remaining) is not { } ring)
                    return null;
                outer = ring;
            }
            else if (child.Type.Equals("IFCARBITRARYPROFILEDEFWITHVOIDS", StringComparison.OrdinalIgnoreCase))
            {
                if (ParseProfileWithVoids(ctx.Step, child, "") is not { } voided)
                    return null;
                outer = voided.OuterBoundary;
                cap = voided.TriangulatedCap;
            }
            else if (child.Type.Equals("IFCRECTANGLEPROFILEDEF", StringComparison.OrdinalIgnoreCase) &&
                child.GetReal(3) is double width && double.IsFinite(width) && width > 0 &&
                child.GetReal(4) is double height && double.IsFinite(height) && height > 0 &&
                ParseProfile(ctx, id, out var rotation) is { } rectangle)
            {
                outer = rectangle.GetBoundaryPoints().Select(rotation.Apply).ToArray();
            }
            else
            {
                return null;
            }

            // A shared interface would need a geometric union, not two capped solids.
            // Disjoint XY bounding boxes are a conservative sufficient condition.
            var bounds = IfcBoundingBox.FromPoints(outer);
            if (sections.Any(b => b.Min.X <= bounds.Max.X && b.Max.X >= bounds.Min.X &&
                                  b.Min.Y <= bounds.Max.Y && b.Max.Y >= bounds.Min.Y))
                return null;
            sections.Add(bounds);
            cap ??= IfcArbitraryProfileDefWithVoids.TriangulateCap(outer, []);
            if (cap is null)
                return null;

            int first = vertices.Count;
            ctx.CheckVertexBudget(first + 2L * cap.Vertices.Count);
            var component = IfcExtrudedAreaSolid.ExtrudeCap(cap, transform, depth, meshName);
            if (component.Vertices.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)))
                return null;
            vertices.AddRange(component.Vertices);
            var faces = component.Indices;
            bool mirror = transform.Determinant < 0;
            for (int i = 0; i < faces.Count; i += 3)
            {
                indices.Add(first + faces[i]);
                indices.Add(first + faces[i + (mirror ? 2 : 1)]);
                indices.Add(first + faces[i + (mirror ? 1 : 2)]);
            }
        }
        return IfcMesh.Create(0, meshName, vertices, indices);

        static bool IsArea(StepEntity entity) =>
            string.Equals(entity.GetRaw(0), ".AREA.", StringComparison.OrdinalIgnoreCase);
    }
}
