using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Model.Cost;
using IfcIO.Model.Sequence;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class Ifc2x3ScheduleAndCostWriterTests
{
    private static readonly DateTime BuildStart = new(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);

    private static IfcModel Model()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var wall = model.AddExtrudedRectangle("Wall", 4, 0.3, 3, ifcType: "IFCWALL");
        var schedule = model.AddWorkSchedule("Works");
        var build = schedule.AddTask("Build", "A", BuildStart, new DateTime(2026, 2, 1, 16, 0, 0, DateTimeKind.Utc));
        build.AssignElement(wall);
        build.Status = "Started";
        build.Priority = 2;
        var pour = build.AddSubTask("Pour", null, new DateTime(2026, 1, 2, 8, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 5, 16, 30, 15, DateTimeKind.Utc));
        pour.TaskType = IfcTaskType.Safety;
        pour.Time!.ActualStartDate = new DateTime(2026, 1, 3, 8, 0, 0, DateTimeKind.Utc);
        pour.Time.Completion = 0.5;
        var cure = schedule.AddTask("Cure", "B");
        // A task without a time first, so the order does not depend on which tasks have one
        schedule.RootTasks.Insert(0, new IfcTask("Plan", "P"));
        build.AddSuccessor(cure, IfcSequenceType.FinishToStart, TimeSpan.FromHours(4)).Description = "After drying";

        var costs = model.AddCostSchedule("Costs", "EUR", IfcCostScheduleType.Estimate);
        var concrete = costs.AddCostItem("Concrete", "C1", 100, 5, "m3");
        concrete.AddCostValue(40, "EUR", "Labour", "Crew");
        concrete.AssignElement(wall);
        concrete.AddSubItem("Rebar", "C1.1", 10, 2, "m3");
        return model;
    }

    [Fact]
    public void Save_WritesScheduleAndCostEntitiesWithTheirIfc2x3Attributes()
    {
        var step = StepReader.Read(new StringReader(Model().ToStepString()));
        var counts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["IFCWORKSCHEDULE"] = 15,
            ["IFCTASK"] = 10,
            ["IFCSCHEDULETIMECONTROL"] = 23,
            ["IFCRELASSIGNSTASKS"] = 8,
            ["IFCRELSEQUENCE"] = 8,
            ["IFCRELNESTS"] = 6,
            ["IFCCOSTSCHEDULE"] = 13,
            ["IFCCOSTITEM"] = 5,
            ["IFCCOSTVALUE"] = 8,
            ["IFCRELASSOCIATESAPPLIEDVALUE"] = 6,
            ["IFCDATEANDTIME"] = 2,
            ["IFCCALENDARDATE"] = 3,
            ["IFCLOCALTIME"] = 5,
            ["IFCCOORDINATEDUNIVERSALTIMEOFFSET"] = 3,
        };
        foreach (var entity in step.Entities.Values)
        {
            if (counts.TryGetValue(entity.Type, out int expected))
                Assert.True(expected == entity.Arguments.Count, $"#{entity.Id}={entity.Type} has {entity.Arguments.Count} attributes, IFC2X3 declares {expected}");
        }

        // IFCAPPLIEDVALUE is abstract and IFCRELNESTING does not exist; a value is no object to assign to a control
        Assert.DoesNotContain(step.Entities.Values, e => e.Type is "IFCAPPLIEDVALUE" or "IFCRELNESTING" or "IFCTASKTIME");
        foreach (var relation in step.Entities.Values.Where(e => e.Type == "IFCRELASSIGNSTOCONTROL"))
            Assert.All(relation.GetRefList(4), id => Assert.NotEqual("IFCCOSTVALUE", step.Find(id)!.Type));

        // A date entity in UTC, and no text where IFC2X3 takes a date
        var schedule = Assert.Single(step.Entities.Values, e => e.Type == "IFCWORKSCHEDULE");
        var start = step.Find(schedule.GetRef(11))!;
        Assert.Equal("IFCDATEANDTIME", start.Type);
        Assert.Equal(["1", "1", "2026"], step.Find(start.GetRef(0))!.Arguments);
        Assert.Equal("8", step.Find(start.GetRef(1))!.Arguments[0]);
        var sequence = Assert.Single(step.Entities.Values, e => e.Type == "IFCRELSEQUENCE");
        Assert.Equal(("$", "'After drying'", "14400.", ".FINISH_START."), (sequence.Arguments[2], sequence.Arguments[3], sequence.Arguments[6], sequence.Arguments[7]));
    }

    [Fact]
    public void SaveAndOpen_KeepTheTaskTreeTimesAndCostItems()
    {
        var reopened = IfcModel.Open(new StringReader(Model().ToStepString()));

        var schedule = Assert.Single(reopened.WorkSchedules);
        Assert.Equal(BuildStart, schedule.StartTime);
        Assert.Equal(["Plan", "Build", "Cure"], schedule.RootTasks.Select(t => t.Name));
        var build = schedule.RootTasks[1];
        Assert.Equal(("A", "Started", 2), (build.Identification, build.Status, build.Priority!.Value));
        Assert.Equal(BuildStart, build.Time!.PlannedStartDate);
        Assert.Single(build.AssignedElements);
        var link = Assert.Single(build.Successors);
        Assert.Equal(("Cure", TimeSpan.FromHours(4), "After drying"), (link.RelatedProcess.Name, link.TimeLag!.Value, link.Description));
        var pour = Assert.Single(build.SubTasks);
        Assert.Null(pour.Identification);
        Assert.Equal(IfcTaskType.Safety, pour.TaskType);
        Assert.Equal(new DateTime(2026, 1, 5, 16, 30, 15, DateTimeKind.Utc), pour.Time!.PlannedFinishDate);
        Assert.Equal(new DateTime(2026, 1, 3, 8, 0, 0, DateTimeKind.Utc), pour.Time.ActualStartDate);
        Assert.Equal(0.5, pour.Time.Completion);
        Assert.Null(schedule.RootTasks[2].Time);

        var costs = Assert.Single(reopened.CostSchedules);
        Assert.Equal((IfcCostScheduleType.Estimate, "EUR"), (costs.ScheduleType, costs.Currency));
        var concrete = Assert.Single(costs.RootCostItems);
        Assert.Equal(("C1", 100.0, 5.0, "m3"), (concrete.CostCode, concrete.UnitRate!.Value, concrete.Quantity!.Value, concrete.UnitBasis));
        Assert.Equal(40, Assert.Single(concrete.CostValues).Amount);
        Assert.Single(concrete.AssignedElements);
        var rebar = Assert.Single(concrete.SubCostItems);
        Assert.Equal(("C1.1", 10.0, 2.0), (rebar.CostCode, rebar.UnitRate!.Value, rebar.Quantity!.Value));
    }

    [Fact]
    public void Open_ReadsIfc2x3DatesInTheirTimeZone()
    {
        const string text = """
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION((''),'2;1');
            FILE_NAME('','',(''),(''),'','','');
            FILE_SCHEMA(('IFC2X3'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0000000000000000000001',$,'P',$,$,$,$,$,$);
            #2=IFCCALENDARDATE(2,4,2026);
            #3=IFCCOORDINATEDUNIVERSALTIMEOFFSET(2,$,.AHEAD.);
            #4=IFCLOCALTIME(10,30,0.,#3,$);
            #5=IFCDATEANDTIME(#2,#4);
            #6=IFCCALENDARDATE(4,4,2026);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'WS',$,$,'WS-1',#5,$,$,$,$,#5,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Build',$,$,'A',$,$,.F.,$);
            #12=IFCSCHEDULETIMECONTROL('0000000000000000000012',$,$,$,$,$,$,$,#5,$,$,$,#6,28800.,$,$,$,$,$,$,$,$,$);
            #13=IFCRELASSIGNSTASKS('0000000000000000000013',$,$,$,(#11),$,#10,#12);
            ENDSEC;
            END-ISO-10303-21;
            """;
        var schedule = Assert.Single(IfcModel.Open(new StringReader(text)).WorkSchedules);
        Assert.Equal(new DateTime(2026, 4, 2, 8, 30, 0, DateTimeKind.Utc), schedule.StartTime);
        var task = Assert.Single(schedule.RootTasks);
        Assert.Equal(new DateTime(2026, 4, 2, 8, 30, 0, DateTimeKind.Utc), task.Time!.PlannedStartDate);
        Assert.Equal(new DateTime(2026, 4, 4, 0, 0, 0, DateTimeKind.Utc), task.Time.PlannedFinishDate);
        Assert.Equal(TimeSpan.FromHours(8), task.Time.Duration);
    }

    [Fact]
    public void Open_StillReadsIfc2x3CostItemsAsEarlierIfcIOExportsWroteThem()
    {
        const string text = """
            ISO-10303-21;
            HEADER;
            FILE_DESCRIPTION((''),'2;1');
            FILE_NAME('','',(''),(''),'','','');
            FILE_SCHEMA(('IFC2X3'));
            ENDSEC;
            DATA;
            #1=IFCPROJECT('0000000000000000000001',$,'P',$,$,$,$,$,$);
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,'USD',$,$,$,$,$,'2026-12-27T12:51:19Z',$,.BUDGET.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Concrete',$,$,'C1');
            #22=IFCRELASSIGNSTOCONTROL('0000000000000000000022',$,$,$,(#21),$,#20);
            #23=IFCAPPLIEDVALUE('UnitRate','m3',IFCMONETARYMEASURE(100.),$,$,$,'UnitRate',$,$,$);
            #24=IFCQUANTITYVOLUME('Quantity','m3',$,5.);
            #25=IFCRELASSIGNSTOCONTROL('0000000000000000000025',$,$,$,(#23,#24),$,#21);
            ENDSEC;
            END-ISO-10303-21;
            """;
        var costs = Assert.Single(IfcModel.Open(new StringReader(text)).CostSchedules);
        var concrete = Assert.Single(costs.RootCostItems);
        Assert.Equal(("C1", 100.0, 5.0, "m3"), (concrete.CostCode, concrete.UnitRate!.Value, concrete.Quantity!.Value, concrete.UnitBasis));
    }
}
