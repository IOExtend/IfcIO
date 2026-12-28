namespace IfcIO.Geometry;

/// <summary>
/// A half-space bounded by an infinite prism, conforming to buildingSMART IFCPOLYGONALBOUNDEDHALFSPACE: the material
/// of <see cref="HalfSpace"/> (whose plane is given in object coordinates) that also lies inside the boundary polygon
/// extruded along the Z axis of <see cref="Position"/>.
/// </summary>
internal sealed class IfcPolygonalBoundedHalfSpace(IfcHalfSpaceSolid halfSpace, IfcTransform position, IReadOnlyList<IfcVector3> boundary)
{
    public IfcHalfSpaceSolid HalfSpace { get; private set; } = halfSpace;

    /// <summary>The coordinate system of the boundary polygon.</summary>
    public IfcTransform Position { get; private set; } = position;

    /// <summary>The boundary polygon in the XY plane of <see cref="Position"/>, without a repeated closing point.</summary>
    public IReadOnlyList<IfcVector3> Boundary { get; } = boundary;

    /// <summary>
    /// True when the source curve was closed and two-dimensional, as IFC requires. Other boundaries are still clipped
    /// with, but do not show the cutter to be valid when there is nothing left to cut.
    /// </summary>
    public bool HasClosed2DSource { get; init; }

    /// <summary>
    /// True when the stored Position and BaseSurface placements are well formed: required references and values
    /// resolve, and the optional directions are either omitted or valid and not parallel.
    /// </summary>
    public bool HasValidPlacements { get; init; }

    /// <summary>Moves the half-space and its boundary into the coordinate system the transform maps to.</summary>
    public void Place(IfcTransform placement)
    {
        var plane = HalfSpace.BaseSurface;
        HalfSpace = new IfcHalfSpaceSolid(
            new IfcPlane(placement.Apply(plane.Location), placement.ApplyVector(plane.Normal)), HalfSpace.AgreementFlag);
        Position = placement.Multiply(Position);
    }
}

/// <summary>
/// Builds closed meshes that stand in for half-space operands within a region of interest, so that clips can be
/// evaluated as Boolean operations on closed meshes and leave capped, closed results.
/// </summary>
internal static class IfcHalfSpaceBody
{
    // How far the body reaches past the region, as a fraction of the region's diagonal. Half the diagonal covers the
    // region; the rest keeps the body's own faces clear of the region's faces.
    private const double Margin = 0.6;

