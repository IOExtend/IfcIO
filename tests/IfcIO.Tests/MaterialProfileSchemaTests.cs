using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public sealed class MaterialProfileSchemaTests
{
    [Theory]
    [InlineData("CENTI", IfcLengthUnit.Metre, 0.01)]
    [InlineData("MILLI", IfcLengthUnit.Millimetre, 1)]
    public void RoundTrip_UsesTheSameLengthUnitForBodiesAndMaterials(string prefix, IfcLengthUnit unit, double scale)
    {
        var seed = IfcModel.Create("Material units", IfcSchema.Ifc4);
        seed.LengthUnit = IfcLengthUnit.Millimetre;
        var steel = new IfcMaterial { Name = "Steel" };
        var slab = seed.AddExtrudedRectangle("Slab", 100, 100, 10, ifcType: "IFCSLAB");
        slab.MaterialLayerSet = new(new IfcMaterialLayerSet("Layers", [new(steel, 10)]), -2, ".AXIS3.");
        var beam = seed.AddExtrudedRectangle("Beam", 20, 30, 100, ifcType: "IFCBEAM");
        Assert.IsType<IfcRectangleProfileDef>(beam.Solid!.Profile).Position = new IfcVector3(4, -5, 0);
        beam.MaterialProfileSet = new(new IfcMaterialProfileSet("Section", [new(beam.Solid.Profile, steel)]), 8);
        string source = seed.ToStepString();
        var records = StepReader.Read(new StringReader(source));
        var layer = Assert.Single(records.OfType("IFCMATERIALLAYER"));
        var usage = Assert.Single(records.OfType("IFCMATERIALLAYERSETUSAGE"));
        var profileUsage = Assert.Single(records.OfType("IFCMATERIALPROFILESETUSAGE"));
        source = source.Replace(".LENGTHUNIT.,.MILLI.,.METRE.", $".LENGTHUNIT.,.{prefix}.,.METRE.", StringComparison.Ordinal)
            .Replace($"#{layer.Id}=IFCMATERIALLAYER({layer.RawArgs});",
                $"#{layer.Id}=IFCMATERIALLAYERWITHOFFSETS({layer.RawArgs},.AXIS1.,(-3.,6.));", StringComparison.Ordinal)
            .Replace($"#{usage.Id}=IFCMATERIALLAYERSETUSAGE({usage.RawArgs});",
                $"#{usage.Id}=IFCMATERIALLAYERSETUSAGE({string.Join(',', usage.Arguments.Take(4))},100.);", StringComparison.Ordinal)
            .Replace($"#{profileUsage.Id}=IFCMATERIALPROFILESETUSAGE({profileUsage.RawArgs});",
                $"#{profileUsage.Id}=IFCMATERIALPROFILESETUSAGE({profileUsage.GetRaw(0)},8,100.);", StringComparison.Ordinal);
        var imported = IfcModel.Open(new StringReader(source));
        Check(imported, unit, scale);
        Check(IfcModel.Open(new StringReader(imported.ToStepString())), unit, scale);
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var merge = IfcPatch.Merge([target, imported]);
        Check(IfcModel.Open(new StringReader(merge.ToStepString())), IfcLengthUnit.Millimetre, scale * (unit == IfcLengthUnit.Metre ? 1000 : 1));

        static void Check(IfcModel model, IfcLengthUnit expectedUnit, double factor)
        {
            Assert.Equal(expectedUnit, model.LengthUnit);
            var slab = model.AllElements.Single(e => e.Name == "Slab");
            var layerUsage = slab.MaterialLayerSet!;
            var layer = Assert.Single(layerUsage.ForLayerSet.Layers);
            var slabVertices = slab.GetEffectiveMesh()!.Vertices;
            Assert.Equal(10 * factor, slabVertices.Max(v => v.Z) - slabVertices.Min(v => v.Z), 10);
            Assert.Equal(10 * factor, layer.LayerThickness, 10);
            Assert.Equal(-2 * factor, layerUsage.OffsetFromReferenceLine, 10);
            Assert.Equal(100 * factor, layerUsage.ReferenceExtent!.Value, 10);
            Assert.Equal((".AXIS1.", -3 * factor, 6 * factor), layer.EdgeOffsets);
            var beam = model.AllElements.Single(e => e.Name == "Beam");
            var profileUsage = beam.MaterialProfileSet!;
            var profile = Assert.IsType<IfcRectangleProfileDef>(Assert.Single(profileUsage.ForProfileSet.MaterialProfiles).Profile);
            Assert.Equal(100 * factor, profileUsage.ReferenceExtent!.Value, 10);
            Assert.Equal(20 * factor, profile.XDim, 10);
            Assert.Equal(30 * factor, profile.YDim, 10);
            Assert.Equal(new IfcVector3(4 * factor, -5 * factor, 0), profile.Position);
            var vertices = beam.GetEffectiveMesh()!.Vertices;
            Assert.Equal(profile.XDim, vertices.Max(v => v.X) - vertices.Min(v => v.X), 10);
            Assert.Equal(profile.YDim, vertices.Max(v => v.Y) - vertices.Min(v => v.Y), 10);
        }
    }

    [Fact]
    public void Save_Ifc2x3_WritesTheMaterialsOfAMergedProfileSetAsAList()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, 1000, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(
            new IfcMaterialProfileSet("Profile", [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]), 8);
        var opened = IfcModel.Open(new StringReader(model.ToStepString()));
        var merged = IfcPatch.Merge([IfcModel.Create("Target", IfcSchema.Ifc4), opened]);
        Assert.Contains("IFCMATERIALPROFILESETUSAGE", merged.ToStepString(), StringComparison.Ordinal);

        merged.Schema = IfcSchema.Ifc2x3;
        string saved = merged.ToStepString();
        Assert.DoesNotContain("IFCMATERIALPROFILE", saved, StringComparison.Ordinal);
        Assert.Contains("IFCMATERIALLIST", saved, StringComparison.Ordinal);
        Assert.Contains("'Profile'", Assert.Single(merged.SaveWarnings), StringComparison.Ordinal);
        var written = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Null(written.MaterialProfileSet);
        Assert.Equal("Steel", Assert.Single(written.MaterialConstituentSet!.Constituents).Material.Name);

        // The model itself still has the profiles for a later IFC4 save.
        merged.Schema = IfcSchema.Ifc4;
        Assert.Contains("IFCMATERIALPROFILESETUSAGE", merged.ToStepString(), StringComparison.Ordinal);
        Assert.Empty(merged.SaveWarnings);
    }

    [Fact]
    public void Merge_ConvertsMaterialProfilesFromAnotherLengthUnit()
    {
        var model = IfcModel.Create("Metres", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        var profile = new IfcRectangleProfileDef(0.2, 0.3) { Position = new IfcVector3(0.025, 0.05, 0) };
        var set = new IfcMaterialProfileSet("Profile", [new(profile, new IfcMaterial { Name = "Steel" }, "Web") { Category = "Load" }]);
        foreach (string name in new[] { "Beam A", "Beam B" })
            model.AddExtrudedRectangle(name, 0.2, 0.3, 1.5, ifcType: "IFCBEAM").MaterialProfileSet = new IfcMaterialProfileSetUsage(set, 8);
        string source = model.ToStepString();
        Assert.Contains(",8,$);", source, StringComparison.Ordinal);
        var opened = IfcModel.Open(new StringReader(source.Replace(",8,$);", ",8,1.5);", StringComparison.Ordinal)));
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;

        string saved = IfcPatch.Merge([target, opened]).ToStepString();
        Assert.All(StepReader.Read(new StringReader(saved)).OfType("IFCMATERIALPROFILESETUSAGE"),
            usage => Assert.Equal((8, 1500.0), (usage.GetInt(1), usage.GetReal(2))));
        var usages = IfcModel.Open(new StringReader(saved)).AllElements.Select(element => element.MaterialProfileSet!).ToArray();
        Assert.Equal(2, usages.Length);
        Assert.Same(usages[0].ForProfileSet, usages[1].ForProfileSet);
        var member = Assert.Single(usages[0].ForProfileSet.MaterialProfiles);
        Assert.Equal(("Web", "Load", "Steel"), (member.Name, member.Category, member.Material!.Name));
        var converted = Assert.IsType<IfcRectangleProfileDef>(member.Profile);
        Assert.Equal((200.0, 300.0), (converted.XDim, converted.YDim));
        Assert.Equal(new IfcVector3(25, 50, 0), converted.Position);

        var original = Assert.Single(opened.AllElements.First().MaterialProfileSet!.ForProfileSet.MaterialProfiles);
        Assert.Equal(0.2, Assert.IsType<IfcRectangleProfileDef>(original.Profile).XDim);
    }

    [Theory]
    [InlineData(0, "save")]
    [InlineData(0, "merge")]
    [InlineData(1, "save")]
    [InlineData(1, "extract")]
    [InlineData(1, "merge")]
    [InlineData(2, "merge")]
    public void RoundTrip_KeepsSharedMaterialAndClippedSweepProfile(int clips, string operation)
    {
        var model = IfcModel.Create("Metres", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        var beam = model.AddExtrudedRectangle("Beam", 0.2, 0.3, 1.5, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(
            new IfcMaterialProfileSet("Section", [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]));
        string source = model.ToStepString();
        var step = Read(source);
        var sweep = Assert.Single(step.OfType("IFCEXTRUDEDAREASOLID"));
        var shape = Assert.Single(step.OfType("IFCSHAPEREPRESENTATION"), r => r.GetString(1) == "Body");
        int item = sweep.Id;
        for (int i = 0; i < clips; i++)
        {
            int id = step.Entities.Keys.Max() + 1 + 5 * i;
            string height = i == 0 ? "1.25" : "0.75";
            source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
                #{id}=IFCCARTESIANPOINT((0.,0.,{height}));
                #{id + 1}=IFCAXIS2PLACEMENT3D(#{id},$,$);
                #{id + 2}=IFCPLANE(#{id + 1});
                #{id + 3}=IFCHALFSPACESOLID(#{id + 2},.F.);
                #{id + 4}=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#{item},#{id + 3});

                """);
            item = id + 4;
        }
        if (clips != 0)
            source = source.Replace($"#{shape.Id}=IFCSHAPEREPRESENTATION({shape.RawArgs});",
                $"#{shape.Id}=IFCSHAPEREPRESENTATION({shape.GetRaw(0)},'Body','Clipping',(#{item}));", StringComparison.Ordinal);
        Check(source, 1);

        var imported = Open(source);
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        var result = operation switch
        {
            "extract" => IfcPatch.Extract(imported, _ => true),
            "merge" => IfcPatch.Merge([target, imported]),
            _ => imported,
        };
        double scale = operation == "merge" ? 1000 : 1;
        string output = result.ToStepString();
        Assert.Empty(result.SaveWarnings);
        Check(output, scale);
        Check(Open(output).ToStepString(), scale);

        void Check(string text, double expectedScale)
        {
            var records = Read(text);
            var product = Assert.Single(records.OfType("IFCBEAM"));
            var productShape = records.Find(product.GetRef(6))!;
            var body = Assert.Single(productShape.GetRefList(2).Select(id => records.Find(id)!), r => r.GetString(1) == "Body");
            var operand = records.Find(Assert.Single(body.GetRefList(3)))!;
            for (int i = 0; i < clips; i++)
            {
                Assert.Equal("IFCBOOLEANCLIPPINGRESULT", operand.Type);
                operand = records.Find(operand.GetRef(1))!;
            }
            Assert.Equal("IFCEXTRUDEDAREASOLID", operand.Type);
            var association = Assert.Single(records.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(product.Id));
            var usage = records.Find(association.GetRef(5))!;
            Assert.Equal("IFCMATERIALPROFILESETUSAGE", usage.Type);
            var set = records.Find(usage.GetRef(0))!;
            var member = records.Find(Assert.Single(set.GetRefList(2)))!;
            Assert.Equal(operand.GetRef(0), member.GetRef(3));
            var rectangle = records.Find(member.GetRef(3))!;
            Assert.Equal(0.2 * expectedScale, rectangle.GetReal(3));
            Assert.Equal(0.3 * expectedScale, rectangle.GetReal(4));
            var reopened = Open(text);
            Assert.Equal(expectedScale == 1 ? IfcLengthUnit.Metre : IfcLengthUnit.Millimetre, reopened.LengthUnit);
            Assert.Empty(reopened.BooleanImportWarnings);
            var mesh = Assert.IsType<IfcMesh>(Assert.Single(reopened.AllElements).GetEffectiveMesh());
            double height = clips switch { 0 => 1.5, 1 => 1.25, _ => 0.75 };
            double volume = 0.2 * 0.3 * height * expectedScale * expectedScale * expectedScale;
            Assert.Equal(volume, BooleanOperandTests.Volume(mesh), volume * 1e-9);
        }

        static StepFile Read(string text)
        {
            using var reader = new StringReader(text);
            return StepReader.Read(reader);
        }

        static IfcModel Open(string text)
        {
            using var reader = new StringReader(text);
            return IfcModel.Open(reader);
        }
    }

    [Theory]
    [InlineData(IfcLengthUnit.Metre, IfcLengthUnit.Millimetre, 1e308, 0, null)]
    [InlineData(IfcLengthUnit.Millimetre, IfcLengthUnit.Metre, double.Epsilon, 0, null)]
    [InlineData(IfcLengthUnit.Metre, IfcLengthUnit.Millimetre, 1, 1e308, null)]
    [InlineData(IfcLengthUnit.Millimetre, IfcLengthUnit.Metre, 1, double.Epsilon, null)]
    [InlineData(IfcLengthUnit.Metre, IfcLengthUnit.Millimetre, 1e304, 0, 1e307)]
    public void Merge_ChecksMaterialProfileLengthsEvenWithoutABody(
        IfcLengthUnit sourceUnit, IfcLengthUnit targetUnit, double width, double offset, double? expectedWidth)
    {
        var source = IfcModel.Create("Source", IfcSchema.Ifc4);
        source.LengthUnit = sourceUnit;
        var beam = source.AddStorey("Level").AddBeam("Beam");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Section",
            [new(new IfcRectangleProfileDef(width, 1, new IfcVector3(offset, 0, 0)), new IfcMaterial { Name = "Steel" }, "Web")]));
        var opened = IfcModel.Open(new StringReader(source.ToStepString()));
        var imported = Assert.Single(opened.AllElements);
        Assert.Null(imported.GetEffectiveMesh());
        var profile = Assert.IsType<IfcRectangleProfileDef>(Assert.Single(imported.MaterialProfileSet!.ForProfileSet.MaterialProfiles).Profile);
        Assert.Equal(width, profile.XDim);
        Assert.Equal(offset, profile.Position.X);
        var target = IfcModel.Create("Target", IfcSchema.Ifc4);
        target.LengthUnit = targetUnit;

        if (expectedWidth is double expected)
        {
            var merged = IfcPatch.Merge([target, opened]);
            var saved = StepReader.Read(new StringReader(merged.ToStepString()));
            var materialProfile = Assert.Single(saved.OfType("IFCMATERIALPROFILE"));
            Assert.Equal(expected, saved.Find(materialProfile.GetRef(3))!.GetReal(3));
            Assert.Empty(merged.SaveWarnings);
        }
        else
        {
            var error = Assert.Throws<InvalidDataException>(() => IfcPatch.Merge([target, opened]));
            Assert.Contains("'Web'", error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_ReportsCompositeProfileLossAndKeepsBothMaterials(bool merge)
    {
        var seed = IfcModel.Create("Composite", IfcSchema.Ifc4);
        seed.LengthUnit = IfcLengthUnit.Metre;
        seed.AddExtrudedRectangle("Beam", 2, 2, 3, ifcType: "IFCBEAM");
        string source = seed.ToStepString();
        var input = StepReader.Read(new StringReader(source));
        var sweep = Assert.Single(input.OfType("IFCEXTRUDEDAREASOLID"));
        var occurrence = Assert.Single(input.OfType("IFCBEAM"));
        source = source.Replace($"IFCEXTRUDEDAREASOLID({sweep.RawArgs});",
            $"IFCEXTRUDEDAREASOLID(#900005,{string.Join(',', sweep.Arguments.Skip(1))});", StringComparison.Ordinal);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900001=IFCCARTESIANPOINT((3.,0.));
            #900002=IFCAXIS2PLACEMENT2D(#900001,$);
            #900004=IFCRECTANGLEPROFILEDEF(.AREA.,'Right',#900002,2.,2.);
            #900005=IFCCOMPOSITEPROFILEDEF(.AREA.,'Twin',(#{sweep.GetRef(0)},#900004),$);
            #900006=IFCMATERIAL('Steel',$,$);
            #900007=IFCMATERIAL('Aluminium',$,$);
            #900008=IFCMATERIALPROFILE('Left',$,#900006,#{sweep.GetRef(0)},$,'Web');
            #900009=IFCMATERIALPROFILE('Right',$,#900007,#900004,$,'Flange');
            #900013=IFCRECTANGLEPROFILEDEF(.AREA.,'Different profile',#900002,1.,1.);
            #900014=IFCCOMPOSITEPROFILEDEF(.AREA.,'Different composite',(#{sweep.GetRef(0)},#900013),$);
            #900010=IFCMATERIALPROFILESET('Twin',$,(#900008,#900009),/* composite */#900014);
            #900011=IFCMATERIALPROFILESETUSAGE(#900010,5,$);
            #900012=IFCRELASSOCIATESMATERIAL('{IfcGuid.NewGuid()}',$,$,$,(#{occurrence.Id}),#900011);

            """);
        var model = IfcModel.Open(new StringReader(source));
        Assert.Empty(model.RepresentationImportWarnings);
        Assert.Equal(2, Assert.Single(model.AllElements).MaterialProfileSet!.ForProfileSet.MaterialProfiles.Count);
        double scale = merge ? 1000 : 1;
        if (merge)
        {
            var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
            target.LengthUnit = IfcLengthUnit.Millimetre;
            model = IfcPatch.Merge([target, model]);
        }

        for (int pass = 0; pass < 2; pass++)
        {
            string saved = model.ToStepString();
            if (pass == 0)
                Assert.Contains("composite profile", Assert.Single(model.SaveWarnings), StringComparison.OrdinalIgnoreCase);
            else
                Assert.Empty(model.SaveWarnings);
            var written = StepReader.Read(new StringReader(saved));
            var association = ReadMaterialAssociation(written);
            Assert.Equal("IFCMATERIALCONSTITUENTSET", association.Type);
            Assert.Equal<(string?, string?, string?)>([("Steel", "Left", "Web"), ("Aluminium", "Right", "Flange")],
                association.GetRefList(2).Select(id => written.Find(id)).Select(member =>
                    (written.Find(member!.GetRef(2))!.GetString(0), member.GetString(0), member.GetString(4))));
            Assert.Empty(written.OfType("IFCMATERIALPROFILESET"));
            model = IfcModel.Open(new StringReader(saved));
            var reopened = Assert.Single(model.AllElements);
            Assert.Equal(occurrence.GetString(0), reopened.GlobalId);
            var mesh = Assert.IsType<IfcMesh>(reopened.GetEffectiveMesh());
            Assert.Equal(new IfcVector3(-scale, -scale, 0), mesh.BoundingBox.Min);
            Assert.Equal(new IfcVector3(4 * scale, scale, 3 * scale), mesh.BoundingBox.Max);
            Assert.Equal(24 * scale * scale * scale, IfcQuantityCalculator.ComputeMeshVolume(mesh), 5);
        }
    }

    [Theory]
    [InlineData(false, "0.1", true)]
    [InlineData(true, "0.1", true)]
    [InlineData(false, @"\N\0.1", true)]
    [InlineData(true, @"\F\0.1", true)]
    [InlineData(false, "0.", false)]
    [InlineData(true, "0.", false)]
    [InlineData(false, "1.E+999", false)]
    public void Save_ImportMaterialProfileDimensionsAsTokens(bool ellipse, string dimension, bool keepProfile)
    {
        var seed = IfcModel.Create("Source", IfcSchema.Ifc4);
        seed.LengthUnit = IfcLengthUnit.Metre;
        var beam = seed.AddStorey("Level").AddBeam("Beam", new IfcExtrudedAreaSolid(new IfcRectangleProfileDef(1, 2), 3).ToMesh());
        IfcProfileDef profile = ellipse ? new IfcEllipseProfileDef(0.1, 0.2) : new IfcRectangleProfileDef(0.1, 0.2);
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Section",
            [new(profile, new IfcMaterial { Name = "Steel" }, "Web") { Category = "Load" }]));
        string source = seed.ToStepString();
        string decorated = source.Replace(",0.1,0.2);", $",{dimension},0.2);", StringComparison.Ordinal);
        if (dimension != "0.1") Assert.NotEqual(source, decorated);
        var opened = IfcModel.Open(new StringReader(decorated));
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;

        CheckSave(opened, 0.1);
        CheckSave(IfcPatch.Extract(opened, _ => true), 0.1);
        CheckSave(IfcPatch.Merge([target, opened]), 100);

        void CheckSave(IfcModel model, double expected)
        {
            var written = StepReader.Read(new StringReader(model.ToStepString()));
            var assignment = ReadMaterialAssociation(written);
            if (keepProfile)
            {
                Assert.Empty(model.SaveWarnings);
                Assert.Equal("IFCMATERIALPROFILESETUSAGE", assignment.Type);
                var set = written.Find(assignment.GetRef(0))!;
                var member = written.Find(Assert.Single(set.GetRefList(2)))!;
                var definition = written.Find(member.GetRef(3))!;
                Assert.Equal(ellipse ? "IFCELLIPSEPROFILEDEF" : "IFCRECTANGLEPROFILEDEF", definition.Type);
                Assert.Equal(expected, definition.GetReal(3));
            }
            else
            {
                Assert.Contains("'Section'", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
                Assert.Equal("IFCMATERIALCONSTITUENTSET", assignment.Type);
                var member = written.Find(Assert.Single(assignment.GetRefList(2)))!;
                Assert.Equal(("Steel", "Web", "Load"),
                    (written.Find(member.GetRef(2))!.GetString(0), member.GetString(0), member.GetString(4)));
            }
        }
    }

    [Theory]
    [InlineData("plain", true)]
    [InlineData("coordinate separator", true)]
    [InlineData("reference separator", true)]
    [InlineData("missing point", false)]
    [InlineData("missing coordinate", false)]
    public void Save_OnlyKeepsCompleteMaterialProfilePolylines(string spelling, bool complete)
    {
        var seed = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        seed.LengthUnit = IfcLengthUnit.Metre;
        seed.AddExtrudedRectangle("Beam", 4, 2, 3, ifcType: "IFCBEAM");
        string source = seed.ToStepString();
        var input = StepReader.Read(new StringReader(source));
        var sweep = Assert.Single(input.OfType("IFCEXTRUDEDAREASOLID"));
        var beam = Assert.Single(input.OfType("IFCBEAM"));
        string firstX = spelling switch
        {
            "coordinate separator" => @"\N\2.",
            "missing coordinate" => "$",
            _ => "2.",
        };
        string secondPoint = spelling switch
        {
            "reference separator" => @"\N\#900002",
            "missing point" => "#900099",
            _ => "#900002",
        };
        source = source.Replace($"IFCEXTRUDEDAREASOLID({sweep.RawArgs});",
            $"IFCEXTRUDEDAREASOLID(#900006,{string.Join(',', sweep.Arguments.Skip(1))});", StringComparison.Ordinal);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900001=IFCCARTESIANPOINT(({firstX},1.));
            #900002=IFCCARTESIANPOINT((6.,1.));
            #900003=IFCCARTESIANPOINT((6.,3.));
            #900004=IFCCARTESIANPOINT((2.,3.));
            #900005=IFCPOLYLINE((#900001,{secondPoint},#900003,#900004,#900001));
            #900006=IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,'Outline',#900005);
            #900007=IFCMATERIAL('Steel',$,$);
            #900008=IFCMATERIALPROFILE('Web',$,#900007,#900006,$,'Load');
            #900009=IFCMATERIALPROFILESET('Section',$,(#900008),$);
            #900010=IFCMATERIALPROFILESETUSAGE(#900009,$,$);
            #900011=IFCRELASSOCIATESMATERIAL('{IfcGuid.NewGuid()}',$,$,$,(#{beam.Id}),#900010);

            """);
        var opened = IfcModel.Open(new StringReader(source));
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        foreach (var (model, scale) in new[] { (opened, 1.0), (IfcPatch.Merge([target, opened]), 1000.0) })
        {
            string saved = model.ToStepString();
            var written = StepReader.Read(new StringReader(saved));
            var assignment = ReadMaterialAssociation(written);
            if (complete)
            {
                Assert.Empty(model.SaveWarnings);
                Assert.Equal("IFCMATERIALPROFILESETUSAGE", assignment.Type);
                var set = written.Find(assignment.GetRef(0))!;
                var member = written.Find(Assert.Single(set.GetRefList(2)))!;
                var definition = written.Find(member.GetRef(3))!;
                var ring = written.Find(definition.GetRef(2))!.GetRefList(0)
                    .Select(id => StepEntity.ParseArguments(written.Find(id)!.GetRaw(0)![1..^1])
                        .Select(value => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).ToArray();
                Assert.Equal<double[][]>([[2 * scale, scale], [6 * scale, scale], [6 * scale, 3 * scale],
                    [2 * scale, 3 * scale], [2 * scale, scale]], ring);
                var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
                var mesh = Assert.IsType<IfcMesh>(reopened.GetEffectiveMesh());
                Assert.Equal(24, IfcQuantityCalculator.ComputeMeshVolume(mesh) / (scale * scale * scale), 8);
            }
            else
            {
                Assert.Contains("'Section'", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
                Assert.Equal("IFCMATERIALCONSTITUENTSET", assignment.Type);
                var member = written.Find(Assert.Single(assignment.GetRefList(2)))!;
                Assert.Equal(("Steel", "Web", "Load"),
                    (written.Find(member.GetRef(2))!.GetString(0), member.GetString(0), member.GetString(4)));
                Assert.Empty(written.OfType("IFCEXTRUDEDAREASOLID"));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_ReportsIdsLabelsLostWhenReducingAProfileSet(bool withOffsets)
    {
        var seed = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        var beam = seed.AddExtrudedRectangle("Beam", 200, 300, 1000, ifcType: "IFCBEAM");
        var profile = beam.Solid!.Profile;
        beam.MaterialProfileSet = new(new IfcMaterialProfileSet("Section",
            [new(profile, new IfcMaterial { Name = "Steel" }, "Web"), new(profile, name: "Gap") { Category = "Clearance" }]));
        string source = seed.ToStepString();
        if (withOffsets)
        {
            var step = StepReader.Read(new StringReader(source));
            var gap = Assert.Single(step.OfType("IFCMATERIALPROFILE"), p => p.GetString(0) == "Gap");
            source = source.Replace($"IFCMATERIALPROFILE({gap.RawArgs});",
                $"IFCMATERIALPROFILEWITHOFFSETS({gap.RawArgs},(-10.,20.));", StringComparison.Ordinal);
        }
        var imported = IfcModel.Open(new StringReader(source));
        var target = IfcModel.Create("Metres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Metre;
        foreach (var candidate in new[] { imported, IfcPatch.Extract(imported, _ => true), IfcPatch.Merge([target, imported]) })
        {
            CheckIds(candidate, labelsMatch: true);
            string saved = candidate.ToStepString();
            var association = ReadMaterialAssociation(StepReader.Read(new StringReader(saved)));
            if (withOffsets)
            {
                string warning = Assert.Single(candidate.SaveWarnings);
                Assert.Contains("IDS", warning, StringComparison.Ordinal);
                Assert.Contains("'Gap'", warning, StringComparison.Ordinal);
                Assert.Contains("'Clearance'", warning, StringComparison.Ordinal);
                Assert.Equal("IFCMATERIALCONSTITUENTSET", association.Type);
            }
            else
            {
                Assert.Empty(candidate.SaveWarnings);
                Assert.Equal("IFCMATERIALPROFILESETUSAGE", association.Type);
            }
            CheckIds(IfcModel.Open(new StringReader(saved)), labelsMatch: !withOffsets);
        }

        static void CheckIds(IfcModel model, bool labelsMatch)
        {
            foreach (string label in new[] { "Steel", "Gap", "Clearance" })
            foreach (string cardinality in new[] { "required", "prohibited" })
            {
                var ids = System.Xml.Linq.XDocument.Parse($"""
                    <ids xmlns="http://standards.buildingsmart.org/IDS"><specifications><specification name="Material">
                      <applicability minOccurs="0" maxOccurs="unbounded">
                        <entity><name><simpleValue>IFCBEAM</simpleValue></name></entity>
                      </applicability>
                      <requirements><material cardinality="{cardinality}"><value><simpleValue>{label}</simpleValue></value></material></requirements>
                    </specification></specifications></ids>
                    """);
                var report = model.ValidateIds(ids);
                Assert.Equal(1, report.TotalApplicableElements);
                bool matches = label == "Steel" || labelsMatch;
                Assert.Equal(matches == (cardinality == "prohibited") ? 1 : 0, report.Failures.Count);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_TaperedProfileUsageKeepsTheMaterialsFromBothEnds(bool taper)
    {
        var seed = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        seed.LengthUnit = IfcLengthUnit.Metre;
        seed.AddExtrudedRectangle("Beam", 4, 2, 3, ifcType: "IFCBEAM");
        string source = seed.ToStepString();
        var input = StepReader.Read(new StringReader(source));
        var sweep = Assert.Single(input.OfType("IFCEXTRUDEDAREASOLID"));
        var beam = Assert.Single(input.OfType("IFCBEAM"));
        if (taper)
            source = source.Replace($"IFCEXTRUDEDAREASOLID({sweep.RawArgs});",
                $"IFCEXTRUDEDAREASOLIDTAPERED({sweep.RawArgs},#900001);", StringComparison.Ordinal)
                .Replace("'Body','SweptSolid'", "'Body','AdvancedSweptSolid'", StringComparison.Ordinal);
        string usage = taper
            ? @"IFCMATERIALPROFILESETUSAGETAPERING(#900006,5,3.,\N\#900007,5)"
            : "IFCMATERIALPROFILESETUSAGE(#900006,5,3.)";
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900001=IFCRECTANGLEPROFILEDEF(.AREA.,'End',$,2.,1.);
            #900002=IFCMATERIAL('Steel',$,$);
            #900003=IFCMATERIAL('Aluminium',$,$);
            #900004=IFCMATERIALPROFILE('Start web',$,#900002,#{sweep.GetRef(0)},$,'Start');
            #900005=IFCMATERIALPROFILE('End web',$,#900003,#900001,$,'End');
            #900010=IFCMATERIALPROFILE('Gap',$,$,#{sweep.GetRef(0)},$,'Clearance');
            #900006=IFCMATERIALPROFILESET('Start section',$,(#900004,#900010),$);
            #900007=IFCMATERIALPROFILESET('End section',$,(#900005),$);
            #900008={usage};
            #900009=IFCRELASSOCIATESMATERIAL('{IfcGuid.NewGuid()}',$,$,$,(#{beam.Id}),#900008);

            """);
        var model = IfcModel.Open(new StringReader(source));
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        Assert.Empty(model.RepresentationImportWarnings);
        foreach (var candidate in new[] { model, IfcPatch.Extract(model, _ => true), IfcPatch.Merge([target, model]) })
        {
            CheckProhibition(candidate, "Steel", expectedFailure: true);
            CheckProhibition(candidate, "Aluminium", expectedFailure: taper);
            CheckProhibition(candidate, "Clearance", expectedFailure: true);
            CheckProhibition(candidate, "Gap", expectedFailure: true);
            string saved = candidate.ToStepString();
            var written = StepReader.Read(new StringReader(saved));
            var association = ReadMaterialAssociation(written);
            if (taper)
            {
                string warning = Assert.Single(candidate.SaveWarnings);
                Assert.Contains("tapered material profile", warning, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("no material", warning, StringComparison.Ordinal);
                Assert.Equal("IFCMATERIALCONSTITUENTSET", association.Type);
                Assert.Equal<(string?, string?, string?)>([("Steel", "Start web", "Start"), ("Aluminium", "End web", "End")],
                    association.GetRefList(2).Select(id => written.Find(id)!).Select(member =>
                        (written.Find(member.GetRef(2))!.GetString(0), member.GetString(0), member.GetString(4))));
            }
            else
            {
                Assert.Empty(candidate.SaveWarnings);
                Assert.Equal("IFCMATERIALPROFILESETUSAGE", association.Type);
            }
            var reopened = IfcModel.Open(new StringReader(saved));
            CheckProhibition(reopened, "Steel", expectedFailure: true);
            CheckProhibition(reopened, "Aluminium", expectedFailure: taper);
            reopened.ToStepString();
            Assert.Empty(reopened.SaveWarnings);
        }
        if (taper)
        {
            model.Schema = IfcSchema.Ifc2x3;
            var written = StepReader.Read(new StringReader(model.ToStepString()));
            var association = ReadMaterialAssociation(written);
            Assert.Equal("IFCMATERIALLIST", association.Type);
            Assert.Equal(["Steel", "Aluminium"], association.GetRefList(0).Select(id => written.Find(id)!.GetString(0)));
            Assert.Contains(model.SaveWarnings, warning => warning.Contains("tapered material profile", StringComparison.OrdinalIgnoreCase));
        }

        static void CheckProhibition(IfcModel candidate, string material, bool expectedFailure)
        {
            var ids = System.Xml.Linq.XDocument.Parse($"""
                <ids xmlns="http://standards.buildingsmart.org/IDS"><specifications><specification name="Material">
                  <applicability minOccurs="0" maxOccurs="unbounded">
                    <entity><name><simpleValue>IFCBEAM</simpleValue></name></entity>
                  </applicability>
                  <requirements><material cardinality="prohibited"><value><simpleValue>{material}</simpleValue></value></material></requirements>
                </specification></specifications></ids>
                """);
            var report = candidate.ValidateIds(ids);
            Assert.Equal(1, report.TotalApplicableElements);
            if (expectedFailure) Assert.Equal("Beam", Assert.Single(report.Failures).ElementName);
            else Assert.Empty(report.Failures);
        }
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("distinct")]
    [InlineData("replaced")]
    public void Save_UsesTheSweptProfileReferenceOnlyForTheSameDefinition(string relationship)
    {
        var seed = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        seed.LengthUnit = IfcLengthUnit.Metre;
        seed.AddExtrudedRectangle("Beam", 0.2, 0.3, 1.5, ifcType: "IFCBEAM");
        string source = seed.ToStepString();
        var input = StepReader.Read(new StringReader(source));
        var sweep = Assert.Single(input.OfType("IFCEXTRUDEDAREASOLID"));
        var beam = Assert.Single(input.OfType("IFCBEAM"));
        int profileId = sweep.GetRef(0)!.Value;
        var definition = input.Find(profileId)!;
        // Give both definitions the very same fields. Only the source reference can distinguish them.
        int materialProfileId = relationship == "distinct" ? 900001 : profileId;
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #900001=IFCRECTANGLEPROFILEDEF({definition.RawArgs});
            #900002=IFCMATERIAL('Steel',$,$);
            #900003=IFCMATERIALPROFILE('Web',$,#900002,#{materialProfileId},$,$);
            #900004=IFCMATERIALPROFILESET('Section',$,(#900003),$);
            #900005=IFCMATERIALPROFILESETUSAGE(#900004,$,$);
            #900006=IFCRELASSOCIATESMATERIAL('{IfcGuid.NewGuid()}',$,$,$,(#{beam.Id}),#900005);

            """);
        var opened = IfcModel.Open(new StringReader(source));
        if (relationship == "replaced")
            Assert.Single(opened.AllElements).Solid!.Profile = new IfcRectangleProfileDef(0.4, 0.3);
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        foreach (var (savedModel, scale) in new[] { (opened, 1.0), (IfcPatch.Extract(opened, _ => true), 1.0),
            (IfcPatch.Merge([target, opened]), 1000.0) })
        {
            var model = savedModel;
            for (int pass = 0; pass < 2; pass++)
            {
                string saved = model.ToStepString();
                var written = StepReader.Read(new StringReader(saved));
                var usage = ReadMaterialAssociation(written);
                Assert.Equal("IFCMATERIALPROFILESETUSAGE", usage.Type);
                var set = written.Find(usage.GetRef(0))!;
                var profile = written.Find(Assert.Single(set.GetRefList(2)))!;
                var product = Assert.Single(written.OfType("IFCBEAM"));
                var shape = written.Find(product.GetRef(6))!;
                var body = written.Find(Assert.Single(shape.GetRefList(2)))!;
                var extrusion = written.Find(Assert.Single(body.GetRefList(3)))!;
                Assert.Equal("IFCEXTRUDEDAREASOLID", extrusion.Type);
                Assert.Equal(relationship == "shared", profile.GetRef(3) == extrusion.GetRef(0));
                Assert.Equal(0.2 * scale, written.Find(profile.GetRef(3))!.GetReal(3));
                Assert.Equal((relationship == "replaced" ? 0.4 : 0.2) * scale,
                    written.Find(extrusion.GetRef(0))!.GetReal(3));
                model = IfcModel.Open(new StringReader(saved));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_EditingOneImportedBeamLeavesTheOthersAndTheMaterialProfile(bool polygon)
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        IfcProfileDef section = polygon
            ? new IfcArbitraryClosedProfileDef([new(0, 0, 0), new(0.2, 0, 0), new(0.2, 0.3, 0), new(0, 0.3, 0), new(0, 0, 0)])
            : new IfcRectangleProfileDef(0.2, 0.3);
        var usage = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Section", [new(section, new IfcMaterial { Name = "Steel" })]));
        foreach (string name in new[] { "Beam A", "Beam B", "Beam C" })
        {
            var beam = model.AddExtrudedRectangle(name, 0.2, 0.3, 1.5, ifcType: "IFCBEAM");
            beam.Solid!.Profile = section;
            beam.MaterialProfileSet = usage;
        }
        var opened = IfcModel.Open(new StringReader(model.ToStepString()));
        var edited = opened.AllElements.Single(element => element.Name == "Beam A").Solid!.Profile;
        if (edited is IfcArbitraryClosedProfileDef outline)
            for (int i = 0; i < outline.CurvePoints.Count; i++)
                outline.CurvePoints[i] = new IfcVector3(outline.CurvePoints[i].X * 2.5, outline.CurvePoints[i].Y, 0);
        else ((IfcRectangleProfileDef)edited).XDim = 0.5;

        string saved = opened.ToStepString();
        var written = StepReader.Read(new StringReader(saved));
        int shared = Assert.Single(written.OfType("IFCMATERIALPROFILE")).GetRef(3)!.Value;
        Assert.Equal(2, written.OfType("IFCEXTRUDEDAREASOLID").Count(sweep => sweep.GetRef(0) == shared));
        var volumes = IfcModel.Open(new StringReader(saved)).AllElements.OrderBy(element => element.Name, StringComparer.Ordinal)
            .Select(element => Math.Round(BooleanOperandTests.Volume(element.GetEffectiveMesh()!), 9));
        Assert.Equal([0.225, 0.09, 0.09], volumes);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void Open_ReadsAnOrdinaryProfileWhosePointsHaveAThirdCoordinate(IfcSchema schema)
    {
        string source = WithOutline(schema, """
            #900001=IFCCARTESIANPOINT((0.,-0.1,0.));
            #900002=IFCCARTESIANPOINT((5.,-0.1,0.));
            #900003=IFCCARTESIANPOINT((5.,0.1,0.));
            #900004=IFCCARTESIANPOINT((0.,0.1,0.));
            #900005=IFCPOLYLINE((#900001,#900002,#900003,#900004,#900001));
            """, clipped: false);
        for (int pass = 0; pass < 2; pass++)
        {
            var model = IfcModel.Open(new StringReader(source));
            var beam = Assert.Single(model.AllElements);
            Assert.NotNull(beam.Solid);
            Assert.Equal(1.5, BooleanOperandTests.Volume(beam.GetEffectiveMesh()!), 9);
            source = model.ToStepString();
        }

        // An unreadable coordinate still makes the whole outline unsupported.
        string broken = WithOutline(schema, """
            #900001=IFCCARTESIANPOINT((0.,-0.1,0.));
            #900002=IFCCARTESIANPOINT((5.,$,0.));
            #900003=IFCCARTESIANPOINT((5.,0.1,0.));
            #900005=IFCPOLYLINE((#900001,#900002,#900003,#900001));
            """, clipped: false);
        Assert.Null(Assert.Single(IfcModel.Open(new StringReader(broken)).AllElements).GetEffectiveMesh());
    }

    [Theory]
    [InlineData("#900005=IFCPOLYLINE((#900001,#900002));")]
    [InlineData("#900005=IFCPOLYLINE((#900001,#900001,#900001,#900001));")]
    public void Save_KeepsABooleanOperandWhosePolylineHasNoReadableArea(string outline)
    {
        string source = WithOutline(IfcSchema.Ifc4, $"""
            #900001=IFCCARTESIANPOINT((0.,0.));
            #900002=IFCCARTESIANPOINT((1.,0.));
            {outline}
            """, clipped: true);
        var model = IfcModel.Open(new StringReader(source));
        var target = IfcModel.Create("Millimetres", IfcSchema.Ifc4);
        target.LengthUnit = IfcLengthUnit.Millimetre;
        foreach (var candidate in new[] { model, IfcPatch.Extract(model, _ => true), IfcPatch.Merge([model]), IfcPatch.Merge([target, model]) })
        {
            string saved = candidate.ToStepString();
            Assert.Equal("Beam", Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements).Name);
            IfcModel.Open(new StringReader(saved)).ToStepString();
        }
    }

    // A beam extruded by 1.5 m whose profile has the outline #900005, optionally cut by a half-space
    private static string WithOutline(IfcSchema schema, string records, bool clipped)
    {
        var seed = IfcModel.Create("Outline", schema);
        seed.LengthUnit = IfcLengthUnit.Metre;
        seed.AddExtrudedRectangle("Beam", 0.2, 0.3, 1.5, ifcType: "IFCBEAM");
        string source = seed.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var sweep = Assert.Single(step.OfType("IFCEXTRUDEDAREASOLID"));
        var profile = step.Find(sweep.GetRef(0))!;
        source = source.Replace($"IFCRECTANGLEPROFILEDEF({profile.RawArgs});", "IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,$,#900005);", StringComparison.Ordinal);
        if (clipped)
        {
            var body = Assert.Single(step.OfType("IFCSHAPEREPRESENTATION"), r => r.GetString(1) == "Body");
            source = source.Replace($"IFCSHAPEREPRESENTATION({body.RawArgs});",
                $"IFCSHAPEREPRESENTATION({body.GetRaw(0)},'Body','Clipping',(#900014));", StringComparison.Ordinal);
            records += $"""

                #900010=IFCCARTESIANPOINT((0.,0.,1.));
                #900011=IFCAXIS2PLACEMENT3D(#900010,$,$);
                #900012=IFCPLANE(#900011);
                #900013=IFCHALFSPACESOLID(#900012,.F.);
                #900014=IFCBOOLEANCLIPPINGRESULT(.DIFFERENCE.,#{sweep.Id},#900013);
                """;
        }
        return source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), records + "\n");
    }

    private static StepEntity ReadMaterialAssociation(StepFile file)
    {
        var occurrence = Assert.Single(file.OfType("IFCBEAM"));
        var relation = Assert.Single(file.OfType("IFCRELASSOCIATESMATERIAL"),
            rel => rel.GetRefList(4).Contains(occurrence.Id));
        return Assert.IsType<StepEntity>(file.Find(relation.GetRef(5)));
    }

    [Fact]
    public void Save_Ifc2x3_LeavesOutAnUnusedProfileSetWithAWarning()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc2x3);
        model.AddMaterialProfileSet("Unused",
            [new(new IfcRectangleProfileDef(100, 200), new IfcMaterial { Name = "Steel" })]);

        Assert.DoesNotContain("IFCMATERIALPROFILE", model.ToStepString(), StringComparison.Ordinal);
        string warning = Assert.Single(model.SaveWarnings);
        Assert.Contains("'Unused'", warning, StringComparison.Ordinal);
        Assert.Contains("IFC2X3", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void Save_Ifc2x3_WritesNoAssociationForAProfileSetWithoutMaterials()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc2x3);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, 1000, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Bare", [new(beam.Solid!.Profile)]));

        Assert.DoesNotContain("IFCRELASSOCIATESMATERIAL", model.ToStepString(), StringComparison.Ordinal);
        Assert.Single(model.SaveWarnings);
    }

    [Fact]
    public void Save_RejectsAnAuthoredProfileSetWithoutProfiles()
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        model.AddMaterialProfileSet("Empty");
        Assert.Throws<InvalidDataException>(() => model.ToStepString());
    }

    [Theory]
    [InlineData("0.")]
    [InlineData("-2.")]
    public void Save_OmitsAnImportedProfileReferenceExtentThatIsNotPositive(string extent)
    {
        var model = IfcModel.Create("Profiles", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, 1000, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(
            new IfcMaterialProfileSet("Profile", [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]), 8);
        string source = model.ToStepString();
        string changed = source.Replace(",8,$);", $",8,{extent});", StringComparison.Ordinal);
        Assert.NotEqual(source, changed);

        var opened = IfcModel.Open(new StringReader(changed));
        Assert.Contains(",8,$);", opened.ToStepString(), StringComparison.Ordinal);
        Assert.Contains("'Beam'", Assert.Single(opened.SaveWarnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.")]
    [InlineData("-1.")]
    public void Save_OmitsAnImportedLayerReferenceExtentThatIsNotPositive(string extent)
    {
        var model = IfcModel.Create("Layers", IfcSchema.Ifc4);
        var layers = new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Steel" }, 100)]);
        foreach (string name in new[] { "Wall A", "Wall B" })
            model.AddExtrudedRectangle(name, 1000, 100, 1000, ifcType: "IFCWALL").MaterialLayerSet = new IfcMaterialLayerSetUsage(layers, -50);
        string source = model.ToStepString();
        string changed = source.Replace(",-50.,$);", $",-50.,{extent});", StringComparison.Ordinal);
        Assert.NotEqual(source, changed);

        var opened = IfcModel.Open(new StringReader(changed));
        Assert.Contains(",-50.,$);", opened.ToStepString(), StringComparison.Ordinal);
        Assert.Contains("'Wall layers'", Assert.Single(opened.SaveWarnings), StringComparison.Ordinal);
    }
}
