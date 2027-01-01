using System.Globalization;

namespace IfcIO.Geometry;

/// <summary>
/// Abstract base class for 2D profile definitions used in swept solids and extrusions.
/// </summary>
public abstract class IfcProfileDef
{
    public string? ProfileName { get; set; }
    public string ProfileType { get; set; } = "AREA";
    /// <summary>What this profile was read or scaled from. Copies of one source are written as one definition while they are equal.</summary>
    internal object? Source { get; set; }
    // Identity, not equality of dimensions, establishes an original material/sweep link.
    internal (object Scope, int Id)? SourceProfile { get; set; }
    internal virtual bool HasVoids => false;

    /// <summary>
    /// The placement of section-local coordinates in the swept solid's profile plane.
    /// Profiles that already place their boundary points return the identity.
    /// </summary>
    internal virtual IfcTransform GetPlacementTransform() => IfcTransform.Identity;

    /// <summary>
    /// Boundary points before the profile placement is applied, for meshing that composes transforms first.
    /// </summary>
    internal virtual IReadOnlyList<IfcVector3> GetLocalBoundaryPoints(int segments = 16) => GetBoundaryPoints(segments);

    /// <summary>
    /// Computes the 2D boundary points of the profile in its local coordinate system.
    /// </summary>
    public abstract IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16);
}

/// <summary>
/// A parameterized rectangular 2D profile centered at an optional 2D position offset.
/// </summary>
public sealed class IfcRectangleProfileDef : IfcProfileDef
{
    public double XDim { get; set; }
    public double YDim { get; set; }
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;

    public IfcRectangleProfileDef() { }

    public IfcRectangleProfileDef(double xDim, double yDim, IfcVector3? position = null, string? name = null)
    {
        XDim = xDim;
        YDim = yDim;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
    }

    // Retain a reference direction that would otherwise be treated as a translation-only placement.
    internal IfcVector3? ProfileXAxis { get; set; }

    internal override IfcTransform GetPlacementTransform()
    {
        if (ProfileXAxis is not { } x)
            return IfcTransform.Translation(new IfcVector3(Position.X, Position.Y, 0));
        var y = IfcVector3.Cross(IfcVector3.UnitZ, x).Normalized();
        return new IfcTransform(x, y, IfcVector3.UnitZ, new IfcVector3(Position.X, Position.Y, 0));
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        var points = LocalBoundaryPoints();
        var frame = GetPlacementTransform();
        for (int i = 0; i < points.Length; i++) points[i] = frame.Apply(points[i]);
        return points;
    }

    internal override IReadOnlyList<IfcVector3> GetLocalBoundaryPoints(int segments = 16) => LocalBoundaryPoints();

    private IfcVector3[] LocalBoundaryPoints()
    {
        double hx = XDim * 0.5;
        double hy = YDim * 0.5;

        return
        [
            new(-hx, -hy, 0),
            new(hx, -hy, 0),
            new(hx, hy, 0),
            new(-hx, hy, 0),
        ];
    }
}

/// <summary>An IFC rounded rectangle with four equal-radius corners and a local 2D placement.</summary>
public sealed class IfcRoundedRectangleProfileDef : IfcProfileDef
{
    public double XDim { get; set; }
    public double YDim { get; set; }
    public double RoundingRadius { get; set; }
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;
    /// <summary>Rotation of the local X axis around the profile centre, in radians.</summary>
    public double RotationRadians { get; set; }

    internal bool HasValidDimensions =>
        double.IsFinite(XDim) && double.IsFinite(YDim) &&
        RoundingRadius > 0 && RoundingRadius <= Math.Min(XDim, YDim) * 0.5;

    internal bool HasValidPlacement =>
        double.IsFinite(Position.X) && double.IsFinite(Position.Y) && double.IsFinite(RotationRadians);

    public IfcRoundedRectangleProfileDef() { }

    public IfcRoundedRectangleProfileDef(double xDim, double yDim, double roundingRadius,
        IfcVector3? position = null, string? name = null, double rotationRadians = 0)
    {
        XDim = xDim;
        YDim = yDim;
        RoundingRadius = roundingRadius;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
        RotationRadians = rotationRadians;
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        if (!HasValidDimensions || !HasValidPlacement) return [];

        double radius = RoundingRadius;
        double sideTolerance = 1e-9 * Math.Max(XDim, YDim);
        double x = XDim * 0.5 - radius, y = YDim * 0.5 - radius;
        if (Math.Abs(x) <= sideTolerance) x = 0;
        if (Math.Abs(y) <= sideTolerance) y = 0;
        (double X, double Y)[] centres = [(x, y), (-x, y), (-x, -y), (x, -y)];
        int perCorner = (Math.Clamp(segments, 8, 1024) + 3) / 4;
        var points = new List<IfcVector3>(4 * (perCorner + 1));
        var (sin, cos) = Math.SinCos(RotationRadians);
        for (int corner = 0; corner < 4; corner++)
        {
            for (int k = 0; k <= perCorner; k++)
            {
                int step = (corner * perCorner + k) % (4 * perCorner);
                var (arcSin, arcCos) = double.SinCosPi((double)step / (2 * perCorner));
                double px = centres[corner].X + radius * arcCos;
                double py = centres[corner].Y + radius * arcSin;
                var point = new IfcVector3(Position.X + px * cos - py * sin, Position.Y + px * sin + py * cos, 0);
                // At the maximum radius a straight side can shrink to zero.
                if (points.Count == 0 || (point != points[^1] && point != points[0]))
                    points.Add(point);
            }
        }
        return points;
    }
}

/// <summary>
/// A parameterized circular 2D profile defined by radius and an optional center offset.
/// </summary>
public sealed class IfcCircleProfileDef : IfcProfileDef
{
    public double Radius { get; set; }
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;

    public IfcCircleProfileDef() { }

    public IfcCircleProfileDef(double radius, IfcVector3? position = null, string? name = null)
    {
        Radius = radius;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        int count = Math.Max(3, segments);
        var points = new List<IfcVector3>(count);
        double step = 2.0 * Math.PI / count;

        for (int i = 0; i < count; i++)
        {
            double angle = i * step;
            points.Add(new IfcVector3(
                Position.X + Radius * Math.Cos(angle),
                Position.Y + Radius * Math.Sin(angle),
                0));
        }

        return points;
    }
}

/// <summary>A circular tube profile defined by an outer radius, wall thickness and local 2D placement.</summary>
public sealed class IfcCircleHollowProfileDef : IfcProfileDef
{
    public double Radius { get; set; }
    public double WallThickness { get; set; }
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;
    /// <summary>Rotation of the local X axis around the profile centre, in radians.</summary>
    public double RotationRadians { get; set; }

    internal bool IsValid => double.IsFinite(Radius) && WallThickness > 0 && WallThickness < Radius &&
        Radius - WallThickness < Radius && double.IsFinite(Position.X) && double.IsFinite(Position.Y) &&
        double.IsFinite(RotationRadians);

    internal override bool HasVoids => true;

    internal double Area => Math.PI * WallThickness * (Radius + (Radius - WallThickness));
    internal double Perimeter => Math.Tau * (Radius + (Radius - WallThickness));

    public IfcCircleHollowProfileDef() { }

    public IfcCircleHollowProfileDef(double radius, double wallThickness, IfcVector3? position = null,
        string? name = null, double rotationRadians = 0)
    {
        Radius = radius;
        WallThickness = wallThickness;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
        RotationRadians = rotationRadians;
    }

