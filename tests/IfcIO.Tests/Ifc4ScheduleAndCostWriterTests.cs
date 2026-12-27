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
        var step = StepReader.Read(new StringReader(Model().ToStepString()));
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
    public void SaveAndOpen_KeepTheTaskTreeAndCostItems()
    {
        var reopened = IfcModel.Open(new StringReader(Model().ToStepString()));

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
        Assert.Equal(40, Assert.Single(concrete.CostValues).Amount);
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
        var costs = Assert.Single(IfcModel.Open(new StringReader(text)).CostSchedules);
        Assert.Equal(IfcCostScheduleType.Estimate, costs.ScheduleType);
        var concrete = Assert.Single(costs.RootCostItems);
        Assert.Equal(120, Assert.Single(concrete.CostValues).Amount);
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
        var costs = Assert.Single(IfcModel.Open(new StringReader(text)).CostSchedules);
        Assert.Equal(IfcCostScheduleType.Budget, costs.ScheduleType);
        var concrete = Assert.Single(costs.RootCostItems);
        Assert.Equal((100.0, 5.0, "m3"), (concrete.UnitRate!.Value, concrete.Quantity!.Value, concrete.UnitBasis));
        Assert.Equal("Rebar", Assert.Single(concrete.SubCostItems).Name);
    }
}
