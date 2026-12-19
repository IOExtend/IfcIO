using System.Globalization;
using IfcIO.Core;
using IfcIO.Geometry;

namespace IfcIO;

public sealed partial class IfcModel
{
    /// <summary>Profile vertices per full circle used to match the start and end profile of a tapered extrusion.</summary>
    private const int TaperedProfileSegments = 16;

    /// <summary>Directions within about 1e-6 of the profile plane cannot be swept.</summary>
    private const double MinTaperedDirectionZ = 1e-6;

    /// <summary>
    /// Meshes an <c>IfcExtrudedAreaSolidTapered</c> in representation coordinates. Every vertex of the swept area
    /// moves in a straight line onto the matching vertex of the end swept area, which lies in the same plane
    /// translated by <c>Depth</c> along <c>ExtrudedDirection</c>. Independent start and end profiles must be area profiles without voids
    /// that have the same number of vertices; otherwise the item is reported in
    /// <see cref="GeometryImportWarnings"/> and not imported.
    /// An AREA <c>IfcDerivedProfileDef</c> end may directly reference the start profile with a uniform 2D
    /// operator with default axes and zero origin. Its positive finite scale (1 when omitted) acts on the
    /// placed profile about the section origin, including any supported holes.
    /// </summary>
    private static IfcMesh? ParseTaperedExtrusion(GeometryReadContext ctx, StepEntity item, string meshName)
    {
        if (item.GetReal(3) is not double depth || !double.IsFinite(depth) || depth <= 0)
            return RejectGeometryItem(ctx, item, "the depth is not a positive number");

        var direction = item.IsNullParameter(2) ? IfcVector3.UnitZ : ParseOptionalDirection(ctx.Step, item.GetRef(2));
        if (direction is not { } extrusion || Math.Abs(extrusion.Z) < MinTaperedDirectionZ)
            return RejectGeometryItem(ctx, item, "the extrusion direction is missing or lies in the profile plane");

        var startProfile = ParseProfile(ctx, item.GetRef(0), out var startRotation);
        if (startProfile is null)
            return RejectGeometryItem(ctx, item, "the swept area is not a supported profile");
        List<IfcVector3> start;
        List<IfcVector3> end;
        if (ReadTaperedEndScale(ctx.Step, item.GetRef(0), item.GetRef(4)) is double scale)
        {
            if (startProfile.HasVoids)
                return ParseScaledVoidedTaper(ctx, item, meshName, startProfile, scale, depth, extrusion);

            // Keep corresponding vertices and scale the placed ring about the section origin,
            // not about the profile's own center. The extrusion placement is applied below.
            start = TaperedProfileRing(startProfile, startRotation);
            end = start.Select(p => p * scale).ToList();
            if (end.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)))
                return RejectGeometryItem(ctx, item, "the scaled end profile has non-finite coordinates");
        }
        else
        {
            var endProfile = ParseProfile(ctx, item.GetRef(4), out var endRotation);
            if (endProfile is null)
                return RejectGeometryItem(ctx, item, "the end swept area is not a supported profile");
            if (startProfile.HasVoids || endProfile.HasVoids)
                return RejectGeometryItem(ctx, item, "profiles with voids are not interpolated");
            start = TaperedProfileRing(startProfile, startRotation);
            end = TaperedProfileRing(endProfile, endRotation);
        }

        if (start.Count != end.Count)
            return RejectGeometryItem(ctx, item, string.Create(CultureInfo.InvariantCulture,
                $"the swept area has {start.Count} vertices but the end swept area has {end.Count}; only matching vertex counts are interpolated"));
        if (start.Count < 3)
            return RejectGeometryItem(ctx, item, "the profiles have fewer than three vertices");

        var startCap = TriangulateTaperedCap(start);
        var endCap = TriangulateTaperedCap(end);
        if (startCap.Count == 0 || endCap.Count == 0)
            return RejectGeometryItem(ctx, item, "a profile has no area or cannot be triangulated");

        int n = start.Count;
        ctx.CheckVertexBudget(2L * n);
        var vertices = new List<IfcVector3>(2 * n);
        foreach (var p in start) vertices.Add(new IfcVector3(p.X, p.Y, 0));
        foreach (var p in end) vertices.Add(new IfcVector3(p.X, p.Y, depth));

        var indices = new List<int>(6 * n + startCap.Count + endCap.Count);
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            indices.AddRange([i, next, next + n, i, next + n, i + n]);
        }
        for (int i = 0; i < startCap.Count; i += 3)
            indices.AddRange([startCap[i], startCap[i + 2], startCap[i + 1]]);
        for (int i = 0; i < endCap.Count; i += 3)
            indices.AddRange([endCap[i] + n, endCap[i + 1] + n, endCap[i + 2] + n]);

        // As for IfcExtrudedAreaSolid: sweep along local Z, then shear Z onto ExtrudedDirection.
        return PlaceTaperedMesh(ctx, item, IfcMesh.Create(item.Id, meshName, vertices, indices), extrusion);
    }

    private static IfcMesh? ParseScaledVoidedTaper(GeometryReadContext ctx, StepEntity item, string meshName,
        IfcProfileDef profile, double scale, double depth, IfcVector3 extrusion)
    {
        // The supported profile caps already include their 2D placement. A positive uniform scale
        // takes each triangulated face and each outer/inner boundary edge to its corresponding end.
        var cap = profile switch
        {
            IfcArbitraryProfileDefWithVoids polygon => polygon.TriangulatedCap,
            IfcRectangleHollowProfileDef rectangle => rectangle.TriangulateCap(),
            IfcCircleHollowProfileDef circle => circle.CreateCap(TaperedProfileSegments),
            _ => null,
        };
        if (cap is null)
            return RejectGeometryItem(ctx, item, "the profile with voids cannot be triangulated");

        if (cap.Vertices.Any(p => !double.IsFinite(p.X * scale) || !double.IsFinite(p.Y * scale)))
            return RejectGeometryItem(ctx, item, "the scaled end profile has non-finite coordinates");
        if (!HasPositiveCapTriangles(cap, 1))
            return RejectGeometryItem(ctx, item, "the start profile has collapsed or inverted triangles");
        if (scale != 1 && !HasPositiveCapTriangles(cap, scale))
            return RejectGeometryItem(ctx, item, "the scaled end profile has collapsed or inverted triangles");

        ctx.CheckVertexBudget(2L * cap.Vertices.Count);
        var local = IfcExtrudedAreaSolid.ExtrudeCap(cap, IfcTransform.Identity, depth, meshName, scale, item.Id);
        return PlaceTaperedMesh(ctx, item, local, extrusion);
    }

    private static bool HasPositiveCapTriangles(IfcArbitraryProfileDefWithVoids.Cap cap, double scale)
    {
        // Test the rounded XY coordinates that ExtrudeCap writes. One wall can vanish while
        // the total cap area and all indexed edge pairs still look correct.
        for (int i = 0; i < cap.Indices.Count; i += 3)
        {
            var a = cap.Vertices[cap.Indices[i]] * scale;
            var b = cap.Vertices[cap.Indices[i + 1]] * scale;
            var c = cap.Vertices[cap.Indices[i + 2]] * scale;
            double twiceArea = IfcVector3.Cross(b - a, c - a).Z;
            if (!double.IsFinite(twiceArea) || twiceArea <= 0)
                return false;
        }
        return true;
    }

    private static IfcMesh PlaceTaperedMesh(GeometryReadContext ctx, StepEntity item, IfcMesh local, IfcVector3 extrusion)
    {
        var shear = new IfcTransform(IfcVector3.UnitX, IfcVector3.UnitY, extrusion, IfcVector3.Zero);
        return ParseAxis2Placement(ctx.Step, item.GetRef(1)).Multiply(shear).ApplyTo(local);
    }

    private static double? ReadTaperedEndScale(StepFile step, int? startId, int? endId)
    {
        if (step.Find(endId) is not { } derived ||
            !derived.Type.Equals("IFCDERIVEDPROFILEDEF", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(derived.GetRaw(0), ".AREA.", StringComparison.OrdinalIgnoreCase) ||
            derived.GetRef(2) != startId ||
            step.Find(derived.GetRef(3)) is not { } op ||
            !op.Type.Equals("IFCCARTESIANTRANSFORMATIONOPERATOR2D", StringComparison.OrdinalIgnoreCase) ||
            !op.IsNullParameter(0) || !op.IsNullParameter(1) ||
            ReadProfileVector(step.Find(op.GetRef(2)), "IFCCARTESIANPOINT", dimensions: 2) is not { } origin ||
            origin != IfcVector3.Zero)
            return null;

        double scale = op.IsNullParameter(3) ? 1 : op.GetReal(3) ?? double.NaN;
        return double.IsFinite(scale) && scale > 0 ? scale : null;
    }

    private static List<IfcVector3> TaperedProfileRing(IfcProfileDef profile, IfcTransform rotation)
    {
        var boundary = profile.GetBoundaryPoints(TaperedProfileSegments).Select(rotation.Apply).ToArray();
        var ring = new List<IfcVector3>(boundary.Length);
        foreach (var point in IfcExtrudedAreaSolid.GetCounterClockwiseBoundary(boundary))
        {
            if (ring.Count == 0 || ring[^1] != point) ring.Add(point);
        }
        return ring;
    }

    private static List<int> TriangulateTaperedCap(List<IfcVector3> ring) =>
        IfcExtrudedAreaSolid.TriangulatePolygon(ring.Select(p => new IfcExtrudedAreaSolid.Vector2D(p.X, p.Y)).ToArray());

    /// <summary>
    /// Records why a geometry item was not imported, in <see cref="GeometryImportWarnings"/> and for the
    /// skipped-item diagnostic of the elements that use it, and returns the "not imported" result.
    /// </summary>
    private static IfcMesh? RejectGeometryItem(GeometryReadContext ctx, StepEntity item, string reason)
    {
        ctx.SkipReasons[item.Id] = reason;
        ctx.GeometryWarnings.Add(string.Create(CultureInfo.InvariantCulture, $"{item.Type} #{item.Id}: not imported, {reason}."));
        return null;
    }
}
