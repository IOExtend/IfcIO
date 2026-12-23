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
    private static IfcMesh? ParseTaperedExtrusion(GeometryReadContext ctx, StepEntity item, string meshName,
        GeometryPlacementPath? enclosing)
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
                return ParseScaledVoidedTaper(ctx, item, meshName, startProfile, scale, depth, extrusion, enclosing);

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
            if (startProfile is IfcCShapeProfileDef { InternalFilletRadius: > 0 } ||
                endProfile is IfcCShapeProfileDef { InternalFilletRadius: > 0 })
                return RejectGeometryItem(ctx, item, "independent filleted C-section end profiles are not interpolated");
            bool startTeeFillet = startProfile is IfcTShapeProfileDef { EffectiveFilletRadius: > 0 };
            bool endTeeFillet = endProfile is IfcTShapeProfileDef { EffectiveFilletRadius: > 0 };
            if ((startTeeFillet || endTeeFillet) && (!startTeeFillet || !endTeeFillet ||
                ((IfcTShapeProfileDef)startProfile).FilletTangentMask != ((IfcTShapeProfileDef)endProfile).FilletTangentMask))
                return RejectGeometryItem(ctx, item, "the T-section fillet outlines do not correspond");
            bool startZedFillet = startProfile is IfcZShapeProfileDef { EffectiveFilletRadius: > 0 };
            bool endZedFillet = endProfile is IfcZShapeProfileDef { EffectiveFilletRadius: > 0 };
            if ((startZedFillet || endZedFillet) && (!startZedFillet || !endZedFillet ||
                ((IfcZShapeProfileDef)startProfile).FilletTangentMask != ((IfcZShapeProfileDef)endProfile).FilletTangentMask))
                return RejectGeometryItem(ctx, item, "the Z-section fillet outlines do not correspond");
            bool startAsymmetricFillet = startProfile is IfcAsymmetricIShapeProfileDef { HasFillets: true };
            bool endAsymmetricFillet = endProfile is IfcAsymmetricIShapeProfileDef { HasFillets: true };
            if ((startAsymmetricFillet || endAsymmetricFillet) && (!startAsymmetricFillet || !endAsymmetricFillet ||
                ((IfcAsymmetricIShapeProfileDef)startProfile).FilletTangentMask !=
                ((IfcAsymmetricIShapeProfileDef)endProfile).FilletTangentMask))
                return RejectGeometryItem(ctx, item, "the asymmetric I-section fillet outlines do not correspond");
            // Before bend support, explicit zero was imported as a sharp C-section.
            // Keep that independent-taper approximation even though its true outer bend
            // now has a radius equal to the wall thickness.
            bool startZeroC = startProfile is IfcCShapeProfileDef { InternalFilletRadius: 0 };
            bool endZeroC = endProfile is IfcCShapeProfileDef { InternalFilletRadius: 0 };
            start = TaperedProfileRing(startProfile, startRotation, sharpFillets: startZeroC);
            end = TaperedProfileRing(endProfile, endRotation, sharpFillets: endZeroC);
            bool warned = false;

            // A filleted section may match the other end only without the added outline points.
            bool differentAngleTangents = startProfile is IfcLShapeProfileDef startAngle &&
                endProfile is IfcLShapeProfileDef endAngle && startAngle.FilletTangentLimits != endAngle.FilletTangentLimits;
            bool startChannelFillet = startProfile is IfcUShapeProfileDef { EffectiveFilletRadius: > 0 };
            bool endChannelFillet = endProfile is IfcUShapeProfileDef { EffectiveFilletRadius: > 0 };
            bool differentChannelTangents = (startChannelFillet || endChannelFillet) &&
                (!startChannelFillet || !endChannelFillet ||
                 ((IfcUShapeProfileDef)startProfile).FilletTangentMask != ((IfcUShapeProfileDef)endProfile).FilletTangentMask);
            if ((start.Count != end.Count || differentAngleTangents || differentChannelTangents) &&
                (HasFillet(startProfile) || HasFillet(endProfile)))
            {
                var sharpStart = TaperedProfileRing(startProfile, startRotation, sharpFillets: true);
                var sharpEnd = TaperedProfileRing(endProfile, endRotation, sharpFillets: true);
                if (sharpStart.Count == sharpEnd.Count)
                {
                    (start, end) = (sharpStart, sharpEnd);
                    warned = true;
                    ctx.GeometryWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                        $"{item.Type} #{item.Id}: partially supported, section fillets are meshed as sharp corners because the start and end outlines do not match."));
                }
                else if (differentChannelTangents && start.Count == end.Count)
                    return RejectGeometryItem(ctx, item, "the U-section fillet outlines do not correspond");
            }
            if (!warned && (startZeroC || endZeroC) && start.Count == end.Count)
                ctx.GeometryWarnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{item.Type} #{item.Id}: partially supported, zero-radius C-section outer bends are meshed as sharp corners in independent tapers."));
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
        IfcProfileDef profile, double scale, double depth, IfcVector3 extrusion, GeometryPlacementPath? enclosing)
    {
        enclosing?.MarkInstanceDependent();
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
        ctx.CheckVertexBudget(2L * cap.Vertices.Count);
        var local = IfcExtrudedAreaSolid.ExtrudeCap(cap, IfcTransform.Identity, depth, meshName, scale, item.Id);
        var placement = TaperedPlacement(ctx, item, extrusion);
        var placed = placement.ApplyTo(local);

        // Validate the actual placed triangles, not their ideal area or just edge incidence.
        // ExtrudeCap emits bottom/top cap triangles in pairs, followed by the side walls.
        var x = placement.X;
        var y = placement.Y;
        bool mirrored = placement.Determinant < 0;
        bool enclosingFlips = false;
        IReadOnlyList<IfcVector3> vertices = placed.Vertices;
        IfcVector3[]? transformed = null;
        for (var path = enclosing; path is not null; path = path.Enclosing)
        {
            ApplyForValidation(path.Origin);
            ApplyForValidation(path.Target);
        }
        var endNormal = IfcVector3.Cross(x, y);
        if (mirrored != enclosingFlips) endNormal = -endNormal;
        // Shrinking caps can still have nonzero wall triangles if rounding puts both caps in one plane.
        int n = cap.Vertices.Count;
        for (int i = 0; i < n; i++)
            if (!FacesExpectedDirection(vertices[i + n] - vertices[i], endNormal))
                return RejectPlacedTaper("the placed sweep depth has collapsed or inverted");
        int wallStart = 2 * cap.Indices.Count;
        for (int i = 0; i < wallStart; i += 6)
        {
            if (!FacesExpectedDirection(TriangleNormal(i), -endNormal) ||
                !FacesExpectedDirection(TriangleNormal(i + 3), endNormal))
                return RejectPlacedTaper("a placed cap has collapsed or inverted triangles");
        }
        for (int i = wallStart; i < placed.Indices.Count; i += 3)
        {
            var normal = TriangleNormal(i);
            if (normal == IfcVector3.Zero ||
                !double.IsFinite(normal.X) || !double.IsFinite(normal.Y) || !double.IsFinite(normal.Z))
                return RejectPlacedTaper("a placed side wall has collapsed or non-finite triangles");
        }
        return placed;

        IfcMesh? RejectPlacedTaper(string reason)
        {
            enclosing?.RejectPlacedOperand(item.Id, "tapered");
            return RejectGeometryItem(ctx, item, reason);
        }

        IfcVector3 TriangleNormal(int i)
        {
            var a = vertices[placed.Indices[i]];
            var b = vertices[placed.Indices[i + 1]];
            var c = vertices[placed.Indices[i + 2]];
            var normal = IfcVector3.Cross(b - a, c - a);
            return enclosingFlips ? -normal : normal;
        }

        void ApplyForValidation(IfcTransform transform)
        {
            if (transform.IsExactIdentity) return;
            if (transform.Determinant < 0) enclosingFlips = !enclosingFlips;
            x = transform.ApplyVector(x);
            y = transform.ApplyVector(y);
            transformed ??= new IfcVector3[vertices.Count];
            for (int j = 0; j < transformed.Length; j++)
                transformed[j] = transform.Apply(vertices[j]);
            vertices = transformed;
        }

        static bool FacesExpectedDirection(IfcVector3 normal, IfcVector3 expected)
        {
            double area = IfcVector3.Dot(normal, expected);
            return double.IsFinite(area) && area > 0;
        }
    }

    private static IfcMesh PlaceTaperedMesh(GeometryReadContext ctx, StepEntity item, IfcMesh local, IfcVector3 extrusion) =>
        TaperedPlacement(ctx, item, extrusion).ApplyTo(local);

    private static IfcTransform TaperedPlacement(GeometryReadContext ctx, StepEntity item, IfcVector3 extrusion)
    {
        var shear = new IfcTransform(IfcVector3.UnitX, IfcVector3.UnitY, extrusion, IfcVector3.Zero);
        return ParseAxis2Placement(ctx.Step, item.GetRef(1)).Multiply(shear);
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

    private static bool HasFillet(IfcProfileDef profile) =>
        profile is IfcIShapeProfileDef { EffectiveFilletRadius: > 0 } or IfcLShapeProfileDef { EffectiveFilletRadius: > 0 }
            or IfcUShapeProfileDef { EffectiveFilletRadius: > 0 };

    private static List<IfcVector3> TaperedProfileRing(IfcProfileDef profile, IfcTransform rotation, bool sharpFillets = false)
    {
        var points = sharpFillets ? profile switch
        {
            IfcIShapeProfileDef ishape => ishape.GetSharpBoundaryPoints(),
            IfcLShapeProfileDef lshape => lshape.GetSharpBoundaryPoints(),
            IfcUShapeProfileDef ushape => ushape.GetSharpBoundaryPoints(),
            IfcCShapeProfileDef channel => channel.GetSharpBoundaryPoints(),
            _ => profile.GetBoundaryPoints(TaperedProfileSegments),
        } : profile.GetBoundaryPoints(TaperedProfileSegments);
        var boundary = points.Select(rotation.Apply).ToArray();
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
