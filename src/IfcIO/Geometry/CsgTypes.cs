namespace IfcIO.Geometry;

/// <summary>
/// Boolean operation type conforming to buildingSMART IFCBOOLEANOPERATOR.
/// </summary>
public enum IfcBooleanOperator
{
    Difference,
    Union,
    Intersection,
}

/// <summary>
/// A flat planar surface defined by a reference position and surface normal vector,
/// conforming to buildingSMART standard IFCPLANE.
/// </summary>
public sealed class IfcPlane
{
    public IfcVector3 Location { get; set; } = IfcVector3.Zero;
    public IfcVector3 Normal { get; set; } = IfcVector3.UnitZ;

    public IfcPlane() { }

    public IfcPlane(IfcVector3 location, IfcVector3 normal)
    {
        Location = location;
        Normal = normal.Normalized();
    }

    /// <summary>
    /// Computes the signed perpendicular distance from the point to this plane.
    /// Positive if on the side of the normal, negative otherwise.
    /// </summary>
    public double SignedDistanceTo(in IfcVector3 point)
    {
        var n = Normal.Normalized();
        return IfcVector3.Dot(n, point - Location);
    }
}

/// <summary>
/// A half-space solid defined by an infinite plane dividing 3D space,
/// conforming to buildingSMART standard IFCHALFSPACESOLID.
/// </summary>
public sealed class IfcHalfSpaceSolid
{
    public IfcPlane BaseSurface { get; set; } = new();

    /// <summary>
    /// If true, the half-space is the region in the direction of the surface normal;
    /// if false, the region is in the opposite direction.
    /// </summary>
    public bool AgreementFlag { get; set; } = true;

    public IfcHalfSpaceSolid() { }

    public IfcHalfSpaceSolid(IfcPlane baseSurface, bool agreementFlag = true)
    {
        BaseSurface = baseSurface;
        AgreementFlag = agreementFlag;
    }

    /// <summary>
    /// Tests whether the point lies inside the half-space volume.
    /// </summary>
    public bool ContainsPoint(in IfcVector3 point)
    {
        double dist = BaseSurface.SignedDistanceTo(point);
        return AgreementFlag ? dist >= -1e-7 : dist <= 1e-7;
    }
}

/// <summary>
/// Represents a Constructive Solid Geometry (CSG) boolean result or clipping result
/// between solid operands, conforming to buildingSMART IFCBOOLEANRESULT and IFCBOOLEANCLIPPINGRESULT.
/// </summary>
public sealed class IfcBooleanResult
{
    private const int ConversionSweepSegments = 64;
    private const int MaxCylinderCutSegments = 512;

    public IfcBooleanOperator Operator { get; set; } = IfcBooleanOperator.Difference;

    /// <summary>First operand (base solid or mesh to be clipped/joined).</summary>
    public IfcMesh? FirstMesh { get; set; }
    public IfcExtrudedAreaSolid? FirstSolid { get; set; }
    public IfcRevolvedAreaSolid? FirstRevolved { get; set; }
    internal IfcBooleanResult? FirstBoolean { get; set; }

    /// <summary>Second operand (clipping half-space, cutting solid, or joining solid).</summary>
    public IfcHalfSpaceSolid? SecondHalfSpace { get; set; }
    public IfcExtrudedAreaSolid? SecondSolid { get; set; }
    /// <summary>Parametric form of a revolved second operand, when representable.</summary>
    public IfcRevolvedAreaSolid? SecondRevolved { get; set; }
    public IfcMesh? SecondMesh { get; set; }
    internal IfcBooleanResult? SecondBoolean { get; set; }

    // Import-only meshes, consumed on the initial evaluation. Keep the parametric
    // operands separately so that export and later public mutations remain supported.
    internal IfcMesh? FirstEvaluationMesh { get; set; }
    internal IfcMesh? SecondEvaluationMesh { get; set; }
    // An operand could not be read, so the tree does not describe the whole body.
    internal bool LostOperandsOnImport { get; set; }
    /// <summary>A polygonal bounded half-space second operand, read from IFC; it cannot be written back.</summary>
    internal IfcPolygonalBoundedHalfSpace? SecondBoundedHalfSpace { get; set; }

    /// <summary>The STEP id of the Boolean entity this was read from, for diagnostics.</summary>
    internal int? SourceId { get; set; }

