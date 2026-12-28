using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class QuantitySetTests
{
    [Fact]
    public void StandardQtoSets_WallBaseQuantities_PopulatesCorrectly()
    {
        var qto = StandardQtoSets.WallBaseQuantities(
            length: 6000.0,
            width: 300.0,
            height: 3000.0,
            grossFootprintArea: 1.8,
            grossVolume: 5.4,
            netVolume: 5.0);

        Assert.Equal("Qto_WallBaseQuantities", qto.Name);
        Assert.Equal(6000.0, qto.GetLength("Length"));
        Assert.Equal(300.0, qto.GetLength("Width"));
        Assert.Equal(3000.0, qto.GetLength("Height"));
        Assert.Equal(1.8, qto.GetArea("GrossFootprintArea"));
        Assert.Equal(5.4, qto.GetVolume("GrossVolume"));
        Assert.Equal(5.0, qto.GetVolume("NetVolume"));
    }

    [Fact]
    public void QuantityCalculator_ExtrudedWall_CalculatesAccurateVolumes()
    {
        var model = IfcModel.Create("Quantities Test");
        var wall = model.AddExtrudedRectangle("Exterior Wall", xDim: 5000, yDim: 300, depth: 3000, ifcType: "IFCWALL");

        var qto = IfcQuantityCalculator.CalculateBaseQuantities(wall);

        Assert.Equal("Qto_WallBaseQuantities", qto.Name);
        Assert.Equal(5000.0, qto.GetLength("Length"));
        Assert.Equal(300.0, qto.GetLength("Width"));
        Assert.Equal(3000.0, qto.GetLength("Height"));

        // 5000 * 300 = 1,500,000 mm2
        Assert.Equal(1500000.0, qto.GetArea("GrossFootprintArea"));

        // 5000 * 300 * 3000 = 4,500,000,000 mm3
        Assert.Equal(4500000000.0, qto.GetVolume("GrossVolume"));
        Assert.Equal(4500000000.0, qto.GetVolume("NetVolume"));
    }

    [Fact]
    public void QuantityCalculator_WallWithOpening_DeductsOpeningVolume()
    {
        var model = IfcModel.Create("Opening Quantities");
        var wall = model.AddExtrudedRectangle("Wall with Window", xDim: 6000, yDim: 200, depth: 3000, ifcType: "IFCWALL");

        // Window opening: 1000 x 200 x 1500 (volume = 300,000,000)
        var openingProfile = new IfcRectangleProfileDef(1000, 200);
        var openingSolid = new IfcExtrudedAreaSolid(openingProfile, 1500);
        model.AddOpening(wall, "Window Cutout", solid: openingSolid);

        var qto = IfcQuantityCalculator.CalculateBaseQuantities(wall);

        // Gross = 6000 * 200 * 3000 = 3,600,000,000
        Assert.Equal(3600000000.0, qto.GetVolume("GrossVolume"));

        // Opening = 1000 * 200 * 1500 = 300,000,000
        // Net = 3,600,000,000 - 300,000,000 = 3,300,000,000
        Assert.Equal(3300000000.0, qto.GetVolume("NetVolume"));
    }

    [Fact]
    public void Model_CalculateAllBaseQuantities_AttachesQtoSets()
    {
        var model = IfcModel.Create("Bulk QTO");
        model.AddExtrudedRectangle("Wall 1", 4000, 200, 2800, ifcType: "IFCWALL");
        model.AddExtrudedCircle("Column 1", radius: 250, depth: 3500, ifcType: "IFCCOLUMN");

        model.CalculateAllBaseQuantities();

        var wall = Assert.Single(model.AllElements, e => e.IfcType == "IFCWALL");
        var column = Assert.Single(model.AllElements, e => e.IfcType == "IFCCOLUMN");

        var wallQto = Assert.Single(wall.QuantitySets, q => q.Name == "Qto_WallBaseQuantities");
        Assert.NotNull(wallQto.GetVolume("GrossVolume"));

        var colQto = Assert.Single(column.QuantitySets, q => q.Name == "Qto_ColumnBaseQuantities");
        Assert.NotNull(colQto.GetVolume("GrossVolume"));
    }

    // A model writes areas in square metres and volumes in cubic metres, whatever its length unit, so the calculated
    // quantities are converted to those; lengths stay in the model's unit
    [Theory]
    [InlineData(IfcLengthUnit.Millimetre, 1000, 6, 22)]
    [InlineData(IfcLengthUnit.Metre, 1, 6, 22)]
    [InlineData(IfcLengthUnit.Foot, 1, 6 * 0.028316846592, 22 * 0.09290304)]
    public void Model_CalculateAllBaseQuantities_GivesAreasAndVolumesInSquareAndCubicMetres(IfcLengthUnit unit, double side, double volume, double area)
    {
        var model = IfcModel.Create("Units", IfcSchema.Ifc4);
        model.LengthUnit = unit;
        model.AddExtrudedRectangle("Box", side, 2 * side, 3 * side);
        model.CalculateAllBaseQuantities();

        foreach (var version in new[] { model, Reopen(model) })
        {
            var qto = Assert.Single(Assert.Single(version.AllElements, e => e.Name == "Box").QuantitySets);
            Assert.Equal(volume, qto.GetVolume("GrossVolume")!.Value, 12);
            Assert.Equal(area, qto.GetArea("TotalSurfaceArea")!.Value, 12);
            Assert.Equal(3 * side, qto.Quantities.OfType<IfcQuantityLength>().Single(q => q.Name == "Height").LengthValue, 6);
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, 5, 1.5e-4, 1.25e-7)]
    [InlineData(IfcSchema.Ifc4, 5, 1.5e-4, 1.25e-7)]
    [InlineData(IfcSchema.Ifc2x3, 0.25, 3.75e-7, 1.56e-11)]
    [InlineData(IfcSchema.Ifc4, 0.25, 3.75e-7, 1.56e-11)]
    public void CalculatedSmallQuantities_StepRoundTripPreservesPositiveMagnitudes(
        IfcSchema schema, double side, double area, double volume)
    {
        var model = IfcModel.Create("Small quantities", schema);
        model.LengthUnit = IfcLengthUnit.Millimetre;
        model.AddExtrudedRectangle("Cube", side, side, side);
        model.CalculateAllBaseQuantities();

        // The calculator rounds in project units before conversion. STEP must preserve its result.
        foreach (var version in new[] { model, Reopen(model) })
        {
            var qto = Assert.Single(Assert.Single(version.AllElements).QuantitySets);
            Assert.InRange(qto.GetArea("TotalSurfaceArea")!.Value, area * (1 - 1e-12), area * (1 + 1e-12));
            Assert.InRange(qto.GetVolume("GrossVolume")!.Value, volume * (1 - 1e-12), volume * (1 + 1e-12));
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3, "")]
    [InlineData(IfcSchema.Ifc2x3, @"\N\")]
    [InlineData(IfcSchema.Ifc4, "")]
    [InlineData(IfcSchema.Ifc4, @"\N\")]
    public void ImportedQuantities_UseProjectUnitsOrExplicitOverridesBeforeExport(IfcSchema schema, string separator)
    {
        var source = IfcModel.Create("Measured cube", schema);
        source.LengthUnit = IfcLengthUnit.Millimetre;
        var cube = source.AddExtrudedRectangle("Cube", 1000, 1000, 1000);
        var measured = new IfcQuantitySet("Measured");
        measured.AddArea("DefaultArea", 6e6);
        measured.AddVolume("DefaultVolume", 1e9);
        measured.AddArea("ExplicitArea", 6);
        measured.AddVolume("ExplicitVolume", 1000);
        measured.AddArea("UnconvertibleArea", 2);
        cube.QuantitySets.Add(measured);

        string step = source.ToStepString()
            .Replace("*,.AREAUNIT.,$,.SQUARE_METRE.", $"*,.AREAUNIT.{separator},.MILLI.,.SQUARE_METRE.", StringComparison.Ordinal)
            .Replace("*,.VOLUMEUNIT.,$,.CUBIC_METRE.", $"*,.VOLUMEUNIT.{separator},.MILLI.,.CUBIC_METRE.", StringComparison.Ordinal)
            .Replace("'DefaultArea',$,$,", $"'DefaultArea',$,${separator},", StringComparison.Ordinal)
            .Replace("'DefaultVolume',$,$,1000000000.", $"'DefaultVolume',$,$,1000000000.{separator}", StringComparison.Ordinal)
            .Replace("'ExplicitArea',$,$,", $"'ExplicitArea',$,#9001{separator},", StringComparison.Ordinal)
            .Replace("'ExplicitVolume',$,$,", $"'ExplicitVolume',$,#9005{separator},", StringComparison.Ordinal)
            .Replace("'UnconvertibleArea',$,$,", "'UnconvertibleArea',$,#9007,", StringComparison.Ordinal);
        Assert.Contains($"'DefaultVolume',$,$,1000000000.{separator}", step);
        step = step.Insert(step.LastIndexOf("ENDSEC;", StringComparison.Ordinal), """
            #9001=IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.);
            #9002=IFCSIUNIT(*,.VOLUMEUNIT.,$,.CUBIC_METRE.);
            #9003=IFCDIMENSIONALEXPONENTS(3,0,0,0,0,0,0);
            #9004=IFCMEASUREWITHUNIT(IFCVOLUMEMEASURE(0.001),#9002);
            #9005=IFCCONVERSIONBASEDUNIT(#9003,.VOLUMEUNIT.,'litre',#9004);
            #9006=IFCDIMENSIONALEXPONENTS(2,0,0,0,0,0,0);
            #9007=IFCCONTEXTDEPENDENTUNIT(#9006,.AREAUNIT.,'local area');

            """);
        var model = IfcModel.Open(new StringReader(step));
        var imported = Assert.Single(Assert.Single(model.AllElements).QuantitySets);
        Assert.Equal(6, imported.GetArea("DefaultArea"));
        Assert.Equal(1, imported.GetVolume("DefaultVolume"));
        Assert.Equal(6, imported.GetArea("ExplicitArea"));
        Assert.Equal(1, imported.GetVolume("ExplicitVolume"));
        Assert.Null(imported.GetArea("UnconvertibleArea"));
        Assert.Contains(model.Validate().Issues, issue => issue.RuleId == "IFC_QUANTITY_IMPORT"
            && issue.Message.Contains("#9007", StringComparison.Ordinal));

        model.CalculateAllBaseQuantities();
        string saved = model.ToStepString();
        var parsed = StepReader.Read(new StringReader(saved));
        var assignment = parsed.Find(Assert.Single(parsed.OfType("IFCPROJECT")).GetRef(8))!;
        var units = assignment.GetRefList(0).Select(id => parsed.Find(id)!).ToArray();
        CheckUnitAndValues(".AREAUNIT.", ".SQUARE_METRE.", "IFCQUANTITYAREA", 6,
            "DefaultArea", "ExplicitArea", "TotalSurfaceArea");
        CheckUnitAndValues(".VOLUMEUNIT.", ".CUBIC_METRE.", "IFCQUANTITYVOLUME", 1,
            "DefaultVolume", "ExplicitVolume", "GrossVolume");

        var reopened = IfcModel.Open(new StringReader(saved));
        var sets = Assert.Single(reopened.AllElements).QuantitySets;
        Assert.Equal(2, sets.Count);
        var reopenedMeasured = Assert.Single(sets, q => q.Name == "Measured");
        Assert.Equal(6, reopenedMeasured.GetArea("DefaultArea"));
        Assert.Equal(1, reopenedMeasured.GetVolume("DefaultVolume"));
        Assert.Equal(6, reopenedMeasured.GetArea("ExplicitArea"));
        Assert.Equal(1, reopenedMeasured.GetVolume("ExplicitVolume"));
        Assert.Equal(1, Assert.Single(sets, q => q.Name != "Measured").GetVolume("GrossVolume"));

        void CheckUnitAndValues(string unitType, string unitName, string quantityType, double value, params string[] names)
        {
            var unit = Assert.Single(units, u => u.GetRaw(1) == unitType);
            Assert.Equal("IFCSIUNIT", unit.Type);
            Assert.Equal("$", unit.Arguments[2]);
            Assert.Equal(unitName, unit.GetRaw(3));
            foreach (string name in names)
            {
                var quantity = Assert.Single(parsed.OfType(quantityType), q => q.GetString(0) == name);
                Assert.Equal("$", quantity.Arguments[2]);
                Assert.Equal(value, quantity.GetReal(3)!.Value, 12);
                Assert.Equal(schema == IfcSchema.Ifc4 ? 5 : 4, quantity.Arguments.Count);
            }
        }
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ImportedQuantities_AssumeSiOnlyWhenNoDefaultIsDeclared(IfcSchema schema)
    {
        string step = CreateAreaQuantityStep(schema);
        var parsed = StepReader.Read(new StringReader(step));
        var areaUnit = Assert.Single(parsed.OfType("IFCSIUNIT"), u => u.GetRaw(1) == ".AREAUNIT.");
        var assignment = Assert.Single(parsed.OfType("IFCUNITASSIGNMENT"));
        string assignmentRecord = $"#{assignment.Id}=IFCUNITASSIGNMENT({assignment.RawArgs});";
        string areaRecord = $"#{areaUnit.Id}=IFCSIUNIT({areaUnit.RawArgs});";
        Assert.Contains(assignmentRecord, step);
        Assert.Contains(areaRecord, step);
        string WithUnits(string units) => step.Replace(assignmentRecord,
            $"#{assignment.Id}=IFCUNITASSIGNMENT(({units}));", StringComparison.Ordinal);
        string remaining = string.Join(',', assignment.GetRefList(0).Where(id => id != areaUnit.Id).Select(id => $"#{id}"));
        var noDefault = IfcModel.Open(new StringReader(WithUnits(remaining)));
        Assert.Equal(6000000, ReadArea(noDefault));
        Assert.Equal(6000000, ReadArea(Reopen(noDefault)));
        Assert.Empty(noDefault.QuantityImportWarnings);

        foreach (string separator in new[] { "", @"\N\" })
        {
            string contextDependent = step.Replace(areaRecord,
                $"#{areaUnit.Id}=IFCCONTEXTDEPENDENTUNIT(#9001,.AREAUNIT.{separator},'local area');", StringComparison.Ordinal);
            contextDependent = contextDependent.Insert(contextDependent.LastIndexOf("ENDSEC;", StringComparison.Ordinal),
                "#9001=IFCDIMENSIONALEXPONENTS(2,0,0,0,0,0,0);\n");
            AssertOmitted(contextDependent);
            AssertOmitted(step.Replace(areaRecord,
                $"#{areaUnit.Id}=IFCSIUNIT(*,.AREAUNIT.{separator},*,.SQUARE_METRE.);", StringComparison.Ordinal));
        }
        AssertOmitted(WithUnits($"{remaining},#9001"));
        AssertOmitted(WithUnits($"{remaining},#{areaUnit.Id},#{areaUnit.Id}"));
        AssertOmitted(step.Replace(assignmentRecord, "", StringComparison.Ordinal));
        foreach (string token in new[] { @"*\N\", @".INVALID.\N\" })
            AssertOmitted(step.Replace("'Area',$,$,", $"'Area',$,{token},", StringComparison.Ordinal));

        static void AssertOmitted(string input)
        {
            var imported = IfcModel.Open(new StringReader(input));
            Assert.Null(ReadArea(imported));
            Assert.Single(imported.Validate().Issues, issue => issue.RuleId == "IFC_QUANTITY_IMPORT");
            Assert.Null(ReadArea(Reopen(imported)));
        }
    }

    private static string CreateAreaQuantityStep(IfcSchema schema)
    {
        var source = IfcModel.Create("Area quantity", schema);
        var cube = source.AddExtrudedRectangle("Cube", 1000, 1000, 1000);
        var measured = new IfcQuantitySet("Measured");
        measured.AddArea("Area", 6000000);
        measured.AddCount("Count", 1);
        cube.QuantitySets.Add(measured);
        return source.ToStepString();
    }

    private static double? ReadArea(IfcModel model) =>
        Assert.Single(Assert.Single(model.AllElements).QuantitySets).GetArea("Area");

    private static IfcModel Reopen(IfcModel model)
    {
        using var reader = new StringReader(model.ToStepString());
        return IfcModel.Open(reader);
    }

    [Fact]
    public void QuantitySets_StepRoundtrip_PreservesAllQuantities()
    {
        var model = IfcModel.Create("Roundtrip QTO");
        var wall = model.AddExtrudedRectangle("Partition Wall", 3000, 150, 2700, ifcType: "IFCWALL");

        var customQto = new IfcQuantitySet("Qto_CustomQuantities", description: "Custom measurements");
        customQto.AddLength("CustomLength", 3000.0, "Measured length");
        customQto.AddArea("PaintArea", 16.2, "Two sides paint area");
        customQto.AddVolume("GrossVolume", 1.215);
        customQto.AddCount("BrickCount", 450);
        customQto.AddWeight("TotalWeight", 2850.0);
        wall.QuantitySets.Add(customQto);

        string tempPath = Path.Combine(Path.GetTempPath(), $"qto_test_{Guid.NewGuid():N}.ifc");
        try
        {
            model.Save(tempPath);

            var loaded = IfcModel.Open(tempPath);
            var loadedElem = Assert.Single(loaded.AllElements);
            var loadedQto = Assert.Single(loadedElem.QuantitySets, q => q.Name == "Qto_CustomQuantities");

            Assert.Equal("Custom measurements", loadedQto.Description);
            Assert.Equal(3000.0, loadedQto.GetLength("CustomLength"));
            Assert.Equal(16.2, loadedQto.GetArea("PaintArea"));
            Assert.Equal(1.215, loadedQto.GetVolume("GrossVolume"));
            Assert.Equal(450.0, loadedQto.GetCount("BrickCount"));
            Assert.Equal(2850.0, loadedQto.GetWeight("TotalWeight"));
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void Validator_NegativeQuantity_ReportsError()
    {
        var model = IfcModel.Create("Validation QTO");
        var wall = model.AddExtrudedRectangle("Wall", 3000, 200, 2500);

        var badQto = new IfcQuantitySet("Qto_Invalid");
        badQto.AddVolume("GrossVolume", -10.5);
        wall.QuantitySets.Add(badQto);

        var result = model.Validate();
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, i => i.RuleId == "IFC_QUANTITY_POSITIVE");
    }

    [Theory]
    [InlineData(IfcSchema.Ifc2x3)]
    [InlineData(IfcSchema.Ifc4)]
    public void ImportedQuantities_ApplyTheSameRoundingAfterScaling(IfcSchema schema)
    {
        string step = CreateAreaQuantityStep(schema);
        string milli = step.Replace("*,.AREAUNIT.,$,.SQUARE_METRE.", "*,.AREAUNIT.,.MILLI.,.SQUARE_METRE.", StringComparison.Ordinal);

        Check("2.E-324", "2.E-318", null);
        Check("1.E-322", "1.E-316", null);
        Check("4.9406564584124654E-324", "4.9406564584124654E-318", double.Epsilon);
        Check("0.E-324", "0.E-318", 0);
        Check("6.", "6000000.", 6);

        void Check(string siValue, string milliValue, double? expected)
        {
            foreach (var (input, value) in new[] { (step, siValue), (milli, milliValue) })
            {
                var imported = IfcModel.Open(new StringReader(input.Replace("'Area',$,$,6000000.",
                    $"'Area',$,$,{value}", StringComparison.Ordinal)));
                Assert.Equal(expected, ReadArea(imported));
                Assert.Equal(expected.HasValue ? 0 : 1, imported.QuantityImportWarnings.Count);
                Assert.Equal(expected, ReadArea(Reopen(imported)));
            }
        }
    }
}
