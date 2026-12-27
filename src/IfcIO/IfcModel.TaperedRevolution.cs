using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static bool IsTaperedRevolution(StepEntity item) =>
        item.Type.Equals("IFCREVOLVEDAREASOLIDTAPERED", StringComparison.OrdinalIgnoreCase);

    // Two equally oriented rectangular AREA profiles have a one-to-one corner correspondence.
    // Interpolate their radial and axial coordinates, then rotate each section about Axis.
    // Restrict this first reader to partial turns wholly on one side of the axis.
    private static IfcMesh? ParseTaperedRevolution(GeometryReadContext ctx, StepEntity item, string meshName,
        GeometryPlacementPath enclosing)
    {
        var step = ctx.Step;
        if (ctx.Schema == IfcSchema.Ifc2x3)
            return RejectGeometryItem(ctx, item, "IfcRevolvedAreaSolidTapered does not exist in IFC2x3");

        double angle = (item.GetReal(3) ?? double.NaN) * ctx.RadiansPerAngleUnit;
        if (!double.IsFinite(angle) || angle <= 0 || angle >= Math.Tau - 8 * (Math.BitIncrement(Math.Tau) - Math.Tau))
            return RejectGeometryItem(ctx, item, "only positive partial turns are supported");

        if (step.Find(item.GetRef(2)) is not { } axisEntity ||
            !axisEntity.Type.Equals("IFCAXIS1PLACEMENT", StringComparison.OrdinalIgnoreCase) ||
            ReadProfileVector(step.Find(axisEntity.GetRef(0)), "IFCCARTESIANPOINT", 3) is not { Z: 0 } origin ||
            ReadProfileVector(step.Find(axisEntity.GetRef(1)), "IFCDIRECTION", 3) is not { Z: 0 } ratios ||
            NormalizeDirection(ratios) is not { } axis)
            return RejectGeometryItem(ctx, item, "the revolution axis must be valid and lie in the profile plane");

        if (!HasValidCompositePlacement(step, item, 1, dimensions: 3, allowOmitted: true) ||
            ReadComposedMirroredSectionSweepPlacement(step, item.GetRef(1)) is not { } placement)
            return RejectGeometryItem(ctx, item, "the solid placement is invalid");

        var start = ReadRectangle(item.GetRef(0), out var startFrame);
        var end = ReadRectangle(item.GetRef(4), out var endFrame);
        if (start is null || end is null)
            return RejectGeometryItem(ctx, item, "only rectangular area profiles with positive dimensions and valid placements are supported");
        if (startFrame.X != endFrame.X)
            return RejectGeometryItem(ctx, item, "the rectangular profile orientations do not match");

        var radial = new IfcVector3(axis.Y, -axis.X, 0);
        var first = Section(start, startFrame);
        var last = Section(end, endFrame);
        bool positive = first[0].X > 0;
        if (first.Concat(last).Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) ||
            (positive ? p.X <= 0 : p.X >= 0)))
            return RejectGeometryItem(ctx, item, "the profiles touch, cross or lie on opposite sides of the revolution axis");

        const int sections = 24;
        const int corners = 4;
        const int vertexCount = (sections + 1) * corners;
        ctx.CheckVertexBudget(vertexCount);
        var vertices = new List<IfcVector3>(vertexCount);
        for (int j = 0; j <= sections; j++)
        {
            double t = (double)j / sections;
            double theta = t * angle;
            var rotatedRadial = Math.Cos(theta) * radial - Math.Sin(theta) * IfcVector3.UnitZ;
            for (int i = 0; i < corners; i++)
            {
                var uv = (1 - t) * first[i] + t * last[i];
                vertices.Add(origin + uv.Y * axis + uv.X * rotatedRadial);
            }
        }

        var indices = new List<int>(sections * 24 + 12);
        AddTriangle(0, 1, 2);
        AddTriangle(0, 2, 3);
        for (int j = 0; j < sections; j++)
        {
            for (int i = 0; i < corners; i++)
            {
                int a = j * corners + i;
                int b = j * corners + (i + 1) % corners;
                AddTriangle(a, a + corners, b + corners);
                AddTriangle(a, b + corners, b);
            }
        }
        int k = sections * corners;
        AddTriangle(k, k + 2, k + 1);
        AddTriangle(k, k + 3, k + 2);

        var mesh = placement.ApplyTo(IfcMesh.Create(item.Id, meshName, vertices, indices));
        enclosing.MarkInstanceDependent();
        if (!SweepSurvivesPlacement(mesh, enclosing))
        {
            ctx.ChargeVertices(vertexCount);
            enclosing.RejectPlacedOperand(item.Id, "tapered revolution");
            return RejectGeometryItem(ctx, item, "the tapered revolution collapsed after placement (degenerate triangles or no finite volume)");
        }
        return mesh;

        IfcRectangleProfileDef? ReadRectangle(int? id, out IfcTransform frame)
        {
            frame = IfcTransform.Identity;
            if (step.Find(id) is not { } profile ||
                !profile.Type.Equals("IFCRECTANGLEPROFILEDEF", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(profile.GetRaw(0), ".AREA.", StringComparison.OrdinalIgnoreCase) ||
                !HasValidCompositePlacement(step, profile, 2, dimensions: 2, allowOmitted: true) ||
                profile.GetReal(3) is not double width || !double.IsFinite(width) || width <= 0 ||
                profile.GetReal(4) is not double height || !double.IsFinite(height) || height <= 0)
                return null;
            frame = ParseAxis2Placement(step, profile.GetRef(2));
            return new IfcRectangleProfileDef(width, height);
        }

        IfcVector3[] Section(IfcRectangleProfileDef rectangle, IfcTransform frame) =>
            rectangle.GetBoundaryPoints().Select(p =>
            {
                var offset = frame.Apply(p) - origin;
                return new IfcVector3(IfcVector3.Dot(offset, radial), IfcVector3.Dot(offset, axis), 0);
            }).ToArray();

        void AddTriangle(int a, int b, int c)
        {
            // Positive radial coordinates move towards -Z, so the initial CCW cap faces out.
            indices.Add(a);
            indices.Add(positive ? b : c);
            indices.Add(positive ? c : b);
        }
    }
}
