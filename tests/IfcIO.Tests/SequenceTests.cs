using IfcIO.Core;
using IfcIO.Geometry;
using IfcIO.Model;
using IfcIO.Model.Sequence;
using IfcIO.Schema;
using Xunit;

namespace IfcIO.Tests;

public class SequenceTests
{
    [Fact]
    public void WorkSchedule_CanCreateHierarchyAndSequences()
    {
        var schedule = new IfcWorkSchedule("Construction Master Schedule");

        var phase1 = schedule.AddTask("Substructure", "1.0", new DateTime(2026, 1, 1), new DateTime(2026, 3, 31));
        var taskExcavation = phase1.AddSubTask("Bulk Excavation", "1.1", new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));
        var taskFoundations = phase1.AddSubTask("Reinforced Footings", "1.2", new DateTime(2026, 2, 1), new DateTime(2026, 3, 15));

        var rel = taskExcavation.AddSuccessor(taskFoundations, IfcSequenceType.FinishToStart, TimeSpan.FromDays(1));

        Assert.Single(schedule.RootTasks);
        Assert.Equal(3, schedule.AllTasks.Count());
        Assert.Equal("1.0", phase1.Identification);
        Assert.Equal("1.1", taskExcavation.Identification);
        Assert.Equal("1.2", taskFoundations.Identification);
        Assert.Single(taskExcavation.Successors);
        Assert.Single(taskFoundations.Predecessors);
        Assert.Equal(IfcSequenceType.FinishToStart, rel.SequenceType);
        Assert.Equal(TimeSpan.FromDays(1), rel.TimeLag);
    }

    [Fact]
    public void WorkSchedule_SimulationState_EvaluatesCorrectly()
    {
        var schedule = new IfcWorkSchedule("Simulation Schedule");
        var wallElement = new IfcElement { Id = 101, Name = "Bearing Wall 1" };

        var task = schedule.AddTask(
            "Erect Bearing Wall",
            "WBS-1",
            new DateTime(2026, 6, 1),
            new DateTime(2026, 6, 10),
            IfcTaskType.Construction);
        task.AssignElement(wallElement);

        // Before start date
        var stateBefore = schedule.GetElementStateAt(wallElement, new DateTime(2026, 5, 20));
        Assert.Equal(IfcElementSimulationState.Unstarted, stateBefore);

        // During construction
        var stateDuring = schedule.GetElementStateAt(wallElement, new DateTime(2026, 6, 5));
        Assert.Equal(IfcElementSimulationState.InProgress, stateDuring);

        // After completion
        var stateAfter = schedule.GetElementStateAt(wallElement, new DateTime(2026, 6, 15));
        Assert.Equal(IfcElementSimulationState.Constructed, stateAfter);

        // Active tasks
        var active = schedule.GetActiveTasksAt(new DateTime(2026, 6, 5));
        Assert.Single(active);
        Assert.Equal(task, active[0]);

        // Progress percentage
        double progBefore = schedule.GetProgressAt(new DateTime(2026, 5, 1));
        double progMid = schedule.GetProgressAt(new DateTime(2026, 6, 5)); // halfway
        double progAfter = schedule.GetProgressAt(new DateTime(2026, 7, 1));

        Assert.Equal(0.0, progBefore);
        Assert.InRange(progMid, 40.0, 60.0);
        Assert.Equal(100.0, progAfter);
    }

    [Theory]
    [InlineData("IFC4")]
    [InlineData("IFC4X3_ADD2")]
    public void OpenReadsStandardTaskTimesNestingAndOutputAssignments(string schema)
    {
        string input = $$"""
            HEADER; FILE_SCHEMA(('{{schema}}')); ENDSEC;
            DATA;
            #1=IFCWALL('0000000000000000000001',$,'Wall',$,$,$,$,$,.STANDARD.);
            #2=IFCTASK('0000000000000000000002',$,'Floor',$,$,'A','Long description','ready',$,.F.,3,#11,.CONSTRUCTION.);
            #3=IFCTASK('0000000000000000000003',$,'Build',$,$,'A.1',$,$,$,.F.,$,#12,.INSTALLATION.);
            #4=IFCTASK('0000000000000000000004',$,'Inspect',$,$,'A.2',$,$,$,.F.,$,$,.NOTDEFINED.);
            #5=IFCRELNESTS('0000000000000000000005',$,$,$,#2,(#3,#4));
            #6=IFCRELNESTS('0000000000000000000006',$,$,$,#3,(#2,#3));
            #7=IFCWORKSCHEDULE('0000000000000000000007',$,'Work schedule',$,$,$,'2026-04-01T07:00:00',$,$,$,$,'2026-04-02T08:00:00','2026-04-04T16:00:00',.PLANNED.);
            #8=IFCRELASSIGNSTOCONTROL('0000000000000000000008',$,$,$,(#2,#3),$,#7);
            #9=IFCRELASSIGNSTOPRODUCT('0000000000000000000009',$,$,$,(#3),$,#1);
            #10=IFCRELSEQUENCE('0000000000000000000010',$,$,'Inspect after build',#3,#4,#13,.FINISH_START.,$);
            #13=IFCLAGTIME($,$,$,IFCDURATION('PT2H'),.ELAPSEDTIME.);
            #11=IFCTASKTIME($,.PREDICTED.,$,.WORKTIME.,'P1M','2026-04-02T08:00:00','2026-04-04T16:00:00',$,$,$,$,$,$,$,$,$,$,$,$,$);
            #12=IFCTASKTIME($,.PREDICTED.,$,.WORKTIME.,'P0Y0M0DT8H0M0S',$,$,'2026-04-02T08:00:00','2026-04-02T16:00:00','2026-04-03T08:00:00','2026-04-03T16:00:00',$,$,.F.,$,$,'2026-04-02T09:00:00Z','2026-04-02T16:00:00Z',$,0.75);
            ENDSEC;
            """;

        var model = IfcModel.Open(new StringReader(input));

        var schedule = Assert.Single(model.WorkSchedules);
        Assert.Equal(new DateTime(2026, 4, 2, 8, 0, 0), schedule.StartTime);
        Assert.Equal(new DateTime(2026, 4, 4, 16, 0, 0), schedule.FinishTime);
        var floor = Assert.Single(schedule.RootTasks);
        Assert.Equal("ready", floor.Status);
        Assert.Equal(3, floor.Priority);
        Assert.Equal("P1M", floor.Time!.ScheduleDuration);
        Assert.Null(floor.Time.Duration);
        Assert.Equal(3, schedule.AllTasks.Count());

        Assert.Collection(floor.SubTasks, task => Assert.Equal("Build", task.Name),
            task => Assert.Equal("Inspect", task.Name));
        var build = floor.SubTasks[0];
        var inspect = floor.SubTasks[1];
        Assert.Equal(IfcTaskType.Installation, build.TaskType);
        Assert.Same(Assert.Single(model.AllElements), Assert.Single(build.AssignedElements));
        var link = Assert.Single(build.Successors);
        Assert.Same(inspect, link.RelatedProcess);
        Assert.Same(link, Assert.Single(inspect.Predecessors));
        Assert.Equal("Inspect after build", link.Description);
        Assert.Equal(IfcSequenceType.FinishToStart, link.SequenceType);
        Assert.Equal(TimeSpan.FromHours(2), link.TimeLag);
        Assert.Equal(new DateTime(2026, 4, 2, 8, 0, 0), build.Time!.PlannedStartDate);
        Assert.Equal(new DateTime(2026, 4, 2, 16, 0, 0), build.Time.PlannedFinishDate);
        Assert.Equal(new DateTime(2026, 4, 3, 16, 0, 0), build.Time.LateFinishDate);
        Assert.Equal(new DateTime(2026, 4, 2, 9, 0, 0, DateTimeKind.Utc), build.Time.ActualStartDate);
        Assert.Equal(TimeSpan.FromHours(8), build.Time.Duration);
        Assert.Equal(0.75, build.Time.Completion);
    }

    [Theory]
    [InlineData("IFC4", "IFCDURATION('PT2H')", ".ELAPSEDTIME.", "PT2H", null, IfcLagDurationType.ElapsedTime, 2.0)]
    [InlineData("IFC4X3_ADD2", "IFCDURATION('-PT2H')", ".ELAPSEDTIME.", "-PT2H", null, IfcLagDurationType.ElapsedTime, -2.0)]
    [InlineData("IFC4", "IFCDURATION('P1M')", ".ELAPSEDTIME.", "P1M", null, IfcLagDurationType.ElapsedTime, null)]
    [InlineData("IFC4", "IFCDURATION('-P1Y2M3DT4H5M6.75S')", ".ELAPSEDTIME.", "-P1Y2M3DT4H5M6.75S", null, IfcLagDurationType.ElapsedTime, null)]
    [InlineData("IFC4", "IFCDURATION('P999999999999999999999D')", ".ELAPSEDTIME.", "P999999999999999999999D", null, IfcLagDurationType.ElapsedTime, null)]
    [InlineData("IFC4X3_ADD2", "IFCDURATION('PT8H')", ".WORKTIME.", "PT8H", null, IfcLagDurationType.WorkTime, null)]
    [InlineData("IFC4", "IFCDURATION('PT8H')", ".WORKTIME.", "PT8H", null, IfcLagDurationType.WorkTime, null)]
    [InlineData("IFC4", "IFCRATIOMEASURE(0.5)", ".WORKTIME.", null, 0.5, IfcLagDurationType.WorkTime, null)]
    [InlineData("IFC4", "IFCRATIOMEASURE(0.12345678901234566)", ".WORKTIME.", null, 0.12345678901234566, IfcLagDurationType.WorkTime, null)]
    [InlineData("IFC4", "IFCRATIOMEASURE(1.7976931348623157E+308)", ".ELAPSEDTIME.", null, double.MaxValue, IfcLagDurationType.ElapsedTime, null)]
    [InlineData("IFC4X3_ADD2", "IFCRATIOMEASURE(0.5)", ".ELAPSEDTIME.", null, 0.5, IfcLagDurationType.ElapsedTime, null)]
    [InlineData("IFC4", "IFCDURATION('PT0S')", ".ELAPSEDTIME.", "PT0S", null, IfcLagDurationType.ElapsedTime, 0.0)]
    public void OpenReadsLagDefinitionWithoutApproximatingCalendarOrRatio(
        string schema, string select, string type, string? duration, double? ratio,
        IfcLagDurationType durationType, double? elapsedHours)
    {
        string text = $$"""
            HEADER; FILE_SCHEMA(('{{schema}}')); ENDSEC;
            DATA;
            #1=IFCTASK('0000000000000000000001',$,'Build',$,$,'A',$,$,$,.F.,$,$,.CONSTRUCTION.);
            #2=IFCTASK('0000000000000000000002',$,'Inspect',$,$,'B',$,$,$,.F.,$,$,.NOTDEFINED.);
            #3=IFCWORKSCHEDULE('0000000000000000000003',$,'Schedule',$,$,$,'2026-04-01T07:00:00',$,$,$,$,'2026-04-02T08:00:00','2026-04-04T16:00:00',.PLANNED.);
            #4=IFCRELASSIGNSTOCONTROL('0000000000000000000004',$,$,$,(#1,#2),$,#3);
            #5=IFCRELSEQUENCE('0000000000000000000005',$,$,'Inspection lag',#1,#2,#6,.FINISH_START.,$);
            #6=IFCLAGTIME($,$,$,{{select}},{{type}});
            ENDSEC;
            """;

        var model = IfcModel.Open(new StringReader(text));
        var link = GetLink(model);
        CheckLag(link);
        if (schema == "IFC4")
        {
            string rewritten = model.ToStepString();
            var step = StepReader.Read(new StringReader(rewritten));
            var sequence = Assert.Single(step.OfType("IFCRELSEQUENCE"));
            Assert.Equal(9, sequence.Arguments.Count);
            Assert.Equal("Inspection lag", sequence.GetString(3));
            int lagId = Assert.IsType<int>(sequence.GetRef(6));
            Assert.Equal("IFCLAGTIME", step.Find(lagId)!.Type);
            CheckLag(GetLink(IfcModel.Open(new StringReader(rewritten))));
        }

        static IfcTaskRelationship GetLink(IfcModel candidate) =>
            Assert.Single(Assert.Single(candidate.WorkSchedules).FindTask("A")!.Successors);

        void CheckLag(IfcTaskRelationship dependency)
        {
            Assert.Equal("Inspection lag", dependency.Description);
            var lag = Assert.IsType<IfcLagTime>(dependency.Lag);
            Assert.Equal(duration, lag.Duration);
            Assert.Equal(ratio, lag.Ratio);
            Assert.Equal(durationType, lag.DurationType);
            Assert.Equal(elapsedHours is { } hours ? TimeSpan.FromHours(hours) : (TimeSpan?)null, dependency.TimeLag);
        }
    }

    [Theory]
    [InlineData("tomorrow")]
    [InlineData("P")]
    [InlineData("PT")]
    [InlineData("P1DT")]
    [InlineData("P1D2Y")]
    [InlineData("PT1.2H")]
    [InlineData("PT1.S")]
    public void InvalidLagDuration_IsRejectedByApiAndOmittedOnImport(string duration)
    {
        Assert.Throws<ArgumentException>(nameof(duration), () => new IfcLagTime(duration, IfcLagDurationType.ElapsedTime));

        var model = IfcModel.Create("Project", IfcSchema.Ifc4);
        var schedule = model.AddWorkSchedule("Schedule");
        var build = schedule.AddTask("Build", "A");
        var inspect = schedule.AddTask("Inspect", "B");
        build.AddSuccessor(inspect, lag: TimeSpan.FromHours(2));
        string text = model.ToStepString().Replace("IFCDURATION('PT2H')", $"IFCDURATION('{duration}')", StringComparison.Ordinal);

        var reopened = IfcModel.Open(new StringReader(text));
        var loaded = Assert.Single(Assert.Single(reopened.WorkSchedules).FindTask("A")!.Successors);
        Assert.Equal("B", loaded.RelatedProcess.Identification);
        Assert.Null(loaded.Lag);
        Assert.DoesNotContain("=IFCLAGTIME(", reopened.ToStepString());
    }

    [Fact]
    public void TimeLagSetter_ReplacesStructuredLagAndRoundtripsElapsedTime()
    {
        var model = IfcModel.Create("Project", IfcSchema.Ifc4);
        var schedule = model.AddWorkSchedule("Schedule");
        var a = schedule.AddTask("Build", "A");
        var b = schedule.AddTask("Inspect", "B");
        var link = a.AddSuccessor(b);
        link.Lag = new IfcLagTime(0.5, IfcLagDurationType.WorkTime);
        Assert.Null(link.TimeLag);

        link.TimeLag = TimeSpan.FromMinutes(30);
        Assert.Equal("PT30M", link.Lag!.Duration);
        Assert.Null(link.Lag.Ratio);
        var reopened = IfcModel.Open(new StringReader(model.ToStepString()));
        var loaded = Assert.Single(Assert.Single(reopened.WorkSchedules).FindTask("A")!.Successors);
        Assert.Equal(TimeSpan.FromMinutes(30), loaded.TimeLag);
        link.TimeLag = null;
        Assert.Null(link.Lag);
    }

    [Theory]
    [InlineData(IfcSchema.Ifc4)]
    [InlineData(IfcSchema.Ifc2x3)]
    public void WorkSchedule_StepRoundtrip_PreservesScheduleAndTasks(IfcSchema schema)
    {
        var model = IfcModel.Create("Hospital Project", schema);
        var storey = model.AddStorey("Level 1", 0.0);
        var wall = storey.AddWall("Exterior Wall East");

        var schedule = model.AddWorkSchedule("Hospital Schedule", "Main Construction Plan");
        schedule.StartTime = new DateTime(2026, 1, 1);
        schedule.FinishTime = new DateTime(2026, 12, 31);

        var taskA = schedule.AddTask("Foundation Work", "1.0", new DateTime(2026, 1, 1), new DateTime(2026, 3, 31));
        var taskB = schedule.AddTask("Wall Framing", "2.0", new DateTime(2026, 4, 1), new DateTime(2026, 6, 30));
        taskB.AssignElement(wall);
        taskA.AddSuccessor(taskB, IfcSequenceType.FinishToStart);

        using var ms = new MemoryStream();
        model.Save(ms);
        ms.Position = 0;

        var loaded = IfcModel.Open(ms);
        Assert.Single(loaded.WorkSchedules);
        var loadedSchedule = loaded.WorkSchedules[0];
        Assert.Equal("Hospital Schedule", loadedSchedule.Name);
        Assert.Equal(2, loadedSchedule.RootTasks.Count);

        var loadedTaskA = loadedSchedule.FindTask("1.0");
        var loadedTaskB = loadedSchedule.FindTask("2.0");

        Assert.NotNull(loadedTaskA);
        Assert.NotNull(loadedTaskB);
        Assert.Equal("Foundation Work", loadedTaskA.Name);
        Assert.Equal("Wall Framing", loadedTaskB.Name);
        if (schema == IfcSchema.Ifc4)
        {
            Assert.Equal(taskA.Time!.PlannedStartDate, loadedTaskA.Time!.PlannedStartDate);
            Assert.Equal(taskA.Time.PlannedFinishDate, loadedTaskA.Time.PlannedFinishDate);
        }
        Assert.Single(loadedTaskB.AssignedElements);
        Assert.Equal(wall.Name, loadedTaskB.AssignedElements[0].Name);
        Assert.Single(loadedTaskA.Successors);
        Assert.Equal(loadedTaskB, loadedTaskA.Successors[0].RelatedProcess);
        Assert.Null(loadedTaskA.Successors[0].Lag);
        Assert.Null(loadedTaskA.Successors[0].TimeLag);
    }
}
