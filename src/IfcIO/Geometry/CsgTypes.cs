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
public sealed partial class IfcBooleanResult
{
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
    // An approximation of a curved sweep is not an operand authored as planar faces.
    internal IfcMesh? FirstBakedSweep { get; set; }
    internal IfcMesh? SecondBakedSweep { get; set; }
    // An operand could not be read, so the tree does not describe the whole body.
    internal bool LostOperandsOnImport { get; set; }
    // The ordinary half-space reader can substitute a default for a malformed plane placement.
    internal bool HasValidHalfSpaceSource { get; set; } = true;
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
    /// True when this operation and every nested operation have well-formed source operands, so an evaluated empty
    /// result can be relied on rather than being a remnant of a malformed cutter or a missing operand.
    /// </summary>
    private bool HasValidSourceOperands(Dictionary<IfcBooleanResult, bool> validated)
    {
        if (validated.TryGetValue(this, out bool valid)) return valid;
        // Check presence at this node; each nested node will check its own operands and cutter.
        valid = !LostOperandsOnImport && HasValidHalfSpaceSource
            && (SeparatedAfterPlacementRejection && Operator == IfcBooleanOperator.Intersection
                || (FirstBoolean is not null || FirstMesh is not null || FirstSolid is not null || FirstRevolved is not null)
                && (SeparatedAfterPlacementRejection || SecondBoolean is not null || SecondMesh is not null
                    || SecondSolid is not null || SecondRevolved is not null || SecondHalfSpace is not null
                    || SecondBoundedHalfSpace is not null))
            && (FirstBoolean is null || FirstBoolean.HasValidSourceOperands(validated))
            && (SecondBoolean is null || SecondBoolean.HasValidSourceOperands(validated))
            && (SecondBoundedHalfSpace is not { } bounded || IfcHalfSpaceBody.IsValidBoundedCutter(bounded));
        validated.Add(this, valid);
        return valid;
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
    // A null result means an operand cannot be written reliably at the new position.
    internal IfcBooleanResult? Translated(IfcVector3 offset)
    {
        var translation = IfcTransform.Translation(offset);
        var moved = (IfcBooleanResult)MemberwiseClone();
        moved.FirstMesh = Move(FirstMesh);
        moved.SecondMesh = Move(SecondMesh);
        moved.FirstBakedSweep = ReferenceEquals(FirstBakedSweep, FirstMesh) ? moved.FirstMesh : null;
        moved.SecondBakedSweep = ReferenceEquals(SecondBakedSweep, SecondMesh) ? moved.SecondMesh : null;
        moved.FirstEvaluationMesh = Move(FirstEvaluationMesh);
        moved.SecondEvaluationMesh = Move(SecondEvaluationMesh);
        moved.FirstSolid = FirstSolid?.Translated(offset);
        moved.SecondSolid = SecondSolid?.Translated(offset);
        moved.FirstRevolved = FirstRevolved?.Translated(offset);
        moved.SecondRevolved = SecondRevolved?.Translated(offset);
        moved.FirstBoolean = FirstBoolean?.Translated(offset);
        moved.SecondBoolean = SecondBoolean?.Translated(offset);
        if ((FirstBoolean is not null && moved.FirstBoolean is null) ||
            (SecondBoolean is not null && moved.SecondBoolean is null) ||
            !PreservesOperand(FirstSolid, moved.FirstSolid, FirstRevolved, moved.FirstRevolved, FirstMesh, moved.FirstMesh) ||
            (SecondHalfSpace is null && SecondBoundedHalfSpace is null &&
             !PreservesOperand(SecondSolid, moved.SecondSolid, SecondRevolved, moved.SecondRevolved, SecondMesh, moved.SecondMesh)))
            return null;

        if (SecondHalfSpace is { } halfSpace)
        {
            moved.SecondHalfSpace = new IfcHalfSpaceSolid(new IfcPlane
            {
                Location = halfSpace.BaseSurface.Location + offset, Normal = halfSpace.BaseSurface.Normal,
            }, halfSpace.AgreementFlag);
            if (!PreservesHalfSpaceSides(moved)) return null;
        }
        if (SecondBoundedHalfSpace is { } bounded)
        {
            moved.SecondBoundedHalfSpace = new IfcPolygonalBoundedHalfSpace(bounded.HalfSpace, bounded.Position, bounded.Boundary)
            {
                HasClosed2DSource = bounded.HasClosed2DSource,
                HasValidSourceFrame = bounded.HasValidSourceFrame,
            };
            moved.SecondBoundedHalfSpace.Place(translation);
        }
        return moved;

        IfcMesh? Move(IfcMesh? mesh) => mesh is null ? null : translation.ApplyTo(mesh);

        bool PreservesOperand(IfcExtrudedAreaSolid? solid, IfcExtrudedAreaSolid? movedSolid,
            IfcRevolvedAreaSolid? revolution, IfcRevolvedAreaSolid? movedRevolution, IfcMesh? mesh, IfcMesh? movedMesh)
        {
            // Check the representation that the Boolean writer will select.
            if (solid is not null)
                return IfcGeometryScaling.PreservesTranslatedExtrusion(solid, movedSolid!, translation, IfcGeometryScaling.BaseProfileSegments, out _);
            if (revolution is not null && IfcModel.CanWriteRevolution(revolution))
                return IfcGeometryScaling.PreservesTranslatedRevolution(revolution, movedRevolution!, offset);
            return mesh is null || IfcGeometryScaling.PreservesTranslatedSolidMesh(mesh, movedMesh!, offset);
        }
    }

    internal IfcMesh? EvaluateForOffset(string meshName, Action<string> reportUnevaluated)
    {
        // Closure of the preview cannot prove that a curved cut was made: the
        // tessellated host can miss a cutter that intersects the analytic solid.
        // Still allow a simple, provably disjoint operation (for example a
        // stationary-edge sector with a remote cutter that removes nothing).
        if (HasCurvedOperand && (FirstBoolean is not null || SecondBoolean is not null ||
            FirstBakedSweep is not null || SecondBakedSweep is not null ||
            FirstEvaluationMesh is not null || SecondEvaluationMesh is not null ||
            SecondHalfSpace is not null || SecondBoundedHalfSpace is not null ||
            !IfcModel.AreSeparated(OperandBounds(FirstSolid, FirstRevolved, FirstMesh),
                OperandBounds(SecondSolid, SecondRevolved, SecondMesh), IfcVector3.Zero)))
            return null;

        return ToMesh(meshName, null, reportUnevaluated, consumeEvaluationMeshes: false, useWrittenOperands: true);

        static IfcBoundingBox OperandBounds(IfcExtrudedAreaSolid? extrusion, IfcRevolvedAreaSolid? revolution, IfcMesh? mesh)
        {
            if (mesh is not null)
                return extrusion is null && revolution is null ? mesh.BoundingBox : IfcBoundingBox.Empty;
            if (extrusion is not null)
                return revolution is null && HasStraightProfile(extrusion.Profile)
                    ? extrusion.ToMesh().BoundingBox : IfcBoundingBox.Empty;
            if (revolution is null || revolution.Profile is not (IfcRectangleProfileDef or IfcArbitraryClosedProfileDef))
                return IfcBoundingBox.Empty;

            // Use the whole swept envelope, not the box of sampled rings. Rotation
            // around a line keeps every profile point within a sphere about its axis point.
            var relative = revolution.Position - revolution.Axis.Location;
            double radius = 0;
            foreach (var p in revolution.Profile.GetBoundaryPoints())
                radius = Math.Max(radius, Math.Abs(p.X) + Math.Abs(p.Y));
            radius += Math.Abs(relative.X) + Math.Abs(relative.Y) + Math.Abs(relative.Z);
            if (!(radius > 0) || !double.IsFinite(radius)) return IfcBoundingBox.Empty;
            var extent = new IfcVector3(radius, radius, radius);
            return new IfcBoundingBox(revolution.Axis.Location - extent, revolution.Axis.Location + extent);
        }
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
    /// <param name="consumeEvaluationMeshes">False to leave the meshes that import kept for the first evaluation.</param>
    /// <param name="useWrittenOperands">Evaluate the geometry selected for export instead of imported display meshes.</param>
    /// <param name="allowEmptyBoundedClip">True when import can write the evaluated mesh rather than the bounded Boolean tree.</param>
    internal IfcMesh ToMesh(string meshName, Action<int>? chargeVertices, Action<string>? reportUnevaluated,
        bool consumeEvaluationMeshes = true, bool useWrittenOperands = false, bool allowEmptyBoundedClip = false)
    {
        // Source validation is only needed for empty clips. Keep its memo local to this evaluation.
        Dictionary<IfcBooleanResult, bool>? validated = null;
        return EvaluateMesh(meshName, chargeVertices, reportUnevaluated, consumeEvaluationMeshes,
            useWrittenOperands, allowEmptyBoundedClip, ref validated);
    }

    private IfcMesh EvaluateMesh(string meshName, Action<int>? chargeVertices, Action<string>? reportUnevaluated,
        bool consumeEvaluationMeshes, bool useWrittenOperands, bool allowEmptyBoundedClip,
        ref Dictionary<IfcBooleanResult, bool>? validated)
    {
        var firstEvaluation = FirstEvaluationMesh;
        var secondEvaluation = SecondEvaluationMesh;
        if (consumeEvaluationMeshes)
        {
            FirstEvaluationMesh = null;
            SecondEvaluationMesh = null;
        }
        if (SeparatedAfterPlacementRejection && Operator == IfcBooleanOperator.Intersection)
            return IfcMesh.Create(0, meshName, [], []);
        var baseMesh = useWrittenOperands ? FirstWrittenMesh(meshName, chargeVertices, reportUnevaluated)
            : firstEvaluation ?? FirstMesh ?? FirstSolid?.ToMesh() ?? FirstRevolved?.ToMesh()
                ?? FirstBoolean?.EvaluateMesh(meshName, chargeVertices, reportUnevaluated, consumeEvaluationMeshes,
                    useWrittenOperands, allowEmptyBoundedClip, ref validated);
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

            // Only the evaluated-mesh export path can preserve a result with a bounded cutter.
            // Validate the cutter itself even when there is no volume left to cut.
            if (allowEmptyBoundedClip && baseMesh.TriangleCount == 0 &&
                FirstBoolean is not null && SecondBoundedHalfSpace is not null &&
                HasValidSourceOperands(validated ??= new()))
                return baseMesh;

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

        var second = useWrittenOperands ? WrittenMesh(SecondSolid, SecondRevolved, SecondMesh, SecondBoolean,
            meshName, chargeVertices, reportUnevaluated)
            : secondEvaluation ?? SecondMesh ?? SecondSolid?.ToMesh() ?? SecondRevolved?.ToMesh()
                ?? SecondBoolean?.EvaluateMesh(meshName, chargeVertices, reportUnevaluated, consumeEvaluationMeshes,
                    useWrittenOperands, allowEmptyBoundedClip, ref validated);
        if (second is null)
        {
            // A missing second operand is reported when it is read.
            return baseMesh;
        }

        if (IfcMeshBoolean.Combine(baseMesh, second, Operator) is { } combined)
        {
            return Charged(combined);
        }

        reportUnevaluated?.Invoke($"{label}: {Operator} with this second operand is not evaluated in the mesh "
            + "(an operand is not a closed mesh, or the operation exceeds the work limit).");
        return baseMesh;

        IfcMesh Charged(IfcMesh mesh)
        {
            chargeVertices?.Invoke(mesh.Vertices.Count);
            return IfcMesh.Create(0, meshName, mesh.Vertices, mesh.Indices);
        }
    }

    private IfcMesh? FirstWrittenMesh(string name = "BooleanResult", Action<int>? charge = null, Action<string>? warn = null) =>
        WrittenMesh(FirstSolid, FirstRevolved, FirstMesh, FirstBoolean, name, charge, warn);

    private static IfcMesh? WrittenMesh(IfcExtrudedAreaSolid? solid, IfcRevolvedAreaSolid? revolution, IfcMesh? mesh,
        IfcBooleanResult? nested, string name, Action<int>? charge, Action<string>? warn)
    {
        if (solid is not null) return IfcGeometryScaling.ReopenExtrusionMesh(solid, IfcGeometryScaling.BaseProfileSegments);
        if (revolution is not null && IfcModel.CanWriteRevolution(revolution)) return IfcGeometryScaling.ReopenRevolution(revolution).ToMesh();
        return mesh ?? revolution?.ToMesh() ?? nested?.ToMesh(name, charge, warn, consumeEvaluationMeshes: false, useWrittenOperands: true);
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