    /// <summary>Returns the exterior loop. The inner loop is used separately when extruding the ring.</summary>
    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16) =>
        IsValid ? SampleLoop(Radius, Math.Clamp(segments, 3, 1024)) : [];

    private IfcVector3[] SampleLoop(double radius, int segments)
    {
        var points = new IfcVector3[segments];
        var (sin, cos) = Math.SinCos(RotationRadians);
        for (int i = 0; i < segments; i++)
        {
            var (y, x) = double.SinCosPi(2.0 * i / segments);
            points[i] = new(Position.X + radius * (x * cos - y * sin),
                Position.Y + radius * (x * sin + y * cos), 0);
        }
        return points;
    }

    internal IfcArbitraryProfileDefWithVoids.Cap CreateCap(int segments)
    {
        int n = Math.Clamp(segments, 64, 1024);
        var vertices = SampleLoop(Radius, n).Concat(SampleLoop(Radius - WallThickness, n)).ToList();
        var triangles = new List<int>(6 * n);
        var edges = new List<(int, int)>(2 * n);
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            triangles.AddRange([i, j, n + j, i, n + j, n + i]);
            edges.Add((i, j));
            edges.Add((n + j, n + i));
        }
        return new(vertices, triangles, edges, Area, Perimeter);
    }
}

/// <summary>A parameterized elliptical 2D profile with its semi-axes and local placement.</summary>
public sealed class IfcEllipseProfileDef : IfcProfileDef
{
    public double SemiAxis1 { get; set; }
    public double SemiAxis2 { get; set; }
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;
    /// <summary>Rotation of the first semi-axis about the profile centre, in radians.</summary>
    public double RotationRadians { get; set; }

    internal bool HasValidSemiAxes =>
        SemiAxis1 > 0 && double.IsFinite(SemiAxis1) && SemiAxis2 > 0 && double.IsFinite(SemiAxis2);

    internal bool HasValidPlacement =>
        double.IsFinite(Position.X) && double.IsFinite(Position.Y) && double.IsFinite(RotationRadians);

    public IfcEllipseProfileDef() { }

    public IfcEllipseProfileDef(double semiAxis1, double semiAxis2, IfcVector3? position = null,
        string? name = null, double rotationRadians = 0)
    {
        SemiAxis1 = semiAxis1;
        SemiAxis2 = semiAxis2;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
        RotationRadians = rotationRadians;
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        int count = Math.Max(3, segments);
        var points = new List<IfcVector3>(count);
        double cos = Math.Cos(RotationRadians), sin = Math.Sin(RotationRadians);
        for (int i = 0; i < count; i++)
        {
            double angle = 2.0 * Math.PI * i / count;
            double x = SemiAxis1 * Math.Cos(angle), y = SemiAxis2 * Math.Sin(angle);
            points.Add(new IfcVector3(Position.X + x * cos - y * sin, Position.Y + x * sin + y * cos, 0));
        }
        return points;
    }
}

/// <summary>A parameterized trapezium with parallel bottom and top edges and an optional local placement.</summary>
public sealed class IfcTrapeziumProfileDef : IfcProfileDef
{
    public double BottomXDim { get; set; }
    public double TopXDim { get; set; }
    public double YDim { get; set; }
    /// <summary>Horizontal offset from the bottom edge's left end to the top edge's left end.</summary>
    public double TopXOffset { get; set; }
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;
    /// <summary>Profile coordinate system rotation in radians.</summary>
    public double RotationRadians { get; set; }

    internal bool HasValidDimensions => BottomXDim > 0 && double.IsFinite(BottomXDim)
        && TopXDim > 0 && double.IsFinite(TopXDim) && YDim > 0 && double.IsFinite(YDim);

    internal bool HasValidPlacement => double.IsFinite(Position.X) && double.IsFinite(Position.Y)
        && double.IsFinite(TopXOffset) && double.IsFinite(RotationRadians);

    public IfcTrapeziumProfileDef() { }

    public IfcTrapeziumProfileDef(double bottomXDim, double topXDim, double yDim, double topXOffset,
        IfcVector3? position = null, string? name = null, double rotationRadians = 0)
    {
        BottomXDim = bottomXDim;
        TopXDim = topXDim;
        YDim = yDim;
        TopXOffset = topXOffset;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
        RotationRadians = rotationRadians;
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        // The placement is at the centre of the whole profile's bounding box.
        double minX = Math.Min(0, TopXOffset);
        double maxX = Math.Max(BottomXDim, TopXOffset + TopXDim);
        double left = -(minX / 2 + maxX / 2), halfY = YDim / 2;
        double topLeft = left + TopXOffset;
        double cos = Math.Cos(RotationRadians), sin = Math.Sin(RotationRadians);
        return
        [
            Place(left, -halfY),
            Place(left + BottomXDim, -halfY),
            Place(topLeft + TopXDim, halfY),
            Place(topLeft, halfY),
        ];

        IfcVector3 Place(double x, double y) => new(Position.X + x * cos - y * sin,
            Position.Y + x * sin + y * cos, 0);
    }
}

/// <summary>
/// An arbitrary closed 2D profile defined by an ordered list of boundary vertices.
/// </summary>
public sealed class IfcArbitraryClosedProfileDef : IfcProfileDef
{
    public List<IfcVector3> CurvePoints { get; } = [];

    public IfcArbitraryClosedProfileDef() { }

    public IfcArbitraryClosedProfileDef(IEnumerable<IfcVector3> points, string? name = null)
    {
        CurvePoints.AddRange(points);
        ProfileName = name;
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16) => CurvePoints;
}

/// <summary>
/// A 3D solid geometry created by sweeping a 2D profile along an extrusion direction for a given depth.
/// Conforms to buildingSMART IFC standard IFCEXTRUDEDAREASOLID.
/// </summary>
public sealed class IfcExtrudedAreaSolid
{
    public IfcProfileDef Profile { get; set; }
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;
    public IfcVector3 Direction { get; set; } = IfcVector3.UnitZ;
    public double Depth { get; set; }

