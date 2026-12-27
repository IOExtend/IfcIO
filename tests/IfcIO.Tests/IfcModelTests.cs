using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using IfcIO.Api;
using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class IfcModelTests
{
    [Fact]
    public void Factories_AllocateDistinctIdsAndExportDistinctGlobalIdsAcrossStoreys()
    {
        var model = IfcModel.Create("Two levels", IfcSchema.Ifc4);
        var lower = model.AddStorey("Lower");
        var upper = model.AddStorey("Upper", 3000);
        var wall = lower.AddWall("Wall");
        IfcApi.Root.CreateBeam(upper, "Beam");
        model.AddExtrudedRectangle("Column", 250, 250, 3000, storey: upper, ifcType: "IFCCOLUMN");
        model.AddSpace("Room", storey: upper);
        model.AddOpening(wall, "Void");

        var products = model.AllElements.Concat<IfcElement>(model.AllSpaces).Concat(model.AllOpenings).ToList();
        Assert.Equal(5, products.Count);
        Assert.Equal(products.Count, products.Select(element => element.Id).Distinct().Count());

        var file = StepReader.Read(new StringReader(model.ToStepString()));
        var guids = file.Entities.Values.Where(entity => entity.Type is "IFCWALL" or "IFCBEAM" or "IFCCOLUMN" or "IFCSPACE" or "IFCOPENINGELEMENT")
            .Select(entity => entity.GetString(0)).ToList();
        Assert.Equal(products.Count, guids.Count);
        Assert.Equal(products.Count, guids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Open_ReservesImportedProductIdsWhenAddingToExistingAndNewStoreys()
    {
        const string source = """
            HEADER; FILE_SCHEMA(('IFC4')); ENDSEC;
            DATA;
            #2=IFCWALL('01vctVUKr0kugbFTf53O9L',$,'Imported wall',$,$,$,$,$,.STANDARD.);
            ENDSEC;
            """;
        var reopened = IfcModel.Open(new StringReader(source));
        var original = Assert.Single(reopened.AllElements);

        reopened.Storeys[0].AddSlab("Added slab");
        IfcApi.Root.CreateBeam(reopened.AddStorey("Roof"), "Added beam");
        reopened.AddElement(new IfcElement { Id = 4, Name = "Manually assigned" });
        reopened.Storeys[0].AddColumn("Added column");

        Assert.Equal(5, reopened.AllElements.Select(element => element.Id).Distinct().Count());
        Assert.Contains(reopened.AllElements, element => ReferenceEquals(original, element));
    }

    [Fact]
    public void Save_ReusedUserIdsDoNotGenerateDuplicateGlobalIds()
    {
        var model = IfcModel.Create("Manual IDs", IfcSchema.Ifc4);
        var lower = model.AddStorey("Lower");
        var upper = model.AddStorey("Upper");
        string assigned = IfcGuid.FromElementId(7);
        model.AddElement(new IfcElement { Id = 7, Name = "Lower wall", IfcType = "IFCWALL" }, lower);
        model.AddElement(new IfcElement { Id = 7, Name = "Upper wall", IfcType = "IFCWALL" }, upper);
        model.AddElement(new IfcElement { Id = 8, Name = "Explicit wall", IfcType = "IFCWALL", GlobalId = assigned }, upper);

        Dictionary<string, string?> WallsByName() => StepReader.Read(new StringReader(model.ToStepString())).OfType("IFCWALL")
            .ToDictionary(e => e.GetString(2)!, e => e.GetString(0), StringComparer.Ordinal);
        var first = WallsByName();
        Assert.Equal(3, first.Values.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(assigned, first["Explicit wall"]);

        model.Storeys.Reverse();
        var reordered = WallsByName();
        foreach (var (name, guid) in first) Assert.Equal(guid, reordered[name]);
    }

    [Fact]
    public void Factories_ReserveDirectListEditsAndAttachPassedStoreys()
    {
        var model = IfcModel.Create("Public collections");
        var upper = new IfcBuildingStorey { Name = "Upper" };
        model.Storeys.Add(upper);
        model.Storeys[0].Elements.Add(new IfcElement { Id = 1, Name = "Directly added" });

        var first = model.AddMesh("First mesh", [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [0, 1, 2], storey: upper);
        var wall = upper.AddWall("Wall");
        upper.Elements[1] = new IfcElement { Id = 4, Name = "Same-position replacement" };
        var beam = upper.AddBeam("After replacement");

        Assert.Equal(2, first.Id);
        Assert.Equal(3, wall.Id);
        Assert.Equal(5, beam.Id);
        Assert.Equal(4, model.AllElements.Select(element => element.Id).Distinct().Count());
    }

    [Fact]
    public void Save_GeneratedOccurrenceGlobalIdDoesNotCollideWithASystem()
    {
        var model = IfcModel.Create("System");
        var wall = model.Storeys[0].AddWall("Wall");
        var system = model.AddSystem("System");
        system.GlobalId = IfcGuid.FromElementId(wall.Id);

        var step = StepReader.Read(new StringReader(model.ToStepString()));
        Assert.Equal(system.GlobalId, Assert.Single(step.OfType("IFCSYSTEM")).GetString(0));
        Assert.NotEqual(system.GlobalId, Assert.Single(step.OfType("IFCWALL")).GetString(0));
    }

    [Fact]
    public void ExtractAndMerge_KeepTheNewStoreysAttachedToTheModelAllocator()
    {
        var first = IfcModel.Create("First");
        first.AddStorey("Lower").AddWall("Wall");
        var second = IfcModel.Create("Second");
        second.AddStorey("Upper", 3000).AddSlab("Slab");

        var merged = IfcModel.Merge([first, second]);
        var extracted = merged.Extract(_ => true);
        foreach (var model in new[] { merged, extracted })
        {
            IfcApi.Spatial.AssignContainer(model.Storeys[0], new IfcElement { Id = 3, Name = "Custom element" });
            IfcApi.Root.CreateBeam(model.Storeys[1], "Later beam");
            Assert.Equal(4, model.AllElements.Select(element => element.Id).Distinct().Count());
        }
    }

    [Fact]
    public void IfcGuid_RoundTrip_ParsesCorrectly()
    {
        var original = Guid.NewGuid();
        string ifcGuid = IfcGuid.ToIfcGuid(original);

        Assert.Equal(22, ifcGuid.Length);

        var parsed = IfcGuid.Parse(ifcGuid);
        Assert.NotNull(parsed);
        Assert.Equal(original, parsed.Value);
    }

    [Fact]
    public void IfcGuid_FromElementId_IsDeterministic()
    {
        string id1 = IfcGuid.FromElementId(12345, "TestNamespace");
        string id2 = IfcGuid.FromElementId(12345, "TestNamespace");
        string id3 = IfcGuid.FromElementId(54321, "TestNamespace");

        Assert.Equal(id1, id2);
        Assert.NotEqual(id1, id3);
    }

    [Theory]
    [InlineData("\U0001F600", @"\X4\0001F600\X0\")]
    [InlineData("a\U0001D11E\u00DFb", @"a\X4\0001D11E\X0\\X\DFb")]
    [InlineData("\u0416\U0001F600\U0001F638\u0416", @"\X2\0416\X0\\X4\0001F6000001F638\X0\\X2\0416\X0\")]
    public void StepWriter_EscapesCharactersOutsideTheBasicPlaneAsX4(string text, string expected)
    {
        // \X2\ holds 16-bit characters: IfcOpenShell dropped an emoji written there as a surrogate pair
        string escaped = StepWriter.Escape(text);
        Assert.Equal(expected, escaped);
        Assert.Equal(text, StepWriter.Unescape(escaped));
    }

    [Fact]
    public void StepWriter_ReplacesIsolatedSurrogatesWithReplacementCharacter()
    {
        // Built here rather than in InlineData: test-data serialization mangles lone surrogates.
        string high = ((char)0xD83D).ToString();
        string low = ((char)0xDE00).ToString();

        Assert.Equal(@"a\X2\FFFD\X0\", StepWriter.Escape("a" + high));
        Assert.Equal(@"a\X2\FFFD\X0\", StepWriter.Escape("a" + low));
        Assert.Equal(@"\X2\FFFD\X0\b", StepWriter.Escape(high + "b"));
        Assert.Equal(@"a\X4\0001F600\X0\\X2\FFFD\X0\b", StepWriter.Escape("a" + char.ConvertFromUtf32(0x1F600) + low + "b"));
    }

    [Fact]
    public void StepWriter_ReadsLegacyX2SurrogatePairs()
    {
        Assert.Equal("\U0001F600", StepWriter.Unescape(@"\X2\D83DDE00\X0\"));
    }

    [Fact]
    public void StepWriter_EscapesUnicodeCyrillicCorrectly()
    {
        string cyrillic = "Стена монолитная";
        string escaped = StepWriter.Escape(cyrillic);

        Assert.Contains(@"\X2\", escaped);
        Assert.Contains(@"\X0\", escaped);

        string? unescaped = StepWriter.Unescape(escaped);
        Assert.Equal(cyrillic, unescaped);
    }

    [Fact]
    public void StepWriter_RealFormatting_AlwaysIncludesDecimalPoint()
    {
        Assert.Contains(".", StepWriter.Real(0));
        Assert.Contains(".", StepWriter.Real(100));
        Assert.Contains(".", StepWriter.Real(123.456));

        Assert.Contains(".", StepWriter.RealExact(0));
        Assert.Contains(".", StepWriter.RealExact(100));
    }

    [Fact]
    public void IfcModel_BuildsValidCoordinationViewStepFile()
    {
        var model = IfcModel.Create("Residential Complex Building A", IfcSchema.Ifc2x3);
        model.Author = "Test Author";
        model.Organization = "IOExtend";

        var storey1 = model.AddStorey("Floor 1", 0.0);
        var storey2 = model.AddStorey("Floor 2", 3300.0);

        var concrete = new IfcMaterial { Name = "Concrete B25", R = 0.7, G = 0.72, B = 0.75 };

        // Tetrahedron mesh
        var vertices = new[]
        {
            new IfcVector3(0, 0, 0),
            new IfcVector3(2000, 0, 0),
            new IfcVector3(1000, 2000, 0),
            new IfcVector3(1000, 1000, 2000),
        };
        var indices = new[]
        {
            0, 2, 1,
            0, 1, 3,
            1, 2, 3,
            2, 0, 3,
        };

        var wall = model.AddMesh("Стена монолитная 200", vertices, indices, concrete, storey1);
        var pset = wall.GetOrCreatePropertySet("Pset_WallCommon");
        pset.Add("LoadBearing", true);
        pset.Add("Thickness", 200.0);
        pset.Add("FireRating", "REI 120");

        using var sw = new StringWriter();
        model.Save(sw, "BuildingA.ifc");

        string ifc = sw.ToString();

        // 1. Structure
        Assert.StartsWith("ISO-10303-21;", ifc.TrimStart());
        Assert.Contains("HEADER;", ifc);
        Assert.Contains("FILE_SCHEMA(('IFC2X3'));", ifc);
        Assert.Contains("DATA;", ifc);
        Assert.Contains("END-ISO-10303-21;", ifc);

        // 2. Spatial Entities
        Assert.Contains("IFCPROJECT(", ifc);
        Assert.Contains("IFCSITE(", ifc);
        Assert.Contains("IFCBUILDING(", ifc);
        Assert.Contains("IFCBUILDINGSTOREY(", ifc);
        Assert.Contains("IFCRELAGGREGATES(", ifc);
        Assert.Contains("IFCRELCONTAINEDINSPATIALSTRUCTURE(", ifc);

        // 3. Wall classification
        Assert.Contains("IFCWALL(", ifc);

        // 4. Geometry
        Assert.Contains("IFCFACETEDBREP(", ifc);
        Assert.Contains("IFCCLOSEDSHELL(", ifc);
        Assert.Contains("IFCFACE(", ifc);
        Assert.Contains("IFCPOLYLOOP(", ifc);
        Assert.Contains("IFCCARTESIANPOINT(", ifc);

        // 5. Materials
        Assert.Contains("IFCSURFACESTYLE(", ifc);
        Assert.Contains("IFCCOLOURRGB(", ifc);
        Assert.Contains("IFCSTYLEDITEM(", ifc);

        // 6. Properties
        Assert.Contains("IFCPROPERTYSET(", ifc);
        Assert.Contains("Pset_WallCommon", ifc);
        Assert.Contains("IFCPROPERTYSINGLEVALUE(", ifc);
        Assert.Contains("IFCRELDEFINESBYPROPERTIES(", ifc);
    }

    [Fact]
    public void StepReader_ParsesGeneratedStepFile()
    {
        var model = IfcModel.Create("Reader Test", IfcSchema.Ifc2x3);
        model.AddMesh("Колонна К-1", [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [0, 1, 2]);

        using var sw = new StringWriter();
        model.Save(sw, "test.ifc");

        using var sr = new StringReader(sw.ToString());
        var step = StepReader.Read(sr);

        Assert.Equal("IFC2X3", step.Schema);
        Assert.NotEmpty(step.Entities);
        Assert.Single(step.OfType("IFCPROJECT"));
        Assert.Single(step.OfType("IFCCOLUMN"));
        Assert.Single(step.OfType("IFCSHELLBASEDSURFACEMODEL"));
    }

    [Fact]
    public void IfcModel_Ifc4Schema_EmitsIfc4HeaderAndTessellation()
    {
        var model = IfcModel.Create("IFC4 Model", IfcSchema.Ifc4);
        model.UseTessellationInIfc4 = true;
        model.AddMesh("Плита перекрытия", [new(0, 0, 0), new(2000, 0, 0), new(0, 2000, 0)], [0, 1, 2]);

        using var sw = new StringWriter();
        model.Save(sw, "ifc4.ifc");
        string ifc = sw.ToString();

        Assert.Contains("FILE_SCHEMA(('IFC4'));", ifc);
        Assert.Contains("DesignTransferView", ifc);
        Assert.Contains("IFCTRIANGULATEDFACESET(", ifc);
        Assert.Equal(".F.", Assert.Single(StepReader.Read(new StringReader(ifc)).OfType("IFCTRIANGULATEDFACESET")).GetRaw(2));
        Assert.Contains("IFCCARTESIANPOINTLIST3D(", ifc);
        Assert.Contains("'Tessellation'", ifc);
    }

    [Fact]
    public void IfcModel_TypeProducts_EmitsTypeDefinitionsAndRelation()
    {
        var model = IfcModel.Create("Typed Project", IfcSchema.Ifc4);
        var wallType = model.GetOrCreateType("W200_Concrete", "IFCWALLTYPE");

        var elem = model.AddMesh("Стена 1", [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [0, 1, 2]);
        elem.TypeProduct = wallType;

        using var sw = new StringWriter();
        model.Save(sw, "typed.ifc");
        string ifc = sw.ToString();

        Assert.Contains("IFCWALLTYPE(", ifc);
        Assert.Contains("IFCRELDEFINESBYTYPE(", ifc);
        Assert.Contains("W200_Concrete", ifc);
    }

    [Fact]
    public void IfcModel_Open_NormalizesLengthQuantitiesToTheModelLengthUnit()
    {
        const string input = """
            ISO-10303-21;
            HEADER; FILE_SCHEMA(('IFC4')); ENDSEC;
            DATA;
            #1=IFCPROJECT('01vctVUKr0kugbFTf53O9L',$,'Units',$,$,$,$,(),#2);
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.CENTI.,.METRE.);
            #4=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #6=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(0.3048),#4);
            #7=IFCCONVERSIONBASEDUNITWITHOFFSET(#5,.LENGTHUNIT.,'FOOT',#6,0.);
            #10=IFCWALL('10vctVUKr0kugbFTf53O9L',$,'Wall',$,$,$,$,$,.STANDARD.);
            #11=IFCQUANTITYLENGTH('Project length',$,$,250.,$);
            #12=IFCQUANTITYLENGTH('Explicit units',$,#7,3.,$);
            #13=IFCELEMENTQUANTITY('13vctVUKr0kugbFTf53O9L',$,'Dimensions',$,$,(#11,#12));
            #14=IFCRELDEFINESBYPROPERTIES('14vctVUKr0kugbFTf53O9L',$,$,$,(#10),#13);
            ENDSEC;
            END-ISO-10303-21;
            """;

        var model = IfcModel.Open(new StringReader(input));
        Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var quantities = Assert.Single(Assert.Single(reopened.AllElements).QuantitySets).Quantities;
        Assert.Collection(quantities,
            q => Assert.Equal(2.5, Assert.IsType<IfcQuantityLength>(q).LengthValue),
            q => Assert.Equal(0.9144, Assert.IsType<IfcQuantityLength>(q).LengthValue, 9));
    }

    [Fact]
    public void IfcModel_Save_MetreBasedCostQuantityHasExplicitUnitInImperialProject()
    {
        var model = IfcModel.Create("Imperial cost plan", IfcSchema.Ifc4);
        model.LengthUnit = IfcLengthUnit.Foot;
        model.AddCostSchedule("Materials").AddCostItem("Pipe", unitRate: 15, quantity: 10, unitBasis: "m");

        var step = StepReader.Read(new StringReader(model.ToStepString()));

        var quantity = Assert.Single(step.OfType("IFCQUANTITYLENGTH"));
        Assert.Equal(10.0, quantity.GetReal(3));
        var unit = step.Find(quantity.GetRef(2));
        Assert.NotNull(unit);
        Assert.Equal("IFCSIUNIT", unit.Type);
        Assert.Equal(".METRE.", unit.GetRaw(3));
        Assert.Null(unit.GetRaw(2));
    }

    [Fact]
    public void IfcModel_Open_ImportsOnlySupportedProductOccurrences()
    {
        const string input = """
            ISO-10303-21;
            HEADER; FILE_SCHEMA(('IFC4')); ENDSEC;
            DATA;
            #1=IFCWALL('01vctVUKr0kugbFTf53O9L',$,'Wall',$,$,$,$,$,.STANDARD.);
            #2=ifcwallstandardcase('02vctVUKr0kugbFTf53O9L',$,'Standard wall',$,$,$,$,$,.STANDARD.);
            #3=IFCSTAIRFLIGHT('03vctVUKr0kugbFTf53O9L',$,'Flight',$,$,$,$,$,$,$,$,$,.STRAIGHT.);
            #4=IFCDOORSTANDARDCASE('04vctVUKr0kugbFTf53O9L',$,'Door',$,$,$,$,$,$,$,.DOOR.,.SINGLE_SWING_LEFT.,$);
            #5=IFCPIPESEGMENT('05vctVUKr0kugbFTf53O9L',$,'MEP segment',$,$,$,$,$,.RIGIDSEGMENT.);
            #20=IFCWALLTYPE('20vctVUKr0kugbFTf53O9L',$,'Wall type',$,$,$,$,$,$,.STANDARD.);
            #21=IFCDOORSTYLE('21vctVUKr0kugbFTf53O9L',$,'Door style',$,$,$,$,$,.SINGLE_SWING_LEFT.,.WOOD.,.F.,.F.);
            #22=IFCWINDOWLININGPROPERTIES('22vctVUKr0kugbFTf53O9L',$,'Window lining',$,$,$,$,$,$,$,$,$,$,$,$,$);
            #23=IFCSLABTYPE('23vctVUKr0kugbFTf53O9L',$,'Slab type',$,$,$,$,$,$,.FLOOR.);
            #24=IFCBEAMTYPE('24vctVUKr0kugbFTf53O9L',$,'Beam type',$,$,$,$,$,$,.BEAM.);
            #25=IFCWALLNOTSUPPORTED('25vctVUKr0kugbFTf53O9L',$,'Not supported',$,$,$,$,$);
            ENDSEC;
            END-ISO-10303-21;
            """;

        using var reader = new StringReader(input);
        var model = IfcModel.Open(reader);

        Assert.Collection(model.AllElements.OrderBy(e => e.Id),
            element => Assert.Equal(1, element.Id),
            element => Assert.Equal(2, element.Id),
            element => Assert.Equal(3, element.Id),
            element => Assert.Equal(4, element.Id),
            element => Assert.Equal(5, element.Id));
    }

    [Fact]
    public void IfcModel_SaveZip_CreatesValidIfcZipArchive()
    {
        var model = IfcModel.Create("Zipped Building", IfcSchema.Ifc2x3);
        model.AddMesh("Фундамент ФМ-1", [new(0, 0, 0), new(5000, 0, 0), new(0, 5000, 0)], [0, 1, 2]);

        string tempZip = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.ifczip");
        try
        {
            model.Save(tempZip);
            Assert.True(File.Exists(tempZip));

            using var fs = File.OpenRead(tempZip);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            Assert.Single(zip.Entries);
            Assert.EndsWith(".ifc", zip.Entries[0].Name, StringComparison.OrdinalIgnoreCase);

            using var entryStream = zip.Entries[0].Open();
            using var reader = new StreamReader(entryStream);
            string ifcContent = reader.ReadToEnd();
            Assert.Contains("ISO-10303-21;", ifcContent);
            Assert.Contains("IFCFOOTING(", ifcContent);
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
        }
    }

    [Fact]
    public void IfcModel_Open_Roundtrip_ReconstructsModelElementsAndMeshes()
    {
        var original = IfcModel.Create("Roundtrip Project", IfcSchema.Ifc2x3);
        var storey = original.AddStorey("2nd Floor", 3600.0);
        var mat = new IfcMaterial { Name = "Steel S355", R = 0.2, G = 0.4, B = 0.8 };

        var wall = original.AddMesh("Балка Б-1", [new(0, 0, 0), new(100, 0, 0), new(0, 50, 0)], [0, 1, 2], mat, storey);
        var pset = wall.GetOrCreatePropertySet("Pset_BeamCommon");
        pset.Add("Span", 6000.0);
        pset.Add("Profile", "HEA 300");

        string tempIfc = Path.Combine(Path.GetTempPath(), $"roundtrip_{Guid.NewGuid():N}.ifc");
        try
        {
            original.Save(tempIfc);

            // Reopen
            var restored = IfcModel.Open(tempIfc);

            Assert.Equal("Roundtrip Project", restored.ProjectName);
            Assert.NotEmpty(restored.Storeys);
            var restoredStorey = restored.Storeys.Find(s => s.Name == "2nd Floor");
            Assert.NotNull(restoredStorey);
            Assert.Equal(3600.0, restoredStorey.Elevation, precision: 2);

            Assert.NotEmpty(restored.AllElements);
            var restoredElem = restored.AllElements.First();
            Assert.Contains("Балка", restoredElem.Name);
            Assert.NotNull(restoredElem.Mesh);
            Assert.Equal(3, restoredElem.Mesh.Vertices.Count);
            Assert.Equal(3, restoredElem.Mesh.Indices.Count);

            // Verify property roundtrip
            var restoredPset = restoredElem.PropertySets.Find(p => p.Name == "Pset_BeamCommon");
            Assert.NotNull(restoredPset);
            Assert.Equal("HEA 300", restoredPset.GetValue("Profile"));

            // Verify material roundtrip
            Assert.NotNull(restoredElem.Material);
            Assert.Equal("Steel S355", restoredElem.Material.Name);
            Assert.Equal(0.2, restoredElem.Material.R, precision: 2);
        }
        finally
        {
            if (File.Exists(tempIfc)) File.Delete(tempIfc);
        }
    }

    [Fact]
    public void IfcModel_SaveGlb_ProducesValidGlbContainer()
    {
        var model = IfcModel.Create("GLB Export Test", IfcSchema.Ifc4);
        var mat = new IfcMaterial { Name = "Glass", R = 0.1, G = 0.8, B = 0.9, Alpha = 0.5 };
        model.AddMesh("Витраж", [new(0, 0, 0), new(100, 0, 0), new(0, 100, 0)], [0, 1, 2], mat);

        string tempGlb = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.glb");
        try
        {
            model.SaveGlb(tempGlb);
            Assert.True(File.Exists(tempGlb));

            byte[] bytes = File.ReadAllBytes(tempGlb);
            Assert.True(bytes.Length > 20);

            // Check glTF magic
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0, 4));
            Assert.Equal(0x46546C67u, magic); // "glTF"
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4, 4));
            Assert.Equal(2u, version);

            // Verify JSON chunk
            uint jsonLen = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12, 4));
            string jsonText = System.Text.Encoding.UTF8.GetString(bytes, 20, (int)jsonLen);
            using var doc = JsonDocument.Parse(jsonText);
            var root = doc.RootElement;
            Assert.True(root.TryGetProperty("asset", out _));
            Assert.True(root.TryGetProperty("meshes", out _));
            Assert.True(root.TryGetProperty("materials", out _));
        }
        finally
        {
            if (File.Exists(tempGlb)) File.Delete(tempGlb);
        }
    }

    [Fact]
    public void IfcModel_SaveObj_ProducesValidObjAndMtl()
    {
        var model = IfcModel.Create("OBJ Export Test", IfcSchema.Ifc2x3);
        var mat = new IfcMaterial { Name = "Wood", R = 0.6, G = 0.4, B = 0.2 };
        model.AddMesh("Ограждение", [new(0, 0, 0), new(10, 0, 0), new(0, 10, 0)], [0, 1, 2], mat);

        string tempObj = Path.Combine(Path.GetTempPath(), $"test_{Guid.NewGuid():N}.obj");
        string tempMtl = Path.ChangeExtension(tempObj, ".mtl");
        try
        {
            model.SaveObj(tempObj);
            Assert.True(File.Exists(tempObj));
            Assert.True(File.Exists(tempMtl));

            string objContent = File.ReadAllText(tempObj);
            Assert.Contains("v ", objContent);
            Assert.Contains("f 1 2 3", objContent);
            Assert.Contains("mtllib", objContent);
            Assert.Contains("usemtl Wood", objContent);

            string mtlContent = File.ReadAllText(tempMtl);
            Assert.Contains("newmtl Wood", mtlContent);
            Assert.Contains("Kd ", mtlContent);
        }
        finally
        {
            if (File.Exists(tempObj)) File.Delete(tempObj);
            if (File.Exists(tempMtl)) File.Delete(tempMtl);
        }
    }
}
