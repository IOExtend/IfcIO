using IfcIO.Model.Sequence;
using IOScene;
using Xunit;

namespace IfcIO.Scene.Tests;

public class BuildingSmartScheduleTests
{
    [BuildingSmartScheduleFact]
    public void ReadBuildingSmartConstructionSchedule()
    {
        string path = Environment.GetEnvironmentVariable(BuildingSmartScheduleFactAttribute.Variable)!;
        var model = IfcModel.Open(path);
        var schedule = Assert.Single(model.WorkSchedules);
        Assert.Equal("Ground Level", Assert.Single(schedule.RootTasks).Name);

        var scene = IfcSceneReader.Read(model, new IfcSceneOptions { ModelKey = "buildingSMART-schedule" }).Document;
        var sceneSchedule = Assert.Single(scene.Schedules);
        Assert.Equal("Ground Level", Assert.Single(sceneSchedule.Tasks).Name);
        var sceneElements = scene.Elements.ToDictionary(element => element.Id);
        var sceneTasks = WithChildren(sceneSchedule.Tasks).ToDictionary(task => task.Id);
        var nativeTasks = schedule.AllTasks.ToDictionary(task => task.Name, StringComparer.Ordinal);

        // Read from IfcTaskTime, IfcRelNests, IfcRelSequence and IfcRelAssignsToProduct in the pinned model.
        (string Name, string[] Children, int StartDay, int EndDay, string[] Successors, string? Product)[] expected =
        [
            ("Ground Level", ["Slab (Standard)", "Wall (Standard)"], 20, 24, [], null),
            ("Slab (Standard)", ["Slab #1"], 20, 20, [], null),
            ("Slab #1", [], 20, 20, ["Wall #1", "Wall #2", "Wall #3", "Wall #4"], "20WrgxqpbDtferON_k1P2X"),
            ("Wall (Standard)", ["Wall #1", "Wall #2", "Wall #3", "Wall #4"], 21, 24, [], null),
            ("Wall #1", [], 21, 21, ["Wall #2"], "26tmERtwL8G8UQn5BoglEh"),
            ("Wall #2", [], 22, 22, ["Wall #3"], "2qqyx9mIf27vQuEGt7ts8$"),
            ("Wall #3", [], 23, 23, ["Wall #4"], "0edwXkNgP03AySQjQQlat2"),
            ("Wall #4", [], 24, 24, [], "27D5wuD5z86hr07xvbZLKW"),
        ];

        Assert.Equal(expected.Length, nativeTasks.Count);
        Assert.Equal(expected.Length, sceneTasks.Count);
        foreach (var item in expected)
        {
            var task = nativeTasks[item.Name];
            var sceneTask = sceneTasks[task.GlobalId];
            Assert.Equal(item.Name, sceneTask.Name);
            Assert.Equal(item.Children, task.SubTasks.Select(child => child.Name));
            Assert.Equal(item.Children, sceneTask.Children.Select(child => child.Name));

            var start = new DateTime(2010, 9, item.StartDay, 8, 0, 0, DateTimeKind.Utc);
            var end = new DateTime(2010, 9, item.EndDay, 16, 0, 0, DateTimeKind.Utc);
            Assert.Equal(start, task.Time?.PlannedStartDate);
            Assert.Equal(end, task.Time?.PlannedFinishDate);
            Assert.Equal(new DateTimeOffset(start), sceneTask.PlannedStart);
            Assert.Equal(new DateTimeOffset(end), sceneTask.PlannedEnd);

            Assert.Equal(item.Successors, task.Successors.Select(link => link.RelatedProcess.Name).Order(StringComparer.Ordinal));
            Assert.All(task.Successors, link =>
            {
                Assert.Same(task, link.RelatingProcess);
                Assert.Equal(IfcSequenceType.FinishToStart, link.SequenceType);
                Assert.Contains(link, link.RelatedProcess.Predecessors);
            });

            if (item.Product is null)
            {
                Assert.Empty(task.AssignedElements);
                Assert.Empty(sceneTask.ElementIds);
            }
            else
            {
                Assert.Equal(item.Product, Assert.Single(task.AssignedElements).GlobalId);
                Assert.Equal(item.Product, sceneElements[Assert.Single(sceneTask.ElementIds)].IfcGuid);
            }
        }
    }

    private static IEnumerable<SceneTask> WithChildren(IEnumerable<SceneTask> tasks) =>
        tasks.SelectMany(task => WithChildren(task.Children).Prepend(task));
}

// The IFC file is sourced from buildingSMART and kept outside the repository.
public sealed class BuildingSmartScheduleFactAttribute : FactAttribute
{
    public const string Variable = "IFCIO_BUILDINGSMART_SCHEDULE_FILE";

    public BuildingSmartScheduleFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"Set {Variable} to the pinned buildingSMART construction schedule sample.";
    }
}