    // Conservative bounds of the operands in the Boolean evaluation frame, retained even when an
    // operand is rejected so that a rejected disjoint cutter can be proven not to affect the result.
    internal IfcBoundingBox FirstBounds { get; set; } = IfcBoundingBox.Empty;
    internal IfcBoundingBox SecondBounds { get; set; } = IfcBoundingBox.Empty;
    // Import proved that the operands are separated even though one failed placement.
    internal bool SeparatedAfterPlacementRejection { get; set; }
    internal bool HasReducedOperands => SeparatedAfterPlacementRejection ||
        FirstBoolean?.HasReducedOperands == true || SecondBoolean?.HasReducedOperands == true;
    internal bool HasRequiredOperands()
    {
        if (SeparatedAfterPlacementRejection && Operator == IfcBooleanOperator.Intersection) return true;
        bool hasFirst = FirstBoolean?.HasRequiredOperands() ??
            (FirstMesh is not null || FirstSolid is not null || FirstRevolved is not null);
        return hasFirst && (SeparatedAfterPlacementRejection || (SecondBoolean?.HasRequiredOperands() ??
            (SecondMesh is not null || SecondSolid is not null || SecondRevolved is not null ||
             SecondHalfSpace is not null || SecondBoundedHalfSpace is not null)));
    }

    /// <summary>
    /// True if this represents an IFCBOOLEANCLIPPINGRESULT (difference with a half-space solid).
    /// </summary>
    public bool IsClippingResult => Operator == IfcBooleanOperator.Difference
        && SecondHalfSpace is not null && (FirstSolid is not null || FirstRevolved is not null
            || FirstBoolean?.IsClippingResult == true);

    public IfcBooleanResult() { }

    public IfcBooleanResult(
        IfcExtrudedAreaSolid solid,
        IfcHalfSpaceSolid halfSpace,
        IfcBooleanOperator op = IfcBooleanOperator.Difference)
    {
        FirstSolid = solid;
        SecondHalfSpace = halfSpace;
        Operator = op;
    }

    public IfcBooleanResult(
        IfcMesh mesh,
        IfcHalfSpaceSolid halfSpace,
        IfcBooleanOperator op = IfcBooleanOperator.Difference)
    {
        FirstMesh = mesh;
        SecondHalfSpace = halfSpace;
        Operator = op;
    }

    // A moved copy of the whole tree: merged models share the operands of their sources.
    internal IfcBooleanResult Translated(IfcVector3 offset)
    {
        var translation = IfcTransform.Translation(offset);
        var moved = (IfcBooleanResult)MemberwiseClone();
        moved.FirstMesh = Move(FirstMesh);
        moved.SecondMesh = Move(SecondMesh);
        moved.FirstEvaluationMesh = Move(FirstEvaluationMesh);
        moved.SecondEvaluationMesh = Move(SecondEvaluationMesh);
        moved.FirstSolid = FirstSolid?.Translated(offset);
        moved.SecondSolid = SecondSolid?.Translated(offset);
        moved.FirstRevolved = FirstRevolved?.Translated(offset);
        moved.SecondRevolved = SecondRevolved?.Translated(offset);
        moved.FirstBoolean = FirstBoolean?.Translated(offset);
        moved.SecondBoolean = SecondBoolean?.Translated(offset);
        if (SecondHalfSpace is { } halfSpace)
            moved.SecondHalfSpace = new IfcHalfSpaceSolid(new IfcPlane
            {
                Location = halfSpace.BaseSurface.Location + offset, Normal = halfSpace.BaseSurface.Normal,
            }, halfSpace.AgreementFlag);
        if (SecondBoundedHalfSpace is { } bounded)
        {
            moved.SecondBoundedHalfSpace = new IfcPolygonalBoundedHalfSpace(bounded.HalfSpace, bounded.Position, bounded.Boundary);
            moved.SecondBoundedHalfSpace.Place(translation);
        }
        return moved;

        IfcMesh? Move(IfcMesh? mesh) => mesh is null ? null : translation.ApplyTo(mesh);
    }

    /// <summary>
    /// Computes the resulting triangulated 3D mesh by applying the Boolean operation.
    /// </summary>
    /// <remarks>
    /// Closed operands are combined into a closed mesh, and half-space clips are capped. When the first operand is not
    /// closed, a half-space clip falls back to cutting its triangles without a cap. A union with a half-space, and any
    /// other operation that cannot be evaluated, returns the first operand unchanged.
    /// </remarks>
    public IfcMesh ToMesh(string meshName = "BooleanResult") => ToMesh(meshName, null, null);

