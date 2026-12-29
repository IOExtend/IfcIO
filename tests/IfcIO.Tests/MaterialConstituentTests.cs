using System.Globalization;
using System.Xml.Linq;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Patch;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class MaterialConstituentTests
{
    private static IfcModel WindowModel(IfcSchema schema, out IfcMaterialConstituentSet set)
    {
        var model = IfcModel.Create("Windows", schema);
        set = new IfcMaterialConstituentSet { Name = "Window materials", Description = "Frame and glazing" };
        set.Constituents.Add(new IfcMaterialConstituent
        {
            Name = "Frame", Material = new IfcMaterial { Name = "Aluminium" }, Fraction = 0.3, Category = "Framing",
        });
        set.Constituents.Add(new IfcMaterialConstituent
        {
            Name = "Glazing", Material = new IfcMaterial { Name = "Glass" }, Fraction = 0.7, Category = "Glazing",
        });
        foreach (var name in new[] { "Window A", "Window B" })
            model.AddExtrudedRectangle(name, 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY").MaterialConstituentSet = set;
        return model;
    }

    [Fact]
    public void SaveAndOpen_Ifc4_KeepsAConstituentSet()
    {
        string saved = WindowModel(IfcSchema.Ifc4, out _).ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var set = Assert.Single(step.OfType("IFCMATERIALCONSTITUENTSET"));
        Assert.Equal(3, set.Arguments.Count);
        Assert.All(step.OfType("IFCMATERIALCONSTITUENT"), c => Assert.Equal(5, c.Arguments.Count));
        var products = step.OfType("IFCBUILDINGELEMENTPROXY").ToArray();
        Assert.Equal(2, products.Length);
        foreach (var product in products)
        {
            Assert.Equal(9, product.Arguments.Count);
            var relation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(product.Id));
            Assert.Equal(set.Id, relation.GetRef(5));
        }

        var reopened = IfcModel.Open(new StringReader(saved));
        var a = Assert.Single(reopened.AllElements, e => e.Name == "Window A").MaterialConstituentSet!;
        Assert.Same(a, Assert.Single(reopened.AllElements, e => e.Name == "Window B").MaterialConstituentSet);
        Assert.Equal(("Window materials", "Frame and glazing"), (a.Name, a.Description));
        Assert.Equal(
            [("Frame", "Aluminium", 0.3, "Framing"), ("Glazing", "Glass", 0.7, "Glazing")],
            a.Constituents.Select(c => (c.Name, c.Material.Name, c.Fraction, c.Category)).ToArray());
    }

    [Fact]
    public void SaveAndOpen_Ifc4_RetainsConstituentDescriptionAndOmission()
    {
        const string description = "Laminated safety unit";
        string input = WindowModel(IfcSchema.Ifc4, out _).ToStepString()
            .Replace("IFCMATERIALCONSTITUENT('Glazing',$,", $"IFCMATERIALCONSTITUENT('Glazing','{description}',", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(input));
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var members = step.OfType("IFCMATERIALCONSTITUENT").ToDictionary(c => c.GetString(0)!);
        Assert.Equal(description, members["Glazing"].GetString(1));
        Assert.Equal("$", members["Frame"].Arguments[1]);
        Assert.Equal(description, model.AllElements.First().MaterialConstituentSet!.Constituents[1].Description);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc2x3)]
    public void SaveAndOpen_EmptySetIsAnIfc4AssociationButNotAnIfc2x3List(IfcSchema schema)
    {
        var model = WindowModel(schema, out var set);
        set.Constituents.Clear();
        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        Assert.Empty(step.OfType("IFCMATERIALLIST"));
        if (schema == IfcSchema.Ifc2x3)
        {
            Assert.Empty(step.OfType("IFCRELASSOCIATESMATERIAL"));
            return;
        }

        var writtenSet = Assert.Single(step.OfType("IFCMATERIALCONSTITUENTSET"));
        Assert.Equal("$", writtenSet.Arguments[2]);
        var reopened = IfcModel.Open(new StringReader(saved));
        Assert.All(reopened.AllElements, element =>
        {
            var assignment = Assert.IsType<IfcMaterialConstituentSet>(element.MaterialConstituentSet);
            Assert.Equal((set.Name, set.Description), (assignment.Name, assignment.Description));
            Assert.Empty(assignment.Constituents);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(1.0)]
    public void SaveAndOpen_Ifc4_AcceptsOmittedAndBoundaryFractions(double? fraction)
    {
        var model = WindowModel(IfcSchema.Ifc4, out var set);
        set.Constituents[0].Fraction = fraction;
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Equal(fraction, reopened.AllElements.First().MaterialConstituentSet!.Constituents[0].Fraction);
    }

    [Theory]
    [InlineData(-0.25)]
    [InlineData(1.25)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Save_Ifc4_RejectsInvalidFractionsBeforeWriting(double fraction)
    {
        var model = WindowModel(IfcSchema.Ifc4, out var set);
        set.Constituents[0].Fraction = fraction;
        using var destination = new StringWriter();
        destination.Write("Existing content");
        Assert.Throws<InvalidDataException>(() => model.Save(destination));
        Assert.Equal("Existing content", destination.ToString());
    }

    [Theory]
    [InlineData("40.")]
    [InlineData("-0.25")]
    [InlineData("1.5")]
    public void OpenAndSave_Ifc4_OmitsAndReportsAnInvalidImportedFraction(string fraction)
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        string source = model.ToStepString();
        var frame = Assert.Single(StepReader.Read(new StringReader(source)).OfType("IFCMATERIALCONSTITUENT"),
            c => c.GetString(0) == "Frame");
        var args = frame.Arguments.ToArray();
        args[3] = fraction;
        source = source.Replace(EntityLine(frame), $"#{frame.Id}=IFCMATERIALCONSTITUENT({string.Join(",", args)});",
            StringComparison.Ordinal);
        var opened = IfcModel.Open(new StringReader(source));

        foreach (var candidate in new[] { opened, IfcPatch.Extract(opened, _ => true), IfcPatch.Merge([opened]) })
        {
            string saved = candidate.ToStepString();
            var members = StepReader.Read(new StringReader(saved)).OfType("IFCMATERIALCONSTITUENT")
                .ToDictionary(c => c.GetString(0)!);
            Assert.Equal("$", members["Frame"].Arguments[3]);
            Assert.Equal(0.7, members["Glazing"].GetReal(3)!.Value, 12);
            Assert.Contains("'Frame'", Assert.Single(candidate.SaveWarnings), StringComparison.Ordinal);
            var reopened = IfcModel.Open(new StringReader(saved));
            Assert.Null(reopened.AllElements.First().MaterialConstituentSet!.Constituents.Single(c => c.Name == "Frame").Fraction);
            Assert.Equal(0.7,
                reopened.AllElements.First().MaterialConstituentSet!.Constituents.Single(c => c.Name == "Glazing").Fraction!.Value, 12);
        }
    }

    [Theory]
    [InlineData("IFCMATERIALLIST", "IFCMATERIALCONSTITUENTSET")]
    [InlineData("IFCMATERIALLAYERSETUSAGE", "IFCMATERIALLAYERSETUSAGE")]
    [InlineData("IFCMATERIAL", "IFCMATERIAL")]
    public void MigrateToIfc4_OmitsSpaceMaterialButKeepsWallMaterial(string legacyKind, string modernKind)
    {
        var source = WindowModel(IfcSchema.Ifc2x3, out var set);
        source.Storeys[0].Elements.Clear();
        var space = source.AddSpace("Room");
        var wall = source.AddExtrudedRectangle("Wall", 2000, 200, 2500, ifcType: "IFCWALL");
        foreach (var element in new IfcElement[] { space, wall })
        {
            if (legacyKind == "IFCMATERIALLIST") element.MaterialConstituentSet = set;
            else if (legacyKind == "IFCMATERIALLAYERSETUSAGE")
                element.MaterialLayerSet = new(new IfcMaterialLayerSet("Layers", [new(set.Constituents[0].Material, 200)]));
            else element.Material = set.Constituents[0].Material;
        }
        var model = IfcModel.Open(new StringReader(source.ToStepString()));
        Check(model.ToStepString(), legacyKind, legacyKind);
        IfcPatch.MigrateSchema(model, IfcSchema.Ifc4);
        string saved = model.ToStepString();
        Check(saved, null, modernKind);
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("Room", StringComparison.Ordinal) &&
            warning.Contains("IFCSPACE", StringComparison.Ordinal));
        Check(IfcModel.Open(new StringReader(saved)).ToStepString(), null, modernKind);

        static void Check(string text, string? spaceKind, string wallKind)
        {
            var step = StepReader.Read(new StringReader(text));
            CheckProduct("IFCSPACE", spaceKind);
            CheckProduct("IFCWALL", wallKind);

            void CheckProduct(string productType, string? expected)
            {
                var product = Assert.Single(step.OfType(productType));
                var relations = step.OfType("IFCRELASSOCIATESMATERIAL").Where(r => r.GetRefList(4).Contains(product.Id));
                if (expected is null) Assert.Empty(relations);
                else
                {
                    var material = step.Find(Assert.Single(relations).GetRef(5))!;
                    Assert.Equal(expected, material.Type);
                    if (expected == "IFCMATERIALLIST")
                        Assert.Equal(["Aluminium", "Glass"], material.GetRefList(0).Select(id => step.Find(id)!.GetString(0)));
                }
            }
        }
    }

    [Fact]
    public void Save_Ifc4_OmitsProfileAssociationToSpace()
    {
        var model = IfcModel.Create("Profile assignments", IfcSchema.Ifc4);
        var room = model.AddSpace("Room");
        var beam = model.AddExtrudedRectangle("Beam", 300, 100, 800, ifcType: "IFCBEAM");
        var set = new IfcMaterialProfileSet("Section", [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]);
        room.MaterialProfileSet = new(set);
        beam.MaterialProfileSet = new(set);
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var relation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"));
        Assert.Equal(Assert.Single(step.OfType("IFCBEAM")).Id, Assert.Single(relation.GetRefList(4)));
        Assert.Equal("IFCMATERIALPROFILESETUSAGE", step.Find(relation.GetRef(5))!.Type);
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("IFCSPACE", StringComparison.Ordinal));
    }

    // IFC2X3 has no constituents: the materials are written as a list, and read back without names or fractions
    [Fact]
    public void SaveAndOpen_Ifc2x3_WritesTheMaterialsAsAList()
    {
        var model = WindowModel(IfcSchema.Ifc4, out var original);
        original.Constituents[0].Description = "Frame description";
        model = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Equal("Frame description", model.AllElements.First().MaterialConstituentSet!.Constituents[0].Description);
        model.Schema = IfcSchema.Ifc2x3;
        string saved = model.ToStepString();
        string warning = Assert.Single(model.SaveWarnings);
        Assert.Contains("Window materials", warning, StringComparison.Ordinal);
        Assert.Contains("IFC2X3", warning, StringComparison.Ordinal);
        var step = StepReader.Read(new StringReader(saved));
        Assert.Empty(step.OfType("IFCMATERIALCONSTITUENTSET"));
        var list = Assert.Single(step.OfType("IFCMATERIALLIST"));
        Assert.Equal(2, list.GetRefList(0).Count);
        var assignments = step.OfType("IFCRELASSOCIATESMATERIAL").ToArray();
        Assert.Equal(2, assignments.Length);
        Assert.All(assignments, assignment => Assert.Equal(list.Id, assignment.GetRef(5)));

        var reopened = IfcModel.Open(new StringReader(saved));
        var set = Assert.Single(reopened.AllElements, e => e.Name == "Window A").MaterialConstituentSet!;
        Assert.Equal(["Aluminium", "Glass"], set.Constituents.Select(c => c.Material.Name).ToArray());
        Assert.All(set.Constituents, c => Assert.Null(c.Fraction));
        _ = reopened.ToStepString();
        Assert.Empty(reopened.SaveWarnings);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, "\\N\\")]
    [InlineData(IfcSchema.Ifc2x3, "\\F\\")]
    public void SaveAndOpen_MaterialAggregateAcceptsPrintSeparators(IfcSchema schema, string separator)
    {
        string source = WindowModel(schema, out _).ToStepString();
        string type = schema == IfcSchema.Ifc4 ? "IFCMATERIALCONSTITUENTSET" : "IFCMATERIALLIST";
        int index = schema == IfcSchema.Ifc4 ? 2 : 0;
        var record = Assert.Single(StepReader.Read(new StringReader(source)).OfType(type));
        int[] members = record.GetRefList(index).ToArray();
        Assert.Equal(2, members.Length);
        foreach (string aggregate in new[]
        {
            $"({separator}#{members[0]},#{members[1]})",
            $"{separator}(#{members[0]}{separator},{separator}#{members[1]}{separator}){separator}",
        })
        {
            var args = record.Arguments.ToArray();
            args[index] = aggregate;
            string decorated = source.Replace(EntityLine(record), $"#{record.Id}={type}({string.Join(",", args)});", StringComparison.Ordinal);
            Assert.NotEqual(source, decorated);
            var opened = IfcModel.Open(new StringReader(decorated));
            foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(opened.ToStepString())) })
            {
                Assert.Equal(2, candidate.AllElements.Count());
                Assert.All(candidate.AllElements, element => Assert.Equal(["Aluminium", "Glass"],
                    element.MaterialConstituentSet!.Constituents.Select(c => c.Material.Name)));
            }
        }
    }

    [Fact]
    public void Open_MaterialRecordsAcceptPrintSeparatorsAroundEachAttribute()
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        var steel = new IfcMaterial { Name = "Steel", Category = "Metal" };
        model.AddExtrudedRectangle("Layered", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY").MaterialLayerSet =
            new IfcMaterialLayerSetUsage(new IfcMaterialLayerSet("Layers", [new(steel, 12.5, name: "Plate") { Category = "Skin" }]),
                7.5, ".AXIS3.", ".NEGATIVE.");
        var profiled = model.AddExtrudedRectangle("Profiled", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY");
        profiled.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Profiles",
            [new(profiled.Solid!.Profile, steel, "Frame")]), 8);
        string source = model.ToStepString();
        string decorated = source;
        foreach (string type in new[]
        {
            "IFCMATERIAL", "IFCMATERIALCONSTITUENT", "IFCMATERIALCONSTITUENTSET", "IFCMATERIALLAYER", "IFCMATERIALLAYERSET",
            "IFCMATERIALLAYERSETUSAGE", "IFCMATERIALPROFILE", "IFCMATERIALPROFILESET", "IFCMATERIALPROFILESETUSAGE",
            "IFCRELASSOCIATESMATERIAL",
        })
            foreach (var record in StepReader.Read(new StringReader(source)).OfType(type))
                decorated = decorated.Replace(EntityLine(record),
                    $"#{record.Id}={type}({string.Join(",", record.Arguments.Select(a => $"\\N\\{a}\\N\\"))});", StringComparison.Ordinal);
        Assert.NotEqual(source, decorated);

        var opened = IfcModel.Open(new StringReader(decorated));
        foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(opened.ToStepString())) })
        {
            var set = candidate.AllElements.Single(e => e.Name == "Window A").MaterialConstituentSet!;
            Assert.Equal(("Window materials", "Frame and glazing"), (set.Name, set.Description));
            Assert.Equal(
                [("Frame", "Aluminium", 0.3, "Framing"), ("Glazing", "Glass", 0.7, "Glazing")],
                set.Constituents.Select(c => (c.Name, c.Material.Name, c.Fraction, c.Category)).ToArray());
            var usage = candidate.AllElements.Single(e => e.Name == "Layered").MaterialLayerSet!;
            Assert.Equal((7.5, "Layers", ".AXIS3.", ".NEGATIVE."),
                (usage.OffsetFromReferenceLine, usage.ForLayerSet.LayerSetName, usage.LayerSetDirection, usage.DirectionSense));
            var layer = Assert.Single(usage.ForLayerSet.Layers);
            Assert.Equal(("Steel", "Metal", 12.5, "Plate", "Skin"),
                (layer.Material.Name, layer.Material.Category, layer.LayerThickness, layer.Name, layer.Category));
            var profileUsage = candidate.AllElements.Single(e => e.Name == "Profiled").MaterialProfileSet!;
            Assert.Equal(8, profileUsage.CardinalPoint);
            var profile = Assert.Single(profileUsage.ForProfileSet.MaterialProfiles);
            Assert.Equal(("Frame", "Steel"), (profile.Name, profile.Material!.Name));
        }
    }

    [Fact]
    public void Save_AConstituentSetTakesThePlaceOfASingleMaterial()
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        model.AllElements.First().Material = new IfcMaterial { Name = "Ignored" };
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        Assert.Equal(2, step.OfType("IFCRELASSOCIATESMATERIAL").Count());
        Assert.DoesNotContain(step.OfType("IFCMATERIAL"), m => m.GetString(0) == "Ignored");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, false)]
    [InlineData(IfcSchema.Ifc4, true)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    public void SaveAndOpen_InheritsTypeMaterialsExceptWithAnOccurrenceAssignment(IfcSchema schema, bool list)
    {
        var model = WindowModel(schema, out _);
        var timber = model.AddExtrudedRectangle("Timber override", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY");
        timber.Material = new IfcMaterial { Name = "Timber" };
        string source = model.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var products = step.OfType("IFCBUILDINGELEMENTPROXY").ToDictionary(p => p.GetString(2)!);
        var a = products["Window A"];
        var relation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(a.Id));
        int typeId = step.Entities.Keys.Max() + 1;
        var set = step.Find(relation.GetRef(5))!;
        if (schema == IfcSchema.Ifc4 && list)
        {
            var members = set.GetRefList(2).Select(id => step.Find(id)!).ToArray();
            string materials = string.Join(",", members.Select(c => c.GetRaw(2)));
            source = source.Replace(EntityLine(set), $"#{set.Id}=IFCMATERIALLIST(({materials}));", StringComparison.Ordinal);
            foreach (var member in members)
                source = source.Replace(EntityLine(member), "", StringComparison.Ordinal);
        }
        source = source.Replace(EntityLine(relation),
            $"#{relation.Id}=IFCRELASSOCIATESMATERIAL({string.Join(",", relation.Arguments.Take(4))},(#{typeId}),#{set.Id});",
            StringComparison.Ordinal);
        var owner = a.GetRaw(1);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #{typeId}=IFCBUILDINGELEMENTPROXYTYPE('{IfcGuid.NewGuid()}',{owner},'Window assembly',$,$,$,$,$,$,.NOTDEFINED.);
            #{typeId + 1}=IFCRELDEFINESBYTYPE('{IfcGuid.NewGuid()}',{owner},$,$,(#{a.Id},#{products["Timber override"].Id}),#{typeId});

            """);

        var fixture = StepReader.Read(new StringReader(source));
        var proxyType = Assert.Single(fixture.OfType("IFCBUILDINGELEMENTPROXYTYPE"));
        Assert.Equal(10, proxyType.Arguments.Count);
        Assert.Equal("$", proxyType.Arguments[8]); // ElementType
        Assert.Equal(".NOTDEFINED.", proxyType.GetRaw(9)); // PredefinedType
        var assignment = Assert.Single(fixture.OfType("IFCRELDEFINESBYTYPE"));
        Assert.Equal(proxyType.Id, assignment.GetRef(5));
        Assert.Equal([a.Id, products["Timber override"].Id], assignment.GetRefList(4));
        var typeMaterial = Assert.Single(fixture.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(proxyType.Id));
        Assert.Equal(proxyType.Id, Assert.Single(typeMaterial.GetRefList(4)));
        Assert.Equal(set.Id, typeMaterial.GetRef(5));
        Assert.Equal(list ? "IFCMATERIALLIST" : "IFCMATERIALCONSTITUENTSET", fixture.Find(typeMaterial.GetRef(5))?.Type);

        var opened = IfcModel.Open(new StringReader(source));
        foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(opened.ToStepString())) })
        {
            var elements = candidate.AllElements.ToDictionary(e => e.Name);
            var inherited = Assert.IsType<IfcMaterialConstituentSet>(elements["Window A"].MaterialConstituentSet);
            Assert.Equal(["Aluminium", "Glass"], inherited.Constituents.Select(c => c.Material.Name));
            Assert.Same(inherited, elements["Window B"].MaterialConstituentSet);
            Assert.Null(elements["Timber override"].MaterialConstituentSet);
            Assert.Equal("Timber", elements["Timber override"].Material?.Name);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveAndOpen_ExtractAndMergeKeepSharedMaterialSets(bool merge)
    {
        var model = WindowModel(IfcSchema.Ifc4, out var set);
        set.Constituents[1].Description = "Laminated safety unit";
        var timber = model.AddExtrudedRectangle("Timber control", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY");
        timber.Material = new IfcMaterial { Name = "Timber" };
        var source = IfcModel.Open(new StringReader(model.ToStepString()));

        var result = merge ? IfcPatch.Merge([IfcModel.Create("Other project", IfcSchema.Ifc4), source])
            : IfcPatch.Extract(source, _ => true);
        var reopened = IfcModel.Open(new StringReader(result.ToStepString()));
        var elements = reopened.AllElements.ToDictionary(e => e.Name);
        var saved = Assert.IsType<IfcMaterialConstituentSet>(elements["Window A"].MaterialConstituentSet);
        Assert.Same(saved, elements["Window B"].MaterialConstituentSet);
        Assert.Equal((set.Name, set.Description), (saved.Name, saved.Description));
        Assert.Equal(["Aluminium", "Glass"], saved.Constituents.Select(c => c.Material.Name));
        Assert.Equal("Laminated safety unit", saved.Constituents[1].Description);
        Assert.Null(elements["Timber control"].MaterialConstituentSet);
        Assert.Equal("Timber", elements["Timber control"].Material?.Name);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SaveAndOpen_ExtractAndMergeKeepOverridingMaterialAssignments(bool merge, bool useProfile)
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        var element = model.AllElements.First();
        var steel = new IfcMaterial { Name = "Steel" };
        if (useProfile)
            element.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Profile", [new(element.Solid!.Profile, steel)]), 8);
        else
            element.MaterialLayerSet = new IfcMaterialLayerSetUsage(new IfcMaterialLayerSet("Layer", [new(steel, 100)]), 12);

        var result = merge ? IfcPatch.Merge([IfcModel.Create("Other project", IfcSchema.Ifc4), model])
            : IfcPatch.Extract(model, _ => true);
        foreach (var candidate in new[] { model, result })
        {
            var elements = IfcModel.Open(new StringReader(candidate.ToStepString())).AllElements.ToDictionary(e => e.Name);
            var withOverride = elements["Window A"];
            Assert.Null(withOverride.MaterialConstituentSet);
            if (useProfile)
            {
                var usage = Assert.IsType<IfcMaterialProfileSetUsage>(withOverride.MaterialProfileSet);
                Assert.Equal(8, usage.CardinalPoint);
                Assert.Equal("Steel", Assert.Single(usage.ForProfileSet.MaterialProfiles).Material?.Name);
            }
            else
            {
                var usage = Assert.IsType<IfcMaterialLayerSetUsage>(withOverride.MaterialLayerSet);
                Assert.Equal(12, usage.OffsetFromReferenceLine);
                Assert.Equal("Steel", Assert.Single(usage.ForLayerSet.Layers).Material.Name);
            }
            Assert.Equal(["Aluminium", "Glass"], elements["Window B"].MaterialConstituentSet!.Constituents.Select(c => c.Material.Name));
        }
    }

    [Theory]
    [InlineData(false, "(25.,50.)", "(1.,0.)")]
    [InlineData(true, "(25.,50.)", "(0.,1.)")]
    [InlineData(true, @"(\N\25.,\N\50.)", "(0.,1.)")]
    [InlineData(true, @"\N\(25.,50.)\N\", "(0.,1.)")]
    [InlineData(true, "(25.,50.)", @"\N\(0.,1.)\N\")]
    [InlineData(true, "(25.,50.)", @"(\N\0.,1.\N\)")]
    public void SaveAndOpen_KeepsMaterialProfileAlignedWithBody(bool rotated, string coordinates, string ratios)
    {
        var model = IfcModel.Create("Material profile placement", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, 1500, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Profiles",
            [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]));
        string source = model.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var sweep = Assert.Single(step.OfType("IFCEXTRUDEDAREASOLID"));
        var profile = step.Find(sweep.GetRef(0))!;
        var member = Assert.Single(step.OfType("IFCMATERIALPROFILE"));
        int id = step.Entities.Keys.Max() + 1;
        source = source.Replace(EntityLine(member),
                $"#{member.Id}=IFCMATERIALPROFILE($,$,{member.GetRaw(2)},#{profile.Id},$,$);", StringComparison.Ordinal)
            .Replace(EntityLine(profile),
                $"#{profile.Id}=IFCRECTANGLEPROFILEDEF(.AREA.,$,#{id + 1},200.,300.);", StringComparison.Ordinal);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #{id}=IFCCARTESIANPOINT({coordinates});
            #{id + 1}=IFCAXIS2PLACEMENT2D(#{id},#{id + 2});
            #{id + 2}=IFCDIRECTION({ratios});

            """);

        var opened = Open(source);
        foreach (var candidate in new[] { opened, IfcPatch.Extract(opened, _ => true), IfcPatch.Merge([opened]) })
        {
            string saved = candidate.ToStepString();
            Check(saved);
            Check(Open(saved).ToStepString());
        }

        void Check(string text)
        {
            var records = StepReader.Read(new StringReader(text));
            var occurrence = Assert.Single(records.OfType("IFCBEAM"));
            var association = Assert.Single(records.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(occurrence.Id));
            var usage = records.Find(association.GetRef(5))!;
            Assert.Equal("IFCMATERIALPROFILESETUSAGE", usage.Type);
            var set = records.Find(usage.GetRef(0))!;
            var assigned = records.Find(Assert.Single(set.GetRefList(2)))!;
            var rectangle = records.Find(assigned.GetRef(3))!;
            var placement = records.Find(rectangle.GetRef(2))!;
            var origin = ReadPair(records.Find(placement.GetRef(0))!);
            Assert.Equal(25.0, origin[0]);
            Assert.Equal(50.0, origin[1]);
            var axis = records.Find(placement.GetRef(1)) is { } direction ? ReadPair(direction) : [1.0, 0.0];
            Assert.Equal(rotated ? 0 : 1, axis[0], 12);
            Assert.Equal(rotated ? 1 : 0, axis[1], 12);
            Assert.Equal(200.0, rectangle.GetReal(3));
            Assert.Equal(300.0, rectangle.GetReal(4));
            var vertices = Assert.Single(Open(text).AllElements).GetEffectiveMesh()!.Vertices;
            Assert.Equal(25 - (rotated ? 150 : 100), vertices.Min(v => v.X), 9);
            Assert.Equal(25 + (rotated ? 150 : 100), vertices.Max(v => v.X), 9);
            Assert.Equal(50 - (rotated ? 100 : 150), vertices.Min(v => v.Y), 9);
            Assert.Equal(50 + (rotated ? 100 : 150), vertices.Max(v => v.Y), 9);
        }

        static double[] ReadPair(StepEntity entity) => entity.GetRaw(0)!.Trim('(', ')').Split(',')
            .Select(token => double.Parse(token, CultureInfo.InvariantCulture)).ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveAndOpen_MaterialProfileAcceptsPrintSeparatorsAroundPosition(bool placed)
    {
        var model = IfcModel.Create("Material profile separators", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, 1500, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Profiles",
            [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]));
        string source = model.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var member = Assert.Single(step.OfType("IFCMATERIALPROFILE"));
        var profile = step.Find(member.GetRef(3))!;
        int id = step.Entities.Keys.Max() + 1;
        string position = placed ? $"\\N\\#{id + 1}" : "\\N\\$";
        source = source.Replace(EntityLine(profile),
            $"#{profile.Id}=IFCRECTANGLEPROFILEDEF(.AREA.,{profile.Arguments[1]},{position},200.,300.);", StringComparison.Ordinal);
        if (placed)
            source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                $"#{id}=IFCCARTESIANPOINT((25.,50.));\n" +
                $"#{id + 1}=IFCAXIS2PLACEMENT2D(\\N\\#{id},\\N\\#{id + 2});\n" +
                $"#{id + 2}=IFCDIRECTION((1.,0.));\n\n");

        var opened = IfcModel.Open(new StringReader(source));
        foreach (var candidate in new[] { opened, IfcPatch.Extract(opened, _ => true), IfcPatch.Merge([opened]) })
        {
            string saved = candidate.ToStepString();
            Assert.Empty(candidate.SaveWarnings);
            Check(saved);
            var reopened = IfcModel.Open(new StringReader(saved));
            Assert.Empty(reopened.SaveWarnings);
            Check(reopened.ToStepString());
        }

        void Check(string text)
        {
            var records = StepReader.Read(new StringReader(text));
            var occurrence = Assert.Single(records.OfType("IFCBEAM"));
            var association = Assert.Single(records.OfType("IFCRELASSOCIATESMATERIAL"),
                r => r.GetRefList(4).Contains(occurrence.Id));
            var usage = records.Find(association.GetRef(5))!;
            Assert.Equal("IFCMATERIALPROFILESETUSAGE", usage.Type);
            var set = records.Find(usage.GetRef(0))!;
            var assigned = records.Find(Assert.Single(set.GetRefList(2)))!;
            var rectangle = records.Find(assigned.GetRef(3))!;
            Assert.Equal(200.0, rectangle.GetReal(3));
            Assert.Equal(300.0, rectangle.GetReal(4));
            if (placed)
            {
                var placement = records.Find(rectangle.GetRef(2))!;
                Assert.Equal([25.0, 50.0], ReadPair(records.Find(placement.GetRef(0))!));
                var axis = records.Find(placement.GetRef(1)) is { } direction ? ReadPair(direction) : [1.0, 0.0];
                Assert.Equal([1.0, 0.0], axis);
            }
            else
            {
                Assert.Equal("$", rectangle.Arguments[2]);
            }
        }

        static double[] ReadPair(StepEntity entity) => entity.GetRaw(0)!.Trim('(', ')').Split(',')
            .Select(token => double.Parse(token, CultureInfo.InvariantCulture)).ToArray();
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(5, 1500.125)]
    [InlineData(8, null)]
    public void SaveAndOpen_KeepsOptionalProfileUsageFields(int? cardinalPoint, double? referenceExtent)
    {
        var model = IfcModel.Create("Profile alignment", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, referenceExtent ?? 1500, ifcType: "IFCBEAM");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Profiles",
            [new(beam.Solid!.Profile, new IfcMaterial { Name = "Steel" })]), 8);
        string source = model.ToStepString();
        using var reader = new StringReader(source);
        var usage = Assert.Single(StepReader.Read(reader).OfType("IFCMATERIALPROFILESETUSAGE"));
        source = source.Replace(EntityLine(usage),
            $"#{usage.Id}=IFCMATERIALPROFILESETUSAGE({usage.GetRaw(0)},/*alignment*/{cardinalPoint?.ToString(CultureInfo.InvariantCulture) ?? "$"},/*extent*/{referenceExtent?.ToString(CultureInfo.InvariantCulture) ?? "$"});",
            StringComparison.Ordinal);
        var opened = Open(source);
        foreach (var candidate in new[] { opened, IfcPatch.Merge([opened]), IfcPatch.Extract(opened, _ => true) })
        {
            var saved = candidate.ToStepString();
            AssertAlignment(saved, cardinalPoint);
            AssertAlignment(Open(saved).ToStepString(), cardinalPoint);
        }

        var edited = Assert.Single(opened.AllElements).MaterialProfileSet!;
        Assert.Equal(cardinalPoint ?? 5, edited.CardinalPoint);
        edited.CardinalPoint = 5;
        AssertAlignment(opened.ToStepString(), 5);

        void AssertAlignment(string text, int? expected)
        {
            using var input = new StringReader(text);
            var step = StepReader.Read(input);
            var beam = Assert.Single(step.OfType("IFCBEAM"));
            var association = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(beam.Id));
            var usage = Assert.Single(step.OfType("IFCMATERIALPROFILESETUSAGE"));
            Assert.Equal(usage.Id, association.GetRef(5));
            Assert.Equal(expected?.ToString(CultureInfo.InvariantCulture), usage.GetRaw(1));
            Assert.Equal(referenceExtent, usage.GetReal(2));
        }
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("boundary", false)]
    [InlineData("boundary", true)]
    [InlineData("circle", false)]
    [InlineData("ellipse", false)]
    [InlineData("offsets", false)]
    [InlineData("offsets", true)]
    public void Save_KeepsTheMaterialsOfAnIncompleteInheritedProfileSet(string unsupported, bool mixed)
    {
        var model = IfcModel.Create("Beam profiles", IfcSchema.Ifc4);
        var beam = model.AddExtrudedRectangle("Beam", 200, 300, 1500, ifcType: "IFCBEAM");
        var steel = new IfcMaterial { Name = "Steel" };
        var set = new IfcMaterialProfileSet("Beam profiles", [new(beam.Solid!.Profile, steel, "Replace boundary") { Category = "Structural" }]);
        if (mixed) set.AddProfile(beam.Solid.Profile, new IfcMaterial { Name = "Aluminium" }, "Rectangle");
        beam.MaterialProfileSet = new IfcMaterialProfileSetUsage(set);
        string source = model.ToStepString();
        using var reader = new StringReader(source);
        var step = StepReader.Read(reader);
        var occurrence = Assert.Single(step.OfType("IFCBEAM"));
        var association = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"));
        var setRecord = Assert.Single(step.OfType("IFCMATERIALPROFILESET"));
        var member = Assert.Single(step.OfType("IFCMATERIALPROFILE"), p => p.GetString(0) == "Replace boundary");
        int id = step.Entities.Keys.Max() + 1;
        source = source.Replace(EntityLine(association),
                $"#{association.Id}=IFCRELASSOCIATESMATERIAL({string.Join(",", association.Arguments.Take(4))},(#{id}),#{setRecord.Id});",
                StringComparison.Ordinal)
            .Replace(EntityLine(Assert.Single(step.OfType("IFCMATERIALPROFILESETUSAGE"))), "", StringComparison.Ordinal);
        string owner = occurrence.Arguments[1];
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #{id}=IFCBEAMTYPE('{IfcGuid.NewGuid()}',{owner},'Beam type',$,$,$,$,$,$,.BEAM.);
            #{id + 1}=IFCRELDEFINESBYTYPE('{IfcGuid.NewGuid()}',{owner},$,$,(#{occurrence.Id}),#{id});

            """);
        if (unsupported == "offsets")
        {
            source = source.Replace(EntityLine(member),
                $"#{member.Id}=IFCMATERIALPROFILEWITHOFFSETS({member.RawArgs},(10.,-20.));", StringComparison.Ordinal);
        }
        else if (unsupported is "boundary" or "circle" or "ellipse")
        {
            source = source.Replace(EntityLine(member),
                $"#{member.Id}=IFCMATERIALPROFILE('Replace boundary',$,{member.GetRaw(2)},#{id + 5},$,'Structural');", StringComparison.Ordinal);
            string curve = unsupported switch
            {
                "circle" => $"IFCCIRCLE(#{id + 3},100.)",
                "ellipse" => $"IFCELLIPSE(#{id + 3},100.,50.)",
                _ => $"IFCBSPLINECURVEWITHKNOTS(1,(#{id + 2},#{id + 6},#{id + 7},#{id + 2}),.UNSPECIFIED.,.T.,.F.,(2,1,1,2),(0.,1.,2.,3.),.UNSPECIFIED.)",
            };
            source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
                #{id + 2}=IFCCARTESIANPOINT((25.,50.));
                #{id + 3}=IFCAXIS2PLACEMENT2D(#{id + 2},#{id + 8});
                #{id + 4}={curve};
                #{id + 5}=IFCARBITRARYCLOSEDPROFILEDEF(.AREA.,'Round boundary',#{id + 4});
                #{id + 6}=IFCCARTESIANPOINT((50.,50.));
                #{id + 7}=IFCCARTESIANPOINT((25.,100.));
                #{id + 8}=IFCDIRECTION((0.,1.));

                """);
        }

        var opened = Open(source);
        foreach (var candidate in new[] { opened, IfcPatch.Merge([opened]), IfcPatch.Extract(opened, _ => true) })
        {
            string saved = candidate.ToStepString();
            var reopened = Open(saved);
            var written = Assert.Single(reopened.AllElements);
            if (unsupported is "boundary" or "offsets")
            {
                Assert.Contains($"#{member.Id}", Assert.Single(candidate.SaveWarnings), StringComparison.Ordinal);
                Assert.DoesNotContain("IFCMATERIALPROFILE", saved, StringComparison.Ordinal);
                Assert.Equal(mixed ? "Aluminium, Steel" : "Steel", string.Join(", ",
                    written.MaterialConstituentSet!.Constituents.Select(part => part.Material.Name).Order(StringComparer.Ordinal)));
            }
            else
            {
                Assert.Empty(candidate.SaveWarnings);
                var profile = Assert.Single(written.MaterialProfileSet!.ForProfileSet.MaterialProfiles);
                Assert.Equal("Steel", profile.Material?.Name);
                if (unsupported == "circle")
                {
                    var circle = Assert.IsType<IfcCircleProfileDef>(profile.Profile);
                    Assert.Equal(100, circle.Radius);
                    Assert.Equal(new IfcVector3(25, 50, 0), circle.Position);
                }
                if (unsupported == "ellipse")
                {
                    var ellipse = Assert.IsType<IfcEllipseProfileDef>(profile.Profile);
                    Assert.Equal((100, 50), (ellipse.SemiAxis1, ellipse.SemiAxis2));
                    Assert.Equal(new IfcVector3(25, 50, 0), ellipse.Position);
                    Assert.Equal(Math.PI / 2, ellipse.RotationRadians, 12);
                }
            }
            foreach (var checkedModel in new[] { candidate, reopened })
            foreach (string label in new[] { "Steel", "Replace boundary", "Structural" })
            {
                string value = $"<value><simpleValue>{label}</simpleValue></value>";
                var required = checkedModel.ValidateIds(MaterialIds("", $"<material>{value}</material>", "IFCBEAM"));
                Assert.Equal(1, required.TotalApplicableElements);
                Assert.Empty(required.Failures);
                var prohibited = checkedModel.ValidateIds(MaterialIds("", $"<material cardinality='prohibited'>{value}</material>", "IFCBEAM"));
                Assert.Equal("Beam", Assert.Single(prohibited.Failures).ElementName);
            }

            candidate.Schema = IfcSchema.Ifc2x3;
            var legacy = Assert.Single(Open(candidate.ToStepString()).AllElements);
            Assert.Contains(legacy.MaterialConstituentSet!.Constituents, part => part.Material.Name == "Steel");
            candidate.Schema = IfcSchema.Ifc4;
        }
    }
    private static IfcModel Open(string text)
    {
        using var reader = new StringReader(text);
        return IfcModel.Open(reader);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc2x3)]
    public void Ids_MatchesConstituentMaterialsInApplicabilityAndRequirements(IfcSchema schema)
    {
        var model = WindowModel(schema, out _);
        foreach (string name in new[] { "Timber", "Glass" })
            model.AddExtrudedRectangle(name, 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY").Material =
                new IfcMaterial { Name = name };
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        foreach (var element in reopened.AllElements.Where(e => e.MaterialConstituentSet is not null))
            element.Material = new IfcMaterial { Name = "Timber" }; // Hidden by the active set.

        const string glass = "<value><simpleValue>Glass</simpleValue></value>";
        var applicability = reopened.ValidateIds(MaterialIds($"<material>{glass}</material>", ""));
        Assert.Equal(3, applicability.TotalApplicableElements);
        Assert.True(applicability.IsPassed);

        var required = reopened.ValidateIds(MaterialIds("", $"<material>{glass}</material>"));
        Assert.Equal("Timber", Assert.Single(required.Failures).ElementName);

        var prohibited = reopened.ValidateIds(MaterialIds("", $"<material cardinality='prohibited'>{glass}</material>"));
        Assert.Equal(["Glass", "Window A", "Window B"], prohibited.Failures.Select(f => f.ElementName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, false)]
    [InlineData(IfcSchema.Ifc2x3, true)]
    [InlineData(IfcSchema.Ifc4, true)]
    public void SaveAndIds_PreferTheLayerAssignmentOverProfiles(IfcSchema schema, bool addProfile)
    {
        var model = IfcModel.Create("Layered wall", schema);
        var wall = model.AddExtrudedRectangle("Wall", 4000, 200, 3000, ifcType: "IFCWALL");
        wall.MaterialLayerSet = new(new IfcMaterialLayerSet("Wall layers", [new(new IfcMaterial { Name = "Steel" }, 200)]));
        if (addProfile)
            wall.MaterialProfileSet = new(new IfcMaterialProfileSet("Glass profile", [new(wall.Solid!.Profile, new IfcMaterial { Name = "Glass" })]));

        string output = model.ToStepString();
        var step = StepReader.Read(new StringReader(output));
        var occurrence = Assert.Single(step.OfType("IFCWALL"));
        var relation = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), r => r.GetRefList(4).Contains(occurrence.Id));
        Assert.Equal("IFCMATERIALLAYERSETUSAGE", step.Find(relation.GetRef(5))!.Type);
        foreach (var candidate in new[] { model, IfcModel.Open(new StringReader(output)) })
        {
            Assert.Equal(1, candidate.ValidateIds(MaterialIds("<material><value><simpleValue>Steel</simpleValue></value></material>", "", "IFCWALL")).TotalApplicableElements);
            Assert.Equal(0, candidate.ValidateIds(MaterialIds("<material><value><simpleValue>Glass</simpleValue></value></material>", "", "IFCWALL")).TotalApplicableElements);
        }
    }

    [Theory]
    [InlineData("save")]
    [InlineData("extract")]
    [InlineData("merge")]
    public void SaveIfc2x3_KeepsZeroThicknessMembraneAsMaterialInventory(string operation)
    {
        var model = IfcModel.Create("Membrane", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Metre;
        foreach (var (name, thickness) in new[] { ("Membrane", 0d), ("Positive control", 0.002) })
        {
            var wall = model.AddExtrudedRectangle(name, 4, 0.2, 3, ifcType: "IFCWALL");
            wall.MaterialLayerSet = new(new IfcMaterialLayerSet(name,
                [new(new IfcMaterial { Name = "Foil" }, thickness), new(new IfcMaterial { Name = "Steel" }, 0.2)]));
        }

        var opened = IfcModel.Open(new StringReader(model.ToStepString()));
        var candidate = operation switch
        {
            "merge" => IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc2x3), opened]),
            "extract" => IfcPatch.Extract(opened, _ => true),
            _ => opened,
        };
        candidate.Schema = IfcSchema.Ifc2x3;
        for (int pass = 0; pass < 2; pass++)
        {
            string output = candidate.ToStepString();
            if (pass == 0)
                Assert.Contains(candidate.SaveWarnings, warning => warning.Contains("Membrane", StringComparison.Ordinal) && warning.Contains("IFC2X3", StringComparison.Ordinal));
            var step = StepReader.Read(new StringReader(output));
            var walls = step.OfType("IFCWALL").ToDictionary(wall => wall.GetString(2)!);
            StepEntity Assignment(string name) => step.Find(Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"),
                r => r.GetRefList(4).Contains(walls[name].Id)).GetRef(5))!;

            var inventory = Assignment("Membrane");
            Assert.Equal("IFCMATERIALLIST", inventory.Type);
            Assert.Equal(["Foil", "Steel"], inventory.GetRefList(0).Select(id => step.Find(id)!.GetString(0)));
            var positive = Assignment("Positive control");
            Assert.Equal("IFCMATERIALLAYERSETUSAGE", positive.Type);
            Assert.All(step.OfType("IFCMATERIALLAYER"), layer => Assert.True(layer.GetReal(1) > 0));
            candidate = IfcModel.Open(new StringReader(output));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4, 0)]
    [InlineData(IfcSchema.Ifc2x3, 1)]
    public void Ids_UsesSingleMaterialFallbackOnlyIfExportWouldUseIt(IfcSchema schema, int matches)
    {
        var model = WindowModel(schema, out var set);
        set.Constituents.Clear();
        model.AllElements.First().Material = new IfcMaterial { Name = "Timber" };
        var specification = MaterialIds("<material><value><simpleValue>Timber</simpleValue></value></material>", "");
        Assert.Equal(matches, model.ValidateIds(specification).TotalApplicableElements);
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Equal(matches, reopened.ValidateIds(specification).TotalApplicableElements);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc2x3)]
    public void Ids_MatchesMaterialEnumerationsInApplicabilityAndRequirements(IfcSchema schema)
    {
        var model = WindowModel(schema, out _);
        model.AddExtrudedRectangle("No match", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY").Material =
            new IfcMaterial { Name = "glass" };
        model.AddExtrudedRectangle("Unassigned", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY");
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        const string value = """
            <value xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <xsd:restriction base="xsd:string"><xsd:enumeration value="Glass"/><xsd:enumeration value="Steel"/></xsd:restriction>
            </value>
            """;
        Assert.Equal(2, reopened.ValidateIds(MaterialIds($"<material>{value}</material>", "")).TotalApplicableElements);
        Assert.Equal(["No match", "Unassigned"], reopened.ValidateIds(MaterialIds("", $"<material>{value}</material>"))
            .Failures.Select(f => f.ElementName).Order(StringComparer.Ordinal));
        Assert.Equal("No match", Assert.Single(reopened.ValidateIds(MaterialIds("", $"<material cardinality='optional'>{value}</material>")).Failures).ElementName);
        Assert.Equal(["Window A", "Window B"], reopened.ValidateIds(MaterialIds("", $"<material cardinality='prohibited'>{value}</material>"))
            .Failures.Select(f => f.ElementName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ids_DoesNotGiveAComplianceVerdictForUnsupportedMaterialRestrictions(bool applicability)
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        const string facet = """
            <material><value xmlns:xs="http://www.w3.org/2001/XMLSchema">
              <xs:restriction base="xs:string"><xs:enumeration value="Glass"/><xs:pattern value="Steel"/></xs:restriction>
            </value></material>
            """;
        var report = model.ValidateIds(MaterialIds(applicability ? facet : "", applicability ? "" : facet));
        Assert.False(report.IsCompliant);
        Assert.Equal(0, report.PassedSpecifications);
        Assert.Equal(0, report.FailedSpecifications);
        Assert.Empty(report.Failures);
        Assert.Contains(applicability ? "applicability" : "requirements", Assert.Single(report.UnsupportedSpecifications), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Glass", "Window A,Window B")]
    [InlineData("Foam Glass", "Foam")]
    [InlineData("Glazing", "Window A,Window B")]
    [InlineData("glazing", "Window A,Window B")]
    [InlineData("Silicate", "Window A,Window B")]
    [InlineData("glass", "")]
    [InlineData(" Glass ", "")]
    public void Ids_MatchesExactMaterialAndConstituentNamesAndCategories(string value, string expected)
    {
        var model = WindowModel(IfcSchema.Ifc4, out var set);
        set.Constituents[1].Category = "glazing";
        model.AddExtrudedRectangle("Foam", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY").MaterialConstituentSet =
            new IfcMaterialConstituentSet { Constituents = { new() { Material = new IfcMaterial { Name = "Foam Glass" } } } };
        string source = model.ToStepString().Replace("IFCMATERIAL('Glass',$,$)", "IFCMATERIAL('Glass',$,'Silicate')", StringComparison.Ordinal);
        var opened = IfcModel.Open(new StringReader(source));
        var matches = expected.Split(',', StringSplitOptions.RemoveEmptyEntries);
        string[] names = ["Foam", "Window A", "Window B"];
        string literal = $"<value><simpleValue>{value}</simpleValue></value>";
        foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(opened.ToStepString())) })
        {
            var applicable = candidate.ValidateIds(MaterialIds($"<material>{literal}</material>", ""));
            Assert.Equal(matches.Length, applicable.TotalApplicableElements);
            var prohibited = candidate.ValidateIds(MaterialIds("", $"<material cardinality='prohibited'>{literal}</material>"));
            Assert.Equal(matches, prohibited.Failures.Select(f => f.ElementName).Order(StringComparer.Ordinal));
            var required = candidate.ValidateIds(MaterialIds("", $"<material>{literal}</material>"));
            Assert.Equal(names.Except(matches),
                required.Failures.Select(f => f.ElementName).Order(StringComparer.Ordinal));
        }
    }

    [Theory]
    [InlineData("Glass", 2)]
    [InlineData("Glazing", 0)]
    [InlineData("Silicate", 0)]
    public void Ids_Ifc2x3MatchesOnlyMaterialLabelsThatTheFileStores(string value, int matches)
    {
        var model = WindowModel(IfcSchema.Ifc2x3, out var set);
        set.Constituents[1].Material.Category = "Silicate";
        var specification = MaterialIds($"<material><value><simpleValue>{value}</simpleValue></value></material>", "");
        foreach (var candidate in new[] { model, IfcModel.Open(new StringReader(model.ToStepString())) })
            Assert.Equal(matches, candidate.ValidateIds(specification).TotalApplicableElements);
    }

    [Fact]
    public void Ids_RequiresEachMaterialApplicabilityFacetToMatch()
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        model.AddExtrudedRectangle("Glass only", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY").Material =
            new IfcMaterial { Name = "Glass" };
        const string glass = "<material><value><simpleValue>Glass</simpleValue></value></material>";
        const string aluminium = "<material><value><simpleValue>Aluminium</simpleValue></value></material>";
        var opened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.Equal(3, opened.ValidateIds(MaterialIds(glass, "")).TotalApplicableElements);
        Assert.Equal(2, opened.ValidateIds(MaterialIds(glass + aluminium, "")).TotalApplicableElements);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc2x3)]
    public void Ids_DistinguishesOmittedLayerMaterialFromExplicitDefaultMaterial(IfcSchema schema)
    {
        var model = IfcModel.Create("Layer materials", schema);
        foreach (var name in new[] { "Ventilated gap", "Assigned layer" })
        {
            var element = model.AddExtrudedRectangle(name, 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY");
            element.MaterialLayerSet = new IfcMaterialLayerSetUsage(new IfcMaterialLayerSet(name,
                [new(new IfcMaterial { Name = "DefaultMaterial" }, 100, isVentilated: name == "Ventilated gap")]));
        }
        string source = model.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var gap = Assert.Single(step.OfType("IFCMATERIALLAYER"), layer => layer.GetRaw(2) == ".T.");
        source = source.Replace(EntityLine(gap),
            $"#{gap.Id}=IFCMATERIALLAYER($,{string.Join(",", gap.Arguments.Skip(1))});", StringComparison.Ordinal);

        const string value = "<value><simpleValue>DefaultMaterial</simpleValue></value>";
        var opened = IfcModel.Open(new StringReader(source));
        string saved = opened.ToStepString();
        foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(saved)) })
        {
            Assert.Equal(1, candidate.ValidateIds(MaterialIds($"<material>{value}</material>", "")).TotalApplicableElements);
            Assert.Equal("Ventilated gap", Assert.Single(candidate.ValidateIds(MaterialIds("", $"<material>{value}</material>")).Failures).ElementName);
            Assert.Equal("Assigned layer", Assert.Single(candidate.ValidateIds(MaterialIds("", $"<material cardinality='prohibited'>{value}</material>")).Failures).ElementName);
            Assert.Equal("Ventilated gap", Assert.Single(candidate.ValidateIds(MaterialIds("", "<material/>")).Failures).ElementName);
        }
        var layers = StepReader.Read(new StringReader(saved)).OfType("IFCMATERIALLAYER").ToArray();
        Assert.All(layers, layer => Assert.Equal(schema == IfcSchema.Ifc4 ? 7 : 3, layer.Arguments.Count));
        Assert.Equal("$", Assert.Single(layers, layer => layer.GetRaw(2) == ".T.").Arguments[0]);

        var edited = opened.AllElements.Single(e => e.Name == "Ventilated gap");
        Assert.Single(edited.MaterialLayerSet!.ForLayerSet.Layers).Material = new IfcMaterial { Name = "DefaultMaterial" };
        Assert.Equal(2, opened.ValidateIds(MaterialIds($"<material>{value}</material>", "")).TotalApplicableElements);

        // The generated material becomes a real one when it is edited in place.
        var renamed = IfcModel.Open(new StringReader(source));
        renamed.AllElements.Single(e => e.Name == "Ventilated gap").MaterialLayerSet!.ForLayerSet.Layers[0].Material.Name = "Insulation";
        foreach (var candidate in new[] { renamed, IfcModel.Open(new StringReader(renamed.ToStepString())) })
            Assert.Equal(1, candidate.ValidateIds(MaterialIds("<material><value><simpleValue>Insulation</simpleValue></value></material>", "")).TotalApplicableElements);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ids_IgnoresConstituentsReplacedByLayerOrProfileAssignments(bool useProfile)
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        var element = model.AllElements.First();
        var steel = new IfcMaterial { Name = "Steel" };
        if (useProfile)
            element.MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Profile", [new(element.Solid!.Profile, steel)]));
        else
            element.MaterialLayerSet = new IfcMaterialLayerSetUsage(new IfcMaterialLayerSet("Layer", [new(steel, 100)]));

        var glass = MaterialIds("<material><value><simpleValue>Glass</simpleValue></value></material>", "");
        var steelFacet = MaterialIds("<material><value><simpleValue>Steel</simpleValue></value></material>", "");
        foreach (var candidate in new[] { model, IfcModel.Open(new StringReader(model.ToStepString())) })
        {
            Assert.Equal(1, candidate.ValidateIds(glass).TotalApplicableElements);
            Assert.Equal(1, candidate.ValidateIds(steelFacet).TotalApplicableElements);
        }
    }

    [Fact]
    public void Ids_MatchesStoredLayerAndProfileLabelsWithoutMatchingPlaceholders()
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        var elements = model.AllElements.ToArray();
        var material = new IfcMaterial { Name = "Actual material" };
        elements[0].MaterialLayerSet = new IfcMaterialLayerSetUsage(new IfcMaterialLayerSet("WallLayers",
            [new(material, 100, name: "Inner layer")]));
        elements[1].MaterialProfileSet = new IfcMaterialProfileSetUsage(new IfcMaterialProfileSet("Profiles",
            [new(elements[1].Solid!.Profile, material, "Frame profile")]));
        var unnamed = model.AddExtrudedRectangle("Unnamed set", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY");
        unnamed.MaterialLayerSet = new IfcMaterialLayerSetUsage(new IfcMaterialLayerSet("Omit this name", [new(material, 50)]));
        var explicitDefault = model.AddExtrudedRectangle("Explicit default", 1200, 100, 1500, ifcType: "IFCBUILDINGELEMENTPROXY");
        explicitDefault.MaterialLayerSet = new IfcMaterialLayerSetUsage(new IfcMaterialLayerSet("Material Layer Set", [new(material, 75)]));

        string source = model.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var layer = Assert.Single(step.OfType("IFCMATERIALLAYER"), l => l.GetString(3) == "Inner layer");
        var profile = Assert.Single(step.OfType("IFCMATERIALPROFILE"));
        var unnamedSet = Assert.Single(step.OfType("IFCMATERIALLAYERSET"), s => s.GetString(1) == "Omit this name");
        source = source.Replace(EntityLine(layer),
            $"#{layer.Id}=IFCMATERIALLAYER($,100.,.T.,'Inner layer',$,'Insulation',$);", StringComparison.Ordinal)
            .Replace(EntityLine(profile),
                $"#{profile.Id}=IFCMATERIALPROFILE('Frame profile',$,{profile.GetRaw(2)},{profile.GetRaw(3)},$,'Structural');", StringComparison.Ordinal)
            .Replace(EntityLine(unnamedSet),
                $"#{unnamedSet.Id}=IFCMATERIALLAYERSET({unnamedSet.GetRaw(0)},$,$);", StringComparison.Ordinal);

        var opened = IfcModel.Open(new StringReader(source));
        string saved = opened.ToStepString();
        foreach (var candidate in new[] { opened, IfcModel.Open(new StringReader(saved)) })
        {
            foreach (var (label, owner) in new[]
            {
                ("Insulation", "Window A"), ("WallLayers", "Window A"), ("Inner layer", "Window A"),
                ("Structural", "Window B"), ("Frame profile", "Window B"), ("Material Layer Set", "Explicit default"),
            })
            {
                string literal = $"<value><simpleValue>{label}</simpleValue></value>";
                string facet = $"<material>{literal}</material>";
                Assert.Equal(1, candidate.ValidateIds(MaterialIds(facet, "")).TotalApplicableElements);
                var prohibited = candidate.ValidateIds(MaterialIds("", $"<material cardinality='prohibited'>{literal}</material>"));
                Assert.Equal(owner, Assert.Single(prohibited.Failures).ElementName);
                var required = candidate.ValidateIds(MaterialIds("", facet));
                Assert.Equal(candidate.AllElements.Count() - 1, required.Failures.Count);
                Assert.DoesNotContain(required.Failures, f => f.ElementName == owner);
            }
            Assert.Equal("Window A", Assert.Single(candidate.ValidateIds(MaterialIds("", "<material/>")).Failures).ElementName);
            Assert.Equal(0, candidate.ValidateIds(MaterialIds("<material><value><simpleValue>DefaultMaterial</simpleValue></value></material>", "")).TotalApplicableElements);
        }
        step = StepReader.Read(new StringReader(saved));
        Assert.Single(step.OfType("IFCMATERIALLAYERSET"), s => s.GetRaw(1) is null);
        Assert.Null(Assert.Single(step.OfType("IFCMATERIALLAYER"), l => l.GetString(5) == "Insulation").GetRef(0));
        Assert.Equal("Structural", Assert.Single(step.OfType("IFCMATERIALPROFILE")).GetString(5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveAndOpen_ReportsOnlyConstituentPartLinksOfTheOwningShape(bool mapped)
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        var timber = model.AllElements.Single(e => e.Name == "Window B");
        timber.MaterialConstituentSet = null;
        timber.Material = new IfcMaterial { Name = "Timber" };
        string source = model.ToStepString();
        Assert.Empty(IfcModel.Open(new StringReader(source)).GeometryImportWarnings);
        var step = StepReader.Read(new StringReader(source));
        var products = step.OfType("IFCBUILDINGELEMENTPROXY").ToDictionary(p => p.GetString(2)!);
        var shape = step.Find(products["Window A"].GetRef(6))!;
        var body = step.Find(Assert.Single(shape.GetRefList(2)))!;
        var frame = step.Find(Assert.Single(body.GetRefList(3)))!;
        var timberShape = step.Find(products["Window B"].GetRef(6))!;
        var timberBody = step.Find(Assert.Single(timberShape.GetRefList(2)))!;
        int id = step.Entities.Keys.Max() + 1;
        string context = body.GetRaw(0)!;
        int frameOwner = mapped ? id + 10 : shape.Id;
        int timberOwner = mapped ? id + 20 : timberShape.Id;
        source = source.Replace(EntityLine(body),
            $"#{body.Id}=IFCSHAPEREPRESENTATION({context},'Body','SweptSolid',(#{frame.Id},#{id + 2}));", StringComparison.Ordinal);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #{id}=IFCCARTESIANPOINT((2000.,0.,0.));
            #{id + 1}=IFCAXIS2PLACEMENT3D(#{id},$,$);
            #{id + 2}=IFCEXTRUDEDAREASOLID({frame.GetRaw(0)},#{id + 1},{frame.GetRaw(2)},{frame.GetRaw(3)});
            #{id + 3}=IFCSHAPEREPRESENTATION({context},'Body','SweptSolid',(#{frame.Id}));
            #{id + 4}=IFCSHAPEREPRESENTATION({context},'Body','SweptSolid',(#{id + 2}));
            #{id + 5}=IFCSHAPEASPECT((#{id + 3}),'Frame',$,.T.,#{frameOwner});
            #{id + 6}=IFCSHAPEASPECT((#{id + 4}),'Glazing',$,.T.,#{frameOwner});
            #{id + 7}=IFCSHAPEREPRESENTATION({context},'Body','SweptSolid',{timberBody.GetRaw(3)});
            #{id + 8}=IFCSHAPEASPECT((#{id + 7}),'Frame',$,.T.,#{timberOwner});

            """);
        if (mapped)
        {
            source = MapShape(source, shape, body.Id, context, frameOwner);
            source = MapShape(source, timberShape, timberBody.Id, context, timberOwner);
        }

        var opened = IfcModel.Open(new StringReader(source));
        var warnings = opened.Validate().Issues.Where(issue => issue.RuleId == "IFC_GEOMETRY_IMPORT").ToArray();
        Assert.Equal(2, warnings.Length);
        Assert.Contains(warnings, issue => issue.Message.Contains($"IFCSHAPEASPECT #{id + 5} 'Frame'", StringComparison.Ordinal));
        Assert.Contains(warnings, issue => issue.Message.Contains($"IFCSHAPEASPECT #{id + 6} 'Glazing'", StringComparison.Ordinal));

        string saved = opened.ToStepString();
        Assert.Empty(StepReader.Read(new StringReader(saved)).OfType("IFCSHAPEASPECT"));
        var reopened = IfcModel.Open(new StringReader(saved));
        var element = Assert.Single(reopened.AllElements, e => e.Name == "Window A");
        Assert.Equal(["Aluminium", "Glass"], element.MaterialConstituentSet!.Constituents.Select(c => c.Material.Name));
        Assert.Equal(24 * 3, element.GetEffectiveMesh()!.Indices.Count);
        Assert.Equal("Timber", reopened.AllElements.Single(e => e.Name == "Window B").Material?.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_ReportsShapeAspectLossThroughPrintSeparators(bool mapped)
    {
        var model = WindowModel(IfcSchema.Ifc4, out _);
        var timber = model.AllElements.Single(e => e.Name == "Window B");
        timber.MaterialConstituentSet = null;
        timber.Material = new IfcMaterial { Name = "Timber" };
        string source = model.ToStepString();
        var step = StepReader.Read(new StringReader(source));
        var products = step.OfType("IFCBUILDINGELEMENTPROXY").ToDictionary(p => p.GetString(2)!);
        var shape = step.Find(products["Window A"].GetRef(6))!;
        var body = step.Find(Assert.Single(shape.GetRefList(2)))!;
        var frame = step.Find(Assert.Single(body.GetRefList(3)))!;
        int id = step.Entities.Keys.Max() + 1;
        string context = body.GetRaw(0)!;
        int frameOwner = mapped ? id + 10 : shape.Id;
        source = source.Replace(EntityLine(body),
            $"#{body.Id}=IFCSHAPEREPRESENTATION({context},'Body','SweptSolid',(#{frame.Id},#{id + 2}));", StringComparison.Ordinal);
        source = source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #{id}=IFCCARTESIANPOINT((2000.,0.,0.));
            #{id + 1}=IFCAXIS2PLACEMENT3D(#{id},$,$);
            #{id + 2}=IFCEXTRUDEDAREASOLID({frame.GetRaw(0)},#{id + 1},{frame.GetRaw(2)},{frame.GetRaw(3)});
            #{id + 3}=IFCSHAPEREPRESENTATION({context},'Body','SweptSolid',(#{frame.Id}));
            #{id + 4}=IFCSHAPEREPRESENTATION({context},'Body','SweptSolid',(#{id + 2}));
            #{id + 5}=IFCSHAPEASPECT((#{id + 3}),'Frame',$,.T.,#{frameOwner});
            #{id + 6}=IFCSHAPEASPECT((#{id + 4}),'Glazing',$,.T.,#{frameOwner});

            """);
        if (mapped)
            source = MapShape(source, shape, body.Id, context, frameOwner);

        var originalWarnings = IfcModel.Open(new StringReader(source)).Validate().Issues
            .Where(issue => issue.RuleId == "IFC_GEOMETRY_IMPORT").Select(issue => issue.Message).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(2, originalWarnings.Length);
        Assert.Contains(originalWarnings, message => message.Contains($"IFCSHAPEASPECT #{id + 5} 'Frame'", StringComparison.Ordinal));
        Assert.Contains(originalWarnings, message => message.Contains($"IFCSHAPEASPECT #{id + 6} 'Glazing'", StringComparison.Ordinal));

        var records = StepReader.Read(new StringReader(source));
        string Decorate(string separator)
        {
            string decorated = source;
            string Wrap(StepEntity record, Func<int, bool> choose)
            {
                var args = record.Arguments.ToArray();
                for (int i = 0; i < args.Length; i++)
                    if (choose(i)) args[i] = $"{separator}{args[i]}{separator}";
                return $"#{record.Id}={record.Type}({string.Join(",", args)});";
            }
            foreach (var aspect in records.OfType("IFCSHAPEASPECT"))
                decorated = decorated.Replace(EntityLine(aspect), Wrap(aspect, _ => true), StringComparison.Ordinal);
            foreach (var product in records.OfType("IFCBUILDINGELEMENTPROXY"))
                decorated = decorated.Replace(EntityLine(product), Wrap(product, i => i == 6), StringComparison.Ordinal);
            foreach (var shapeDef in records.OfType("IFCPRODUCTDEFINITIONSHAPE"))
                decorated = decorated.Replace(EntityLine(shapeDef), Wrap(shapeDef, i => i == 2), StringComparison.Ordinal);
            foreach (var representation in records.OfType("IFCSHAPEREPRESENTATION"))
                decorated = decorated.Replace(EntityLine(representation), Wrap(representation, i => i == 3), StringComparison.Ordinal);
            foreach (var map in records.OfType("IFCREPRESENTATIONMAP"))
                decorated = decorated.Replace(EntityLine(map), Wrap(map, i => i == 1), StringComparison.Ordinal);
            foreach (var item in records.OfType("IFCMAPPEDITEM"))
                decorated = decorated.Replace(EntityLine(item), Wrap(item, i => i == 0), StringComparison.Ordinal);
            return decorated;
        }

        foreach (string separator in new[] { "\\N\\", "\\F\\" })
        {
            string decorated = Decorate(separator);
            Assert.NotEqual(source, decorated);
            var opened = IfcModel.Open(new StringReader(decorated));
            var warnings = opened.Validate().Issues
                .Where(issue => issue.RuleId == "IFC_GEOMETRY_IMPORT").Select(issue => issue.Message).Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(originalWarnings, warnings);

            string saved = opened.ToStepString();
            Assert.Empty(StepReader.Read(new StringReader(saved)).OfType("IFCSHAPEASPECT"));
            var reopened = IfcModel.Open(new StringReader(saved));
            foreach (var candidate in new[] { opened, reopened })
            {
                var element = Assert.Single(candidate.AllElements, e => e.Name == "Window A");
                Assert.Equal(["Aluminium", "Glass"], element.MaterialConstituentSet!.Constituents.Select(c => c.Material.Name));
                Assert.Equal("Timber", candidate.AllElements.Single(e => e.Name == "Window B").Material?.Name);
            }
        }
    }

    private static string MapShape(string source, StepEntity shape, int bodyId, string context, int mapId)
    {
        source = source.Replace(EntityLine(shape),
            $"#{shape.Id}=IFCPRODUCTDEFINITIONSHAPE({string.Join(",", shape.Arguments.Take(2))},(#{mapId + 5}));", StringComparison.Ordinal);
        return source.Insert(source.LastIndexOf("ENDSEC;", StringComparison.Ordinal), $"""
            #{mapId}=IFCREPRESENTATIONMAP(#{mapId + 1},#{bodyId});
            #{mapId + 1}=IFCAXIS2PLACEMENT3D(#{mapId + 2},$,$);
            #{mapId + 2}=IFCCARTESIANPOINT((0.,0.,0.));
            #{mapId + 3}=IFCCARTESIANTRANSFORMATIONOPERATOR3D($,$,#{mapId + 2},1.,$);
            #{mapId + 4}=IFCMAPPEDITEM(#{mapId},#{mapId + 3});
            #{mapId + 5}=IFCSHAPEREPRESENTATION({context},'Body','MappedRepresentation',(#{mapId + 4}));

            """);
    }

    private static XDocument MaterialIds(string applicability, string requirements, string entity = "IFCBUILDINGELEMENTPROXY") => XDocument.Parse($"""
        <ids xmlns="http://standards.buildingsmart.org/IDS"><specifications><specification name="Material">
          <applicability minOccurs="0" maxOccurs="unbounded">
            <entity><name><simpleValue>{entity}</simpleValue></name></entity>
            {applicability}
          </applicability>
          <requirements>{requirements}</requirements>
        </specification></specifications></ids>
        """);

    private static string EntityLine(StepEntity entity) => $"#{entity.Id}={entity.Type}({string.Join(",", entity.Arguments)});";
}
