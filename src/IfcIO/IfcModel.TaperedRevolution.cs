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
        GeometryPlacementPath enclosing, bool composePlacement = false)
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
        if ((startFrame.X - endFrame.X).Length > 8 * (Math.BitIncrement(1.0) - 1.0))
            return RejectGeometryItem(ctx, item, "the rectangular profile orientations do not match");

        var radial = new IfcVector3(axis.Y, -axis.X, 0);
        // The axis is a line, not a distinguished point. Choose the axial datum at the
        // first profile centre and compute radial distance before subtracting coordinates.
        double scale = Math.Max(Math.Abs(ratios.X), Math.Abs(ratios.Y));
        var scaled = ratios * Math.ScaleB(1.0, Math.Clamp(-Math.ILogB(scale), -1022, 1023));
        double norm = scaled.Length;
        double centreRadius = RadialCoordinate(startFrame.Origin) - RadialCoordinate(origin);
        var datum = startFrame.Origin - centreRadius * radial;
        var first = Section(start, startFrame);
        var last = Section(end, endFrame);
        bool positive = first[0].X > 0;
        if (first.Concat(last).Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y) ||
            (positive ? p.X <= 0 : p.X >= 0)))
            return RejectGeometryItem(ctx, item, "the profiles touch, cross or lie on opposite sides of the revolution axis");

        // A triangle diagonal can fold a thin, axially moving section between
        // otherwise valid samples. Certify the complete wedge, not just its caps.
        double expectedVolume = angle / 6 * (SectionMoment(0) + 4 * SectionMoment(0.5) + SectionMoment(1));
        int sections = 24;
        while (!TaperedRevolutionSectionsAreSimple(first, last, sections, angle, positive, expectedVolume))
        {
            if (sections == 6144)
                return RejectGeometryItem(ctx, item, "a non-intersecting tapered revolution could not be certified within the tessellation limit");
            sections *= 2;
            ctx.CheckVertexBudget(4L * (sections + 1));
        }
        const int corners = 4;
        int vertexCount = (sections + 1) * corners;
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
                vertices.Add(uv.Y * axis + uv.X * rotatedRadial);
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

        var frame = (composePlacement ? enclosing.ComposedFrame.Append(placement) : new GeometryFrame(placement))
            .Append(IfcTransform.Translation(datum));
        var transform = frame.Transform;
        var mesh = transform.ApplyTo(IfcMesh.Create(item.Id, meshName, vertices, indices));
        enclosing.MarkInstanceDependent();
        if (!SweepSurvivesPlacement(mesh, composePlacement ? null : enclosing) ||
            !IfcExtrudedAreaSolid.TranslationPreservesEdges(mesh.Vertices, mesh.Indices, i => transform.ApplyVector(vertices[i]), origin: transform.Origin) ||
            !IfcExtrudedAreaSolid.PreservesTranslationOffset(mesh,
                IfcExtrudedAreaSolid.TranslationRoundoff(frame.Frame.Origin, frame.OriginError, transform.Origin)))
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
                var offset = frame.Origin - startFrame.Origin;
                var corner = frame.ApplyVector(p);
                return new IfcVector3(centreRadius + IfcVector3.Dot(offset, radial) + IfcVector3.Dot(corner, radial),
                    IfcVector3.Dot(offset, axis) + IfcVector3.Dot(corner, axis), 0);
            }).ToArray();

        double SectionMoment(double t)
        {
            double r = Math.Abs(((1 - t) * (first[0] + first[2]) + t * (last[0] + last[2])).X * 0.5);
            return r * ((1 - t) * start!.XDim + t * end!.XDim) *
                ((1 - t) * start.YDim + t * end.YDim);
        }

        double RadialCoordinate(IfcVector3 p)
        {
            // Compensated difference of products keeps equivalent points on a
            // diagonal axis line equivalent even at large axial ordinates.
            double product = p.Y * scaled.X;
            return (Math.FusedMultiplyAdd(p.X, scaled.Y, -product) +
                Math.FusedMultiplyAdd(-p.Y, scaled.X, product)) / norm;
        }

        void AddTriangle(int a, int b, int c)
        {
            // Positive radial coordinates move towards -Z, so the initial CCW cap faces out.
            indices.Add(a);
            indices.Add(positive ? b : c);
            indices.Add(positive ? c : b);
        }
    }
}