    public IfcExtrudedAreaSolid(IfcProfileDef profile, double depth, IfcVector3? position = null, IfcVector3? direction = null)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        Depth = depth;
        Position = position ?? IfcVector3.Zero;
        Direction = direction ?? IfcVector3.UnitZ;
    }

    // A moved copy: merged models share the solids of their sources.
    internal IfcExtrudedAreaSolid Translated(IfcVector3 offset) => new(Profile, Depth, Position + offset, Direction);

    // The authoring API defines the profile in a plane perpendicular to Direction.
    internal IfcTransform GetProfileFrame()
    {
        var z = Direction.Normalized();
        if (z.Length < 1e-6) z = IfcVector3.UnitZ;

        var x = Math.Abs(z.Z) > 0.999
            ? IfcVector3.Cross(IfcVector3.Cross(z, IfcVector3.UnitX).Normalized(), z).Normalized()
            : IfcVector3.Cross(IfcVector3.UnitZ, z).Normalized();
        return new IfcTransform(x, IfcVector3.Cross(z, x).Normalized(), z, Position);
    }

    /// <summary>
    /// Converts the extruded swept solid into a triangulated 3D polygon mesh.
    /// </summary>
    public IfcMesh ToMesh(int segments = 16, string meshName = "ExtrudedSolid") =>
        ToMesh(segments, meshName, IfcTransform.Identity);

    internal IfcMesh ToMesh(int segments, string meshName, IfcTransform transform, Action? reportPrecisionLoss = null,
        IfcVector3 originError = default)
    {
        var profileFrame = GetProfileFrame();
        var sweepFrame = transform.Multiply(profileFrame);
        var profilePlacement = Profile.GetPlacementTransform();
        var frame = sweepFrame.Multiply(profilePlacement);
        // The residual is a world-space translation, so it is added to each corner before the final sum.
        var mesh = ExtrudeWithFrame(segments, meshName, frame, originError, reportPrecisionLoss);
        if (reportPrecisionLoss is not null)
        {
            // A whole profile can move by rounding the frame origins even when every
            // edge is unchanged. Test both sums in the frame construction.
            var error = TranslationRoundoff(transform.ApplyVector(profileFrame.Origin), transform.Origin, sweepFrame.Origin)
                + TranslationRoundoff(sweepFrame.ApplyVector(profilePlacement.Origin), sweepFrame.Origin, frame.Origin);
            if (!PreservesTranslationOffset(mesh, error)) reportPrecisionLoss();
        }
        return frame.Determinant < 0 ? FlipWinding(mesh) : mesh;
    }

    private static IfcMesh FlipWinding(IfcMesh mesh)
    {
        var flipped = mesh.Indices.ToArray();
        for (int i = 0; i + 2 < flipped.Length; i += 3)
            (flipped[i + 1], flipped[i + 2]) = (flipped[i + 2], flipped[i + 1]);
        return IfcMesh.Create(mesh.Id, mesh.Name, mesh.Vertices, flipped);
    }

    private IfcMesh ExtrudeWithFrame(int segments, string meshName, IfcTransform frame, IfcVector3 originError,
        Action? reportPrecisionLoss)
    {
        if (Profile is IfcCircleHollowProfileDef tube)
            return tube.IsValid
                ? ExtrudeCap(tube.CreateCap(segments), frame, Depth, meshName, reportPrecisionLoss: reportPrecisionLoss,
                    originError: originError)
                : IfcMesh.Create(0, meshName, [], []);
        if (Profile is IfcArbitraryProfileDefWithVoids voided)
            return ExtrudeVoidedProfile(voided, frame, meshName, reportPrecisionLoss, originError);
        if (Profile is IfcRectangleHollowProfileDef hollow)
            return hollow.TriangulateCap(Math.Max(segments, 128)) is { } cap
                ? ExtrudeCap(cap, frame, Depth, meshName, reportPrecisionLoss: reportPrecisionLoss,
                    originError: originError)
                : IfcMesh.Create(0, meshName, [], []);

        var boundary2D = GetCounterClockwiseBoundary(Profile.GetLocalBoundaryPoints(segments));
        int n = boundary2D.Count;
        if (n < 3)
        {
            return IfcMesh.Create(0, meshName, Array.Empty<IfcVector3>(), Array.Empty<int>());
        }

        var vertices = new List<IfcVector3>(n * 2);
        var indices = new List<int>(n * 6 + (n - 2) * 6);

        // Rebase an offset boundary before rotating it if its offset cancels the placement.
        // Otherwise keep the original section coordinates and add the placement last, so a
        // large (non-cancelling) translation does not round the sweep twice.
        var anchor = IfcVector3.Zero;
        var origin = frame.Origin;
        var anchorRoundoff = IfcVector3.Zero;
        if (origin != IfcVector3.Zero)
        {
            double minX = boundary2D[0].X, maxX = minX, minY = boundary2D[0].Y, maxY = minY;
            foreach (var p in boundary2D)
            {
                minX = Math.Min(minX, p.X);
                maxX = Math.Max(maxX, p.X);
                minY = Math.Min(minY, p.Y);
                maxY = Math.Max(maxY, p.Y);
            }
            var centre = new IfcVector3(minX / 2 + maxX / 2, minY / 2 + maxY / 2, 0);
            var shift = centre.X * frame.X + centre.Y * frame.Y;
            var combined = shift + origin;
            if (Cancels(shift.X, origin.X, combined.X) || Cancels(shift.Y, origin.Y, combined.Y)
                || Cancels(shift.Z, origin.Z, combined.Z))
            {
                anchor = centre;
                anchorRoundoff = TranslationRoundoff(shift, origin, combined);
                origin = combined;
            }
        }

        static bool Cancels(double a, double b, double sum) => Math.Abs(sum) < Math.Min(Math.Abs(a), Math.Abs(b));

        // The origin and its residual may each be large while their sum is small, so they are
        // renormalised first. The low part then joins each small corner offset before the high part is added.
        var (originHigh, originLow) = ErrorFreeSum(origin, originError);

        var localPoints = new IfcVector3[n];
        for (int i = 0; i < n; i++)
        {
            var p2 = boundary2D[i] - anchor;
            localPoints[i] = (p2.X * frame.X) + (p2.Y * frame.Y);
            vertices.Add(localPoints[i] + originLow + originHigh);
        }

        var extrudeOffset = frame.Z * Depth;
        for (int i = 0; i < n; i++)
        {
            vertices.Add(localPoints[i] + extrudeOffset + originLow + originHigh);
        }

        // Side walls (connecting bottom loop [0..n-1] to top loop [n..2n-1])
        for (int i = 0; i < n; i++)
        {
            int next = (i + 1) % n;
            int b0 = i;
            int b1 = next;
            int t0 = i + n;
            int t1 = next + n;

            // Quad formed by b0, b1, t1, t0
            indices.Add(b0);
            indices.Add(b1);
            indices.Add(t1);

            indices.Add(b0);
            indices.Add(t1);
            indices.Add(t0);
        }

        // Bottom cap (reversed winding for outward facing normal)
        var bottom2D = boundary2D.Select(p => new Vector2D(p.X, p.Y)).ToList();
        var bottomTris = TriangulatePolygon(bottom2D);
        if (bottomTris.Count == 0) return IfcMesh.Create(0, meshName, [], []);
        for (int i = 0; i < bottomTris.Count; i += 3)
        {
            // Reverse order for bottom facing outward
            indices.Add(bottomTris[i]);
            indices.Add(bottomTris[i + 2]);
            indices.Add(bottomTris[i + 1]);
        }

        // Top cap (normal facing outward)
        for (int i = 0; i < bottomTris.Count; i += 3)
        {
            indices.Add(bottomTris[i] + n);
            indices.Add(bottomTris[i + 1] + n);
            indices.Add(bottomTris[i + 2] + n);
        }

        var mesh = IfcMesh.Create(0, meshName, vertices, indices);
        if (reportPrecisionLoss is not null &&
            (!TranslationPreservesEdges(vertices, indices, i => i < n ? localPoints[i] + originLow : localPoints[i - n] + extrudeOffset + originLow, origin: originHigh)
             || !PreservesTranslationOffset(mesh, anchorRoundoff)))
            reportPrecisionLoss();
        return mesh;
    }

    private IfcMesh ExtrudeVoidedProfile(IfcArbitraryProfileDefWithVoids profile, IfcTransform frame, string meshName,
        Action? reportPrecisionLoss, IfcVector3 originError = default)
    {
        if (profile.TriangulatedCap is not { } cap)
            return IfcMesh.Create(0, meshName, [], []);

        return ExtrudeCap(cap, frame, Depth, meshName, reportPrecisionLoss: reportPrecisionLoss, originError: originError);
    }

    /// <param name="originError">World-space residual of <paramref name="frame"/>'s origin, added to each corner before the origin.</param>
    internal static IfcMesh ExtrudeCap(IfcArbitraryProfileDefWithVoids.Cap cap, IfcTransform frame, double depth,
        string meshName, double endScale = 1, int meshId = 0, Action? reportPrecisionLoss = null,
        IfcVector3 originError = default)
    {
        int n = cap.Vertices.Count;
        var vertices = new List<IfcVector3>(2 * n);
        var localPoints = new IfcVector3[n];
        var (originHigh, originLow) = ErrorFreeSum(frame.Origin, originError);
        for (int i = 0; i < n; i++)
        {
            var p = cap.Vertices[i];
            localPoints[i] = (p.X * frame.X) + (p.Y * frame.Y);
            vertices.Add(localPoints[i] + originLow + originHigh);
        }

        var offset = frame.Z * depth;
        if (endScale == 1)
        {
            for (int i = 0; i < n; i++) vertices.Add(localPoints[i] + offset + originLow + originHigh);
        }
        else
        {
            foreach (var p in cap.Vertices)
                vertices.Add((p.X * endScale) * frame.X + (p.Y * endScale) * frame.Y + offset + originLow + originHigh);
        }

        var faces = new List<int>(2 * cap.Indices.Count + 6 * cap.BoundaryEdges.Count);
        for (int i = 0; i < cap.Indices.Count; i += 3)
        {
            int a = cap.Indices[i], b = cap.Indices[i + 1], c = cap.Indices[i + 2];
            faces.AddRange([a, c, b, a + n, b + n, c + n]);
        }
        foreach (var (from, to) in cap.BoundaryEdges)
            faces.AddRange([from, to, to + n, from, to + n, from + n]);

        if (reportPrecisionLoss is not null && !TranslationPreservesEdges(vertices, faces,
                i => i < n ? localPoints[i] + originLow : localPoints[i - n] * endScale + offset + originLow, origin: originHigh))
            reportPrecisionLoss();
        return IfcMesh.Create(meshId, meshName, vertices, faces);
    }

    // A common Boolean datum is only a translation: it must not substantially change
    // local edge vectors, even if every triangle still has nonzero area. Compare at
    // each edge's own scale rather than using the extent of a distant operand.
    internal static bool TranslationPreservesEdges(IReadOnlyList<IfcVector3> placed, IReadOnlyList<int> indices,
        Func<int, IfcVector3> before, IfcTransform? linear = null, IfcVector3? origin = null)
    {
        for (int i = 0; i < indices.Count; i += 3)
        {
            if (!Preserved(indices[i], indices[i + 1]) || !Preserved(indices[i + 1], indices[i + 2])
                || !Preserved(indices[i + 2], indices[i])) return false;
        }
        return true;

        bool Preserved(int a, int b)
        {
            var edge = before(b) - before(a);
            var expected = linear is { } transform ? transform.ApplyVector(edge) : edge;
            var error = placed[b] - placed[a] - expected;
            double scale = Math.Max(Math.Abs(expected.X), Math.Max(Math.Abs(expected.Y), Math.Abs(expected.Z)));
            // Permit ordinary floating-point rounding, not a material change to an edge.
            double tolerance = scale * 1e-6;
            // If both vertices round by the same amount the edge check alone misses
            // a translation of the entire operand relative to its neighbours.
            return IsWithin(error, tolerance) && (origin is not { } shift ||
                (IsWithin(TranslationRoundoff(before(a), shift, placed[a]), tolerance) &&
                 IsWithin(TranslationRoundoff(before(b), shift, placed[b]), tolerance)));
        }
    }

    internal static IfcVector3 TranslationRoundoff(IfcVector3 a, IfcVector3 b, IfcVector3 sum) =>
        new(Residual(a.X, b.X, sum.X), Residual(a.Y, b.Y, sum.Y), Residual(a.Z, b.Z, sum.Z));

    private static double Residual(double a, double b, double sum) =>
        Math.Abs(a) >= Math.Abs(b) ? (a - sum) + b : (b - sum) + a;

    // Per component, a + b equals the returned Sum + Residual exactly (Knuth's TwoSum).
    internal static (IfcVector3 Sum, IfcVector3 Residual) ErrorFreeSum(IfcVector3 a, IfcVector3 b)
    {
        var (sx, ex) = TwoSum(a.X, b.X);
        var (sy, ey) = TwoSum(a.Y, b.Y);
        var (sz, ez) = TwoSum(a.Z, b.Z);
        return (new(sx, sy, sz), new(ex, ey, ez));
    }

    private static (double Sum, double Error) TwoSum(double a, double b)
    {
        double sum = a + b;
        double bVirtual = sum - a;
        double aVirtual = sum - bVirtual;
        return (sum, (a - aVirtual) + (b - bVirtual));
    }

    private static bool IsWithin(IfcVector3 error, double tolerance) =>
        Math.Abs(error.X) <= tolerance && Math.Abs(error.Y) <= tolerance && Math.Abs(error.Z) <= tolerance;

    internal static bool PreservesTranslationOffset(IfcMesh mesh, IfcVector3 error)
    {
        if (error == IfcVector3.Zero) return true;
        // Compare origin error against the same local edge tolerance as the mesh
        // check; overall model extent may be dominated by another operand.
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            if (!Preserved(mesh.Indices[i], mesh.Indices[i + 1]) ||
                !Preserved(mesh.Indices[i + 1], mesh.Indices[i + 2]) ||
                !Preserved(mesh.Indices[i + 2], mesh.Indices[i])) return false;
        }
        return true;

        bool Preserved(int a, int b)
        {
            var edge = mesh.Vertices[b] - mesh.Vertices[a];
            double scale = Math.Max(Math.Abs(edge.X), Math.Max(Math.Abs(edge.Y), Math.Abs(edge.Z)));
            return IsWithin(error, scale * 1e-6);
        }
    }

    internal readonly record struct Vector2D(double X, double Y);

    internal static IReadOnlyList<IfcVector3> GetCounterClockwiseBoundary(IReadOnlyList<IfcVector3> points)
    {
        int count = points.Count;
        while (count > 1 && points[0] == points[count - 1]) count--;
        if (count < 3) return points.Take(count).ToArray();

        double area = 0;
        var origin = points[0];
        for (int i = 1; i < count - 1; i++)
            area += IfcVector3.Cross(points[i] - origin, points[i + 1] - origin).Z;

        if (area < 0)
            return [points[0], ..points.Skip(1).Take(count - 1).Reverse()];
        return count == points.Count ? points : points.Take(count).ToArray();
    }

    internal static List<int> TriangulatePolygon(IReadOnlyList<Vector2D> poly)
    {
        int n = poly.Count;
        var result = new List<int>((n - 2) * 3);
        if (n < 3) return result;

        if (n == 3)
        {
            result.Add(0);
            result.Add(1);
            result.Add(2);
            return result;
        }

        if (n == 4)
        {
            // Opposite triangle windings mean the 0–2 diagonal crosses outside a concave quad.
            double first = Sign(poly[0], poly[1], poly[2]);
            double second = Sign(poly[0], poly[2], poly[3]);
            if ((first < 0 && second > 0) || (first > 0 && second < 0))
            {
                result.AddRange([0, 1, 3, 1, 2, 3]);
            }
            else
            {
                result.AddRange([0, 1, 2, 0, 2, 3]);
            }
            return result;
        }

        // Standard ear-clipping algorithm for simple polygons
        var indices = new List<int>(n);
        for (int i = 0; i < n; i++) indices.Add(i);

        // Ensure CCW orientation
        double signedArea = 0;
        for (int i = 1; i + 1 < n; i++)
            signedArea += Sign(poly[0], poly[i], poly[i + 1]);
        if (signedArea < 0)
        {
            indices.Reverse();
        }

        int count = indices.Count;
        int maxIter = count * 3;
        int iter = 0;
        int idx = 0;

        while (indices.Count > 2 && iter++ < maxIter)
        {
            int prev = (idx - 1 + indices.Count) % indices.Count;
            int curr = idx % indices.Count;
            int next = (idx + 1) % indices.Count;

            int iPrev = indices[prev];
            int iCurr = indices[curr];
            int iNext = indices[next];

            var a = poly[iPrev];
            var b = poly[iCurr];
            var c = poly[iNext];

            if (IsConvex(a, b, c) && !ContainsAnyPoint(poly, indices, prev, curr, next, a, b, c))
            {
                result.Add(iPrev);
                result.Add(iCurr);
                result.Add(iNext);
                indices.RemoveAt(curr);
                iter = 0;
            }
            else
            {
                idx++;
            }
        }

        if (indices.Count == 2) return result;

        // Retry the whole cap with scale-aware predicates when the absolute tolerance stalls.
        var vertices = poly.Select(p => new IfcVector3(p.X, p.Y, 0)).ToArray();
        var ring = Enumerable.Range(0, n).ToArray();
        if (signedArea < 0) Array.Reverse(ring);
        return IfcFaceTriangulator.Triangulate(vertices, [new(ring, true)], strictPolygon: true) ?? [];
    }

    private static bool IsConvex(Vector2D a, Vector2D b, Vector2D c)
    {
        return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) > 1e-9;
    }

    private static bool ContainsAnyPoint(
        IReadOnlyList<Vector2D> poly,
        List<int> indices,
        int prev, int curr, int next,
        Vector2D a, Vector2D b, Vector2D c)
    {
        for (int i = 0; i < indices.Count; i++)
        {
            if (i == prev || i == curr || i == next) continue;
            var pt = poly[indices[i]];
            if (PointInTriangle(pt, a, b, c)) return true;
        }
        return false;
    }

    private static bool PointInTriangle(Vector2D p, Vector2D a, Vector2D b, Vector2D c)
    {
        double d1 = Sign(p, a, b);
        double d2 = Sign(p, b, c);
        double d3 = Sign(p, c, a);

        bool hasNeg = (d1 < -1e-9) || (d2 < -1e-9) || (d3 < -1e-9);
        bool hasPos = (d1 > 1e-9) || (d2 > 1e-9) || (d3 > 1e-9);

        return !(hasNeg && hasPos);
    }

    private static double Sign(Vector2D p1, Vector2D p2, Vector2D p3)
    {
        return (p1.X - p3.X) * (p2.Y - p3.Y) - (p2.X - p3.X) * (p1.Y - p3.Y);
    }
}