    /// <param name="meshName">The name of the resulting mesh.</param>
    /// <param name="chargeVertices">Called with the number of vertices each step creates.</param>
    /// <param name="reportUnevaluated">Called with a description of each operation in the tree that is not applied.</param>
    /// <param name="preferWritableSweeps">Use retained writable sweeps before their display meshes, as IFC export does,
    /// starting with 64 segments around a full turn.</param>
    internal IfcMesh ToMesh(string meshName, Action<int>? chargeVertices, Action<string>? reportUnevaluated,
        bool preferWritableSweeps = false)
    {
        var firstEvaluation = FirstEvaluationMesh;
        var secondEvaluation = SecondEvaluationMesh;
        FirstEvaluationMesh = null;
        SecondEvaluationMesh = null;
        if (SeparatedAfterPlacementRejection && Operator == IfcBooleanOperator.Intersection)
            return IfcMesh.Create(0, meshName, [], []);
        var baseMesh = OperandMesh(firstEvaluation, FirstMesh, FirstSolid, FirstRevolved, FirstBoolean);
        if (baseMesh is null)
        {
            return IfcMesh.Create(0, meshName, Array.Empty<IfcVector3>(), Array.Empty<int>());
        }

        if (SeparatedAfterPlacementRejection && Operator == IfcBooleanOperator.Difference)
            return baseMesh;
        string label = SourceId is int id ? $"Boolean #{id}" : "Boolean";
        var halfSpace = SecondHalfSpace ?? SecondBoundedHalfSpace?.HalfSpace;
        if (halfSpace is not null)
        {
            if (Operator == IfcBooleanOperator.Union)
            {
                reportUnevaluated?.Invoke($"{label}: Union with a half-space is not evaluated in the mesh.");
                return baseMesh;
            }

            var body = baseMesh.Vertices.Count == 0
                ? null
                : IfcHalfSpaceBody.Build(halfSpace, SecondBoundedHalfSpace, IfcBoundingBox.FromPoints(baseMesh.Vertices));
            if (body is not null && IfcMeshBoolean.Combine(baseMesh, body, Operator) is { } clipped)
            {
                return Charged(clipped);
            }
            if (SecondBoundedHalfSpace is null)
            {
                return ClipMeshByHalfSpace(baseMesh, halfSpace, Operator == IfcBooleanOperator.Intersection, meshName, chargeVertices);
            }

            reportUnevaluated?.Invoke($"{label}: {Operator} with a polygonal bounded half-space is not evaluated in the mesh "
                + "(the first operand is not a closed mesh, or the boundary is degenerate).");
            return baseMesh;
        }

        var second = OperandMesh(secondEvaluation, SecondMesh, SecondSolid, SecondRevolved, SecondBoolean);
        if (second is null)
        {
            // A missing second operand is reported when it is read.
            return baseMesh;
        }

        if (preferWritableSweeps && Operator == IfcBooleanOperator.Difference &&
            FirstSolid is { Profile: IfcCircleProfileDef circle } cylinder && second.TriangleCount > 0)
        {
            if (CutCylinder(cylinder, circle, baseMesh, second) is { } cut) return Charged(cut);
            reportUnevaluated?.Invoke($"{label}: the cylinder tessellation cannot resolve the cut within the evaluation or refinement limit.");
            return baseMesh;
        }
        if (IfcMeshBoolean.Combine(baseMesh, second, Operator) is { } combined)
        {
            return Charged(combined);
        }

        reportUnevaluated?.Invoke($"{label}: {Operator} with this second operand is not evaluated in the mesh "
            + "(an operand is not a closed mesh, or the operation exceeds the work limit).");
        return baseMesh;

        IfcMesh? OperandMesh(IfcMesh? evaluation, IfcMesh? mesh, IfcExtrudedAreaSolid? solid,
            IfcRevolvedAreaSolid? revolution, IfcBooleanResult? nested)
        {
            if (preferWritableSweeps)
            {
                if (solid is not null) return solid.ToMesh(ConversionSweepSegments);
                if (revolution is not null && IfcModel.CanWriteRevolution(revolution))
                    return revolution.ToMesh(ConversionSweepSegments, ConversionSweepSegments);
            }
            return evaluation ?? mesh ?? solid?.ToMesh() ?? revolution?.ToMesh()
                ?? nested?.ToMesh(meshName, chargeVertices, reportUnevaluated, preferWritableSweeps);
        }

        IfcMesh Charged(IfcMesh mesh)
        {
            chargeVertices?.Invoke(mesh.Vertices.Count);
            return IfcMesh.Create(0, meshName, mesh.Vertices, mesh.Indices);
        }
    }

