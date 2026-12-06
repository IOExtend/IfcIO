using System.Globalization;
using System.Xml;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Model.Sequence;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private void ReadWorkSchedules(StepFile step, Dictionary<int, IfcElement> elements)
    {
        var schedules = new Dictionary<int, IfcWorkSchedule>();
        foreach (var entity in step.IndexedOfType("IFCWORKSCHEDULE"))
        {
            // Earlier IfcIO exports wrote a 12-argument schedule with start and finish one position earlier.
            int startIndex = entity.Arguments.Count == 12 ? 10 : 11;
            var schedule = new IfcWorkSchedule(entity.GetString(2) ?? "Schedule", entity.GetString(3))
            {
                GlobalId = entity.GetString(0) ?? IfcGuid.NewGuid(),
                StartTime = ReadScheduleDate(entity, startIndex),
                FinishTime = ReadScheduleDate(entity, startIndex + 1),
            };
            schedules.Add(entity.Id, schedule);
            WorkSchedules.Add(schedule);
        }
        if (schedules.Count == 0) return;

        var tasks = new Dictionary<int, IfcTask>();
        foreach (var entity in step.IndexedOfType("IFCTASK"))
        {
            bool isIfc2x3 = Schema == IfcSchema.Ifc2x3;
            // The older IfcIO task writer omitted LongDescription.
            bool hasLongDescription = !isIfc2x3 && !(entity.GetBool(8).HasValue && entity.Arguments.Count == 12);
            int statusIndex = hasLongDescription ? 7 : 6;
            var task = new IfcTask(entity.GetString(2) ?? "Task", entity.GetString(5))
            {
                GlobalId = entity.GetString(0) ?? IfcGuid.NewGuid(),
                Description = entity.GetString(3),
                Status = entity.GetString(statusIndex),
                Priority = entity.GetInt(statusIndex + 3),
            };
            if (!isIfc2x3)
            {
                if (entity.GetRef(statusIndex + 4) is int timeId && step.Find(timeId) is { Type: "IFCTASKTIME" } time)
                    task.Time = ReadIfcTaskTime(time);
                string? kind = entity.GetRaw(statusIndex + 5)?.Trim('.').Replace("_", "");
                if (Enum.TryParse(kind, ignoreCase: true, out IfcTaskType taskType) && Enum.IsDefined(taskType))
                    task.TaskType = taskType;
            }
            tasks.Add(entity.Id, task);
        }

        var parents = new Dictionary<int, int>();
        foreach (var relation in step.IndexedOfType("IFCRELNESTS"))
        {
            if (relation.GetRef(4) is not int parentId || !tasks.TryGetValue(parentId, out var parent)) continue;
            foreach (int childId in relation.GetRefList(5))
            {
                if (!tasks.TryGetValue(childId, out var child) || parents.ContainsKey(childId) ||
                    HasTaskAncestor(parentId, childId, parents))
                    continue;

                parents.Add(childId, parentId);
                parent.SubTasks.Add(child);
            }
        }

        foreach (var relation in step.IndexedOfType("IFCRELASSIGNSTOPROCESS"))
        {
            if (relation.GetRef(6) is not int taskId || !tasks.TryGetValue(taskId, out var task)) continue;
            foreach (int elementId in relation.GetRefList(4))
                if (elements.TryGetValue(elementId, out var element))
                    task.AssignElement(element);
        }

        foreach (var relation in step.IndexedOfType("IFCRELASSIGNSTOPRODUCT"))
        {
            if (relation.GetRef(6) is not int elementId || !elements.TryGetValue(elementId, out var element)) continue;
            foreach (int taskId in relation.GetRefList(4))
                if (tasks.TryGetValue(taskId, out var task))
                    task.AssignElement(element);
        }

        foreach (var relation in step.IndexedOfType("IFCRELSEQUENCE"))
        {
            if (relation.GetRef(4) is not int predecessorId || !tasks.TryGetValue(predecessorId, out var predecessor) ||
                relation.GetRef(5) is not int successorId || !tasks.TryGetValue(successorId, out var successor))
                continue;

            var sequenceType = relation.GetRaw(7)?.ToUpperInvariant() switch
            {
                ".START_START." => IfcSequenceType.StartToStart,
                ".START_FINISH." => IfcSequenceType.StartToFinish,
                ".FINISH_FINISH." => IfcSequenceType.FinishToFinish,
                ".USERDEFINED." => IfcSequenceType.UserDefined,
                ".NOTDEFINED." => IfcSequenceType.NotDefined,
                _ => IfcSequenceType.FinishToStart,
            };
            predecessor.AddSuccessor(successor, sequenceType).Description = relation.GetString(3);
        }

        var assignments = step.IndexedOfType("IFCRELASSIGNSTOCONTROL")
            .Where(relation => relation.GetRef(6) is int scheduleId && schedules.ContainsKey(scheduleId))
            .ToLookup(relation => relation.GetRef(6)!.Value);
        foreach (var (scheduleId, schedule) in schedules)
        {
            var assigned = assignments[scheduleId].SelectMany(relation => relation.GetRefList(4))
                .Where(tasks.ContainsKey).Distinct().ToArray();
            var included = assigned.ToHashSet();
            foreach (int id in assigned)
            {
                int ancestor = id;
                while (parents.TryGetValue(ancestor, out int parentId) && !included.Contains(parentId)) ancestor = parentId;
                if (!parents.TryGetValue(ancestor, out _)) schedule.RootTasks.Add(tasks[id]);
            }
        }
    }

    private static bool HasTaskAncestor(int taskId, int candidate, Dictionary<int, int> parents)
    {
        while (taskId != candidate && parents.TryGetValue(taskId, out int parentId)) taskId = parentId;
        return taskId == candidate;
    }

    private static IfcTaskTime ReadIfcTaskTime(StepEntity entity)
    {
        // Read the compact time records previously emitted by IfcIO.
        if (entity.Arguments.Count == 16 && entity.GetRaw(2) == ".NOTDEFINED.")
        {
            return new IfcTaskTime(ReadScheduleDate(entity, 10), ReadScheduleDate(entity, 11), entity.GetReal(14))
            {
                ActualStartDate = ReadScheduleDate(entity, 12),
                ActualFinishDate = ReadScheduleDate(entity, 13),
            };
        }

        var earlyStart = ReadScheduleDate(entity, 7);
        var earlyFinish = ReadScheduleDate(entity, 8);
        var time = new IfcTaskTime(ReadScheduleDate(entity, 5) ?? earlyStart, ReadScheduleDate(entity, 6) ?? earlyFinish,
            entity.GetReal(19))
        {
            Name = entity.GetString(0),
            ScheduleDuration = entity.GetString(4),
            EarlyStartDate = earlyStart,
            EarlyFinishDate = earlyFinish,
            LateStartDate = ReadScheduleDate(entity, 9),
            LateFinishDate = ReadScheduleDate(entity, 10),
            ActualStartDate = ReadScheduleDate(entity, 16),
            ActualFinishDate = ReadScheduleDate(entity, 17),
        };
        if (time.ScheduleDuration is { } duration)
            time.Duration = ReadFixedDuration(duration);
        return time;
    }

    private static TimeSpan? ReadFixedDuration(string text)
    {
        try
        {
            TimeSpan duration = XmlConvert.ToTimeSpan(text);

            // Calendar months and years have no fixed duration in TimeSpan.
            ReadOnlySpan<char> datePart = text.AsSpan();
            int timeStart = datePart.IndexOf('T');
            if (timeStart >= 0) datePart = datePart[..timeStart];
            int years = datePart.IndexOf('Y');
            int months = datePart.IndexOf('M');
            int dateStart = text.StartsWith('-') ? 2 : 1;
            int monthStart = Math.Max(dateStart, years + 1);
            if ((years > dateStart && datePart[dateStart..years].ContainsAnyExcept('0')) ||
                (months > monthStart && datePart[monthStart..months].ContainsAnyExcept('0')))
                return null;

            return duration;
        }
        catch (Exception error) when (error is FormatException or OverflowException)
        {
            return null;
        }
    }

    private static DateTime? ReadScheduleDate(StepEntity entity, int index)
    {
        if (!DateTime.TryParse(entity.GetString(index), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date))
            return null;
        return date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date;
    }
}