/// <summary>
/// Defines the location and orientation of an axis in 3D space, conforming to buildingSMART IFCAXIS1PLACEMENT.
/// </summary>
public sealed class IfcAxis1Placement
{
    private IfcVector3 _axis = IfcVector3.UnitZ;

    public IfcVector3 Location { get; set; } = IfcVector3.Zero;
    public IfcVector3 Axis
    {
        get => _axis;
        set
        {
            _axis = value;
            DirectionRatios = value;
        }
    }

    internal IfcVector3 DirectionRatios { get; private set; } = IfcVector3.UnitZ;

    public IfcAxis1Placement() { }

    public IfcAxis1Placement(IfcVector3 location, IfcVector3 axis)
    {
        Location = location;
        Axis = axis;
    }

    internal IfcAxis1Placement(IfcVector3 location, IfcVector3 axis, IfcVector3 directionRatios)
        : this(location, axis)
    {
        DirectionRatios = directionRatios;
    }
}

/// <summary>
/// A 3D solid geometry created by revolving a 2D cross-section profile around an axis line by a given angle.
/// Conforms to buildingSMART IFC standard IFCREVOLVEDAREASOLID.
/// </summary>
public sealed class IfcRevolvedAreaSolid
{
    public IfcProfileDef Profile { get; set; }
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;
    public IfcAxis1Placement Axis { get; set; } = new();
    /// <summary>Sweep angle in radians, regardless of the model's IFC plane angle unit.</summary>
    public double Angle { get; set; } = 2.0 * Math.PI;