    /// <summary>
    /// Returns a closed prism that coincides with the material of the half-space (inside the boundary, when given)
    /// everywhere within <paramref name="region"/>, or null when the half-space is degenerate.
    /// </summary>
    /// <param name="halfSpace">The half-space. As in IFC, its material lies opposite the plane normal when
    /// <see cref="IfcHalfSpaceSolid.AgreementFlag"/> is true.</param>
    /// <param name="bounds">An optional polygonal boundary.</param>
    /// <param name="region">The bounding box of the other operand.</param>
    public static IfcMesh? Build(IfcHalfSpaceSolid halfSpace, IfcPolygonalBoundedHalfSpace? bounds, IfcBoundingBox region)
    {
        if (region.IsEmpty) return null;
        var planePoint = halfSpace.BaseSurface.Location;
        var normal = halfSpace.BaseSurface.Normal.Normalized();
        if (!IsFinite(normal) || normal.Length < 0.5 || !IsFinite(planePoint)) return null;
        // Points with material · (x - planePoint) >= 0 belong to the half-space.
        var material = halfSpace.AgreementFlag ? -normal : normal;

        var centre = region.Center;
        double size = region.Size.Length;
        if (!double.IsFinite(size)) return null;
        if (size <= 0) size = Math.Max(1.0, centre.Length);

        IfcTransform frame;
        List<(double X, double Y)> ring;
        if (bounds is null)
        {
            // A square on the plane, centred under the region and a little wider than the sphere around it.
            var x = AnyPerpendicular(normal);
            var origin = centre - normal * IfcVector3.Dot(normal, centre - planePoint);
            frame = new IfcTransform(x, IfcVector3.Cross(normal, x), normal, origin);
            double half = size * Margin;
            ring = [(-half, -half), (half, -half), (half, half), (-half, half)];
        }
        else
        {
            frame = bounds.Position;
            ring = Simplify(bounds.Boundary);
            if (ring.Count < 3) return null;
        }

        if (!TryPrepareRing(planePoint, normal, frame, ring, out var axis, out var onPlane, out var triangles))
            return null;

        int n = onPlane.Length;
        // Every point of the region lies within size / 2 of its centre.
        double reach = 0;
        foreach (var point in onPlane)
            reach = Math.Max(reach, (centre - point).Length + size * Margin);
        double direction = IfcVector3.Dot(material, axis) > 0 ? 1 : -1;
        var depth = axis * (direction * reach);

        // Lower and upper rings along the axis; the upper cap faces +axis.
        var vertices = new IfcVector3[2 * n];
        for (int i = 0; i < n; i++)
        {
            var deep = onPlane[i] + depth;
            vertices[i] = direction > 0 ? onPlane[i] : deep;
            vertices[n + i] = direction > 0 ? deep : onPlane[i];
        }

        var indices = new List<int>(triangles.Count * 2 + n * 6);
        for (int i = 0; i < triangles.Count; i += 3)
        {
            int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
            indices.AddRange([n + a, n + b, n + c]);
            indices.AddRange([a, c, b]);
        }
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            indices.AddRange([i, j, n + j]);
            indices.AddRange([i, n + j, n + i]);
        }
        return IfcMesh.Create(0, "HalfSpace", vertices, indices);
    }

    /// <summary>Validates the bounded cutter without using the first operand's dimensions.</summary>
    internal static bool IsValidBoundedCutter(IfcPolygonalBoundedHalfSpace bounds)
    {
        if (!bounds.HasClosed2DSource || !bounds.HasValidPlacements) return false;
        var plane = bounds.HalfSpace.BaseSurface;
        var normal = plane.Normal.Normalized();
        if (!IsFinite(normal) || normal.Length < 0.5 || !IsFinite(plane.Location)) return false;

        // Source validation only rejects an exactly perpendicular extrusion axis; building a prism for a
        // nonempty result has its own numerical limit in TryPrepareRing.
        double axisLength = bounds.Position.Z.Length;
        if (!(axisLength > 0) || !double.IsFinite(axisLength)) return false;
        var axis = bounds.Position.Z * (1 / axisLength);
        double slope = IfcVector3.Dot(normal, axis);
        if (!double.IsFinite(slope) || slope == 0) return false;

        var ring = Simplify(bounds.Boundary);
        if (ring.Count < 3) return false;
        double area = SignedArea(ring);
        if (!double.IsFinite(area) || area == 0) return false;
        if (area < 0) ring.Reverse();
        return TriangulateRing(ring) is { Count: >= 3 };
    }

    private static bool TryPrepareRing(IfcVector3 planePoint, IfcVector3 normal, IfcTransform frame,
        List<(double X, double Y)> ring, out IfcVector3 axis, out IfcVector3[] onPlane, out List<int> triangles)
    {
        axis = default;
        onPlane = [];
        triangles = [];
        if (ring.Count < 3) return false;
        double axisLength = frame.Z.Length;
        if (!(axisLength > 0) || !double.IsFinite(axisLength)) return false;
        axis = frame.Z * (1 / axisLength);
        double slope = IfcVector3.Dot(normal, axis);
        // IFC requires the plane normal not to be perpendicular to the extrusion axis.
        if (!double.IsFinite(slope) || Math.Abs(slope) < 1e-9) return false;

        double area = SignedArea(ring);
        if (!double.IsFinite(area) || area == 0) return false;
        if (area < 0) ring.Reverse();
        if (TriangulateRing(ring) is not { } indices) return false;
        triangles = indices;

        // Lift the boundary onto the cutting plane; no arbitrary prism depth is needed for validation.
        onPlane = new IfcVector3[ring.Count];
        for (int i = 0; i < ring.Count; i++)
        {
            var point = frame.Origin + frame.X * ring[i].X + frame.Y * ring[i].Y;
            double lift = -IfcVector3.Dot(normal, point - planePoint) / slope;
            onPlane[i] = point + axis * lift;
            if (!IsFinite(onPlane[i])) return false;
        }
        return true;
    }

    private static bool IsFinite(IfcVector3 v) => double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z);

    private static IfcVector3 AnyPerpendicular(IfcVector3 normal)
    {
        var reference = Math.Abs(normal.X) <= Math.Abs(normal.Y) && Math.Abs(normal.X) <= Math.Abs(normal.Z)
            ? IfcVector3.UnitX
            : Math.Abs(normal.Y) <= Math.Abs(normal.Z) ? IfcVector3.UnitY : IfcVector3.UnitZ;
        return IfcVector3.Cross(reference, normal).Normalized();
    }

    // Drops repeated consecutive points, including a closing point equal to the first.
    private static List<(double X, double Y)> Simplify(IReadOnlyList<IfcVector3> boundary)
    {
        var ring = new List<(double X, double Y)>(boundary.Count);
        foreach (var point in boundary)
        {
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) return [];
            if (ring.Count == 0 || ring[^1] != (point.X, point.Y)) ring.Add((point.X, point.Y));
        }
        while (ring.Count > 1 && ring[^1] == ring[0]) ring.RemoveAt(ring.Count - 1);
        return ring;
    }

    // Measured from the first point: products of coordinates far from the origin can cancel to nothing.
    private static double SignedArea(List<(double X, double Y)> ring)
    {
        var (x, y) = ring[0];
        double sum = 0;
        for (int i = 1; i + 1 < ring.Count; i++)
        {
            double x0 = ring[i].X - x, y0 = ring[i].Y - y;
            double x1 = ring[i + 1].X - x, y1 = ring[i + 1].Y - y;
            sum += x0 * y1 - x1 * y0;
        }
        return sum / 2;
    }

    // Triangles of the counter-clockwise ring, each listed counter-clockwise.
    private static List<int>? TriangulateRing(List<(double X, double Y)> ring)
    {
        var points = ring.ConvertAll(p => new IfcVector3(p.X, p.Y, 0));
        var bound = new IfcFaceTriangulator.Bound(Enumerable.Range(0, ring.Count).ToArray(), IsOuter: true);
        if (IfcFaceTriangulator.Triangulate(points, [bound]) is not { Count: >= 3 } triangles) return null;
        for (int i = 0; i + 2 < triangles.Count; i += 3)
        {
            var (ax, ay) = ring[triangles[i]];
            var (bx, by) = ring[triangles[i + 1]];
            var (cx, cy) = ring[triangles[i + 2]];
            if ((bx - ax) * (cy - ay) - (cx - ax) * (by - ay) < 0) (triangles[i + 1], triangles[i + 2]) = (triangles[i + 2], triangles[i + 1]);
        }
        return triangles;
    }
}