    private static IfcMesh? CutCylinder(IfcExtrudedAreaSolid cylinder, IfcCircleProfileDef circle,
        IfcMesh host, IfcMesh cutter)
    {
        double radius = circle.Radius;
        if (!(radius > 0) || !double.IsFinite(radius) || host.TriangleCount == 0) return null;
        var frame = cylinder.GetProfileFrame();
        var centre = frame.Apply(new(circle.Position.X, circle.Position.Y, 0));
        var bounds = IfcBoundingBox.Empty;
        double farthest = 0;
        foreach (var vertex in cutter.Vertices)
        {
            var offset = vertex - centre;
            var point = new IfcVector3(IfcVector3.Dot(offset, frame.X), IfcVector3.Dot(offset, frame.Y),
                IfcVector3.Dot(offset, frame.Z));
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z)) return null;
            var (min, max) = bounds;
            bounds = new(new(Math.Min(min.X, point.X), Math.Min(min.Y, point.Y), Math.Min(min.Z, point.Z)),
                new(Math.Max(max.X, point.X), Math.Max(max.Y, point.Y), Math.Max(max.Z, point.Z)));
            farthest = Math.Max(farthest, double.Hypot(point.X, point.Y));
        }

        double margin = Math.ScaleB(Math.Max(radius, farthest), -45);
        static double NearAxis(double min, double max) => min > 0 ? min : max < 0 ? -max : 0;
        // A gap to the analytic cylinder is a true no-op, unlike a gap only to its chords.
        if (bounds.Max.Z < -margin || bounds.Min.Z > cylinder.Depth + margin ||
            double.Hypot(NearAxis(bounds.Min.X, bounds.Max.X), NearAxis(bounds.Min.Y, bounds.Max.Y)) > radius + margin)
            return host;

        bool inside = farthest < radius - margin;
        if (!inside)
        {
            // The projected box can overlap the circle when an oblique cutter is wholly
            // outside it. Try a separating radial plane using the cutter's actual vertices.
            var middle = bounds.Center;
            double radial = double.Hypot(middle.X, middle.Y);
            if (radial > radius)
            {
                var normal = frame.X * (middle.X / radial) + frame.Y * (middle.Y / radial);
                if (cutter.Vertices.All(p => IfcVector3.Dot(p - centre, normal) > radius + margin)) return host;
            }
        }
        for (int segments = ConversionSweepSegments; segments <= MaxCylinderCutSegments; segments *= 2)
        {
            // An internal cutter must stay inside the polygon, or the cut can disappear or
            // open to the outside. Its inradius gives a bound independent of angular phase.
            if (inside && farthest >= radius * Math.Cos(Math.PI / segments) - margin) continue;
            var candidate = segments == ConversionSweepSegments ? host : cylinder.ToMesh(segments);
            // For a cutter across the boundary, require actual overlap rather than letting
            // an empty mesh intersection turn the difference silently into a no-op.
            if (inside || IfcMeshBoolean.Combine(candidate, cutter, IfcBooleanOperator.Intersection) is { TriangleCount: > 0 })
                return IfcMeshBoolean.Combine(candidate, cutter, IfcBooleanOperator.Difference);
        }
        return null;
    }

    private static IfcMesh ClipMeshByHalfSpace(
        IfcMesh input, IfcHalfSpaceSolid halfSpace, bool keepHalfSpace, string meshName, Action<int>? chargeVertices)
    {
        var plane = halfSpace.BaseSurface;
        var normal = plane.Normal.Normalized();
        // IFC AgreementFlag=true places the material opposite the normal.
        if (halfSpace.AgreementFlag == keepHalfSpace) normal = -normal;

        // Plane equation: N . X + d = 0
        double planeD = -IfcVector3.Dot(normal, plane.Location);

        var outVertices = new List<IfcVector3>();
        var outIndices = new List<int>();

        var inVerts = input.Vertices;
        var inIndices = input.Indices;

        for (int i = 0; i + 2 < inIndices.Count; i += 3)
        {
            int idx0 = inIndices[i];
            int idx1 = inIndices[i + 1];
            int idx2 = inIndices[i + 2];
            if (idx0 >= inVerts.Count || idx1 >= inVerts.Count || idx2 >= inVerts.Count) continue;

            var p0 = inVerts[idx0];
            var p1 = inVerts[idx1];
            var p2 = inVerts[idx2];

            double d0 = IfcVector3.Dot(normal, p0) + planeD;
            double d1 = IfcVector3.Dot(normal, p1) + planeD;
            double d2 = IfcVector3.Dot(normal, p2) + planeD;

            bool in0 = d0 >= -1e-7;
            bool in1 = d1 >= -1e-7;
            bool in2 = d2 >= -1e-7;

            int insideCount = (in0 ? 1 : 0) + (in1 ? 1 : 0) + (in2 ? 1 : 0);

            if (insideCount == 3)
            {
                // Entire triangle inside
                EmitTriangle(p0, p1, p2);
            }
            else if (insideCount == 0)
            {
                // Entire triangle clipped out
                continue;
            }
            else if (insideCount == 1)
            {
                // 1 vertex inside: single smaller triangle
                IfcVector3 vIn, vOut1, vOut2;
                double dIn, dOut1, dOut2;

                if (in0)
                {
                    vIn = p0; dIn = d0;
                    vOut1 = p1; dOut1 = d1;
                    vOut2 = p2; dOut2 = d2;
                }
                else if (in1)
                {
                    vIn = p1; dIn = d1;
                    vOut1 = p2; dOut1 = d2;
                    vOut2 = p0; dOut2 = d0;
                }
                else
                {
                    vIn = p2; dIn = d2;
                    vOut1 = p0; dOut1 = d0;
                    vOut2 = p1; dOut2 = d1;
                }

                var i1 = IntersectSegment(vIn, vOut1, dIn, dOut1);
                var i2 = IntersectSegment(vIn, vOut2, dIn, dOut2);

                EmitTriangle(vIn, i1, i2);
            }
            else // insideCount == 2
            {
                // 2 vertices inside: quad split into 2 triangles
                IfcVector3 vOut, vIn1, vIn2;
                double dOut, dIn1, dIn2;

                if (!in0)
                {
                    vOut = p0; dOut = d0;
                    vIn1 = p1; dIn1 = d1;
                    vIn2 = p2; dIn2 = d2;
                }
                else if (!in1)
                {
                    vOut = p1; dOut = d1;
                    vIn1 = p2; dIn1 = d2;
                    vIn2 = p0; dIn2 = d0;
                }
                else
                {
                    vOut = p2; dOut = d2;
                    vIn1 = p0; dIn1 = d0;
                    vIn2 = p1; dIn2 = d1;
                }

                var i1 = IntersectSegment(vIn1, vOut, dIn1, dOut);
                var i2 = IntersectSegment(vIn2, vOut, dIn2, dOut);

                EmitTriangle(vIn1, i1, i2);
                EmitTriangle(vIn1, i2, vIn2);
            }
        }

        return IfcMesh.Create(0, meshName, outVertices, outIndices);

        void EmitTriangle(IfcVector3 a, IfcVector3 b, IfcVector3 c)
        {
            chargeVertices?.Invoke(3);
            AddTriangle(outVertices, outIndices, a, b, c);
        }
    }

    private static IfcVector3 IntersectSegment(in IfcVector3 a, in IfcVector3 b, double da, double db)
    {
        double diff = da - db;
        if (Math.Abs(diff) < 1e-12) return (a + b) * 0.5;
        double t = da / diff;
        return a + (b - a) * t;
    }

    private static void AddTriangle(
        List<IfcVector3> vertices,
        List<int> indices,
        in IfcVector3 p0, in IfcVector3 p1, in IfcVector3 p2)
    {
        int baseIdx = vertices.Count;
        vertices.Add(p0);
        vertices.Add(p1);
        vertices.Add(p2);
        indices.Add(baseIdx);
        indices.Add(baseIdx + 1);
        indices.Add(baseIdx + 2);
    }
}
