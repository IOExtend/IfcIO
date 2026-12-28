using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Model.Cost;
using IfcIO.Model.Sequence;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class Ifc4ScheduleAndCostWriterTests
{
    private static IfcModel Model()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc4);
        var wall = model.AddExtrudedRectangle("Wall", 4, 0.3, 3, ifcType: "IFCWALL");
        var schedule = model.AddWorkSchedule("Works");
        var build = schedule.AddTask("Build", "A", new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 2, 1, 16, 0, 0, DateTimeKind.Utc));
        build.AssignElement(wall);
        var pour = build.AddSubTask("Pour", "A.1", new DateTime(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 5, 16, 0, 0, DateTimeKind.Utc));
        pour.TaskType = IfcTaskType.Safety;
        pour.Time!.ActualStartDate = new DateTime(2026, 1, 3, 8, 0, 0, DateTimeKind.Utc);
        pour.Time.EarlyStartDate = new DateTime(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc);
        pour.Time.Completion = 0.5;
        var cure = schedule.AddTask("Cure", "B", new DateTime(2026, 2, 1, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 3, 1, 16, 0, 0, DateTimeKind.Utc));
        build.AddSuccessor(cure);

        var costs = model.AddCostSchedule("Costs", "EUR", IfcCostScheduleType.Estimate);
        var concrete = costs.AddCostItem("Concrete", "C1", 100, 5, "m3");
        concrete.AddCostValue(40, "EUR", "Labour", "Crew");
        concrete.AddSubItem("Rebar", "C1.1", 10, 2, "m3");
        costs.AddCostItem("Formwork", "C2");
        return model;
    }

    [Fact]
    public void Save_WritesScheduleAndCostEntitiesWithTheirIfc4Attributes()
    {
        using var reader = new StringReader(Model().ToStepString());
        var step = StepReader.Read(reader);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["IFCWORKSCHEDULE"] = 14,
            ["IFCTASK"] = 13,
            ["IFCTASKTIME"] = 20,
            ["IFCRELSEQUENCE"] = 9,
            ["IFCRELNESTS"] = 6,
            ["IFCCOSTSCHEDULE"] = 10,
            ["IFCCOSTITEM"] = 9,
            ["IFCCOSTVALUE"] = 10,
        };
        foreach (var entity in step.Entities.Values)
        {
            if (counts.TryGetValue(entity.Type, out int expected))
                Assert.True(expected == entity.Arguments.Count, $"#{entity.Id}={entity.Type} has {entity.Arguments.Count} attributes, IFC4 declares {expected}");
        }

        // IFCRELNESTING is not an IFC entity, and IFC4 lists IFCCOSTVALUE on an item
        Assert.DoesNotContain(step.Entities.Values, e => e.Type is "IFCRELNESTING" or "IFCAPPLIEDVALUE");
        Assert.Equal(2, step.Entities.Values.Count(e => e.Type == "IFCRELNESTS"));
        var schedule = Assert.Single(step.Entities.Values, e => e.Type == "IFCWORKSCHEDULE");
        Assert.Equal("'2026-01-01T08:00:00Z'", schedule.Arguments[11]);
        var costSchedule = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTSCHEDULE");
        Assert.Equal(".ESTIMATE.", costSchedule.Arguments[6]);
        var safety = Assert.Single(step.Entities.Values, e => e.Type == "IFCTASK" && e.GetString(2) == "Pour");
        Assert.Equal(".USERDEFINED.", safety.Arguments[12]);
        Assert.Equal("'SAFETY'", safety.Arguments[4]);
    }

    [Fact]
    public void SaveOpenSave_KeepsIfc4TaskAndScheduleTypesAndDurationType()
    {
        var original = ReadStep(Model().ToStepString());
        var schedule = Assert.Single(original.OfType("IFCWORKSCHEDULE"));
        var task = Assert.Single(original.OfType("IFCTASK"), t => t.GetString(2) == "Build");
        var time = original.Find(task.GetRef(11))!;
        foreach (string durationType in new[] { ".WORKTIME.", ".ELAPSEDTIME.", ".NOTDEFINED." })
        {
            string text = Model().ToStepString();
            // IDs are assigned in the same order on each save.
            text = ReplaceEntityArgument(text, schedule.Id, 13, ".PLANNED.");
            text = ReplaceEntityArgument(text, task.Id, 12, ".DISMANTLE.");
            text = ReplaceEntityArgument(text, time.Id, 3, durationType);
            text = ReplaceEntityArgument(text, time.Id, 4, "'P1D'");
            var saved = ReadStep(Open(text).ToStepString());
            Assert.Equal(".PLANNED.", Assert.Single(saved.OfType("IFCWORKSCHEDULE")).GetRaw(13));
            var written = Assert.Single(saved.OfType("IFCTASK"), t => t.GetString(2) == "Build");
            Assert.Equal(".DISMANTLE.", written.GetRaw(12));
            var writtenTime = saved.Find(written.GetRef(11))!;
            Assert.Equal((durationType, "P1D"), (writtenTime.GetRaw(3), writtenTime.GetString(4)));
        }
    }

    private static string ReplaceEntityArgument(string text, int id, int index, string value)
    {
        var entity = ReadStep(text).Find(id)!;
        string prefix = $"#{id}={entity.Type}(";
        int start = text.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length;
        int end = text.IndexOf(Environment.NewLine, start, StringComparison.Ordinal);
        return text[..start] + string.Join(',', entity.Arguments.Select((arg, i) => i == index ? value : arg)) + ");" + text[end..];
    }

    [Theory]
    [InlineData(2e-7, 2e-7)]
    [InlineData(0.1, 0.1)]
    [InlineData(0.0, null)]
    public void Save_WritesOnlyPositiveCompletionAtFullPrecision(double completion, double? serialized)
    {
        var model = Model();
        model.WorkSchedules[0].RootTasks[0].SubTasks[0].Time!.Completion = completion;
        var step = ReadStep(model.ToStepString());
        var task = Assert.Single(step.OfType("IFCTASK"), t => t.GetString(2) == "Pour");
        Assert.Equal(serialized, step.Find(task.GetRef(11))!.GetReal(19));
        Assert.Equal(serialized, Open(model.ToStepString()).WorkSchedules[0].RootTasks[0].SubTasks[0].Time!.Completion);
    }

    [Fact]
    public void SaveAndOpen_KeepTheTaskTreeAndCostItems()
    {
        using var reader = new StringReader(Model().ToStepString());
        var reopened = IfcModel.Open(reader);

        var schedule = Assert.Single(reopened.WorkSchedules);
        Assert.Equal(["Build", "Cure"], schedule.RootTasks.Select(t => t.Name));
        var build = schedule.RootTasks[0];
        Assert.Equal("Cure", Assert.Single(build.Successors).RelatedProcess.Name);
        Assert.Single(build.AssignedElements);
        var pour = Assert.Single(build.SubTasks);
        Assert.Equal(IfcTaskType.Safety, pour.TaskType);
        Assert.Equal(new DateTime(2026, 1, 3, 8, 0, 0, DateTimeKind.Utc), pour.Time!.ActualStartDate);
        Assert.Equal(new DateTime(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc), pour.Time.EarlyStartDate);
        Assert.Equal(0.5, pour.Time.Completion);

        var costs = Assert.Single(reopened.CostSchedules);
        Assert.Equal(IfcCostScheduleType.Estimate, costs.ScheduleType);
        Assert.Equal("EUR", costs.Currency);
        Assert.Equal(["Concrete", "Formwork"], costs.RootCostItems.Select(i => i.Name));
        var concrete = costs.RootCostItems[0];
        Assert.Equal(100, concrete.UnitRate);
        Assert.Equal(5, concrete.Quantity);
        Assert.Equal("m3", concrete.UnitBasis);
        Assert.Empty(concrete.CostValues); // Parent costs come from the children, not the unbilled local amount.
        Assert.Equal(20, concrete.TotalCost);
        var rebar = Assert.Single(concrete.SubCostItems);
        Assert.Equal(("C1.1", 10.0, 2.0), (rebar.CostCode, rebar.UnitRate!.Value, rebar.Quantity!.Value));
    }

    [Fact]
    public void AllTasksAndAllCostItems_ListRootsInTheirOwnOrder()
    {
        var model = Model();
        Assert.Equal(["Build", "Pour", "Cure"], model.WorkSchedules[0].AllTasks.Select(t => t.Name));
        Assert.Equal(["Concrete", "Rebar", "Formwork"], model.CostSchedules[0].AllCostItems.Select(i => i.Name));
    }

    [Fact]
    public void Open_ReadsCostValuesQuantitiesAndSubItemsAsIfc4WritesThem()
    {
        // As IfcOpenShell writes a cost schedule: PredefinedType before CostValues, IFCCOSTVALUE and IFCRELNESTS
        const string text = """
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION((''),'2;1');
            FILE_NAME('','',(''),(''),'','','');
            FILE_SCHEMA(('IFC4'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0000000000000000000001',$,'P',$,$,$,$,$,$);
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,$,$,.ESTIMATE.,$,$,'2026-12-27T12:51:19');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Concrete',$,$,'C1',$,(#23),(#24));
            #22=IFCRELASSIGNSTOCONTROL('0000000000000000000022',$,$,$,(#21),$,#20);
            #23=IFCCOSTVALUE('Material',$,IFCMONETARYMEASURE(120.),$,$,$,$,$,$,$);
            #24=IFCQUANTITYVOLUME('Volume',$,$,7.5,$);
            #25=IFCCOSTITEM('0000000000000000000025',$,'Rebar',$,$,'C1.1',$,$,$);
            #26=IFCRELNESTS('0000000000000000000026',$,$,$,#21,(#25));
            ENDSEC;
            END-ISO-10303-21;
            """;
        using var reader = new StringReader(text);
        var costs = Assert.Single(IfcModel.Open(reader).CostSchedules);
        Assert.Equal(IfcCostScheduleType.Estimate, costs.ScheduleType);
        var concrete = Assert.Single(costs.RootCostItems);
        // With quantities, IFC4 cost values are unit costs: 120 per unit for 7.5 units
        Assert.Equal(900, Assert.Single(concrete.CostValues).Amount);
        Assert.Equal(7.5, concrete.Quantity);
        Assert.Equal("Rebar", Assert.Single(concrete.SubCostItems).Name);
    }

    [Fact]
    public void Open_StillReadsCostItemsAsEarlierIfcIOExportsWroteThem()
    {
        const string text = """
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION((''),'2;1');
            FILE_NAME('','',(''),(''),'','','');
            FILE_SCHEMA(('IFC4'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0000000000000000000001',$,'P',$,$,$,$,$,$);
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,'USD',$,$,$,$,$,'2026-12-27T12:51:19Z',$,.BUDGET.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Concrete',$,$,'C1',(#23),(#24));
            #22=IFCRELASSIGNSTOCONTROL('0000000000000000000022',$,$,$,(#21),$,#20);
            #23=IFCAPPLIEDVALUE('UnitRate','m3',IFCMONETARYMEASURE(100.),$,$,$,'UnitRate',$,$,$);
            #24=IFCQUANTITYVOLUME('Quantity','m3',$,5.,$);
            #25=IFCCOSTITEM('0000000000000000000025',$,'Rebar',$,$,'C1.1',$,$);
            #26=IFCRELNESTING('0000000000000000000026',$,$,$,#21,(#25));
            ENDSEC;
            END-ISO-10303-21;
            """;
        using var reader = new StringReader(text);
        var costs = Assert.Single(IfcModel.Open(reader).CostSchedules);
        Assert.Equal(IfcCostScheduleType.Budget, costs.ScheduleType);
        var concrete = Assert.Single(costs.RootCostItems);
        Assert.Equal((100.0, 5.0, "m3"), (concrete.UnitRate!.Value, concrete.Quantity!.Value, concrete.UnitBasis));
        Assert.Equal("Rebar", Assert.Single(concrete.SubCostItems).Name);
    }

    private static string File(string data) => $"""
        ISO-10303-21;
        HEADER;
        FILE_DESCRIPTION((''),'2;1');
        FILE_NAME('','',(''),(''),'','','');
        FILE_SCHEMA(('IFC4'));
        ENDSEC;
        DATA;
        #1=IFCPROJECT('0000000000000000000001',$,'P',$,$,$,$,$,#2);
        {data}
        #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,$,$,.ESTIMATE.,$,$,'2026-12-27T12:51:19');
        #22=IFCRELASSIGNSTOCONTROL('0000000000000000000022',$,$,$,(#21),$,#20);
        ENDSEC;
        END-ISO-10303-21;
        """;

    private static IfcModel Open(string text)
    {
        using var reader = new StringReader(text);
        return IfcModel.Open(reader);
    }

    // A cost item's total as IFC4 defines it: the sum of its cost values, times the sum of its quantities if it has any
    private static Dictionary<string, double> Ifc4Totals(string text)
    {
        using var reader = new StringReader(text);
        var step = StepReader.Read(reader);
        static double Number(string raw) => double.Parse(raw[(raw.IndexOf('(') + 1)..raw.LastIndexOf(')')], System.Globalization.CultureInfo.InvariantCulture);
        var totals = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var item in step.Entities.Values.Where(e => e.Type == "IFCCOSTITEM"))
        {
            double values = item.GetRefList(7).Select(id => step.Find(id)!).Sum(v =>
                v.GetRef(2) is int measure ? Number(step.Find(measure)!.Arguments[0]) : Number(v.Arguments[2]));
            var quantities = item.GetRefList(8).Select(id => step.Find(id)!.GetReal(3)!.Value).ToList();
            totals.Add(item.GetString(2)!, quantities.Count > 0 ? values * quantities.Sum() : values);
        }
        return totals;
    }

    [Fact]
    public void SaveAndOpen_KeepEachCostItemTotalAsIfc4ComputesIt()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc4);
        var costs = model.AddCostSchedule("Costs", "EUR");
        var components = costs.AddCostItem("Components and quantity", quantity: 5, unitBasis: "m3");
        components.AddCostValue(100, "EUR", "Labour");
        components.AddCostValue(20, "EUR", "Material");
        var everything = costs.AddCostItem("Components, rate and quantity", unitRate: 7, quantity: 5, unitBasis: "m3");
        everything.AddCostValue(120, "EUR");
        costs.AddCostItem("Rate and quantity", unitRate: 100, quantity: 5, unitBasis: "m3");
        costs.AddCostItem("Rate only", unitRate: 100, unitBasis: "m3");
        costs.AddCostItem("Quantity only", quantity: 5, unitBasis: "m3");
        costs.AddCostItem("Components only").AddCostValue(40, "EUR");

        string text = model.ToStepString();
        var expected = costs.AllCostItems.ToDictionary(i => i.Name, i => i.TotalCost);
        Assert.Equal([120.0, 120.0, 500.0, 0.0, 0.0, 40.0], expected.Values);
        Assert.Equal(expected, Ifc4Totals(text));

        var reopened = Assert.Single(Open(text).CostSchedules);
        Assert.Equal(expected, reopened.AllCostItems.ToDictionary(i => i.Name, i => i.TotalCost));
        var item = reopened.AllCostItems.ToDictionary(i => i.Name);
        Assert.Equal((7.0, 5.0, "m3"), (item["Components, rate and quantity"].UnitRate!.Value, item["Components, rate and quantity"].Quantity!.Value, item["Components, rate and quantity"].UnitBasis));
        Assert.Equal((100.0, "m3"), (item["Rate only"].UnitRate!.Value, item["Rate only"].UnitBasis));
        Assert.Equal(5.0, item["Quantity only"].Quantity);
        Assert.Equal(["Labour", "Material"], item["Components and quantity"].CostValues.Select(v => v.Category));
        Assert.Equal(expected, Ifc4Totals(Open(text).ToStepString()));
    }

    [Fact]
    public void Save_WritesOneRollupInsteadOfBilledValuesOnAParent()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc4);
        var parent = model.AddCostSchedule("Budget", "EUR").AddCostItem("Parent", unitRate: 15, quantity: 3);
        parent.AddCostValue(91, "EUR");
        var intermediate = parent.AddSubItem("Intermediate");
        intermediate.AddSubItem("Child", unitRate: 10, quantity: 5);
        Assert.Equal(50, parent.TotalCost);
        AssertRollups(model.ToStepString(), "Parent", "Intermediate");
        Assert.Equal(50, Open(model.ToStepString()).CostSchedules[0].GetTotalCost());
    }

    [Fact]
    public void OpenAndSave_KeepsTheIfc4WildcardRollup()
    {
        var model = Open(File("""
            #21=IFCCOSTITEM('0000000000000000000021',$,'Parent',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE($,$,$,$,$,$,'*',$,$,$);
            #24=IFCCOSTITEM('0000000000000000000024',$,'Child',$,$,$,$,(#25),$);
            #25=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(50.),$,$,$,'Labour',$,$,$);
            #26=IFCRELNESTS('0000000000000000000026',$,$,$,#21,(#24));
            """));
        Assert.Empty(model.CostImportWarnings);
        Assert.Equal(50, model.CostSchedules[0].GetTotalCost());
        string saved = model.ToStepString();
        AssertRollups(saved, "Parent");
        Assert.Equal(50, Open(saved).CostSchedules[0].GetTotalCost());
        model.CostSchedules[0].RootCostItems[0].SubCostItems.Clear();
        AssertRollups(model.ToStepString(), "Parent");
    }

    private static void AssertRollups(string text, params string[] names)
    {
        var step = ReadStep(text);
        foreach (string name in names)
        {
            var item = Assert.Single(step.OfType("IFCCOSTITEM"), e => e.GetString(2) == name);
            Assert.Empty(item.GetRefList(8));
            var value = step.Find(Assert.Single(item.GetRefList(7)))!;
            Assert.Equal("*", value.GetString(6));
            Assert.Null(value.GetRaw(2));
        }
    }

    [Fact]
    public void Open_MultipliesCostValuesByTheTotalOfCompatibleQuantities()
    {
        var item = Assert.Single(Assert.Single(Open(File("""
            #21=IFCCOSTITEM('0000000000000000000021',$,'Floor',$,$,$,$,(#23),(#24,#25));
            #23=IFCCOSTVALUE('Finish',$,IFCMONETARYMEASURE(10.),$,$,$,$,$,$,$);
            #24=IFCQUANTITYAREA('Area A',$,$,2.,$);
            #25=IFCQUANTITYAREA('Area B',$,$,3.,$);
            """)).CostSchedules).RootCostItems);
        Assert.Equal(5, item.Quantity);
        Assert.Equal(50, item.TotalCost);
    }

    [Fact]
    public void SaveOpenSave_KeepsSmallCostQuantities()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc4);
        var schedule = model.AddCostSchedule("Costs", "EUR");
        schedule.AddCostItem("Small volume", unitRate: 100_000_000, quantity: 0.0000004, unitBasis: "m3");
        schedule.AddCostItem("Control volume", unitRate: 100_000_000, quantity: 0.001, unitBasis: "m3");
        string first = model.ToStepString();
        Assert.Equal([40.0, 100_000.0], Ifc4Totals(first).Values);
        var reopened = Open(first);
        Assert.Equal([0.0000004, 0.001], reopened.CostSchedules[0].RootCostItems.Select(i => i.Quantity!.Value));
        Assert.Equal(Ifc4Totals(first), Ifc4Totals(reopened.ToStepString()));
    }

    [Theory]
    [InlineData("IFCLENGTHMEASURE(1.),#5")]
    [InlineData("IFCLENGTHMEASURE(1000.),#4")]
    public void Open_ConvertsEachQuantityToTheCostBasisUnit(string basis)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#3,#4));
            #3=IFCMONETARYUNIT('EUR');
            #4=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #5=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Cable',$,$,$,$,(#23),(#24,#25));
            #23=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(100.),#26,$,$,'UnitRate',$,$,$);
            #24=IFCQUANTITYLENGTH('Project default',$,$,4000.,$);
            #25=IFCQUANTITYLENGTH('Explicit override',$,#5,1.,$);
            #26=IFCMEASUREWITHUNIT({basis});
            """));
        Assert.Empty(model.CostImportWarnings);
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal((5.0, "m", 100.0), (item.Quantity!.Value, item.UnitBasis, item.UnitRate!.Value));
        Assert.Equal(500, item.TotalCost);
        Assert.Equal(500, Ifc4Totals(model.ToStepString())["Cable"]);
        Assert.Equal(500, Open(model.ToStepString()).CostSchedules[0].GetTotalCost());
    }

    [Theory]
    [InlineData("AREA", "SQUARE_METRE", 2_000_000, 20.0)]
    [InlineData("VOLUME", "CUBIC_METRE", 2_000_000_000, 20.0)]
    public void Open_RaisesTheSiPrefixToThePowerOfTheCostDimension(string type, string unit, int amount, double total)
    {
        var model = Open(File(FormattableString.Invariant($"""
            #2=IFCUNITASSIGNMENT((#4));
            #4=IFCSIUNIT(*,.{type}UNIT.,.MILLI.,.{unit}.);
            #5=IFCSIUNIT(*,.{type}UNIT.,$,.{unit}.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Item',$,$,$,$,(#23),(#24));
            #23=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(10.),#26,$,$,$,$,$,$);
            #24=IFCQUANTITY{type}('Quantity',$,$,{amount}.,$);
            #26=IFCMEASUREWITHUNIT(IFC{type}MEASURE(1.),#5);
            """)));
        Assert.Empty(model.CostImportWarnings);
        Assert.Equal(total, Assert.Single(model.CostSchedules).GetTotalCost(), 10);
        Assert.Equal(total, Ifc4Totals(model.ToStepString())["Item"], 10);
    }

    [Theory]
    [InlineData("#5", "IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.)")]
    [InlineData("#5", "IFCCONTEXTDEPENDENTUNIT(#6,.LENGTHUNIT.,'roll')")]
    [InlineData("$", "IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.)")]
    public void Open_DiagnosesAQuantityWithNoConvertibleUnit(string quantityUnit, string unit)
    {
        var model = Open(File($"""
            #4=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5={unit};
            #6=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Cable',$,$,$,$,(#23),(#24));
            #23=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(100.),#26,$,$,$,$,$,$);
            #24=IFCQUANTITYLENGTH('Cable length',$,{quantityUnit},5000.,$);
            #26=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(1.),#4);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Empty(item.CostValues);
        Assert.Contains(model.CostImportWarnings, warning => warning.Contains("quantity units cannot be converted to the cost unit basis", StringComparison.Ordinal));
    }

    [Fact]
    public void Open_ReadsCostValuesGivenAsMeasuresWithAMonetaryUnit()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCMONETARYUNIT('USD');
            #4=IFCMONETARYUNIT('EUR');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Concrete',$,$,$,$,(#23,#24),$);
            #23=IFCCOSTVALUE('Material',$,#25,$,$,$,$,$,$,$);
            #24=IFCCOSTVALUE('Labour',$,IFCMONETARYMEASURE(30.),$,$,$,$,$,$,$);
            #25=IFCMEASUREWITHUNIT(IFCMONETARYMEASURE(120.),#4);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal([(120.0, "EUR"), (30.0, "USD")], item.CostValues.Select(v => (v.Amount, v.Currency)));
        // The two amounts have no total in one currency
        Assert.True(double.IsNaN(item.TotalCost));
        Assert.Contains("EUR, USD", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Open_ReportsACostValueWhoseAmountIsNotRead()
    {
        var model = Open(File("""
            #21=IFCCOSTITEM('0000000000000000000021',$,'Concrete',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('Table',$,#24,$,$,$,$,$,$,$);
            #24=IFCREFERENCE('Price list',$,$,$,$);
            """));
        Assert.Empty(Assert.Single(Assert.Single(model.CostSchedules).RootCostItems).CostValues);
        Assert.Contains("cost value #23 not imported", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(IfcCostScheduleType.Actual, ".USERDEFINED.", "'ACTUAL'")]
    [InlineData(IfcCostScheduleType.Estimate, ".ESTIMATE.", "$")]
    public void SaveAndOpen_KeepTheCostScheduleTypeAndCurrency(IfcCostScheduleType type, string predefined, string objectType)
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc4);
        model.AddCostSchedule("Costs", "EUR", type).AddCostItem("Concrete").AddCostValue(40, "EUR");
        string text = model.ToStepString();
        using (var reader = new StringReader(text))
        {
            var step = StepReader.Read(reader);
            var schedule = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTSCHEDULE");
            Assert.Equal((objectType, predefined), (schedule.Arguments[4], schedule.Arguments[6]));
            Assert.Contains(step.Entities.Values, e => e.Type == "IFCMONETARYUNIT" && e.GetString(0) == "EUR");
        }

        var costs = Assert.Single(Open(text).CostSchedules);
        Assert.Equal((type, "EUR"), (costs.ScheduleType, costs.Currency));
        Assert.Equal("EUR", Assert.Single(Assert.Single(costs.RootCostItems).CostValues).Currency);
    }

    [Fact]
    public void SaveOpenSave_KeepsSeparateScheduleAndRateCurrencies()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc4);
        model.AddCostSchedule("EUR budget", "EUR").AddCostItem("EUR rate", unitRate: 10, quantity: 2);
        var dollars = model.AddCostSchedule("USD budget", "USD");
        dollars.AddCostItem("USD rate", unitRate: 20, quantity: 2);
        dollars.AddCostItem("USD catalogue", unitRate: 30);
        model.AddCostSchedule("GBP budget", "GBP");

        var reopened = Open(model.ToStepString());
        Assert.Equal(["EUR", "USD", "GBP"], reopened.CostSchedules.Select(s => s.Currency));
        var second = ReadStep(reopened.ToStepString());
        var dollarItem = Assert.Single(second.OfType("IFCCOSTITEM"), e => e.GetString(2) == "USD rate");
        var value = second.Find(Assert.Single(dollarItem.GetRefList(7)))!;
        var measure = second.Find(value.GetRef(2))!;
        Assert.Equal("IFCMONETARYMEASURE(20.)", measure.GetRaw(0));
        Assert.Equal("USD", second.Find(measure.GetRef(1))!.GetString(0));
        var rateProperty = Assert.Single(second.OfType("IFCPROPERTYSINGLEVALUE"), e => e.GetString(0) == "UnitRate");
        Assert.Equal("USD", second.Find(rateProperty.GetRef(3))!.GetString(0));
    }

    [Fact]
    public void SaveOpenSave_DoesNotRetagAnExplicitRateWithTheProjectCurrency()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCMONETARYUNIT('EUR');
            #4=IFCMONETARYUNIT('USD');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Cable',$,$,$,$,(#23),(#26));
            #23=IFCCOSTVALUE('UnitRate',$,#25,$,$,$,$,$,$,$);
            #25=IFCMEASUREWITHUNIT(IFCMONETARYMEASURE(20.),#4);
            #26=IFCQUANTITYCOUNT('Count',$,$,2.,$);
            """));
        Assert.Equal("EUR", Assert.Single(model.CostSchedules).Currency);
        Assert.Equal(40, Assert.Single(model.CostSchedules[0].RootCostItems).TotalCost);
        var step = ReadStep(model.ToStepString());
        var value = Assert.Single(step.OfType("IFCCOSTVALUE"));
        Assert.Equal("USD", step.Find(step.Find(value.GetRef(2))?.GetRef(1))?.GetString(0));
    }

    [Fact]
    public void Open_DoesNotUseAnIfc4ScheduleObjectTypeAsCurrency()
    {
        var model = Open(File(string.Empty).Replace("'CS',$,$,$,.ESTIMATE.", "'CS',$,'Tender review',$,.USERDEFINED.", StringComparison.Ordinal));
        Assert.Equal("USD", Assert.Single(model.CostSchedules).Currency);
        var saved = Assert.Single(ReadStep(model.ToStepString()).OfType("IFCCOSTSCHEDULE"));
        Assert.Equal("Tender review", saved.GetString(4));
    }

    [Theory]
    [InlineData("SCHEDULEOFRATES")]
    [InlineData("PRICEDBILLOFQUANTITIES")]
    [InlineData("UNPRICEDBILLOFQUANTITIES")]
    public void SaveOpenSave_KeepsStandardCostScheduleClassifications(string type)
    {
        var model = Open(File(string.Empty).Replace(".ESTIMATE.", $".{type}.", StringComparison.Ordinal));
        Assert.Equal(type, Assert.Single(model.CostSchedules).ScheduleType.ToString().ToUpperInvariant());
        var saved = Assert.Single(ReadStep(model.ToStepString()).OfType("IFCCOSTSCHEDULE"));
        Assert.Equal($".{type}.", saved.GetRaw(6));
    }

    [Theory]
    [InlineData("ADD", "USD", null)]
    [InlineData("SUBTRACT", "USD", null)]
    [InlineData("ADD", "EUR", 30.0)]
    [InlineData("SUBTRACT", "EUR", -10.0)]
    public void Open_RequiresCompatibleCurrenciesInAdditionAndSubtraction(string op, string currency, double? expected)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCMONETARYUNIT('EUR');
            #4=IFCMONETARYUNIT('{currency}');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Estimate',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE($,$,$,$,$,$,$,$,.{op}.,(#24,#25));
            #24=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(10.),$,$,$,$,$,$,$);
            #25=IFCCOSTVALUE($,$,#26,$,$,$,$,$,$,$);
            #26=IFCMEASUREWITHUNIT(IFCMONETARYMEASURE(20.),#4);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        if (expected is double amount)
        {
            var value = Assert.Single(item.CostValues);
            Assert.Equal((amount, "EUR"), (value.Amount, value.Currency));
            Assert.Empty(model.CostImportWarnings);
        }
        else
        {
            Assert.Empty(item.CostValues);
            Assert.Contains("currenc", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
            Assert.Empty(ReadStep(model.ToStepString()).OfType("IFCCOSTVALUE"));
        }
    }

    [Fact]
    public void Open_TakesTheCurrencyFromTheProjectMonetaryUnit()
    {
        var costs = Assert.Single(Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCMONETARYUNIT('EUR');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Concrete',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('Material',$,IFCMONETARYMEASURE(10.),$,$,$,$,$,$,$);
            """)).CostSchedules);
        Assert.Equal("EUR", costs.Currency);
        Assert.Equal("EUR", Assert.Single(Assert.Single(costs.RootCostItems).CostValues).Currency);
    }

    [Theory]
    [InlineData(IfcTaskType.UserDefined, "'USERDEFINED'")]
    [InlineData(IfcTaskType.Safety, "'SAFETY'")]
    public void SaveAndOpen_NameAUserDefinedTaskType(IfcTaskType type, string objectType)
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc4);
        model.AddWorkSchedule("Works").AddTask("Task", "A").TaskType = type;
        string text = model.ToStepString();
        using (var reader = new StringReader(text))
        {
            var task = Assert.Single(StepReader.Read(reader).Entities.Values, e => e.Type == "IFCTASK");
            Assert.Equal((objectType, ".USERDEFINED."), (task.Arguments[4], task.Arguments[12]));
        }
        Assert.Equal(type, Assert.Single(Assert.Single(Open(text).WorkSchedules).RootTasks).TaskType);
    }

    [Fact]
    public void Save_WritesLocalTimesInUtcAndUnspecifiedTimesWithoutAZone()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc4);
        var schedule = model.AddWorkSchedule("Works");
        var utc = new DateTime(2026, 1, 1, 5, 0, 0, DateTimeKind.Utc);
        var local = new DateTime(2026, 1, 1, 4, 0, 0, DateTimeKind.Utc).ToLocalTime();
        var unspecified = new DateTime(2026, 1, 2, 7, 0, 0, DateTimeKind.Unspecified);
        schedule.AddTask("Later", "A", utc, utc.AddHours(8));
        var early = schedule.AddTask("Earlier", "B", local, utc.AddHours(8));
        early.Time!.EarlyStartDate = local;
        schedule.AddTask("Unspecified", "C", unspecified, unspecified.AddHours(8));

        string text = model.ToStepString();
        using (var reader = new StringReader(text))
        {
            var step = StepReader.Read(reader);
            Assert.Equal("'2026-01-01T04:00:00Z'", Assert.Single(step.Entities.Values, e => e.Type == "IFCWORKSCHEDULE").Arguments[11]);
            Assert.Contains(step.Entities.Values, e => e.Type == "IFCTASKTIME" && e.Arguments[7] == "'2026-01-01T04:00:00Z'");
            Assert.Contains(step.Entities.Values, e => e.Type == "IFCTASKTIME" && e.Arguments[5] == "'2026-01-02T07:00:00'");
        }

        var tasks = Assert.Single(Open(text).WorkSchedules).RootTasks.ToDictionary(t => t.Name);
        Assert.Equal(local.ToUniversalTime(), tasks["Earlier"].Time!.EarlyStartDate);
        Assert.Equal(DateTimeKind.Utc, tasks["Earlier"].Time!.EarlyStartDate!.Value.Kind);
        Assert.Equal((unspecified, DateTimeKind.Unspecified), (tasks["Unspecified"].Time!.PlannedStartDate!.Value, tasks["Unspecified"].Time!.PlannedStartDate!.Value.Kind));
    }

    private static StepFile ReadStep(string text)
    {
        using var reader = new StringReader(text);
        return StepReader.Read(reader);
    }

    [Fact]
    public void Save_DeclaresOnlyRootTasksOnTheProject()
    {
        var step = ReadStep(Model().ToStepString());
        var tasks = step.OfType("IFCTASK").ToDictionary(t => t.GetString(2)!, t => t.Id);
        var schedule = Assert.Single(step.OfType("IFCWORKSCHEDULE"));
        var assignment = Assert.Single(step.OfType("IFCRELASSIGNSTOCONTROL"), r => r.GetRef(6) == schedule.Id);
        Assert.Equal([tasks["Build"], tasks["Cure"]], assignment.GetRefList(4));
        var declaration = Assert.Single(step.OfType("IFCRELDECLARES"), r => r.GetRefList(5).Contains(tasks["Build"]));
        Assert.Equal(Assert.Single(step.OfType("IFCPROJECT")).Id, declaration.GetRef(4));
        Assert.Equal(assignment.GetRefList(4), declaration.GetRefList(5));
        var nesting = Assert.Single(step.OfType("IFCRELNESTS"), r => r.GetRef(4) == tasks["Build"]);
        Assert.Equal([tasks["Pour"]], nesting.GetRefList(5));
    }

    [Fact]
    public void SaveOpenSave_KeepsScheduleMetadata()
    {
        var model = Model();
        var date = new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        model.WorkSchedules[0].CreationDate = date;
        model.CostSchedules[0].Status = "APPROVED";
        model.CostSchedules[0].UpdateDate = date;
        var reopened = Open(model.ToStepString());
        Assert.Equal(date, Assert.Single(reopened.WorkSchedules).CreationDate);
        Assert.Equal(("APPROVED", date), (reopened.CostSchedules[0].Status, reopened.CostSchedules[0].UpdateDate));
        var second = ReadStep(reopened.ToStepString());
        Assert.Equal("'2021-02-03T04:05:06Z'", Assert.Single(second.OfType("IFCWORKSCHEDULE")).GetRaw(6));
        var cost = Assert.Single(second.OfType("IFCCOSTSCHEDULE"));
        Assert.Equal(("'APPROVED'", "'2021-02-03T04:05:06Z'"), (cost.GetRaw(7), cost.GetRaw(9)));
    }

    [Fact]
    public void Save_UsesNormalizedTaskEndpointsUnlessTheDurationIsExplicit()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc4);
        var schedule = model.AddWorkSchedule("Works");
        var utc = new DateTime(2026, 1, 1, 7, 0, 0, DateTimeKind.Utc);
        schedule.AddTask("Elapsed", start: utc.ToLocalTime(), finish: utc.AddHours(3));
        schedule.AddTask("Milestone", start: utc.ToLocalTime(), finish: utc);
        schedule.AddTask("Explicit", start: utc, finish: utc).Time!.ScheduleDuration = "PT2H";
        var step = ReadStep(model.ToStepString());
        var durations = step.OfType("IFCTASK").ToDictionary(t => t.GetString(2)!,
            t => (step.Find(t.GetRef(11))!.GetString(4), t.GetBool(9)));
        Assert.Equal(("PT3H", (bool?)false), durations["Elapsed"]);
        Assert.Equal(("PT0S", (bool?)true), durations["Milestone"]);
        Assert.Equal(("PT2H", (bool?)false), durations["Explicit"]);
    }

    [Fact]
    public void SaveOpenSave_KeepsTheTotalFloat()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc4);
        model.AddWorkSchedule("Works").TotalFloat = TimeSpan.FromHours(2);
        var reopened = Open(model.ToStepString());
        Assert.Equal(TimeSpan.FromHours(2), Assert.Single(reopened.WorkSchedules).TotalFloat);
        Assert.Contains("'PT2H'", reopened.ToStepString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Open_KeepsTheCostBreakdownATree()
    {
        var model = Open(File("""
            #21=IFCCOSTITEM('0000000000000000000021',$,'A',$,$,$,$,(#30),$);
            #23=IFCCOSTITEM('0000000000000000000023',$,'B',$,$,$,$,(#31),$);
            #24=IFCCOSTITEM('0000000000000000000024',$,'C',$,$,$,$,(#32),$);
            #25=IFCRELNESTS('0000000000000000000025',$,$,$,#21,(#23));
            #26=IFCRELNESTS('0000000000000000000026',$,$,$,#23,(#21,#24));
            #27=IFCRELNESTS('0000000000000000000027',$,$,$,#21,(#24));
            #30=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(1.),$,$,$,$,$,$,$);
            #31=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(2.),$,$,$,$,$,$,$);
            #32=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(4.),$,$,$,$,$,$,$);
            """));
        var costs = Assert.Single(model.CostSchedules);
        Assert.Equal(["A", "B", "C"], costs.AllCostItems.Select(i => i.Name));
        // Without a roll-up value, IFC4 bills each item's own values only
        Assert.Equal(1, costs.GetTotalCost());
        Assert.Equal(2, model.CostImportWarnings.Count);
    }

    [Theory]
    [InlineData("IFCQUANTITYCOUNT('Count',$,$,2.,$)", "IFCQUANTITYCOUNT", 2.0)]
    [InlineData("IFCQUANTITYLENGTH('Length',$,#3,2.,$)", "IFCQUANTITYLENGTH", 0.002)]
    public void SaveOpenSave_KeepsBothCategorizedRollupsAndExtendsEachByDirectQuantities(string quantity, string quantityType, double canonical)
    {
        var model = Open(File($"""
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Root',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE($,$,$,$,$,$,'Material',$,$,$);
            #24=IFCCOSTITEM('0000000000000000000024',$,'Summary',$,$,$,$,(#25,#26,#27),(#28));
            #25=IFCCOSTVALUE($,$,$,$,$,$,'Material',$,$,$);
            #26=IFCCOSTVALUE($,$,$,$,$,$,'Labour',$,$,$);
            #27=IFCCOSTVALUE('Local fee',$,IFCMONETARYMEASURE(5.),$,$,$,$,$,$,$);
            #28={quantity};
            #29=IFCCOSTITEM('0000000000000000000029',$,'Leaf',$,$,$,$,(#30,#31),$);
            #30=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(30.),$,$,$,'Material',$,$,$);
            #31=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(70.),$,$,$,'Labour',$,$,$);
            #32=IFCRELNESTS('0000000000000000000032',$,$,$,#21,(#24));
            #33=IFCRELNESTS('0000000000000000000033',$,$,$,#24,(#29));
            """));
        string saved = model.ToStepString();
        foreach (var current in new[] { model, Open(saved) })
        {
            Assert.Empty(current.CostImportWarnings);
            var root = Assert.Single(Assert.Single(current.CostSchedules).RootCostItems);
            Assert.Equal(60, root.TotalCost);
            var summaryItem = Assert.Single(root.SubCostItems);
            Assert.Equal(210, summaryItem.TotalCost);
            Assert.Equal(canonical, summaryItem.Quantity);
        }
        var step = Step(saved);
        var summary = Assert.Single(step.OfType("IFCCOSTITEM"), e => e.GetString(2) == "Summary");
        var writtenQuantity = step.Find(Assert.Single(summary.GetRefList(8)))!;
        Assert.Equal(quantityType, writtenQuantity.Type);
        Assert.Equal(2, writtenQuantity.GetReal(3));
        Assert.Equal(["Labour", "Material"], summary.GetRefList(7).Select(id => step.Find(id)!)
            .Where(v => v.GetRaw(2) is null).Select(v => v.GetString(6)).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("MULTIPLY", "#24,#25", 2.0)]
    [InlineData("MULTIPLY", "#25,#24", 2.0)]
    [InlineData("DIVIDE", "#25,#24", 200.0)]
    [InlineData("DIVIDE", "#24,#25", null)]
    [InlineData("ADD", "#24,#25", null)]
    public void Open_AppliedValueArithmeticDistinguishesRatiosFromMoney(string op, string operands, double? expected)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCMONETARYUNIT('EUR');
            #4=IFCMONETARYUNIT('USD');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Tax',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE($,$,$,$,$,$,$,$,.{op}.,({operands}));
            #24=IFCCOSTVALUE($,$,IFCRATIOMEASURE(0.1),$,$,$,$,$,$,$);
            #25=IFCCOSTVALUE($,$,#26,$,$,$,$,$,$,$);
            #26=IFCMEASUREWITHUNIT(IFCMONETARYMEASURE(20.),#4);
            """));
        foreach (var current in new[] { model, Open(model.ToStepString()) })
        {
            var item = Assert.Single(Assert.Single(current.CostSchedules).RootCostItems);
            if (expected is double amount)
            {
                var value = Assert.Single(item.CostValues);
                Assert.Equal((amount, "USD"), (value.Amount, value.Currency));
            }
            else Assert.Empty(item.CostValues);
        }
        if (!expected.HasValue) Assert.Contains("component", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
    }

    [Fact]
    public void SaveOpenSave_KeepsContextDependentCountRateBasis()
    {
        var model = Open(File("""
            #3=IFCCONTEXTDEPENDENTUNIT(#4,.USERDEFINED.,'carton');
            #4=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Rate',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(125.),#24,$,$,'UnitRate',$,$,$);
            #24=IFCMEASUREWITHUNIT(IFCCOUNTMEASURE(10.),#3);
            """).Replace(".ESTIMATE.", ".SCHEDULEOFRATES.", StringComparison.Ordinal));
        string text = model.ToStepString();
        var step = Step(text);
        var value = Assert.Single(step.OfType("IFCCOSTVALUE"));
        var basis = step.Find(value.GetRef(3))!;
        Assert.Equal("IFCCOUNTMEASURE(10.)", basis.GetRaw(0));
        Assert.Equal("carton", step.Find(basis.GetRef(1))!.GetString(2));
        Assert.Empty(Open(text).CostImportWarnings);
    }

    [Fact]
    public void Open_RollsUpOnlyTheSubItemValuesOfItsCategory()
    {
        var model = Open(File("""
            #21=IFCCOSTITEM('0000000000000000000021',$,'Parent',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE($,$,$,$,$,$,'Material',$,$,$);
            #24=IFCCOSTITEM('0000000000000000000024',$,'Child',$,$,$,$,(#25,#26),$);
            #25=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(30.),$,$,$,'Material',$,$,$);
            #26=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(70.),$,$,$,'Labour',$,$,$);
            #27=IFCRELNESTS('0000000000000000000027',$,$,$,#21,(#24));
            """));
        Assert.Empty(model.CostImportWarnings);
        Assert.Equal(30, Assert.Single(Assert.Single(model.CostSchedules).RootCostItems).TotalCost);

        string saved = model.ToStepString();
        var step = Step(saved);
        var parent = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTITEM" && e.GetString(2) == "Parent");
        Assert.Equal("Material", step.Find(Assert.Single(parent.GetRefList(7)))!.GetString(6));
        Assert.Equal(30, Assert.Single(Assert.Single(Open(saved).CostSchedules).RootCostItems).TotalCost);
    }

    [Fact]
    public void Open_ReportsARollUpOfAmountsInSeveralCurrencies()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCMONETARYUNIT('EUR');
            #4=IFCMONETARYUNIT('USD');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Parent',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE($,$,$,$,$,$,'*',$,$,$);
            #24=IFCCOSTITEM('0000000000000000000024',$,'Europe',$,$,$,$,(#25),$);
            #25=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(10.),$,$,$,$,$,$,$);
            #26=IFCCOSTITEM('0000000000000000000026',$,'America',$,$,$,$,(#27),$);
            #27=IFCCOSTVALUE($,$,#28,$,$,$,$,$,$,$);
            #28=IFCMEASUREWITHUNIT(IFCMONETARYMEASURE(20.),#4);
            #29=IFCRELNESTS('0000000000000000000029',$,$,$,#21,(#24,#26));
            """));
        Assert.Contains("#21: its roll-up sums amounts in EUR, USD", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
    }

    [Fact]
    public void SaveAndOpen_WriteTheRateOfAScheduleOfRatesAsACostValueWithItsBasis()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc4);
        model.AddCostSchedule("Rates", "EUR", IfcCostScheduleType.ScheduleOfRates).AddCostItem("Kerb", unitRate: 125, unitBasis: "m");
        string text = model.ToStepString();
        var step = Step(text);
        var item = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTITEM");
        var value = step.Find(Assert.Single(item.GetRefList(7)))!;
        Assert.Equal("IFCMONETARYMEASURE(125.)", value.Arguments[2]);
        var basis = step.Find(value.GetRef(3))!;
        Assert.Equal("IFCLENGTHMEASURE(1.)", basis.Arguments[0]);
        Assert.Equal(".METRE.", step.Find(basis.GetRef(1))!.Arguments[3]);
        Assert.Empty(item.GetRefList(8));

        var reopened = Assert.Single(Assert.Single(Open(text).CostSchedules).RootCostItems);
        Assert.Equal((125.0, "m", (double?)null), (reopened.UnitRate!.Value, reopened.UnitBasis, reopened.Quantity));
    }

    [Fact]
    public void SaveAndOpen_KeepTheUnitBasisOfAValueWithoutQuantities()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Kerb',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('Kerb',$,IFCMONETARYMEASURE(125.),#24,$,$,'Material',$,$,$);
            #24=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(1000.),#3);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        var value = Assert.Single(item.CostValues);
        Assert.Equal((125.0, "m"), (value.Amount, value.UnitBasis));

        var step = Step(model.ToStepString());
        var written = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
        var basis = step.Find(written.GetRef(3))!;
        Assert.Equal("IFCLENGTHMEASURE(1.)", basis.Arguments[0]);
        Assert.Equal((".LENGTHUNIT.", ".METRE."), (step.Find(basis.GetRef(1))!.Arguments[1], step.Find(basis.GetRef(1))!.Arguments[3]));
        Assert.Equal("$", step.Find(basis.GetRef(1))!.Arguments[2]);
    }

    [Theory]
    [InlineData(".ESTIMATE.")]
    [InlineData(".SCHEDULEOFRATES.")]
    public void SaveOpenSave_KeepsAStandardRateBeforeTheTakeoffIsKnown(string scheduleType)
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3,#4));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCMONETARYUNIT('USD');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Kerb',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('UnitRate','Supply only',IFCMONETARYMEASURE(100.),#24,$,$,'UnitRate',$,$,$);
            #24=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            """).Replace(".ESTIMATE.", scheduleType, StringComparison.Ordinal));
        for (int pass = 0; pass < 2; ++pass)
        {
            var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
            Assert.Equal((50.0, "m", (double?)null, 0.0), (item.UnitRate!.Value, item.UnitBasis, item.Quantity, item.TotalCost));
            Assert.Empty(model.CostImportWarnings);

            string text = model.ToStepString();
            var step = Step(text);
            var saved = Assert.Single(step.OfType("IFCCOSTITEM"));
            Assert.Empty(saved.GetRefList(8));
            var price = step.Find(Assert.Single(saved.GetRefList(7)))!;
            Assert.Equal(("UnitRate", "Supply only", "IFCMONETARYMEASURE(100.)", "UnitRate"),
                (price.GetString(0), price.GetString(1), price.GetRaw(2), price.GetString(6)));
            var basis = step.Find(price.GetRef(3))!;
            Assert.Equal("IFCLENGTHMEASURE(2.)", basis.GetRaw(0));
            Assert.Equal("*,.LENGTHUNIT.,$,.METRE.", step.Find(basis.GetRef(1))!.RawArgs);
            Assert.DoesNotContain(step.OfType("IFCPROPERTYSET"), set => set.GetString(2) == "IfcIO_CostItem");
            model = Open(text);
        }
    }

    [Fact]
    public void Open_ReportsALinePricedByAnotherCostItem()
    {
        var model = Open(File("""
            #21=IFCCOSTITEM('0000000000000000000021',$,'Kerb line',$,$,$,$,$,(#25));
            #25=IFCQUANTITYLENGTH('Length',$,$,4.,$);
            #30=IFCCOSTITEM('0000000000000000000030',$,'Kerb rate',$,$,$,$,(#31),$);
            #31=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(125.),$,$,$,$,$,$,$);
            #32=IFCRELASSIGNSTOCONTROL('0000000000000000000032',$,$,$,(#21),$,#30);
            """));
        Assert.Contains("IFCCOSTITEM #21: its price from cost item #30 through IFCRELASSIGNSTOCONTROL #32 not imported",
            Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
    }

    [Fact]
    public void SaveAndOpen_KeepFractionsOfASecond()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc4);
        var start = new DateTime(2026, 1, 1, 3, 4, 5, 100, DateTimeKind.Utc);
        var finish = new DateTime(2026, 1, 1, 3, 4, 5, 800, DateTimeKind.Utc);
        model.AddWorkSchedule("Works").AddTask("Pour", "A", start, finish);
        string text = model.ToStepString();
        var time = Assert.Single(Step(text).Entities.Values, e => e.Type == "IFCTASKTIME");
        Assert.Equal(("'2026-01-01T03:04:05.1Z'", "'2026-01-01T03:04:05.8Z'", "'PT0.7S'"), (time.Arguments[5], time.Arguments[6], time.Arguments[4]));
        Assert.Equal(".F.", Assert.Single(Step(text).Entities.Values, e => e.Type == "IFCTASK").Arguments[9]);
        var reopened = Assert.Single(Assert.Single(Open(text).WorkSchedules).RootTasks).Time!;
        Assert.Equal((start, finish), (reopened.PlannedStartDate!.Value, reopened.PlannedFinishDate!.Value));
    }

    [Fact]
    public void SaveOpenSave_WriteATaskInTwoSchedulesOnce()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc4);
        var task = model.AddWorkSchedule("Main").AddTask("Pour", "A", new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 1, 16, 0, 0, DateTimeKind.Utc));
        task.AddSubTask("Rebar", "A1");
        task.AddSuccessor(model.WorkSchedules[0].AddTask("Cure", "B"));
        model.AddWorkSchedule("Lookahead").RootTasks.Add(task);

        foreach (string text in new[] { model.ToStepString(), Open(model.ToStepString()).ToStepString() })
        {
            var step = Step(text);
            var pour = Assert.Single(step.Entities.Values, e => e.Type == "IFCTASK" && e.GetString(2) == "Pour");
            Assert.Equal(3, step.Entities.Values.Count(e => e.Type == "IFCTASK"));
            Assert.Single(step.Entities.Values, e => e.Type == "IFCRELDECLARES" && e.GetRefList(5).Contains(pour.Id));
            Assert.Single(step.Entities.Values, e => e.Type == "IFCRELNESTS" && e.GetRef(4) == pour.Id);
            Assert.Single(step.Entities.Values, e => e.Type == "IFCRELSEQUENCE");
            Assert.Equal(2, step.Entities.Values.Count(e => e.Type == "IFCRELASSIGNSTOCONTROL" && e.GetRefList(4).Contains(pour.Id)));
            var reopened = Open(text);
            Assert.Same(reopened.WorkSchedules[0].RootTasks[0], reopened.WorkSchedules[1].RootTasks[0]);
        }
    }

    // A rate set on an imported unpriced line bills it, as on a new item; one read from IfcIO's property set does not
    [Fact]
    public void SaveAndOpen_BillARateSetOnAnImportedUnpricedLine()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Kerb',$,$,$,$,$,(#24));
            #24=IFCQUANTITYLENGTH('Length',$,$,5.,$);
            """).Replace(".ESTIMATE.", ".UNPRICEDBILLOFQUANTITIES.", StringComparison.Ordinal));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal(0, item.TotalCost);
        item.UnitRate = 100;
        Assert.Equal(500, item.TotalCost);
        Assert.Equal(500, Assert.Single(Assert.Single(Open(model.ToStepString()).CostSchedules).RootCostItems).TotalCost);
    }

    // An item in a schedule of rates keeps its rate and basis whichever schedule is written first
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SaveAndOpen_KeepTheRateOfAnItemSharedWithAScheduleOfRates(bool estimateFirst)
    {
        string first = estimateFirst ? ".ESTIMATE." : ".SCHEDULEOFRATES.", second = estimateFirst ? ".SCHEDULEOFRATES." : ".ESTIMATE.";
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Kerb',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(125.),#24,$,$,'UnitRate',$,$,$);
            #24=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            #30=IFCCOSTSCHEDULE('0000000000000000000030',$,'First',$,$,$,{first},$,$,'2026-12-27T12:51:19');
            #31=IFCRELASSIGNSTOCONTROL('0000000000000000000031',$,$,$,(#21),$,#30);
            """).Replace("'CS',$,$,$,.ESTIMATE.", $"'CS',$,$,$,{second}", StringComparison.Ordinal));
        // The schedules are read, and written, in the order of the file
        Assert.Equal([estimateFirst ? IfcCostScheduleType.Estimate : IfcCostScheduleType.ScheduleOfRates,
            estimateFirst ? IfcCostScheduleType.ScheduleOfRates : IfcCostScheduleType.Estimate], model.CostSchedules.Select(c => c.ScheduleType));
        string text = model.ToStepString();
        var step = Step(text);
        var rate = Assert.Single(step.OfType("IFCCOSTVALUE"));
        Assert.Equal("IFCLENGTHMEASURE(2.)", step.Find(rate.GetRef(3))!.GetRaw(0));
        Assert.All(Open(text).CostSchedules, schedule =>
            Assert.Equal((62.5, "m"), (Assert.Single(schedule.RootCostItems).UnitRate!.Value, schedule.RootCostItems[0].UnitBasis)));
    }

    // The model has no dates for a value, so values limited to dates are reported and their dates kept on saving
    [Fact]
    public void SaveAndOpen_ReportAndKeepCostValuesLimitedToDates()
    {
        var model = Open(File("""
            #21=IFCCOSTITEM('0000000000000000000021',$,'Hire',$,$,$,$,(#23,#24),$);
            #23=IFCCOSTVALUE('January',$,IFCMONETARYMEASURE(10.),$,'2026-01-01','2026-01-31','Hire',$,$,$);
            #24=IFCCOSTVALUE('February',$,IFCMONETARYMEASURE(20.),$,'2026-02-01','2026-02-28','Hire',$,$,$);
            """));
        Assert.Equal(2, model.CostImportWarnings.Count(w => w.Contains("between dates", StringComparison.Ordinal)));
        var values = Step(model.ToStepString()).OfType("IFCCOSTVALUE").OrderBy(v => v.GetString(0), StringComparer.Ordinal).ToList();
        Assert.Equal([("2026-02-01", "2026-02-28"), ("2026-01-01", "2026-01-31")], values.Select(v => (v.GetString(4), v.GetString(5))));
        Assert.Empty(Open(File("""
            #21=IFCCOSTITEM('0000000000000000000021',$,'Hire',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('Any time',$,IFCMONETARYMEASURE(10.),$,$,$,'Hire',$,$,$);
            """)).CostImportWarnings);
    }

    [Theory]
    [InlineData("IFCCOUNTMEASURE(10.)")]
    [InlineData("IFCCOUNTMEASURE (10.)")]
    public void SaveOpenSave_KeepsAContextDependentCountBasisWhateverItsSpacing(string measure)
    {
        var model = Open(File($"""
            #3=IFCCONTEXTDEPENDENTUNIT(#4,.USERDEFINED.,'carton');
            #4=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Rate',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(125.),#24,$,$,'UnitRate',$,$,$);
            #24=IFCMEASUREWITHUNIT({measure},#3);
            """).Replace(".ESTIMATE.", ".SCHEDULEOFRATES.", StringComparison.Ordinal));
        Assert.Empty(model.CostImportWarnings);
        var step = Step(model.ToStepString());
        var value = Assert.Single(step.OfType("IFCCOSTVALUE"));
        var basis = step.Find(value.GetRef(3))!;
        Assert.Equal(("IFCCOUNTMEASURE(10.)", "carton"), (basis.GetRaw(0), step.Find(basis.GetRef(1))!.GetString(2)));
    }

    // A user-defined task keeps its ObjectType label; SAFETY is IfcIO's label for a safety task
    [Theory]
    [InlineData("'Installation'", ".USERDEFINED.", "Installation")]
    [InlineData("'Commissioning gate'", ".USERDEFINED.", "Commissioning gate")]
    [InlineData("'SAFETY'", ".USERDEFINED.", "SAFETY")]
    public void SaveAndOpen_KeepAUserDefinedTaskLabel(string objectType, string type, string label)
    {
        var model = Open(File($"""
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Works',$,$,$,'2026-04-01T07:00:00',$,$,$,$,'2026-04-02T08:00:00',$,.PLANNED.);
            #11=IFCTASK('0000000000000000000011',$,'Gate',$,{objectType},'A',$,$,$,.F.,$,$,.USERDEFINED.);
            #12=IFCRELASSIGNSTOCONTROL('0000000000000000000012',$,$,$,(#11),$,#10);
            """));
        var task = Assert.Single(Assert.Single(model.WorkSchedules).RootTasks);
        Assert.Equal(label == "SAFETY" ? IfcTaskType.Safety : IfcTaskType.UserDefined, task.TaskType);
        var written = Assert.Single(Step(model.ToStepString()).OfType("IFCTASK"));
        Assert.Equal((label, type), (written.GetString(4), written.GetRaw(12)));
    }

    // IsMilestone is required; a task without a time keeps the flag it was read with
    [Theory]
    [InlineData(".T.")]
    [InlineData(".F.")]
    public void SaveAndOpen_KeepTheMilestoneFlagOfATaskWithoutATime(string flag)
    {
        var model = Open(File($"""
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Works',$,$,$,'2026-04-01T07:00:00',$,$,$,$,'2026-04-02T08:00:00',$,.PLANNED.);
            #11=IFCTASK('0000000000000000000011',$,'Gate',$,$,'A',$,$,$,{flag},$,$,.CONSTRUCTION.);
            #12=IFCRELASSIGNSTOCONTROL('0000000000000000000012',$,$,$,(#11),$,#10);
            """));
        Assert.Equal(flag, Assert.Single(Step(model.ToStepString()).OfType("IFCTASK")).GetRaw(9));
    }

    [Theory]
    [InlineData(".F.", "2026-04-02T08:00:00")]
    [InlineData(".T.", "2026-04-02T08:00:00")]
    [InlineData(".F.", "2026-04-03T08:00:00")]
    public void SaveOpenSave_KeepsTheMilestoneFlagWithoutAStoredDuration(string flag, string finish)
    {
        var model = Open(File($"""
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Works',$,$,$,'2026-04-01T07:00:00',$,$,$,$,'2026-04-02T08:00:00',$,.PLANNED.);
            #11=IFCTASK('0000000000000000000011',$,'Gate',$,$,'A',$,$,$,{flag},$,#13,.CONSTRUCTION.);
            #12=IFCRELASSIGNSTOCONTROL('0000000000000000000012',$,$,$,(#11),$,#10);
            #13=IFCTASKTIME($,$,$,.ELAPSEDTIME.,$,'2026-04-02T08:00:00','{finish}',$,$,$,$,$,$,$,$,$,$,$,$,$);
            """));
        for (int pass = 0; pass < 2; ++pass)
        {
            string text = model.ToStepString();
            var step = Step(text);
            Assert.Equal(flag, Assert.Single(step.OfType("IFCTASK")).GetRaw(9));
            Assert.Null(Assert.Single(step.OfType("IFCTASKTIME")).GetString(4));
            model = Open(text);
        }
    }

    // Earlier IfcIO exports gave a schedule's currency in ObjectType and amounts without a unit when the project named
    // no monetary unit; those amounts are in the schedule's currency
    [Theory]
    [InlineData("EUR")]
    [InlineData("USD")]
    public void Open_ReadsAmountsOfEarlierIfcIOExportsInTheirScheduleCurrency(string currency)
    {
        string text = $"""
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION((''),'2;1');
            FILE_NAME('','',(''),(''),'','','');
            FILE_SCHEMA(('IFC4'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0000000000000000000001',$,'P',$,$,$,$,$,$);
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,'{currency}',$,$,$,$,$,'2026-12-27T12:51:19Z',$,.BUDGET.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Rebar',$,$,'C1',(#23),$);
            #22=IFCRELASSIGNSTOCONTROL('0000000000000000000022',$,$,$,(#21,#25),$,#20);
            #23=IFCAPPLIEDVALUE('Steel',$,IFCMONETARYMEASURE(120.),$,$,$,'Material',$,$,$);
            #25=IFCCOSTITEM('0000000000000000000025',$,'Concrete',$,$,'C2',(#26),(#27));
            #26=IFCAPPLIEDVALUE('UnitRate','m3',IFCMONETARYMEASURE(100.),$,$,$,'UnitRate',$,$,$);
            #27=IFCQUANTITYVOLUME('Quantity','m3',$,5.,$);
            ENDSEC;
            END-ISO-10303-21;
            """;
        var model = Open(text);
        var schedule = Assert.Single(model.CostSchedules);
        Assert.Equal(currency, schedule.Currency);
        Assert.Equal(currency, Assert.Single(schedule.RootCostItems[0].CostValues).Currency);
        Assert.Equal(620, schedule.GetTotalCost());
        Assert.Empty(model.CostImportWarnings);
        var reopened = Assert.Single(Open(model.ToStepString()).CostSchedules);
        Assert.Equal((620.0, currency), (reopened.GetTotalCost(), reopened.RootCostItems[0].CostValues[0].Currency));
    }

    private static StepFile Step(string text)
    {
        using var reader = new StringReader(text);
        return StepReader.Read(reader);
    }

    [Theory]
    [InlineData("tomorrow")]
    [InlineData("P1DT")]
    [InlineData("PT")]
    [InlineData(" PT2H ")]
    public void Save_RejectsInvalidIfcTaskDuration(string duration)
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc4);
        model.AddWorkSchedule("Works").AddTask("Build").Time = new IfcTaskTime { ScheduleDuration = duration };
        Assert.Contains("Build", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("PT0.00000001S", false)]
    [InlineData("PT0S", true)]
    [InlineData("-P0Y0M0DT0H0M0.000000000S", true)]
    [InlineData("P1000000000000000000000Y", false)]
    public void SaveOpenSave_DeterminesMilestoneFromTheExactDuration(string duration, bool milestone)
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc4);
        model.AddWorkSchedule("Works").AddTask("Build").Time = new IfcTaskTime { ScheduleDuration = duration };
        for (int pass = 0; pass < 2; pass++)
        {
            string text = model.ToStepString();
            var step = Step(text);
            Assert.Equal(milestone, Assert.Single(step.OfType("IFCTASK")).GetBool(9));
            Assert.Equal(duration, Assert.Single(step.OfType("IFCTASKTIME")).GetString(4));
            model = Open(text);
            Assert.Equal(milestone, Assert.Single(Assert.Single(model.WorkSchedules).RootTasks).Time!.IsMilestone);
        }
    }

    [Theory]
    [InlineData("'Owner must elect it'", "Owner must elect it")]
    [InlineData("$", null)]
    public void SaveOpenSave_KeepsAConditionOnAnAppliedRate(string token, string? condition)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCMONETARYUNIT('USD');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Option',$,$,$,$,(#23),(#24));
            #23=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(60.),$,$,$,'UnitRate',{token},$,$);
            #24=IFCQUANTITYCOUNT('Count',$,$,2.,$);
            """));
        for (int pass = 0; pass < 2; pass++)
        {
            var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
            Assert.Equal(120, item.TotalCost);
            if (condition is null)
            {
                Assert.Empty(model.CostImportWarnings);
                Assert.Equal(60, item.UnitRate);
            }
            else
            {
                Assert.Contains("condition", Assert.Single(model.CostImportWarnings), StringComparison.OrdinalIgnoreCase);
                Assert.Null(item.UnitRate);
                Assert.Equal(120, Assert.Single(item.CostValues).Amount);
            }
            string saved = model.ToStepString();
            Assert.Equal(condition, Assert.Single(Step(saved).OfType("IFCCOSTVALUE")).GetString(7));
            model = Open(saved);
        }
    }

    [Theory]
    [InlineData("'2026-02-01'", "$", "$", true)]
    [InlineData("$", "'2026-03-01'", "$", true)]
    [InlineData("$", "$", "'Owner must elect it'", true)]
    [InlineData("$", "$", "$", false)]
    public void Save_DoesNotFlattenQualifiedCostComponents(string start, string end, string condition, bool qualified)
    {
        var model = Open(File($"""
            #21=IFCCOSTITEM('0000000000000000000021',$,'Estimate',$,$,$,$,(#23,#27),$);
            #23=IFCCOSTVALUE('Expression',$,$,$,$,$,$,$,.ADD.,(#24,#25));
            #24=IFCCOSTVALUE('Base',$,IFCMONETARYMEASURE(100.),$,$,$,$,$,$,$);
            #25=IFCCOSTVALUE('Subtotal',$,$,$,$,$,$,$,.ADD.,(#26,#28));
            #26=IFCCOSTVALUE('Option',$,IFCMONETARYMEASURE(20.),$,{start},{end},$,{condition},$,$);
            #27=IFCCOSTVALUE('Other fee',$,IFCMONETARYMEASURE(5.),$,$,$,$,$,$,$);
            #28=IFCCOSTVALUE('Allowance',$,IFCMONETARYMEASURE(1.),$,$,$,$,$,$,$);
            """));
        if (qualified)
            Assert.Contains("component #26", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
        else
            Assert.Empty(model.CostImportWarnings);
        double expected = qualified ? 5 : 126;
        Assert.Equal(expected, Assert.Single(model.CostSchedules).GetTotalCost());
        string saved = model.ToStepString();
        Assert.Equal(qualified ? 1 : 2, Step(saved).OfType("IFCCOSTVALUE").Count());
        Assert.Equal(expected, Assert.Single(Open(saved).CostSchedules).GetTotalCost());
    }

    [Fact]
    public void SaveAndOpen_BillAParentsOwnValuesBesideItsRollUp()
    {
        var model = Open(File("""
            #21=IFCCOSTITEM('0000000000000000000021',$,'Summary',$,$,$,$,(#23,#28),$);
            #23=IFCCOSTVALUE($,$,$,$,$,$,'*',$,$,$);
            #28=IFCCOSTVALUE('Fee',$,IFCMONETARYMEASURE(20.),$,$,$,$,$,$,$);
            #24=IFCCOSTITEM('0000000000000000000024',$,'Child',$,$,$,$,(#25),$);
            #25=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(50.),$,$,$,$,$,$,$);
            #26=IFCRELNESTS('0000000000000000000026',$,$,$,#21,(#24));
            """));
        Assert.Empty(model.CostImportWarnings);
        Assert.Equal(70, Assert.Single(Assert.Single(model.CostSchedules).RootCostItems).TotalCost);
        var reopened = Assert.Single(Assert.Single(Open(model.ToStepString()).CostSchedules).RootCostItems);
        Assert.Equal((70.0, "Fee"), (reopened.TotalCost, Assert.Single(reopened.CostValues).Name));
    }

    [Theory]
    [InlineData("*", 80, 70, true)]
    [InlineData("Material", 50, 50, false)]
    [InlineData("Material", 80, 50, true)]
    public void Open_RecalculatesCachedRollupsFromTheNestedItems(string category, int cached, int subtotal, bool stale)
    {
        var model = Open(File(FormattableString.Invariant($"""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCMONETARYUNIT('USD');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Summary',$,$,$,$,(#23),(#27));
            #23=IFCCOSTVALUE($,$,IFCMONETARYMEASURE({cached}.),$,$,$,'{category}',$,$,$);
            #24=IFCCOSTITEM('0000000000000000000024',$,'Child',$,$,$,$,(#25,#28),$);
            #25=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(50.),$,$,$,'Material',$,$,$);
            #26=IFCRELNESTS('0000000000000000000026',$,$,$,#21,(#24));
            #27=IFCQUANTITYCOUNT('Count',$,$,2.,$);
            #28=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(20.),$,$,$,'Labour',$,$,$);
            """)));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal(subtotal * 2, item.TotalCost);
        Assert.Empty(item.CostValues);
        Assert.Equal(70, Assert.Single(item.SubCostItems).TotalCost);
        if (stale)
            Assert.Contains("cached", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
        else
            Assert.Empty(model.CostImportWarnings);
        var reopened = Open(model.ToStepString());
        Assert.Equal(subtotal * 2, Assert.Single(reopened.CostSchedules).GetTotalCost());
        Assert.Empty(reopened.CostImportWarnings);
    }

    [Fact]
    public void Open_BillsAParentPricedForItsQuantityBesideAnUnpricedSubItem()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.VOLUMEUNIT.,$,.CUBIC_METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Concrete',$,$,$,$,(#23),(#27));
            #23=IFCCOSTVALUE('Concrete',$,IFCMONETARYMEASURE(120.),$,$,$,$,$,$,$);
            #27=IFCQUANTITYVOLUME('Volume',$,$,7.5,$);
            #24=IFCCOSTITEM('0000000000000000000024',$,'Formwork',$,$,$,$,$,$);
            #26=IFCRELNESTS('0000000000000000000026',$,$,$,#21,(#24));
            """));
        var concrete = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal(900, concrete.TotalCost);
        Assert.Equal(900, Assert.Single(Assert.Single(Open(model.ToStepString()).CostSchedules).RootCostItems).TotalCost);
    }

    [Fact]
    public void Open_RollsUpACategoryOnlyThroughSubItemsThatRollItUp()
    {
        var model = Open(File("""
            #21=IFCCOSTITEM('0000000000000000000021',$,'Material',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE($,$,$,$,$,$,'Material',$,$,$);
            #24=IFCCOSTITEM('0000000000000000000024',$,'Labour',$,$,$,$,(#25),$);
            #25=IFCCOSTVALUE($,$,$,$,$,$,'Labour',$,$,$);
            #27=IFCCOSTITEM('0000000000000000000027',$,'Leaf',$,$,$,$,(#28,#29),$);
            #28=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(30.),$,$,$,'Material',$,$,$);
            #29=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(70.),$,$,$,'Labour',$,$,$);
            #31=IFCRELNESTS('0000000000000000000031',$,$,$,#21,(#24));
            #32=IFCRELNESTS('0000000000000000000032',$,$,$,#24,(#27));
            """));
        var material = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal((0.0, 70.0), (material.TotalCost, material.SubCostItems[0].TotalCost));
    }

    [Fact]
    public void Open_KeepsAValueOfAnotherProgramNamedUnitRateAsAValue()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Kerb',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(125.),#24,$,$,$,$,$,$);
            #24=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Null(item.UnitRate);
        Assert.Equal((125.0, "m"), (Assert.Single(item.CostValues).Amount, item.CostValues[0].UnitBasis));
        Assert.Equal(125, Assert.Single(Assert.Single(Open(model.ToStepString()).CostSchedules).RootCostItems).TotalCost);
    }

    [Fact]
    public void Open_KeepsARateThatOverflowsPerUnitAsTheAmountForItsBasis()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Kerb',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(1.E+308),#24,$,$,'UnitRate',$,$,$);
            #24=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(0.125),#3);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Null(item.UnitRate);
        Assert.Equal(1e308, Assert.Single(item.CostValues).Amount);
        string saved = model.ToStepString();
        Assert.DoesNotContain("Infinity", saved, StringComparison.Ordinal);
        Assert.Contains("IFCLENGTHMEASURE(0.125)", saved, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("1.E+308", "0.25", "0.5", 5e307, null)]
    [InlineData("100.", "0.25", "0.5", 50.0, 200.0)]
    [InlineData("1.E-308", "1.E+308", "1.E+308", 1e-308, null)]
    public void SaveAndOpen_ExtendThePriceEvenWhenItsUnitRateCannotBeProjected(
        string price, string quantity, string basis, double expected, double? rate)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Kerb',$,$,$,$,(#23),(#25));
            #23=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE({price}),#24,$,$,'UnitRate',$,$,$);
            #24=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE({basis}),#3);
            #25=IFCQUANTITYLENGTH('Length',$,#3,{quantity},$);
            """));
        foreach (var current in new[] { model, Open(model.ToStepString()) })
        {
            var item = Assert.Single(Assert.Single(current.CostSchedules).RootCostItems);
            Assert.Equal(expected, item.TotalCost);
            Assert.Equal(rate, item.UnitRate);
            Assert.Empty(current.CostImportWarnings);
        }
    }

    [Theory]
    [InlineData(".MILLI.", ".MILLI.", "1.E-323", "1.E-323", false, 100.0)]
    [InlineData(".MILLI.", "$", "1.5E-323", "1.E-323", false, 0.15)]
    [InlineData(".MILLI.", "$", "1.E-323", "1.E-323", true, 100.1)]
    [InlineData(".MILLI.", ".MILLI.", "1.E-323", "1.E-323", true, 100100.0)]
    [InlineData(".MILLI.", ".MILLI.", "1.E-320", "1.E-320", false, 100.0)]
    [InlineData("$", "$", "1.E-323", "1.E-323", false, 100.0)]
    [InlineData("$", "$", "1.E-326", "1.E-326", false, 100.0)]
    public void SaveOpenSave_ExtendsAndKeepsTinyCostQuantities(
        string prefix, string basisPrefix, string quantity, string basis, bool mixedUnits, double expected)
    {
        string extra = mixedUnits ? "#26=IFCQUANTITYLENGTH('Other length',$,#6,1.E-323,$);" : "";
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#3,#4));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,{prefix},.METRE.);
            #4=IFCMONETARYUNIT('USD');
            #5=IFCSIUNIT(*,.LENGTHUNIT.,{basisPrefix},.METRE.);
            #6=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Length',$,$,$,$,(#23),(#25{(mixedUnits ? ",#26" : "")}));
            #23=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(100.),#24,$,$,'UnitRate',$,$,$);
            #24=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE({basis}),#5);
            #25=IFCQUANTITYLENGTH('Length',$,$,{quantity},$);
            {extra}
            """));
        for (int pass = 0; pass < 2; ++pass)
        {
            var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
            Assert.InRange(item.TotalCost, expected * (1 - 1e-14), expected * (1 + 1e-14));
            Assert.Empty(model.CostImportWarnings);
            string text = model.ToStepString();
            var step = Step(text);
            var quantities = step.OfType("IFCQUANTITYLENGTH").ToArray();
            Assert.Equal(mixedUnits ? 2 : 1, quantities.Length);
            var retained = Assert.Single(quantities, q => q.GetString(0) == "Length");
            Assert.Equal(quantity, retained.GetRaw(3));
            Assert.Equal(prefix == "$" ? null : prefix, step.Find(retained.GetRef(2))?.GetRaw(2));
            model = Open(text);
        }
    }

    [Theory]
    [InlineData("$", 0.0, "")]
    [InlineData("(#23)", 100.0, "")]
    [InlineData("(#23)", 100.0, @"\N\")]
    public void SaveOpenSave_PreservesTinyQuantitiesInConversionUnits(string values, double expected, string separator)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #5=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(1.E-308),#3);
            #6=IFCCONVERSIONBASEDUNIT(#4{separator},.LENGTHUNIT.,'Tiny unit',#5);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Length',$,$,$,$,{values},(#25));
            #23=IFCCOSTVALUE('Price',$,IFCMONETARYMEASURE(100.),#24,$,$,$,$,$,$);
            #24=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(1.E-20),#6);
            #25=IFCQUANTITYLENGTH('Length',$,#6,1.E-20,$);
            """));
        for (int pass = 0; pass < 2; ++pass)
        {
            Assert.Equal(expected, Assert.Single(model.CostSchedules).GetTotalCost());
            Assert.Empty(model.CostImportWarnings);
            string text = model.ToStepString();
            var step = Step(text);
            var quantity = Assert.Single(step.OfType("IFCQUANTITYLENGTH"));
            Assert.Equal("1.E-20", quantity.GetRaw(3));
            var unit = step.Find(quantity.GetRef(2))!;
            Assert.Equal(("IFCCONVERSIONBASEDUNIT", "Tiny unit"), (unit.Type, unit.GetString(2)));
            Assert.Equal("1,0,0,0,0,0,0", step.Find(unit.GetRef(0))!.RawArgs);
            var factor = step.Find(unit.GetRef(3))!;
            Assert.Equal("IFCLENGTHMEASURE(1.E-308)", factor.GetRaw(0));
            Assert.Equal(".METRE.", step.Find(factor.GetRef(1))?.GetRaw(3));
            model = Open(text);
        }
    }

    [Fact]
    public void SaveOpenSave_KeepsALocalPriceOnATinyRollupQuantity()
    {
        var model = Open(File("""
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Summary',$,$,$,$,(#23,#24),(#27));
            #23=IFCCOSTVALUE($,$,$,$,$,$,'*',$,$,$);
            #24=IFCCOSTVALUE('Price',$,IFCMONETARYMEASURE(100.),#26,$,$,'Material',$,$,$);
            #25=IFCCOSTITEM('0000000000000000000025',$,'Child',$,$,$,$,$,$);
            #26=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(1.E-323),#3);
            #27=IFCQUANTITYLENGTH('Length',$,#3,1.E-323,$);
            #28=IFCRELNESTS('0000000000000000000028',$,$,$,#21,(#25));
            """));
        for (int pass = 0; pass < 2; ++pass)
        {
            Assert.Equal(100, Assert.Single(model.CostSchedules).GetTotalCost());
            Assert.Empty(model.CostImportWarnings);
            string text = model.ToStepString();
            var step = Step(text);
            var value = Assert.Single(step.OfType("IFCCOSTVALUE"), v => v.GetString(6) == "Material");
            Assert.Equal("IFCMONETARYMEASURE(100.)", value.GetRaw(2));
            var basis = step.Find(value.GetRef(3))!;
            Assert.Equal("IFCLENGTHMEASURE(1.E-323)", basis.GetRaw(0));
            Assert.Equal(".MILLI.", step.Find(basis.GetRef(1))!.GetRaw(2));
            model = Open(text);
        }
    }

    [Theory]
    [InlineData("'Material'", "$", "4.", false)]
    [InlineData("$", "$", "4.", false)]
    [InlineData("'Material'", ".MILLI.", "4000.", false)]
    [InlineData("'Material'", "$", "4.", true)]
    public void SaveOpenSave_KeepsALocalQuoteSeparateFromTheSummaryRollup(string category, string prefix, string quantity, bool edit)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,{prefix},.METRE.);
            #4=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCMONETARYUNIT('USD');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Summary',$,$,$,$,(#23,#24),(#27));
            #23=IFCCOSTVALUE($,$,$,$,$,$,'*',$,$,$);
            #24=IFCCOSTVALUE('Quote',$,IFCMONETARYMEASURE(100.),#26,$,$,{category},$,$,$);
            #25=IFCCOSTITEM('0000000000000000000025',$,'Child',$,$,$,$,(#29),$);
            #26=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#4);
            #27=IFCQUANTITYLENGTH('Length',$,#3,{quantity},$);
            #28=IFCRELNESTS('0000000000000000000028',$,$,$,#21,(#25));
            #29=IFCCOSTVALUE($,$,IFCMONETARYMEASURE(50.),$,$,$,'Labour',$,$,$);
            """));
        double subtotal = prefix == "$" ? 200 : 200_000;
        if (edit)
        {
            var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
            item.Quantity = 8;
            Assert.Single(item.CostValues).Amount = 600;
            subtotal = 400;
        }
        for (int pass = 0; pass < 2; ++pass)
        {
            var schedule = Assert.Single(model.CostSchedules);
            Assert.Equal((subtotal + (edit ? 600 : 200), "USD"), (schedule.GetTotalCost(out var currency), currency));
            Assert.Empty(model.CostImportWarnings);
            string text = model.ToStepString();
            var step = Step(text);
            var summary = Assert.Single(step.OfType("IFCCOSTITEM"), c => c.GetString(2) == "Summary");
            Assert.Equal(edit ? 8 : prefix == "$" ? 4 : 4000, step.Find(Assert.Single(summary.GetRefList(8)))!.GetReal(3));
            var values = summary.GetRefList(7).Select(id => step.Find(id)!).ToList();
            Assert.Single(values, v => v.GetString(6) == "*");
            var quote = Assert.Single(values, v => v.GetString(0) == "Quote");
            Assert.Equal(category == "$" ? null : "Material", quote.GetString(6));
            Assert.Equal(edit ? "IFCMONETARYMEASURE(150.)" : "IFCMONETARYMEASURE(100.)", quote.GetRaw(2));
            var basis = step.Find(quote.GetRef(3))!;
            Assert.Equal("IFCLENGTHMEASURE(2.)", basis.GetRaw(0));
            Assert.Equal("*,.LENGTHUNIT.,$,.METRE.", step.Find(basis.GetRef(1))!.RawArgs);
            model = Open(text);
        }
    }

    [Fact]
    public void SaveOpenSave_KeepsALocalQuoteInANamedCountUnitOnAParentWithoutARollup()
    {
        var model = Open(File("""
            #3=IFCCONTEXTDEPENDENTUNIT(#4,.USERDEFINED.,'Carton');
            #4=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Parent',$,$,$,$,(#24),(#27));
            #24=IFCCOSTVALUE('Quote',$,IFCMONETARYMEASURE(120.),#26,$,$,'Material',$,$,$);
            #25=IFCCOSTITEM('0000000000000000000025',$,'Child',$,$,$,$,$,$);
            #26=IFCMEASUREWITHUNIT(IFCCOUNTMEASURE(12),#3);
            #27=IFCQUANTITYCOUNT('Takeoff',$,#3,24,$);
            #28=IFCRELNESTS('0000000000000000000028',$,$,$,#21,(#25));
            """));
        for (int pass = 0; pass < 2; ++pass)
        {
            Assert.Equal(240, Assert.Single(model.CostSchedules).GetTotalCost());
            Assert.Empty(model.CostImportWarnings);
            string text = model.ToStepString();
            var step = Step(text);
            var parent = Assert.Single(step.OfType("IFCCOSTITEM"), c => c.GetString(2) == "Parent");
            var quote = step.Find(Assert.Single(parent.GetRefList(7)))!;
            var basis = step.Find(quote.GetRef(3))!;
            Assert.Equal("IFCCOUNTMEASURE(12)", basis.GetRaw(0));
            Assert.Equal("Carton", step.Find(basis.GetRef(1))!.GetString(2));
            Assert.Equal(24, step.Find(Assert.Single(parent.GetRefList(8)))!.GetReal(3));
            model = Open(text);
        }
    }

    [Theory]
    [InlineData("IFCMASSMEASURE(2.)", "*,.MASSUNIT.,.KILO.,.GRAM.", "kg")]
    [InlineData("IFCTIMEMEASURE(3600.)", "*,.TIMEUNIT.,$,.SECOND.", "s")]
    public void SaveAndOpen_KeepABasisOfMassOrTime(string measure, string unit, string label)
    {
        var model = Open(File($"""
            #3=IFCSIUNIT({unit});
            #21=IFCCOSTITEM('0000000000000000000021',$,'Rate',$,$,$,$,(#23),$);
            #23=IFCCOSTVALUE('Rate',$,IFCMONETARYMEASURE(125.),#24,$,$,$,$,$,$);
            #24=IFCMEASUREWITHUNIT({measure},#3);
            """));
        Assert.Equal(label, Assert.Single(Assert.Single(Assert.Single(model.CostSchedules).RootCostItems).CostValues).UnitBasis);
        Assert.Contains(measure, model.ToStepString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("kg", "IFCMASSMEASURE(1.)")]
    [InlineData("s", "IFCTIMEMEASURE(1.)")]
    public void Save_WritesARateOfAScheduleOfRatesPerKilogramOrSecond(string basis, string measure)
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc4);
        model.AddCostSchedule("Rates", "EUR", IfcCostScheduleType.ScheduleOfRates).AddCostItem("Rate", unitRate: 40, unitBasis: basis);
        string text = model.ToStepString();
        Assert.Contains(measure, text, StringComparison.Ordinal);
        var item = Assert.Single(Assert.Single(Open(text).CostSchedules).RootCostItems);
        Assert.Equal((40.0, basis), (item.UnitRate!.Value, item.UnitBasis));
    }

    [Fact]
    public void SaveAndOpen_KeepTheQuantityOfAnUnpricedLineWithItsKind()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Kerb',$,$,$,$,$,(#25));
            #25=IFCQUANTITYLENGTH('Length','Measured along centreline',#3,4000.,$);
            """).Replace(".ESTIMATE.", ".UNPRICEDBILLOFQUANTITIES.", StringComparison.Ordinal));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal((4.0, "m"), (item.Quantity!.Value, item.UnitBasis));
        var step = Step(model.ToStepString());
        var written = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTITEM");
        var quantity = step.Find(Assert.Single(written.GetRefList(8)))!;
        Assert.Equal(("IFCQUANTITYLENGTH", 4.0), (quantity.Type, quantity.GetReal(3)!.Value));
        Assert.Equal("Measured along centreline", quantity.GetString(1));
    }

    [Theory]
    [InlineData("LENGTH", "LENGTHUNIT", "1,0,0,0,0,0,0")]
    [InlineData("WEIGHT", "MASSUNIT", "0,1,0,0,0,0,0")]
    public void SaveOpenSave_KeepsAQuantityInANamedContextUnit(string kind, string unitType, string exponents)
    {
        var model = Open(File($"""
            #3=IFCCONTEXTDEPENDENTUNIT(#4,.{unitType}.,'Catalog unit');
            #4=IFCDIMENSIONALEXPONENTS({exponents});
            #21=IFCCOSTITEM('0000000000000000000021',$,'Unpriced',$,$,$,$,$,(#25));
            #25=IFCQUANTITY{kind}('Takeoff',$,#3,5.,$);
            """).Replace(".ESTIMATE.", ".UNPRICEDBILLOFQUANTITIES.", StringComparison.Ordinal));
        for (int pass = 0; pass < 2; pass++)
        {
            var step = Step(model.ToStepString());
            var item = Assert.Single(step.OfType("IFCCOSTITEM"));
            var quantity = step.Find(Assert.Single(item.GetRefList(8)))!;
            Assert.Equal(($"IFCQUANTITY{kind}", 5.0), (quantity.Type, quantity.GetReal(3)!.Value));
            var unit = step.Find(quantity.GetRef(2))!;
            Assert.Equal(("IFCCONTEXTDEPENDENTUNIT", $".{unitType}.", "Catalog unit"), (unit.Type, unit.GetRaw(1), unit.GetString(2)));
            Assert.Equal(exponents.Split(','), step.Find(unit.GetRef(0))!.Arguments);
            Assert.Empty(model.CostImportWarnings);
            model = Open(model.ToStepString());
        }
    }

    [Theory]
    [InlineData("$", 0.0)]
    [InlineData("(#23)", 35.0)]
    public void SaveOpenSave_CombinesEquivalentContextUnitDeclarations(string values, double total)
    {
        var model = Open(File($"""
            #3=IFCCONTEXTDEPENDENTUNIT(#4,.LENGTHUNIT.,'Catalog unit');
            #4=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #5=IFCCONTEXTDEPENDENTUNIT(#6,.LENGTHUNIT.,'Catalog unit');
            #6=IFCDIMENSIONALEXPONENTS(+1,0,0,0,0,0,0);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Line',$,$,$,$,{values},(#25,#26));
            #23=IFCCOSTVALUE('Price',$,IFCMONETARYMEASURE(10.),#24,$,$,$,$,$,$);
            #24=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#5);
            #25=IFCQUANTITYLENGTH('First length',$,#3,5.,$);
            #26=IFCQUANTITYLENGTH('Second length',$,#5,2.,$);
            """));
        for (int pass = 0; pass < 2; ++pass)
        {
            var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
            Assert.Equal((7.0, "Catalog unit", total), (item.Quantity!.Value, item.UnitBasis, item.TotalCost));
            Assert.Empty(model.CostImportWarnings);
            string text = model.ToStepString();
            var step = Step(text);
            var quantity = Assert.Single(step.OfType("IFCQUANTITYLENGTH"));
            Assert.Equal(7, quantity.GetReal(3));
            Assert.Equal("Catalog unit", step.Find(quantity.GetRef(2))?.GetString(2));
            model = Open(text);
        }
    }

    [Fact]
    public void Save_ReportsAnUnrepresentableCombinationOfQuantityUnits()
    {
        var model = Open(File("""
            #3=IFCCONTEXTDEPENDENTUNIT(#4,.LENGTHUNIT.,'First catalogue');
            #4=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #5=IFCCONTEXTDEPENDENTUNIT(#4,.LENGTHUNIT.,'Second catalogue');
            #21=IFCCOSTITEM('0000000000000000000021',$,'Unpriced',$,$,$,$,$,(#25,#26));
            #25=IFCQUANTITYLENGTH('Length',$,#3,5.,$);
            #26=IFCQUANTITYLENGTH('Length',$,#5,2.,$);
            """));
        Assert.Contains("units", Assert.Single(model.CostImportWarnings), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Unpriced", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveOpenSave_WriteACostItemInTwoSchedulesOnce()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc4);
        var item = model.AddCostSchedule("Estimate", "EUR").AddCostItem("Shared");
        item.AddCostValue(10, "EUR");
        item.AddSubItem("Part").AddCostValue(4, "EUR");
        model.AddCostSchedule("Tender", "EUR", IfcCostScheduleType.Tender).RootCostItems.Add(item);
        foreach (string text in new[] { model.ToStepString(), Open(model.ToStepString()).ToStepString() })
        {
            var step = Step(text);
            var shared = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTITEM" && e.GetString(2) == "Shared");
            Assert.Equal(2, step.Entities.Values.Count(e => e.Type == "IFCCOSTITEM"));
            Assert.Single(step.Entities.Values, e => e.Type == "IFCRELNESTS" && e.GetRef(4) == shared.Id);
            Assert.Equal(2, step.Entities.Values.Count(e => e.Type == "IFCRELASSIGNSTOCONTROL" && e.GetRefList(4).Contains(shared.Id)));
            var reopened = Open(text);
            Assert.Same(reopened.CostSchedules[0].RootCostItems[0], reopened.CostSchedules[1].RootCostItems[0]);
        }
    }

    [Theory]
    [InlineData("USD", "EUR", null)]
    [InlineData("EUR", "USD", "")]
    [InlineData("USD", "EUR", " \t")]
    [InlineData("USD", "usd", "")]
    public void Save_RequiresAnExplicitRateCurrencyOnlyForConflictingSchedules(string first, string second, string? rateCurrency)
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc4);
        var summary = model.AddCostSchedule("Estimate", first).AddCostItem("Summary");
        var item = summary.AddSubItem("Shared", unitRate: 25, quantity: 4);
        item.UnitRateCurrency = rateCurrency;
        model.AddCostSchedule("Tender", second).RootCostItems.Add(item);

        if (!first.Equals(second, StringComparison.OrdinalIgnoreCase))
        {
            Assert.Contains("Shared", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message, StringComparison.Ordinal);
            item.UnitRateCurrency = "GBP";
        }

        var reopened = Open(model.ToStepString());
        var root = Assert.Single(reopened.CostSchedules[0].RootCostItems);
        Assert.Same(Assert.Single(root.SubCostItems), Assert.Single(reopened.CostSchedules[1].RootCostItems));
        foreach (var schedule in reopened.CostSchedules)
            Assert.Equal((100.0, first.Equals(second, StringComparison.OrdinalIgnoreCase) ? first : "GBP"),
                (schedule.GetTotalCost(out var currency), currency));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t")]
    [InlineData("GBP")]
    public void SaveOpenSave_DefaultsBlankRatesToTheirScheduleCurrency(string? rateCurrency)
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc4);
        model.AddCostSchedule("Project currency", "USD");
        model.AddCostSchedule("Estimate", "EUR").AddCostItem("Line", unitRate: 25, quantity: 4).UnitRateCurrency = rateCurrency;
        for (int pass = 0; pass < 3; ++pass)
        {
            var schedule = Assert.Single(model.CostSchedules, s => s.Name == "Estimate");
            Assert.Equal((100.0, rateCurrency == "GBP" ? "GBP" : "EUR"), (schedule.GetTotalCost(out var currency), currency));
            model = Open(model.ToStepString());
        }
    }
}