    internal const double MaxToleratedAngle = Math.Tau + 1e-4;

    // Do not erase gaps below a turn. Above it, keep the existing validation allowance
    // for rounded-up values without generating a second pass over the first sector.
    internal bool IsFullRevolution =>
        Angle >= Math.Tau - 8 * (Math.BitIncrement(Math.Tau) - Math.Tau) && Angle <= MaxToleratedAngle;

    public IfcRevolvedAreaSolid(IfcProfileDef profile, double angle = 2.0 * Math.PI, IfcVector3? position = null, IfcAxis1Placement? axis = null)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        Angle = angle;
        Position = position ?? IfcVector3.Zero;
        Axis = axis ?? new IfcAxis1Placement();
    }

    // A moved copy: merged models share the solids of their sources.
    internal IfcRevolvedAreaSolid Translated(IfcVector3 offset) => new(Profile, Angle, Position + offset,
        new IfcAxis1Placement(Axis.Location + offset, Axis.Axis, Axis.DirectionRatios));

    private IfcTransform ProfilePlacement => IfcTransform.Translation(Position).Multiply(Profile.GetPlacementTransform());

    private IfcVector3 StationaryTestDirection(IfcVector3 axisDir)
    {
        if (axisDir.Length < 1e-6) return IfcVector3.UnitZ;
        // Use the original ratios: normalization can move a stationary point off the axis.
        // Scaling by a power of two keeps the cross product in range.
        var ratios = Axis.DirectionRatios;
        double maxRatio = Math.Max(Math.Abs(ratios.X), Math.Max(Math.Abs(ratios.Y), Math.Abs(ratios.Z)));
        if (!(maxRatio > 0) || !double.IsFinite(maxRatio)) return ratios;
        int shift = -Math.ILogB(maxRatio);
        return new(Math.ScaleB(ratios.X, shift), Math.ScaleB(ratios.Y, shift), Math.ScaleB(ratios.Z, shift));
    }

    private static bool IsStationary(IfcVector3 ratios, IfcVector3 offset) =>
        IfcVector3.Cross(ratios, offset) == IfcVector3.Zero;

    internal bool PreservesRevolutionPlacement(IfcRevolvedAreaSolid converted, IfcRevolvedAreaSolid reopened, double factor,
        IfcVector3 offset = default)
    {
        // Use the profile resolution used when STEP sweeps are reopened. Winding and closure
        // duplicates do not affect the classification of individual vertices.
        var points = Profile.GetLocalBoundaryPoints(16);
        var scaledPoints = converted.Profile.GetLocalBoundaryPoints(16);
        var reopenedPoints = ReferenceEquals(reopened.Profile, converted.Profile) ? scaledPoints : reopened.Profile.GetLocalBoundaryPoints(16);
        if (points.Count < 3 || points.Count != scaledPoints.Count || points.Count != reopenedPoints.Count) return false;

        var placement = ProfilePlacement;
        var convertedPlacement = converted.ProfilePlacement;
        var reopenedPlacement = reopened.ProfilePlacement;
        var ratios = StationaryTestDirection(Axis.Axis.Normalized());
        var convertedRatios = converted.StationaryTestDirection(converted.Axis.Axis.Normalized());
        for (int i = 0; i < points.Count; i++)
        {
            var p = Place(placement, points[i]);
            var q = Place(convertedPlacement, scaledPoints[i]);
            var r = Place(reopenedPlacement, reopenedPoints[i]);
            var radial = IfcVector3.Cross(ratios, p - Axis.Location);
            var convertedRadial = IfcVector3.Cross(convertedRatios, q - converted.Axis.Location);
            var reopenedRadial = IfcVector3.Cross(convertedRatios, r - reopened.Axis.Location);
            // The radial vector checks both axis contact (zero must stay zero) and a moved
            // axis on an off-axis sweep. A large sweep origin must not set the tolerance.
            if (!Matches(radial * factor, convertedRadial) || !Matches(radial * factor, reopenedRadial)) return false;
            var next = Place(placement, points[(i + 1) % points.Count]);
            var previous = Place(placement, points[(i + points.Count - 1) % points.Count]);
            double edgeScale = Math.Max(MaxComponent(next - p), MaxComponent(previous - p)) * factor;
            var expected = p * factor + offset;
            if (!(MaxComponent(q - expected) <= edgeScale * 1e-6 &&
                  MaxComponent(r - expected) <= edgeScale * 1e-6)) return false;
        }
        return true;

        static IfcVector3 Place(IfcTransform frame, IfcVector3 point) => frame.Apply(new IfcVector3(point.X, point.Y, 0));
        static double MaxComponent(IfcVector3 v) => Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));
        static bool Matches(IfcVector3 expected, IfcVector3 actual) => (expected == IfcVector3.Zero) == (actual == IfcVector3.Zero) &&
            MaxComponent(expected - actual) <= MaxComponent(expected) * 1e-6;
    }

    /// <summary>
    /// Converts the revolved swept solid into a triangulated 3D polygon mesh.
    /// </summary>
    public IfcMesh ToMesh(int profileSegments = 16, int radialSegments = 24, string meshName = "RevolvedSolid")
    {
        if (Profile.HasVoids)
            throw new NotSupportedException("Revolving a profile with voids is not supported.");

        var boundary2D = IfcExtrudedAreaSolid.GetCounterClockwiseBoundary(Profile.GetLocalBoundaryPoints(profileSegments));
        int n = boundary2D.Count;
        if (n < 3)
        {
            return IfcMesh.Create(0, meshName, Array.Empty<IfcVector3>(), Array.Empty<int>());
        }

        int m = Math.Max(3, radialSegments);
        bool isFullRevolution = IsFullRevolution;
        int ringCount = isFullRevolution ? m : m + 1;
        double angleStep = (isFullRevolution ? Math.Tau : Angle) / m;

        // Axis line
        var axisDir = Axis.Axis.Normalized();
        var axisDirection = StationaryTestDirection(axisDir);
        if (axisDir.Length < 1e-6) axisDir = IfcVector3.UnitZ;
        var axisLoc = Axis.Location;

        var placement = ProfilePlacement;
        var basePoints = new List<IfcVector3>(n);
        for (int i = 0; i < n; i++)
        {
            var p = boundary2D[i];
            basePoints.Add(placement.Apply(new IfcVector3(p.X, p.Y, 0)));
        }

        // A profile may touch the axis; each stationary point needs only one vertex.
        // Keep genuinely off-axis points, even when their sweep radius is small.
        var extraRingOffsets = new int[n];
        int extraRingSize = 0;
        double normalVelocity = 0;
        for (int i = 0; i < n; i++)
        {
            var offset = basePoints[i] - axisLoc;
            extraRingOffsets[i] = IsStationary(axisDirection, offset) ? -1 : extraRingSize++;
            var tangent = IfcVector3.Cross(axisDir, offset);
            // The sweep can start on either side of the profile plane. Match its winding to the motion.
            if (Math.Abs(tangent.Z) > Math.Abs(normalVelocity)) normalVelocity = tangent.Z;
        }

        var vertices = new List<IfcVector3>(n + (ringCount - 1) * extraRingSize);
        var indices = new List<int>();

        int VertexIndex(int ring, int i) => ring == 0 || extraRingOffsets[i] < 0
            ? i
            : n + (ring - 1) * extraRingSize + extraRingOffsets[i];

        void AddSideTriangle(int a, int b, int c)
        {
            // A quad collapses to a triangle at one stationary edge endpoint, or to a line at two.
            if (a == b || b == c || c == a) return;
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        // Generate rotated rings
        for (int j = 0; j < ringCount; j++)
        {
            double theta = j * angleStep;
            double cosT = Math.Cos(theta);
            double sinT = Math.Sin(theta);

            for (int i = 0; i < n; i++)
            {
                var pt = basePoints[i];
                if (extraRingOffsets[i] < 0)
                {
                    if (j == 0) vertices.Add(pt);
                    continue;
                }

                var r = pt - axisLoc;
                // Rodrigues' rotation formula
                var rRot = (r * cosT) + (IfcVector3.Cross(axisDir, r) * sinT) + (axisDir * IfcVector3.Dot(axisDir, r) * (1.0 - cosT));
                vertices.Add(axisLoc + rRot);
            }
        }

        // Connect rings with quad faces
        for (int j = 0; j < m; j++)
        {
            int nextJ = isFullRevolution ? (j + 1) % m : j + 1;
            for (int i = 0; i < n; i++)
            {
                int nextI = (i + 1) % n;
                int a0 = VertexIndex(j, i);
                int a1 = VertexIndex(j, nextI);
                int b0 = VertexIndex(nextJ, i);
                int b1 = VertexIndex(nextJ, nextI);

                AddSideTriangle(a0, a1, b1);
                AddSideTriangle(a0, b1, b0);
            }
        }

        // If not full revolution, add end caps at j = 0 and j = m
        if (!isFullRevolution)
        {
            var poly2D = boundary2D.Select(p => new IfcExtrudedAreaSolid.Vector2D(p.X, p.Y)).ToList();
            var capTris = IfcExtrudedAreaSolid.TriangulatePolygon(poly2D);

            // Start cap at ring 0 (facing backwards)
            for (int k = 0; k < capTris.Count; k += 3)
            {
                indices.Add(capTris[k]);
                indices.Add(capTris[k + 2]);
                indices.Add(capTris[k + 1]);
            }

            // End cap at ring m (facing forwards)
            for (int k = 0; k < capTris.Count; k += 3)
            {
                indices.Add(VertexIndex(m, capTris[k]));
                indices.Add(VertexIndex(m, capTris[k + 1]));
                indices.Add(VertexIndex(m, capTris[k + 2]));
            }
        }

        if (normalVelocity * Angle < 0)
        {
            for (int i = 0; i < indices.Count; i += 3)
                (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
        }
        return IfcMesh.Create(0, meshName, vertices, indices);
    }
}

/// <summary>
/// A parameterized standard structural steel I-beam / H-beam 2D profile,
/// conforming to buildingSMART standard IFCISHAPEPROFILEDEF.
/// </summary>
public sealed class IfcIShapeProfileDef : IfcProfileDef
{
    public double OverallWidth { get; set; }
    public double OverallDepth { get; set; }
    public double WebThickness { get; set; }
    public double FlangeThickness { get; set; }
    public double? FilletRadius { get; set; }
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;

    // Absorbs rounding in the fillet limits and in coincident outline points without hiding real dimensions.
    private double LengthTolerance => 1e-9 * Math.Max(Math.Abs(OverallWidth), Math.Abs(OverallDepth));

    private double MaxFilletRadius =>
        Math.Min((OverallWidth - WebThickness) * 0.5, OverallDepth * 0.5 - FlangeThickness);

    internal bool HasValidFillet => FilletRadius is null or 0 ||
        (double.IsFinite(FilletRadius.Value) && FilletRadius.Value > 0 &&
         FilletRadius.Value <= MaxFilletRadius + LengthTolerance);

    /// <summary>The fillet radius used for geometry: zero (sharp corners) when the stored radius is absent or does not fit.</summary>
    internal double EffectiveFilletRadius =>
        FilletRadius is double radius && HasValidFillet ? Math.Max(0, Math.Min(radius, MaxFilletRadius)) : 0;

    public IfcIShapeProfileDef() { }

    public IfcIShapeProfileDef(
        double overallWidth,
        double overallDepth,
        double webThickness,
        double flangeThickness,
        double? filletRadius = null,
        IfcVector3? position = null,
        string? name = null)
    {
        OverallWidth = overallWidth;
        OverallDepth = overallDepth;
        WebThickness = webThickness;
        FlangeThickness = flangeThickness;
        FilletRadius = filletRadius;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16) =>
        BuildBoundary(segments, exactTangents: false);

    // Composite caps are triangulated in the local profile plane. Avoid roundoff at
    // the four arc endpoints that lie on the same straight web or flange edges.
    // A fillet within the outline's length tolerance would collapse to a
    // single off-web point instead of an exact sharp corner.
    internal IReadOnlyList<IfcVector3> GetCompositeBoundaryPoints(int segments) =>
        EffectiveFilletRadius <= LengthTolerance
            ? GetSharpBoundaryPoints()
            : BuildBoundary(segments, exactTangents: true);

    // A mirrored section import must keep every root fillet, so it samples small ones adaptively.
    internal IReadOnlyList<IfcVector3> GetMirroredBoundaryPoints(int segments, out bool rootsPreserved)
    {
        if (EffectiveFilletRadius <= LengthTolerance)
        {
            rootsPreserved = false;
            return GetSharpBoundaryPoints();
        }

        // Reduce the chord count for small fillets so the arc sagitta stays within
        // the outline tolerance instead of merging its oversampled points.
        int maxPerCorner = (Math.Clamp(segments, 8, 1024) + 3) / 4;
        int perCorner = 2;
        while (perCorner < maxPerCorner &&
            EffectiveFilletRadius * (1 - Math.Cos(Math.PI / (4.0 * perCorner))) > LengthTolerance)
            perCorner = Math.Min(perCorner * 2, maxPerCorner);
        return BuildBoundary(4 * perCorner, exactTangents: true, keepArcPoints: true, out rootsPreserved);
    }

    private IReadOnlyList<IfcVector3> BuildBoundary(int segments, bool exactTangents) =>
        BuildBoundary(segments, exactTangents, keepArcPoints: false, out _);

    private IReadOnlyList<IfcVector3> BuildBoundary(int segments, bool exactTangents, bool keepArcPoints,
        out bool rootsPreserved)
    {
        double r = EffectiveFilletRadius;
        if (r <= 0)
        {
            rootsPreserved = false;
            return GetSharpBoundaryPoints();
        }

        double hB = OverallWidth * 0.5;
        double hH = OverallDepth * 0.5;
        double hTw = WebThickness * 0.5;
        double px = Position.X;
        double py = Position.Y;
        int perCorner = (Math.Clamp(segments, 8, 1024) + 3) / 4;
        double innerY = hH - FlangeThickness;
        double tolerance = LengthTolerance;
        double lastX = double.NaN, lastY = double.NaN;
        var points = new List<IfcVector3>(12 + 4 * perCorner);
        var sampledRoots = new bool[4];
        bool Add(double x, double y, bool insideArc = false)
        {
            // At the maximum radius a straight side shrinks to zero, up to rounding.
            // A tiny two-chord arc is narrower than the tolerance: there, merge only identical points.
            double merge = insideArc && keepArcPoints ? 0 : tolerance;
            if (Math.Abs(x - lastX) <= merge && Math.Abs(y - lastY) <= merge) return false;
            var point = new IfcVector3(px + x, py + y, 0);
            if (points.Count > 0 && point == points[^1]) return false;
            points.Add(point);
            (lastX, lastY) = (x, y);
            return true;
        }
        void Fillet(double cx, double cy, int startQuarter)
        {
            for (int i = 0; i <= perCorner; i++)
            {
                var (sin, cos) = double.SinCosPi((startQuarter + (double)i / perCorner) * 0.5);
                double x = cx + r * cos, y = cy + r * sin;
                if (exactTangents && (i == 0 || i == perCorner))
                {
                    int quadrant = (startQuarter + (i == perCorner ? 1 : 0)) % 4;
                    if (quadrant is 0 or 2) x = quadrant == 0 ? -hTw : hTw;
                    else y = quadrant == 1 ? innerY : -innerY;
                }
                if (Add(x, y, insideArc: i > 0) && i > 0 && i < perCorner) sampledRoots[startQuarter] = true;
            }
        }

        // The clockwise outline turns counterclockwise at each concave web/flange junction.
        Add(-hB, hH);
        Add(hB, hH);
        Add(hB, innerY);
        Fillet(hTw + r, innerY - r, 1);
        Fillet(hTw + r, -innerY + r, 2);
        Add(hB, -innerY);
        Add(hB, -hH);
        Add(-hB, -hH);
        Add(-hB, -innerY);
        Fillet(-hTw - r, -innerY + r, 3);
        Fillet(-hTw - r, innerY - r, 0);
        Add(-hB, innerY);
        rootsPreserved = sampledRoots[0] && sampledRoots[1] && sampledRoots[2] && sampledRoots[3];
        return points;
    }

    /// <summary>The 12-point outline without fillets.</summary>
    internal IReadOnlyList<IfcVector3> GetSharpBoundaryPoints()
    {
        double hB = OverallWidth * 0.5;
        double hH = OverallDepth * 0.5;
        double hTw = WebThickness * 0.5;
        double tf = FlangeThickness;
        double px = Position.X;
        double py = Position.Y;

        return
        [
            new(px - hB, py + hH, 0),
            new(px + hB, py + hH, 0),
            new(px + hB, py + hH - tf, 0),
            new(px + hTw, py + hH - tf, 0),
            new(px + hTw, py - hH + tf, 0),
            new(px + hB, py - hH + tf, 0),
            new(px + hB, py - hH, 0),
            new(px - hB, py - hH, 0),
            new(px - hB, py - hH + tf, 0),
            new(px - hTw, py - hH + tf, 0),
            new(px - hTw, py + hH - tf, 0),
            new(px - hB, py + hH - tf, 0),
        ];
    }
}

/// <summary>
/// A parameterized standard structural steel angle / L-shape 2D profile,
/// conforming to buildingSMART standard IFCLSHAPEPROFILEDEF.
/// </summary>
public sealed class IfcLShapeProfileDef : IfcProfileDef
{
    public double Depth { get; set; }
    public double Width { get; set; }
    public double Thickness { get; set; }
    public double? FilletRadius { get; set; }
    /// <summary>Outer corner of the angle, where the backs of the two legs meet, in the swept solid's XY plane.</summary>
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;

    private double LengthTolerance => 1e-9 * Math.Max(Math.Abs(Width), Math.Abs(Depth));
    private double MaxFilletRadius => Math.Min(Width, Depth) - Thickness;

    internal bool HasValidFillet => FilletRadius is null or 0 ||
        (double.IsFinite(FilletRadius.Value) && FilletRadius.Value > 0 &&
         FilletRadius.Value <= MaxFilletRadius + LengthTolerance);

    // A radius within rounding noise is a sharp corner, otherwise the arc collapses to sub-tolerance segments.
    internal double EffectiveFilletRadius =>
        FilletRadius is double radius && HasValidFillet && radius > LengthTolerance
            ? Math.Max(0, Math.Min(radius, MaxFilletRadius))
            : 0;

    // At a limiting radius the horizontal or vertical straight inner leg disappears.
    internal (bool Width, bool Depth) FilletTangentLimits =>
        GetFilletTangentLimits(LengthTolerance, LengthTolerance);

    private (bool Width, bool Depth) GetFilletTangentLimits(double widthTolerance, double depthTolerance)
    {
        double radius = EffectiveFilletRadius;
        double tangent = Thickness + radius;
        return (radius > 0 && Width - tangent <= widthTolerance,
                radius > 0 && Depth - tangent <= depthTolerance);
    }

    public IfcLShapeProfileDef() { }

    public IfcLShapeProfileDef(
        double depth,
        double width,
        double thickness,
        double? filletRadius = null,
        IfcVector3? position = null,
        string? name = null)
    {
        Depth = depth;
        Width = width;
        Thickness = thickness;
        FilletRadius = filletRadius;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
    }

    // IFC2x3 and IFC4 place the profile origin at the centre of the bounding box, not at the outer corner.
    internal static IfcVector3 CentreOffset(double width, double depth) => new(width * 0.5, depth * 0.5, 0);

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16) =>
        GetBoundaryPoints(segments, FilletTangentLimits);

    internal IReadOnlyList<IfcVector3> GetMirroredBoundaryPoints(int segments, out (bool Width, bool Depth) limits)
    {
        // The mirrored section is sampled locally. A long leg's tolerance must not
        // snap a still-resolvable straight run off the short leg.
        limits = GetFilletTangentLimits(2e-15 * Width, 2e-15 * Depth);
        return GetBoundaryPoints(segments, limits);
    }

    private IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments, (bool Width, bool Depth) limits)
    {
        double r = EffectiveFilletRadius;
        if (r <= 0) return GetSharpBoundaryPoints();
        double t = Thickness, centre = t + r;
        int perCorner = (Math.Clamp(segments, 8, 1024) + 3) / 4;
        var points = new List<IfcVector3>(6 + perCorner);
        void Add(double x, double y)
        {
            var point = new IfcVector3(Position.X + x, Position.Y + y, 0);
            if (points.Count == 0 || point != points[^1]) points.Add(point);
        }

        // The counterclockwise boundary turns clockwise around the concave root fillet.
        Add(0, 0);
        Add(Width, 0);
        Add(Width, t);
        Add(limits.Width ? Width : centre, t);
        for (int i = 1; i < perCorner; i++)
        {
            var (sin, cos) = double.SinCosPi(0.5 * i / perCorner);
            Add(centre - r * sin, centre - r * cos);
        }
        Add(t, limits.Depth ? Depth : centre);
        Add(t, Depth);
        Add(0, Depth);
        return points;
    }

    // Two chords per quarter keep the sagitta below LengthTolerance for radii up
    // to eight times that tolerance. Avoid nearly coincident cap vertices after placement.
    internal IReadOnlyList<IfcVector3> GetCompositeBoundaryPoints() =>
        GetBoundaryPoints(EffectiveFilletRadius <= 8 * LengthTolerance ? 8 : 128);

    internal IReadOnlyList<IfcVector3> GetSharpBoundaryPoints()
    {
        double px = Position.X;
        double py = Position.Y;
        double t = Thickness;

        return
        [
            new(px, py, 0),
            new(px + Width, py, 0),
            new(px + Width, py + t, 0),
            new(px + t, py + t, 0),
            new(px + t, py + Depth, 0),
            new(px, py + Depth, 0),
        ];
    }
}

