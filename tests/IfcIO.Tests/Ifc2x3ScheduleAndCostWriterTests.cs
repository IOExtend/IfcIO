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

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SaveAndOpen_KeepsSubTickTaskDurationAndElapsedLag(int editedSeconds)
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var schedule = model.AddWorkSchedule("Works");
        var task = schedule.AddTask("Build");
        task.Time = new IfcTaskTime { ScheduleDuration = "PT0.000000001S" };
        var milestone = schedule.AddTask("Milestone");
        milestone.Time = new IfcTaskTime { ScheduleDuration = "PT0S" };
        task.AddSuccessor(milestone).Lag = new IfcLagTime("-PT0.000000002S", IfcLagDurationType.ElapsedTime);

        for (int i = 0; i < 2; i++)
        {
            string saved = model.ToStepString();
            var step = Step(saved);
            Assert.Equal([1e-9, 0d], step.Entities.Values.Where(e => e.Type == "IFCSCHEDULETIMECONTROL").Select(e => e.GetReal(13)!.Value));
            Assert.Equal(-2e-9, Assert.Single(step.Entities.Values, e => e.Type == "IFCRELSEQUENCE").GetReal(6));
            Assert.Empty(model.SaveWarnings);
            model = Open(saved);
            Assert.Empty(model.ScheduleImportWarnings);
            Assert.False(model.WorkSchedules[0].RootTasks[0].Time!.IsMilestone);
            Assert.True(model.WorkSchedules[0].RootTasks[1].Time!.IsMilestone);
        }

        task = model.WorkSchedules[0].RootTasks[0];
        task.Time!.Duration = TimeSpan.FromSeconds(editedSeconds);
        Assert.Equal(editedSeconds == 0, task.Time.IsMilestone);
        Assert.Single(task.Successors).TimeLag = TimeSpan.FromSeconds(2);
        var edited = Step(model.ToStepString());
        Assert.Equal((double)editedSeconds, edited.Entities.Values.First(e => e.Type == "IFCSCHEDULETIMECONTROL").GetReal(13));
        Assert.Equal(editedSeconds == 0, Assert.Single(edited.Entities.Values, e => e.Type == "IFCTASK" && e.GetString(2) == "Build").GetBool(8));
        Assert.Equal(2d, Assert.Single(edited.Entities.Values, e => e.Type == "IFCRELSEQUENCE").GetReal(6));
    }

    [Theory]
    [InlineData("1.E-09", 1e-9)]
    [InlineData("1.", 1d)]
    public void SaveAndOpen_KeepWorkScheduleFloatUntilEdited(string literal, double seconds)
    {
        var model = Open(File($"""
            #7=IFCCALENDARDATE(31,12,9999);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Work',$,$,'W',#7,$,$,$,{literal},#7,$,.PLANNED.,$);
            """));
        for (int i = 0; i < 2; i++)
        {
            string saved = model.ToStepString();
            Assert.Equal(seconds, Assert.Single(Step(saved).Entities.Values, e => e.Type == "IFCWORKSCHEDULE").GetReal(10));
            model = Open(saved);
            Assert.Empty(model.ScheduleImportWarnings);
        }
        var schedule = Assert.Single(model.WorkSchedules);
        schedule.TotalFloat = TimeSpan.Zero;
        Assert.Equal(0d, Assert.Single(Step(model.ToStepString()).Entities.Values, e => e.Type == "IFCWORKSCHEDULE").GetReal(10));
    }

    [Theory]
    [InlineData(21, true)]
    [InlineData(23, false)]
    public void SaveAndOpen_KeepDateSelectsBeyondTheDateTimeRange(int hour, bool projects)
    {
        var model = Open(File($"""
            #6=IFCCOORDINATEDUNIVERSALTIMEOFFSET(2,$,.BEHIND.);
            #7=IFCCALENDARDATE(31,12,9999);
            #8=IFCLOCALTIME({hour},0,0.123456789,#6,1);
            #9=IFCDATEANDTIME(#7,#8);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Work',$,$,'W',#7,$,$,$,$,#9,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Build',$,$,'B',$,$,.F.,$);
            #12=IFCSCHEDULETIMECONTROL('0000000000000000000012',$,$,$,$,$,$,$,#9,$,$,$,$,$,$,$,$,$,$,$,$,$,$);
            #13=IFCRELASSIGNSTASKS('0000000000000000000013',$,$,$,(#11),$,#10,#12);
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'Cost',$,$,$,$,$,$,$,#9,'C',.ESTIMATE.);
            """));
        for (int i = 0; i < 2; i++)
        {
            var schedule = Assert.Single(model.WorkSchedules);
            Assert.Equal(projects, schedule.StartTime.HasValue);
            Assert.Equal(projects, Assert.Single(schedule.RootTasks).Time!.PlannedStartDate.HasValue);
            string saved = model.ToStepString();
            var step = Step(saved);
            foreach (var (type, slot) in new[] { ("IFCWORKSCHEDULE", 11), ("IFCSCHEDULETIMECONTROL", 8), ("IFCCOSTSCHEDULE", 10) })
            {
                var owner = Assert.Single(step.Entities.Values, e => e.Type == type);
                var date = Assert.IsType<StepEntity>(step.Find(owner.GetRef(slot)));
                Assert.Equal("IFCDATEANDTIME", date.Type);
                Assert.Equal(["31", "12", "9999"], step.Find(date.GetRef(0))!.Arguments);
                var clock = Assert.IsType<StepEntity>(step.Find(date.GetRef(1)));
                Assert.Equal(hour, clock.GetInt(0));
                Assert.Equal("0.123456789", clock.GetRaw(2));
                Assert.Equal(1, clock.GetInt(4));
                Assert.Equal(["2", "$", ".BEHIND."], step.Find(clock.GetRef(3))!.Arguments);
            }
            model = Open(saved);
        }
        var edited = Assert.Single(model.WorkSchedules);
        edited.StartTime = null;
        Assert.Single(edited.RootTasks).Time!.PlannedStartDate = null;
        var updated = Assert.Single(model.CostSchedules);
        updated.UpdateDate = BuildStart;
        var written = Step(model.ToStepString());
        Assert.Null(Assert.Single(written.Entities.Values, e => e.Type == "IFCSCHEDULETIMECONTROL").GetRef(8));
        Assert.Equal(new DateTime(9999, 12, 31), Assert.Single(Open(model.ToStepString()).WorkSchedules).StartTime);
        Assert.Equal(BuildStart, Assert.Single(Open(model.ToStepString()).CostSchedules).UpdateDate);
    }

    [Fact]
    public void Save_WritesScheduleAndCostEntitiesWithTheirIfc2x3Attributes()
    {
        using var reader = new StringReader(Model().ToStepString());
        var step = StepReader.Read(reader);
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
        var reopened = Open(Model().ToStepString());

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
        var schedule = Assert.Single(Open(text).WorkSchedules);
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
        var costs = Assert.Single(Open(text).CostSchedules);
        var concrete = Assert.Single(costs.RootCostItems);
        Assert.Equal(("C1", 100.0, 5.0, "m3"), (concrete.CostCode, concrete.UnitRate!.Value, concrete.Quantity!.Value, concrete.UnitBasis));
    }

    [Fact]
    public void Open_CountsACostRateAndAQuantityAssignedTwiceOnce()
    {
        var model = Open(File("""
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,'USD',$,$,$,$,$,'2050-04-02T00:00:00Z',$,.ESTIMATE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Concrete',$,$,'C1');
            #22=IFCRELASSIGNSTOCONTROL('0000000000000000000022',$,$,$,(#21),$,#20);
            #30=IFCAPPLIEDVALUE('UnitRate','m',IFCMONETARYMEASURE(50.),$,$,$,'UnitRate',$,$,$);
            #31=IFCQUANTITYLENGTH('Quantity','m',$,5.);
            #32=IFCRELASSIGNSTOCONTROL('0000000000000000000032',$,$,$,(#30,#31),$,#21);
            #33=IFCRELASSIGNSTOCONTROL('0000000000000000000033',$,$,$,(#30,#31),$,#21);
            """));

        var schedule = Assert.Single(model.CostSchedules);
        Assert.Equal((5d, 250d), (Assert.Single(schedule.RootCostItems).Quantity, schedule.GetTotalCost()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SaveAndOpen_DoNotBillAnInformationalLegacyRate(bool hasRate)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCMONETARYUNIT(.USD.);
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,'USD',$,$,$,$,$,'2026-12-27T12:51:19Z',$,.BUDGET.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Labour',$,$,'L1');
            #22=IFCRELASSIGNSTOCONTROL('0000000000000000000022',$,$,$,(#21),$,#20);
            #23=IFCAPPLIEDVALUE('UnitRate','m',IFCMONETARYMEASURE(100.),$,$,$,'UnitRate',$,$,$);
            #24=IFCAPPLIEDVALUE('Crew',$,IFCMONETARYMEASURE(40.),$,$,$,'Labour',$,$,$);
            #25=IFCRELASSIGNSTOCONTROL('0000000000000000000025',$,$,$,({(hasRate ? "#23,#24" : "#24")}),$,#21);
            """));
        string saved = model.ToStepString();
        foreach (var version in new[] { model, Open(saved) })
        {
            var item = Assert.Single(Assert.Single(version.CostSchedules).RootCostItems);
            Assert.Equal(40, item.TotalCost);
            Assert.Equal(hasRate ? 100d : (double?)null, item.UnitRate);
            Assert.Equal(40, Assert.Single(item.CostValues).Amount);
        }
        Assert.Equal("IFCMONETARYMEASURE(40.)", Assert.Single(Step(saved).Entities.Values, e => e.Type == "IFCCOSTVALUE").GetRaw(2));
    }

    private static IfcModel Open(string text)
    {
        using var reader = new StringReader(text);
        return IfcModel.Open(reader);
    }

    private static StepFile Step(string text)
    {
        using var reader = new StringReader(text);
        return StepReader.Read(reader);
    }

    private static string File(string data) => $"""
        ISO-10303-21;
        HEADER;
        FILE_DESCRIPTION((''),'2;1');
        FILE_NAME('','',(''),(''),'','','');
        FILE_SCHEMA(('IFC2X3'));
        ENDSEC;
        DATA;
        #1=IFCPROJECT('0000000000000000000001',$,'P',$,$,$,$,$,#2);
        {data}
        ENDSEC;
        END-ISO-10303-21;
        """;

    private const string CostSchedule = """
        #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,$,$,$,$,$,$,$,'CS',.ESTIMATE.);
        #21=IFCCOSTITEM('0000000000000000000021',$,'Concrete',$,$);
        #22=IFCRELSCHEDULESCOSTITEMS('0000000000000000000022',$,$,$,(#21),$,#20);
        """;

    [Fact]
    public void SaveAndOpen_LinkTheCostItemsOfASchedule()
    {
        var model = Model();
        model.AddCostSchedule("Budget", "EUR", IfcCostScheduleType.Budget).AddCostItem("Fees").AddCostValue(10, "EUR");
        string text = model.ToStepString();
        var step = Step(text);
        var schedules = step.Entities.Values.Where(e => e.Type == "IFCCOSTSCHEDULE").ToList();
        Assert.Equal(2, schedules.Count);
        // IFC2X3 links the items with its subtype, and each schedule has an ID of its own
        Assert.Equal(2, step.Entities.Values.Count(e => e.Type == "IFCRELSCHEDULESCOSTITEMS"));
        Assert.Equal(2, schedules.Select(e => e.GetString(11)).Where(id => !string.IsNullOrEmpty(id)).Distinct().Count());

        var costs = Open(text).CostSchedules;
        Assert.Equal([1, 1], costs.Select(c => c.RootCostItems.Count));
        Assert.Equal(10, costs[1].GetTotalCost());
    }

    [Fact]
    public void Open_ReadsACostValueGivenAsAMeasureWithAUnitBasis()
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#4));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCMONETARYUNIT(.USD.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Material',$,#31,#32,$,$,'Material',$);
            #31=IFCMEASUREWITHUNIT(IFCMONETARYMEASURE(100.),#5);
            #32=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            #34=IFCQUANTITYLENGTH('Length',$,$,5.);
            #35=IFCELEMENTQUANTITY('0000000000000000000035',$,'Quantity',$,$,(#34));
            #36=IFCRELDEFINESBYPROPERTIES('0000000000000000000036',$,$,$,(#21),#35);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal((250.0, "EUR"), (Assert.Single(item.CostValues).Amount, item.CostValues[0].Currency));
        Assert.Equal(250, item.TotalCost);
        Assert.Empty(model.CostImportWarnings);
    }

    [Theory]
    [InlineData("#34,#35", "IFCLENGTHMEASURE(1.)")]
    [InlineData("#35,#34", "IFCLENGTHMEASURE(1.)")]
    [InlineData("#34,#35", "IFCREAL(1.)")]
    [InlineData("#35,#34", "IFCINTEGER(1)")]
    [InlineData("#35,#34", "IFCNUMERICMEASURE(1.)")]
    [InlineData("#35,#34", "IFCCONTEXTDEPENDENTMEASURE(1.)")]
    public void SaveAndOpen_PricesARateByTheQuantityOfItsBasis(string order, string measure)
    {
        var model = Open(File(CostSchedule + $"""
            #2=IFCUNITASSIGNMENT((#3,#4,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Rate',$,IFCMONETARYMEASURE(100.),#32,$,$,'Rate',$);
            #32=IFCMEASUREWITHUNIT({measure},#3);
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            #34=IFCQUANTITYLENGTH('Length',$,$,5.);
            #35=IFCQUANTITYAREA('Area',$,$,12.);
            #36=IFCELEMENTQUANTITY('0000000000000000000036',$,'Quantity',$,$,({order}));
            #37=IFCRELDEFINESBYPROPERTIES('0000000000000000000037',$,$,$,(#21),#36);
            """));
        var reopened = Open(model.ToStepString());
        Assert.Contains("IFCQUANTITYAREA", Assert.Single(model.CostImportWarnings));
        Assert.Empty(reopened.CostImportWarnings);
        foreach (var opened in new[] { model, reopened })
        {
            var item = Assert.Single(Assert.Single(opened.CostSchedules).RootCostItems);
            Assert.Equal((5.0, "m", 500.0), (item.Quantity, item.UnitBasis, item.TotalCost));
            Assert.Equal("EUR", Assert.Single(item.CostValues).Currency);
        }
    }

    [Theory]
    [InlineData("IFCREAL(1.)", "#4")]
    [InlineData("IFCPLANEANGLEMEASURE(1.)", "#3")]
    public void SaveAndOpen_DoNotBillARateWhoseBasisKindIsUnknown(string measure, string unit)
    {
        var model = Open(File(CostSchedule + $"""
            #2=IFCUNITASSIGNMENT((#3,#4));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.PLANEANGLEUNIT.,$,.RADIAN.);
            #30=IFCCOSTVALUE('Rate',$,IFCMONETARYMEASURE(100.),#32,$,$,'Rate',$);
            #32=IFCMEASUREWITHUNIT({measure},{unit});
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            #34=IFCQUANTITYLENGTH('Length',$,$,5.);
            #36=IFCELEMENTQUANTITY('0000000000000000000036',$,'Quantity',$,$,(#34));
            #37=IFCRELDEFINESBYPROPERTIES('0000000000000000000037',$,$,$,(#21),#36);
            """));
        foreach (var opened in new[] { model, Open(model.ToStepString()) })
        {
            var item = Assert.Single(Assert.Single(opened.CostSchedules).RootCostItems);
            Assert.Equal((5.0, "m", 0.0), (item.Quantity, item.UnitBasis, item.TotalCost));
            Assert.Empty(item.CostValues);
        }
        Assert.Contains("unit basis does not name a supported quantity kind", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Open_ReportsQuantitiesOfSeveralKindsWithNoRateToChooseBetweenThem()
    {
        var model = Open(File(CostSchedule + """
            #30=IFCCOSTVALUE('Fee',$,IFCMONETARYMEASURE(100.),$,$,$,'Fee',$);
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            #34=IFCQUANTITYLENGTH('Length',$,$,5.);
            #35=IFCQUANTITYAREA('Area',$,$,12.);
            #36=IFCELEMENTQUANTITY('0000000000000000000036',$,'Quantity',$,$,(#34,#35));
            #37=IFCRELDEFINESBYPROPERTIES('0000000000000000000037',$,$,$,(#21),#36);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Null(item.Quantity);
        Assert.Equal(100, item.TotalCost);
        Assert.Contains("quantities of 2 kinds", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_WritesTheUnitBasisOfARateAndTheCurrencyOfEachValue()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc2x3);
        var costs = model.AddCostSchedule("Costs", "EUR");
        costs.AddCostItem("Kerb", "K1", 100, 5, "m");
        var labour = costs.AddCostItem("Labour");
        labour.AddCostValue(120, "EUR", "Labour");
        labour.AddCostValue(30, "USD", "Travel");
        string text = model.ToStepString();

        var step = Step(text);
        var rate = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE" && e.GetString(0) == "UnitRate");
        var basis = step.Find(rate.GetRef(3))!;
        Assert.Equal(("IFCMEASUREWITHUNIT", "IFCLENGTHMEASURE(1.)"), (basis.Type, basis.Arguments[0]));
        Assert.Equal(".METRE.", step.Find(basis.GetRef(1))!.Arguments[3]);
        Assert.Contains(step.Entities.Values, e => e.Type == "IFCMONETARYUNIT" && e.Arguments[0] == ".EUR.");
        var travel = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE" && e.GetString(6) == "Travel");
        Assert.Equal(".USD.", step.Find(step.Find(travel.GetRef(2))!.GetRef(1))!.Arguments[0]);

        var reopened = Assert.Single(Open(text).CostSchedules);
        Assert.Equal("EUR", reopened.Currency);
        var items = reopened.RootCostItems.ToDictionary(i => i.Name);
        Assert.Equal((100.0, 5.0, 500.0), (items["Kerb"].UnitRate!.Value, items["Kerb"].Quantity!.Value, items["Kerb"].TotalCost));
        Assert.Equal([(120.0, "EUR"), (30.0, "USD")], items["Labour"].CostValues.Select(v => (v.Amount, v.Currency)));
    }

    [Theory]
    [InlineData(null, false, 0)]
    [InlineData(null, true, 40)]
    [InlineData(8.0, false, 40)]
    public void SaveAndOpen_KeepTheNamedCountUnitRegardlessOfPricing(double? rate, bool fee, double total)
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc2x3);
        var item = model.AddCostSchedule("Costs", "EUR").AddCostItem("Material", unitRate: rate, quantity: 5, unitBasis: "bags");
        if (fee) item.AddCostValue(40, "EUR");
        for (int i = 0; i < 2; i++)
        {
            string text = model.ToStepString();
            var step = Step(text);
            var quantity = Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYCOUNT");
            var unit = step.Find(quantity.GetRef(2));
            Assert.NotNull(unit);
            Assert.Equal(("IFCCONTEXTDEPENDENTUNIT", ".USERDEFINED.", "bags"), (unit.Type, unit.GetRaw(1), unit.GetString(2)));
            Assert.Null(quantity.GetRaw(1));
            model = Open(text);
            var reopened = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
            Assert.Equal((5.0, "bags", total), (reopened.Quantity, reopened.UnitBasis, reopened.TotalCost));
            Assert.Empty(model.CostImportWarnings);
        }
    }

    [Theory]
    [InlineData("bags", true)]
    [InlineData("pallets", false)]
    [InlineData(null, false)]
    public void SaveAndOpen_DoNotSumIncompatibleCountUnits(string? secondUnit, bool compatible)
    {
        var model = Open(File(CostSchedule + $"""
            #4=IFCCONTEXTDEPENDENTUNIT(#6,.USERDEFINED.,'bags');
            #6=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #7=IFCCONTEXTDEPENDENTUNIT(#8,.USERDEFINED.,'{secondUnit ?? "unused"}');
            #8=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #23=IFCQUANTITYCOUNT('First',$,#4,5.);
            #24=IFCQUANTITYCOUNT('Second',$,{(secondUnit is null ? "$" : "#7")},2.);
            #26=IFCELEMENTQUANTITY('0000000000000000000026',$,'Quantity',$,$,(#23,#24));
            #27=IFCRELDEFINESBYPROPERTIES('0000000000000000000027',$,$,$,(#21),#26);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        if (!compatible)
        {
            Assert.Null(item.Quantity);
            Assert.Contains("incompatible quantity units", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
            Assert.Contains("incompatible quantity units", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message,
                StringComparison.Ordinal);
            return;
        }
        Assert.Empty(model.CostImportWarnings);
        Assert.Equal((7.0, "bags", 0.0), (item.Quantity, item.UnitBasis, item.TotalCost));
        var reopened = Assert.Single(Assert.Single(Open(model.ToStepString()).CostSchedules).RootCostItems);
        Assert.Equal((7.0, "bags", 0.0), (reopened.Quantity, reopened.UnitBasis, reopened.TotalCost));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveAndOpen_DistinguishALegacyCountUnitLabelFromNativeProse(bool legacy)
    {
        var model = Open(File(CostSchedule + """
            #23=IFCQUANTITYCOUNT('Quantity','bags',$,5.);
            """ + (legacy ? """
            #25=IFCRELASSIGNSTOCONTROL('0000000000000000000025',$,$,$,(#23),$,#21);
            """ : """
            #26=IFCELEMENTQUANTITY('0000000000000000000026',$,'Quantity',$,$,(#23));
            #27=IFCRELDEFINESBYPROPERTIES('0000000000000000000027',$,$,$,(#21),#26);
            """)).Replace("'Concrete',$,$)", legacy ? "'Concrete',$,$,'C1')" : "'Concrete',$,$)", StringComparison.Ordinal));
        string? label = legacy ? "bags" : null;
        Assert.Equal(label, Assert.Single(Assert.Single(model.CostSchedules).RootCostItems).UnitBasis);
        string saved = model.ToStepString();
        var quantity = Assert.Single(Step(saved).Entities.Values, e => e.Type == "IFCQUANTITYCOUNT");
        Assert.Equal("bags", quantity.GetString(1));
        Assert.Equal(legacy, quantity.GetRef(2).HasValue);
        Assert.Equal(label, Assert.Single(Assert.Single(Open(saved).CostSchedules).RootCostItems).UnitBasis);
    }

    [Fact]
    public void Open_ReadsTimeMeasuresInTheProjectTimeUnit()
    {
        var schedule = Assert.Single(Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCCONVERSIONBASEDUNIT(#4,.TIMEUNIT.,'minute',#5);
            #4=IFCDIMENSIONALEXPONENTS(0,0,1,0,0,0,0);
            #5=IFCMEASUREWITHUNIT(IFCTIMEMEASURE(60.),#6);
            #6=IFCSIUNIT(*,.TIMEUNIT.,$,.SECOND.);
            #7=IFCCALENDARDATE(2,4,2026);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'WS',$,$,'WS-1',#7,$,$,$,90.,#7,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Build',$,$,'A',$,$,.F.,$);
            #12=IFCTASK('0000000000000000000012',$,'Cure',$,$,'B',$,$,.F.,$);
            #13=IFCSCHEDULETIMECONTROL('0000000000000000000013',$,$,$,$,$,$,$,#7,$,$,$,$,120.,$,$,$,$,$,$,$,$,$);
            #14=IFCRELASSIGNSTASKS('0000000000000000000014',$,$,$,(#11),$,#10,#13);
            #15=IFCRELASSIGNSTASKS('0000000000000000000015',$,$,$,(#12),$,#10,$);
            #16=IFCRELSEQUENCE('0000000000000000000016',$,$,$,#11,#12,30.,.FINISH_START.);
            """)).WorkSchedules);
        var build = schedule.RootTasks[0];
        Assert.Equal(TimeSpan.FromMinutes(120), build.Time!.Duration);
        Assert.Equal(TimeSpan.FromMinutes(30), Assert.Single(build.Successors).TimeLag);
        Assert.Equal(TimeSpan.FromMinutes(90), schedule.TotalFloat);
        Assert.Equal(new DateTime(2026, 4, 2, 0, 0, 0, DateTimeKind.Utc), schedule.CreationDate);
    }

    [Theory]
    [InlineData(false, "480.", 480.0, 13, 2)]
    [InlineData(true, "8.", 480.0, 780, 120)]
    [InlineData(false, "0.", 0.0, 13, 2)]
    [InlineData(false, "$", null, 13, 2)]
    public void SaveAndOpen_KeepTheWorkScheduleDurationSeparateFromTaskDurationAndFloat(
        bool minutes, string duration, double? seconds, double totalFloatSeconds, double taskSeconds)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT(({(minutes ? "#3" : "#6")}));
            #3=IFCCONVERSIONBASEDUNIT(#4,.TIMEUNIT.,'minute',#5);
            #4=IFCDIMENSIONALEXPONENTS(0,0,1,0,0,0,0);
            #5=IFCMEASUREWITHUNIT(IFCTIMEMEASURE(60.),#6);
            #6=IFCSIUNIT(*,.TIMEUNIT.,$,.SECOND.);
            #7=IFCCALENDARDATE(2,4,2026);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Works',$,$,'WS-1',#7,$,$,{duration},13.,#7,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Build',$,$,'A',$,$,.F.,$);
            #12=IFCSCHEDULETIMECONTROL('0000000000000000000012',$,$,$,$,$,$,$,#7,$,$,$,$,2.,$,$,$,$,$,$,$,$,$);
            #13=IFCRELASSIGNSTASKS('0000000000000000000013',$,$,$,(#11),$,#10,#12);
            """));
        for (int i = 0; i < 2; i++)
        {
            Assert.Empty(model.ScheduleImportWarnings);
            string text = model.ToStepString();
            var step = Step(text);
            var work = Assert.Single(step.Entities.Values, e => e.Type == "IFCWORKSCHEDULE");
            Assert.Equal(seconds, work.GetReal(9));
            Assert.Equal(totalFloatSeconds, work.GetReal(10));
            Assert.Null(work.GetRaw(12));
            Assert.Equal(taskSeconds, Assert.Single(step.Entities.Values, e => e.Type == "IFCSCHEDULETIMECONTROL").GetReal(13));
            var project = Assert.Single(step.Entities.Values, e => e.Type == "IFCPROJECT");
            var assignment = step.Find(project.GetRef(8))!;
            var unit = Assert.Single(assignment.GetRefList(0).Select(id => step.Find(id)!), e => e.GetRaw(1) == ".TIMEUNIT.");
            Assert.Equal(("IFCSIUNIT", null, ".SECOND."), (unit.Type, unit.GetRaw(2), unit.GetRaw(3)));
            model = Open(text);
        }
    }

    [Fact]
    public void SaveAndOpen_KeepWorkSchedulePurposeSeparateFromNameAndDescription()
    {
        var model = Open(File("""
            #7=IFCCALENDARDATE(2,4,2026);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Handover','Site programme',$,'WS-1',#7,$,'Handover''s baseline',$,$,#7,$,.PLANNED.,$);
            #11=IFCWORKSCHEDULE('0000000000000000000011',$,'Control','No purpose',$,'WS-2',#7,$,$,$,$,#7,$,.PLANNED.,$);
            """));
        for (int i = 0; i < 2; i++)
        {
            string text = model.ToStepString();
            var schedules = Step(text).Entities.Values.Where(e => e.Type == "IFCWORKSCHEDULE").ToDictionary(e => e.GetString(5)!);
            Assert.Equal(("Handover", "Site programme", "Handover's baseline"),
                (schedules["WS-1"].GetString(2), schedules["WS-1"].GetString(3), schedules["WS-1"].GetString(8)));
            Assert.Null(schedules["WS-2"].GetRaw(8));
            model = Open(text);
        }
    }

    [Fact]
    public void Open_ReportsTimeMeasuresThatCannotBeConvertedToSeconds()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCCONTEXTDEPENDENTUNIT(#4,.TIMEUNIT.,'shift');
            #4=IFCDIMENSIONALEXPONENTS(0,0,1,0,0,0,0);
            #7=IFCCALENDARDATE(2,4,2050);
            #8=IFCCALENDARDATE(3,4,2050);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Works',$,$,'A',#7,$,$,8.,3.,#7,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Build',$,$,'A',$,$,.F.,$);
            #12=IFCSCHEDULETIMECONTROL('0000000000000000000012',$,$,$,$,$,$,$,#7,$,$,$,#8,2.,$,$,$,$,$,$,$,$,$);
            #13=IFCRELASSIGNSTASKS('0000000000000000000013',$,$,$,(#11),$,#10,#12);
            """));
        var schedule = Assert.Single(model.WorkSchedules);
        Assert.Null(schedule.TotalFloat);
        Assert.Null(Assert.Single(schedule.RootTasks).Time!.Duration);
        Assert.Contains(model.ScheduleImportWarnings, w => w.Contains("IFCWORKSCHEDULE #10: a time of 8", StringComparison.Ordinal) && w.Contains("shift", StringComparison.Ordinal));
        Assert.Contains(model.ScheduleImportWarnings, w => w.Contains("IFCWORKSCHEDULE #10: a time of 3", StringComparison.Ordinal) && w.Contains("shift", StringComparison.Ordinal));
        Assert.Contains(model.ScheduleImportWarnings, w => w.Contains("IFCSCHEDULETIMECONTROL #12", StringComparison.Ordinal) && w.Contains("shift", StringComparison.Ordinal));
        var saved = Step(model.ToStepString());
        Assert.Null(Assert.Single(saved.Entities.Values, e => e.Type == "IFCWORKSCHEDULE").GetRaw(9));
        Assert.Null(Assert.Single(saved.Entities.Values, e => e.Type == "IFCWORKSCHEDULE").GetRaw(10));
        Assert.Null(Assert.Single(saved.Entities.Values, e => e.Type == "IFCSCHEDULETIMECONTROL").GetRaw(13));
    }

    [Fact]
    public void SaveAndOpen_KeepTimeOnlyScheduleDatesWithoutInventingADay()
    {
        var model = Open(File("""
            #7=IFCCALENDARDATE(2,4,2050);
            #8=IFCCOORDINATEDUNIVERSALTIMEOFFSET(2,30,.BEHIND.);
            #9=IFCLOCALTIME(10,30,0.125,#8,1);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Works',$,$,'A',#7,$,$,$,$,#9,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Build',$,$,'A',$,$,.F.,$);
            #12=IFCSCHEDULETIMECONTROL('0000000000000000000012',$,$,$,$,$,$,$,#9,$,$,$,#7,$,$,$,$,$,$,$,$,$,$);
            #13=IFCRELASSIGNSTASKS('0000000000000000000013',$,$,$,(#11),$,#10,#12);
            """));
        var schedule = Assert.Single(model.WorkSchedules);
        var task = Assert.Single(schedule.RootTasks);
        model.AddWorkSchedule("Parallel").RootTasks.Add(task);
        Assert.Null(schedule.StartTime);
        Assert.Null(task.Time!.PlannedStartDate);
        string saved = model.ToStepString();
        var reopened = Open(saved);
        Assert.Empty(reopened.ScheduleImportWarnings);
        foreach (string text in new[] { saved, reopened.ToStepString() })
        {
            var step = Step(text);
            var work = Assert.Single(step.Entities.Values, e => e.Type == "IFCWORKSCHEDULE" && e.GetString(2) == "Works");
            var dates = step.Entities.Values.Where(e => e.Type == "IFCSCHEDULETIMECONTROL").Select(e => e.GetRef(8)).Append(work.GetRef(11));
            foreach (var id in dates)
            {
                var time = Assert.IsType<StepEntity>(step.Find(id));
                Assert.Equal("IFCLOCALTIME", time.Type);
                Assert.Equal((10, 30, 0.125, 1), (time.GetInt(0), time.GetInt(1), time.GetReal(2), time.GetInt(4)));
                Assert.Equal(["2", "30", ".BEHIND."], step.Find(time.GetRef(3))!.Arguments);
            }
        }
        task.Time.PlannedStartDate = BuildStart;
        var edited = Step(model.ToStepString());
        Assert.All(edited.Entities.Values.Where(e => e.Type == "IFCSCHEDULETIMECONTROL"),
            time => Assert.Equal("IFCDATEANDTIME", edited.Find(time.GetRef(8))!.Type));
    }

    [Fact]
    public void Save_NamesTheTimeUnitItsMeasuresAreIn()
    {
        var step = Step(Model().ToStepString());
        Assert.Contains(step.Entities.Values, e => e.Type == "IFCSIUNIT" && e.Arguments[1] == ".TIMEUNIT." && e.Arguments[3] == ".SECOND.");
    }

    [Fact]
    public void SaveAndOpen_LeaveOutTheCompletionOfATaskNotStarted()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var task = model.AddWorkSchedule("Works").AddTask("Plan", "P", BuildStart, BuildStart.AddDays(1));
        task.Time!.Completion = 0;
        string text = model.ToStepString();
        Assert.Equal("$", Assert.Single(Step(text).Entities.Values, e => e.Type == "IFCSCHEDULETIMECONTROL").Arguments[22]);
        Assert.Null(Assert.Single(Assert.Single(Open(text).WorkSchedules).RootTasks).Time!.Completion);
    }

    [Fact]
    public void Save_StartsTheScheduleAtTheEarliestTaskStartInUtc()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var schedule = model.AddWorkSchedule("Works");
        var utc = new DateTime(2026, 1, 1, 5, 0, 0, DateTimeKind.Utc);
        var local = new DateTime(2026, 1, 1, 4, 0, 0, DateTimeKind.Utc).ToLocalTime();
        schedule.AddTask("Later", "A", utc, utc.AddHours(8));
        schedule.AddTask("Earlier", "B", local, utc.AddHours(8));
        Assert.Equal(new DateTime(2026, 1, 1, 4, 0, 0, DateTimeKind.Utc), Assert.Single(Open(model.ToStepString()).WorkSchedules).StartTime);
    }

    [Fact]
    public void Open_ReportsATaskTimedInTwoSchedules()
    {
        var model = Open(File("""
            #7=IFCCALENDARDATE(2,4,2026);
            #8=IFCCALENDARDATE(3,4,2026);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'A',$,$,'A',#7,$,$,$,$,#7,$,.PLANNED.,$);
            #11=IFCWORKSCHEDULE('0000000000000000000011',$,'B',$,$,'B',#7,$,$,$,$,#7,$,.PLANNED.,$);
            #12=IFCTASK('0000000000000000000012',$,'Build',$,$,'A',$,$,.F.,$);
            #13=IFCSCHEDULETIMECONTROL('0000000000000000000013',$,$,$,$,$,$,$,#7,$,$,$,$,$,$,$,$,$,$,$,$,$,$);
            #14=IFCSCHEDULETIMECONTROL('0000000000000000000014',$,$,$,$,$,$,$,#8,$,$,$,$,$,$,$,$,$,$,$,$,$,$);
            #15=IFCRELASSIGNSTASKS('0000000000000000000015',$,$,$,(#12),$,#10,#13);
            #16=IFCRELASSIGNSTASKS('0000000000000000000016',$,$,$,(#12),$,#11,#14);
            """));
        Assert.All(model.WorkSchedules, s => Assert.Equal(new DateTime(2026, 4, 2, 0, 0, 0, DateTimeKind.Utc), Assert.Single(s.RootTasks).Time!.PlannedStartDate));
        Assert.Contains("#14", Assert.Single(model.ScheduleImportWarnings), StringComparison.Ordinal);
    }

    [Fact]
    public void SaveOpenSave_KeepScheduleDatesStatusAndFloat()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var created = new DateTime(2025, 6, 1, 9, 0, 0, DateTimeKind.Utc);
        var works = model.AddWorkSchedule("Works");
        works.CreationDate = created;
        works.TotalFloat = TimeSpan.FromHours(2);
        var costs = model.AddCostSchedule("Costs", "EUR");
        costs.Status = "Approved";
        costs.UpdateDate = created;

        var reopened = Open(Open(model.ToStepString()).ToStepString());
        Assert.Equal((created, TimeSpan.FromHours(2)), (reopened.WorkSchedules[0].CreationDate, reopened.WorkSchedules[0].TotalFloat!.Value));
        Assert.Equal(("Approved", created), (reopened.CostSchedules[0].Status, reopened.CostSchedules[0].UpdateDate));
    }

    [Fact]
    public void Save_WritesALagAsElapsedTimeOrReportsWhyItCannot()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var schedule = model.AddWorkSchedule("Works");
        var dig = schedule.AddTask("Dig", "A", BuildStart, BuildStart.AddHours(4));
        var pour = schedule.AddTask("Pour", "B");
        var plan = schedule.AddTask("Plan", "C");
        var cure = schedule.AddTask("Cure", "D");
        dig.AddSuccessor(pour).Lag = new IfcLagTime(0.5, IfcLagDurationType.ElapsedTime);
        pour.AddSuccessor(cure).Lag = new IfcLagTime("P1D", IfcLagDurationType.WorkTime);
        plan.AddSuccessor(cure).Lag = new IfcLagTime(0.5, IfcLagDurationType.ElapsedTime);
        string text = model.ToStepString();

        var lags = Step(text).Entities.Values.Where(e => e.Type == "IFCRELSEQUENCE").Select(e => e.Arguments[6]).ToList();
        Assert.Equal(["7200.", "0.", "0."], lags);
        Assert.Equal(2, model.SaveWarnings.Count);
        Assert.Contains(model.SaveWarnings, w => w.Contains("work time", StringComparison.Ordinal));
        Assert.Contains(model.SaveWarnings, w => w.Contains("without a duration", StringComparison.Ordinal));
        Assert.Equal(TimeSpan.FromHours(2), Assert.Single(Open(text).WorkSchedules[0].RootTasks[0].Successors).TimeLag);
    }

    [Fact]
    public void SaveOpenSave_KeepTheCurrencyAndTypeNameOfEachSchedule()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc2x3);
        model.AddCostSchedule("Europe", "EUR", IfcCostScheduleType.Estimate).AddCostItem("Concrete").AddCostValue(40, "EUR");
        model.AddCostSchedule("America", "USD", IfcCostScheduleType.Budget).AddCostItem("Labour").AddCostValue(30, "USD");
        model.AddCostSchedule("Review", "EUR", IfcCostScheduleType.UserDefined).ObjectType = "Tender review";

        var reopened = Open(Open(model.ToStepString()).ToStepString());
        Assert.Equal(["EUR", "USD", "EUR"], reopened.CostSchedules.Select(c => c.Currency));
        Assert.Equal(["Labour"], reopened.CostSchedules[1].RootCostItems.Select(i => i.Name));
        Assert.Equal((IfcCostScheduleType.UserDefined, "Tender review"), (reopened.CostSchedules[2].ScheduleType, reopened.CostSchedules[2].ObjectType));
    }

    [Fact]
    public void Open_PricesAUnitRateByTheQuantityInTheUnitOfItsBasis()
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #4=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('UnitRate','m',IFCMONETARYMEASURE(100.),#31,$,$,'UnitRate',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(1.),#4);
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            #34=IFCQUANTITYLENGTH('Length',$,$,5000.);
            #35=IFCELEMENTQUANTITY('0000000000000000000035',$,'Quantity',$,$,(#34));
            #36=IFCRELDEFINESBYPROPERTIES('0000000000000000000036',$,$,$,(#21),#35);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal((100.0, 5.0, "m"), (item.UnitRate!.Value, item.Quantity!.Value, item.UnitBasis));
        Assert.Equal(500, item.TotalCost, 9);
        Assert.Empty(model.CostImportWarnings);
    }

    // The start and the finish show the same clock time, one with no time zone and one in UTC
    [Fact]
    public void SaveAndOpen_DoNotGiveADateATimeZoneItDoesNotHave()
    {
        var model = Open(File("""
            #4=IFCCOORDINATEDUNIVERSALTIMEOFFSET(3,$,.AHEAD.);
            #5=IFCLOCALTIME(13,30,0.,#4,$);
            #6=IFCDATEANDTIME(#7,#5);
            #7=IFCCALENDARDATE(2,4,2050);
            #8=IFCLOCALTIME(10,30,0.,$,$);
            #9=IFCDATEANDTIME(#7,#8);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'WS',$,$,'WS-1',#7,$,$,$,$,#9,#6,.PLANNED.,$);
            """));
        for (int i = 0; i < 2; i++)
        {
            var schedule = Assert.Single(model.WorkSchedules);
            var day = new DateTime(2050, 4, 2);
            Assert.Equal((day, DateTimeKind.Unspecified), (schedule.CreationDate, schedule.CreationDate.Kind));
            Assert.Equal((day.AddHours(10.5), DateTimeKind.Unspecified), (schedule.StartTime!.Value, schedule.StartTime.Value.Kind));
            Assert.Equal((day.AddHours(10.5), DateTimeKind.Utc), (schedule.FinishTime!.Value, schedule.FinishTime.Value.Kind));

            string saved = model.ToStepString();
            var step = Step(saved);
            var written = Assert.Single(step.Entities.Values, e => e.Type == "IFCWORKSCHEDULE");
            StepEntity LocalTime(int index) => step.Find(step.Find(written.GetRef(index))!.GetRef(1))!;
            Assert.Equal("IFCCALENDARDATE", step.Find(written.GetRef(6))!.Type);
            Assert.Null(LocalTime(11).GetRaw(3));
            Assert.Equal(["3", "$", ".AHEAD."], step.Find(LocalTime(12).GetRef(3))!.Arguments);
            model = Open(saved);
        }
    }

    [Fact]
    public void SaveAndOpen_KeepsScheduleDateSelectionsAndOptionalClockFieldsUntilEdited()
    {
        var model = Open(File("""
            #4=IFCCALENDARDATE(2,4,2050);
            #5=IFCLOCALTIME(10,$,$,$,1);
            #6=IFCDATEANDTIME(#4,#5);
            #7=IFCCOORDINATEDUNIVERSALTIMEOFFSET(3,30,.AHEAD.);
            #8=IFCLOCALTIME(13,25,0.125,#7,$);
            #9=IFCDATEANDTIME(#4,#8);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'WS',$,$,'WS-1',#9,$,$,$,$,#6,#4,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Build',$,$,'A',$,$,.F.,$);
            #12=IFCSCHEDULETIMECONTROL('0000000000000000000012',$,$,$,$,$,$,$,#6,$,$,$,#4,$,$,$,$,$,$,$,$,$,$);
            #13=IFCRELASSIGNSTASKS('0000000000000000000013',$,$,$,(#11),$,#10,#12);
            """));
        for (int i = 0; i < 2; i++)
        {
            string saved = model.ToStepString();
            var step = Step(saved);
            var work = Assert.Single(step.Entities.Values, e => e.Type == "IFCWORKSCHEDULE");
            var time = Assert.Single(step.Entities.Values, e => e.Type == "IFCSCHEDULETIMECONTROL");
            foreach (var (owner, start, finish) in new[] { (work, 11, 12), (time, 8, 12) })
            {
                Assert.Equal(["10", "$", "$", "$", "1"], step.Find(step.Find(owner.GetRef(start))!.GetRef(1))!.Arguments);
                Assert.Equal("IFCCALENDARDATE", step.Find(owner.GetRef(finish))!.Type);
            }
            var zoned = step.Find(step.Find(work.GetRef(6))!.GetRef(1))!;
            Assert.Equal(["13", "25", "0.125"], zoned.Arguments.Take(3));
            Assert.Equal(["3", "30", ".AHEAD."], step.Find(zoned.GetRef(3))!.Arguments);
            model = Open(saved);
        }

        var schedule = Assert.Single(model.WorkSchedules);
        schedule.StartTime = DateTime.SpecifyKind(schedule.StartTime!.Value, DateTimeKind.Utc);
        schedule.RootTasks[0].Time!.PlannedStartDate = schedule.StartTime.Value.AddHours(2);
        var edited = Step(model.ToStepString());
        foreach (var (type, field, hour) in new[] { ("IFCWORKSCHEDULE", 11, 9), ("IFCSCHEDULETIMECONTROL", 8, 11) })
        {
            var owner = Assert.Single(edited.Entities.Values, e => e.Type == type);
            var clock = edited.Find(edited.Find(owner.GetRef(field))!.GetRef(1))!;
            Assert.Equal(hour, clock.GetInt(0));
            Assert.Equal(["0", "$", ".AHEAD."], edited.Find(clock.GetRef(3))!.Arguments);
            Assert.Null(clock.GetRaw(4));
        }
    }

    [Theory]
    [InlineData(10, 0)]
    [InlineData(11, 1)]
    public void Open_ComparesTaskTimesByTheirDatesNotByTheRecordsThatGiveThem(int secondHour, int warnings)
    {
        var model = Open(File($"""
            #4=IFCCALENDARDATE(2,4,2050);
            #5=IFCLOCALTIME(10,0,0.,$,$);
            #3=IFCDATEANDTIME(#4,#5);
            #7=IFCCALENDARDATE(2,4,2050);
            #8=IFCLOCALTIME({secondHour},0,0.,$,$);
            #6=IFCDATEANDTIME(#7,#8);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'A',$,$,'A',#3,$,$,$,$,#3,$,.PLANNED.,$);
            #11=IFCWORKSCHEDULE('0000000000000000000011',$,'B',$,$,'B',#3,$,$,$,$,#3,$,.PLANNED.,$);
            #12=IFCTASK('0000000000000000000012',$,'Build',$,$,'A',$,$,.F.,$);
            #13=IFCSCHEDULETIMECONTROL('0000000000000000000013',$,$,$,$,$,$,$,#3,$,$,$,$,$,$,$,$,$,$,#3,$,$,$);
            #14=IFCSCHEDULETIMECONTROL('0000000000000000000014',$,$,$,$,$,$,$,#3,$,$,$,$,$,$,$,$,$,$,#6,$,$,$);
            #15=IFCRELASSIGNSTASKS('0000000000000000000015',$,$,$,(#12),$,#10,#13);
            #16=IFCRELASSIGNSTASKS('0000000000000000000016',$,$,$,(#12),$,#11,#14);
            """));
        Assert.Equal(warnings, model.ScheduleImportWarnings.Count);
    }

    [Theory]
    [InlineData("UnitRate", ".ESTIMATE.", 0)]
    [InlineData("Quoted", ".ESTIMATE.", 0)]
    [InlineData("Quoted", ".SCHEDULEOFRATES.", 0)]
    public void SaveAndOpen_KeepARatePerNamedLengthUnitWithoutAQuantity(string name, string scheduleType, double total)
    {
        var model = Open(File(CostSchedule.Replace(".ESTIMATE.", scheduleType, StringComparison.Ordinal) + $"""
            #2=IFCUNITASSIGNMENT((#4,#5));
            #4=IFCCONTEXTDEPENDENTUNIT(#6,.LENGTHUNIT.,'panel-length');
            #5=IFCMONETARYUNIT(.EUR.);
            #6=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #30=IFCCOSTVALUE('{name}',$,IFCMONETARYMEASURE(100.),#31,$,$,'{name}',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#4);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            """));
        for (int i = 0; i < 2; i++)
        {
            Assert.Empty(model.CostImportWarnings);
            var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
            Assert.Equal(total, item.TotalCost);
            if (name == "UnitRate") Assert.Equal((50d, "panel-length"), (item.UnitRate, item.UnitBasis));

            string saved = model.ToStepString();
            var step = Step(saved);
            var value = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
            Assert.Equal("IFCMONETARYMEASURE(100.)", value.GetRaw(2));
            var basis = Assert.IsType<StepEntity>(step.Find(value.GetRef(3)));
            var unit = Assert.IsType<StepEntity>(step.Find(basis.GetRef(1)));
            Assert.Equal(("IFCLENGTHMEASURE(2.)", "IFCCONTEXTDEPENDENTUNIT", ".LENGTHUNIT.", "panel-length"),
                (basis.GetRaw(0), unit.Type, unit.GetRaw(1), unit.GetString(2)));
            Assert.Equal(["1", "0", "0", "0", "0", "0", "0"], step.Find(unit.GetRef(0))!.Arguments);
            model = Open(saved);
        }
    }

    // The second value's basis is negative, so only the unit rate is imported and saved
    [Fact]
    public void SaveAndOpen_TakeTheOnlyImportedValueAsTheUnitRateBothTimes()
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(23.),#31,$,$,'UnitRate',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            #32=IFCCOSTVALUE('Fee',$,IFCMONETARYMEASURE(7.),#33,$,$,'Fee',$);
            #33=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(-1.),#3);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #35=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000035',$,$,$,(#21),#32);
            """));
        Assert.Contains("#32", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
        foreach (var version in new[] { model, Open(model.ToStepString()) })
        {
            var item = Assert.Single(Assert.Single(version.CostSchedules).RootCostItems);
            Assert.Equal((11.5, "m", 0d), (item.UnitRate, item.UnitBasis, item.TotalCost));
        }
    }

    [Fact]
    public void Open_TakesADaylightSavingOffsetOffTheLocalTime()
    {
        var model = Open(File("""
            #7=IFCCALENDARDATE(2,4,2026);
            #8=IFCCOORDINATEDUNIVERSALTIMEOFFSET(0,$,.AHEAD.);
            #9=IFCLOCALTIME(10,0,0.,#8,1);
            #6=IFCDATEANDTIME(#7,#9);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'WS',$,$,'WS-1',#6,$,$,$,$,#6,$,.PLANNED.,$);
            """));
        Assert.Equal(new DateTime(2026, 4, 2, 9, 0, 0, DateTimeKind.Utc), Assert.Single(model.WorkSchedules).StartTime);
    }

    [Fact]
    public void Save_WritesSecondsUnderAMinuteWithoutRoundingIntoTheNext()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var created = new DateTime(2026, 1, 1, 8, 1, 0, DateTimeKind.Utc).AddTicks(-1);
        model.AddWorkSchedule("Works").CreationDate = created;
        string text = model.ToStepString();
        var seconds = Assert.Single(Step(text).Entities.Values, e => e.Type == "IFCLOCALTIME").GetReal(2)!.Value;
        Assert.InRange(seconds, 59, 59.99999999);
        Assert.Equal(created, Open(text).WorkSchedules[0].CreationDate);
    }

    [Fact]
    public void Open_TakesTheRootTasksInTheOrderOfTheFile()
    {
        var model = Open(File("""
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'WS',$,$,'WS-1',$,$,$,$,$,$,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'First',$,$,'A',$,$,.F.,$);
            #12=IFCTASK('0000000000000000000012',$,'Second',$,$,'B',$,$,.F.,$);
            #21=IFCRELASSIGNSTASKS('0000000000000000000021',$,$,$,(#11),$,#10,$);
            #20=IFCRELASSIGNSTOCONTROL('0000000000000000000020',$,$,$,(#12),$,#10);
            """));
        Assert.Equal(["First", "Second"], Assert.Single(model.WorkSchedules).RootTasks.Select(t => t.Name));
    }

    [Fact]
    public void Open_ReportsATotalFloatThatIsOutOfRangeAndReadsTheRest()
    {
        var model = Open(File("""
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'WS',$,$,'WS-1',$,$,$,$,1.E+12,$,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Build',$,$,'A',$,$,.F.,$);
            #12=IFCSCHEDULETIMECONTROL('0000000000000000000012',$,$,$,$,$,$,$,$,$,$,$,$,1.E+300,$,$,$,$,$,$,$,$,$);
            #13=IFCRELASSIGNSTASKS('0000000000000000000013',$,$,$,(#11),$,#10,#12);
            """));
        var schedule = Assert.Single(model.WorkSchedules);
        Assert.Null(schedule.TotalFloat);
        Assert.Equal("Build", Assert.Single(schedule.RootTasks).Name);
        Assert.Equal(2, model.ScheduleImportWarnings.Count);
        Assert.Contains(model.ScheduleImportWarnings, w => w.StartsWith("IFCWORKSCHEDULE #10", StringComparison.Ordinal));
        Assert.Contains(model.ScheduleImportWarnings, w => w.StartsWith("IFCSCHEDULETIMECONTROL #12", StringComparison.Ordinal));
    }

    [Fact]
    public void SaveAndOpen_WriteATaskInTwoSchedulesOnceWithOneTime()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var task = model.AddWorkSchedule("Main").AddTask("Pour", "A", BuildStart, BuildStart.AddHours(8));
        model.AddWorkSchedule("Lookahead").RootTasks.Add(task);
        string text = model.ToStepString();
        var step = Step(text);
        int pour = Assert.Single(step.Entities.Values, e => e.Type == "IFCTASK").Id;
        var assignments = step.Entities.Values.Where(e => e.Type == "IFCRELASSIGNSTASKS" && e.GetRefList(4).Contains(pour)).ToList();
        Assert.Equal(2, assignments.Count);
        // A time control belongs to one assignment, so each schedule's assignment has one of its own for the same time
        var times = step.Entities.Values.Where(e => e.Type == "IFCSCHEDULETIMECONTROL").ToList();
        Assert.Equal(2, times.Count);
        Assert.Equal(times.Select(t => t.Id).Order(), assignments.Select(a => a.GetRef(7)!.Value).Order());
        Assert.Equal(times[0].Arguments.Skip(1), times[1].Arguments.Skip(1));

        var reopened = Open(text);
        Assert.Empty(reopened.ScheduleImportWarnings);
        Assert.Same(reopened.WorkSchedules[0].RootTasks[0], reopened.WorkSchedules[1].RootTasks[0]);
        Assert.Equal(BuildStart, reopened.WorkSchedules[1].RootTasks[0].Time!.PlannedStartDate);
    }

    [Fact]
    public void Open_TakesATaskTimeFromAnImportedScheduleInFileOrder()
    {
        var model = Open(File("""
            #7=IFCCALENDARDATE(2,4,2026);
            #8=IFCLOCALTIME(10,0,0.,$,$);
            #9=IFCLOCALTIME(13,0,0.,$,$);
            #5=IFCDATEANDTIME(#7,#8);
            #6=IFCDATEANDTIME(#7,#9);
            #10=IFCWORKPLAN('0000000000000000000010',$,'Plan',$,$,'P',#5,$,$,$,$,#5,$);
            #11=IFCWORKSCHEDULE('0000000000000000000011',$,'B',$,$,'B',#5,$,$,$,$,#5,$,.PLANNED.,$);
            #12=IFCTASK('0000000000000000000012',$,'Build',$,$,'A',$,$,.F.,$);
            #14=IFCSCHEDULETIMECONTROL('0000000000000000000014',$,$,$,$,$,$,$,#6,$,$,$,$,$,$,$,$,$,$,$,$,$,$);
            #13=IFCSCHEDULETIMECONTROL('0000000000000000000013',$,$,$,$,$,$,$,#5,$,$,$,$,$,$,$,$,$,$,$,$,$,$);
            #31=IFCRELASSIGNSTASKS('0000000000000000000031',$,$,$,(#12),$,#10,#13);
            #30=IFCRELASSIGNSTASKS('0000000000000000000030',$,$,$,(#12),$,#11,#14);
            """));
        var task = Assert.Single(Assert.Single(model.WorkSchedules).RootTasks);
        Assert.Equal(new DateTime(2026, 4, 2, 13, 0, 0, DateTimeKind.Utc), task.Time!.PlannedStartDate);
        Assert.Empty(model.ScheduleImportWarnings);
    }

    [Fact]
    public void Open_PricesEachRateByTheQuantityOfItsOwnKind()
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#4,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Kerb',$,IFCMONETARYMEASURE(100.),#31,$,$,'Material',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            #32=IFCCOSTVALUE('Paving',$,IFCMONETARYMEASURE(30.),#33,$,$,'Material',$);
            #33=IFCMEASUREWITHUNIT(IFCAREAMEASURE(1.),#4);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #35=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000035',$,$,$,(#21),#32);
            #36=IFCQUANTITYLENGTH('Length',$,$,5.);
            #37=IFCQUANTITYAREA('Area',$,$,12.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36,#37));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal([250.0, 360.0], item.CostValues.Select(v => v.Amount));
        string text = model.ToStepString();
        Assert.Contains(model.CostImportWarnings, w => w.Contains("IFCQUANTITYAREA", StringComparison.Ordinal) && w.Contains("Paving", StringComparison.Ordinal));
        Assert.Equal(610d, Open(text).CostSchedules[0].GetTotalCost());
    }

    [Fact]
    public void SaveAndOpen_DoesNotApplyTheSurvivingAreaRateToTheLengthQuantity()
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#4,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #6=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #7=IFCCONTEXTDEPENDENTUNIT(#6,.LENGTHUNIT.,'panel-length');
            #30=IFCCOSTVALUE('Kerb',$,IFCMONETARYMEASURE(100.),#31,$,$,'Material',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#7);
            #32=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(100.),#33,$,$,'UnitRate',$);
            #33=IFCMEASUREWITHUNIT(IFCAREAMEASURE(2.),#4);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #35=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000035',$,$,$,(#21),#32);
            #36=IFCQUANTITYLENGTH('Length',$,#3,5.);
            #37=IFCQUANTITYAREA('Area',$,#4,7.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36,#37));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        Assert.Contains(model.CostImportWarnings, w => w.Contains("#30", StringComparison.Ordinal) && w.Contains("not imported", StringComparison.Ordinal));
        Assert.Equal(350d, model.CostSchedules[0].GetTotalCost());
        string text = model.ToStepString();
        var step = Step(text);
        Assert.Equal(5d, Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYLENGTH").GetReal(3));
        Assert.Null(Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE").GetRef(3));
        Assert.Equal(350d, Open(text).CostSchedules[0].GetTotalCost());
    }

    [Theory]
    [InlineData("Kerb", "1.E+308", "1.E+100", "1.E-300", 1e-92)]
    [InlineData("Kerb", "1.E-308", "1.E-308", "1.E+308", 1e308)]
    [InlineData("UnitRate", "1.E+308", "1.E+100", "1.E-300", 1e-92)]
    [InlineData("UnitRate", "1.E-308", "1.E-308", "1.E+308", 1e308)]
    [InlineData("UnitRate", "1.E-300", "1.E+100", "1.E+300", 1e-100)]
    [InlineData("UnitRate", "1.E+308", "0.1", "0.01", 1e307)]
    public void SaveAndOpen_ExtendsNamedUnitAmountsWithoutIntermediateUnderflowOrOverflow(string name, string amount, string basis, string takeoff, double expected)
    {
        var model = Open(File(CostSchedule + $"""
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCCONTEXTDEPENDENTUNIT(#6,.LENGTHUNIT.,'panel-length');
            #5=IFCMONETARYUNIT(.EUR.);
            #6=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #30=IFCCOSTVALUE('{name}',$,IFCMONETARYMEASURE({amount}),#31,$,$,'{name}',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE({basis}),#3);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #36=IFCQUANTITYLENGTH('Length',$,#3,{takeoff});
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        for (int i = 0; i < 2; i++)
        {
            Assert.Empty(model.CostImportWarnings);
            Assert.InRange(model.CostSchedules[0].GetTotalCost() / expected, 1 - 1e-14, 1 + 1e-14);
            string saved = model.ToStepString();
            var step = Step(saved);
            var value = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
            var savedBasis = step.Find(value.GetRef(3))!;
            var quantity = Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYLENGTH");
            Assert.Equal("panel-length", step.Find(savedBasis.GetRef(1))!.GetString(2));
            Assert.Equal("panel-length", step.Find(quantity.GetRef(2))!.GetString(2));
            model = Open(saved);
        }
    }

    [Fact]
    public void SaveAndOpen_KeepTheBasisOfARateWithoutAQuantity()
    {
        var model = Open(File("""
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,$,$,$,$,$,$,$,'CS',.SCHEDULEOFRATES.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Kerb',$,$);
            #22=IFCRELSCHEDULESCOSTITEMS('0000000000000000000022',$,$,$,(#21),$,#20);
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Kerb',$,IFCMONETARYMEASURE(100.),#31,$,$,'Material',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            """));
        var value = Assert.Single(Assert.Single(Assert.Single(model.CostSchedules).RootCostItems).CostValues);
        Assert.Equal((100.0, "m"), (value.Amount, value.UnitBasis));
        // A schedule of rates lists the rate, and bills nothing for it
        Assert.Equal(0, model.CostSchedules[0].GetTotalCost());
        string text = model.ToStepString();
        var step = Step(text);
        var written = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
        Assert.Equal("IFCLENGTHMEASURE(2.)", step.Find(written.GetRef(3))!.Arguments[0]);
        var reopened = Assert.Single(Open(text).CostSchedules);
        Assert.Equal((100.0, 0.0), (Assert.Single(Assert.Single(reopened.RootCostItems).CostValues).Amount, reopened.GetTotalCost()));
    }

    [Fact]
    public void Open_RefusesAnAmountThatOverflowsForItsQuantity()
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Kerb',$,IFCMONETARYMEASURE(1.E+308),#31,$,$,'Material',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #36=IFCQUANTITYLENGTH('Length',$,$,5.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        Assert.Empty(Assert.Single(Assert.Single(model.CostSchedules).RootCostItems).CostValues);
        Assert.Contains("out of range", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
        Assert.DoesNotContain("Infinity", model.ToStepString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Open_ExtendsAnAmountWhoseConvertedBasisOverflows()
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.LENGTHUNIT.,.KILO.,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Kerb',$,IFCMONETARYMEASURE(1.E+308),#31,$,$,'Material',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(1.E+306),#4);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #36=IFCQUANTITYLENGTH('Length',$,$,10.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        Assert.Equal(1.0, Assert.Single(model.CostSchedules).GetTotalCost(), 12);
        Assert.Contains("cannot be saved", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
        Assert.Equal(1.0, Assert.Single(Open(model.ToStepString()).CostSchedules).GetTotalCost(), 12);
    }

    [Fact]
    public void SaveAndOpen_UseTheTrimmedBasisForTheRateAndItsQuantity()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc2x3);
        model.AddCostSchedule("Costs", "EUR").AddCostItem("Kerb", "K1", 100, 5, " m ");
        var step = Step(model.ToStepString());
        Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYLENGTH");
        Assert.Equal(500, Assert.Single(Assert.Single(Open(model.ToStepString()).CostSchedules).RootCostItems).TotalCost, 9);
    }

    [Fact]
    public void Save_ReportsACurrencyThatIfc2x3CannotName()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc2x3);
        model.AddCostSchedule("Costs", "EUR").AddCostItem("Labour").AddCostValue(120, "RUB", "Labour");
        model.ToStepString();
        Assert.Contains("RUB", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
    }

    [Fact]
    public void SaveOpenSave_KeepTheCurrencyOfAUserDefinedSchedule()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc2x3);
        model.AddCostSchedule("Europe", "EUR", IfcCostScheduleType.Estimate);
        var review = model.AddCostSchedule("Review", "USD", IfcCostScheduleType.UserDefined);
        review.ObjectType = "Tender review";
        var reopened = Open(Open(model.ToStepString()).ToStepString());
        Assert.Equal(("USD", "Tender review"), (reopened.CostSchedules[1].Currency, reopened.CostSchedules[1].ObjectType));
    }

    [Fact]
    public void SaveOpenSave_KeepATickOfDurationAndTheLongestFloat()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var works = model.AddWorkSchedule("Works");
        works.TotalFloat = TimeSpan.MaxValue;
        works.AddTask("Tap", "A", BuildStart, BuildStart.AddTicks(1));
        var reopened = Open(Open(model.ToStepString()).ToStepString());
        Assert.Equal(TimeSpan.MaxValue, reopened.WorkSchedules[0].TotalFloat);
        var task = reopened.WorkSchedules[0].RootTasks[0];
        Assert.Equal(TimeSpan.FromTicks(1), task.Time!.Duration);
        Assert.Equal(".F.", Assert.Single(Step(reopened.ToStepString()).Entities.Values, e => e.Type == "IFCTASK").Arguments[8]);
    }

    // A value named UnitRate is the item's unit rate only when it prices the whole line; among other values it is billed
    // as one of them
    [Fact]
    public void SaveAndOpen_BillEveryRateWhenOneOfSeveralIsNamedUnitRate()
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#4,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Kerb',$,IFCMONETARYMEASURE(100.),#31,$,$,'Material',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            #32=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(30.),#33,$,$,'UnitRate',$);
            #33=IFCMEASUREWITHUNIT(IFCAREAMEASURE(1.),#4);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #35=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000035',$,$,$,(#21),#32);
            #36=IFCQUANTITYLENGTH('Length',$,$,5.);
            #37=IFCQUANTITYAREA('Area',$,$,12.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36,#37));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Null(item.UnitRate);
        Assert.Equal([250.0, 360.0], item.CostValues.Select(v => v.Amount));
        Assert.Equal(610, item.TotalCost);
        Assert.Equal(610, Assert.Single(Assert.Single(Open(model.ToStepString()).CostSchedules).RootCostItems).TotalCost);
    }

    // An item built with a rate and values of its own bills the values; IFC2X3 keeps that rate in IfcIO's property set,
    // where it is not billed
    [Fact]
    public void SaveAndOpen_KeepAnUnbilledRateBesideTheValuesItsItemBills()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var item = model.AddCostSchedule("Costs", "EUR").AddCostItem("Concrete", "C1", 100, 5, "m3");
        item.AddCostValue(40, "EUR", "Labour");
        var step = Step(model.ToStepString());
        Assert.DoesNotContain(step.Entities.Values, e => e.Type == "IFCCOSTVALUE" && e.GetString(0) == "UnitRate");
        var reopened = Assert.Single(Assert.Single(Open(model.ToStepString()).CostSchedules).RootCostItems);
        Assert.Equal((100.0, 5.0, "m3", 40.0), (reopened.UnitRate!.Value, reopened.Quantity!.Value, reopened.UnitBasis, reopened.TotalCost));
    }

    [Fact]
    public void Open_ReportsAnItemWhoseValuesAreInTwoCurrencies()
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#5));
            #4=IFCMONETARYUNIT(.USD.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Fee',$,IFCMONETARYMEASURE(50.),$,$,$,'Fee',$);
            #31=IFCCOSTVALUE('Labour',$,#32,$,$,$,'Labour',$);
            #32=IFCMEASUREWITHUNIT(IFCMONETARYMEASURE(50.),#4);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #35=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000035',$,$,$,(#21),#31);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal([(50.0, "EUR"), (50.0, "USD")], item.CostValues.Select(v => (v.Amount, v.Currency)));
        Assert.Contains("EUR, USD", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Save_ReportsACurrencyThatIfc2x3CannotNameWithoutAProjectCurrency()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        model.AddCostSchedule("Costs", "RUB").AddCostItem("Kerb", "K1", 50, 5, "m");
        model.ToStepString();
        string warning = Assert.Single(model.SaveWarnings);
        Assert.Contains("RUB", warning, StringComparison.Ordinal);
        Assert.Contains("schedule's currency property", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveAndOpen_WriteSmallMeasuresToTheirFullPrecision()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        var schedule = model.AddWorkSchedule("Works");
        var dig = schedule.AddTask("Dig", "A", BuildStart, BuildStart.AddHours(8));
        dig.Time!.Completion = 2e-7;
        var pour = schedule.AddTask("Pour", "B", BuildStart.AddHours(8), BuildStart.AddHours(16));
        dig.AddSuccessor(pour, IfcSequenceType.FinishToStart, TimeSpan.FromTicks(1));
        model.AddCostSchedule("Costs", "EUR").AddCostItem("Cable", "C1", 1e9, 1e-9, "m");
        string text = model.ToStepString();
        var step = Step(text);
        Assert.Equal("2.E-07", step.Entities.Values.Single(e => e.Type == "IFCSCHEDULETIMECONTROL" && e.Arguments[22] != "$").Arguments[22]);
        Assert.Equal("1.E-07", Assert.Single(step.Entities.Values, e => e.Type == "IFCRELSEQUENCE").Arguments[6]);
        Assert.Equal("1.E-09", Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYLENGTH").Arguments[3]);

        var reopened = Open(text);
        var tasks = reopened.WorkSchedules[0].RootTasks;
        Assert.Equal(2e-7, tasks[0].Time!.Completion);
        Assert.Equal(TimeSpan.FromTicks(1), Assert.Single(tasks[0].Successors).TimeLag);
        Assert.Equal(1.0, Assert.Single(reopened.CostSchedules[0].RootCostItems).TotalCost, 12);
    }

    [Theory]
    [InlineData("$", null)]
    [InlineData("'Net cut length'", "Net cut length")]
    [InlineData("'kg'", "kg")]
    public void SaveAndOpen_DeriveTheKindOfAnUnpricedQuantityFromItsEntity(string description, string? expectedDescription)
    {
        var model = Open(File(CostSchedule + $"""
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #36=IFCQUANTITYLENGTH('Length',{description},#4,5000.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal((5.0, "m"), (item.Quantity!.Value, item.UnitBasis));
        string saved = model.ToStepString();
        foreach (string version in new[] { saved, Open(saved).ToStepString() })
        {
            var step = Step(version);
            var quantity = Assert.Single(step.Entities.Values, e => e.Type.StartsWith("IFCQUANTITY", StringComparison.Ordinal));
            Assert.Equal(("IFCQUANTITYLENGTH", "5.", expectedDescription), (quantity.Type, quantity.Arguments[3], quantity.GetString(1)));
            var unit = Assert.IsType<StepEntity>(step.Find(quantity.GetRef(2)));
            Assert.Equal(("$", ".METRE."), (unit.Arguments[2], unit.Arguments[3]));
        }
    }

    [Theory]
    [InlineData("Client estimate")]
    [InlineData("BIM")]
    [InlineData("CAD")]
    public void SaveAndOpen_KeepAnObjectTypeOnAStandardSchedule(string label)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#5));
            #5=IFCMONETARYUNIT(.EUR.);
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,'{label}',$,$,$,$,$,$,'CS',.ESTIMATE.);
            """));
        var schedule = Assert.Single(model.CostSchedules);
        Assert.Equal(("EUR", label), (schedule.Currency, schedule.ObjectType));
        var unchanged = Assert.Single(Open(model.ToStepString()).CostSchedules);
        Assert.Equal(("EUR", label), (unchanged.Currency, unchanged.ObjectType));
        schedule.Currency = "GBP";
        var reopened = Assert.Single(Open(model.ToStepString()).CostSchedules);
        Assert.Equal(("GBP", label, IfcCostScheduleType.Estimate), (reopened.Currency, reopened.ObjectType, reopened.ScheduleType));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_RefusesConflictingDefaultCurrenciesForASharedRate(bool reverse)
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc2x3);
        var eur = model.AddCostSchedule("Euro estimate", "EUR");
        var gbp = model.AddCostSchedule("Sterling estimate", "GBP");
        var item = eur.AddCostItem("Shared work", unitRate: 100, quantity: 5, unitBasis: "m");
        gbp.AddCostItem("Group").SubCostItems.Add(item);
        if (reverse) model.CostSchedules.Reverse();
        Assert.Equal((500d, "EUR"), (eur.GetTotalCost(out var eurCurrency), eurCurrency));
        Assert.Equal((500d, "GBP"), (gbp.GetTotalCost(out var gbpCurrency), gbpCurrency));

        using var output = new MemoryStream();
        var error = Assert.Throws<InvalidOperationException>(() => model.Save(output));
        Assert.Contains("Shared work", error.Message, StringComparison.Ordinal);
        Assert.Contains("EUR", error.Message, StringComparison.Ordinal);
        Assert.Contains("GBP", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, output.Length);
        // A blank currency is the schedule's, as an unset one is
        item.UnitRateCurrency = " ";
        Assert.Throws<InvalidOperationException>(() => model.Save(output));

        item.UnitRateCurrency = "CHF";
        var reopened = Open(model.ToStepString());
        Assert.All(reopened.CostSchedules, schedule => Assert.Equal((500d, "CHF"), (schedule.GetTotalCost(out var currency), currency)));
        item.UnitRateCurrency = null;
        gbp.Currency = "EUR";
        reopened = Open(model.ToStepString());
        Assert.All(reopened.CostSchedules, schedule => Assert.Equal((500d, "EUR"), (schedule.GetTotalCost(out var currency), currency)));
    }

    [Fact]
    public void Save_UsesASchedulePropertyForAnIfc2x3CurrencyOverride()
    {
        var model = IfcModel.Create("P", IfcSchema.Ifc2x3);
        model.AddCostSchedule("Base", "EUR");
        model.AddCostSchedule("Alternate", "GBP");
        string text = model.ToStepString();
        var step = Step(text);
        var alternate = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTSCHEDULE" && e.GetString(2) == "Alternate");
        Assert.Null(alternate.GetString(4));
        var set = Assert.Single(step.Entities.Values, e => e.Type == "IFCPROPERTYSET" && e.GetString(2) == "IfcIO_CostSchedule");
        Assert.Contains(step.Entities.Values, e => e.Type == "IFCRELDEFINESBYPROPERTIES" && e.GetRef(5) == set.Id && e.GetRefList(4).Contains(alternate.Id));
        Assert.Equal("IFCLABEL('GBP')", step.Find(Assert.Single(set.GetRefList(4)))!.GetRaw(2));
        Assert.Equal(["EUR", "GBP"], Open(text).CostSchedules.Select(s => s.Currency));
    }

    [Theory]
    [InlineData("'0000000000000000000020'")]
    [InlineData("'EST-041'")]
    public void Open_DoesNotTreatANativeScheduleLabelAsItsCurrency(string identifier)
    {
        var model = Open(File($"""
            #2=IFCUNITASSIGNMENT((#5));
            #5=IFCMONETARYUNIT(.EUR.);
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,'GBP',$,$,$,$,$,$,{identifier},.ESTIMATE.);
            """));
        foreach (var version in new[] { model, Open(model.ToStepString()) })
        {
            var schedule = Assert.Single(version.CostSchedules);
            Assert.Equal(("EUR", "GBP"), (schedule.Currency, schedule.ObjectType));
        }
    }

    [Theory]
    [InlineData(".T.")]
    [InlineData(".F.")]
    public void SaveAndOpen_KeepTheExplicitMilestoneWithAnInferredDuration(string flag)
    {
        var model = Open(File($"""
            #7=IFCCALENDARDATE(2,4,2050);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Works',$,$,'A',#7,$,$,$,$,#7,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Handover',$,$,'A',$,$,{flag},$);
            #12=IFCSCHEDULETIMECONTROL('0000000000000000000012',$,$,$,$,$,$,$,#7,$,$,$,#7,$,$,$,$,$,$,$,$,$,$);
            #13=IFCRELASSIGNSTASKS('0000000000000000000013',$,$,$,(#11),$,#10,#12);
            """));
        var task = Assert.Single(Assert.Single(model.WorkSchedules).RootTasks);
        Assert.Equal(TimeSpan.Zero, task.Time!.Duration);
        string saved = model.ToStepString();
        foreach (string text in new[] { saved, Open(saved).ToStepString() })
            Assert.Equal(flag, Assert.Single(Step(text).Entities.Values, e => e.Type == "IFCTASK").GetRaw(8));

        task.Time.Duration = TimeSpan.FromHours(1);
        Assert.Equal(".F.", Assert.Single(Step(model.ToStepString()).Entities.Values, e => e.Type == "IFCTASK").GetRaw(8));
    }

    [Theory]
    [InlineData("'Fixed work'")]
    [InlineData("'Construction'")]
    [InlineData("$")]
    public void SaveAndOpen_KeepTheNativeTaskObjectTypeUntilTheTaskTypeChanges(string label)
    {
        var model = Open(File($"""
            #7=IFCCALENDARDATE(2,4,2050);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Works',$,$,'A',#7,$,$,$,$,#7,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Build',$,{label},'A',$,$,.F.,$);
            #12=IFCRELASSIGNSTASKS('0000000000000000000012',$,$,$,(#11),$,#10,$);
            """));
        string saved = model.ToStepString();
        foreach (string text in new[] { saved, Open(saved).ToStepString() })
            Assert.Equal(label, Assert.Single(Step(text).Entities.Values, e => e.Type == "IFCTASK").Arguments[4]);

        var task = Assert.Single(Assert.Single(model.WorkSchedules).RootTasks);
        task.TaskType = IfcTaskType.Safety;
        Assert.Equal("SAFETY", Assert.Single(Step(model.ToStepString()).Entities.Values, e => e.Type == "IFCTASK").GetString(4));
    }

    [Fact]
    public void SaveAndOpen_KeepAMilestoneWhoseTimeGivesNoDuration()
    {
        var model = Open(File("""
            #7=IFCCALENDARDATE(2,4,2026);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'A',$,$,'A',#7,$,$,$,$,#7,$,.PLANNED.,$);
            #12=IFCTASK('0000000000000000000012',$,'Handover',$,$,'A',$,$,.T.,$);
            #13=IFCSCHEDULETIMECONTROL('0000000000000000000013',$,$,$,$,$,$,$,#7,$,$,$,#7,$,$,$,$,$,$,$,$,$,$);
            #15=IFCRELASSIGNSTASKS('0000000000000000000015',$,$,$,(#12),$,#10,#13);
            """));
        Assert.Equal(TimeSpan.Zero, Assert.Single(model.WorkSchedules[0].RootTasks).Time!.Duration);
        Assert.Equal(".T.", Assert.Single(Step(model.ToStepString()).Entities.Values, e => e.Type == "IFCTASK").Arguments[8]);
    }

    [Theory]
    [InlineData("PT0S", false, "0.", ".T.", false)]
    [InlineData(null, true, "0.", ".T.", false)]
    [InlineData("PT2H", false, "7200.", ".F.", false)]
    [InlineData("PT2H", true, "7200.", ".F.", false)]
    [InlineData("P1M", false, "$", ".F.", true)]
    [InlineData("PT0.00000001S", false, "1.E-08", ".F.", false)]
    public void Save_UsesTheWrittenDurationForTheMilestoneFlag(string? duration, bool zero, string seconds, string milestone, bool warn)
    {
        var model = IfcModel.Create("P", IfcSchema.Ifc2x3);
        var task = model.AddWorkSchedule("Works").AddTask("Handover");
        task.Time = new IfcTaskTime { ScheduleDuration = duration, Duration = zero ? TimeSpan.Zero : null };
        model.AddWorkSchedule("Parallel").RootTasks.Add(task);
        string text = model.ToStepString();
        if (warn) Assert.Contains("P1M", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
        else Assert.Empty(model.SaveWarnings);
        foreach (string version in new[] { text, Open(text).ToStepString() })
        {
            var step = Step(version);
            Assert.Equal(milestone, Assert.Single(step.Entities.Values, e => e.Type == "IFCTASK").Arguments[8]);
            var times = step.Entities.Values.Where(e => e.Type == "IFCSCHEDULETIMECONTROL").ToArray();
            Assert.Equal(2, times.Length);
            Assert.All(times, entity => Assert.Equal(seconds, entity.Arguments[13]));
        }
    }

    [Theory]
    [InlineData(".USERDEFINED.", "'Recovery'", ".USERDEFINED.")]
    [InlineData(".PLANNED.", "$", ".PLANNED.")]
    [InlineData(".USERDEFINED.", "$", "$")]
    public void SaveAndOpen_KeepTheIfc2x3WorkScheduleIdentifierAndControlType(string type, string label, string expectedType)
    {
        var model = Open(File($"""
            #7=IFCCALENDARDATE(2,4,2026);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Works',$,$,'SCH-37',#7,$,$,$,$,#7,$,{type},{label});
            """));
        string text = model.ToStepString();
        if (expectedType == "$") Assert.Contains("UserDefinedControlType", Assert.Single(model.SaveWarnings), StringComparison.Ordinal);
        else Assert.Empty(model.SaveWarnings);
        foreach (string version in new[] { text, Open(text).ToStepString() })
        {
            var schedule = Assert.Single(Step(version).Entities.Values, e => e.Type == "IFCWORKSCHEDULE");
            Assert.Equal(("SCH-37", expectedType, label), (schedule.GetString(5), schedule.Arguments[13], schedule.Arguments[14]));
        }
    }

    [Theory]
    [InlineData(true, "UnitRate", "IFCCOUNTMEASURE")]
    [InlineData(true, "Quoted", "IFCCOUNTMEASURE")]
    [InlineData(false, "UnitRate", "IFCCOUNTMEASURE")]
    [InlineData(false, "Catalogue", "IFCCOUNTMEASURE")]
    [InlineData(true, "Quoted", "IFCREAL")]
    [InlineData(true, "UnitRate", "IFCCONTEXTDEPENDENTMEASURE")]
    public void SaveAndOpen_KeepTheContextDependentBasisOfARate(bool hasQuantity, string name, string measure)
    {
        var model = Open(File(CostSchedule + $"""
            #2=IFCUNITASSIGNMENT((#5));
            #4=IFCCONTEXTDEPENDENTUNIT(#6,.USERDEFINED.,'pallet');
            #5=IFCMONETARYUNIT(.EUR.);
            #6=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #30=IFCCOSTVALUE('{name}',$,IFCMONETARYMEASURE(100.),#31,$,$,'{name}',$);
            #31=IFCMEASUREWITHUNIT({measure}(2.),#4);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            """ + (hasQuantity ? """
            #36=IFCQUANTITYCOUNT('Pallets',$,#4,5.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """ : "")));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        if (hasQuantity)
        {
            Assert.Equal((5.0, 250.0), (item.Quantity!.Value, item.TotalCost));
            if (name == "UnitRate") Assert.Equal(50.0, item.UnitRate);
            else Assert.Equal(250.0, Assert.Single(item.CostValues).Amount);
        }
        string saved = model.ToStepString();
        Assert.Equal(item.TotalCost, Assert.Single(Assert.Single(Open(saved).CostSchedules).RootCostItems).TotalCost);
        foreach (string version in new[] { saved, Open(saved).ToStepString() })
        {
            var step = Step(version);
            var rate = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
            Assert.Equal(name, rate.GetString(0));
            Assert.Equal("IFCMONETARYMEASURE(100.)", rate.GetRaw(2));
            var basis = Assert.IsType<StepEntity>(step.Find(rate.GetRef(3)));
            Assert.Equal("IFCCOUNTMEASURE(2.)", basis.GetRaw(0));
            var unit = Assert.IsType<StepEntity>(step.Find(basis.GetRef(1)));
            Assert.Equal(("IFCCONTEXTDEPENDENTUNIT", ".USERDEFINED.", "pallet"), (unit.Type, unit.GetRaw(1), unit.GetString(2)));
            if (hasQuantity)
            {
                var quantity = Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYCOUNT");
                Assert.Equal((unit.Id, 5d), (quantity.GetRef(2)!.Value, quantity.GetReal(3)!.Value));
            }
        }
    }

    [Theory]
    [InlineData(1, "bags")]
    [InlineData(0, "pallets")]
    public void Open_DoesNotExtendAGenericCountQuoteAgainstTheWrongUnit(int lengthExponent, string countUnit)
    {
        var model = Open(File(CostSchedule + $"""
            #4=IFCCONTEXTDEPENDENTUNIT(#6,.USERDEFINED.,'bags');
            #6=IFCDIMENSIONALEXPONENTS({lengthExponent},0,0,0,0,0,0);
            #7=IFCCONTEXTDEPENDENTUNIT(#8,.USERDEFINED.,'{countUnit}');
            #8=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #30=IFCCOSTVALUE('Rate',$,IFCMONETARYMEASURE(20.),#31,$,$,'Rate',$);
            #31=IFCMEASUREWITHUNIT(IFCREAL(1.),#4);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #36=IFCQUANTITYCOUNT('Count',$,#{(lengthExponent == 0 ? 7 : 4)},5.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal(0, item.TotalCost);
        if (lengthExponent != 0)
            Assert.Contains("cost value #30 not imported", Assert.Single(model.CostImportWarnings), StringComparison.Ordinal);
        else
        {
            Assert.Empty(model.CostImportWarnings);
            Assert.Equal((20d, "bags"), (Assert.Single(item.CostValues).Amount, item.CostValues[0].UnitBasis));
            item.UnitBasis = "bags";
            Assert.Contains("informational rate", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message);
        }
    }

    [Theory]
    [InlineData("UnitRate", true, "IFCLENGTHMEASURE", false)]
    [InlineData("UnitRate", true, "IFCCONTEXTDEPENDENTMEASURE", false)]
    [InlineData("Quoted", false, "IFCCONTEXTDEPENDENTMEASURE", true)]
    [InlineData("UnitRate", true, "IFCLENGTHMEASURE", true)]
    [InlineData("Quoted", false, "IFCPOSITIVELENGTHMEASURE", false)]
    [InlineData("Quoted", false, "IFCPOSITIVELENGTHMEASURE", true)]
    public void SaveAndOpen_KeepTheDimensionedContextBasisAndQuantity(string name, bool explicitUnit, string measure, bool separateUnits)
    {
        var model = Open(File(CostSchedule + $"""
            #2=IFCUNITASSIGNMENT((#4,#5));
            #4=IFCCONTEXTDEPENDENTUNIT(#6,.LENGTHUNIT.,'panel-length');
            #5=IFCMONETARYUNIT(.EUR.);
            #6=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #30=IFCCOSTVALUE('{name}',$,IFCMONETARYMEASURE(100.),#31,$,$,'{name}',$);
            #7=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #8=IFCCONTEXTDEPENDENTUNIT(#7,.LENGTHUNIT.,'panel-length');
            #31=IFCMEASUREWITHUNIT({measure}(2.),{(separateUnits ? "#8" : "#4")});
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #36=IFCQUANTITYLENGTH('Length',$,{(explicitUnit ? "#4" : "$")},5.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        string saved = model.ToStepString();
        var reopened = Open(saved);
        foreach (var version in new[] { model, reopened })
        {
            Assert.Empty(version.CostImportWarnings);
            var item = Assert.Single(Assert.Single(version.CostSchedules).RootCostItems);
            Assert.Equal(250, item.TotalCost);
            if (name == "UnitRate") Assert.Equal(50d, item.UnitRate);
        }
        foreach (string text in new[] { saved, reopened.ToStepString() })
        {
            var step = Step(text);
            var quantity = Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYLENGTH");
            var unit = Assert.IsType<StepEntity>(step.Find(quantity.GetRef(2)));
            Assert.Equal(("IFCCONTEXTDEPENDENTUNIT", ".LENGTHUNIT.", "panel-length"), (unit.Type, unit.GetRaw(1), unit.GetString(2)));
            Assert.Equal(["1", "0", "0", "0", "0", "0", "0"], step.Find(unit.GetRef(0))!.Arguments);
            Assert.Equal(5d, quantity.GetReal(3));
            var value = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
            Assert.Equal("IFCMONETARYMEASURE(100.)", value.GetRaw(2));
            var basis = Assert.IsType<StepEntity>(step.Find(value.GetRef(3)));
            Assert.Equal(($"{measure}(2.)", unit.Id), (basis.GetRaw(0), basis.GetRef(1)));
        }

        // Replacing the quoted value with a new per-panel rate does not change the quantity's unit.
        if (name == "Quoted")
        {
            var item = Assert.Single(Assert.Single(reopened.CostSchedules).RootCostItems);
            item.CostValues.Clear();
            item.UnitRate = 30;
            var edited = Assert.Single(Assert.Single(Open(reopened.ToStepString()).CostSchedules).RootCostItems);
            Assert.Equal(150, edited.TotalCost);
        }
    }

    [Theory]
    [InlineData("Fee", "Fee")]
    [InlineData("UnitRate", "Fee")]
    [InlineData("UnitRate", "UnitRate")]
    public void SaveAndOpen_AFlatFeeDoesNotPriceTheLengthRegardlessOfItsName(string name, string costType)
    {
        var model = Open(File(CostSchedule + $"""
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('{name}',$,IFCMONETARYMEASURE(40.),$,$,$,'{costType}',$);
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            #34=IFCQUANTITYLENGTH('Length',$,#3,5.);
            #35=IFCELEMENTQUANTITY('0000000000000000000035',$,'Quantity',$,$,(#34));
            #36=IFCRELDEFINESBYPROPERTIES('0000000000000000000036',$,$,$,(#21),#35);
            """));
        foreach (var version in new[] { model, Open(model.ToStepString()) })
        {
            var schedule = Assert.Single(version.CostSchedules);
            var item = Assert.Single(schedule.RootCostItems);
            Assert.Equal((40d, "EUR"), (schedule.GetTotalCost(), schedule.Currency));
            Assert.Null(item.UnitRate);
            Assert.Equal((5d, "m"), (item.Quantity, item.UnitBasis));
        }
        Assert.Single(Step(model.ToStepString()).Entities.Values, e => e.Type == "IFCQUANTITYLENGTH");
    }

    [Theory]
    [InlineData("RUB", false)]
    [InlineData("GBP", true)]
    public void Open_ReadsLegacyCurrencyTextRegardlessOfIfc2x3MonetaryEnum(string currency, bool writable)
    {
        var model = Open(File($"""
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'CS',$,'{currency}',$,$,$,$,$,'2050-04-02T00:00:00Z',$,.ESTIMATE.);
            #21=IFCCOSTITEM('0000000000000000000021',$,'Concrete',$,$,'C1');
            #22=IFCRELASSIGNSTOCONTROL('0000000000000000000022',$,$,$,(#21),$,#20);
            #30=IFCAPPLIEDVALUE('UnitRate','m',IFCMONETARYMEASURE(50.),$,$,$,'UnitRate',$,$,$);
            #31=IFCQUANTITYLENGTH('Quantity','m',$,5.);
            #32=IFCRELASSIGNSTOCONTROL('0000000000000000000032',$,$,$,(#30,#31),$,#21);
            """));
        var schedule = Assert.Single(model.CostSchedules);
        Assert.Equal((currency, 250d), (schedule.Currency, schedule.GetTotalCost()));
        Assert.Null(schedule.ObjectType);
        string saved = model.ToStepString();
        var units = Step(saved).Entities.Values.Where(e => e.Type == "IFCMONETARYUNIT");
        if (writable)
        {
            Assert.Equal($".{currency}.", Assert.Single(units).GetRaw(0));
            Assert.Empty(model.SaveWarnings);
        }
        else
        {
            Assert.Empty(units);
            Assert.Contains(model.SaveWarnings, warning => warning.Contains(currency, StringComparison.Ordinal));
        }
        var reopened = Assert.Single(Open(saved).CostSchedules);
        Assert.Equal((currency, 250d), (reopened.Currency, reopened.GetTotalCost()));
    }

    [Theory]
    [InlineData("0.5", 5e307, true)]
    [InlineData("1.", 2.5e307, false)]
    public void SaveAndOpen_KeepFiniteCostWhenThePerMetreRateOverflows(string denominator, double expected, bool overflows)
    {
        var model = Open(File(CostSchedule + $"""
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE(1.E+308),#31,$,$,'UnitRate',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE({denominator}),#3);
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            #34=IFCQUANTITYLENGTH('Length',$,#3,0.25);
            #35=IFCELEMENTQUANTITY('0000000000000000000035',$,'Quantity',$,$,(#34));
            #36=IFCRELDEFINESBYPROPERTIES('0000000000000000000036',$,$,$,(#21),#35);
            """));
        string saved = model.ToStepString();
        var reopened = Open(saved);
        foreach (var version in new[] { model, reopened })
        {
            Assert.Empty(version.CostImportWarnings);
            var item = Assert.Single(Assert.Single(version.CostSchedules).RootCostItems);
            Assert.Equal(expected, item.TotalCost);
            Assert.Equal(overflows ? null : 1e308, item.UnitRate);
            Assert.Equal(0.25, item.Quantity);
        }
        foreach (string text in new[] { saved, reopened.ToStepString() })
        {
            var step = Step(text);
            var value = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
            Assert.Equal("IFCMONETARYMEASURE(1.E+308)", value.GetRaw(2));
            var basis = Assert.IsType<StepEntity>(step.Find(value.GetRef(3)));
            Assert.Equal($"IFCLENGTHMEASURE({denominator})", basis.GetRaw(0));
            Assert.Equal(".METRE.", step.Find(basis.GetRef(1))!.GetRaw(3));
        }
    }

    [Fact]
    public void SaveAndOpen_WriteAnExplicitBasisForANewRatePerCount()
    {
        var model = IfcModel.Create("Costs", IfcSchema.Ifc2x3);
        model.AddCostSchedule("Costs", "EUR").AddCostItem("Delivery", unitRate: 10, quantity: 3);
        string text = model.ToStepString();
        var step = Step(text);
        var cost = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
        var basis = Assert.IsType<StepEntity>(step.Find(cost.GetRef(3)));
        var quantity = Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYCOUNT");
        Assert.Equal("IFCCOUNTMEASURE(1.)", basis.GetRaw(0));
        Assert.Equal(basis.GetRef(1), quantity.GetRef(2));
        var item = Assert.Single(Assert.Single(Open(text).CostSchedules).RootCostItems);
        Assert.Equal((10d, 3d, 30d), (item.UnitRate, item.Quantity, item.TotalCost));
    }

    [Fact]
    public void SaveAndOpen_KeepTheDatesAndConditionOfAnIfc2x3Charge()
    {
        var model = Open(File(CostSchedule + """
            #7=IFCCALENDARDATE(2,4,2050);
            #8=IFCCALENDARDATE(3,4,2050);
            #9=IFCCOORDINATEDUNIVERSALTIMEOFFSET(5,30,.AHEAD.);
            #10=IFCLOCALTIME(10,30,0.125,#9,$);
            #11=IFCDATEANDTIME(#8,#10);
            #30=IFCCOSTVALUE('Shutdown fee',$,IFCMONETARYMEASURE(40.),$,#7,#11,'Fee','During shutdown');
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            """));
        foreach (var version in new[] { model, Open(model.ToStepString()) })
        {
            Assert.Equal(40d, Assert.Single(version.CostSchedules).GetTotalCost());
            Assert.Contains(version.CostImportWarnings, warning => warning.Contains("applicability", StringComparison.Ordinal));
            var step = Step(version.ToStepString());
            var cost = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
            Assert.Equal("During shutdown", cost.GetString(7));
            var applicable = Assert.IsType<StepEntity>(step.Find(cost.GetRef(4)));
            Assert.Equal("IFCCALENDARDATE", applicable.Type);
            Assert.Equal(["2", "4", "2050"], applicable.Arguments);
            var fixedUntil = Assert.IsType<StepEntity>(step.Find(cost.GetRef(5)));
            Assert.Equal("IFCDATEANDTIME", fixedUntil.Type);
            Assert.Equal(["3", "4", "2050"], step.Find(fixedUntil.GetRef(0))!.Arguments);
            var time = Assert.IsType<StepEntity>(step.Find(fixedUntil.GetRef(1)));
            Assert.Equal((10, 30, 0.125), (time.GetInt(0), time.GetInt(1), time.GetReal(2)));
            Assert.Equal(["5", "30", ".AHEAD."], step.Find(time.GetRef(3))!.Arguments);
        }
    }

    [Theory]
    [InlineData(".T.")]
    [InlineData(".F.")]
    public void SaveAndOpen_KeepTheMilestoneFlagWithoutAddingATimeControl(string milestone)
    {
        var model = Open(File($"""
            #7=IFCCALENDARDATE(2,4,2050);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Works',$,$,'SCH-37',#7,$,$,$,$,#7,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Handover',$,$,'A',$,$,{milestone},$);
            #12=IFCRELASSIGNSTASKS('0000000000000000000012',$,$,$,(#11),$,#10,$);
            """));
        var task = Assert.Single(Assert.Single(model.WorkSchedules).RootTasks);
        Assert.Null(task.Time);
        var step = Step(model.ToStepString());
        Assert.Equal(milestone, Assert.Single(step.Entities.Values, e => e.Type == "IFCTASK").GetRaw(8));
        Assert.Null(Assert.Single(step.Entities.Values, e => e.Type == "IFCRELASSIGNSTASKS").GetRef(7));
    }

    [Fact]
    public void SaveAndOpen_KeepTheIfc2x3CostScheduleLocalIdentifier()
    {
        const string global = "0000000000000000000020";
        var model = Open(File(CostSchedule.Replace("'CS',.ESTIMATE.", "'EST-041',.ESTIMATE.", StringComparison.Ordinal)));
        string text = model.ToStepString();
        foreach (string version in new[] { text, Open(text).ToStepString() })
        {
            var schedule = Assert.Single(Step(version).Entities.Values, e => e.Type == "IFCCOSTSCHEDULE");
            Assert.Equal((global, "EST-041"), (schedule.GetString(0), schedule.GetString(11)));
        }
    }

    // IFC2X3 declares weight and time quantities and their measures, so these rates keep their kind and basis
    [Theory]
    [InlineData("kg", "IFCQUANTITYWEIGHT", "IFCMASSMEASURE(1.)")]
    [InlineData("s", "IFCQUANTITYTIME", "IFCTIMEMEASURE(1.)")]
    public void SaveAndOpen_WriteMassAndTimeRatesWithTypedQuantities(string basis, string quantityType, string basisMeasure)
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        model.AddCostSchedule("Costs", "EUR").AddCostItem("Crane", "C1", 20, 30, basis);
        string text = model.ToStepString();
        var step = Step(text);
        Assert.Single(step.Entities.Values, e => e.Type == quantityType);
        Assert.DoesNotContain(step.Entities.Values, e => e.Type == "IFCQUANTITYCOUNT");
        var rate = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
        Assert.Equal(basisMeasure, step.Find(rate.GetRef(3))!.Arguments[0]);

        var item = Assert.Single(Assert.Single(Open(text).CostSchedules).RootCostItems);
        Assert.Equal((20.0, 30.0, basis, 600.0), (item.UnitRate!.Value, item.Quantity!.Value, item.UnitBasis, item.TotalCost));
    }

    // A quote read without a compatible quantity must not become a charge on save.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Save_RefusesToBillAnEstimateQuoteOnceItsItemGetsAQuantityOfItsKind(bool hasLength)
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#4,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Quoted',$,IFCMONETARYMEASURE(100.),#31,$,$,'Quoted',$);
            #31=IFCMEASUREWITHUNIT(IFCAREAMEASURE(2.),#4);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            """ + (hasLength ? """
            #36=IFCQUANTITYLENGTH('Length',$,$,5.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """ : "")));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        (item.Quantity, item.UnitBasis) = (5, "m2");
        Assert.Equal(0, item.TotalCost);
        Assert.Contains("informational rate", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message);
    }

    [Theory]
    [InlineData("none")]
    [InlineData("quantity")]
    [InlineData("no quantity")]
    [InlineData("unit")]
    public void SaveAndOpen_WriteAValueAsItsExtendedAmountOnceItsQuantityIsEdited(string edit)
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Quoted',$,IFCMONETARYMEASURE(100.),#31,$,$,'Quoted',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            #36=IFCQUANTITYLENGTH('Length',$,$,5.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal(250, item.TotalCost);
        switch (edit)
        {
            case "quantity": item.Quantity = 7; break;
            case "no quantity": item.Quantity = null; break;
            case "unit": item.UnitBasis = "m2"; break;
        }
        string saved = model.ToStepString();
        var step = Step(saved);
        var value = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
        if (edit == "none")
        {
            Assert.Equal("IFCMONETARYMEASURE(100.)", value.GetRaw(2));
            Assert.Equal("IFCLENGTHMEASURE(2.)", step.Find(value.GetRef(3))!.Arguments[0]);
        }
        else
        {
            // The model's total is the value's extended amount, so that is what the file gives
            Assert.Equal("IFCMONETARYMEASURE(250.)", value.GetRaw(2));
            Assert.Null(value.GetRaw(3));
        }
        var reopened = Open(saved);
        Assert.Empty(reopened.CostImportWarnings);
        Assert.Equal(250, Assert.Single(Assert.Single(reopened.CostSchedules).RootCostItems).TotalCost);
    }

    [Theory]
    [InlineData("Quoted")]
    [InlineData("UnitRate")]
    public void SaveAndOpen_KeepARateWhoseBasisIsOfAnotherKindThanTheOnlyQuantity(string name)
    {
        static string Data(string name, string quantity) => $"""
            #2=IFCUNITASSIGNMENT((#3,#4,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('{name}',$,IFCMONETARYMEASURE(100.),#31,$,$,'{name}',$);
            #31=IFCMEASUREWITHUNIT(IFCAREAMEASURE(2.),#4);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            {quantity}
            """;
        var model = Open(File(CostSchedule + Data(name, """
            #36=IFCQUANTITYLENGTH('Length',$,$,5.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """)));
        // Either name is read as a value with its basis, as such a value is read beside no quantity at all
        var control = Assert.Single(Assert.Single(Open(File(CostSchedule + Data("Quoted", ""))).CostSchedules).RootCostItems);
        Assert.Equal(0, control.TotalCost);
        string saved = model.ToStepString();
        foreach (var version in new[] { model, Open(saved) })
        {
            Assert.Empty(version.CostImportWarnings);
            var item = Assert.Single(Assert.Single(version.CostSchedules).RootCostItems);
            Assert.Null(item.UnitRate);
            Assert.Equal((5d, "m"), (item.Quantity, item.UnitBasis));
            var value = Assert.Single(item.CostValues);
            Assert.Equal((100d, "m2"), (value.Amount, value.UnitBasis));
            Assert.Equal(control.TotalCost, item.TotalCost);
        }
        var step = Step(saved);
        var written = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
        Assert.Equal("IFCAREAMEASURE(2.)", step.Find(written.GetRef(3))!.Arguments[0]);
        Assert.Equal("5.", Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYLENGTH").Arguments[3]);
    }

    [Theory]
    [InlineData("bags", 0d)]
    [InlineData("cartons", 250d)]
    public void SaveAndOpen_KeepsNamedCountQuoteBesideTakeoff(string quantityUnit, double total)
    {
        var model = Open(File(CostSchedule.Replace(".ESTIMATE.", ".SCHEDULEOFRATES.", StringComparison.Ordinal) + $"""
            #2=IFCUNITASSIGNMENT((#5));
            #4=IFCCONTEXTDEPENDENTUNIT(#6,.USERDEFINED.,'cartons');
            #5=IFCMONETARYUNIT(.EUR.);
            #6=IFCDIMENSIONALEXPONENTS(0,0,0,0,0,0,0);
            #7=IFCCONTEXTDEPENDENTUNIT(#6,.USERDEFINED.,'{quantityUnit}');
            #30=IFCCOSTVALUE('Quote',$,IFCMONETARYMEASURE(100.),#31,$,$,'Quote',$);
            #31=IFCMEASUREWITHUNIT(IFCCOUNTMEASURE(2.),#4);
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            #34=IFCQUANTITYCOUNT('Count',$,#7,5.);
            #35=IFCELEMENTQUANTITY('0000000000000000000035',$,'Quantity',$,$,(#34));
            #36=IFCRELDEFINESBYPROPERTIES('0000000000000000000036',$,$,$,(#21),#35);
            """));
        for (int i = 0; i < 2; i++)
        {
            Assert.Empty(model.CostImportWarnings);
            var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
            Assert.Equal((5d, quantityUnit, total), (item.Quantity, item.UnitBasis, item.TotalCost));
            string saved = model.ToStepString();
            var step = Step(saved);
            var value = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
            var basis = Assert.IsType<StepEntity>(step.Find(value.GetRef(3)));
            Assert.Equal("IFCCOUNTMEASURE(2.)", basis.GetRaw(0));
            Assert.Equal("cartons", step.Find(basis.GetRef(1))!.GetString(2));
            var quantity = Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYCOUNT");
            Assert.Equal(quantityUnit, step.Find(quantity.GetRef(2))!.GetString(2));
            model = Open(saved);
        }
    }

    [Fact]
    public void Open_ReportsUnpricedTakeoffThatWillNotBeSaved()
    {
        var model = Open(File(CostSchedule + """
            #2=IFCUNITASSIGNMENT((#3,#4,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #4=IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Quote',$,IFCMONETARYMEASURE(100.),#31,$,$,'Quote',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(1.),#3);
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            #34=IFCQUANTITYLENGTH('Length',$,#3,5.);
            #37=IFCQUANTITYAREA('Area',$,#4,7.);
            #35=IFCELEMENTQUANTITY('0000000000000000000035',$,'Quantity',$,$,(#34,#37));
            #36=IFCRELDEFINESBYPROPERTIES('0000000000000000000036',$,$,$,(#21),#35);
            """));
        Assert.Contains("IFCQUANTITYAREA", Assert.Single(model.CostImportWarnings));
        Assert.Equal(500d, Assert.Single(Open(model.ToStepString()).CostSchedules).GetTotalCost());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SaveAndOpen_KeepTheNamedUnitOfAQuantityThatNoRatePrices(bool fee)
    {
        string value = fee ? """
            #30=IFCCOSTVALUE('Fee',$,IFCMONETARYMEASURE(40.),$,$,$,'Fee',$);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            """ : "";
        var model = Open(File(CostSchedule + value + """
            #2=IFCUNITASSIGNMENT((#4,#5));
            #4=IFCCONTEXTDEPENDENTUNIT(#6,.LENGTHUNIT.,'panel-length');
            #5=IFCMONETARYUNIT(.EUR.);
            #6=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
            #36=IFCQUANTITYLENGTH('Length',$,$,5.);
            #38=IFCELEMENTQUANTITY('0000000000000000000038',$,'Quantity',$,$,(#36));
            #39=IFCRELDEFINESBYPROPERTIES('0000000000000000000039',$,$,$,(#21),#38);
            """));
        string saved = model.ToStepString();
        var reopened = Open(saved);
        foreach (var version in new[] { model, reopened })
        {
            Assert.Empty(version.CostImportWarnings);
            var item = Assert.Single(Assert.Single(version.CostSchedules).RootCostItems);
            Assert.Equal((5d, "panel-length", fee ? 40d : 0d), (item.Quantity, item.UnitBasis, item.TotalCost));
        }
        foreach (string text in new[] { saved, reopened.ToStepString() })
        {
            var step = Step(text);
            Assert.DoesNotContain(step.Entities.Values, e => e.Type == "IFCQUANTITYCOUNT");
            var quantity = Assert.Single(step.Entities.Values, e => e.Type == "IFCQUANTITYLENGTH");
            var unit = Assert.IsType<StepEntity>(step.Find(quantity.GetRef(2)));
            Assert.Equal(("IFCCONTEXTDEPENDENTUNIT", ".LENGTHUNIT.", "panel-length"), (unit.Type, unit.GetRaw(1), unit.GetString(2)));
            Assert.Equal(["1", "0", "0", "0", "0", "0", "0"], step.Find(unit.GetRef(0))!.Arguments);
            Assert.Equal(5d, quantity.GetReal(3));
        }
    }

    [Theory]
    [InlineData("1.E+308", "0.", 2, 0d)]
    [InlineData("1.E+308", "1.E-308", 2, 2d)]
    [InlineData("1.E-325", "1.E+308", 1, 1e-17)]
    [InlineData("0.", "1.E+308", 1, 0d)]
    public void SaveAndOpen_KeepNamedLengthTakeoffAcrossDoubleLimits(string length, string amount, int rows, double total)
    {
        var model = NamedLengthQuote(length, amount, "1.", rows);
        for (int i = 0; i < 2; i++)
        {
            Assert.Empty(model.CostImportWarnings);
            var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
            Assert.True(item.Quantity is not double quantity || double.IsFinite(quantity));
            if (total == 0) Assert.Equal(0d, item.TotalCost);
            else Assert.InRange(item.TotalCost / total, 1 - 1e-12, 1 + 1e-12);
            string saved = model.ToStepString();
            var step = Step(saved);
            var lengths = step.Entities.Values.Where(e => e.Type == "IFCQUANTITYLENGTH").ToArray();
            Assert.Equal(rows, lengths.Length);
            var value = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
            var basis = Assert.IsType<StepEntity>(step.Find(value.GetRef(3)));
            Assert.Equal("panel-length", step.Find(basis.GetRef(1))!.GetString(2));
            Assert.All(lengths, row =>
            {
                Assert.Equal(length, row.GetRaw(3));
                Assert.Equal("panel-length", step.Find(row.GetRef(2))!.GetString(2));
            });
            model = Open(saved);
        }
    }

    [Fact]
    public void SaveAndOpen_UseUnitDenominatorWhenEditedNamedQuoteWouldOverflow()
    {
        var model = NamedLengthQuote("0.25", "100.", "2.", 1);
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        Assert.Equal((50d, 12.5d), (item.UnitRate, item.TotalCost));
        var unchanged = Step(model.ToStepString());
        var original = Assert.Single(unchanged.Entities.Values, e => e.Type == "IFCCOSTVALUE");
        Assert.Equal("IFCLENGTHMEASURE(2.)", unchanged.Find(original.GetRef(3))!.GetRaw(0));
        item.UnitRate = 1e308;
        string saved = model.ToStepString();
        var step = Step(saved);
        var value = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
        Assert.Equal("IFCMONETARYMEASURE(1E+308)", value.GetRaw(2)!.Replace(".E", "E", StringComparison.Ordinal));
        var basis = Assert.IsType<StepEntity>(step.Find(value.GetRef(3)));
        Assert.Equal("IFCLENGTHMEASURE(1.)", basis.GetRaw(0));
        Assert.Equal("panel-length", step.Find(basis.GetRef(1))!.GetString(2));
        Assert.Equal(2.5e307, Assert.Single(Open(saved).CostSchedules).GetTotalCost());
    }

    private static IfcModel NamedLengthQuote(string length, string amount, string denominator, int rows) => Open(File(CostSchedule + $"""
        #2=IFCUNITASSIGNMENT((#3,#5));
        #3=IFCCONTEXTDEPENDENTUNIT(#6,.LENGTHUNIT.,'panel-length');
        #4=IFCCONTEXTDEPENDENTUNIT(#6,.LENGTHUNIT.,'panel-length');
        #5=IFCMONETARYUNIT(.EUR.);
        #6=IFCDIMENSIONALEXPONENTS(1,0,0,0,0,0,0);
        #30=IFCCOSTVALUE('UnitRate',$,IFCMONETARYMEASURE({amount}),#31,$,$,'UnitRate',$);
        #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE({denominator}),#3);
        #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
        #34=IFCQUANTITYLENGTH('First',$,#3,{length});
        {(rows == 2 ? $"#37=IFCQUANTITYLENGTH('Second',$,#4,{length});" : "")}
        #35=IFCELEMENTQUANTITY('0000000000000000000035',$,'Quantity',$,$,(#34{(rows == 2 ? ",#37" : "")}));
        #36=IFCRELDEFINESBYPROPERTIES('0000000000000000000036',$,$,$,(#21),#35);
        """));

    [Theory]
    [InlineData("1.E-310", "1.", 0.01, true)]
    [InlineData("1.E-304", "1.", 1e4, false)]
    [InlineData("2.E-325", "4.E-325", 5e307, true)]
    public void SaveAndOpen_KeepExactTinyLengthQuantitiesAndTheirPrices(string length, string denominator, double total, bool exact)
    {
        var model = Open(File(CostSchedule + $"""
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Quote',$,IFCMONETARYMEASURE(1.E+308),#31,$,$,'Quote',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE({denominator}),#3);
            #33=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000033',$,$,$,(#21),#30);
            #34=IFCQUANTITYLENGTH('Length',$,{(denominator == "1." ? "#3" : "$")},{length});
            #35=IFCELEMENTQUANTITY('0000000000000000000035',$,'Quantity',$,$,(#34));
            #36=IFCRELDEFINESBYPROPERTIES('0000000000000000000036',$,$,$,(#21),#35);
            """));
        for (int i = 0; i < 2; i++)
        {
            Assert.Empty(model.CostImportWarnings);
            Assert.InRange(Assert.Single(model.CostSchedules).GetTotalCost() / total, 1 - 1e-12, 1 + 1e-12);
            string saved = model.ToStepString();
            var step = Step(saved);
            var quantity = Assert.Single(step.Entities.Values, e => e.Type.StartsWith("IFCQUANTITY", StringComparison.Ordinal));
            Assert.Equal("IFCQUANTITYLENGTH", quantity.Type);
            Assert.Equal(4, quantity.Arguments.Count);
            var unit = Assert.IsType<StepEntity>(step.Find(quantity.GetRef(2)));
            Assert.Equal((".LENGTHUNIT.", exact ? ".MILLI." : null, ".METRE."), (unit.GetRaw(1), unit.GetRaw(2), unit.GetRaw(3)));
            if (exact)
            {
                Assert.Equal(length, quantity.GetRaw(3));
                var value = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
                var basis = Assert.IsType<StepEntity>(step.Find(value.GetRef(3)));
                Assert.Equal($"IFCLENGTHMEASURE({denominator})", basis.GetRaw(0));
                Assert.Equal(unit.Arguments, step.Find(basis.GetRef(1))!.Arguments);
            }
            model = Open(saved);
        }
        Assert.Empty(model.CostImportWarnings);
        Assert.InRange(Assert.Single(model.CostSchedules).GetTotalCost() / total, 1 - 1e-12, 1 + 1e-12);
        if (exact)
        {
            var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
            item.CostValues.Clear();
            item.UnitRate = 1e308;
            Assert.Contains("Set a unit basis", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("m")]
    [InlineData("m2")]
    public void Save_RefusesToTurnAnInformationalCatalogueRateIntoACharge(string? quantityUnit)
    {
        var model = Open(File(CostSchedule.Replace(".ESTIMATE.", ".SCHEDULEOFRATES.", StringComparison.Ordinal) + """
            #2=IFCUNITASSIGNMENT((#3,#5));
            #3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);
            #5=IFCMONETARYUNIT(.EUR.);
            #30=IFCCOSTVALUE('Catalogue',$,IFCMONETARYMEASURE(100.),#31,$,$,'Catalogue',$);
            #31=IFCMEASUREWITHUNIT(IFCLENGTHMEASURE(2.),#3);
            #34=IFCRELASSOCIATESAPPLIEDVALUE('0000000000000000000034',$,$,$,(#21),#30);
            """));
        var item = Assert.Single(Assert.Single(model.CostSchedules).RootCostItems);
        if (quantityUnit is not null) (item.Quantity, item.UnitBasis) = (5, quantityUnit);
        Assert.Equal(0, item.TotalCost);

        if (quantityUnit == "m")
        {
            Assert.Contains("informational rate", Assert.Throws<InvalidOperationException>(() => model.ToStepString()).Message);
            return;
        }

        string saved = model.ToStepString();
        var step = Step(saved);
        var value = Assert.Single(step.Entities.Values, e => e.Type == "IFCCOSTVALUE");
        Assert.Equal("IFCLENGTHMEASURE(2.)", step.Find(value.GetRef(3))!.GetRaw(0));
        Assert.Equal(0, Assert.Single(Open(saved).CostSchedules).GetTotalCost());
    }

    [Fact]
    public void SaveAndOpen_KeepEmptyAndWhitespaceCostIdsAndAvoidFallbackCollisions()
    {
        const string collision = "0000000000000000000023";
        var model = Open(File($"""
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'Empty',$,$,$,$,$,$,$,$,'',.ESTIMATE.);
            #21=IFCCOSTSCHEDULE('0000000000000000000021',$,'Reserved',$,$,$,$,$,$,$,$,'0000000000000000000020',.ESTIMATE.);
            #22=IFCCOSTSCHEDULE('0000000000000000000022',$,'Whitespace',$,$,$,$,$,$,$,$,'  ',.ESTIMATE.);
            #24=IFCCOSTSCHEDULE('0000000000000000000024',$,'Collision',$,$,$,$,$,$,$,$,'{collision}',.ESTIMATE.);
            """));
        model.AddCostSchedule("Generated").GlobalId = collision;
        var expected = new Dictionary<string, string> { ["Empty"] = "", ["Reserved"] = "0000000000000000000020", ["Whitespace"] = "  ", ["Collision"] = collision };
        string saved = model.ToStepString();
        foreach (string text in new[] { saved, Open(saved).ToStepString() })
        {
            var ids = Step(text).Entities.Values.Where(e => e.Type == "IFCCOSTSCHEDULE").ToDictionary(e => e.GetString(2)!, e => e.GetString(11));
            foreach (var (name, source) in expected) Assert.Equal(source, ids[name]);
            Assert.False(string.IsNullOrEmpty(ids["Generated"]));
            Assert.Equal(ids.Count, ids.Values.Distinct().Count());
        }
    }

    [Fact]
    public void SaveAndOpen_KeepUndatedCostScheduleUpdatesUntilEdited()
    {
        var model = Open(File("""
            #7=IFCLOCALTIME(9,30,0.,$,$);
            #8=IFCCALENDARDATE(2,4,2050);
            #20=IFCCOSTSCHEDULE('0000000000000000000020',$,'Time',$,$,$,$,$,$,$,#7,'T',.ESTIMATE.);
            #21=IFCCOSTSCHEDULE('0000000000000000000021',$,'Absent',$,$,$,$,$,$,$,$,'A',.ESTIMATE.);
            #22=IFCCOSTSCHEDULE('0000000000000000000022',$,'Dated',$,$,$,$,$,$,$,#8,'D',.ESTIMATE.);
            """));

        for (int i = 0; i < 2; i++)
        {
            string saved = model.ToStepString();
            var step = Step(saved);
            var schedules = step.Entities.Values.Where(e => e.Type == "IFCCOSTSCHEDULE").ToDictionary(e => e.GetString(2)!);
            var time = Assert.IsType<StepEntity>(step.Find(schedules["Time"].GetRef(10)));
            Assert.Equal("IFCLOCALTIME", time.Type);
            Assert.Equal(["9", "30", "0.", "$", "$"], time.Arguments);
            Assert.Null(schedules["Absent"].GetRaw(10));
            Assert.Equal("IFCCALENDARDATE", step.Find(schedules["Dated"].GetRef(10))!.Type);
            model = Open(saved);
            Assert.Equal(new DateTime(2050, 4, 2), Assert.Single(model.CostSchedules, s => s.Name == "Dated").UpdateDate);
        }
        foreach (var schedule in model.CostSchedules) schedule.UpdateDate = BuildStart;
        Assert.All(Open(model.ToStepString()).CostSchedules, schedule => Assert.Equal(BuildStart, schedule.UpdateDate));
    }

    [Fact]
    public void Save_DoesNotClaimCoordinationViewForIfc2x3SchedulesOrCosts()
    {
        var model = IfcModel.Create("Schedules", IfcSchema.Ifc2x3);
        Assert.Contains("ViewDefinition [CoordinationView_V2.0]", model.ToStepString());
        model.AddWorkSchedule("Works").AddTask("Build", start: BuildStart);
        string withWork = model.ToStepString();
        Assert.Contains("FILE_SCHEMA(('IFC2X3'))", withWork);
        Assert.Contains("IFCRELASSIGNSTASKS(", withWork);
        Assert.DoesNotContain("ViewDefinition", withWork);

        model.WorkSchedules.Clear();
        model.AddCostSchedule("Costs").AddCostItem("Materials", unitRate: 10, quantity: 2);
        string withCost = model.ToStepString();
        Assert.Contains("FILE_SCHEMA(('IFC2X3'))", withCost);
        Assert.Contains("IFCRELSCHEDULESCOSTITEMS(", withCost);
        Assert.DoesNotContain("ViewDefinition", withCost);
        Assert.Contains("ViewDefinition [DesignTransferView_V1.0]", IfcModel.Create("IFC4", IfcSchema.Ifc4).ToStepString());
    }

    [Fact]
    public void SaveAndOpen_KeepIfc2x3TaskStatusAndConvertAdditionalTimeMeasuresToSeconds()
    {
        var model = Open(File("""
            #2=IFCUNITASSIGNMENT((#3));
            #3=IFCCONVERSIONBASEDUNIT(#4,.TIMEUNIT.,'minute',#5);
            #4=IFCDIMENSIONALEXPONENTS(0,0,1,0,0,0,0);
            #5=IFCMEASUREWITHUNIT(IFCTIMEMEASURE(60.),#6);
            #6=IFCSIUNIT(*,.TIMEUNIT.,$,.SECOND.);
            #7=IFCCALENDARDATE(2,4,2050);
            #8=IFCLOCALTIME(9,30,0.,$,$);
            #9=IFCDATEANDTIME(#7,#8);
            #10=IFCWORKSCHEDULE('0000000000000000000010',$,'Work',$,$,'W',#7,$,$,$,$,#7,$,.PLANNED.,$);
            #11=IFCTASK('0000000000000000000011',$,'Build',$,$,'B',$,$,.F.,$);
            #12=IFCSCHEDULETIMECONTROL('0000000000000000000012',$,$,$,$,$,$,$,$,$,$,$,$,60.,60.,30.,0.,120.,.F.,#9,-5.,10.,0.5);
            #13=IFCRELASSIGNSTASKS('0000000000000000000013',$,$,$,(#11),$,#10,#12);
            """));
        for (int i = 0; i < 2; i++)
        {
            Assert.Empty(model.ScheduleImportWarnings);
            string saved = model.ToStepString();
            var step = Step(saved);
            var time = Assert.Single(step.Entities.Values, e => e.Type == "IFCSCHEDULETIMECONTROL");
            var unit = Assert.Single(step.Entities.Values, e => e.Type == "IFCSIUNIT" && e.GetRaw(1) == ".TIMEUNIT.");
            Assert.Equal(".SECOND.", unit.GetRaw(3));
            Assert.Equal([3600d, 3600d, 1800d, 0d, 7200d], Enumerable.Range(13, 5).Select(time.GetReal));
            Assert.False(time.GetBool(18));
            var status = Assert.IsType<StepEntity>(step.Find(time.GetRef(19)));
            Assert.Equal("IFCDATEANDTIME", status.Type);
            Assert.Equal(["2", "4", "2050"], step.Find(status.GetRef(0))!.Arguments);
            Assert.Equal(["9", "30", "0.", "$", "$"], step.Find(status.GetRef(1))!.Arguments);
            Assert.Equal((-300d, 600d, 0.5), (time.GetReal(20), time.GetReal(21), time.GetReal(22)));
            model = Open(saved);
        }
    }
}
