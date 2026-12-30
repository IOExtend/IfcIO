using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class ProductOccurrenceTests
{
    private static string BuildIfc(string schema, string products, string representation = "Body") => $$"""
        ISO-10303-21;
        HEADER;
        FILE_SCHEMA(('{{schema}}'));
        ENDSEC;
        DATA;
        #1=IFCPROJECT('0YvctVUKr0kugbFTf53O9L',$,'Occurrences',$,$,$,$,(#7),#2);
        #2=IFCUNITASSIGNMENT((#3));
        #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
        #4=IFCCARTESIANPOINT((0.,0.,0.));
        #5=IFCAXIS2PLACEMENT3D(#4,$,$);
        #6=IFCLOCALPLACEMENT($,#5);
        #7=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#5,$);
        #8=IFCCARTESIANPOINT((0.,0.));
        #9=IFCAXIS2PLACEMENT2D(#8,$);
        #10=IFCRECTANGLEPROFILEDEF(.AREA.,$,#9,20.,10.);
        #11=IFCDIRECTION((0.,0.,1.));
        #12=IFCEXTRUDEDAREASOLID(#10,#5,#11,100.);
        #13=IFCSHAPEREPRESENTATION(#7,'{{representation}}','SweptSolid',(#12));
        #14=IFCPRODUCTDEFINITIONSHAPE($,$,(#13));
        {{products}}
        ENDSEC;
        END-ISO-10303-21;
        """;

    [Theory]
    [InlineData("IFC2X3", "IFCCURTAINWALL", "")]
    [InlineData("IFC2X3", "IFCPILE", ",.NOTDEFINED.,$")]
    [InlineData("IFC4", "IFCFURNITURE", ",$")]
    [InlineData("IFC4", "IFCACTUATOR", ",$")]
    [InlineData("IFC4", "IFCRAMP", ",$")]
    [InlineData("IFC4X3_ADD2", "IFCCOURSE", ",$")]
    public void Open_ConcreteProductWithBody_KeepsTypeTagAndMesh(string schema, string type, string tail)
    {
        string ifc = BuildIfc(schema, $"#20={type}('1YvctVUKr0kugbFTf53O9L',$,'Product',$,$,#6,#14,'P-01'{tail});");
        var model = IfcModel.Open(new StringReader(ifc));
        var product = Assert.Single(model.AllElements);
        Assert.Equal(type, product.IfcType);
        Assert.Equal("P-01", product.Tag);
        Assert.Equal(new IfcBoundingBox(new(-10, -5, 0), new(10, 5, 100)), product.Mesh!.BoundingBox);
    }

    [Fact]
    public void Open_OtherProductsRequireBody_AndLegacyMetadataOnlyElementsRemain()
    {
        string ifc = BuildIfc("IFC4", """
            #20=IFCACTUATOR('1YvctVUKr0kugbFTf53O9L',$,'Axis only',$,$,#6,#14,$,$);
            #21=IFCWALL('2YvctVUKr0kugbFTf53O9L',$,'Wall metadata',$,$,#6,$,$,$);
            """, representation: "Axis");
        var model = IfcModel.Open(new StringReader(ifc));
        var wall = Assert.Single(model.AllElements);
        Assert.Equal("IFCWALL", wall.IfcType);
        Assert.Null(wall.Mesh);
    }

    [Fact]
    public void Open_ExcludeSpatialStructuresTypesAndWrongSchemaOccurrences()
    {
        string ifc = BuildIfc("IFC2X3", """
            #20=IFCBUILDING('1YvctVUKr0kugbFTf53O9L',$,'Building',$,$,#6,#14,$,.ELEMENT.,$,$,$);
            #21=IFCACTUATOR('2YvctVUKr0kugbFTf53O9L',$,'IFC4 only',$,$,#6,#14,$,$);
            #22=IFCCURTAINWALLTYPE('3YvctVUKr0kugbFTf53O9L',$,'Type',$,$,$,(#24),$,$,.NOTDEFINED.);
            #24=IFCREPRESENTATIONMAP(#5,#13);
            #25=IFCDISTRIBUTIONPORT('4YvctVUKr0kugbFTf53O9L',$,'Port',$,$,#6,#14,.SOURCE.);
            #26=IFCVENDORPROXY('5YvctVUKr0kugbFTf53O9L',$,'Unknown',$,$,#6,#14,$);
            """);
        Assert.Empty(IfcModel.Open(new StringReader(ifc)).AllElements);
    }

    [Fact]
    public void Open_SiteWithBody_ImportsTerrainButNotMetadataOnlySite()
    {
        string ifc = BuildIfc("IFC2X3", """
            #20=IFCSITE('1YvctVUKr0kugbFTf53O9L',$,'Terrain',$,$,#6,#14,$,.ELEMENT.,$,$,$,$,$);
            #21=IFCSITE('2YvctVUKr0kugbFTf53O9L',$,'No terrain',$,$,#6,$,$,.ELEMENT.,$,$,$,$,$);
            """);
        var terrain = Assert.Single(IfcModel.Open(new StringReader(ifc)).AllElements);
        Assert.Equal("IFCSITE", terrain.IfcType);
        Assert.Null(terrain.Tag);
        Assert.Equal(12, terrain.Mesh!.TriangleCount);
    }

    [Fact]
    public void Open_NestedRamp_InheritsTheStoreyOfItsContainer()
    {
        string ifc = BuildIfc("IFC4", """
            #20=IFCBUILDINGSTOREY('1YvctVUKr0kugbFTf53O9L',$,'Ground',$,$,#6,$,$,.ELEMENT.,0.);
            #21=IFCBUILDINGSTOREY('2YvctVUKr0kugbFTf53O9L',$,'Upper',$,$,#6,$,$,.ELEMENT.,3000.);
            #22=IFCRAMP('3YvctVUKr0kugbFTf53O9L',$,'Parent ramp',$,$,#6,$,$,$);
            #23=IFCRAMP('4YvctVUKr0kugbFTf53O9L',$,'Ramp body',$,$,#6,#14,'Ramp-01',$);
            #24=IFCRELCONTAINEDINSPATIALSTRUCTURE('5YvctVUKr0kugbFTf53O9L',$,$,$,(#22),#21);
            #25=IFCRELAGGREGATES('6YvctVUKr0kugbFTf53O9L',$,$,$,#22,(#23));
            """);
        var model = IfcModel.Open(new StringReader(ifc));
        Assert.Empty(model.Storeys[0].Elements);
        var ramp = Assert.Single(model.Storeys[1].Elements);
        Assert.Equal("Ramp-01", ramp.Tag);
        Assert.NotNull(ramp.Mesh);
    }

    [Fact]
    public void Open_UnreadableBody_DoesNotUseClearanceAsTheProductMesh()
    {
        string ifc = BuildIfc("IFC4", """
            #20=IFCACTUATOR('1YvctVUKr0kugbFTf53O9L',$,'Actuator',$,$,#6,#14,$,$);
            #21=IFCSWEPTDISKSOLIDPOLYGONAL(#22,1.,$,$,$,40.);
            #22=IFCPOLYLINE((#4,#23,#25));
            #23=IFCCARTESIANPOINT((0.,0.,100.));
            #24=IFCSHAPEREPRESENTATION(#7,'Clearance','SweptSolid',(#12));
            #25=IFCCARTESIANPOINT((20.,0.,100.));
            """)
            .Replace("'Body','SweptSolid',(#12)", "'Body','AdvancedSweptSolid',(#21)", StringComparison.Ordinal)
            .Replace("$,$,(#13)", "$,$,(#13,#24)", StringComparison.Ordinal);

        var product = Assert.Single(IfcModel.Open(new StringReader(ifc)).AllElements);
        Assert.Equal("IFCACTUATOR", product.IfcType);
        Assert.Null(product.Mesh);
        // Open skips an actuator without a body, so it is saved as a proxy.
        string saved = IfcModel.Open(new StringReader(ifc)).ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        Assert.Null(Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY")).GetRef(6));
        Assert.Empty(step.OfType("IFCPRODUCTDEFINITIONSHAPE"));
        Assert.Equal(product.GlobalId, Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements).GlobalId);
    }

    [Fact]
    public void Open_SubtractionFeature_KeepsItsMetadataOnlyHost()
    {
        string ifc = BuildIfc("IFC4", """
            #20=IFCELEMENTASSEMBLY('1YvctVUKr0kugbFTf53O9L',$,'Assembly',$,$,#6,$,$,$,$);
            #21=IFCVOIDINGFEATURE('2YvctVUKr0kugbFTf53O9L',$,'Opening',$,$,#6,#14,$,$);
            #22=IFCRELVOIDSELEMENT('3YvctVUKr0kugbFTf53O9L',$,$,$,#20,#21);
            """);
        var model = IfcModel.Open(new StringReader(ifc));
        var assembly = Assert.Single(model.AllElements);
        Assert.Equal("IFCELEMENTASSEMBLY", assembly.IfcType);
        Assert.Null(assembly.Mesh);
        Assert.NotNull(Assert.Single(assembly.Openings).Mesh);
    }

    [Fact]
    public void Open_NonElementProductWithBody_DoesNotTreatExtraAttributeAsTag()
    {
        var model = IfcModel.Open(new StringReader(BuildIfc("IFC4", """
            #20=IFCANNOTATION('1YvctVUKr0kugbFTf53O9L',$,'Annotation',$,$,#6,#14);
            """)));
        var annotation = Assert.Single(model.AllElements);
        Assert.Equal("IFCANNOTATION", annotation.IfcType);
        Assert.Null(annotation.Tag);
        Assert.Equal(12, annotation.Mesh!.TriangleCount);
    }

    [Fact]
    public void Open_Proxy_ReadsItsOwnTagAttribute()
    {
        var model = IfcModel.Open(new StringReader(BuildIfc("IFC4", """
            #20=IFCPROXY('1YvctVUKr0kugbFTf53O9L',$,'Proxy',$,$,#6,#14,.PRODUCT.,'Proxy tag');
            """)));
        Assert.Equal("Proxy tag", Assert.Single(model.AllElements).Tag);
    }

    [Theory]
    [InlineData("IFCOPENINGSTANDARDCASE", ".OPENING.")]
    [InlineData("IFCVOIDINGFEATURE", "$")]
    public void Open_SubtractionFeature_IsAttachedToHostAndNotDuplicated(string type, string predefinedType)
    {
        var model = IfcModel.Open(new StringReader(BuildIfc("IFC4", $"""
            #20=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#6,#14,$,$);
            #21={type}('2YvctVUKr0kugbFTf53O9L',$,'Opening',$,$,#6,#14,$,{predefinedType});
            #22=IFCRELVOIDSELEMENT('3YvctVUKr0kugbFTf53O9L',$,$,$,#20,#21);
            """)));
        var wall = Assert.Single(model.AllElements);
        var opening = Assert.Single(wall.Openings);
        Assert.Equal(type, opening.IfcType);
        Assert.NotNull(opening.Mesh);
    }

    // A class without a dedicated writer is written as itself, with the attributes its schema declares after Tag,
    // and those attributes are kept as read when the file is saved again in its schema. A standard case without its
    // material usage is written as its parent class, with the same attributes.
    [Theory]
    [InlineData("IFC2X3", "IFCCURTAINWALL", "", null)]
    [InlineData("IFC4", "IFCFURNITURE", ",$", null)]
    [InlineData("IFC4", "IFCFURNITURE", ",.CHAIR.", null)]
    [InlineData("IFC2X3", "IFCWALLSTANDARDCASE", "", "IFCWALL")]
    [InlineData("IFC4", "IFCWALLSTANDARDCASE", ",.PARTITIONING.", "IFCWALL")]
    [InlineData("IFC4", "IFCMEMBERSTANDARDCASE", ",.MULLION.", "IFCMEMBER")]
    [InlineData("IFC4", "IFCMEMBER", ",.MULLION.", null)]
    [InlineData("IFC4", "IFCSLAB", ",.ROOF.", null)]
    [InlineData("IFC4", "IFCWALL", ",.SOLIDWALL.", null)]
    [InlineData("IFC4", "IFCDOOR", ",2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$", null)]
    [InlineData("IFC4", "IFCDOOR", ",2100.,900.,.DOOR.,.USERDEFINED.,'Own'", null)]
    [InlineData("IFC2X3", "IFCREINFORCINGBAR", ",'B500',12.,113.,1000.,.MAIN.,.PLAIN.", null)]
    public void SaveAndOpen_ProductsWithoutDedicatedWriter_KeepTheirClass(string schema, string type, string tail, string? writtenAs)
    {
        string ifc = BuildIfc(schema, $"#20={type}('1YvctVUKr0kugbFTf53O9L',$,'Product',$,$,#6,#14,'P-01'{tail});");
        var model = IfcModel.Open(new StringReader(ifc));
        var original = Assert.Single(model.AllElements);
        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var written = Assert.Single(step.OfType(writtenAs ?? type));
        Assert.Equal(tail, string.Concat(written.Arguments.Skip(8).Select(a => "," + a)));
        Assert.Empty(step.OfType("IFCBUILDINGELEMENTPROXY"));
        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal((writtenAs ?? type, original.GlobalId, original.Tag), (reopened.IfcType, reopened.GlobalId, reopened.Tag));
        Assert.Equal(original.Mesh!.BoundingBox, reopened.Mesh!.BoundingBox);
    }

    // The saved file declares square metres and no unit of mass, force or pressure.
    [Theory]
    [InlineData("IFC4", "IFCREINFORCINGBAR", "'B500',12.,113.,1000.,.MAIN.,.PLAIN.", "'B500',12.,0.000113,1000.,.MAIN.,.PLAIN.")]
    [InlineData("IFC2X3", "IFCREINFORCINGBAR", "'B500',12.,113.,1000.,.MAIN.,.PLAIN.", "'B500',12.,0.000113,1000.,.MAIN.,.PLAIN.")]
    [InlineData("IFC4", "IFCTENDON", "$,.STRAND.,15.,140.,200.,1300.,0.2,6.,$", "$,.STRAND.,15.,0.00014,$,$,0.2,6.,$")]
    [InlineData("IFC2X3", "IFCTRANSPORTELEMENT", ".ELEVATOR.,630.,8.", ".ELEVATOR.,$,8.")]
    public void Save_MeasuresInAnotherUnit_AreConvertedOrLeftOut(string schema, string type, string attributes, string expected)
    {
        string ifc = BuildIfc(schema, $"""
            #20={type}('1YvctVUKr0kugbFTf53O9L',$,'Product',$,$,#6,#14,'P-01',{attributes});
            #30=IFCSIUNIT(*,.AREAUNIT.,.MILLI.,.SQUARE_METRE.);
            """).Replace("IFCUNITASSIGNMENT((#3))", "IFCUNITASSIGNMENT((#3,#30))", StringComparison.Ordinal);
        Assert.Equal(expected, SavedAttributes(IfcModel.Open(new StringReader(ifc)), type));
    }

    [Fact]
    public void Save_AreaInAnUnknownUnit_IsLeftOut()
    {
        string ifc = BuildIfc("IFC4", """
            #20=IFCREINFORCINGBAR('1YvctVUKr0kugbFTf53O9L',$,'Bar',$,$,#6,#14,'P-01',$,12.,113.,1000.,.MAIN.,.PLAIN.);
            #30=IFCCONTEXTDEPENDENTUNIT($,.AREAUNIT.,'patch');
            """).Replace("IFCUNITASSIGNMENT((#3))", "IFCUNITASSIGNMENT((#3,#30))", StringComparison.Ordinal);
        Assert.Equal("$,12.,$,1000.,.MAIN.,.PLAIN.", SavedAttributes(IfcModel.Open(new StringReader(ifc)), "IFCREINFORCINGBAR"));
    }

    [Theory]
    [InlineData("IFCWALL", @".USERDEFINED.\N\", "$")] // This wall has no ObjectType.
    [InlineData("IFCWALL", "*", "$")]
    [InlineData("IFCSTAIRFLIGHT", @"\N\7,8,175.,280.,$", "7,8,175.,280.,$")]
    public void Save_SeparatorsAndDerivedValues_AreNotCopied(string type, string attributes, string expected)
    {
        string ifc = BuildIfc("IFC4", $"#20={type}('1YvctVUKr0kugbFTf53O9L',$,'Product',$,$,#6,#14,'P-01',{attributes});");
        Assert.Equal(expected, SavedAttributes(IfcModel.Open(new StringReader(ifc)), type));
    }

    [Fact]
    public void Open_MetadataOnlyIfc2x3Walls_DoNotMaterializeEmptyOccurrenceTails()
    {
        const int count = 10_000;
        string input = BuildIfc("IFC2X3", string.Join('\n', Enumerable.Range(100, count)
            .Select(id => $"#{id}=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#6,$,$);")));
        Assert.Equal(count, IfcModel.Open(new StringReader(input)).AllElements.Count());
        using var reader = new StringReader(input);
        long start = GC.GetAllocatedBytesForCurrentThread();
        var model = IfcModel.Open(reader);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(count, model.AllElements.Count());
        Assert.True(allocated < 1_700L * count, $"Open allocated {allocated:N0} bytes for {count:N0} walls.");
    }

    [Theory]
    [InlineData("'Pocket custom'")]
    [InlineData(@"\N\'Pocket custom'")]
    [InlineData(@"'Pocket custom'\F\")]
    [InlineData(@"\N\'Pocket custom'\F\")]
    public void Save_DoorOperationLabel_IgnoresAdjacentPrintSeparators(string label)
    {
        string ifc = BuildIfc("IFC4",
            $"#20=IFCDOOR('1YvctVUKr0kugbFTf53O9L',$,'Door',$,$,#6,#14,$,2100.,900.,.DOOR.,.USERDEFINED.,{label});");
        var model = IfcModel.Open(new StringReader(ifc));
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            var door = Assert.Single(StepReader.Read(new StringReader(saved)).OfType("IFCDOOR"));
            Assert.Equal("Pocket custom", door.GetString(12));
            Assert.Null(door.GetString(4));
            model = IfcModel.Open(new StringReader(saved));
        }
    }

    [Fact]
    public void Save_MixedCaseOccurrenceName_KeepsItsTail()
    {
        string ifc = BuildIfc("IFC4", "#20=IfcSlab('1YvctVUKr0kugbFTf53O9L',$,'Slab',$,$,#6,#14,$,.ROOF.);");
        Assert.Equal(".ROOF.", SavedAttributes(IfcModel.Open(new StringReader(ifc)), "IFCSLAB"));
    }

    [Fact]
    public void Save_RetainedPredefinedType_YieldsToTheWrittenTypeOnlyOnTheAssignedElement()
    {
        string ifc = BuildIfc("IFC4", """
            #20=IFCSLAB('1YvctVUKr0kugbFTf53O9L',$,'Assigned slab',$,$,#6,#14,$,.ROOF.);
            #21=IFCSLAB('2YvctVUKr0kugbFTf53O9L',$,'Unassigned slab',$,$,#6,#14,$,.ROOF.);
            #22=IFCSLABTYPE('3YvctVUKr0kugbFTf53O9L',$,'Floor slab type',$,$,$,$,$,'Floor family',.FLOOR.);
            #23=IFCRELDECLARES('4YvctVUKr0kugbFTf53O9L',$,$,$,#1,(#22));
            """);
        var model = IfcModel.Open(new StringReader(ifc));
        var slabs = model.AllElements.ToDictionary(element => element.Name);
        slabs["Assigned slab"].TypeProduct = Assert.Single(model.TypeProducts);
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        var written = step.OfType("IFCSLAB").ToDictionary(slab => slab.GetString(2)!);
        Assert.Equal("$", written["Assigned slab"].Arguments[8]);
        Assert.Equal(".ROOF.", written["Unassigned slab"].Arguments[8]);
        var assignment = Assert.Single(step.OfType("IFCRELDEFINESBYTYPE"));
        Assert.Equal(written["Assigned slab"].Id, Assert.Single(assignment.GetRefList(4)));
        Assert.Equal(Assert.Single(step.OfType("IFCSLABTYPE")).Id, assignment.GetRef(5));
    }

    [Theory]
    [InlineData("MILLI", "MAIN", 12, 1000)]
    [InlineData("MILLI", "USERDEFINED", 12, 1000)]
    [InlineData("CENTI", "MAIN", 0.12, 10)]
    public void Save_Ifc2x3Bar_KeepsRequiredMeasuresInWrittenUnits(string prefix, string role, double diameter, double length)
    {
        const string label = "Bent starter";
        string ifc = BuildIfc("IFC2X3", $"""
            #20=IFCREINFORCINGBAR('1YvctVUKr0kugbFTf53O9L',$,'Bar',$,'{label}',#6,#14,'P-01','B500',12.,113.,1000.,.{role}.,.PLAIN.);
            #30=IFCSIUNIT(*,.AREAUNIT.,.MILLI.,.SQUARE_METRE.);
            """).Replace(".LENGTHUNIT.,.MILLI.", $".LENGTHUNIT.,.{prefix}.", StringComparison.Ordinal)
            .Replace("IFCUNITASSIGNMENT((#3))", "IFCUNITASSIGNMENT((#3,#30))", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc));
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            var bar = Assert.Single(step.OfType("IFCREINFORCINGBAR"));
            var project = Assert.Single(step.OfType("IFCPROJECT"));
            var units = step.Find(project.GetRef(8))!.GetRefList(0).Select(id => step.Find(id)!).ToArray();
            Assert.Equal(prefix == "MILLI" ? ".MILLI." : null, Assert.Single(units, u => u.GetRaw(1) == ".LENGTHUNIT.").GetRaw(2));
            Assert.Null(Assert.Single(units, u => u.GetRaw(1) == ".AREAUNIT.").GetRaw(2));
            Assert.Equal(diameter, bar.GetReal(9));
            Assert.Equal(0.000113, bar.GetReal(10));
            Assert.Equal(length, bar.GetReal(11));
            Assert.Equal($".{role}.", bar.GetRaw(12));
            if (role == "USERDEFINED") Assert.Equal(label, bar.GetString(4));
            model = IfcModel.Open(new StringReader(saved));
        }
    }

    [Theory]
    [InlineData("MILLI", "IFCREINFORCINGMESH", "'B500',400.,300.,10.,12.,80.,110.,150.,200.", null,
        "'B500',400.,300.,10.,12.,8.E-05,0.00011,150.,200.")]
    [InlineData("CENTI", "IFCREINFORCINGMESH", "'B500',400.,300.,10.,12.,80.,110.,150.,200.", null,
        "'B500',4.,3.,0.1,0.12,8.E-05,0.00011,1.5,2.")]
    [InlineData("CENTI", "IFCTENDON", "$,.STRAND.,15.,140.,$,$,0.2,6.,$", null,
        "$,.STRAND.,0.15,0.00014,$,$,0.2,0.06,$")]
    [InlineData("CENTI", "IFCTENDON", "$,.USERDEFINED.,15.,140.,$,$,0.2,6.,$", "Custom cable",
        "$,.USERDEFINED.,0.15,0.00014,$,$,0.2,0.06,$")]
    public void Save_Ifc2x3MeshAndTendon_KeepCompleteImportedTails(string prefix, string type, string attributes,
        string? label, string expected)
    {
        string ifc = BuildIfc("IFC2X3", $"""
            #20={type}('1YvctVUKr0kugbFTf53O9L',$,'Reinforcement',$,{StepWriter.Str(label)},#6,#14,'P-01',{attributes});
            #30=IFCSIUNIT(*,.AREAUNIT.,.MILLI.,.SQUARE_METRE.);
            """).Replace(".LENGTHUNIT.,.MILLI.", $".LENGTHUNIT.,.{prefix}.", StringComparison.Ordinal)
            .Replace("IFCUNITASSIGNMENT((#3))", "IFCUNITASSIGNMENT((#3,#30))", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc));
        var original = Assert.Single(model.AllElements);
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            var reinforcement = Assert.Single(step.OfType(type));
            Assert.Equal(label, reinforcement.GetString(4));
            Assert.Equal(expected, string.Join(",", reinforcement.Arguments.Skip(8)));
            var project = Assert.Single(step.OfType("IFCPROJECT"));
            var units = step.Find(project.GetRef(8))!.GetRefList(0).Select(id => step.Find(id)!).ToArray();
            Assert.Equal(prefix == "MILLI" ? ".MILLI." : null, Assert.Single(units, u => u.GetRaw(1) == ".LENGTHUNIT.").GetRaw(2));
            Assert.Null(Assert.Single(units, u => u.GetRaw(1) == ".AREAUNIT.").GetRaw(2));
            model = IfcModel.Open(new StringReader(saved));
            var reopened = Assert.Single(model.AllElements);
            Assert.Equal((type, original.GlobalId, original.Tag), (reopened.IfcType, reopened.GlobalId, reopened.Tag));
            Assert.Equal(original.Mesh!.BoundingBox, reopened.Mesh!.BoundingBox);
        }
    }

    [Theory]
    [InlineData("IFCREINFORCINGMESH", "'B500',$,$,10.,12.,80.,110.,$,200.")]
    [InlineData("IFCTENDON", "$,.BEAM.,15.,140.,$,$,$,$,$")]
    [InlineData("IFCTENDON", "$,.STRAND.,0.,140.,$,$,$,$,$")]
    public void Save_Ifc2x3MeshAndTendon_WithoutValidRequiredValuesWarnAndUseProxy(string type, string attributes)
    {
        string ifc = BuildIfc("IFC2X3",
            $"#20={type}('1YvctVUKr0kugbFTf53O9L',$,'Reinforcement',$,$,#6,#14,$,{attributes});");
        var model = IfcModel.Open(new StringReader(ifc));
        var original = Assert.Single(model.AllElements);
        var saved = model.ToStepString();
        Assert.Contains(model.SaveWarnings, warning => warning.Contains(type, StringComparison.Ordinal));
        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal("IFCBUILDINGELEMENTPROXY", reopened.IfcType);
        Assert.Equal(original.GlobalId, reopened.GlobalId);
        Assert.Equal(original.Mesh!.BoundingBox, reopened.Mesh!.BoundingBox);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_Ifc2x3BarWithoutWritableMeasures_WritesAProxyWithItsBody(bool unknownAreaUnit)
    {
        const string guid = "1YvctVUKr0kugbFTf53O9L";
        var model = unknownAreaUnit
            ? IfcModel.Open(new StringReader(BuildIfc("IFC2X3", $"""
                #20=IFCREINFORCINGBAR('{guid}',$,'Bar',$,$,#6,#14,$,$,12.,113.,1000.,.MAIN.,$);
                #30=IFCDIMENSIONALEXPONENTS(2,0,0,0,0,0,0);
                #31=IFCCONTEXTDEPENDENTUNIT(#30,.AREAUNIT.,'patch');
                """).Replace("IFCUNITASSIGNMENT((#3))", "IFCUNITASSIGNMENT((#3,#31))", StringComparison.Ordinal)))
            : IfcModel.Create("Bars", IfcSchema.Ifc2x3);
        var bar = unknownAreaUnit ? Assert.Single(model.AllElements)
            : model.AddExtrudedRectangle("Bar", 12, 12, 1000, ifcType: "IFCREINFORCINGBAR");
        bar.GlobalId = guid;
        string saved = model.ToStepString();
        Assert.Empty(StepReader.Read(new StringReader(saved)).OfType("IFCREINFORCINGBAR"));
        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal("IFCBUILDINGELEMENTPROXY", reopened.IfcType);
        Assert.Equal(bar.GlobalId, reopened.GlobalId);
        Assert.Equal(bar.GetEffectiveMesh()!.BoundingBox, reopened.Mesh!.BoundingBox);
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("IFCREINFORCINGBAR", StringComparison.Ordinal));
    }

    [Fact]
    public void Save_AStringOfAnotherImplementationLevel_ReadsTheSame()
    {
        // The byte AF of code page H is a macron in level 3 and an overline in level 2, which IfcIO writes.
        string ifc = BuildIfc("IFC4", """
            #20=IFCTENDONANCHOR('1YvctVUKr0kugbFTf53O9L',$,'Anchor',$,$,#6,#14,'P-01',$);
            #21=IFCTENDON('2YvctVUKr0kugbFTf53O9L',$,'Tendon',$,$,#6,#14,'P-02','\PH\\S\/',.WIRE.,$,$,$,$,$,$,$);
            """).Replace("HEADER;", "HEADER;\nFILE_DESCRIPTION((''),'3;1');", StringComparison.Ordinal);
        var saved = StepReader.Read(new StringReader(IfcModel.Open(new StringReader(ifc)).ToStepString()));
        Assert.Equal("\u00AF", Assert.Single(saved.OfType("IFCTENDON")).GetString(8));
    }

    [Fact]
    public void Save_ARetypedElement_DoesNotKeepThePredefinedTypeOfItsOldClass()
    {
        var model = IfcModel.Open(new StringReader(BuildIfc("IFC4",
            "#20=IFCAIRTERMINALBOX('1YvctVUKr0kugbFTf53O9L',$,'Box',$,$,#6,#14,'P-01',.CONSTANTFLOW.);")));
        Assert.Single(model.AllElements).IfcType = "IFCAIRTERMINAL";
        Assert.Equal("$", SavedAttributes(model, "IFCAIRTERMINAL"));
    }

    // A projection needs the relation to the element it extends, which IfcIO does not write.
    [Theory]
    [InlineData("IFC2X3", "")]
    [InlineData("IFC4", ",$")]
    public void Save_AProjectionElement_IsWrittenAsAProxy(string schema, string tail)
    {
        string ifc = BuildIfc(schema, $"""
            #20=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#6,#14,$ {tail});
            #21=IFCPROJECTIONELEMENT('2YvctVUKr0kugbFTf53O9L',$,'Projection',$,$,#6,#14,$ {tail});
            #22=IFCRELPROJECTSELEMENT('3YvctVUKr0kugbFTf53O9L',$,$,$,#20,#21);
            """);
        var saved = StepReader.Read(new StringReader(IfcModel.Open(new StringReader(ifc)).ToStepString()));
        Assert.Single(saved.OfType("IFCWALL"));
        Assert.Equal("2YvctVUKr0kugbFTf53O9L", Assert.Single(saved.OfType("IFCBUILDINGELEMENTPROXY")).GetString(0));
        Assert.Empty(saved.OfType("IFCPROJECTIONELEMENT"));
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IfcOpeningElement")]
    [InlineData(IfcSchema.Ifc4, "IFCOPENINGELEMENT")]
    [InlineData(IfcSchema.Ifc4, "IfcOpeningStandardCase")]
    [InlineData(IfcSchema.Ifc4, "IfcVoidingFeature")]
    public void Save_AStandaloneSubtractionFeature_KeepsAContainedProxy(IfcSchema schema, string sourceClass)
    {
        var model = IfcModel.Create("Features", schema);
        var original = model.AddExtrudedRectangle("Standalone", 500, 400, 300, ifcType: sourceClass);
        var bounds = original.GetEffectiveMesh()!.BoundingBox;
        string? globalId = null;
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            using var reader = new StringReader(saved);
            var step = StepReader.Read(reader);
            Assert.Empty(step.OfType("IFCOPENINGELEMENT"));
            Assert.Empty(step.OfType("IFCVOIDINGFEATURE"));
            Assert.Empty(step.OfType("IFCRELVOIDSELEMENT"));
            var proxy = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"));
            Assert.Contains(proxy.Id, Assert.Single(step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE")).GetRefList(4));
            using var reopenReader = new StringReader(saved);
            model = IfcModel.Open(reopenReader);
            var reopened = Assert.Single(model.AllElements);
            globalId ??= proxy.GetString(0);
            Assert.Equal(globalId, reopened.GlobalId);
            Assert.Equal(bounds, reopened.Mesh!.BoundingBox);
        }
    }

    [Theory]
    [InlineData("IFCOPENINGELEMENT")]
    [InlineData("IFCOPENINGSTANDARDCASE")]
    public void Save_ARecess_StaysARecess(string sourceClass)
    {
        var model = IfcModel.Open(new StringReader(BuildIfc("IFC4", $"""
            #20=IFCSLAB('1YvctVUKr0kugbFTf53O9L',$,'Slab',$,$,#6,#14,$,.FLOOR.);
            #21={sourceClass}('2YvctVUKr0kugbFTf53O9L',$,'Recess',$,$,#6,#35,$,.RECESS.);
            #22=IFCRELVOIDSELEMENT('3YvctVUKr0kugbFTf53O9L',$,$,$,#20,#21);
            #32=IFCRECTANGLEPROFILEDEF(.AREA.,$,#9,8.,4.);
            #33=IFCEXTRUDEDAREASOLID(#32,#5,#11,40.);
            #34=IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#33));
            #35=IFCPRODUCTDEFINITIONSHAPE($,$,(#34));
            """)));
        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var link = Assert.Single(step.OfType("IFCRELVOIDSELEMENT"));
        Assert.Equal(Assert.Single(step.OfType("IFCSLAB")).Id, link.GetRef(4));
        var opening = Assert.Single(step.OfType("IFCOPENINGELEMENT"));
        Assert.Equal(opening.Id, link.GetRef(5));
        Assert.Equal(".RECESS.", opening.GetRaw(8));
        var reopened = Assert.Single(Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements).Openings);
        Assert.Equal("2YvctVUKr0kugbFTf53O9L", reopened.GlobalId);
        Assert.Equal(new IfcBoundingBox(new(-4, -2, 0), new(4, 2, 40)), reopened.Mesh!.BoundingBox);
    }

    [Theory]
    [InlineData("IFCWALL", ".SOLIDWALL.", "IFCSURFACEFEATURE", ".MARK.", false)]
    [InlineData("IFCELEMENTASSEMBLY", ".SITE.,.TRUSS.", "IFCMEMBER", ".BRACE.", true)]
    public void Save_UnsupportedElementAggregation_WritesProxyForClassThatRequiresIt(
        string parent, string parentTail, string child, string childTail, bool proxyParent)
    {
        const string parentGuid = "1YvctVUKr0kugbFTf53O9L";
        const string childGuid = "2YvctVUKr0kugbFTf53O9L";
        string input = BuildIfc("IFC4", $"""
            #20={parent}('{parentGuid}',$,'Parent',$,$,#6,#14,$,{parentTail});
            #21={child}('{childGuid}',$,'Child',$,$,#6,#32,$,{childTail});
            #22=IFCRELAGGREGATES('3YvctVUKr0kugbFTf53O9L',$,$,$,#20,(#21));
            #23=IFCBUILDINGSTOREY('0YvctVUKr0kugbFTf53O1L',$,'Storey',$,$,#6,$,$,.ELEMENT.,0.);
            #24=IFCRELCONTAINEDINSPATIALSTRUCTURE('0YvctVUKr0kugbFTf53O2L',$,$,$,(#20),#23);
            #30=IFCEXTRUDEDAREASOLID(#10,#5,#11,60.);
            #31=IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#30));
            #32=IFCPRODUCTDEFINITIONSHAPE($,$,(#31));
            """);
        var model = IfcModel.Open(new StringReader(input));
        Assert.Equal(2, model.AllElements.Count());
        string saved = model.ToStepString();
        Assert.Contains(model.SaveWarnings, warning => warning.Contains(proxyParent ? parent : child, StringComparison.Ordinal));
        var step = StepReader.Read(new StringReader(saved));
        var proxy = Assert.Single(step.OfType("IFCBUILDINGELEMENTPROXY"));
        var ordinary = Assert.Single(step.OfType(proxyParent ? child : parent));
        Assert.Empty(step.OfType(proxyParent ? parent : child));
        Assert.Equal(proxyParent ? parentGuid : childGuid, proxy.GetString(0));
        Assert.Equal(proxyParent ? childGuid : parentGuid, ordinary.GetString(0));
        var contains = Assert.Single(step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
        Assert.Equal(Assert.Single(step.OfType("IFCBUILDINGSTOREY")).Id, contains.GetRef(5));
        Assert.Equal(new[] { proxy.Id, ordinary.Id }.Order(), contains.GetRefList(4).Order());
        Assert.DoesNotContain(step.OfType("IFCRELAGGREGATES"), rel => rel.GetRef(4) == proxy.Id || rel.GetRef(4) == ordinary.Id);
        var reopened = IfcModel.Open(new StringReader(saved));
        Assert.Equal(model.AllElements.Select(e => (e.GlobalId, e.Mesh!.BoundingBox)).OrderBy(e => e.GlobalId),
            reopened.AllElements.Select(e => (e.GlobalId, e.Mesh!.BoundingBox)).OrderBy(e => e.GlobalId));
    }

    [Fact]
    public void Save_Ifc2x3ProxyCompositionDescribesTheWrittenElements()
    {
        string ifc = BuildIfc("IFC2X3", """
            #20=IFCBUILDINGELEMENTPROXY('1YvctVUKr0kugbFTf53O9L',$,'Parent',$,$,#6,$,$,.COMPLEX.);
            #21=IFCBUILDINGELEMENTPROXY('2YvctVUKr0kugbFTf53O9L',$,'Child',$,$,#30,#14,$,.partial.);
            #22=IFCBUILDINGELEMENTPROXY('3YvctVUKr0kugbFTf53O9L',$,'Standalone',$,$,#31,$,$,.ELEMENT.);
            #23=IFCRELAGGREGATES('0XvctVUKr0kugbFTf53O9L',$,$,$,#20,(#21));
            #24=IFCBUILDINGSTOREY('1XvctVUKr0kugbFTf53O9L',$,'Storey',$,$,#32,$,$,.ELEMENT.,0.);
            #25=IFCRELCONTAINEDINSPATIALSTRUCTURE('2XvctVUKr0kugbFTf53O9L',$,$,$,(#20,#22),#24);
            #30=IFCLOCALPLACEMENT(#6,#5);
            #31=IFCLOCALPLACEMENT(#32,#5);
            #32=IFCLOCALPLACEMENT($,#5);
            """);
        using var input = new StringReader(ifc);
        var model = IfcModel.Open(input);
        var original = model.AllElements.OrderBy(e => e.Name)
            .Select(e => (e.GlobalId, e.Mesh?.BoundingBox)).ToArray();
        Assert.Equal(3, original.Length);
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            using var savedInput = new StringReader(saved);
            var step = StepReader.Read(savedInput);
            var proxies = step.OfType("IFCBUILDINGELEMENTPROXY").ToDictionary(e => e.GetString(2)!);
            Assert.Equal(3, proxies.Count);
            Assert.All(proxies.Values, proxy => Assert.Equal(".ELEMENT.", proxy.GetRaw(8)));
            var ids = proxies.Values.Select(proxy => proxy.Id).ToHashSet();
            Assert.DoesNotContain(step.OfType("IFCRELAGGREGATES"), rel =>
                rel.GetRef(4) is int parent && ids.Contains(parent) || rel.GetRefList(5).Any(ids.Contains));
            var containment = Assert.Single(step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"));
            Assert.Equal(Assert.Single(step.OfType("IFCBUILDINGSTOREY")).Id, containment.GetRef(5));
            Assert.Equal(ids.Order(), containment.GetRefList(4).Order());
            var warnings = model.SaveWarnings.Where(w => w.Contains("CompositionType", StringComparison.Ordinal)).ToArray();
            if (save == 0)
            {
                Assert.Equal(2, warnings.Length);
                Assert.Contains(warnings, w => w.Contains("'Parent'", StringComparison.Ordinal) && w.Contains(".COMPLEX.", StringComparison.Ordinal));
                Assert.Contains(warnings, w => w.Contains("'Child'", StringComparison.Ordinal) && w.Contains(".PARTIAL.", StringComparison.OrdinalIgnoreCase));
            }
            else Assert.Empty(warnings);
            using var reopened = new StringReader(saved);
            model = IfcModel.Open(reopened);
            Assert.Equal(original, model.AllElements.OrderBy(e => e.Name).Select(e => (e.GlobalId, e.Mesh?.BoundingBox)));
        }
    }

    // A ramp without a body is read because it has an opening.
    [Fact]
    public void Save_AHostWithoutABody_KeepsItsClass()
    {
        var model = IfcModel.Open(new StringReader(BuildIfc("IFC4", """
            #20=IFCRAMP('1YvctVUKr0kugbFTf53O9L',$,'Ramp',$,$,#6,$,$,.STRAIGHT_RUN_RAMP.);
            #21=IFCOPENINGELEMENT('2YvctVUKr0kugbFTf53O9L',$,'Opening',$,$,#6,#14,$,$);
            #22=IFCRELVOIDSELEMENT('3YvctVUKr0kugbFTf53O9L',$,$,$,#20,#21);
            """)));
        Assert.Equal(".STRAIGHT_RUN_RAMP.", SavedAttributes(model, "IFCRAMP"));
        Assert.Equal("IFCRAMP", Assert.Single(IfcModel.Open(new StringReader(model.ToStepString())).AllElements).IfcType);
    }

    [Theory]
    [InlineData("MILLI", false, ",2100.,900.")]
    [InlineData("CENTI", false, ",21.,9.")]
    [InlineData("MILLI", true, ",$,$")]
    [InlineData("CENTI", true, ",$,$")]
    public void Save_UnitConversionOrScalingKeepsSlabAndDoorClassifications(string prefix, bool scale, string doorDimensions)
    {
        string ifc = BuildIfc("IFC4", """
            #20=IFCDOOR('1YvctVUKr0kugbFTf53O9L',$,'Door',$,$,#6,#14,'P-01',2100.,900.,.DOOR.,.USERDEFINED.,'Pocket, custom');
            #21=IFCSLAB('2YvctVUKr0kugbFTf53O9L',$,'Slab',$,$,#6,#32,$,.ROOF.);
            #30=IFCEXTRUDEDAREASOLID(#10,#5,#11,80.);
            #31=IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#30));
            #32=IFCPRODUCTDEFINITIONSHAPE($,$,(#31));
            """).Replace(".LENGTHUNIT.,.MILLI.", $".LENGTHUNIT.,.{prefix}.", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc));
        if (scale)
        {
            foreach (var element in model.AllElements) element.Solid = null;
            IfcIO.Patch.IfcPatch.ScaleModel(model, 0.001);
        }
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            Assert.Equal(".ROOF.", Assert.Single(step.OfType("IFCSLAB")).GetRaw(8));
            var door = Assert.Single(step.OfType("IFCDOOR"));
            Assert.Equal(doorDimensions + ",.DOOR.,.USERDEFINED.,'Pocket, custom'",
                string.Concat(door.Arguments.Skip(8).Select(a => "," + a)));
            var project = Assert.Single(step.OfType("IFCPROJECT"));
            var units = step.Find(project.GetRef(8))!.GetRefList(0).Select(id => step.Find(id)!);
            Assert.Equal(prefix == "MILLI" ? ".MILLI." : null, Assert.Single(units, u => u.GetRaw(1) == ".LENGTHUNIT.").GetRaw(2));
            model = IfcModel.Open(new StringReader(saved));
            var slab = Assert.Single(model.AllElements, e => e.IfcType == "IFCSLAB");
            double expectedDepth = (prefix == "MILLI" ? 80.0 : 0.8) * (scale ? 0.001 : 1.0);
            Assert.Equal(expectedDepth, slab.Mesh!.BoundingBox.Max.Z, 12);
        }
    }

    [Fact]
    public void Save_AFillingScaledWithItsHost_LosesItsDimensions()
    {
        var model = IfcModel.Open(new StringReader(BuildIfc("IFC4", """
            #20=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#6,#14,$,.STANDARD.);
            #21=IFCOPENINGELEMENT('2YvctVUKr0kugbFTf53O9L',$,'Opening',$,$,#6,#14,$,.OPENING.);
            #22=IFCDOOR('3YvctVUKr0kugbFTf53O9L',$,'Door',$,$,#6,#14,$,2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$);
            #23=IFCRELVOIDSELEMENT('0XvctVUKr0kugbFTf53O9L',$,$,$,#20,#21);
            #24=IFCRELFILLSELEMENT('1XvctVUKr0kugbFTf53O9L',$,$,$,#21,#22);
            """)));
        IfcIO.Patch.IfcPatch.ScaleModel(model, 2);
        Assert.Equal("$,$,.DOOR.,.SINGLE_SWING_LEFT.,$", SavedAttributes(model, "IFCDOOR"));
    }

    [Fact]
    public void Save_MirroredElements_ReportValuesReadAlongTheirAxes()
    {
        var model = IfcModel.Open(new StringReader(BuildIfc("IFC4", """
            #20=IFCDOOR('1YvctVUKr0kugbFTf53O9L',$,'Door',$,$,#6,#14,$,2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$);
            #21=IFCWALL('2YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#6,#14,$,.STANDARD.);
            #24=IFCMATERIAL('Concrete',$,$);
            #25=IFCMATERIALLAYER(#24,10.,.F.,$,$,$,$);
            #26=IFCMATERIALLAYERSET((#25),'Wall layers',$);
            #27=IFCMATERIALLAYERSETUSAGE(#26,.AXIS2.,.POSITIVE.,-50.,$);
            #28=IFCRELASSOCIATESMATERIAL('3YvctVUKr0kugbFTf53O9L',$,$,$,(#21),#27);
            """)));
        model.ToStepString();
        Assert.Empty(model.SaveWarnings);

        IfcIO.Patch.IfcPatch.ScaleModel(model, -1);
        Assert.Equal("$,$,.DOOR.,$,$", SavedAttributes(model, "IFCDOOR"));
        Assert.Equal(2, model.SaveWarnings.Count);
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("SINGLE_SWING_LEFT", StringComparison.Ordinal));
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("'Wall' keeps its values", StringComparison.Ordinal));
    }

    [Fact]
    public void Save_MirroredDoorAfterASecondMirror_KeepsItsOperation()
    {
        string ifc = BuildIfc("IFC4",
            "#20=IFCDOOR('1YvctVUKr0kugbFTf53O9L',$,'Door',$,$,#6,#14,$,2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$);");
        var model = IfcModel.Open(new StringReader(ifc));
        var door = Assert.Single(model.AllElements);
        var bounds = door.Mesh!.BoundingBox;
        Assert.Equal("2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$", SavedAttributes(model, "IFCDOOR"));
        Assert.Empty(model.SaveWarnings);

        IfcIO.Patch.IfcPatch.ScaleModel(model, -1);
        Assert.Equal("$,$,.DOOR.,$,$", SavedAttributes(model, "IFCDOOR"));
        Assert.Contains(model.SaveWarnings, warning => warning.Contains("SINGLE_SWING_LEFT", StringComparison.Ordinal));

        IfcIO.Patch.IfcPatch.ScaleModel(model, -1);
        Assert.Equal("$,$,.DOOR.,.SINGLE_SWING_LEFT.,$", SavedAttributes(model, "IFCDOOR"));
        Assert.Empty(model.SaveWarnings);
        Assert.Equal(bounds, door.Mesh!.BoundingBox);

        var reopenedModel = IfcModel.Open(new StringReader(model.ToStepString()));
        var reopened = Assert.Single(reopenedModel.AllElements);
        Assert.Equal("$,$,.DOOR.,.SINGLE_SWING_LEFT.,$", SavedAttributes(reopenedModel, "IFCDOOR"));
        Assert.Equal(bounds, reopened.Mesh!.BoundingBox);
    }

    // The attributes after Tag of the only entity of the type in the saved file
    private static string SavedAttributes(IfcModel model, string type) =>
        string.Join(",", Assert.Single(StepReader.Read(new StringReader(model.ToStepString())).OfType(type)).Arguments.Skip(8));

    [Theory]
    [InlineData(false, "SweptSolid", -10, -5, 10, 5)]
    [InlineData(true, "Tessellation", -5, -10, 5, 10)]
    public void Save_Ifc4WallWithLayerUsage_KeepsThePlacementAndTheWorldBody(
        bool rotated, string bodyType, double minX, double minY, double maxX, double maxY)
    {
        string ifc = BuildIfc("IFC4", $"""
            #20=IFCWALLSTANDARDCASE('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,{(rotated ? "#40" : "#6")},#14,$,.STANDARD.);
            #21=IFCCARTESIANPOINT((20.,0.));
            #22=IFCPOLYLINE((#8,#21));
            #23=IFCSHAPEREPRESENTATION(#7,'Axis','Curve2D',(#22));
            #24=IFCMATERIAL('Concrete',$,$);
            #25=IFCMATERIALLAYER(#24,10.,.F.,$,$,$,$);
            #26=IFCMATERIALLAYERSET((#25),'Wall layers',$);
            #27=IFCMATERIALLAYERSETUSAGE(#26,.AXIS2.,.POSITIVE.,-50.,$);
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#27);
            #40=IFCLOCALPLACEMENT($,#41);
            #41=IFCAXIS2PLACEMENT3D(#42,#43,#44);
            #42=IFCCARTESIANPOINT((0.,0.,0.));
            #43=IFCDIRECTION((0.,0.,1.));
            #44=IFCDIRECTION((0.,1.,0.));
            """).Replace("$,$,(#13)", "$,$,(#23,#13)", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc));
        var original = Assert.Single(model.AllElements);
        Assert.NotNull(original.MaterialLayerSet);
        var originalUsage = original.MaterialLayerSet;
        Assert.Equal((-50.0, ".AXIS2.", ".POSITIVE."),
            (originalUsage.OffsetFromReferenceLine, originalUsage.LayerSetDirection, originalUsage.DirectionSense));
        var expectedBounds = new IfcBoundingBox(new(minX, minY, 0), new(maxX, maxY, 100));
        Assert.Equal(expectedBounds, original.Mesh!.BoundingBox);
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            // The turned wall's offset runs along another world axis once its placement is flattened.
            if (rotated && save == 0) Assert.Contains("swept reference plane", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
            else Assert.Empty(model.SaveWarnings);
            var step = StepReader.Read(new StringReader(saved));
            Assert.Empty(step.OfType("IFCWALLSTANDARDCASE"));
            var written = Assert.Single(step.OfType("IFCWALL"));
            var body = Assert.Single(step.Find(written.GetRef(6))!.GetRefList(2).Select(id => step.Find(id)!));
            Assert.Equal("Body", body.GetString(1));
            Assert.Equal(bodyType, body.GetString(2));
            var association = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), rel => rel.GetRefList(4).Contains(written.Id));
            var assignment = step.Find(association.GetRef(5))!;
            Assert.Equal("IFCMATERIALLAYERSETUSAGE", assignment.Type);
            var layers = step.Find(assignment.GetRef(0))!;
            var layer = step.Find(Assert.Single(layers.GetRefList(0)))!;
            Assert.Equal("Concrete", step.Find(layer.GetRef(0))!.GetString(0));
            Assert.Equal(10, layer.GetReal(1));
            model = IfcModel.Open(new StringReader(saved));
            var reopened = Assert.Single(model.AllElements);
            Assert.Equal(original.GlobalId, reopened.GlobalId);
            Assert.Equal(original.Mesh!.BoundingBox, reopened.Mesh!.BoundingBox);
            Assert.Equal(expectedBounds, reopened.Mesh!.BoundingBox);
            var usage = reopened.MaterialLayerSet!;
            Assert.Equal((-50.0, ".AXIS2.", ".POSITIVE."), (usage.OffsetFromReferenceLine, usage.LayerSetDirection, usage.DirectionSense));
        }
    }

    [Theory]
    [InlineData("0.", "0.", "20000.", 0)]
    [InlineData("500.", "0.", "20000.", 1)]
    // How far along the wall the axis lies says nothing about how far it is off the written plane.
    [InlineData("0.", "600000000.", "600020000.", 0)]
    [InlineData("500.", "600000000.", "600020000.", 1)]
    public void Save_LayerUsageOfWallWithAxisRepresentation_KeepsReferenceLine(string axisY, string startX, string endX, int lost)
    {
        string ifc = BuildIfc("IFC4", $$"""
            #20=IFCWALLSTANDARDCASE('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#6,#14,$,.STANDARD.);
            #21=IFCCARTESIANPOINT(({{startX}},{{axisY}}));
            #22=IFCCARTESIANPOINT(({{endX}},{{axisY}}));
            #23=IFCPOLYLINE((#21,#22));
            #29=IFCSHAPEREPRESENTATION(#7,'Axis','Curve2D',(#23));
            #24=IFCMATERIAL('Concrete',$,$);
            #25=IFCMATERIALLAYER(#24,10.,.F.,$,$,$,$);
            #26=IFCMATERIALLAYERSET((#25),'Wall layers',$);
            #27=IFCMATERIALLAYERSETUSAGE(#26,.AXIS2.,.POSITIVE.,-60.,$);
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#27);
            """).Replace("$,$,(#13)", "$,$,(#29,#13)", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc));
        var original = Assert.Single(model.AllElements);
        Assert.NotNull(original.MaterialLayerSet);
        string saved = model.ToStepString();
        if (lost == 0) Assert.Empty(model.SaveWarnings);
        else Assert.Contains("'Wall' keeps its values", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal(-60, reopened.MaterialLayerSet!.OffsetFromReferenceLine);
        Assert.Equal(original.Mesh!.BoundingBox, reopened.Mesh!.BoundingBox);
    }

    // A rotation below the angular tolerance still moves a distant reference point off the written plane.
    [Theory]
    [InlineData("1.,0.,0.", 0)]
    [InlineData("1.,5.E-10,0.", 1)]
    public void Save_LayerUsageOfWallWithATinyAxisRotation_KeepsReferenceLine(string refDirection, int lost)
    {
        string ifc = BuildIfc("IFC4", $$"""
            #20=IFCWALLSTANDARDCASE('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#40,#14,$,.STANDARD.);
            #21=IFCCARTESIANPOINT((6400000.,0.));
            #22=IFCCARTESIANPOINT((6400020.,0.));
            #23=IFCPOLYLINE((#21,#22));
            #29=IFCSHAPEREPRESENTATION(#7,'Axis','Curve2D',(#23));
            #24=IFCMATERIAL('Concrete',$,$);
            #25=IFCMATERIALLAYER(#24,10.,.F.,$,$,$,$);
            #26=IFCMATERIALLAYERSET((#25),'Wall layers',$);
            #27=IFCMATERIALLAYERSETUSAGE(#26,.AXIS2.,.POSITIVE.,-0.06,$);
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#27);
            #40=IFCLOCALPLACEMENT(#6,#41);
            #41=IFCAXIS2PLACEMENT3D(#42,#43,#44);
            #42=IFCCARTESIANPOINT((0.,0.,0.));
            #43=IFCDIRECTION((0.,0.,1.));
            #44=IFCDIRECTION(({{refDirection}}));
            """).Replace("$,$,(#13)", "$,$,(#29,#13)", StringComparison.Ordinal)
            .Replace("IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.)", "IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.)", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc));
        var original = Assert.Single(model.AllElements);
        string saved = model.ToStepString();
        if (lost == 0) Assert.Empty(model.SaveWarnings);
        else Assert.Contains("'Wall' keeps its values", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal(-0.06, reopened.MaterialLayerSet!.OffsetFromReferenceLine);
        Assert.Equal(original.Mesh!.BoundingBox, reopened.Mesh!.BoundingBox);
    }

    // The Axis is read only to choose a warning: one too large to inspect stays unknown and does not fail the import.
    [Theory]
    [InlineData(true, 65_536, 1, 0, 0)]
    [InlineData(true, 65_537, 1, 0, 1)]
    [InlineData(false, 65_536, 1, 0, 0)]
    [InlineData(false, 65_537, 1, 0, 1)]
    // The curves of an Axis count together.
    [InlineData(false, 40_000, 2, 0, 1)]
    // A list longer than the vertex budget is not decoded, and a short one after a large body is not charged to it.
    [InlineData(true, 1_020_000, 1, 0, 1)]
    [InlineData(true, 20_000, 1, 1_000_000, 0)]
    public void Save_LayerUsageOfWallWithALargeAxis_KeepsTheBodyAndReportsUnreadPlanes(
        bool indexed, int axisPoints, int curves, int bodyPoints, int lost)
    {
        string curve = indexed
            ? $"#21=IFCCARTESIANPOINTLIST2D(({Repeat("(0.,0.)", axisPoints)}));#23=IFCINDEXEDPOLYCURVE(#21,(IFCLINEINDEX((1,2))),.F.);"
            : $"#23=IFCPOLYLINE(({Repeat("#8", axisPoints)}));";
        string ifc = BuildIfc("IFC4", $$"""
            #20=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#6,#14,$,.STANDARD.);
            {{curve}}
            #29=IFCSHAPEREPRESENTATION(#7,'Axis','Curve2D',({{Repeat("#23", curves)}}));
            #24=IFCMATERIAL('Concrete',$,$);
            #25=IFCMATERIALLAYER(#24,10.,.F.,$,$,$,$);
            #26=IFCMATERIALLAYERSET((#25),'Wall layers',$);
            #27=IFCMATERIALLAYERSETUSAGE(#26,.AXIS2.,.POSITIVE.,-60.,$);
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#27);
            """).Replace("$,$,(#13)", "$,$,(#29,#13)", StringComparison.Ordinal);
        if (bodyPoints > 0)
        {
            ifc = ifc.Replace("#12=IFCEXTRUDEDAREASOLID(#10,#5,#11,100.);",
                $"#30=IFCCARTESIANPOINTLIST3D(((0.,0.,0.),(10.,0.,0.),(0.,10.,0.),{Repeat("(0.,0.,0.)", bodyPoints - 3)}));" +
                "#12=IFCTRIANGULATEDFACESET(#30,$,$,((1,2,3)),$);", StringComparison.Ordinal)
                .Replace("'SweptSolid'", "'Tessellation'", StringComparison.Ordinal);
        }

        using var reader = new StringReader(ifc);
        var model = IfcModel.Open(reader);
        Assert.NotNull(Assert.Single(model.AllElements).Mesh);
        model.ToStepString();
        if (lost == 0) Assert.Empty(model.SaveWarnings);
        else Assert.Contains("'Wall' keeps its values", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);

        static string Repeat(string value, int count) => string.Join(',', Enumerable.Repeat(value, count));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Open_WallsSharingOneLongAxis_DecodesItOnce(bool distinctShapes)
    {
        const int wallCount = 160, axisPointCount = 12_000;
        string points = string.Join('\n', Enumerable.Range(0, axisPointCount)
            .Select(i => $"#{10000 + i}=IFCCARTESIANPOINT(({6400000 + i}.,0.));"));
        string pointIds = string.Join(',', Enumerable.Range(0, axisPointCount).Select(i => $"#{10000 + i}"));
        string instances = string.Join('\n', Enumerable.Range(0, wallCount).Select(i =>
        {
            string shape = distinctShapes ? $$"""
                #{{4000 + i}}=IFCPRODUCTDEFINITIONSHAPE($,$,(#{{5000 + i}},#{{6000 + i}}));
                #{{5000 + i}}=IFCSHAPEREPRESENTATION(#7,'Axis','Curve2D',(#23));
                #{{6000 + i}}=IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#12));
                """ : "";
            return $$"""
                #{{100 + i}}=IFCWALL('{{IfcGuid.NewGuid()}}',$,'Wall {{i}}',$,$,#{{1000 + i}},#{{(distinctShapes ? 4000 + i : 14)}},$,$);
                #{{1000 + i}}=IFCLOCALPLACEMENT($,#{{(i == wallCount - 1 ? 41 : 5)}});
                #{{2000 + i}}=IFCMATERIALLAYERSETUSAGE(#26,.AXIS2.,.POSITIVE.,-60.,$);
                #{{3000 + i}}=IFCRELASSOCIATESMATERIAL('{{IfcGuid.NewGuid()}}',$,$,$,(#{{100 + i}}),#{{2000 + i}});
                {{shape}}
                """;
        }));
        string ifc = BuildIfc("IFC4", $$"""
            #20=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Body',$,$,#6,#14,$,$);
            #23=IFCPOLYLINE(({{pointIds}}));
            #29=IFCSHAPEREPRESENTATION(#7,'Axis','Curve2D',(#23));
            #24=IFCMATERIAL('Concrete',$,$);
            #25=IFCMATERIALLAYER(#24,10.,.F.,$,$,$,$);
            #26=IFCMATERIALLAYERSET((#25),'Wall layers',$);
            #41=IFCAXIS2PLACEMENT3D(#4,#11,#42);
            #42=IFCDIRECTION((1.,5.E-10,0.));
            {{points}}
            #30=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#26);
            {{instances}}
            """).Replace("$,$,(#13)", "$,$,(#29,#13)", StringComparison.Ordinal);

        _ = IfcModel.Open(new StringReader(ifc));
        long before = GC.GetAllocatedBytesForCurrentThread();
        var model = IfcModel.Open(new StringReader(ifc));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(wallCount + 1, model.AllElements.Count());
        Assert.All(model.AllElements, wall => Assert.NotNull(wall.Mesh));
        Assert.True(allocated < 64 * 1024 * 1024, $"Open allocated {allocated} bytes.");
        model.ToStepString();
        Assert.Contains($"'Wall {wallCount - 1}' keeps its values", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(".AXIS2.", "5000.,0.,0.", 0)]
    [InlineData(".AXIS2.", "0.,300.,0.", 2)]
    [InlineData(".AXIS3.", "0.,300.,0.", 0)]
    [InlineData(".AXIS3.", "0.,0.,3000.", 2)]
    public void Save_LayerUsageOfAMovedElement_ReportsLostLayerPlanesOnce(string direction, string location, int lost)
    {
        string ifc = BuildIfc("IFC4", $"""
            #20=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Wall A',$,$,#40,#14,$,.STANDARD.);
            #21=IFCWALL('3YvctVUKr0kugbFTf53O9L',$,'Wall B',$,$,#40,#14,$,.STANDARD.);
            #24=IFCMATERIAL('Concrete',$,$);
            #25=IFCMATERIALLAYER(#24,10.,.F.,$,$,$,$);
            #26=IFCMATERIALLAYERSET((#25),'Wall layers',$);
            #27=IFCMATERIALLAYERSETUSAGE(#26,{direction},.POSITIVE.,-50.,$);
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20,#21),#27);
            #40=IFCLOCALPLACEMENT($,#41);
            #41=IFCAXIS2PLACEMENT3D(#42,$,$);
            #42=IFCCARTESIANPOINT(({location}));
            """);
        var model = IfcModel.Open(new StringReader(ifc));
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        Assert.All(reopened.AllElements, wall => Assert.Equal(-50, wall.MaterialLayerSet!.OffsetFromReferenceLine));
        if (lost == 0) Assert.Empty(model.SaveWarnings);
        else Assert.Contains("'Wall A' and 1 more keeps", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0.", "6400000.", true, false)]
    [InlineData("5.E-10", "0.", true, true)]
    [InlineData("5.E-10", "6400000.", true, true)]
    [InlineData("5.E-10", "0.", false, true)]
    public void Save_LayerUsageWithoutAxis_ReportsTiltAcrossTheBody(string tilt, string centerX, bool hasBody, bool lost)
    {
        string ifc = BuildIfc("IFC4", $$"""
            #20=IFCSLAB('1YvctVUKr0kugbFTf53O9L',$,'Slab',$,$,#40,{{(hasBody ? "#14" : "$")}},$,.FLOOR.);
            #24=IFCMATERIAL('Concrete',$,$);
            #25=IFCMATERIALLAYER(#24,0.1,.F.,$,$,$,$);
            #26=IFCMATERIALLAYERSET((#25),'Slab layers',$);
            #27=IFCMATERIALLAYERSETUSAGE(#26,.AXIS3.,.POSITIVE.,0.,$);
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#27);
            #40=IFCLOCALPLACEMENT(#6,#41);
            #41=IFCAXIS2PLACEMENT3D(#4,#43,#44);
            #43=IFCDIRECTION(({{tilt}},0.,1.));
            #44=IFCDIRECTION((1.,0.,-{{tilt}}));
            """).Replace("#8=IFCCARTESIANPOINT((0.,0.))", $"#8=IFCCARTESIANPOINT(({centerX},0.))", StringComparison.Ordinal)
            .Replace("IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.)", "IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.)", StringComparison.Ordinal);
        using var reader = new StringReader(ifc);
        var model = IfcModel.Open(reader);
        string saved = model.ToStepString();
        using var reopenReader = new StringReader(saved);
        var slab = Assert.Single(IfcModel.Open(reopenReader).AllElements);
        Assert.Equal((".AXIS3.", 0.0), (slab.MaterialLayerSet!.LayerSetDirection, slab.MaterialLayerSet.OffsetFromReferenceLine));
        if (hasBody) Assert.Equal(tilt != "0." && centerX != "0." ? -0.0032 : 0, slab.Mesh!.BoundingBox.Min.Z, 7);
        else Assert.Null(slab.Mesh);
        if (lost) Assert.Contains("'Slab' keeps its values", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
        else Assert.Empty(model.SaveWarnings);
    }

    [Theory]
    [InlineData("0.24740395925452294", "0.9689124217106447", false, "Tessellation")]
    [InlineData("0.24740395925452294", "0.9689124217106447", true, "Tessellation")]
    [InlineData("0.", "1.", false, "SweptSolid")]
    public void Save_Ifc4SlabLayerUsage_ReportsMissingSweptReferencePlane(string sin, string cos, bool tiltProduct, string bodyType)
    {
        string ifc = BuildIfc("IFC4", $$"""
            #20=IFCSLAB('1YvctVUKr0kugbFTf53O9L',$,'Slab',$,$,{{(tiltProduct ? "#43" : "#6")}},#14,$,.FLOOR.);
            #24=IFCMATERIAL('Concrete',$,$);
            #25=IFCMATERIALLAYER(#24,100.,.F.,$,$,$,$);
            #26=IFCMATERIALLAYERSET((#25),'Slab layers',$);
            #27=IFCMATERIALLAYERSETUSAGE(#26,.AXIS3.,.POSITIVE.,0.,$);
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#27);
            #40=IFCAXIS2PLACEMENT3D(#4,#41,#42);
            #41=IFCDIRECTION(({{sin}},0.,{{cos}}));
            #42=IFCDIRECTION(({{cos}},0.,-{{sin}}));
            #43=IFCLOCALPLACEMENT($,#40);
            """);
        if (!tiltProduct)
            ifc = ifc.Replace("#12=IFCEXTRUDEDAREASOLID(#10,#5", "#12=IFCEXTRUDEDAREASOLID(#10,#40", StringComparison.Ordinal);

        var model = IfcModel.Open(new StringReader(ifc));
        var original = Assert.Single(model.AllElements);
        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var slab = Assert.Single(step.OfType("IFCSLAB"));
        var shape = step.Find(slab.GetRef(6))!;
        var body = step.Find(Assert.Single(shape.GetRefList(2)))!;
        Assert.Equal(bodyType, body.GetString(2));
        var item = step.Find(Assert.Single(body.GetRefList(3)))!;
        if (bodyType == "SweptSolid")
        {
            Assert.Equal("IFCEXTRUDEDAREASOLID", item.Type);
            var position = step.Find(item.GetRef(1))!;
            Assert.Null(position.GetRef(1)); // Default +Z reference plane normal.
            Assert.Empty(model.SaveWarnings);
        }
        else
            Assert.Contains("swept reference plane", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);

        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal(".AXIS3.", original.MaterialLayerSet!.LayerSetDirection);
        var association = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), rel => rel.GetRefList(4).Contains(slab.Id));
        Assert.Equal("IFCMATERIALLAYERSETUSAGE", step.Find(association.GetRef(5))!.Type);
        Assert.Equal((".AXIS3.", 0d), (reopened.MaterialLayerSet!.LayerSetDirection, reopened.MaterialLayerSet.OffsetFromReferenceLine));
        Assert.Equal(bodyType == "SweptSolid" ? 0 : -2.4740395925452294, original.Mesh!.BoundingBox.Min.Z, 10);
        Assert.Equal(original.Mesh.BoundingBox.Min, reopened.Mesh!.BoundingBox.Min);
        Assert.Equal(original.Mesh.BoundingBox.Max, reopened.Mesh.BoundingBox.Max);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_MixedUnitsKeepsTheWarningForALostWallLayerPlane(bool rotated)
    {
        string input = BuildIfc("IFC4", $$"""
            #20=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Layered wall',$,$,#40,#14,$,.STANDARD.);
            #22=IFCCARTESIANPOINT((0.,0.));
            #23=IFCCARTESIANPOINT((2.,0.));
            #24=IFCMATERIAL('Concrete',$,$);
            #25=IFCMATERIALLAYER(#24,0.1,.F.,$,$,$,$);
            #26=IFCMATERIALLAYERSET((#25),'Wall layers',$);
            #27=IFCMATERIALLAYERSETUSAGE(#26,.AXIS2.,.POSITIVE.,-0.05,$);
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#27);
            #29=IFCSHAPEREPRESENTATION(#7,'Axis','Curve2D',(#30));
            #30=IFCPOLYLINE((#22,#23));
            #40=IFCLOCALPLACEMENT($,#41);
            #41=IFCAXIS2PLACEMENT3D(#4,#11,#42);
            #42=IFCDIRECTION(({{(rotated ? "0.,1.,0." : "1.,0.,0.")}}));
            """).Replace("$,$,(#13)", "$,$,(#29,#13)", StringComparison.Ordinal)
            .Replace("IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.)", "IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.)", StringComparison.Ordinal);
        var source = IfcModel.Open(new StringReader(input));
        var original = Assert.Single(source.AllElements);
        source.ToStepString();
        Assert.Equal(rotated, source.SaveWarnings.Any(w => w.Contains("'Layered wall' keeps its values")));
        var merged = Patch.IfcPatch.Merge([IfcModel.Create("Millimetres", IfcSchema.Ifc4), source]);
        var reopened = Assert.Single(IfcModel.Open(new StringReader(merged.ToStepString())).AllElements);
        Assert.Equal(-50, reopened.MaterialLayerSet!.OffsetFromReferenceLine);
        Assert.Equal(original.Mesh!.BoundingBox.Min * 1000, reopened.Mesh!.BoundingBox.Min);
        Assert.Equal(original.Mesh.BoundingBox.Max * 1000, reopened.Mesh.BoundingBox.Max);
        Assert.Equal(rotated, merged.SaveWarnings.Any(w => w.Contains("'Layered wall' keeps its values")));
    }

    // A layer set associated without a usage stays bare until its placement is edited
    [Theory]
    [InlineData("IFC2X3", "IFCWALL", "$")]
    [InlineData("IFC4", "IFCWALL", "$,$")]
    [InlineData("IFC4", "IFCSLAB", "$,$")]
    public void Save_BareLayerSet_GetsAUsageOnceItsPlacementIsEdited(string schema, string type, string tail)
    {
        string omitted = schema == "IFC4" ? ",$" : "";
        string ifc = BuildIfc(schema, $"""
            #20={type}('1YvctVUKr0kugbFTf53O9L',$,'Element',$,$,#6,#14,{tail});
            #24=IFCMATERIAL('Concrete'{(schema == "IFC4" ? ",$,$" : "")});
            #25=IFCMATERIALLAYER(#24,10.,.F.{(schema == "IFC4" ? ",$,$,$,$" : "")});
            #26=IFCMATERIALLAYERSET((#25),'Layers'{omitted});
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#26);
            """);
        foreach (var (offset, direction, sense) in new[]
        {
            (0.0, ".AXIS2.", ".POSITIVE."), (25, ".AXIS2.", ".POSITIVE."), (0, ".AXIS3.", ".POSITIVE."), (0, ".AXIS2.", ".NEGATIVE."),
        })
        {
            var model = IfcModel.Open(new StringReader(ifc));
            var usage = Assert.Single(model.AllElements).MaterialLayerSet!;
            (usage.OffsetFromReferenceLine, usage.LayerSetDirection, usage.DirectionSense) = (offset, direction, sense);
            string saved = model.ToStepString();
            bool edited = (offset, direction, sense) != (0.0, ".AXIS2.", ".POSITIVE.");
            Assert.Equal(edited ? 1 : 0, StepReader.Read(new StringReader(saved)).OfType("IFCMATERIALLAYERSETUSAGE").Count());
            var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements).MaterialLayerSet!;
            Assert.Empty(model.SaveWarnings);
            Assert.Equal((offset, direction, sense),
                (reopened.OffsetFromReferenceLine, reopened.LayerSetDirection, reopened.DirectionSense));
            Assert.Equal("Layers", reopened.ForLayerSet.LayerSetName);
        }
    }

    [Theory]
    [InlineData(false, "SweptSolid")]
    [InlineData(true, "Brep")]
    public void Save_Ifc2x3WallStandardCaseWithoutWrittenAxis_UsesIfcWall(bool meshOnly, string bodyType)
    {
        string ifc = BuildIfc("IFC2X3", """
            #20=IFCWALLSTANDARDCASE('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#6,#14,$);
            #21=IFCCARTESIANPOINT((20.,0.));
            #22=IFCPOLYLINE((#8,#21));
            #23=IFCSHAPEREPRESENTATION(#7,'Axis','Curve2D',(#22));
            #24=IFCMATERIAL('Concrete');
            #25=IFCMATERIALLAYER(#24,10.,.F.);
            #26=IFCMATERIALLAYERSET((#25),'Wall layers');
            #27=IFCMATERIALLAYERSETUSAGE(#26,.AXIS2.,.POSITIVE.,-5.);
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#27);
            """).Replace("$,$,(#13)", "$,$,(#23,#13)", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc));
        var original = Assert.Single(model.AllElements);
        Assert.NotNull(original.MaterialLayerSet);
        Assert.NotNull(original.Solid);
        if (meshOnly) original.Solid = null;
        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var wall = Assert.Single(step.OfType("IFCWALL"));
        var shape = step.Find(wall.GetRef(6))!;
        var body = Assert.Single(shape.GetRefList(2).Select(id => step.Find(id)!));
        Assert.Equal("Body", body.GetString(1));
        Assert.Equal(bodyType, body.GetString(2));
        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal(original.Mesh!.BoundingBox, reopened.Mesh!.BoundingBox);
        Assert.NotNull(reopened.MaterialLayerSet);
    }

    [Theory]
    [InlineData("IFCBEAMSTANDARDCASE", false, "SweptSolid")]
    [InlineData("IFCBEAMSTANDARDCASE", true, "Tessellation")]
    [InlineData("IFCBEAM", false, "SweptSolid")]
    public void Save_Ifc4BeamWithoutWrittenAxis_KeepsItsCardinalPoint(string sourceClass, bool meshOnly, string bodyType)
    {
        string ifc = BuildIfc("IFC4", $$"""
            #20={{sourceClass}}('1YvctVUKr0kugbFTf53O9L',$,'Beam',$,$,#6,#14,$,.BEAM.);
            #21=IFCCARTESIANPOINT((0.,0.,100.));
            #22=IFCPOLYLINE((#4,#21));
            #23=IFCSHAPEREPRESENTATION(#7,'Axis','Curve3D',(#22));
            #24=IFCMATERIAL('Steel',$,$);
            #25=IFCMATERIALPROFILE('Steel profile',$,#24,#10,$,$);
            #26=IFCMATERIALPROFILESET('Beam profile',$,(#25),$);
            #27=IFCMATERIALPROFILESETUSAGE(#26,8,100.);
            #28=IFCRELASSOCIATESMATERIAL('2YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#27);
            """).Replace("$,$,(#13)", "$,$,(#23,#13)", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc));
        var original = Assert.Single(model.AllElements);
        Assert.Equal(sourceClass, original.IfcType);
        Assert.NotNull(original.MaterialProfileSet);
        Assert.NotNull(original.Solid);
        if (meshOnly) original.Solid = null;
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            Assert.Empty(step.OfType("IFCBEAMSTANDARDCASE"));
            var beam = Assert.Single(step.OfType("IFCBEAM"));
            Assert.Equal(".BEAM.", beam.GetRaw(8));
            var body = Assert.Single(step.Find(beam.GetRef(6))!.GetRefList(2).Select(id => step.Find(id)!));
            Assert.Equal("Body", body.GetString(1));
            Assert.Equal(bodyType, body.GetString(2));
            var association = Assert.Single(step.OfType("IFCRELASSOCIATESMATERIAL"), rel => rel.GetRefList(4).Contains(beam.Id));
            var usage = step.Find(association.GetRef(5))!;
            Assert.Equal("IFCMATERIALPROFILESETUSAGE", usage.Type);
            var profileSet = step.Find(usage.GetRef(0))!;
            var profile = step.Find(Assert.Single(profileSet.GetRefList(2)))!;
            Assert.Equal("Steel", step.Find(profile.GetRef(2))!.GetString(0));
            model = IfcModel.Open(new StringReader(saved));
            var reopened = Assert.Single(model.AllElements);
            Assert.Equal(original.GlobalId, reopened.GlobalId);
            Assert.Equal(original.Mesh!.BoundingBox, reopened.Mesh!.BoundingBox);
            Assert.Equal(8, reopened.MaterialProfileSet?.CardinalPoint);
        }
    }

    [Theory]
    [InlineData("IFCAIRTERMINAL", false)]
    [InlineData("IFCAIRTERMINAL", true)]
    [InlineData("IFCFLOWTERMINAL", false)]
    public void Save_Ifc2x3FlowTerminalFallback_DoesNotRequireABody(string sourceClass, bool withBody)
    {
        bool isAirTerminal = sourceClass == "IFCAIRTERMINAL";
        string ifc = BuildIfc(isAirTerminal ? "IFC4" : "IFC2X3",
            $"#20={sourceClass}('1YvctVUKr0kugbFTf53O9L',$,'Terminal',$,$,#6,#14,'P-01'{(isAirTerminal ? ",.GRILLE." : "")});");
        var model = IfcModel.Open(new StringReader(ifc));
        var terminal = Assert.Single(model.AllElements);
        if (!withBody)
        {
            terminal.Solid = null;
            terminal.Mesh = null;
        }
        IfcIO.Patch.IfcPatch.MigrateSchema(model, IfcSchema.Ifc2x3);
        string saved = model.ToStepString();
        var step = StepReader.Read(new StringReader(saved));
        var written = Assert.Single(step.OfType("IFCFLOWTERMINAL"));
        Assert.Equal(withBody, written.GetRef(6).HasValue);
        var reopened = Assert.Single(IfcModel.Open(new StringReader(saved)).AllElements);
        Assert.Equal("IFCFLOWTERMINAL", reopened.IfcType);
        Assert.Equal(terminal.GlobalId, reopened.GlobalId);
        Assert.Equal(terminal.GetEffectiveMesh()?.BoundingBox, reopened.Mesh?.BoundingBox);
    }

    // A class the target schema lacks is written as its nearest supertype there, one neither schema has as a proxy
    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "IFCFURNITURE", "IFCFURNISHINGELEMENT", 8)]
    [InlineData(IfcSchema.Ifc2x3, "IFCAIRTERMINAL", "IFCFLOWTERMINAL", 8)]
    [InlineData(IfcSchema.Ifc4, "IFCELECTRICALELEMENT", "IFCBUILDINGELEMENTPROXY", 9)]
    [InlineData(IfcSchema.Ifc4, "IFCNOSUCHELEMENT", "IFCBUILDINGELEMENTPROXY", 9)]
    [InlineData(IfcSchema.Ifc4, "IFCCOVERING", "IFCCOVERING", 9)]
    public void Save_ClassOfAnotherSchema_IsWrittenAsItsNearestSupertype(IfcSchema schema, string type, string written, int attributes)
    {
        var model = IfcModel.Create("Classes", schema);
        model.AddExtrudedRectangle("Product", 500, 500, 500, ifcType: type);
        var step = StepReader.Read(new StringReader(model.ToStepString()));
        Assert.Equal(attributes, Assert.Single(step.OfType(written)).Arguments.Count);
    }

    [Theory]
    [InlineData("IFCELECTRICDISTRIBUTIONPOINT", ",.DISTRIBUTIONBOARD.,$", false)]
    [InlineData("IFCELECTRICALELEMENT", "", false)]
    [InlineData("IFCEQUIPMENTELEMENT", "", false)]
    [InlineData("IFCMEMBER", "", true)]
    [InlineData("IFCFLOWCONTROLLER", "", true)]
    public void Save_Ifc2x3DistributionOccurrence_DeclaresOnlyAnApplicableView(string type, string tail, bool coordinationView)
    {
        string ifc = BuildIfc("IFC2X3", $"#20={type}('1YvctVUKr0kugbFTf53O9L',$,'Product',$,$,#6,#14,${tail});");
        var model = IfcModel.Open(new StringReader(ifc));
        string saved = model.ToStepString();
        Assert.Equal(coordinationView, saved.Contains("ViewDefinition [CoordinationView_V2.0]", StringComparison.Ordinal));
        var step = StepReader.Read(new StringReader(saved));
        Assert.Equal(tail, string.Concat(Assert.Single(step.OfType(type)).Arguments.Skip(8).Select(a => "," + a)));
    }

    [Theory]
    [InlineData(false, "IFCVOIDINGFEATURE", ".CUTOUT.")]
    [InlineData(true, "IFCOPENINGELEMENT", null)]
    public void Save_VoidingFeature_KeepsTheRelatedEndpoint(bool ifc2x3, string writtenType, string? predefinedType)
    {
        string ifc = BuildIfc("IFC4", """
            #20=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#6,$,$,$);
            #21=IFCVOIDINGFEATURE('2YvctVUKr0kugbFTf53O9L',$,'Cutout',$,$,#6,#14,$,.CUTOUT.);
            #22=IFCRELVOIDSELEMENT('3YvctVUKr0kugbFTf53O9L',$,$,$,#20,#21);
            """);
        var model = IfcModel.Open(new StringReader(ifc));
        var original = Assert.Single(Assert.Single(model.AllElements).Openings);
        if (ifc2x3) IfcIO.Patch.IfcPatch.MigrateSchema(model, IfcSchema.Ifc2x3);
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            var relation = Assert.Single(step.OfType("IFCRELVOIDSELEMENT"));
            Assert.Equal(Assert.Single(step.OfType("IFCWALL")).Id, relation.GetRef(4));
            var feature = step.Find(relation.GetRef(5))!;
            Assert.Equal(writtenType, feature.Type);
            Assert.Equal(predefinedType, feature.GetRaw(8));
            Assert.DoesNotContain(step.OfType("IFCRELCONTAINEDINSPATIALSTRUCTURE"), rel => rel.GetRefList(4).Contains(feature.Id));
            model = IfcModel.Open(new StringReader(saved));
            var reopened = Assert.Single(Assert.Single(model.AllElements).Openings);
            Assert.Equal(original.GlobalId, reopened.GlobalId);
            Assert.Equal(original.Mesh!.BoundingBox, reopened.Mesh!.BoundingBox);
        }
    }

    [Theory]
    [InlineData("'Custom, door'", ".USERDEFINED.", "Custom, door", false)]
    [InlineData("$", null, null, false)]
    [InlineData("''", null, "", false)]
    [InlineData(".INVALID.", null, null, false)]
    [InlineData("'Custom, door'", ".USERDEFINED.", "Custom, door", true)]
    [InlineData("ordinary", ".DOOR.", null, true)]
    public void Save_DoorKeepsItsClassificationAndNativeLengthsAfterUnitEdit(string label, string? kind, string? objectType, bool toMetres)
    {
        string args = label == "ordinary" ? "$" : label;
        string predefined = label == "ordinary" ? ".DOOR." : ".USERDEFINED.";
        string ifc = BuildIfc("IFC4",
            $"#20=IFCDOOR('1YvctVUKr0kugbFTf53O9L',$,'Door',$,{args},#6,#14,$,2100.,900.,{predefined},.SINGLE_SWING_LEFT.,$);")
            .Replace("#10=IFCRECTANGLEPROFILEDEF(.AREA.,$,#9,20.,10.)",
                "#10=IFCRECTANGLEPROFILEDEF(.AREA.,$,#9,2100.,900.)", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc));
        if (toMetres) model.LengthUnit = IfcLengthUnit.Metre;
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            var project = Assert.Single(step.OfType("IFCPROJECT"));
            var units = step.Find(project.GetRef(8))!.GetRefList(0).Select(id => step.Find(id)!);
            Assert.Equal(toMetres ? null : ".MILLI.", Assert.Single(units, u => u.GetRaw(1) == ".LENGTHUNIT.").GetRaw(2));
            var door = Assert.Single(step.OfType("IFCDOOR"));
            Assert.Equal(2100, door.GetReal(8));
            Assert.Equal(900, door.GetReal(9));
            Assert.Equal(kind, door.GetRaw(10));
            Assert.Equal(objectType, door.GetString(4));
            Assert.Equal(".SINGLE_SWING_LEFT.", door.GetRaw(11));
            model = IfcModel.Open(new StringReader(saved));
            var body = Assert.Single(model.AllElements).Mesh!.BoundingBox;
            Assert.Equal(2100, body.Max.X - body.Min.X, 9);
            Assert.Equal(900, body.Max.Y - body.Min.Y, 9);
        }
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("WITHOFFSET", ",0.")]
    public void RoundTrip_ProjectConversionUnitsPreserveQuantitiesAndDoorDimensions(string suffix, string offset)
    {
        string ifc = BuildIfc("IFC4", $"""
            #20=IFCDOOR('1YvctVUKr0kugbFTf53O9L',$,'Door',$,$,#6,#14,$,2.1,1.2,.DOOR.,.SINGLE_SWING_LEFT.,$);
            #21=IFCELEMENTQUANTITY('2YvctVUKr0kugbFTf53O9L',$,'Measured',$,$,(#22,#23));
            #22=IFCQUANTITYAREA('Area',$,$,12.,$);
            #23=IFCQUANTITYVOLUME('Volume',$,$,8.,$);
            #24=IFCRELDEFINESBYPROPERTIES('3YvctVUKr0kugbFTf53O9L',$,$,$,(#20),#21);
            #30=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            #32=IFCCONVERSIONBASEDUNIT{suffix}(#30,.LENGTHUNIT.,'double metre',#31{offset});
            #33=IFCDIMENSIONALEXPONENTS(2,0,0,0,0,0,0);
            #34=IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.);
            #35=IFCMEASUREWITHUNIT(IFCAREAMEASURE(2.),#34);
            #36=IFCCONVERSIONBASEDUNIT{suffix}(#33,.AREAUNIT.,'double square metre',#35{offset});
            #37=IFCDIMENSIONALEXPONENTS(3,0,0,0,0,0,0);
            #38=IFCSIUNIT(*,.VOLUMEUNIT.,$,.CUBIC_METRE.);
            #39=IFCMEASUREWITHUNIT(IFCVOLUMEMEASURE(2.),#38);
            #40=IFCCONVERSIONBASEDUNIT{suffix}(#37,.VOLUMEUNIT.,'double cubic metre',#39{offset});
            """).Replace("IFCUNITASSIGNMENT((#3))", "IFCUNITASSIGNMENT((#32,#36,#40))", StringComparison.Ordinal)
            .Replace(".LENGTHUNIT.,.MILLI.", ".LENGTHUNIT.,$", StringComparison.Ordinal);

        var model = IfcModel.Open(new StringReader(ifc));
        for (int save = 0; save < 2; save++)
        {
            Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
            Assert.Empty(model.QuantityImportWarnings);
            var quantities = Assert.Single(Assert.Single(model.AllElements).QuantitySets);
            Assert.Equal(24, quantities.GetArea("Area"));
            Assert.Equal(16, quantities.GetVolume("Volume"));
            string saved = model.ToStepString();
            var step = StepReader.Read(new StringReader(saved));
            var door = Assert.Single(step.OfType("IFCDOOR"));
            Assert.Equal(4.2, door.GetReal(8));
            Assert.Equal(2.4, door.GetReal(9));
            model = IfcModel.Open(new StringReader(saved));
        }
    }

    [Fact]
    public void Save_LengthUnitEditKeepsExtremeNativeRetainedLengths()
    {
        string ifc = BuildIfc("IFC4", """
            #20=IFCDOOR('1YvctVUKr0kugbFTf53O9L',$,'Door',$,$,#6,#14,$,1.E308,0.9,.DOOR.,.SINGLE_SWING_LEFT.,$);
            """).Replace(".LENGTHUNIT.,.MILLI.", ".LENGTHUNIT.,$", StringComparison.Ordinal);
        var model = IfcModel.Open(new StringReader(ifc));
        Assert.Equal(IfcLengthUnit.Metre, model.LengthUnit);
        model.LengthUnit = IfcLengthUnit.Millimetre;
        Assert.Equal("1.E308,0.9,.DOOR.,.SINGLE_SWING_LEFT.,$", SavedAttributes(model, "IFCDOOR"));
        Assert.DoesNotContain(model.SaveWarnings, warning => warning.Contains("occurrence lengths", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("IFCDOOR", "2100.,900.,.DOOR.,.USERDEFINED.,'Custom'", "IFCDOORTYPE", ".DOOR.,.SINGLE_SWING_RIGHT.,$,$", "2100.,900.,$,$,$")]
    [InlineData("IFCDOOR", "2100.,900.,.DOOR.,.USERDEFINED.,'Custom'", "IFCDOORTYPE", ".NOTDEFINED.,.REVOLVING.,$,$", "2100.,900.,.DOOR.,$,$")]
    [InlineData("IFCDOOR", "2100.,900.,.DOOR.,.USERDEFINED.,'Custom'", "IFCDOORTYPE", ".DOOR.,.NOTDEFINED.,$,$", "2100.,900.,$,.USERDEFINED.,'Custom'")]
    [InlineData("IFCDOORSTANDARDCASE", "2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$", "IFCDOORTYPE", ".NOTDEFINED.,.NOTDEFINED.,$,$", "2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$")]
    [InlineData("IFCDOOR", "2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$", "IFCWINDOWTYPE", ".WINDOW.,.SINGLE_PANEL.,$,$", "2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$")]
    [InlineData("IFCWINDOW", "2100.,900.,.WINDOW.,.DOUBLE_PANEL_VERTICAL.,$", "IFCWINDOWTYPE", ".WINDOW.,.SINGLE_PANEL.,$,$", "2100.,900.,$,$,$")]
    [InlineData("IFCWINDOW", "2100.,900.,.WINDOW.,.USERDEFINED.,'Custom'", "IFCWINDOWTYPE", ".NOTDEFINED.,.SINGLE_PANEL.,$,$", "2100.,900.,.WINDOW.,$,$")]
    [InlineData("IFCREINFORCINGBAR", "'B500',12.,113.,1000.,.MAIN.,.TEXTURED.", "IFCREINFORCINGBARTYPE", ".MAIN.,$,$,$,.PLAIN.,$,$", "'B500',12.,113.,1000.,$,$")]
    [InlineData("IFCREINFORCINGBAR", "'B500',12.,113.,1000.,.MAIN.,.TEXTURED.", "IFCREINFORCINGBARTYPE", ".NOTDEFINED.,$,$,$,$,$,$", "'B500',12.,113.,1000.,.MAIN.,.TEXTURED.")]
    public void Save_RetainedEnumerations_YieldToTheWrittenTypeOnlyOnTheAssignedElement(
        string entity, string attributes, string typeEntity, string typeAttributes, string assigned)
    {
        string ifc = BuildIfc("IFC4", $"""
            #20={entity}('1YvctVUKr0kugbFTf53O9L',$,'Assigned',$,$,#6,#14,$,{attributes});
            #21={entity}('2YvctVUKr0kugbFTf53O9L',$,'Unassigned',$,$,#6,#14,$,{attributes});
            #22={typeEntity}('3YvctVUKr0kugbFTf53O9L',$,'Type',$,$,$,$,$,'Family',{typeAttributes});
            #23=IFCRELDECLARES('0XvctVUKr0kugbFTf53O9L',$,$,$,#1,(#22));
            """);
        using var reader = new StringReader(ifc);
        var model = IfcModel.Open(reader);
        model.AllElements.Single(element => element.Name == "Assigned").TypeProduct = Assert.Single(model.TypeProducts);
        using var saved = new StringReader(model.ToStepString());
        var written = StepReader.Read(saved).OfType(entity.Replace("STANDARDCASE", "", StringComparison.Ordinal))
            .ToDictionary(occurrence => occurrence.GetString(2)!, occurrence => string.Join(",", occurrence.Arguments.Skip(8)));
        Assert.Equal(assigned, written["Assigned"]);
        Assert.Equal(attributes, written["Unassigned"]);
        Assert.DoesNotContain(model.SaveWarnings, warning => warning.Contains("local axes", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("IFC4", "IFCDOOR", "0.,1.,0.", "0.,0.,1.")]
    [InlineData("IFC4", "IFCDOOR", "1.,0.,0.", "0.,0.,1.")]
    [InlineData("IFC4", "IFCWINDOW", "0.,1.,0.", "0.,0.,1.")]
    [InlineData("IFC4", "IFCWINDOW", "1.,0.,0.", "0.,0.,1.")]
    [InlineData("IFC4", "IFCWINDOW", "1.,0.,0.", "0.,-1.,0.")]
    [InlineData("IFC4", "IFCDOOR", "-1.,0.,0.", "0.,0.,1.")]
    [InlineData("IFC2X3", "IFCDOOR", "0.,1.,0.", "0.,0.,1.")]
    [InlineData("IFC2X3", "IFCWINDOW", "1.,0.,0.", "0.,-1.,0.")]
    public void Save_KeepsTheDimensionsOfAFillingForEveryPlacement(string schema, string entity, string x, string z)
    {
        bool ifc4 = schema == "IFC4";
        string attributes = ifc4 ? (entity == "IFCDOOR" ? ",.DOOR.,$,$" : ",.WINDOW.,$,$") : "";
        string ifc = BuildIfc(schema, $"""
            #20=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#40,#51,${(ifc4 ? ",.STANDARD." : "")});
            #21=IFCOPENINGELEMENT('2YvctVUKr0kugbFTf53O9L',$,'Opening',$,$,#45,#14,${(ifc4 ? ",.OPENING." : "")});
            #22={entity}('3YvctVUKr0kugbFTf53O9L',$,'Filling',$,$,#46,#54,$,2100.,900.{attributes});
            #23=IFCRELVOIDSELEMENT('0XvctVUKr0kugbFTf53O9L',$,$,$,#20,#21);
            #24=IFCRELFILLSELEMENT('1XvctVUKr0kugbFTf53O9L',$,$,$,#21,#22);
            #40=IFCLOCALPLACEMENT($,#41);
            #41=IFCAXIS2PLACEMENT3D(#42,#43,#44);
            #42=IFCCARTESIANPOINT((5000.,300.,0.));
            #43=IFCDIRECTION(({z}));
            #44=IFCDIRECTION(({x}));
            #45=IFCLOCALPLACEMENT(#40,#5);
            #46=IFCLOCALPLACEMENT(#45,#5);
            #47=IFCRECTANGLEPROFILEDEF(.AREA.,$,#9,3000.,120.);
            #48=IFCEXTRUDEDAREASOLID(#47,#5,#11,2500.);
            #50=IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#48));
            #51=IFCPRODUCTDEFINITIONSHAPE($,$,(#50));
            #52=IFCEXTRUDEDAREASOLID(#10,#5,#11,2100.);
            #53=IFCSHAPEREPRESENTATION(#7,'Body','SweptSolid',(#52));
            #54=IFCPRODUCTDEFINITIONSHAPE($,$,(#53));
            """)
            .Replace("#9,20.,10.)", "#9,900.,120.)", StringComparison.Ordinal)
            .Replace("#5,#11,100.)", "#5,#11,2100.)", StringComparison.Ordinal);
        using var input = new StringReader(ifc);
        var model = IfcModel.Open(input);
        var originalOpening = Assert.Single(model.AllElements.Single(e => e.IfcType == "IFCWALL").Openings);
        var originalBounds = originalOpening.Mesh!.BoundingBox;
        var fillingBounds = originalOpening.Filling!.Mesh!.BoundingBox;
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            using var stepInput = new StringReader(saved);
            var step = StepReader.Read(stepInput);
            var product = Assert.Single(step.OfType(entity));
            var fill = Assert.Single(step.OfType("IFCRELFILLSELEMENT"));
            Assert.Equal(product.Id, fill.GetRef(5));
            Assert.Equal(Assert.Single(step.OfType("IFCRELVOIDSELEMENT")).GetRef(5), fill.GetRef(4));
            AssertWorldAxes(step, product);
            Assert.Equal((2100.0, 900.0), (product.GetReal(8), product.GetReal(9)));
            Assert.Empty(model.SaveWarnings);

            using var reopened = new StringReader(saved);
            model = IfcModel.Open(reopened);
            var opening = Assert.Single(model.AllElements.Single(e => e.IfcType == "IFCWALL").Openings);
            Assert.Equal(originalOpening.GlobalId, opening.GlobalId);
            Assert.Equal(originalOpening.Filling.GlobalId, opening.Filling!.GlobalId);
            Assert.Equal(originalBounds, opening.Mesh!.BoundingBox);
            Assert.Equal(fillingBounds, opening.Filling.Mesh!.BoundingBox);
        }
    }

    [Theory]
    [InlineData("IFCDOOR", ".DOOR.,.SINGLE_SWING_LEFT.,$", "0.,1.,0.", ".DOOR.,$,$", true)]
    [InlineData("IFCDOOR", ".DOOR.,.SINGLE_SWING_LEFT.,$", "0.,1.,0.", ".DOOR.,$,$", false)]
    [InlineData("IFCDOOR", ".DOOR.,.USERDEFINED.,'Custom'", "-1.,0.,0.", ".DOOR.,$,$", true)]
    [InlineData("IFCDOORSTANDARDCASE", ".DOOR.,.SLIDING_TO_LEFT.,$", "0.8,0.6,0.", ".DOOR.,$,$", true)]
    [InlineData("IFCWINDOW", ".WINDOW.,.TRIPLE_PANEL_LEFT.,$", "-1.,0.,0.", ".WINDOW.,$,$", true)]
    [InlineData("IFCWINDOW", ".WINDOW.,.DOUBLE_PANEL_VERTICAL.,$", "0.,1.,0.", ".WINDOW.,$,$", true)]
    [InlineData("IFCDOOR", ".DOOR.,.REVOLVING.,$", "0.,1.,0.", ".DOOR.,.REVOLVING.,$", true)]
    [InlineData("IFCDOOR", ".DOOR.,.ROLLINGUP.,$", "-1.,0.,0.", ".DOOR.,$,$", true)]
    [InlineData("IFCDOOR", ".DOOR.,.ROLLINGUP.,$", "1.,0.,0.", ".DOOR.,.ROLLINGUP.,$", true)]
    [InlineData("IFCWINDOW", ".WINDOW.,.SINGLE_PANEL.,$", "0.,1.,0.", ".WINDOW.,.SINGLE_PANEL.,$", true)]
    [InlineData("IFCDOOR", ".DOOR.,.SINGLE_SWING_LEFT.,$", "1.,0.,0.", ".DOOR.,.SINGLE_SWING_LEFT.,$", true)]
    [InlineData("IFCWINDOW", ".WINDOW.,.TRIPLE_PANEL_LEFT.,$", "1.,0.,0.", ".WINDOW.,.TRIPLE_PANEL_LEFT.,$", false)]
    public void Save_RetainedOperation_IsOmittedWhenThePlacementLosesItsAxes(
        string entity, string attributes, string direction, string expected, bool body)
    {
        // The product turns with its parent placement; the one along the world X axis is only moved.
        string shape = body ? "#14" : "$";
        string ifc = BuildIfc("IFC4", $"""
            #20={entity}('1YvctVUKr0kugbFTf53O9L',$,'Product',$,$,#45,{shape},$,2100.,900.,{attributes});
            #40=IFCLOCALPLACEMENT($,#41);
            #41=IFCAXIS2PLACEMENT3D(#42,#43,#44);
            #42=IFCCARTESIANPOINT((5000.,300.,0.));
            #43=IFCDIRECTION((0.,0.,1.));
            #44=IFCDIRECTION(({direction}));
            #45=IFCLOCALPLACEMENT(#40,#5);
            """);
        AssertSavedOperation(ifc, entity.Replace("STANDARDCASE", "", StringComparison.Ordinal), $"2100.,900.,{expected}",
            omitted: expected != attributes);
    }

    [Theory]
    [InlineData("#40=IFCGRIDPLACEMENT($,$);")]
    [InlineData("#40=IFCLOCALPLACEMENT(#41,#5);\n#41=IFCGRIDPLACEMENT($,$);")]
    [InlineData("#40=IFCLOCALPLACEMENT(#40,#5);")]
    public void Save_RetainedOperation_IsOmittedWhenThePlacementAxesAreUnknown(string placement)
    {
        // A second door on the same placement must not take the axes from the placement cache.
        string ifc = BuildIfc("IFC4", $"""
            #20=IFCDOOR('1YvctVUKr0kugbFTf53O9L',$,'Product',$,$,#40,$,$,2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$);
            #21=IFCDOOR('2YvctVUKr0kugbFTf53O9L',$,'Product',$,$,#40,$,$,2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$);
            {placement}
            """);
        using var reader = new StringReader(ifc);
        var model = IfcModel.Open(reader);
        using var saved = new StringReader(model.ToStepString());
        Assert.All(StepReader.Read(saved).OfType("IFCDOOR"),
            door => Assert.Equal("2100.,900.,.DOOR.,$,$", string.Join(",", door.Arguments.Skip(8))));
        Assert.Equal(2, model.SaveWarnings.Count(warning => warning.Contains("local axes", StringComparison.Ordinal)));
        Assert.Equal(2, model.SaveWarnings.Count);
    }

    // A file in a unit IfcIO does not keep is read in metres, which must not count as turned axes.
    [Fact]
    public void Save_RetainedOperation_SurvivesALengthConversionOnImport()
    {
        string ifc = BuildIfc("IFC4", "#20=IFCDOOR('1YvctVUKr0kugbFTf53O9L',$,'Door',$,$,#6,#14,$,2100.,900.,.DOOR.,.SINGLE_SWING_LEFT.,$);")
            .Replace(".LENGTHUNIT.,.MILLI.", ".LENGTHUNIT.,.DECI.", StringComparison.Ordinal);
        using var reader = new StringReader(ifc);
        Assert.Equal("210.,90.,.DOOR.,.SINGLE_SWING_LEFT.,$", SavedAttributes(IfcModel.Open(reader), "IFCDOOR"));
    }

    private static void AssertSavedOperation(string ifc, string entity, string expected, bool omitted)
    {
        using var reader = new StringReader(ifc);
        var model = IfcModel.Open(reader);
        var bounds = Assert.Single(model.AllElements).Mesh?.BoundingBox;
        for (int save = 0; save < 2; save++)
        {
            string saved = model.ToStepString();
            Assert.Equal(omitted && save == 0, model.SaveWarnings.Any(warning => warning.Contains("local axes", StringComparison.Ordinal)));
            using var savedReader = new StringReader(saved);
            var step = StepReader.Read(savedReader);
            var product = Assert.Single(step.OfType(entity));
            Assert.Equal(expected, string.Join(",", product.Arguments.Skip(8)));
            AssertWorldAxes(step, product);
            using var reopened = new StringReader(saved);
            model = IfcModel.Open(reopened);
            Assert.Equal(bounds, Assert.Single(model.AllElements).Mesh?.BoundingBox);
        }
    }

    private static void AssertWorldAxes(StepFile step, StepEntity product)
    {
        Assert.NotNull(product.GetRef(5));
        for (int? id = product.GetRef(5); id is not null; id = step.Find(id)!.GetRef(0))
        {
            var axes = step.Find(step.Find(id)!.GetRef(1))!;
            Assert.Equal(("(0.,0.,1.)", "(1.,0.,0.)"),
                (step.Find(axes.GetRef(1))!.Arguments[0], step.Find(axes.GetRef(2))!.Arguments[0]));
        }
    }

    [Fact]
    public void Save_Ifc2x3OpeningHasNoPredefinedTypeArgument()
    {
        string ifc = BuildIfc("IFC2X3", """
            #20=IFCWALL('1YvctVUKr0kugbFTf53O9L',$,'Wall',$,$,#6,#14,$);
            #21=IFCOPENINGELEMENT('2YvctVUKr0kugbFTf53O9L',$,'Opening',$,$,#6,#14,$);
            #22=IFCRELVOIDSELEMENT('3YvctVUKr0kugbFTf53O9L',$,$,$,#20,#21);
            """);
        string saved = IfcModel.Open(new StringReader(ifc)).ToStepString();
        var opening = Assert.Single(StepReader.Read(new StringReader(saved)).OfType("IFCOPENINGELEMENT"));
        Assert.Equal(8, opening.Arguments.Count);
    }
}