/// <summary>
/// A parameterized standard structural steel channel / U-shape 2D profile,
/// conforming to buildingSMART standard IFCUSHAPEPROFILEDEF.
/// </summary>
public sealed class IfcUShapeProfileDef : IfcProfileDef
{
    public double Depth { get; set; }
    public double FlangeWidth { get; set; }
    public double WebThickness { get; set; }
    public double FlangeThickness { get; set; }
    public double? FilletRadius { get; set; }
    /// <summary>Midpoint of the back of the web in the swept solid's XY plane.</summary>
    public IfcVector3 Position { get; set; } = IfcVector3.Zero;
    /// <summary>Counterclockwise rotation about <see cref="Position"/>, in radians.</summary>
    public double RotationRadians { get; set; }

    internal bool HasValidPlacement => double.IsFinite(Position.X) && double.IsFinite(Position.Y) &&
        double.IsFinite(RotationRadians);

    private double LengthTolerance => 1e-9 * Math.Max(Math.Abs(FlangeWidth), Math.Abs(Depth));
    private double MaxFilletRadius => Math.Min(FlangeWidth - WebThickness, Depth * 0.5 - FlangeThickness);

    internal bool HasValidFillet => FilletRadius is null or 0 ||
        (double.IsFinite(FilletRadius.Value) && FilletRadius.Value > 0 &&
         FilletRadius.Value <= MaxFilletRadius + LengthTolerance);

