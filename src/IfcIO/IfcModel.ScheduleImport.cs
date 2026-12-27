using System.Globalization;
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
                TotalFloat = entity.Arguments.Count == 12 || entity.GetString(10) is not { } totalFloat ? null : IfcLagTime.ReadFixedDuration(totalFloat),
            };
            if (Schema != IfcSchema.Ifc2x3 && entity.Arguments.Count == 14)
            {
                string? type = entity.GetRaw(13)?.ToUpperInvariant();
                if (type is ".ACTUAL." or ".BASELINE." or ".PLANNED." or ".USERDEFINED." or ".NOTDEFINED.")
                    schedule.Ifc4PredefinedType = type;
                schedule.Ifc4ObjectType = entity.GetString(4);
            }
            if (ReadScheduleDate(entity, 6) is { } creationDate) schedule.CreationDate = creationDate;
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
                // A user-defined type keeps its ObjectType label; SAFETY is the label IfcIO writes a safety task with
                if (task.TaskType == IfcTaskType.UserDefined && entity.GetString(4) is { } objectType)
                {
                    if (objectType.Equals("SAFETY", StringComparison.OrdinalIgnoreCase)) task.TaskType = IfcTaskType.Safety;
                    else task.Ifc4ObjectType = objectType;
                }
                task.Ifc4IsMilestone = entity.GetBool(statusIndex + 2);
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
            var link = predecessor.AddSuccessor(successor, sequenceType);
            link.Description = relation.GetString(3);
            if (Schema != IfcSchema.Ifc2x3 && step.Find(relation.GetRef(6)) is { } lag &&
                lag.Type.Equals("IFCLAGTIME", StringComparison.OrdinalIgnoreCase))
                link.Lag = ReadIfcLagTime(lag);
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

    private static IfcLagTime? ReadIfcLagTime(StepEntity entity)
    {
        var type = entity.GetRaw(4)?.ToUpperInvariant() switch
        {
            ".ELAPSEDTIME." => IfcLagDurationType.ElapsedTime,
            ".WORKTIME." => IfcLagDurationType.WorkTime,
            _ => IfcLagDurationType.NotDefined,
        };
        if (entity.GetRaw(3) is not { } value) return null;
        int open = value.IndexOf('(');
        if (open <= 0 || !value.EndsWith(')')) return null;
        var selected = value[(open + 1)..^1].Trim();
        if (value[..open].Trim().Equals("IFCDURATION", StringComparison.OrdinalIgnoreCase) &&
            StepEntity.DecodeString(selected) is { } duration && IfcLagTime.IsValidDuration(duration))
            return new IfcLagTime(duration, type);
        if (value[..open].Trim().Equals("IFCRATIOMEASURE", StringComparison.OrdinalIgnoreCase) &&
            double.TryParse(selected, NumberStyles.Float, CultureInfo.InvariantCulture, out double ratio) && double.IsFinite(ratio))
            return new IfcLagTime(ratio, type);
        return null;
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
            Ifc4DurationType = entity.GetRaw(3)?.ToUpperInvariant() switch
            {
                ".WORKTIME." => ".WORKTIME.",
                ".ELAPSEDTIME." => ".ELAPSEDTIME.",
                ".NOTDEFINED." => ".NOTDEFINED.",
                _ => null,
            },
            EarlyStartDate = earlyStart,
            EarlyFinishDate = earlyFinish,
            LateStartDate = ReadScheduleDate(entity, 9),
            LateFinishDate = ReadScheduleDate(entity, 10),
            ActualStartDate = ReadScheduleDate(entity, 16),
            ActualFinishDate = ReadScheduleDate(entity, 17),
        };
        if (time.ScheduleDuration is { } duration)
            time.Duration = IfcLagTime.ReadFixedDuration(duration);
        else
            time.Ifc4InferredDuration = time.Duration;
        return time;
    }

    private static DateTime? ReadScheduleDate(StepEntity entity, int index)
    {
        if (!DateTime.TryParse(entity.GetString(index), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var date))
            return null;
        return date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date;
    }

    private static bool IsAppliedValue(StepEntity entity) =>
        entity.Type.Equals("IFCAPPLIEDVALUE", StringComparison.OrdinalIgnoreCase) ||
        entity.Type.Equals("IFCCOSTVALUE", StringComparison.OrdinalIgnoreCase);

    private static string ScheduleDate(DateTime? date) =>
        date.HasValue ? StepWriter.Str(Ifc4DateTime(date.Value)) : "$";

    // A user-defined schedule names its type in ObjectType, as IFC4 requires
    private static string Ifc4CostScheduleObjectType(Model.Cost.IfcCostSchedule schedule)
    {
        string? label = LegacyNamedCostScheduleType(schedule.ScheduleType.ToString()) is not null
            ? schedule.ScheduleType.ToString().ToUpperInvariant() : schedule.ObjectType;
        if (string.IsNullOrWhiteSpace(label) && Ifc4CostScheduleType(schedule.ScheduleType) == ".USERDEFINED.")
            label = "USERDEFINED";
        return StepWriter.Str(label);
    }

    private static Model.Cost.IfcCostScheduleType? LegacyNamedCostScheduleType(string? objectType) => objectType?.ToUpperInvariant() switch
    {
        "ACTUAL" => Model.Cost.IfcCostScheduleType.Actual,
        "VALUATION" => Model.Cost.IfcCostScheduleType.Valuation,
        "PRICING" => Model.Cost.IfcCostScheduleType.Pricing,
        _ => null,
    };

    // IfcCostScheduleTypeEnum has no actual, valuation or pricing schedule
    private static string Ifc4CostScheduleType(Model.Cost.IfcCostScheduleType type) => type switch
    {
        Model.Cost.IfcCostScheduleType.Budget => ".BUDGET.",
        Model.Cost.IfcCostScheduleType.CostPlan => ".COSTPLAN.",
        Model.Cost.IfcCostScheduleType.Estimate => ".ESTIMATE.",
        Model.Cost.IfcCostScheduleType.Tender => ".TENDER.",
        Model.Cost.IfcCostScheduleType.ScheduleOfRates => ".SCHEDULEOFRATES.",
        Model.Cost.IfcCostScheduleType.PricedBillOfQuantities => ".PRICEDBILLOFQUANTITIES.",
        Model.Cost.IfcCostScheduleType.UnpricedBillOfQuantities => ".UNPRICEDBILLOFQUANTITIES.",
        Model.Cost.IfcCostScheduleType.NotDefined => ".NOTDEFINED.",
        _ => ".USERDEFINED.",
    };
}
