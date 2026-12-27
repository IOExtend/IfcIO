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
                StartTime = ReadScheduleDate(step, entity, startIndex),
                FinishTime = ReadScheduleDate(step, entity, startIndex + 1),
                TotalFloat = entity.Arguments.Count == 12 ? null
                    : entity.GetRaw(10) is { } rawFloat && rawFloat.TrimStart().StartsWith('\'')
                        ? entity.GetString(10) is { } totalFloat ? IfcLagTime.ReadFixedDuration(totalFloat) : null
                        // IFC2X3 gives the total float as a time measure in seconds
                        : entity.GetReal(10) is double seconds && double.IsFinite(seconds) ? TimeSpan.FromSeconds(seconds) : null,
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
            string? identification = entity.GetString(5);
            // IfcIO writes an empty TaskId, which IFC2X3 requires, for a task without identification
            if (isIfc2x3 && identification?.Length == 0) identification = null;
            var task = new IfcTask(entity.GetString(2) ?? "Task", identification)
            {
                GlobalId = entity.GetString(0) ?? IfcGuid.NewGuid(),
                Description = entity.GetString(3),
                Status = entity.GetString(statusIndex),
                Priority = entity.GetInt(statusIndex + 3),
            };
            if (isIfc2x3)
            {
                // IFC2X3 has no task type; IfcIO writes it in ObjectType
                if (entity.GetString(4) is { } objectType &&
                    Array.Find(Enum.GetNames<IfcTaskType>(), name => name.Equals(objectType, StringComparison.OrdinalIgnoreCase)) is { } named)
                    task.TaskType = Enum.Parse<IfcTaskType>(named);
            }
            else
            {
                if (entity.GetRef(statusIndex + 4) is int timeId && step.Find(timeId) is { Type: "IFCTASKTIME" } time)
                    task.Time = ReadIfcTaskTime(time);
                string? kind = entity.GetRaw(statusIndex + 5)?.Trim('.').Replace("_", "");
                if (Enum.TryParse(kind, ignoreCase: true, out IfcTaskType taskType) && Enum.IsDefined(taskType))
                    task.TaskType = taskType;
                // A user-defined type named in ObjectType, as IfcIO writes a safety task
                if (task.TaskType == IfcTaskType.UserDefined && entity.GetString(4) is { } objectType &&
                    Array.Find(Enum.GetNames<IfcTaskType>(), name => name.Equals(objectType, StringComparison.OrdinalIgnoreCase)) is { } named)
                    task.TaskType = Enum.Parse<IfcTaskType>(named);
            }
            tasks.Add(entity.Id, task);
        }

        // IFC2X3 gives a task its time through the relation that assigns it to the schedule
        foreach (var relation in step.IndexedOfType("IFCRELASSIGNSTASKS"))
        {
            if (step.Find(relation.GetRef(7)) is not { Type: "IFCSCHEDULETIMECONTROL" } time) continue;
            foreach (int taskId in relation.GetRefList(4))
                if (tasks.TryGetValue(taskId, out var task)) task.Time ??= ReadScheduleTimeControl(step, time);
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
            // IFC2X3 gives the lag as a time measure in seconds
            else if (Schema == IfcSchema.Ifc2x3 && relation.GetReal(6) is double seconds && seconds != 0 &&
                     double.IsFinite(seconds) && Math.Abs(seconds) < TimeSpan.MaxValue.TotalSeconds)
                link.TimeLag = TimeSpan.FromSeconds(seconds);
        }

        var assignments = step.IndexedOfType("IFCRELASSIGNSTOCONTROL").Concat(step.IndexedOfType("IFCRELASSIGNSTASKS"))
            .Where(relation => relation.GetRef(6) is int scheduleId && schedules.ContainsKey(scheduleId))
            .ToLookup(relation => relation.GetRef(6)!.Value);
        foreach (var (scheduleId, schedule) in schedules)
        {
            // In file order: IFC2X3 assigns each timed task in a relation of its own
            var assigned = assignments[scheduleId].OrderBy(relation => relation.Id).SelectMany(relation => relation.GetRefList(4))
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
            EarlyStartDate = earlyStart,
            EarlyFinishDate = earlyFinish,
            LateStartDate = ReadScheduleDate(entity, 9),
            LateFinishDate = ReadScheduleDate(entity, 10),
            ActualStartDate = ReadScheduleDate(entity, 16),
            ActualFinishDate = ReadScheduleDate(entity, 17),
        };
        if (time.ScheduleDuration is { } duration)
            time.Duration = IfcLagTime.ReadFixedDuration(duration);
        return time;
    }

    // A date as IFC4 writes it, as text, or as IFC2X3 writes it, as an IFCDATEANDTIME or IFCCALENDARDATE entity
    private static DateTime? ReadScheduleDate(StepFile step, StepEntity entity, int index) =>
        entity.GetRef(index) is int id ? ReadIfc2x3Date(step, step.Find(id)) : ReadScheduleDate(entity, index);

    private static DateTime? ReadIfc2x3Date(StepFile step, StepEntity? entity)
    {
        StepEntity? date = entity, time = null;
        if (entity is { Type: "IFCDATEANDTIME" })
        {
            date = step.Find(entity.GetRef(0));
            time = step.Find(entity.GetRef(1));
        }
        if (date is not { Type: "IFCCALENDARDATE" } || date.GetInt(0) is not int day || date.GetInt(1) is not int month ||
            date.GetInt(2) is not int year)
            return null;
        try
        {
            var value = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc);
            if (time is { Type: "IFCLOCALTIME" })
            {
                value = value.AddHours(time.GetInt(0) ?? 0).AddMinutes(time.GetInt(1) ?? 0).AddSeconds(time.GetReal(2) ?? 0);
                // A zone ahead of UTC is subtracted to give UTC; a time without a zone is taken as UTC
                if (step.Find(time.GetRef(3)) is { Type: "IFCCOORDINATEDUNIVERSALTIMEOFFSET" } zone)
                {
                    var offset = TimeSpan.FromHours(zone.GetInt(0) ?? 0) + TimeSpan.FromMinutes(zone.GetInt(1) ?? 0);
                    value = zone.GetRaw(2)?.Equals(".BEHIND.", StringComparison.OrdinalIgnoreCase) == true ? value + offset : value - offset;
                }
            }
            return value;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static IfcTaskTime ReadScheduleTimeControl(StepFile step, StepEntity entity)
    {
        var time = new IfcTaskTime(ReadScheduleDate(step, entity, 8), ReadScheduleDate(step, entity, 12), entity.GetReal(22))
        {
            Name = entity.GetString(2),
            ActualStartDate = ReadScheduleDate(step, entity, 5),
            EarlyStartDate = ReadScheduleDate(step, entity, 6),
            LateStartDate = ReadScheduleDate(step, entity, 7),
            ActualFinishDate = ReadScheduleDate(step, entity, 9),
            EarlyFinishDate = ReadScheduleDate(step, entity, 10),
            LateFinishDate = ReadScheduleDate(step, entity, 11),
        };
        if (entity.GetReal(13) is double seconds && double.IsFinite(seconds) && Math.Abs(seconds) < TimeSpan.MaxValue.TotalSeconds)
            time.Duration = TimeSpan.FromSeconds(seconds);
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
    private static string Ifc4CostScheduleObjectType(Model.Cost.IfcCostScheduleType type) =>
        Ifc4CostScheduleType(type) == ".USERDEFINED." ? StepWriter.Str(type.ToString().ToUpperInvariant()) : "$";

    // IfcCostScheduleTypeEnum has no actual, valuation or pricing schedule
    private static string Ifc4CostScheduleType(Model.Cost.IfcCostScheduleType type) => type switch
    {
        Model.Cost.IfcCostScheduleType.Budget => ".BUDGET.",
        Model.Cost.IfcCostScheduleType.CostPlan => ".COSTPLAN.",
        Model.Cost.IfcCostScheduleType.Estimate => ".ESTIMATE.",
        Model.Cost.IfcCostScheduleType.Tender => ".TENDER.",
        Model.Cost.IfcCostScheduleType.NotDefined => ".NOTDEFINED.",
        _ => ".USERDEFINED.",
    };

    // A cost value's amount, read as a unit rate when it is named or typed as one
    private static void ApplyCostValue(Model.Cost.IfcCostItem item, StepEntity value, string currency)
    {
        string? name = value.GetString(0);
        string? description = value.GetString(1);
        string? category = value.GetString(6);
        if (!double.TryParse(ExtractNominalValue(value.GetRaw(2)), NumberStyles.Float, CultureInfo.InvariantCulture, out double amount))
            return;
        if (string.Equals(name, "UnitRate", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(category, "UnitRate", StringComparison.OrdinalIgnoreCase))
        {
            item.UnitRate = amount;
            if (!string.IsNullOrEmpty(description)) item.UnitBasis = description;
        }
        else
        {
            item.AddCostValue(amount, currency, category, name);
        }
    }

    private static void ApplyCostQuantity(Model.Cost.IfcCostItem item, StepEntity quantity)
    {
        if (!quantity.Type.StartsWith("IFCQUANTITY", StringComparison.OrdinalIgnoreCase) || quantity.GetReal(3) is not double value)
            return;
        item.Quantity = value;
        if (quantity.GetString(1) is { Length: > 0 } basis) item.UnitBasis = basis;
    }

    // An IFC2X3 time measure, in seconds
    private static string Seconds(TimeSpan? span) => span.HasValue ? StepWriter.Real(span.Value.TotalSeconds) : "$";

    // IFC2X3 dates as IFCDATEANDTIME entities in UTC, one per distinct date
    private sealed class Ifc2x3Dates(StepWriter writer)
    {
        private readonly Dictionary<DateTime, int> _written = [];
        private int _utc;

        public string Ref(DateTime? date) => date.HasValue ? StepWriter.Ref(Add(date.Value)) : "$";

        private int Add(DateTime date)
        {
            var utc = date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date;
            if (_written.TryGetValue(utc, out int id)) return id;
            if (_utc == 0) _utc = writer.Add("IFCCOORDINATEDUNIVERSALTIMEOFFSET", "0,$,.AHEAD.");
            int day = writer.Add("IFCCALENDARDATE", $"{utc.Day},{utc.Month},{utc.Year}");
            double seconds = utc.Second + (utc.Ticks % TimeSpan.TicksPerSecond / (double)TimeSpan.TicksPerSecond);
            int time = writer.Add("IFCLOCALTIME", $"{utc.Hour},{utc.Minute},{StepWriter.Real(seconds)},{StepWriter.Ref(_utc)},$");
            id = writer.Add("IFCDATEANDTIME", $"{StepWriter.Ref(day)},{StepWriter.Ref(time)}");
            _written.Add(utc, id);
            return id;
        }
    }
}