    internal double EffectiveFilletRadius =>
        HasValidFillet && FilletRadius is double radius && Math.Min(radius, MaxFilletRadius) > LengthTolerance
            ? Math.Min(radius, MaxFilletRadius) : 0;

    // Tapered sections must lose the same tangent legs at both ends, not merely have equal point counts.
    internal int FilletTangentMask =>
        (FlangeWidth - WebThickness - EffectiveFilletRadius <= LengthTolerance ? 1 : 0) |
        (Depth * 0.5 - FlangeThickness - EffectiveFilletRadius <= LengthTolerance ? 2 : 0);

    public IfcUShapeProfileDef() { }

    public IfcUShapeProfileDef(
        double depth,
        double flangeWidth,
        double webThickness,
        double flangeThickness,
        double? filletRadius = null,
        IfcVector3? position = null,
        string? name = null)
    {
        Depth = depth;
        FlangeWidth = flangeWidth;
        WebThickness = webThickness;
        FlangeThickness = flangeThickness;
        FilletRadius = filletRadius;
        Position = position ?? IfcVector3.Zero;
        ProfileName = name;
    }

    // IFC2x3 and IFC4 use the bounding-box centre as the profile origin.
    internal static IfcVector3 CentreOffset(double flangeWidth, double rotationRadians)
    {
        var (sin, cos) = Math.SinCos(rotationRadians);
        double halfWidth = flangeWidth * 0.5;
        return new(halfWidth * cos, halfWidth * sin, 0);
    }

