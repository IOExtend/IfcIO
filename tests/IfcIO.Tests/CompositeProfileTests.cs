using System.Text.RegularExpressions;
using IfcIO.Geometry;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class CompositeProfileTests
{
    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ExtrudedRectangles_KeepIndependentCapsThroughRoundTrip(IfcSchema schema)
    {
        var model = Read(CreateStep(schema));
        var mesh = AssertGeometry(model);
        string output = model.ToStepString();
        Assert.DoesNotContain("IFCCOMPOSITEPROFILEDEF", output);
        var reopened = AssertGeometry(Read(output));
        Assert.Equal(mesh.BoundingBox.Min, reopened.BoundingBox.Min);
        Assert.Equal(mesh.BoundingBox.Max, reopened.BoundingBox.Max);
    }

    [Theory]
    [InlineData("#900005,#900004")] // Recursive child.
    [InlineData("#900003,#999999")] // Missing child.
    [InlineData("#900003,#900001")] // Wrong kind of entity.
    [InlineData("#900003,#900003")] // Repeated child.
    [InlineData("#900003,#900004,$")] // Invalid aggregate member.
    public void InvalidChild_SkipsEntireSweep(string refs)
    {
        var model = Read(CreateStep(IfcSchema.Ifc4).Replace("#900003,#900004", refs, StringComparison.Ordinal));
        AssertSkipped(model);
    }

    [Theory]
    [InlineData("'B',#900012", "'B',#999999")] // Missing child placement.
    [InlineData("'B',#900012", "'B',#900002")] // Child placement refers to a point.
    [InlineData("IFCAXIS2PLACEMENT2D(#900002,#900010)", "IFCAXIS2PLACEMENT2D(#900002,#999999)")]
    [InlineData("#900002=IFCCARTESIANPOINT", "#900002=IFCDIRECTION")] // Wrong placement location type.
    [InlineData("#900008,#900009,3.", "#999999,#900009,3.")] // Missing sweep placement.
    [InlineData("#900008,#900009,3.", "#900008,#900006,3.")] // ExtrudedDirection refers to a point.
    public void InvalidPlacementOrDirectionReference_SkipsEntireSweep(string original, string replacement)
    {
        var model = Read(CreateStep(IfcSchema.Ifc4).Replace(original, replacement, StringComparison.Ordinal));

        AssertSkipped(model);
    }

    [Theory]
    [InlineData("'B',#900012", "'B',$")]
    [InlineData("#900008,#900009,3.", "$,#900009,3.")]
    public void Ifc2x3_OmittedRequiredPlacement_SkipsEntireSweep(string original, string replacement)
    {
        var model = Read(CreateStep(IfcSchema.Ifc2x3).Replace(original, replacement, StringComparison.Ordinal));

        AssertSkipped(model);
    }

    [Fact]
    public void Ifc4_ExplicitlyOmittedPlacementsUseTheDefaultFrame()
    {
        string step = CreateStep(IfcSchema.Ifc4)
            .Replace("'B',#900012", "'B',$", StringComparison.Ordinal)
            .Replace("#900008,#900009,3.", "$,#900009,3.", StringComparison.Ordinal);
        var model = Read(step);

        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        Assert.Equal(new IfcVector3(-4, -2, 0), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(1, 2, 3), mesh.BoundingBox.Max);
        Assert.Equal(36, IfcQuantityCalculator.ComputeMeshVolume(mesh), 9);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    public void Export_PreservesTheGapBetweenCloselySpacedComponents(IfcSchema schema, bool tessellate)
    {
        string step = CreateStep(schema)
            .Replace("'Model',3,1.E-05,", "'Model',3,1.E-09,", StringComparison.Ordinal)
            .Replace("(3.,1.)", "(0.0000004,1.)", StringComparison.Ordinal);
        var model = Read(step);
        model.UseTessellationInIfc4 = tessellate;
        var original = WorldYCoordinates(model);
        Assert.Equal(4, original.Length);
        Assert.InRange(original[2] - original[1], 3.99e-7, 4.01e-7);

        var reopened = Read(model.ToStepString());

        Assert.Empty(reopened.RepresentationImportWarnings);
        Assert.Equal(original, WorldYCoordinates(reopened));

        static double[] WorldYCoordinates(IfcModel source) =>
            Assert.IsType<IfcMesh>(Assert.Single(source.AllElements).Mesh)
                .Vertices.Select(vertex => vertex.Y).Distinct().Order().ToArray();
    }

    [Theory]
    [InlineData("(-1.,0.)")]
    [InlineData("(0.,0.)")]
    public void TouchingOrOverlappingChild_IsNotDoubleCounted(string position)
    {
        var model = Read(CreateStep(IfcSchema.Ifc4).Replace("(3.,1.)", position, StringComparison.Ordinal));
        AssertSkipped(model);
    }

    [Fact]
    public void AreaChildIsRequired()
    {
        var model = Read(CreateStep(IfcSchema.Ifc4).Replace(".AREA.,'B'", ".CURVE.,'B'", StringComparison.Ordinal));
        AssertSkipped(model);
    }

    [Fact]
    public void TinyNonzeroChildOffset_IsNotSnappedOnImport()
    {
        var model = Read(CreateStep(IfcSchema.Ifc4).Replace("(3.,1.)", "(3.0000000004,1.)", StringComparison.Ordinal));
        var original = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        Assert.Equal(35.0000000004, original.BoundingBox.Max.Y, 12);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, null)]
    [InlineData(IfcSchema.Ifc4, null)]
    [InlineData(IfcSchema.Ifc4, "$")]
    [InlineData(IfcSchema.Ifc4, "(IFCLINEINDEX((1,2,3)),IFCLINEINDEX((3,4,5,6,1)))")]
    public void ExtrudedPolygonalProfiles_PreserveConcavityAndVoids(IfcSchema schema, string? segments)
    {
        string step = CreateStep(schema);
        int id = 910000;
        var records = new List<string>();
        int Add(string value)
        {
            records.Add($"#{++id}={value};");
            return id;
        }

        int Loop(params (double X, double Y)[] points)
        {
            var ids = points.Select(p => Add(FormattableString.Invariant($"IFCCARTESIANPOINT(({p.X:R},{p.Y:R}))"))).ToArray();
            return Add($"IFCPOLYLINE(({string.Join(",", ids.Append(ids[0]).Select(i => $"#{i}"))}))");
        }

        int l;
        if (segments is null)
        {
            l = Loop((-4, -1), (-2, -1), (-2, 0), (-3, 0), (-3, 1), (-4, 1));
        }
        else
        {
            string closingPoint = segments == "$" ? ",(-4.,-1.)" : "";
            int points = Add($"IFCCARTESIANPOINTLIST2D(((-4.,-1.),(-2.,-1.),(-2.,0.),(-3.,0.),(-3.,1.),(-4.,1.){closingPoint}))");
            l = Add($"IFCINDEXEDPOLYCURVE(#{points},{segments},.F.)");
        }
        int outer = Loop((1, 0), (5, 0), (5, 2), (1, 2));
        int hole = Loop((2, 0.5), (3, 0.5), (3, 1.5), (2, 1.5));
        int a = Add($"IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,'L',#{l})");
        int b = Add($"IFCARBITRARYPROFILEDEFWITHVOIDS(.AREA.,'Ring',#{outer},(#{hole}))");
        step = step.Replace("#900003,#900004", $"#{a},#{b}", StringComparison.Ordinal);
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), string.Join("\n", records) + "\n");

        var model = Read(step);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        Assert.Empty(model.RepresentationImportWarnings);
        Assert.Equal(30, IfcQuantityCalculator.ComputeMeshVolume(mesh), 9);
        Assert.Equal(92, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh), 9);

        // The missing L quadrant and the ring void must both remain outside the capped surface.
        Assert.False(Covered(19.5, 27.5));
        Assert.False(Covered(19, 32.5));
        Assert.True(Covered(20.5, 27.5));
        Assert.True(Covered(19, 34));

        bool Covered(double x, double y)
        {
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[mesh.Indices[i]];
                var b = mesh.Vertices[mesh.Indices[i + 1]];
                var c = mesh.Vertices[mesh.Indices[i + 2]];
                if (a.Z != 4 || b.Z != 4 || c.Z != 4) continue;
                var p = new IfcVector3(x, y, 4);
                double e1 = IfcVector3.Cross(b - a, p - a).Z;
                double e2 = IfcVector3.Cross(c - b, p - b).Z;
                double e3 = IfcVector3.Cross(a - c, p - c).Z;
                if ((e1 >= 0 && e2 >= 0 && e3 >= 0) || (e1 <= 0 && e2 <= 0 && e3 <= 0)) return true;
            }
            return false;
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ExtrudedCircularProfiles_KeepSeparateClosedCapsAndBore(IfcSchema schema)
    {
        var model = Read(CircularStep(schema));
        var original = Check(model);
        var reopened = Check(Read(model.ToStepString()));
        Assert.Equal(original.BoundingBox.Min, reopened.BoundingBox.Min);
        Assert.Equal(original.BoundingBox.Max, reopened.BoundingBox.Max);

        static IfcMesh Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            // Circle r=1 and tube R=2, r=1.5, each extruded 3 units.
            const int segments = 128;
            double exactPolygonVolume = 3 * (1 + 4 - 2.25) * (segments / 2.0) * Math.Sin(Math.Tau / segments);
            Assert.Equal(exactPolygonVolume, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            Assert.Equal(new IfcVector3(17, 26, 4), mesh.BoundingBox.Min);
            Assert.Equal(new IfcVector3(21, 35, 7), mesh.BoundingBox.Max);

            Assert.True(Covered(20, 27));
            Assert.False(Covered(19, 33)); // Bore.
            Assert.True(Covered(19, 34.8));
            Assert.False(Covered(20, 29)); // Gap.

            var edges = new Dictionary<(int, int), int>();
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                Edge(a, b); Edge(b, c); Edge(c, a);
            }

            foreach (var (edge, count) in edges)
            {
                Assert.Equal(1, count);
                Assert.Equal(1, edges.GetValueOrDefault((edge.Item2, edge.Item1)));
            }
            return mesh;

            void Edge(int a, int b) => edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;

            bool Covered(double x, double y)
            {
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    var a = mesh.Vertices[mesh.Indices[i]];
                    var b = mesh.Vertices[mesh.Indices[i + 1]];
                    var c = mesh.Vertices[mesh.Indices[i + 2]];
                    if (a.Z != 4 || b.Z != 4 || c.Z != 4) continue;
                    var p = new IfcVector3(x, y, 4);
                    double e1 = IfcVector3.Cross(b - a, p - a).Z;
                    double e2 = IfcVector3.Cross(c - b, p - b).Z;
                    double e3 = IfcVector3.Cross(a - c, p - c).Z;
                    if ((e1 >= 0 && e2 >= 0 && e3 >= 0) || (e1 <= 0 && e2 <= 0 && e3 <= 0)) return true;
                }
                return false;
            }
        }
    }

    [Fact]
    public void RotatedCircleBounds_RejectTouchingTrueCirclesRatherThanTheirInscribedPolygons()
    {
        // The second section's true outer radius touches the first circle at x=-2.
        // Its tessellated circle is rotated by half a sample step, leaving an artificial gap.
        string step = CircularStep(IfcSchema.Ifc4)
            .Replace("(3.,1.)", "(0.,0.)", StringComparison.Ordinal)
            .Replace("IFCDIRECTION((0.,1.))", FormattableString.Invariant(
                $"IFCDIRECTION(({Math.Cos(Math.PI / 128):R},{Math.Sin(Math.PI / 128):R}))"), StringComparison.Ordinal);
        AssertSkipped(Read(step));
    }

    [Theory]
    [InlineData("IFCCIRCLEPROFILEDEF(.AREA.,'A',#900011,0.)")]
    [InlineData("IFCCIRCLEHOLLOWPROFILEDEF(.AREA.,'A',#900011,1.,1.)")]
    [InlineData("IFCCIRCLEPROFILEDEF(.AREA.,'A',#999999,1.)")]
    public void UnsupportedCircularChild_SkipsEntireSweep(string profile)
    {
        AssertSkipped(Read(CircularStep(IfcSchema.Ifc4).Replace(
            "IFCCIRCLEPROFILEDEF(.AREA.,'A',#900011,1.)", profile, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ExtrudedEllipseAndRectangle_KeepSeparateOrientedShells(IfcSchema schema)
    {
        var model = Read(EllipseStep(schema));
        var mesh = Check(model);
        var reopened = Check(Read(model.ToStepString()));
        Assert.Equal(mesh.BoundingBox.Min, reopened.BoundingBox.Min);
        Assert.Equal(mesh.BoundingBox.Max, reopened.BoundingBox.Max);

        static IfcMesh Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            const int segments = 128;
            double volume = 3 * (4 + 2 * (segments / 2.0) * Math.Sin(Math.Tau / segments));
            Assert.Equal(volume, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            Assert.InRange(mesh.BoundingBox.Min.X, 19 - Math.Sqrt(2.08), 19 - Math.Sqrt(2.08) + 0.001);
            Assert.Equal(26, mesh.BoundingBox.Min.Y);
            Assert.Equal(4, mesh.BoundingBox.Min.Z);
            Assert.Equal(21, mesh.BoundingBox.Max.X);
            Assert.InRange(mesh.BoundingBox.Max.Y, 33 + Math.Sqrt(2.92) - 0.001, 33 + Math.Sqrt(2.92));
            Assert.Equal(7, mesh.BoundingBox.Max.Z);

            var edges = new Dictionary<(int, int), int>();
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                var ys = new[] { mesh.Vertices[a].Y, mesh.Vertices[b].Y, mesh.Vertices[c].Y };
                Assert.True(ys.All(y => y <= 28) || ys.All(y => y > 31));
                Edge(a, b);
                Edge(b, c);
                Edge(c, a);
            }
            foreach (var (edge, count) in edges)
            {
                Assert.Equal(1, count);
                Assert.Equal(1, edges.GetValueOrDefault((edge.Item2, edge.Item1)));
            }
            return mesh;

            void Edge(int a, int b) => edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
        }
    }

    [Fact]
    public void EllipseSeparation_UsesTheTrueRotatedExtent()
    {
        // True ellipse overlaps the rectangle's bounding box by 0.00005, while its
        // inscribed 128-sided polygon falls short by about 0.000196.
        string step = EllipseStep(IfcSchema.Ifc4).Replace("(3.,1.)", FormattableString.Invariant(
            $"({-2 + Math.Sqrt(2.92) - 0.00005:R},0.)"), StringComparison.Ordinal);
        AssertSkipped(Read(step));
    }

    [Theory]
    [InlineData("IFCELLIPSEPROFILEDEF(.AREA.,'B',#900012,0.,1.)")]
    [InlineData("IFCELLIPSEPROFILEDEF(.AREA.,'B',#900012,2.,-1.)")]
    [InlineData("IFCELLIPSEPROFILEDEF(.AREA.,'B',#999999,2.,1.)")]
    public void InvalidEllipse_SkipsTheWholeComposite(string profile)
    {
        AssertSkipped(Read(EllipseStep(IfcSchema.Ifc4).Replace(
            "IFCELLIPSEPROFILEDEF(.AREA.,'B',#900012,2.,1.)", profile, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ExtrudedTrapeziumAndRectangle_PreserveTheOffsetAndRotation(IfcSchema schema)
    {
        var model = Read(TrapeziumStep(schema));
        Check(model);
        Check(Read(model.ToStepString()));

        static void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            Assert.Equal(16, mesh.Vertices.Count);
            Assert.Equal(24, mesh.TriangleCount);
            Assert.Equal(78, IfcQuantityCalculator.ComputeMeshVolume(mesh), 9);

            // A shifted trapezium (8, 3, 4, -2) placed at (3,1), rotated 90°
            // in the profile plane, then rotated 90° and translated in the solid frame.
            IfcVector3[] bottom = [new(22, 35, 4), new(14, 35, 4), new(21, 31, 4), new(24, 31, 4)];
            foreach (var p in bottom)
            {
                Assert.Contains(mesh.Vertices, v => (v - p).Length < 1e-9);
                Assert.Contains(mesh.Vertices, v => (v - (p + new IfcVector3(0, 0, 3))).Length < 1e-9);
            }

            var edges = new Dictionary<(int, int), int>();
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                var ys = new[] { mesh.Vertices[a].Y, mesh.Vertices[b].Y, mesh.Vertices[c].Y };
                Assert.True(ys.All(y => y <= 28) || ys.All(y => y >= 31 - 1e-9));
                Edge(a, b);
                Edge(b, c);
                Edge(c, a);
            }
            foreach (var (edge, count) in edges)
            {
                Assert.Equal(1, count);
                Assert.Equal(1, edges.GetValueOrDefault((edge.Item2, edge.Item1)));
            }
            void Edge(int a, int b) => edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
        }
    }

    [Theory]
    [InlineData("IFCTRAPEZIUMPROFILEDEF(.AREA.,'B',#900012,8.,0.,4.,-2.)")]
    [InlineData("IFCTRAPEZIUMPROFILEDEF(.AREA.,'B',#900012,8.,3.,4.,$)")]
    [InlineData("IFCTRAPEZIUMPROFILEDEF(.AREA.,'B',#999999,8.,3.,4.,-2.)")]
    public void InvalidTrapezium_SkipsWholeComposite(string profile)
    {
        AssertSkipped(Read(TrapeziumStep(IfcSchema.Ifc4).Replace(
            "IFCTRAPEZIUMPROFILEDEF(.AREA.,'B',#900012,8.,3.,4.,-2.)", profile, StringComparison.Ordinal)));
    }

    [Fact]
    public void TouchingTrapezium_IsNotImportedAsAnotherCappedSolid()
    {
        // Move its left bound to the right bound of the first rectangle, x=-2.
        AssertSkipped(Read(TrapeziumStep(IfcSchema.Ifc4).Replace("(3.,1.)", "(0.,1.)", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ExtrudedRoundedRectangleAndRectangle_KeepSeparateOrientedShells(IfcSchema schema)
    {
        var model = Read(RoundedRectangleStep(schema));
        Check(model);
        Check(Read(model.ToStepString()));

        static void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            double volume = 3 * (4 + 8 - 1 + 16 * Math.Sin(Math.Tau / 128));
            Assert.Equal(volume, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            Assert.InRange(mesh.BoundingBox.Min.X, 17.2, 17.201);
            Assert.Equal(26, mesh.BoundingBox.Min.Y);
            Assert.Equal(4, mesh.BoundingBox.Min.Z);
            Assert.Equal(21, mesh.BoundingBox.Max.X);
            Assert.InRange(mesh.BoundingBox.Max.Y, 34.999, 35);
            Assert.Equal(7, mesh.BoundingBox.Max.Z);
            var edges = new Dictionary<(int, int), int>();
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                var ys = new[] { mesh.Vertices[a].Y, mesh.Vertices[b].Y, mesh.Vertices[c].Y };
                Assert.True(ys.All(y => y <= 28) || ys.All(y => y >= 31 - 1e-9));
                Edge(a, b);
                Edge(b, c);
                Edge(c, a);
            }
            foreach (var (edge, count) in edges)
            {
                Assert.Equal(1, count);
                Assert.Equal(1, edges.GetValueOrDefault((edge.Item2, edge.Item1)));
            }

            void Edge(int a, int b) => edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
        }
    }

    [Fact]
    public void RoundedRectangleSeparation_UsesTheTrueRotatedExtent()
    {
        // True bounds overlap by 1e-6; the rotated polygon underestimates the corner arc.
        AssertSkipped(Read(RoundedRectangleStep(IfcSchema.Ifc4).Replace("(3.,1.)", "(-0.000001,0.)",
            StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("IFCROUNDEDRECTANGLEPROFILEDEF(.AREA.,'B',#900012,4.,2.,0.)")]
    [InlineData("IFCROUNDEDRECTANGLEPROFILEDEF(.AREA.,'B',#900012,4.,2.,1.1)")]
    [InlineData("IFCROUNDEDRECTANGLEPROFILEDEF(.AREA.,'B',#999999,4.,2.,0.5)")]
    public void InvalidRoundedRectangle_SkipsTheWholeComposite(string profile)
    {
        AssertSkipped(Read(RoundedRectangleStep(IfcSchema.Ifc4).Replace(
            "IFCROUNDEDRECTANGLEPROFILEDEF(.AREA.,'B',#900012,4.,2.,0.5)", profile, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void ExtrudedHollowRectangleAndRectangle_PreserveBoreAndSeparateCaps(IfcSchema schema, bool fillets)
    {
        var model = Read(HollowRectangleStep(schema, fillets));
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            double cornerLoss = fillets ? (4 - 64 * Math.Sin(Math.Tau / 128)) * (0.25 - 0.0625) : 0;
            Assert.Equal(3 * (4 + 8 - 5.25 - cornerLoss), IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            Assert.InRange(mesh.BoundingBox.Min.X, fillets ? 17.199999 : 16.999999, fillets ? 17.201 : 17.000001);
            Assert.Equal(26, mesh.BoundingBox.Min.Y);
            Assert.Equal(4, mesh.BoundingBox.Min.Z);
            Assert.Equal(21, mesh.BoundingBox.Max.X);
            Assert.InRange(mesh.BoundingBox.Max.Y, fillets ? 34.999 : 35.199999, fillets ? 35.000001 : 35.200001);
            Assert.Equal(7, mesh.BoundingBox.Max.Z);
            foreach (double z in new[] { 4d, 7d })
            {
                Assert.True(Covered(20, 27, z));
                Assert.False(Covered(19, 33, z)); // Bore centre.
                Assert.True(Covered(18.3, 32.475, z)); // Wall at local (0, 0.875).
                Assert.False(Covered(20, 29, z)); // Gap between sections.
            }

            var edges = new Dictionary<(int, int), int>();
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                var ys = new[] { mesh.Vertices[a].Y, mesh.Vertices[b].Y, mesh.Vertices[c].Y };
                Assert.True(ys.All(y => y <= 28) || ys.All(y => y > 30));
                Edge(a, b); Edge(b, c); Edge(c, a);
            }
            foreach (var (edge, count) in edges)
            {
                Assert.Equal(1, count);
                Assert.Equal(1, edges.GetValueOrDefault((edge.Item2, edge.Item1)));
            }

            void Edge(int a, int b) => edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
            bool Covered(double x, double y, double z)
            {
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    var a = mesh.Vertices[mesh.Indices[i]];
                    var b = mesh.Vertices[mesh.Indices[i + 1]];
                    var c = mesh.Vertices[mesh.Indices[i + 2]];
                    if (a.Z != z || b.Z != z || c.Z != z) continue;
                    var p = new IfcVector3(x, y, z);
                    double e1 = IfcVector3.Cross(b - a, p - a).Z;
                    double e2 = IfcVector3.Cross(c - b, p - b).Z;
                    double e3 = IfcVector3.Cross(a - c, p - c).Z;
                    if ((e1 >= 0 && e2 >= 0 && e3 >= 0) || (e1 <= 0 && e2 <= 0 && e3 <= 0)) return true;
                }
                return false;
            }
        }
    }

    [Fact]
    public void HollowRectangleSeparation_UsesTrueRoundedOuterBounds()
    {
        AssertSkipped(Read(HollowRectangleStep(IfcSchema.Ifc4, true).Replace("(3.,1.)", "(-0.000001,0.)",
            StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,'B',#900012,4.,2.,1.,$,$)")]
    [InlineData("IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,'B',#900012,4.,2.,0.25,0.8,0.5)")]
    [InlineData("IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,'B',#999999,4.,2.,0.25,0.25,0.5)")]
    public void InvalidHollowRectangle_SkipsWholeComposite(string profile)
    {
        AssertSkipped(Read(HollowRectangleStep(IfcSchema.Ifc4, true).Replace(
            "IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,'B',#900012,4.,2.,0.25,0.25,0.5)", profile, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void ExtrudedTeeAndRectangle_KeepSeparateConcaveCaps(IfcSchema schema, bool fillet)
    {
        var model = Read(TeeStep(schema, fillet));
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            double rootArea = fillet ? 2 * 0.04 * (1 - 16 * Math.Sin(Math.PI / 64)) : 0;
            Assert.Equal(3 * (4 + 3.25 + rootArea), IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            Assert.Equal(17, mesh.BoundingBox.Min.X, 9);
            Assert.Equal(26, mesh.BoundingBox.Min.Y, 9);
            Assert.Equal(4, mesh.BoundingBox.Min.Z, 9);
            Assert.Equal(21, mesh.BoundingBox.Max.X, 9);
            Assert.Equal(34.5, mesh.BoundingBox.Max.Y, 9);
            Assert.Equal(7, mesh.BoundingBox.Max.Z, 9);
            foreach (double z in new[] { 4d, 7d })
            {
                Assert.True(Covered(20, 27, z));
                Assert.True(Covered(19, 34, z)); // Web.
                Assert.True(Covered(17.5, 31.75, z)); // Flange.
                Assert.False(Covered(17.5, 33.5, z)); // Re-entrant quadrant.
                Assert.False(Covered(20, 29, z)); // Gap.
                Assert.Equal(fillet, Covered(18.72, 32.03, z)); // Just inside the root fillet.
            }

            var edges = new Dictionary<(int, int), int>();
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                var ys = new[] { mesh.Vertices[a].Y, mesh.Vertices[b].Y, mesh.Vertices[c].Y };
                Assert.True(ys.All(y => y <= 28) || ys.All(y => y >= 31.5 - 1e-9));
                Edge(a, b); Edge(b, c); Edge(c, a);
            }
            foreach (var (edge, count) in edges)
            {
                Assert.Equal(1, count);
                Assert.Equal(1, edges.GetValueOrDefault((edge.Item2, edge.Item1)));
            }

            void Edge(int a, int b) => edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
            bool Covered(double x, double y, double z)
            {
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    var a = mesh.Vertices[mesh.Indices[i]];
                    var b = mesh.Vertices[mesh.Indices[i + 1]];
                    var c = mesh.Vertices[mesh.Indices[i + 2]];
                    if (a.Z != z || b.Z != z || c.Z != z) continue;
                    var p = new IfcVector3(x, y, z);
                    double e1 = IfcVector3.Cross(b - a, p - a).Z;
                    double e2 = IfcVector3.Cross(c - b, p - b).Z;
                    double e3 = IfcVector3.Cross(a - c, p - c).Z;
                    if ((e1 >= 0 && e2 >= 0 && e3 >= 0) || (e1 <= 0 && e2 <= 0 && e3 <= 0)) return true;
                }
                return false;
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, "$", "(0.8,0.6)", 0d)]
    [InlineData(IfcSchema.Ifc4, "0.", "(0.6,0.8)", 0d)]
    [InlineData(IfcSchema.Ifc4, "0.2", "(1.,1.)", 0.2)]
    [InlineData(IfcSchema.Ifc4, "0.75", "(0.3,0.7)", 0.75)]
    [InlineData(IfcSchema.Ifc2x3, "$", "(0.8,0.6)", 0d)]
    [InlineData(IfcSchema.Ifc2x3, "0.2", "(1.,1.)", 0.2)]
    public void RotatedTeeCaps_DoNotContainDegenerateTriangles(IfcSchema schema, string radiusText, string direction, double radius)
    {
        var step = TeeStep(schema, true)
            .Replace("3.,4.,0.5,0.5,0.2", $"3.,2.,0.5,0.5,{radiusText}", StringComparison.Ordinal)
            .Replace("(3.,1.)", "(100.,10.)", StringComparison.Ordinal)
            .Replace("IFCDIRECTION((0.,1.))", $"IFCDIRECTION({direction})", StringComparison.Ordinal);
        var model = Read(step);
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            Assert.Empty(value.RepresentationImportWarnings);
            double rootArea = 2 * radius * radius * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * (4 + 2.25 + rootArea), IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
            int caps = 0;
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[mesh.Indices[i]];
                var b = mesh.Vertices[mesh.Indices[i + 1]];
                var c = mesh.Vertices[mesh.Indices[i + 2]];
                if (a.Z != b.Z || a.Z != c.Z) continue;
                caps++;
                double longest = Math.Max((b - a).Length, Math.Max((c - b).Length, (a - c).Length));
                double doubledArea = IfcVector3.Cross(b - a, c - a).Length;
                Assert.True(doubledArea > 1e-12 * longest * longest,
                    $"Degenerate cap face {i / 3}: doubled area {doubledArea:R}");
            }
            Assert.True(caps > 4);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void UnrotatedTeeCaps_DoNotContainDegenerateTriangles(IfcSchema schema)
    {
        const double radius = 0.012;
        var step = TeeStep(schema, true)
            .Replace("3.,4.,0.5,0.5,0.2", "0.15,0.05,0.005,0.025,0.012", StringComparison.Ordinal)
            .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((1.,0.))", StringComparison.Ordinal);
        var model = Read(step);
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            Assert.Empty(value.RepresentationImportWarnings);
            double rootArea = 2 * radius * radius * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * (4 + 0.15 * 0.005 + (0.05 - 0.005) * 0.025 + rootArea),
                IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
            int caps = 0;
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[mesh.Indices[i]];
                var b = mesh.Vertices[mesh.Indices[i + 1]];
                var c = mesh.Vertices[mesh.Indices[i + 2]];
                if (a.Z != b.Z || a.Z != c.Z) continue;
                caps++;
                double longest = Math.Max((b - a).Length, Math.Max((c - b).Length, (a - c).Length));
                double doubledArea = IfcVector3.Cross(b - a, c - a).Length;
                Assert.True(doubledArea > 1e-12 * longest * longest,
                    $"Degenerate cap face {i / 3}: doubled area {doubledArea:R}");
            }
            Assert.True(caps > 4);
        }
    }

    [Fact]
    public void TouchingTee_IsNotImportedAsAnotherCappedSolid() =>
        AssertSkipped(Read(TeeStep(IfcSchema.Ifc4, true).Replace("(3.,1.)", "(-0.5,1.)", StringComparison.Ordinal)));

    [Theory]
    [InlineData("3.,4.,0.5,0.5,3.,$,$,$,$")]
    [InlineData("3.,4.,5.,0.5,$,$,$,$,$")]
    [InlineData("3.,4.,0.5,0.5,0.2,0.01,$,$,$")]
    public void InvalidTee_SkipsWholeComposite(string dimensions) =>
        AssertSkipped(Read(TeeStep(IfcSchema.Ifc4, true).Replace("3.,4.,0.5,0.5,0.2,$,$,$,$", dimensions,
            StringComparison.Ordinal)));

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void ExtrudedLippedChannelAndRectangle_KeepOpenChannelCaps(IfcSchema schema, bool bends)
    {
        var model = Read(ChannelStep(schema, bends));
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            double bendLoss = bends ? (4 - 64 * Math.Sin(Math.PI / 64)) * 0.25 * 0.65 : 0;
            Assert.Equal(3 * (4 + 2.75 - bendLoss), IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            Assert.Equal(new IfcVector3(17.5, 26, 4), mesh.BoundingBox.Min);
            Assert.Equal(new IfcVector3(21, 35, 7), mesh.BoundingBox.Max);
            foreach (double z in new[] { 4d, 7d })
            {
                Assert.True(Covered(20, 27, z)); // Separate rectangle.
                Assert.True(Covered(20.4, 33, z)); // Web.
                Assert.True(Covered(19, 31.1, z)); // Flange.
                Assert.True(Covered(17.6, 31.8, z)); // Lip.
                Assert.False(Covered(19, 33, z)); // Open interior.
                Assert.False(Covered(17.6, 33, z)); // Opening between lips.
                Assert.False(Covered(20, 29, z)); // Gap.
                Assert.Equal(!bends, Covered(20.48, 31.02, z)); // Rounded outer corner.
            }

            var edges = new Dictionary<(int, int), int>();
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
                var ys = new[] { mesh.Vertices[a].Y, mesh.Vertices[b].Y, mesh.Vertices[c].Y };
                Assert.True(ys.All(y => y <= 28) || ys.All(y => y >= 31 - 1e-9));
                Edge(a, b); Edge(b, c); Edge(c, a);
            }
            foreach (var (edge, count) in edges)
            {
                Assert.Equal(1, count);
                Assert.Equal(1, edges.GetValueOrDefault((edge.Item2, edge.Item1)));
            }

            void Edge(int a, int b) => edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
            bool Covered(double x, double y, double z)
            {
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    var a = mesh.Vertices[mesh.Indices[i]];
                    var b = mesh.Vertices[mesh.Indices[i + 1]];
                    var c = mesh.Vertices[mesh.Indices[i + 2]];
                    if (a.Z != z || b.Z != z || c.Z != z) continue;
                    var p = new IfcVector3(x, y, z);
                    double e1 = IfcVector3.Cross(b - a, p - a).Z;
                    double e2 = IfcVector3.Cross(c - b, p - b).Z;
                    double e3 = IfcVector3.Cross(a - c, p - c).Z;
                    if ((e1 >= 0 && e2 >= 0 && e3 >= 0) || (e1 <= 0 && e2 <= 0 && e3 <= 0)) return true;
                }
                return false;
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "$", 0d)]
    [InlineData(IfcSchema.Ifc4, "$", 0d)]
    [InlineData(IfcSchema.Ifc4, "0.", 0d)]
    [InlineData(IfcSchema.Ifc2x3, "1.25", 1.25)]
    [InlineData(IfcSchema.Ifc4, "1.25", 1.25)]
    [InlineData(IfcSchema.Ifc4, "4.", 4d)]
    public void ExtrudedZSectionAndRectangle_KeepDisjointClosedCaps(IfcSchema schema, string radiusText, double radius)
    {
        var model = Read(ZSectionStep(schema, radiusText));
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            double area = 28 + (2 - 32 * Math.Sin(Math.PI / 64)) * radius * radius;
            Assert.Equal(3 * (4 + area), IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            GeometryItemFile.AssertBox(mesh, new(14.5, 26, 4), new(23.5, 48, 7));
            GeometryItemFile.AssertClosed(mesh);
            foreach (double z in new[] { 4d, 7d })
            {
                Assert.True(Covered(20, 27, z)); // Rectangle.
                Assert.True(Covered(19, 42, z)); // Web.
                Assert.True(Covered(15, 47, z)); // Lower flange after both rotations.
                Assert.True(Covered(23, 37, z)); // Upper flange.
                Assert.False(Covered(23, 47, z)); // Open notch.
                Assert.False(Covered(15, 37, z)); // Opposite notch.
                Assert.False(Covered(20, 32, z)); // Gap.
            }

            bool Covered(double x, double y, double z)
            {
                var p = new IfcVector3(x, y, z);
                for (int i = 0; i < mesh.Indices.Count; i += 3)
                {
                    var a = mesh.Vertices[mesh.Indices[i]];
                    var b = mesh.Vertices[mesh.Indices[i + 1]];
                    var c = mesh.Vertices[mesh.Indices[i + 2]];
                    if (a.Z != z || b.Z != z || c.Z != z) continue;
                    double e1 = IfcVector3.Cross(b - a, p - a).Z;
                    double e2 = IfcVector3.Cross(c - b, p - b).Z;
                    double e3 = IfcVector3.Cross(a - c, p - c).Z;
                    if ((e1 >= 0 && e2 >= 0 && e3 >= 0) || (e1 <= 0 && e2 <= 0 && e3 <= 0)) return true;
                }
                return false;
            }
        }
    }

    [Fact]
    public void TouchingZSection_SkipsWholeComposite() =>
        AssertSkipped(Read(ZSectionStep(IfcSchema.Ifc4, "1.25").Replace("(12.,1.)", "(4.,1.)", StringComparison.Ordinal)));

    [Theory]
    [InlineData("12.,5.,1.,2.,5.,$")]
    [InlineData("12.,5.,1.,2.,$,0.25")]
    [InlineData("12.,1.,1.,2.,$,$")]
    public void InvalidZSection_SkipsWholeComposite(string dimensions) =>
        AssertSkipped(Read(ZSectionStep(IfcSchema.Ifc4, "$").Replace("12.,5.,1.,2.,$,$", dimensions, StringComparison.Ordinal)));

    private static string ZSectionStep(IfcSchema schema, string radius) => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            $"IFCZSHAPEPROFILEDEF(.AREA.,'B',#900012,12.,5.,1.,2.,{radius},$)", StringComparison.Ordinal)
        .Replace("(3.,1.)", "(12.,1.)", StringComparison.Ordinal);

    [Theory]
    [InlineData("0.", "(-1.,0.)", 0d)]
    [InlineData("$", "(-1.,0.)", null)]
    [InlineData("1.25", "(0.8,0.6)", 1.25)]
    [InlineData("0.", "(0.8,0.6)", 0d)]
    public void RotatedChannelCaps_DoNotContainDegenerateTriangles(string radiusText, string direction, double? radius)
    {
        string step = ChannelStep(IfcSchema.Ifc4, true)
            .Replace("4.,3.,0.25,1.,0.2", $"150.,50.,2.5,20.,{radiusText}", StringComparison.Ordinal)
            .Replace("(3.,1.)", "(100.,10.)", StringComparison.Ordinal)
            .Replace("IFCDIRECTION((0.,1.))", $"IFCDIRECTION({direction})", StringComparison.Ordinal)
            .Replace("#900008,#900009,3.", "#900008,#900009,2.", StringComparison.Ordinal);
        var model = Read(step);
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            double bendLoss = radius is double r ? (4 - 64 * Math.Sin(Math.PI / 64)) * 2.5 * (2 * r + 2.5) : 0;
            Assert.Equal(2 * (4 + 700 - bendLoss), IfcQuantityCalculator.ComputeMeshVolume(mesh), 7);
            if (direction == "(-1.,0.)")
            {
                Assert.Equal(-65, mesh.BoundingBox.Min.X, 9);
                Assert.Equal(26, mesh.BoundingBox.Min.Y, 9);
                Assert.Equal(85, mesh.BoundingBox.Max.X, 9);
                Assert.Equal(155, mesh.BoundingBox.Max.Y, 9);
            }
            else
            {
                // The rounded outer envelope is an inset rectangle plus a disk. With
                // direction (0.8, 0.6), both projected extents lose 0.4 times the outer radius.
                double correction = 0.4 * (radius.GetValueOrDefault() + 2.5);
                Assert.InRange(mesh.BoundingBox.Min.X, -65 + correction - 0.005, -65 + correction + 0.005);
                Assert.Equal(26, mesh.BoundingBox.Min.Y, 9);
                Assert.InRange(mesh.BoundingBox.Max.X, 85 - correction - 0.005, 85 - correction + 0.005);
                Assert.InRange(mesh.BoundingBox.Max.Y, 195 - correction - 0.005, 195 - correction + 0.005);
            }
            Assert.Equal(4, mesh.BoundingBox.Min.Z, 9);
            Assert.Equal(6, mesh.BoundingBox.Max.Z, 9);

            var edges = new Dictionary<(int, int), int>();
            int caps = 0;
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                int ai = mesh.Indices[i], bi = mesh.Indices[i + 1], ci = mesh.Indices[i + 2];
                var a = mesh.Vertices[ai];
                var b = mesh.Vertices[bi];
                var c = mesh.Vertices[ci];
                if (a.Z == b.Z && a.Z == c.Z)
                {
                    caps++;
                    double longest = Math.Max((b - a).Length, Math.Max((c - b).Length, (a - c).Length));
                    double doubledArea = IfcVector3.Cross(b - a, c - a).Length;
                    Assert.True(doubledArea > 1e-12 * longest * longest,
                        $"Degenerate cap face {ai}, {bi}, {ci}: doubled area {doubledArea:R}");
                }
                Edge(ai, bi); Edge(bi, ci); Edge(ci, ai);
            }
            Assert.True(caps > 4);
            foreach (var (edge, count) in edges)
            {
                Assert.Equal(1, count);
                Assert.Equal(1, edges.GetValueOrDefault((edge.Item2, edge.Item1)));
            }
            void Edge(int a, int b) => edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
        }
    }

    [Fact]
    public void TouchingChannel_IsNotImportedAsAnotherCappedSolid() =>
        AssertSkipped(Read(ChannelStep(IfcSchema.Ifc4, true).Replace("(3.,1.)", "(0.,1.)", StringComparison.Ordinal)));

    [Theory]
    [InlineData("4.,3.,0.25,1.,2.")]
    [InlineData("4.,3.,0.25,2.5,$")]
    [InlineData("4.,3.,0.25,0.1,$")]
    public void InvalidChannel_SkipsWholeComposite(string dimensions) =>
        AssertSkipped(Read(ChannelStep(IfcSchema.Ifc4, true).Replace("4.,3.,0.25,1.,0.2", dimensions,
            StringComparison.Ordinal)));

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 3d, 4d, 0.5d, 0.5d, "$", 0d)]
    [InlineData(IfcSchema.Ifc4, 3d, 4d, 0.5d, 0.5d, "0.", 0d)]
    [InlineData(IfcSchema.Ifc2x3, 3d, 4d, 0.5d, 0.5d, "0.2", 0.2d)]
    [InlineData(IfcSchema.Ifc4, 3d, 4d, 0.5d, 0.5d, "1.25", 1.25d)]
    [InlineData(IfcSchema.Ifc4, 3d, 2d, 0.5d, 0.5d, "0.5", 0.5d)]
    [InlineData(IfcSchema.Ifc4, 0.15d, 0.05d, 0.025d, 0.005d, "0.012", 0.012d)]
    [InlineData(IfcSchema.Ifc4, 0.3d, 0.4d, 0.1d, 0.1d, "0.1", 0.1d)]
    public void ExtrudedISectionAndRectangle_KeepSeparateClosedCaps(IfcSchema schema,
        double width, double depth, double web, double flange, string radiusText, double radius)
    {
        var dimensions = FormattableString.Invariant($"{width},{depth},{web},{flange},{radiusText}");
        var step = ISectionStep(schema, dimensions).Replace("IFCDIRECTION((0.,1.))",
            "IFCDIRECTION((0.8,0.6))", StringComparison.Ordinal);
        var model = Read(step);
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            double area = 2 * width * flange + (depth - 2 * flange) * web +
                4 * radius * radius * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * (4 + area), IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
            int caps = 0;
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[mesh.Indices[i]];
                var b = mesh.Vertices[mesh.Indices[i + 1]];
                var c = mesh.Vertices[mesh.Indices[i + 2]];
                if (a.Z != b.Z || a.Z != c.Z) continue;
                caps++;
                double longest = Math.Max((b - a).Length, Math.Max((c - b).Length, (a - c).Length));
                Assert.True(IfcVector3.Cross(b - a, c - a).Length > 1e-12 * longest * longest);
            }
            Assert.True(caps > 4);
            Assert.Equal(4, mesh.BoundingBox.Min.Z, 9);
            Assert.Equal(7, mesh.BoundingBox.Max.Z, 9);
            Assert.Equal(Math.Max(21, 19 + 0.3 * width + 0.4 * depth), mesh.BoundingBox.Max.X, 9);
            Assert.Equal(26, mesh.BoundingBox.Min.Y, 9);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "1.E-15")]
    [InlineData(IfcSchema.Ifc4, "1.E-15")]
    [InlineData(IfcSchema.Ifc4, "2.E-10")]
    [InlineData(IfcSchema.Ifc4, "4.E-10")]
    public void SubToleranceISectionRadius_MatchesSharpComposite(IfcSchema schema, string radiusText)
    {
        string Step(string radius) => ISectionStep(schema, $"0.3,0.4,0.1,0.1,{radius}")
            .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((0.8,0.6))", StringComparison.Ordinal);

        var sharp = Read(Step("$"));
        var model = Read(Step(radiusText));
        Check(model, sharp);
        Check(Read(model.ToStepString()), Read(sharp.ToStepString()));

        void Check(IfcModel value, IfcModel reference)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            var sharpMesh = Assert.IsType<IfcMesh>(Assert.Single(reference.AllElements).Mesh);
            GeometryItemFile.AssertClosed(mesh);
            Assert.Equal(12.24, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[mesh.Indices[i]];
                var b = mesh.Vertices[mesh.Indices[i + 1]];
                var c = mesh.Vertices[mesh.Indices[i + 2]];
                double longest = Math.Max((b - a).Length, Math.Max((c - b).Length, (a - c).Length));
                Assert.True(IfcVector3.Cross(b - a, c - a).Length > 1e-12 * longest * longest);
            }
            Assert.Equal(sharpMesh.Vertices.ToArray(), mesh.Vertices.ToArray());
            Assert.Equal(sharpMesh.Indices.ToArray(), mesh.Indices.ToArray());
        }
    }

    [Theory]
    [InlineData("3.,4.,3.,0.5,$")]
    [InlineData("3.,4.,0.5,2.,$")]
    [InlineData("3.,4.,0.5,0.5,1.3")]
    [InlineData("3.,4.,0.5,0.5,-0.1")]
    [InlineData("3.,4.,0.5,0.5,'bad'")]
    public void InvalidISectionDimensions_SkipWholeComposite(string dimensions) =>
        AssertSkipped(Read(ISectionStep(IfcSchema.Ifc4, dimensions)));

    [Theory]
    [InlineData("0.1,$")]
    [InlineData("$,0.1")]
    [InlineData("'bad',$")]
    public void UnsupportedISectionModifiers_SkipWholeComposite(string modifiers) =>
        AssertSkipped(Read(ISectionStep(IfcSchema.Ifc4, "3.,4.,0.5,0.5,$", modifiers)));

    [Fact]
    public void TouchingISection_SkipsWholeComposite() =>
        AssertSkipped(Read(ISectionStep(IfcSchema.Ifc4, "3.,4.,0.5,0.5,0.2")
            .Replace("(3.,1.)", "(-0.5,1.)", StringComparison.Ordinal)));

    [Fact]
    public void Ifc2x3ZeroISectionRadius_SkipsWholeComposite() =>
        AssertSkipped(Read(ISectionStep(IfcSchema.Ifc2x3, "3.,4.,0.5,0.5,0.")));

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 3d, "2.", 2d, 0.5d, "$", 0d)]
    [InlineData(IfcSchema.Ifc4, 3d, "$", 3d, 0.5d, "0.", 0d)]
    [InlineData(IfcSchema.Ifc2x3, 3d, "2.", 2d, 0.5d, "0.2", 0.2d)]
    [InlineData(IfcSchema.Ifc4, 3d, "2.", 2d, 0.5d, "1.5", 1.5d)]
    [InlineData(IfcSchema.Ifc4, 2d, "$", 2d, 0.5d, "1.5", 1.5d)]
    [InlineData(IfcSchema.Ifc4, 0.3d, "0.2", 0.2d, 0.1d, "0.1", 0.1d)]
    [InlineData(IfcSchema.Ifc4, 0.3d, "0.2", 0.2d, 0.1d, "1.E-15", 0d)]
    public void ExtrudedAngleAndRectangle_KeepSeparateClosedCaps(IfcSchema schema, double depth,
        string widthText, double width, double thickness, string radiusText, double radius)
    {
        string step = AngleStep(schema, FormattableString.Invariant($"{depth},{widthText},{thickness},{radiusText}"))
            .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((0.8,0.6))", StringComparison.Ordinal);
        var model = Read(step);
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            double area = thickness * (width + depth - thickness) +
                radius * radius * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * (4 + area), IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
            for (int i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[mesh.Indices[i]];
                var b = mesh.Vertices[mesh.Indices[i + 1]];
                var c = mesh.Vertices[mesh.Indices[i + 2]];
                double longest = Math.Max((b - a).Length, Math.Max((c - b).Length, (a - c).Length));
                Assert.True(IfcVector3.Cross(b - a, c - a).Length > 1e-12 * longest * longest);
            }

            // Outer lower left corner in the authored profile frame, after both rotations.
            var expected = new IfcVector3(19 + 0.3 * width + 0.4 * depth, 33 - 0.4 * width + 0.3 * depth, 4);
            Assert.Contains(mesh.Vertices, point => (point - expected).Length < 1e-9);
            Assert.Equal(4, mesh.BoundingBox.Min.Z, 9);
            Assert.Equal(7, mesh.BoundingBox.Max.Z, 9);
        }
    }

    [Theory]
    [InlineData("0.02,0.015,0.01,2.02E-11", "(0.8,0.6)")]
    [InlineData("0.03,0.015,0.01,3.03E-11", "(0.,1.)")]
    public void TinyAngleFillet_RemainsClosedAfterPlacement(string dimensions, string direction)
    {
        string step = AngleStep(IfcSchema.Ifc4, dimensions)
            .Replace("(3.,1.)", "(100.,10.)", StringComparison.Ordinal)
            .Replace("IFCDIRECTION((0.,1.))", $"IFCDIRECTION({direction})", StringComparison.Ordinal);
        var model = Read(step);
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        GeometryItemFile.AssertClosed(mesh);
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            double longest = Math.Max((b - a).Length, Math.Max((c - b).Length, (a - c).Length));
            Assert.True(IfcVector3.Cross(b - a, c - a).Length > 1e-12 * longest * longest);
        }
    }

    [Fact]
    public void Ifc2x3AngleCentroidMetadata_DoesNotMoveSection()
    {
        string step = AngleStep(IfcSchema.Ifc2x3, "3.,2.,0.5,$");
        var plain = Assert.IsType<IfcMesh>(Assert.Single(Read(step).AllElements).Mesh);
        var withCentroid = Read(step.Replace("0.5,$,$,$,$,$)", "0.5,$,$,$,0.25,0.75)", StringComparison.Ordinal));
        Assert.Empty(withCentroid.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(withCentroid.AllElements).Mesh);
        Assert.Equal(plain.Vertices.ToArray(), mesh.Vertices.ToArray());
        Assert.Equal(plain.Indices.ToArray(), mesh.Indices.ToArray());
    }

    [Fact]
    public void Ifc4AngleWithOmittedPlacementAndWidth_UsesDefaultFrame()
    {
        string step = AngleStep(IfcSchema.Ifc4, "2.,$,0.5,$")
            .Replace("'B',#900012", "'B',$", StringComparison.Ordinal);
        var model = Read(step);
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        Assert.Equal(17.25, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
        Assert.Contains(new IfcVector3(21, 29, 4), mesh.Vertices);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Fact]
    public void AngleLegacyCornerOption_RotatesAboutAuthoredCorner()
    {
        string step = AngleStep(IfcSchema.Ifc4, "3.,2.,0.5,$")
            .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((0.8,0.6))", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(step), modelName: null,
            options: new IfcReadOptions { LegacyIfcIoLShapePositionIsCorner = true });
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        Assert.Contains(new IfcVector3(19, 33, 4), mesh.Vertices);
        Assert.Equal(18.75, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Theory]
    [InlineData("0.,2.,0.5,$")]
    [InlineData("3.,'bad',0.5,$")]
    [InlineData("3.,0.5,0.5,$")]
    [InlineData("3.,2.,3.,$")]
    [InlineData("3.,2.,0.5,-0.1")]
    [InlineData("3.,2.,0.5,1.51")]
    [InlineData("3.,2.,0.5,'bad'")]
    public void InvalidAngleDimensions_SkipWholeComposite(string dimensions) =>
        AssertSkipped(Read(AngleStep(IfcSchema.Ifc4, dimensions)));

    [Theory]
    [InlineData("0.1,$")]
    [InlineData("$,0.1")]
    [InlineData("'bad',$")]
    public void UnsupportedAngleModifiers_SkipWholeComposite(string modifiers) =>
        AssertSkipped(Read(AngleStep(IfcSchema.Ifc4, "3.,2.,0.5,$", modifiers)));

    [Theory]
    [InlineData("3.,2.,0.5,0.", "$,$")]
    [InlineData("3.,2.,0.5,$", "0.,$")]
    public void Ifc2x3ExplicitZeroAngleRadii_SkipWholeComposite(string dimensions, string modifiers) =>
        AssertSkipped(Read(AngleStep(IfcSchema.Ifc2x3, dimensions, modifiers)));

    [Theory]
    [InlineData("'B',#900012", "'B',$")]
    [InlineData("0.5,$,$,$,$,$)", "0.5,$,$,$,'bad',$)")]
    [InlineData("0.5,$,$,$,$,$)", "0.5,$,$,$,0.,$)")]
    [InlineData("0.5,$,$,$,$,$)", "0.5,$,$,$,$)")]
    public void Ifc2x3MalformedAngle_SkipsWholeComposite(string original, string replacement) =>
        AssertSkipped(Read(AngleStep(IfcSchema.Ifc2x3, "3.,2.,0.5,$")
            .Replace(original, replacement, StringComparison.Ordinal)));

    [Fact]
    public void TouchingAngle_SkipsWholeComposite() =>
        AssertSkipped(Read(AngleStep(IfcSchema.Ifc4, "3.,2.,0.5,$")
            .Replace("(3.,1.)", "(-0.5,0.)", StringComparison.Ordinal)));

    private static string AngleStep(IfcSchema schema, string dimensions, string modifiers = "$,$") => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            $"IFCLSHAPEPROFILEDEF(.AREA.,'B',#900012,{dimensions},{modifiers}" +
            (schema == IfcSchema.Ifc2x3 ? ",$,$)" : ")"), StringComparison.Ordinal);

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 4d, 3d, 0.5d, 0.5d, "$", 0d)]
    [InlineData(IfcSchema.Ifc4, 4d, 3d, 0.5d, 0.5d, "0.", 0d)]
    [InlineData(IfcSchema.Ifc2x3, 4d, 3d, 0.5d, 0.5d, "0.2", 0.2d)]
    [InlineData(IfcSchema.Ifc4, 4d, 3d, 0.5d, 0.5d, "1.5", 1.5d)]
    [InlineData(IfcSchema.Ifc4, 4d, 2d, 0.5d, 0.5d, "1.5", 1.5d)]
    [InlineData(IfcSchema.Ifc4, 4d, 1.5d, 0.5d, 0.5d, "1.", 1d)]
    [InlineData(IfcSchema.Ifc4, 0.3d, 0.2d, 0.025d, 0.05d, "0.1", 0.1d)]
    [InlineData(IfcSchema.Ifc4, 0.3d, 0.2d, 0.025d, 0.05d, "1.E-15", 0d)]
    public void ExtrudedUSectionAndRectangle_KeepSeparateClosedCaps(IfcSchema schema, double depth,
        double width, double web, double flange, string radiusText, double radius)
    {
        string step = USectionStep(schema, FormattableString.Invariant($"{depth},{width},{web},{flange},{radiusText}"))
            .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((0.8,0.6))", StringComparison.Ordinal);
        var model = Read(step);
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            double area = 2 * width * flange + (depth - 2 * flange) * web +
                2 * radius * radius * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * (4 + area), IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
            AssertNondegenerateUSectionFaces(mesh);
            // The lower-left corner of the web is relative to the bounding-box centre.
            var expected = new IfcVector3(19 + 0.3 * width + 0.4 * depth, 33 - 0.4 * width + 0.3 * depth, 4);
            Assert.Contains(mesh.Vertices, point => (point - expected).Length < 1e-9);
            Assert.Equal(4, mesh.BoundingBox.Min.Z, 9);
            Assert.Equal(7, mesh.BoundingBox.Max.Z, 9);
        }
    }

    [Theory]
    [InlineData("0.3,0.15,0.05,0.012,2.403E-9", "(0.3,0.7)")]
    [InlineData("0.3,0.3,0.05,0.012,2.403E-9", "(0.3,0.7)")]
    [InlineData("0.03,0.015,0.005,0.0012,3.E-9", "(0.,1.)")]
    public void TinyUSectionFillets_RemainNondegenerateAfterPlacement(string dimensions, string direction)
    {
        string step = USectionStep(IfcSchema.Ifc4, dimensions)
            .Replace("(3.,1.)", "(100.,10.)", StringComparison.Ordinal)
            .Replace("IFCDIRECTION((0.,1.))", $"IFCDIRECTION({direction})", StringComparison.Ordinal);
        var model = Read(step);
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        GeometryItemFile.AssertClosed(mesh);
        AssertNondegenerateUSectionFaces(mesh);
    }

    [Fact]
    public void Ifc4USectionWithOmittedPlacement_UsesDefaultFrame()
    {
        string step = USectionStep(IfcSchema.Ifc4, "2.,2.,0.3,0.4,$")
            .Replace("'B',#900012", "'B',$", StringComparison.Ordinal);
        var model = Read(step);
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        Assert.Equal(17.88, IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
        Assert.Contains(new IfcVector3(21, 29, 4), mesh.Vertices);
        GeometryItemFile.AssertClosed(mesh);
    }

    [Fact]
    public void Ifc2x3USectionCentroidMetadata_DoesNotMoveSection()
    {
        string step = USectionStep(IfcSchema.Ifc2x3, "4.,3.,0.5,0.5,$");
        var plain = Assert.IsType<IfcMesh>(Assert.Single(Read(step).AllElements).Mesh);
        var withCentroid = Read(step.Replace("0.5,$,$,$,$)", "0.5,$,$,$,0.75)", StringComparison.Ordinal));
        Assert.Empty(withCentroid.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(withCentroid.AllElements).Mesh);
        Assert.Equal(plain.Vertices.ToArray(), mesh.Vertices.ToArray());
        Assert.Equal(plain.Indices.ToArray(), mesh.Indices.ToArray());
    }

    [Theory]
    [InlineData("0.,3.,0.5,0.5,$")]
    [InlineData("4.,0.,0.5,0.5,$")]
    [InlineData("4.,3.,3.,0.5,$")]
    [InlineData("4.,3.,0.5,2.,$")]
    [InlineData("4.,3.,0.5,0.5,1.51")]
    [InlineData("4.,3.,0.5,0.5,-0.1")]
    [InlineData("4.,3.,0.5,0.5,'bad'")]
    public void InvalidUSectionDimensions_SkipWholeComposite(string dimensions) =>
        AssertSkipped(Read(USectionStep(IfcSchema.Ifc4, dimensions)));

    [Theory]
    [InlineData("0.1,$")]
    [InlineData("$,0.1")]
    [InlineData("'bad',$")]
    public void UnsupportedUSectionModifiers_SkipWholeComposite(string modifiers) =>
        AssertSkipped(Read(USectionStep(IfcSchema.Ifc4, "4.,3.,0.5,0.5,$", modifiers)));

    [Theory]
    [InlineData("4.,3.,0.5,0.5,0.", "$,$")]
    [InlineData("4.,3.,0.5,0.5,$", "0.,$")]
    public void Ifc2x3ExplicitZeroUSectionRadii_SkipWholeComposite(string dimensions, string modifiers) =>
        AssertSkipped(Read(USectionStep(IfcSchema.Ifc2x3, dimensions, modifiers)));

    [Theory]
    [InlineData("'B',#900012", "'B',$")]
    [InlineData("0.5,$,$,$,$)", "0.5,$,$,$,'bad')")]
    [InlineData("0.5,$,$,$,$)", "0.5,$,$,$,0.)")]
    [InlineData("0.5,$,$,$,$)", "0.5,$,$,$)")]
    public void Ifc2x3MalformedUSection_SkipsWholeComposite(string original, string replacement) =>
        AssertSkipped(Read(USectionStep(IfcSchema.Ifc2x3, "4.,3.,0.5,0.5,$")
            .Replace(original, replacement, StringComparison.Ordinal)));

    [Fact]
    public void TouchingUSection_SkipsWholeComposite() =>
        AssertSkipped(Read(USectionStep(IfcSchema.Ifc4, "4.,3.,0.5,0.5,$")
            .Replace("(3.,1.)", "(0.,0.)", StringComparison.Ordinal)));

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "3.,4.,0.5,0.5,$,2.,$,$", 3, 2, 0.5, 0.5, 0, 0)]
    [InlineData(IfcSchema.Ifc2x3, "3.,4.,0.5,0.5,0.2,2.,$,$", 3, 2, 0.5, 0.5, 0.2, 0.2)]
    [InlineData(IfcSchema.Ifc2x3, "3.,4.,0.5,0.5,0.3,2.,0.7,0.2", 3, 2, 0.5, 0.7, 0.3, 0.2)]
    [InlineData(IfcSchema.Ifc4, "2.,4.,0.5,0.7,0.2,3.,0.5,0.3", 2, 3, 0.7, 0.5, 0.2, 0.3)]
    [InlineData(IfcSchema.Ifc4, "3.,4.,0.5,0.5,1.25,2.,0.7,0.75", 3, 2, 0.5, 0.7, 1.25, 0.75)]
    [InlineData(IfcSchema.Ifc4, "3.,3.,0.5,0.5,1.25,2.,0.5,0.75", 3, 2, 0.5, 0.5, 1.25, 0.75)]
    [InlineData(IfcSchema.Ifc4, "3.,4.,0.5,0.5,0.3,2.,0.7,0.", 3, 2, 0.5, 0.7, 0.3, 0)]
    [InlineData(IfcSchema.Ifc4, "3.,4.,0.5,0.5,0.3,2.,0.7,$", 3, 2, 0.5, 0.7, 0.3, 0)]
    public void ExtrudedAsymmetricISectionAndRectangle_KeepSeparateClosedCaps(IfcSchema schema, string dimensions,
        double bottom, double top, double bottomThickness, double topThickness, double rb, double rt)
    {
        double depth = dimensions.StartsWith("3.,3.,", StringComparison.Ordinal) ? 3 : 4;
        string step = AsymmetricSectionStep(schema, dimensions)
            .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((0.8,0.6))", StringComparison.Ordinal);
        var model = Read(step);
        Check(model); Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            double area = bottom * bottomThickness + top * topThickness + (depth - bottomThickness - topThickness) * 0.5 +
                2 * (rb * rb + rt * rt) * (1 - 16 * Math.Sin(Math.PI / 64));
            Assert.Equal(3 * (4 + area), IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
            GeometryItemFile.AssertClosed(mesh);
            AssertNondegenerateUSectionFaces(mesh);
            Assert.Contains(mesh.Vertices, p => (p - new IfcVector3(19 + 0.3 * bottom + 0.4 * depth,
                33 - 0.4 * bottom + 0.3 * depth, 4)).Length < 1e-9);
            Assert.Equal(4, mesh.BoundingBox.Min.Z, 9);
            Assert.Equal(7, mesh.BoundingBox.Max.Z, 9);
        }
    }

    [Theory]
    [InlineData("0.3,0.4,0.1,0.1,4.04E-10,0.2,0.08,0.")]
    [InlineData("0.3,0.4,0.1,0.1,3.204E-9,0.2,0.08,3.2E-9")]
    [InlineData("0.3,0.4,0.1,0.1,1.E-15,0.2,0.08,1.E-15")]
    public void TinyAsymmetricFillets_RemainNondegenerateAfterPlacement(string dimensions)
    {
        string step = AsymmetricSectionStep(IfcSchema.Ifc4, dimensions)
            .Replace("(3.,1.)", "(100.,10.)", StringComparison.Ordinal)
            .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((0.3,0.7))", StringComparison.Ordinal);
        var model = Read(step);
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        GeometryItemFile.AssertClosed(mesh);
        AssertNondegenerateUSectionFaces(mesh);
        Assert.Equal(3 * (4 + 0.3 * 0.1 + 0.2 * 0.08 + 0.1 * 0.22),
            IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, "3.,4.,0.5,0.5,$,2.,$,$")]
    [InlineData(IfcSchema.Ifc4, "3.,4.,0.5,0.5,1.3,2.,0.7,0.2")]
    [InlineData(IfcSchema.Ifc4, "3.,3.,0.5,1.,1.25,2.,0.75,0.75")]
    [InlineData(IfcSchema.Ifc4, "3.,4.,0.5,0.5,0.3,2.,0.7,0.8")]
    [InlineData(IfcSchema.Ifc4, "3.,4.,0.5,0.5,'bad',2.,0.7,$")]
    [InlineData(IfcSchema.Ifc2x3, "3.,4.,0.5,0.5,0.,2.,0.7,$")]
    [InlineData(IfcSchema.Ifc2x3, "3.,4.,0.5,0.5,$,2.,0.7,0.")]
    [InlineData(IfcSchema.Ifc2x3, "2.,4.,0.5,0.5,$,3.,0.7,$")]
    [InlineData(IfcSchema.Ifc2x3, "5.,4.,0.5,1.5,0.6,3.,0.5,0.4")]
    public void InvalidAsymmetricISection_SkipsWholeComposite(IfcSchema schema, string dimensions) =>
        AssertSkipped(Read(AsymmetricSectionStep(schema, dimensions)));

    [Theory]
    [InlineData("0.1,$,$,$")]
    [InlineData("$,0.1,$,$")]
    [InlineData("$,$,0.1,$")]
    [InlineData("$,$,$,0.1")]
    [InlineData("$,$,'bad',$")]
    public void UnsupportedAsymmetricModifiers_SkipWholeComposite(string modifiers) =>
        AssertSkipped(Read(AsymmetricSectionStep(IfcSchema.Ifc4, "3.,4.,0.5,0.5,$,2.,0.7,$", modifiers)));

    [Fact]
    public void Ifc2x3AsymmetricCentroid_DoesNotMoveSection()
    {
        const string dimensions = "3.,4.,0.5,0.5,$,2.,0.7,$";
        var a = Assert.IsType<IfcMesh>(Assert.Single(Read(AsymmetricSectionStep(IfcSchema.Ifc2x3, dimensions)).AllElements).Mesh);
        var b = Assert.IsType<IfcMesh>(Assert.Single(Read(AsymmetricSectionStep(IfcSchema.Ifc2x3, dimensions, "0.75")).AllElements).Mesh);
        Assert.Equal(a.Vertices.ToArray(), b.Vertices.ToArray());
        Assert.Equal(a.Indices.ToArray(), b.Indices.ToArray());
        AssertSkipped(Read(AsymmetricSectionStep(IfcSchema.Ifc2x3, dimensions, "0.")));
    }

    [Fact]
    public void TouchingAsymmetricISection_SkipsWholeComposite() =>
        AssertSkipped(Read(AsymmetricSectionStep(IfcSchema.Ifc4, "3.,4.,0.5,0.5,$,2.,0.7,$")
            .Replace("(3.,1.)", "(0.,0.)", StringComparison.Ordinal)));

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void DerivedChannelAndRectangle_KeepSeparateOrientedCaps(IfcSchema schema, bool nonUniform)
    {
        var model = Read(DerivedChannelStep(schema, nonUniform));
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            Assert.Equal(nonUniform ? 93 : 66, GeometryItemFile.SignedVolume(mesh), 8);
            Assert.Equal(24, mesh.Vertices.Count);
            GeometryItemFile.AssertClosed(mesh);
            AssertNondegenerateUSectionFaces(mesh);
            // Parent bounding-box corner (-1.5,-2) rotates to (100,7.5),
            // then the operator and the extrusion's own frame place that corner in world space.
            var expected = nonUniform ? new IfcVector3(-191, 14.5, 4) : new IfcVector3(-6, -163, 4);
            Assert.Contains(mesh.Vertices, p => (p - expected).Length < 1e-9);
        }
    }

    [Theory]
    [InlineData("2.,3.)", "0.,3.)")]
    [InlineData("2.,3.)", "2.,0.)")]
    [InlineData("2.,3.)", "2.,3.,4.)")]
    [InlineData("#900024,#900023", "#900099,#900023")]
    [InlineData("4.,3.,0.5,0.5,$,$,$", "4.,3.,0.5,0.5,0.1,$,$")]
    [InlineData("4.,3.,0.5,0.5,$,$,$", "4.,3.,0.5,0.5,$,0.1,$")]
    [InlineData("#900025,#900026,$", "#900004,#900026,$")]
    [InlineData("(-3.,0.)", "(-20.,211.)")]
    public void InvalidOrTouchingDerivedChannel_SkipsWholeComposite(string original, string replacement) =>
        AssertSkipped(Read(DerivedChannelStep(IfcSchema.Ifc4, true)
            .Replace(original, replacement, StringComparison.Ordinal)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MirroredChannelAndRectangle_KeepSeparateOrientedCaps(bool ifc4x3)
    {
        string step = MirroredChannelStep(IfcSchema.Ifc4);
        if (ifc4x3)
            step = step.Replace("FILE_SCHEMA(('IFC4'));", "FILE_SCHEMA(('IFC4X3_ADD2'));", StringComparison.Ordinal);
        var model = Read(step);
        Check(model);
        if (!ifc4x3) Check(Read(model.ToStepString()));

        static void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(value.AllElements).Mesh);
            GeometryItemFile.AssertBox(mesh, new(7.5, -72.4, 4), new(21, 28, 7));
            Assert.Equal(25.5, GeometryItemFile.SignedVolume(mesh), 8);
            Assert.Equal(24, mesh.Vertices.Count);
            GeometryItemFile.AssertClosed(mesh);
            AssertNondegenerateUSectionFaces(mesh);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, ",*,$)", ",*,$)")]
    [InlineData(IfcSchema.Ifc4, ",*,$)", ",$,$)")]
    [InlineData(IfcSchema.Ifc4, ",*,$)", ",#900026,$)")]
    [InlineData(IfcSchema.Ifc4, "#900025,*,$", "#900004,*,$")]
    [InlineData(IfcSchema.Ifc4, "4.,3.,0.5,0.5,$,$,$", "4.,3.,0.5,0.5,0.25,$,$")]
    [InlineData(IfcSchema.Ifc4, "(-3.,0.)", "(-100.,10.)")]
    public void InvalidOrTouchingMirroredChannel_SkipsWholeComposite(IfcSchema schema, string original, string replacement) =>
        AssertSkipped(Read(MirroredChannelStep(schema).Replace(original, replacement, StringComparison.Ordinal)));

    [Fact]
    public void PrintSeparatorBeforeAChildPosition_KeepsTheChildInPlace()
    {
        const IfcSchema schema = IfcSchema.Ifc4;
        foreach (string step in new[]
        {
            CreateStep(schema), ISectionStep(schema, "3.,4.,0.5,0.5,0.2"), USectionStep(schema, "4.,3.,0.5,0.5,$"),
            AngleStep(schema, "4.,3.,0.5,$"), AsymmetricSectionStep(schema, "3.,4.,0.5,0.5,$,2.,0.5,$"), ZSectionStep(schema, "$"),
            ChannelStep(schema, bends: false), TeeStep(schema, fillet: false), HollowRectangleStep(schema, fillets: false),
            RoundedRectangleStep(schema), TrapeziumStep(schema), EllipseStep(schema), CircularStep(schema),
            MirroredChannelStep(schema), DerivedChannelStep(schema, nonUniform: true),
        })
        {
            string separated = Regex.Replace(step, "(?<=,)(?=#90001[12],)", "\\N\\");
            Assert.NotEqual(step, separated);
            var expected = Read(step);
            Assert.Empty(expected.RepresentationImportWarnings);
            var actual = Read(separated);
            Assert.Empty(actual.RepresentationImportWarnings);
            Assert.Equal(Assert.Single(expected.AllElements).Mesh!.Vertices, Assert.Single(actual.AllElements).Mesh!.Vertices);
        }
    }

    private static string MirroredChannelStep(IfcSchema schema) => DerivedChannelStep(schema, false)
        .Replace("IFCDERIVEDPROFILEDEF", "IFCMIRROREDPROFILEDEF", StringComparison.Ordinal)
        .Replace(",#900026,$)", ",*,$)", StringComparison.Ordinal);

    private static string DerivedChannelStep(IfcSchema schema, bool nonUniform)
    {
        string step = CreateStep(schema)
            .Replace("(3.,1.)", "(100.,10.)", StringComparison.Ordinal)
            .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((0.8,0.6))", StringComparison.Ordinal)
            .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
                "IFCDERIVEDPROFILEDEF(.AREA.,'B',#900025,#900026,$)", StringComparison.Ordinal);
        string operation = nonUniform
            ? "IFCCARTESIANTRANSFORMATIONOPERATOR2DNONUNIFORM($,#900024,#900023,2.,3.)"
            : "IFCCARTESIANTRANSFORMATIONOPERATOR2D(#900024,#900027,#900023,2.)";
        string records = $"""
            #900023=IFCCARTESIANPOINT((7.,11.));
            #900024=IFCDIRECTION((-1.,0.));
            #900025=IFCUSHAPEPROFILEDEF(.AREA.,'Parent',#900012,4.,3.,0.5,0.5,$,$,${(schema == IfcSchema.Ifc2x3 ? ",0.75" : "")});
            #900026={operation};
            #900027=IFCDIRECTION((0.,1.));
            """;
        return step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), records + "\n");
    }

    private static string AsymmetricSectionStep(IfcSchema schema, string dimensions, string? modifiers = null) => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            $"IFCASYMMETRICISHAPEPROFILEDEF(.AREA.,'B',#900012,{dimensions},{modifiers ?? (schema == IfcSchema.Ifc2x3 ? "$" : "$,$,$,$")})",
            StringComparison.Ordinal);

    private static void AssertNondegenerateUSectionFaces(IfcMesh mesh)
    {
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.Indices[i]];
            var b = mesh.Vertices[mesh.Indices[i + 1]];
            var c = mesh.Vertices[mesh.Indices[i + 2]];
            double longest = Math.Max((b - a).Length, Math.Max((c - b).Length, (a - c).Length));
            Assert.True(IfcVector3.Cross(b - a, c - a).Length > 1e-12 * longest * longest);
        }
    }

    private static string USectionStep(IfcSchema schema, string dimensions, string modifiers = "$,$") => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            $"IFCUSHAPEPROFILEDEF(.AREA.,'B',#900012,{dimensions},{modifiers}" +
            (schema == IfcSchema.Ifc2x3 ? ",$)" : ")"), StringComparison.Ordinal);

    private static string ISectionStep(IfcSchema schema, string dimensions, string modifiers = "$,$") => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            $"IFCISHAPEPROFILEDEF(.AREA.,'B',#900012,{dimensions}" +
            (schema == IfcSchema.Ifc2x3 ? ")" : $",{modifiers})"), StringComparison.Ordinal);

    private static string ChannelStep(IfcSchema schema, bool bends) => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            $"IFCCSHAPEPROFILEDEF(.AREA.,'B',#900012,4.,3.,0.25,1.,{(bends ? "0.2" : "$")}" +
            (schema == IfcSchema.Ifc2x3 ? ",$)" : ")"), StringComparison.Ordinal);

    private static string TeeStep(IfcSchema schema, bool fillet) => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            $"IFCTSHAPEPROFILEDEF(.AREA.,'B',#900012,3.,4.,0.5,0.5,{(fillet ? "0.2" : "$")},$,$,$,$" +
            (schema == IfcSchema.Ifc2x3 ? ",$)" : ")"), StringComparison.Ordinal);

    private static string HollowRectangleStep(IfcSchema schema, bool fillets) => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            fillets ? "IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,'B',#900012,4.,2.,0.25,0.25,0.5)" :
            "IFCRECTANGLEHOLLOWPROFILEDEF(.AREA.,'B',#900012,4.,2.,0.25,$,$)", StringComparison.Ordinal)
        .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((0.8,0.6))", StringComparison.Ordinal);

    private static string RoundedRectangleStep(IfcSchema schema) => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            "IFCROUNDEDRECTANGLEPROFILEDEF(.AREA.,'B',#900012,4.,2.,0.5)", StringComparison.Ordinal)
        .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((0.8,0.6))", StringComparison.Ordinal);

    private static string TrapeziumStep(IfcSchema schema) => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            "IFCTRAPEZIUMPROFILEDEF(.AREA.,'B',#900012,8.,3.,4.,-2.)", StringComparison.Ordinal);

    private static string EllipseStep(IfcSchema schema) => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            "IFCELLIPSEPROFILEDEF(.AREA.,'B',#900012,2.,1.)", StringComparison.Ordinal)
        .Replace("IFCDIRECTION((0.,1.))", "IFCDIRECTION((0.8,0.6))", StringComparison.Ordinal);

    private static string CircularStep(IfcSchema schema) => CreateStep(schema)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'A',#900011,2.,2.)",
            "IFCCIRCLEPROFILEDEF(.AREA.,'A',#900011,1.)", StringComparison.Ordinal)
        .Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            "IFCCIRCLEHOLLOWPROFILEDEF(.AREA.,'B',#900012,2.,0.5)", StringComparison.Ordinal);

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false, false, false)]
    [InlineData(IfcSchema.Ifc4, false, false, true)]
    [InlineData(IfcSchema.Ifc4, true, true, false)]
    [InlineData(IfcSchema.Ifc4, true, false, true)]
    public void CenterlineAndRectangle_KeepSeparateClosedCaps(IfcSchema schema, bool indexed, bool shear, bool straight)
    {
        string points = straight ? "(2.,0.),(4.,0.),(6.,0.)" : "(2.,0.),(4.,0.),(6.,0.),(6.,3.)";
        string step = CenterlineStep(schema, points, "2.", indexed);
        if (shear)
            step = step.Replace("#900008,#900009,3.", "#900008,#900030,3.", StringComparison.Ordinal)
                .Replace("#900009=IFCDIRECTION((0.,0.,1.));", "#900009=IFCDIRECTION((0.,0.,1.));\n#900030=IFCDIRECTION((0.6,0.,0.8));", StringComparison.Ordinal);

        var model = Read(step);
        Check(model);
        Check(Read(model.ToStepString()));

        void Check(IfcModel value)
        {
            Assert.Empty(value.RepresentationImportWarnings);
            var element = Assert.Single(value.AllElements);
            Assert.Null(element.Solid);
            var mesh = Assert.IsType<IfcMesh>(element.Mesh);
            Assert.Equal(3 * (4 + (straight ? 8 : 14)) * (shear ? 0.8 : 1), IfcQuantityCalculator.ComputeMeshVolume(mesh), 9);
            GeometryItemFile.AssertClosed(mesh);
            AssertNondegenerateUSectionFaces(mesh);
            GeometryItemFile.AssertBox(mesh, new(straight ? 19 : 17, 26, 4),
                new(21, (straight ? 36 : 37) + (shear ? 1.8 : 0), shear ? 6.4 : 7));
            if (!straight)
                Assert.Contains(new IfcVector3(19, 35, 4), mesh.Vertices); // Inside miter.
        }
    }

    [Theory]
    [InlineData("(-4.,0.),(-2.,0.),(2.,0.)", "2.")] // Overlap with first section.
    [InlineData("(-2.,0.),(2.,0.)", "2.")] // Touching end.
    [InlineData("(2.,0.),(6.,0.),(2.,0.)", "2.")] // Closed/reversed.
    [InlineData("(2.,0.),(6.,4.),(2.,4.),(6.,0.)", "0.2")] // Self-crossing.
    [InlineData("(2.,0.),(6.,0.),(6.,3.)", "8.")] // Thick offset doubles back.
    [InlineData("(2.,0.),(6.,0.)", "0.")]
    [InlineData("(2.,0.),(6.,0.)", "-1.")]
    [InlineData("(2.,0.,0.),(6.,0.,0.)", "2.")] // Not a 2D curve.
    public void InvalidOrTouchingCenterline_SkipsWholeComposite(string points, string thickness) =>
        AssertSkipped(Read(CenterlineStep(IfcSchema.Ifc4, points, thickness, indexed: false)));

    [Theory]
    [InlineData("IFCLINEINDEX((1,2)),IFCLINEINDEX((3,4))")]
    [InlineData("IFCARCINDEX((1,2,3)),IFCLINEINDEX((3,4))")]
    public void UnsupportedCenterlineSegments_SkipWholeComposite(string segments) =>
        AssertSkipped(Read(CenterlineStep(IfcSchema.Ifc4, "(2.,0.),(4.,0.),(6.,0.),(6.,3.)", "2.", indexed: true)
            .Replace("IFCLINEINDEX((1,2,3,4))", segments, StringComparison.Ordinal)));

    [Fact]
    public void MalformedCenterlineProfile_SkipsWholeComposite() =>
        AssertSkipped(Read(CenterlineStep(IfcSchema.Ifc4, "(2.,0.),(6.,0.)", "2.,$", indexed: false)));

    [Theory]
    [InlineData(0.01, 0.001, 0.3, 0)]
    [InlineData(0.01, 0.005, 0.3, 1000)]
    [InlineData(1, 1, 2.3, 0)]
    public void RedundantCenterlineSamples_DoNotCreateNearDegenerateCaps(double scale, double thickness,
        double angle, double offset)
    {
        var (sin, cos) = Math.SinCos(angle);
        string Point(double x) => FormattableString.Invariant($"({100 + x * scale * cos:R},{offset + x * scale * sin:R})");
        string step = CenterlineStep(IfcSchema.Ifc4, string.Join(",", Point(0), Point(2), Point(4)),
            thickness.ToString("R", System.Globalization.CultureInfo.InvariantCulture), indexed: false);
        var model = Read(step);
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        Assert.Equal(24, mesh.TriangleCount);
        Assert.Equal(3 * (4 + 4 * scale * thickness), IfcQuantityCalculator.ComputeMeshVolume(mesh), 8);
        GeometryItemFile.AssertClosed(mesh);
        AssertNondegenerateUSectionFaces(mesh);
    }

    [Fact]
    public void DeliberateSmallCenterlineBend_IsNotRemoved()
    {
        var model = Read(CenterlineStep(IfcSchema.Ifc4, "(2.,0.),(6.,0.),(10.,0.00001)", "0.5", indexed: false));
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        Assert.Equal(32, mesh.TriangleCount);
        GeometryItemFile.AssertClosed(mesh);
        AssertNondegenerateUSectionFaces(mesh);
    }

    [Fact]
    public void CompositeCenterlineCollapsedAtDistantPlacement_SkipsWholeSweep() =>
        AssertSkipped(Read(CenterlineStep(IfcSchema.Ifc4, "(2.,0.),(6.,0.)", "0.001", indexed: false)
            .Replace("(20.,30.,4.)", "(1.E16,30.,4.)", StringComparison.Ordinal)));

    [Fact]
    public void CompositeCenterlineRoundedCollinearSamples_DoNotCollapseAtPlacement()
    {
        const string points =
            "(1000.,1000.),(999.040589,1000.282011),(998.081178,1000.564023)," +
            "(997.121767,1000.846034),(996.162356,1001.128046)";
        var model = Read(CenterlineStep(IfcSchema.Ifc4, points, "0.1", indexed: false)
            .Replace("#900003,#900004", "#900004,#900003", StringComparison.Ordinal)
            .Replace("#900006=IFCCARTESIANPOINT((20.,30.,4.));", "#900006=IFCCARTESIANPOINT((0.,0.,0.));", StringComparison.Ordinal)
            .Replace("#900008=IFCAXIS2PLACEMENT3D(#900006,#900009,#900007);", "#900008=IFCAXIS2PLACEMENT3D(#900006,$,$);", StringComparison.Ordinal));
        Assert.Empty(model.RepresentationImportWarnings);
        var mesh = Assert.IsType<IfcMesh>(Assert.Single(model.AllElements).Mesh);
        Assert.Equal(48, mesh.TriangleCount);
        Assert.Equal(3 * (4 + 0.4), IfcQuantityCalculator.ComputeMeshVolume(mesh), 3);
        GeometryItemFile.AssertClosed(mesh);
        AssertNondegenerateUSectionFaces(mesh);
    }

    private static string CenterlineStep(IfcSchema schema, string points, string thickness, bool indexed)
    {
        string step = CreateStep(schema).Replace("IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.)",
            $"IFCCENTERLINEPROFILEDEF(.AREA.,'Strip',#900020,{thickness})", StringComparison.Ordinal);
        string[] coordinates = Regex.Matches(points, @"\([^()]+\)").Select(m => m.Value).ToArray();
        string records;
        if (indexed)
        {
            string indices = string.Join(",", Enumerable.Range(1, coordinates.Length));
            records = $"#900021=IFCCARTESIANPOINTLIST2D(({points}));\n#900020=IFCINDEXEDPOLYCURVE(#900021,(IFCLINEINDEX(({indices}))),.F.);\n";
        }
        else
        {
            var ids = Enumerable.Range(900021, coordinates.Length).ToArray();
            records = string.Join("\n", ids.Zip(coordinates, (id, point) => $"#{id}=IFCCARTESIANPOINT({point});"))
                + $"\n#900020=IFCPOLYLINE(({string.Join(",", ids.Select(id => $"#{id}"))}));\n";
        }
        return step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), records);
    }

    private static void AssertSkipped(IfcModel model)
    {
        Assert.Null(Assert.Single(model.AllElements).Mesh);
        var warning = Assert.Single(model.RepresentationImportWarnings);
        Assert.Equal("IFCCOMPOSITEPROFILEDEF", warning.SweptProfileType);
        Assert.Equal(900005, warning.SweptProfileId);
    }

    private static IfcMesh AssertGeometry(IfcModel model)
    {
        var element = Assert.Single(model.AllElements);
        Assert.Null(element.Solid);
        var mesh = Assert.IsType<IfcMesh>(element.Mesh);
        Assert.Empty(model.RepresentationImportWarnings);
        Assert.Equal(new IfcVector3(18, 26, 4), mesh.BoundingBox.Min);
        Assert.Equal(new IfcVector3(21, 35, 7), mesh.BoundingBox.Max);
        Assert.Equal(36, IfcQuantityCalculator.ComputeMeshVolume(mesh), 9);
        Assert.Equal(84, IfcQuantityCalculator.ComputeMeshSurfaceArea(mesh), 9);

        // Each triangle stays inside one shell; the gap from X=-2 to X=1 in profile coordinates stays empty.
        var parts = new int[2];
        var edges = new Dictionary<(int, int), int>();
        void Edge(int a, int b) => edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            int a = mesh.Indices[i], b = mesh.Indices[i + 1], c = mesh.Indices[i + 2];
            var ys = new[] { mesh.Vertices[a].Y, mesh.Vertices[b].Y, mesh.Vertices[c].Y };
            Assert.True(ys.All(y => y <= 28) || ys.All(y => y >= 31));
            parts[ys[0] <= 28 ? 0 : 1]++;
            Edge(a, b);
            Edge(b, c);
            Edge(c, a);
        }
        Assert.Equal([12, 12], parts);
        foreach (var (edge, count) in edges)
        {
            Assert.Equal(1, count);
            Assert.Equal(1, edges.GetValueOrDefault((edge.Item2, edge.Item1)));
        }
        return mesh;
    }

    private static IfcModel Read(string step) => IfcModel.Open(new StringReader(step));

    private static string CreateStep(IfcSchema schema)
    {
        var seed = IfcModel.Create("Composite sweep", schema);
        seed.AddExtrudedRectangle("Twin extrusion", 2, 2, 3, ifcType: "IFCBEAM");
        string step = Regex.Replace(seed.ToStepString(), @"IFCEXTRUDEDAREASOLID\([^;]+\);",
            "IFCEXTRUDEDAREASOLID(#900005,#900008,#900009,3.);");
        const string records = """
            #900001=IFCCARTESIANPOINT((-3.,0.));
            #900002=IFCCARTESIANPOINT((3.,1.));
            #900010=IFCDIRECTION((0.,1.));
            #900011=IFCAXIS2PLACEMENT2D(#900001,$);
            #900012=IFCAXIS2PLACEMENT2D(#900002,#900010);
            #900003=IFCRECTANGLEPROFILEDEF(.AREA.,'A',#900011,2.,2.);
            #900004=IFCRECTANGLEPROFILEDEF(.AREA.,'B',#900012,2.,4.);
            #900005=IFCCOMPOSITEPROFILEDEF(.AREA.,'Twin',(#900003,#900004),$);
            #900006=IFCCARTESIANPOINT((20.,30.,4.));
            #900007=IFCDIRECTION((0.,1.,0.));
            #900009=IFCDIRECTION((0.,0.,1.));
            #900008=IFCAXIS2PLACEMENT3D(#900006,#900009,#900007);
            """;
        return step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), records + "\n");
    }
}