    public override IReadOnlyList<IfcVector3> GetBoundaryPoints(int segments = 16)
    {
        if (!HasValidPlacement) return [];
        double r = EffectiveFilletRadius;
        if (r <= LengthTolerance) return GetSharpBoundaryPoints();

        double width = FlangeWidth, y = Depth * 0.5;
        double tw = WebThickness, innerY = y - FlangeThickness;
        int perCorner = (Math.Clamp(segments, 8, 1024) + 3) / 4;
        double tolerance = LengthTolerance;
        var (sin, cos) = Math.SinCos(RotationRadians);
        var points = new List<IfcVector3>(8 + 2 * perCorner);
        double lastX = double.NaN, lastY = double.NaN;
        void Add(double x, double py)
        {
            if (Math.Abs(x - lastX) <= tolerance && Math.Abs(py - lastY) <= tolerance) return;
            var point = new IfcVector3(Position.X + x * cos - py * sin, Position.Y + x * sin + py * cos, 0);
            if (points.Count > 0 && point == points[^1]) return;
            points.Add(point);
            (lastX, lastY) = (x, py);
        }
        void Arc(double cy, double startQuarter)
        {
            for (int i = 0; i <= perCorner; i++)
            {
                var (arcSin, arcCos) = double.SinCosPi((startQuarter - (double)i / perCorner) * 0.5);
                Add(tw + r + r * arcCos, cy + r * arcSin);
            }
        }

        // Both concave fillets turn clockwise along the CCW outline.
        Add(0, -y);
        Add(width, -y);
        Add(width, -innerY);
        Arc(-innerY + r, 3);
        Arc(innerY - r, 2);
        Add(width, innerY);
        Add(width, y);
        Add(0, y);
        return points;
    }

    // Composite cap triangulation must stay local. Use exact tangent junctions instead
    // of independently rounded trigonometric endpoints. Near the existing length
    // tolerance use fewer chords, while limiting sagitta to that tolerance whenever
    // possible within the normal 32-chord-per-quarter tessellation.
    internal IReadOnlyList<IfcVector3> GetUnplacedCompositeBoundaryPoints()
    {
        double width = FlangeWidth, y = Depth * 0.5;
        double tw = WebThickness, innerY = y - FlangeThickness;
        double r = EffectiveFilletRadius;
        if (r <= LengthTolerance)
            return [new(0, -y, 0), new(width, -y, 0), new(width, -innerY, 0), new(tw, -innerY, 0),
                new(tw, innerY, 0), new(width, innerY, 0), new(width, y, 0), new(0, y, 0)];

        int chords = 2;
        while (chords < 32)
        {
            double halfAngleSine = Math.Sin(Math.PI / (8 * chords));
            if (r * (2 * halfAngleSine * halfAngleSine) <= LengthTolerance) break;
            chords++;
        }
        int limits = FilletTangentMask;
        double cx = tw + r;
        double cy = (limits & 2) != 0 ? 0 : r - innerY;
        var lower = new List<IfcVector3>(chords + 1)
        {
            new((limits & 1) != 0 ? width : cx, -innerY, 0),
        };
        for (int i = 1; i < chords; i++)
        {
            var (sin, cos) = double.SinCosPi(0.5 * i / chords);
            lower.Add(new(cx - r * sin, cy - r * cos, 0));
        }
        lower.Add(new(tw, cy, 0));

        var points = new List<IfcVector3>(8 + 2 * chords);
        void Add(IfcVector3 point)
        {
            if (points.Count == 0 || points[^1] != point) points.Add(point);
        }
        Add(new(0, -y, 0));
        Add(new(width, -y, 0));
        Add(new(width, -innerY, 0));
        foreach (var point in lower) Add(point);
        for (int i = lower.Count - 1; i >= 0; i--)
            Add(new(lower[i].X, -lower[i].Y, 0));
        Add(new(width, innerY, 0));
        Add(new(width, y, 0));
        Add(new(0, y, 0));
        return points;
    }

    internal IReadOnlyList<IfcVector3> GetSharpBoundaryPoints()
    {
        if (!HasValidPlacement) return [];
        double width = FlangeWidth, y = Depth * 0.5;
        double tw = WebThickness, tf = FlangeThickness;
        var (sin, cos) = Math.SinCos(RotationRadians);

        IfcVector3 Point(double px, double py) => new(Position.X + px * cos - py * sin, Position.Y + px * sin + py * cos, 0);
        return
        [
            Point(0, -y), Point(width, -y), Point(width, -y + tf), Point(tw, -y + tf),
            Point(tw, y - tf), Point(width, y - tf), Point(width, y), Point(0, y),
        ];
    }
}
