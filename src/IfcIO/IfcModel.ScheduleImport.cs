using System.Globalization;
using IfcIO.Core;
using IfcIO.Model;
using IfcIO.Model.Sequence;
using IfcIO.Schema;

namespace IfcIO;

// An IFC2X3 date select, including its original precision and time-zone attributes.
internal sealed record Ifc2x3DateSelect(string Type, string[] Arguments, Ifc2x3DateSelect? Date = null, Ifc2x3DateSelect? TimeOrZone = null);
internal sealed record Ifc2x3TaskStatus(double? ActualDuration, double? RemainingTime, double? FreeFloat, double? TotalFloat,
    bool? IsCritical, Ifc2x3DateSelect? StatusTime, double? StartFloat, double? FinishFloat);

public sealed partial class IfcModel
{
    private void ReadWorkSchedules(StepFile step, Dictionary<int, IfcElement> elements, StepEntity? unitAssignment)
    {
        var warnings = new List<string>();
        ScheduleImportWarnings = warnings;
        // Only a missing project time unit defaults to seconds.
        double? secondsPerTimeUnit = ParseProjectUnitFactor(step, unitAssignment, ".TIMEUNIT.", out var timeUnit);
        // A time the model cannot hold is not read, and the entity that gives it is named
        double? Ifc2x3Seconds(StepEntity owner, double? value)
        {
            if (value is not double v) return null;
            if (timeUnit is not null && secondsPerTimeUnit is null)
            {
                string unit = timeUnit.GetString(2) ?? timeUnit.Type;
                warnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{owner.Type} #{owner.Id}: a time of {v} is not imported because project time unit #{timeUnit.Id} '{unit}' cannot be converted to seconds."));
                return null;
            }
            double seconds = v * (secondsPerTimeUnit ?? 1.0);
            if (double.IsFinite(seconds) && (seconds != 0 || v == 0)) return seconds;
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"{owner.Type} #{owner.Id}: a time of {v} is out of range and not imported."));
            return null;
        }

        TimeSpan? ProjectIfc2x3Time(StepEntity owner, double seconds)
        {
            // To the tick, up to the longest time span, which its seconds written back give
            if (Math.Abs(seconds) <= TimeSpan.MaxValue.TotalSeconds)
            {
                double ticks = Math.Round(seconds * TimeSpan.TicksPerSecond);
                return ticks >= long.MaxValue ? TimeSpan.MaxValue : ticks <= long.MinValue ? TimeSpan.MinValue : TimeSpan.FromTicks((long)ticks);
            }
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"{owner.Type} #{owner.Id}: a time of {seconds} seconds is out of range and not imported."));
            return null;
        }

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
            };
            if (entity.Arguments.Count != 12 && entity.GetRaw(10) is { } rawFloat)
            {
                if (rawFloat.TrimStart().StartsWith('\''))
                    schedule.TotalFloat = entity.GetString(10) is { } totalFloat ? IfcLagTime.ReadFixedDuration(totalFloat) : null;
                else if (Ifc2x3Seconds(entity, entity.GetReal(10)) is double seconds)
                {
                    schedule.TotalFloat = ProjectIfc2x3Time(entity, seconds);
                    if (schedule.TotalFloat.HasValue) schedule.Ifc2x3TotalFloatSeconds = seconds;
                }
            }
            if (Schema == IfcSchema.Ifc2x3 && entity.Arguments.Count == 15)
            {
                schedule.Ifc2x3Identifier = entity.GetString(5);
                schedule.Ifc2x3Purpose = entity.GetString(8);
                schedule.Ifc2x3DurationSeconds = Ifc2x3Seconds(entity, entity.GetReal(9));
                string? type = entity.GetRaw(13)?.Trim().ToUpperInvariant();
                if (type is ".ACTUAL." or ".BASELINE." or ".PLANNED." or ".USERDEFINED." or ".NOTDEFINED.")
                    schedule.Ifc2x3ControlType = type;
                schedule.Ifc2x3UserDefinedControlType = entity.GetString(14);
            }
            else if (Schema != IfcSchema.Ifc2x3 && entity.Arguments.Count == 14)
            {
                string? type = entity.GetRaw(13)?.ToUpperInvariant();
                if (type is ".ACTUAL." or ".BASELINE." or ".PLANNED." or ".USERDEFINED." or ".NOTDEFINED.")
                    schedule.Ifc4PredefinedType = type;
                schedule.Ifc4ObjectType = entity.GetString(4);
            }
            if (ReadScheduleDate(step, entity, 6) is { } created) schedule.CreationDate = created;
            if (Schema == IfcSchema.Ifc2x3)
            {
                schedule.Ifc2x3Dates = ReadIfc2x3ScheduleDates(step, entity, [(6, 6), (startIndex, 11), (startIndex + 1, 12)]);
            }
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
                string? objectType = entity.GetString(4);
                if (objectType is not null &&
                    Array.Find(Enum.GetNames<IfcTaskType>(), name => name.Equals(objectType, StringComparison.OrdinalIgnoreCase)) is { } named)
                    task.TaskType = Enum.Parse<IfcTaskType>(named);
                task.Ifc2x3ObjectType = (task.TaskType, objectType);
            }
            else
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
            }
            task.ImportedIsMilestone = entity.GetBool(statusIndex + 2);
            tasks.Add(entity.Id, task);
        }

        // IFC2X3 gives a task its time through the relation that assigns it to a schedule. The model holds one time a
        // task: with another time in a second schedule, the first is kept and the other reported.
        var timeOf = new Dictionary<int, int>();
        foreach (var relation in step.IndexedOfType("IFCRELASSIGNSTASKS")
            .Where(relation => relation.GetRef(6) is int scheduleId && schedules.ContainsKey(scheduleId)))
        {
            if (step.Find(relation.GetRef(7)) is not { Type: "IFCSCHEDULETIMECONTROL" } time) continue;
            foreach (int taskId in relation.GetRefList(4))
            {
                if (!tasks.TryGetValue(taskId, out var task)) continue;
                if (timeOf.TryGetValue(taskId, out int kept))
                {
                    // Each assignment has a time control of its own; one that gives the same time is no conflict
                    if (kept != time.Id && !SameScheduleTime(step, step.Find(kept)!, time))
                        warnings.Add(string.Create(CultureInfo.InvariantCulture,
                            $"IFCTASK #{taskId}: its time #{time.Id} in IFCRELASSIGNSTASKS #{relation.Id} not imported, the task keeps its time #{kept} from another schedule."));
                    continue;
                }
                timeOf.Add(taskId, time.Id);
                task.Time = ReadScheduleTimeControl(step, time, seconds => ProjectIfc2x3Time(time, seconds), value => Ifc2x3Seconds(time, value), warnings);
            }
        }

        if (Schema == IfcSchema.Ifc2x3)
            foreach (var task in tasks.Values) task.Ifc2x3ImportedTiming = task.CurrentTiming;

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
            // IFC2X3 gives the lag as a time measure
            else if (Schema == IfcSchema.Ifc2x3 && Ifc2x3Seconds(relation, relation.GetReal(6)) is double lagSeconds &&
                lagSeconds != 0 && ProjectIfc2x3Time(relation, lagSeconds) is { } lagTime)
                link.Lag = new IfcLagTime(System.Xml.XmlConvert.ToString(lagTime), IfcLagDurationType.ElapsedTime) { Ifc2x3Seconds = lagSeconds };
        }

        var assignments = InFileOrder(step, "IFCRELASSIGNSTOCONTROL", "IFCRELASSIGNSTASKS")
            .Where(relation => relation.GetRef(6) is int scheduleId && schedules.ContainsKey(scheduleId))
            .ToLookup(relation => relation.GetRef(6)!.Value);
        foreach (var (scheduleId, schedule) in schedules)
        {
            // In file order: IFC2X3 assigns each timed task in a relation of its own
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

    // A date as IFC4 writes it, as text, or as IFC2X3 writes it, as an IFCDATEANDTIME or IFCCALENDARDATE entity
    private static DateTime? ReadScheduleDate(StepFile step, StepEntity entity, int index) =>
        entity.GetRef(index) is int id ? ReadIfc2x3Date(step, step.Find(id)) : ReadScheduleDate(entity, index);

    /// <summary>Entities of two types in the order the file gives them, across both types.</summary>
    private static IEnumerable<StepEntity> InFileOrder(StepFile step, string first, string second)
    {
        var a = step.IndexedOfType(first);
        var b = step.IndexedOfType(second);
        if (!a.Any()) return b;
        if (!b.Any()) return a;
        // Entities are kept in the order they were read, so one pass gives the order between the types
        return step.EntityValues.Where(e => e.Type.Equals(first, StringComparison.OrdinalIgnoreCase) ||
            e.Type.Equals(second, StringComparison.OrdinalIgnoreCase)).ToList();
    }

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
            var value = new DateTime(year, month, day);
            if (time is { Type: "IFCLOCALTIME" })
            {
                value = value.AddHours(time.GetInt(0) ?? 0).AddMinutes(time.GetInt(1) ?? 0)
                    .AddTicks((long)Math.Round((time.GetReal(2) ?? 0) * TimeSpan.TicksPerSecond));
                // A zone ahead of UTC is subtracted to give UTC; a time without a zone stays unspecified
                if (step.Find(time.GetRef(3)) is { Type: "IFCCOORDINATEDUNIVERSALTIMEOFFSET" } zone)
                {
                    var offset = TimeSpan.FromHours(zone.GetInt(0) ?? 0) + TimeSpan.FromMinutes(zone.GetInt(1) ?? 0);
                    value = zone.GetRaw(2)?.Equals(".BEHIND.", StringComparison.OrdinalIgnoreCase) == true ? value + offset : value - offset;
                    value = DateTime.SpecifyKind(value, DateTimeKind.Utc);
                }
                // Daylight saving time is ahead of the basis time by its offset
                if (time.GetInt(4) is int daylightSaving) value = value.AddHours(-daylightSaving);
            }
            return value;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static IfcTaskTime ReadScheduleTimeControl(StepFile step, StepEntity entity, Func<double, TimeSpan?> project,
        Func<double?, double?> seconds, List<string> warnings)
    {
        var result = new IfcTaskTime(ReadScheduleDate(step, entity, 8), ReadScheduleDate(step, entity, 12), entity.GetReal(22))
        {
            Name = entity.GetString(2),
            ActualStartDate = ReadScheduleDate(step, entity, 5),
            EarlyStartDate = ReadScheduleDate(step, entity, 6),
            LateStartDate = ReadScheduleDate(step, entity, 7),
            ActualFinishDate = ReadScheduleDate(step, entity, 9),
            EarlyFinishDate = ReadScheduleDate(step, entity, 10),
            LateFinishDate = ReadScheduleDate(step, entity, 11),
        };
        result.Ifc2x3Dates = ReadIfc2x3ScheduleDates(step, entity, [(5, 5), (6, 6), (7, 7), (8, 8), (9, 9), (10, 10), (11, 11), (12, 12)]);
        // Infer from planned dates only if ScheduleDuration is absent, not if it cannot be converted.
        if (entity.GetReal(13) is double duration)
        {
            if (seconds(duration) is double converted && project(converted) is { } projected)
            {
                result.Duration = projected;
                result.UneditedIfc2x3DurationSeconds = converted;
            }
            else result.Duration = null;
            result.Ifc2x3DurationNotImported = result.Duration is null;
        }
        result.Ifc2x3DurationEdited = false;
        if (entity.Arguments.Skip(14).Take(8).Any(arg => arg != "$"))
        {
            var statusTime = ReadIfc2x3DateSelect(step, entity.GetRef(19));
            if (statusTime is null && entity.GetRaw(19) is not null)
                warnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{entity.Type} #{entity.Id}: its StatusTime could not be retained."));
            result.Ifc2x3Status = new(seconds(entity.GetReal(14)), seconds(entity.GetReal(15)), seconds(entity.GetReal(16)),
                seconds(entity.GetReal(17)), entity.GetBool(18), statusTime, seconds(entity.GetReal(20)), seconds(entity.GetReal(21)));
        }
        return result;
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

    private static bool IsLegacyCostRate(StepEntity value) =>
        value is { Type: "IFCAPPLIEDVALUE", Arguments.Count: 10 } && IsIfcIOUnitRate(value) && value.GetRaw(3) is null;

    /// <summary>Reads the values and quantities of an IFC2X3 cost item, or of one from an earlier IfcIO export, once
    /// every relation that gives them is known. A value with a unit basis is priced for the item's quantity;
    /// without a basis only the identified legacy IfcIO encoding represents a rate.
    /// Compatible quantities of one kind are summed; of several kinds, the kind of the rate's basis is used, and without
    /// one none is, with a warning.</summary>
    private static void ReadCostItemValues(StepFile step, StepEntity? assignment, Model.Cost.IfcCostItem item, int itemId, List<StepEntity> values,
        List<StepEntity> quantities, HashSet<int> legacyRates, string currency, List<string> warnings, IfcSchema schema,
        List<(int ItemId, Model.Cost.IfcCostValue Value)>? bareAmounts = null)
    {
        // Without a project currency, an amount given without a unit is in its item's schedule currency, which is known
        // only once the schedules are read
        bool Bare(StepEntity value) => bareAmounts is not null && value.GetRef(2) is null;
        void NotImported(StepEntity value, string? problem) =>
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"IFCCOSTITEM #{itemId}: cost value #{value.Id} not imported, {problem}."));

        // Each rate's kind of quantity, from its basis measure or its unit label
        var read = new List<(StepEntity Value, double Amount, string Currency, bool IsRate, StepEntity? Basis, string? Kind)>();
        bool hasOtherValues = legacyRates.Count > 0 && values.Any(value => !legacyRates.Contains(value.Id));
        foreach (var value in values)
        {
            if (!TryReadAppliedValue(step, value, currency, 0, out double amount, out string? valueCurrency, out string? problem) ||
                valueCurrency is null)
            {
                NotImported(value, problem ?? "its value is not monetary");
                continue;
            }
            // Earlier IfcIO exported its informational rate beside already extended charges.
            if (hasOtherValues && legacyRates.Contains(value.Id))
            {
                item.UnitRate = amount;
                item.UnitRateCurrency = Bare(value) ? null : valueCurrency;
                item.UnitBasis = value.GetString(1);
                continue;
            }
            var basis = step.Find(value.GetRef(3)) is { Type: "IFCMEASUREWITHUNIT" } measure ? measure : null;
            if (basis is null && value.GetRaw(3) is not null)
            {
                NotImported(value, "its unit basis is not an IfcMeasureWithUnit");
                continue;
            }
            bool isRate = basis is not null || legacyRates.Contains(value.Id);
            string? kind = basis is not null ? QuantityKindOfBasis(step, basis) : isRate ? QuantityKindOfLabel(value.GetString(1)) : null;
            if (basis is not null && kind is null)
            {
                NotImported(value, "its unit basis does not name a supported quantity kind");
                continue;
            }
            read.Add((value, amount, valueCurrency, isRate, basis, kind));
        }

        var kinds = quantities.Where(q => q.Type.StartsWith("IFCQUANTITY", StringComparison.OrdinalIgnoreCase) && q.GetReal(3) is double v && double.IsFinite(v))
            .GroupBy(q => q.Type.ToUpperInvariant()).ToList();
        IGrouping<string, StepEntity>? GroupOf(string? kind) => kinds.Count == 1 ? kinds[0] : kinds.FirstOrDefault(k => k.Key == kind);

        // The item's quantity is that of its first rate's kind, or its only kind
        var used = GroupOf(read.Where(v => v.IsRate).Select(v => v.Kind).FirstOrDefault(k => k is not null));
        bool legacyQuantityLayout = step.Find(itemId)?.Arguments.Count is 6 or 8;
        if (kinds.Count > 1 && used is null)
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"IFCCOSTITEM #{itemId}: quantities of {kinds.Count} kinds and no unit to choose between them; saving omits all takeoffs ({string.Join(", ", kinds.Select(k => k.Key))})."));
        var units = new Dictionary<string, CostQuantityUnits>(StringComparer.Ordinal);
        CostQuantityUnits UnitsOf(IGrouping<string, StepEntity> group)
        {
            if (!units.TryGetValue(group.Key, out var result))
                units.Add(group.Key, result = ReadCostQuantityUnits(step, assignment, group.Select(q => q.Id).ToList(), schema));
            return result;
        }

        bool incompatible = schema == IfcSchema.Ifc2x3 && used is not null && used.Skip(1).Any() &&
            UnitsOf(used) is { HasUnit: true, CommonUnit: null, CanonicalTotal: null, Source: null };
        if (incompatible)
        {
            item.Ifc2x3IncompatibleQuantityUnits = true;
            warnings.Add(string.Create(CultureInfo.InvariantCulture,
                $"IFCCOSTITEM #{itemId}: incompatible quantity units cannot be combined or written back."));
        }
        else if (used is not null)
        {
            var selected = UnitsOf(used);
            double raw = selected.Type is null ? used.Sum(q => q.GetReal(3)!.Value) : selected.RawTotal;
            if (selected.Source is { UsesNamedUnit: true } original)
                item.Quantity = original.Canonical.DivideAndRound(new PropertyDecimal(1, 0));
            else if (double.IsFinite(raw)) item.Quantity = raw;
            else if (selected.CanonicalTotal is double canonical) item.Quantity = canonical;
            else if (schema == IfcSchema.Ifc2x3)
            {
                item.Ifc2x3UnrepresentableQuantity = true;
                warnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"IFCCOSTITEM #{itemId}: its {used.Key} takeoff cannot be represented or written back."));
            }
            string? description = used.Select(q => q.GetString(1)).FirstOrDefault(d => !string.IsNullOrEmpty(d));
            item.Ifc2x3QuantityDescription = description;
            // Only the old IfcIO layout encoded its unit string in the quantity description.
            if (legacyQuantityLayout && description is not null) item.UnitBasis = description;
        }

        var priced = new List<(StepEntity Value, double Amount, string Currency, bool IsRate, StepEntity? Basis, string? Kind,
            IGrouping<string, StepEntity>? Group, double Rate, double Total, bool PerQuantityUnit,
            (string Label, double Quantity, bool ContextCount)? KeptBasis, Model.Cost.Ifc2x3PhysicalContextUnit? NamedUnit)>();
        foreach (var (value, amount, valueCurrency, isRate, basis, kind) in read)
        {
            var group = isRate ? GroupOf(kind) : null;
            // A basis of a known kind prices only a quantity of that kind, even when the item has no other
            if (basis is not null && kind is not null && group is not null && group.Key != kind) group = null;
            if (schema == IfcSchema.Ifc2x3 && basis is not null && group is not null &&
                UnitsOf(group) is { Type: { } type, CommonUnit: int quantityUnit } &&
                step.Find(basis.GetRef(1)) is { } basisUnit &&
                CaptureNamedCostUnit(step, basisUnit, type) is not null &&
                CaptureNamedCostUnit(step, step.Find(quantityUnit), type) is not null &&
                !EquivalentContextUnits(step, basisUnit, step.Find(quantityUnit))) group = null;
            double rate = amount;
            double total = amount;
            // Set when the rate is known per unit of the item's quantity, so that the item's unit rate times its
            // quantity gives the same total
            bool perQuantityUnit = false;
            (string Label, double Quantity, bool ContextCount)? keptBasis = null;
            Model.Cost.Ifc2x3PhysicalContextUnit? namedUnit = null;
            if (basis is not null && group is not null)
            {
                // A basis measure prices the quantity of its kind converted to the basis's unit, as in IFC4
                var groupUnits = UnitsOf(group);
                if (!TryExtendCostRate(step, value, amount, groupUnits, out total, out double? perUnit, out string? problem))
                {
                    NotImported(value, problem);
                    continue;
                }
                if (perUnit is double converted && groupUnits.CanonicalTotal is not null)
                {
                    rate = converted;
                    perQuantityUnit = true;
                }
                else if (group == used && CostBasis(step, basis, allowGenericCount: true) is { ContextCount: true } context)
                {
                    keptBasis = context;
                    rate = amount / context.Quantity;
                    perQuantityUnit = true;
                }
                else if (group == used && group.Key == kind &&
                    ReadIfc2x3PhysicalContextUnit(step, group.Key, groupUnits, basis) is { } source)
                {
                    item.Ifc2x3PhysicalQuantityUnit = source.Unit;
                    item.UnitBasis = source.Unit.Name;
                    namedUnit = source.Unit;
                    keptBasis = (source.Unit.Name, source.Denominator, false);
                    rate = amount / source.Denominator;
                    perQuantityUnit = true;
                }
            }
            else if (basis is not null)
            {
                // Without a quantity of its kind, a rate keeps its basis and is not billed for a quantity
                var named = ReadIfc2x3PhysicalContextUnit(step, kind!, basis);
                if ((named is { } known ? (known.Unit.Name, known.Denominator, false) : CostBasis(step, basis, allowGenericCount: true)) is not { } noQuantityBasis)
                {
                    NotImported(value, "its unit basis cannot be kept without a quantity of its kind");
                    continue;
                }
                namedUnit = named?.Unit;
                keptBasis = noQuantityBasis;
                rate = amount / noQuantityBasis.Quantity;
            }
            else if (group is not null)
            {
                if (incompatible && group == used)
                {
                    NotImported(value, "its quantity units cannot be combined");
                    continue;
                }
                total = amount * group.Sum(q => q.GetReal(3)!.Value);
            }
            if (!double.IsFinite(total))
            {
                NotImported(value, "its amount for the quantity is out of range");
                continue;
            }
            priced.Add((value, amount, valueCurrency, isRate, basis, kind, group, rate, total, perQuantityUnit, keptBasis, namedUnit));
        }

        // Preserve a distinct value when the item's single UnitRate cannot carry its attributes. A value that is not
        // imported does not count: it is not saved either, and the item must read back the same.
        bool singleRate = priced.Count == 1;
        bool quantityUsedForUnitRate = false;
        foreach (var (value, amount, valueCurrency, isRate, basis, kind, group, rate, total, perQuantityUnit, keptBasis, namedUnit) in priced)
        {
            bool nativeCostValue = value is { Type: "IFCCOSTVALUE", Arguments.Count: 8 };
            bool qualified = nativeCostValue && (value.GetRaw(4) is not null || value.GetRaw(5) is not null || value.GetRaw(7) is not null);
            bool itemRate = singleRate && isRate && IsIfcIOUnitRate(value) && !qualified;
            bool useCanonicalQuantity = perQuantityUnit && keptBasis is null && group is not null;
            double? projectedQuantity = useCanonicalQuantity ? UnitsOf(group!).CanonicalTotal : item.Quantity;
            double? projectedTotal = projectedQuantity * rate;
            bool canProjectRate = double.IsFinite(rate) && (group is null || UnitsOf(group).Source is null &&
                (double.IsNormal(rate) || amount == 0) && projectedTotal is double product && double.IsFinite(product) &&
                (product != 0 || total == 0));

            // The item's unit rate must price the selected takeoff. Keep the already extended cost if
            // it prices a different group or a per-unit rate cannot safely represent the extension.
            if (itemRate && group == used && canProjectRate &&
                (basis is null || keptBasis is not null || perQuantityUnit))
            {
                if (useCanonicalQuantity)
                    (item.Quantity, item.UnitBasis) = (projectedQuantity, UnitsOf(group!).CanonicalLabel);
                item.UnitRate = rate;
                item.UnitRateCurrency = Bare(value) ? null : valueCurrency;
                quantityUsedForUnitRate = group is not null;
                if (keptBasis is { } rateBasis)
                {
                    item.UnitBasis = rateBasis.Label;
                    if (rateBasis.ContextCount || namedUnit is not null)
                        item.Ifc2x3ContextRate = (rateBasis.Label, rateBasis.Quantity, amount, rate, namedUnit?.Measure);
                    if (namedUnit is not null) item.Ifc2x3PhysicalQuantityUnit = namedUnit;
                }
                else if (basis is null && value.GetString(1) is { Length: > 0 } label) item.UnitBasis = label;
            }
            else
            {
                item.AddCostValue(total, valueCurrency, value.GetString(6), value.GetString(0));
                var cost = item.CostValues[^1];
                if (Bare(value)) bareAmounts!.Add((itemId, cost));
                if (group is null && keptBasis is { } kept)
                {
                    (cost.UnitBasis, cost.Ifc4BasisQuantity, cost.Ifc4ContextCountBasis) = kept;
                    cost.Ifc2x3NamedBasisUnit = namedUnit;
                    if (schema == IfcSchema.Ifc2x3) cost.IsCatalogueRate = true;
                }
                // Only the selected quantity group is emitted. A value for a different group must stay extended.
                else if (group is not null && group == used && basis is not null)
                {
                    if (schema == IfcSchema.Ifc2x3 && units[group.Key] is { Source: not null, Type: { } unitType } &&
                        (keptBasis?.Label ?? units[group.Key].CanonicalLabel) is { } label && kind == group.Key &&
                        ReadListedCostQuote(step, value, unitType, label, amount, total) is { } exact)
                    {
                        cost.UnitBasis = label;
                        cost.Ifc2x3ExactBilledBasis = (label, exact.Measure, exact.Unit, amount, total);
                    }
                    else if ((schema != IfcSchema.Ifc2x3 || units[group.Key].Source is null) &&
                        (keptBasis ?? CostBasis(step, basis, allowGenericCount: true)) is { } billed)
                    {
                        cost.UnitBasis = billed.Label;
                        cost.Ifc2x3BilledBasis = (billed.Label, billed.Quantity, billed.ContextCount, amount, total, namedUnit?.Measure);
                    }
                    else warnings.Add(string.Create(CultureInfo.InvariantCulture,
                        $"IFCCOSTITEM #{itemId}: the unit basis of cost value #{value.Id} cannot be saved; only its extended amount is retained."));
                }
                else if (group is not null && schema == IfcSchema.Ifc2x3)
                    warnings.Add(string.Create(CultureInfo.InvariantCulture,
                        $"IFCCOSTITEM #{itemId}: saving omits the {group.Key} takeoff; cost value #{value.Id} ('{value.GetString(0)}') is written as its extended amount without its rate basis."));
                if (qualified)
                {
                    cost.Ifc2x3ApplicableDate = ReadIfc2x3DateSelect(step, value.GetRef(4));
                    cost.Ifc2x3FixedUntilDate = ReadIfc2x3DateSelect(step, value.GetRef(5));
                    cost.Ifc2x3Condition = value.GetString(7);
                    warnings.Add(string.Create(CultureInfo.InvariantCulture,
                        $"IFCCOSTITEM #{itemId}: the current totals do not evaluate the applicability dates or condition of cost value #{value.Id}."));
                    if (value.GetRaw(4) is not null && cost.Ifc2x3ApplicableDate is null ||
                        value.GetRaw(5) is not null && cost.Ifc2x3FixedUntilDate is null)
                        warnings.Add(string.Create(CultureInfo.InvariantCulture,
                            $"IFCCOSTITEM #{itemId}: a date of cost value #{value.Id} could not be retained."));
                }
            }
        }

        if (schema == IfcSchema.Ifc2x3 && used is not null)
            foreach (var omitted in kinds.Where(k => k != used && !priced.Any(p => p.Group == k)))
                warnings.Add(string.Create(CultureInfo.InvariantCulture,
                    $"IFCCOSTITEM #{itemId}: saving omits the unpriced {omitted.Key} takeoff."));

        // An unpriced physical quantity keeps its kind and magnitude regardless of its description.
        if (used is not null && !incompatible && !quantityUsedForUnitRate && (!legacyQuantityLayout || item.UnitRate is null && item.UnitBasis is null))
        {
            var usedUnits = UnitsOf(used);
            if (usedUnits.CanonicalTotal is double canonical && usedUnits.CanonicalLabel is { } label)
                (item.Quantity, item.UnitBasis) = (canonical, label);
            if (schema == IfcSchema.Ifc2x3 && usedUnits.Source is { } original)
                item.Ifc2x3SourceQuantities = original;
            if (used.Key == "IFCQUANTITYCOUNT" && step.Find(usedUnits.CommonUnit) is { Type: "IFCCONTEXTDEPENDENTUNIT" } unit &&
                unit.GetString(2) is { Length: > 0 } name)
                item.UnitBasis = item.Ifc2x3QuantityContextUnit = name;
            else if (Ifc2x3UnpricedPhysicalContextUnit(step, used.Key, usedUnits) is { } physical)
                (item.Ifc2x3PhysicalQuantityUnit, item.UnitBasis) = (physical, physical.Name);
        }
        item.Ifc2x3PricedQuantity = (item.Quantity, item.UnitBasis);
    }

    // The named unit of a physical quantity that no rate prices, which has no basis to take its measure from
    private static Model.Cost.Ifc2x3PhysicalContextUnit? Ifc2x3UnpricedPhysicalContextUnit(StepFile step, string kind, CostQuantityUnits quantities)
    {
        string? measure = kind switch
        {
            "IFCQUANTITYLENGTH" => "IFCLENGTHMEASURE",
            "IFCQUANTITYAREA" => "IFCAREAMEASURE",
            "IFCQUANTITYVOLUME" => "IFCVOLUMEMEASURE",
            "IFCQUANTITYWEIGHT" => "IFCMASSMEASURE",
            "IFCQUANTITYTIME" => "IFCTIMEMEASURE",
            _ => null,
        };
        if (measure is null || quantities.Type is not { } unitType ||
            step.Find(quantities.CommonUnit) is not { Type: "IFCCONTEXTDEPENDENTUNIT" } unit ||
            !string.Equals(unit.GetRaw(1), unitType, StringComparison.OrdinalIgnoreCase) || unit.GetString(2) is not { Length: > 0 } name ||
            step.Find(unit.GetRef(0)) is not { Type: "IFCDIMENSIONALEXPONENTS", Arguments.Count: 7 } dimensions)
            return null;
        var exponents = new string[7];
        for (int i = 0; i < exponents.Length; i++)
        {
            if (dimensions.GetInt(i) is not int exponent) return null;
            exponents[i] = StepWriter.Number(exponent);
        }
        return new(name, kind, unitType, string.Join(',', exponents), measure);
    }

    private static (Model.Cost.Ifc2x3PhysicalContextUnit Unit, double Denominator)? ReadIfc2x3PhysicalContextUnit(
        StepFile step, string kind, CostQuantityUnits quantities, StepEntity basis) =>
        quantities.CanonicalLabel is not null && EquivalentContextUnits(step, step.Find(quantities.CommonUnit), step.Find(basis.GetRef(1)))
            ? ReadIfc2x3PhysicalContextUnit(step, kind, basis) : null;

    // The named length, area, volume, mass or time unit of a basis, which has no conversion to metres, kilograms or seconds
    private static (Model.Cost.Ifc2x3PhysicalContextUnit Unit, double Denominator)? ReadIfc2x3PhysicalContextUnit(
        StepFile step, string kind, StepEntity basis)
    {
        if (step.Find(basis.GetRef(1)) is not { Type: "IFCCONTEXTDEPENDENTUNIT" } unit || unit.GetString(2) is not { } name ||
            unit.GetRaw(1)?.Trim().ToUpperInvariant() is not { } unitType || QuantityKindOfUnitType(unitType) != kind ||
            step.Find(unit.GetRef(0)) is not { Type: "IFCDIMENSIONALEXPONENTS", Arguments.Count: 7 } dimensions ||
            basis.GetRaw(0) is not { } token || token.IndexOf('(') is not (> 0 and var open) ||
            !TryReadNumber(token, out double denominator) || denominator <= 0)
            return null;
        var exponents = new string[7];
        for (int i = 0; i < exponents.Length; i++)
        {
            if (dimensions.GetInt(i) is not int exponent) return null;
            exponents[i] = StepWriter.Number(exponent);
        }
        return (new(name, kind, unitType, string.Join(',', exponents), token[..open].Trim().ToUpperInvariant()), denominator);
    }

    private static Dictionary<int, Ifc2x3DateSelect>? ReadIfc2x3ScheduleDates(StepFile step, StepEntity owner,
        ReadOnlySpan<(int Source, int Target)> indices)
    {
        Dictionary<int, Ifc2x3DateSelect>? dates = null;
        foreach (var (source, target) in indices)
            if (ReadIfc2x3DateSelect(step, owner.GetRef(source)) is { } date)
                (dates ??= []).Add(target, date);
        return dates;
    }

    private static Ifc2x3DateSelect? ReadIfc2x3DateSelect(StepFile step, int? id)
    {
        static Ifc2x3DateSelect? Calendar(StepEntity? date) =>
            date is { Type: "IFCCALENDARDATE", Arguments.Count: 3 } && date.GetInt(0) is > 0 and var day &&
            date.GetInt(1) is >= 1 and <= 12 and var month && date.GetInt(2) is int year &&
            day <= DateTime.DaysInMonth(2000 + year % 400, month) // The Gregorian leap-year cycle repeats every 400 years.
                ? new(date.Type, date.Arguments.ToArray()) : null;

        Ifc2x3DateSelect? LocalTime(StepEntity? time)
        {
            if (time is not { Type: "IFCLOCALTIME", Arguments.Count: 5 } || time.GetInt(0) is null ||
                time.GetRaw(1) is not null && time.GetInt(1) is null || time.GetRaw(2) is not null && time.GetReal(2) is null ||
                time.GetRaw(4) is not null && time.GetInt(4) is null)
                return null;
            Ifc2x3DateSelect? zone = null;
            if (time.GetRaw(3) is not null)
            {
                if (step.Find(time.GetRef(3)) is not { Type: "IFCCOORDINATEDUNIVERSALTIMEOFFSET", Arguments.Count: 3 } offset ||
                    offset.GetInt(0) is null || offset.GetRaw(1) is not null && offset.GetInt(1) is null ||
                    offset.GetRaw(2)?.ToUpperInvariant() is not (".AHEAD." or ".BEHIND."))
                    return null;
                zone = new(offset.Type, offset.Arguments.ToArray());
            }
            return new(time.Type, time.Arguments.ToArray(), TimeOrZone: zone);
        }

        var entity = step.Find(id);
        return entity?.Type switch
        {
            "IFCCALENDARDATE" => Calendar(entity),
            "IFCLOCALTIME" => LocalTime(entity),
            "IFCDATEANDTIME" when Calendar(step.Find(entity.GetRef(0))) is { } day &&
                LocalTime(step.Find(entity.GetRef(1))) is { } time => new(entity.Type, [], day, time),
            _ => null,
        };
    }

    // Two IFC2X3 schedule time controls give the same time when all but their GlobalId are the same
    private static bool SameScheduleTime(StepFile step, StepEntity first, StepEntity second)
    {
        return first.Arguments.Count == second.Arguments.Count &&
            Enumerable.Range(1, first.Arguments.Count - 1).All(i => SameArgument(first, second, i, depth: 0));

        // The dates are references, which each control may give to records of its own: a date, its local time and its
        // zone, of five attributes at most
        bool SameArgument(StepEntity a, StepEntity b, int index, int depth) =>
            string.Equals(a.GetRaw(index), b.GetRaw(index), StringComparison.Ordinal) ||
            depth < 3 && step.Find(a.GetRef(index)) is { } x && step.Find(b.GetRef(index)) is { } y && x.Type == y.Type &&
            x.Arguments.Count <= 5 && x.Arguments.Count == y.Arguments.Count && Enumerable.Range(0, x.Arguments.Count).All(i => SameArgument(x, y, i, depth + 1));
    }

    private static string? CostBasisMeasureType(StepEntity basis) => basis.GetRaw(0) is { } measure &&
        measure.IndexOf('(') is > 0 and var open ? measure[..open].Trim().ToUpperInvariant() : null;

    private static bool IsGenericCostBasisMeasure(string? measure) => measure is
        "IFCREAL" or "IFCINTEGER" or "IFCNUMERICMEASURE" or "IFCCONTEXTDEPENDENTMEASURE";

    private static string? NamedContextCountUnit(StepFile step, StepEntity? unit) =>
        unit is { Type: "IFCCONTEXTDEPENDENTUNIT" } &&
        string.Equals(unit.GetRaw(1), ".USERDEFINED.", StringComparison.OrdinalIgnoreCase) &&
        unit.GetString(2) is { Length: > 0 } name &&
        step.Find(unit.GetRef(0)) is { Type: "IFCDIMENSIONALEXPONENTS", Arguments.Count: 7 } dimensions &&
        Enumerable.Range(0, 7).All(i => dimensions.GetInt(i) == 0) ? name : null;

    private static string? QuantityKindOfBasis(StepFile step, StepEntity basis) => CostBasisMeasureType(basis) switch
    {
        "IFCLENGTHMEASURE" or "IFCPOSITIVELENGTHMEASURE" => "IFCQUANTITYLENGTH",
        "IFCAREAMEASURE" => "IFCQUANTITYAREA",
        "IFCVOLUMEMEASURE" => "IFCQUANTITYVOLUME",
        "IFCCOUNTMEASURE" => "IFCQUANTITYCOUNT",
        "IFCMASSMEASURE" => "IFCQUANTITYWEIGHT",
        "IFCTIMEMEASURE" => "IFCQUANTITYTIME",
        // Generic numeric values do not carry dimensions; the referenced unit identifies the quantity kind.
        var measure when IsGenericCostBasisMeasure(measure) => NamedContextCountUnit(step, step.Find(basis.GetRef(1))) is not null
            ? "IFCQUANTITYCOUNT" : QuantityKindOfUnitType(step.Find(basis.GetRef(1))?.GetRaw(1)),
        _ => null,
    };

    private static string? QuantityKindOfUnitType(string? unitType) => unitType?.Trim().ToUpperInvariant() switch
    {
        ".LENGTHUNIT." => "IFCQUANTITYLENGTH",
        ".AREAUNIT." => "IFCQUANTITYAREA",
        ".VOLUMEUNIT." => "IFCQUANTITYVOLUME",
        ".MASSUNIT." => "IFCQUANTITYWEIGHT",
        ".TIMEUNIT." => "IFCQUANTITYTIME",
        _ => null,
    };

    private static string? QuantityKindOfLabel(string? label) => label?.Trim().ToLowerInvariant() switch
    {
        "m" or "lm" => "IFCQUANTITYLENGTH",
        "m2" or "sqm" => "IFCQUANTITYAREA",
        "m3" or "cum" => "IFCQUANTITYVOLUME",
        "kg" => "IFCQUANTITYWEIGHT",
        "s" => "IFCQUANTITYTIME",
        _ => null,
    };

    private static readonly HashSet<string> Ifc2x3Currencies = new(StringComparer.OrdinalIgnoreCase)
    {
        "AED", "AES", "ATS", "AUD", "BBD", "BEG", "BGL", "BHD", "BMD", "BND", "BRL", "BSD", "BWP", "BZD", "CAD", "CBD", "CHF",
        "CLP", "CNY", "CYS", "CZK", "DDP", "DEM", "DKK", "EGL", "EST", "EUR", "FAK", "FIM", "FJD", "FKP", "FRF", "GBP", "GIP",
        "GMD", "GRX", "HKD", "HUF", "ICK", "IDR", "ILS", "INR", "IRP", "ITL", "JMD", "JOD", "JPY", "KES", "KRW", "KWD", "KYD",
        "LKR", "LUF", "MTL", "MUR", "MXN", "MYR", "NLG", "NZD", "OMR", "PGK", "PHP", "PKR", "PLN", "PTN", "QAR", "RUR", "SAR",
        "SCR", "SEK", "SGD", "SKP", "THB", "TRL", "TTD", "TWD", "USD", "VEB", "VND", "XEU", "ZAR", "ZWD", "NOK",
    };

    // The old writer used the same 13 attributes for both schemas and wrote UpdateDate as a string.
    // A native IFC2X3 schedule uses a reference (or $), not a string, even if its ID equals its GlobalId.
    private static bool HasLegacyCostScheduleLayout(StepEntity schedule, IfcSchema schema) =>
        schedule.Arguments.Count == 13 && (schema != IfcSchema.Ifc2x3 ||
            schedule.GetRaw(10) is { Length: > 0 } raw && raw[0] == '\'' && ReadScheduleDate(schedule, 10) is not null);

    // The elapsed time IFC2X3 gives a lag: a fixed duration, or a ratio of a predecessor whose duration is known. A lag
    // in work time, or one whose length cannot be told, has none, and the reason says why.
    private static double? Ifc2x3Lag(double? predecessorSeconds, IfcTaskRelationship link, out string? unwritable)
    {
        unwritable = null;
        if (link.Lag is not { } lag) return null;
        if (lag.Ifc2x3Seconds is double imported) return imported;
        if (lag.DurationType == IfcLagDurationType.WorkTime)
        {
            unwritable = "IFC2X3 has no lag in work time";
            return null;
        }
        if (lag.Duration is { } text)
        {
            if (ReadIfc2x3DurationSeconds(text, IfcLagTime.ReadFixedDuration(text)) is double fixedLag) return fixedLag;
            unwritable = $"its duration {text} cannot be represented as fixed seconds";
            return null;
        }
        if (predecessorSeconds is double known)
        {
            double ratio = lag.Ratio!.Value;
            double elapsed = ratio * known;
            if (Math.Abs(elapsed) < TimeSpan.MaxValue.TotalSeconds && (elapsed != 0 || known == 0 || ratio == 0)) return elapsed;
            unwritable = "its elapsed seconds are out of range";
        }
        else unwritable = "it is a ratio of a predecessor without a duration";
        return null;
    }

    // A TimeSpan is useful for calculations, but round to IFC seconds directly from a fractional lexeme.
    private static double? ReadIfc2x3DurationSeconds(string text, TimeSpan? fixedDuration)
    {
        if (fixedDuration is not { } projection || !IfcLagTime.IsValidDuration(text)) return null;
        int dot = text.IndexOf('.');
        if (dot < 0) return projection.TotalSeconds;
        var fraction = text.AsSpan(dot, text.Length - dot - 1);
        if (!double.TryParse(fraction, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds) ||
            IfcLagTime.ReadFixedDuration(string.Concat(text.AsSpan(0, dot), "S")) is not { } whole)
            return null;
        double result = whole.TotalSeconds + (text[0] == '-' ? -seconds : seconds);
        return result != 0 || IfcLagTime.IsZeroDuration(text) ? result : null;
    }

    // IFC2X3 dates as IFCDATEANDTIME entities, in UTC or without a zone when unspecified, one per distinct date
    private sealed class Ifc2x3Dates(StepWriter writer)
    {
        private readonly Dictionary<(DateTime Date, bool HasZone), int> _written = [];
        private readonly Dictionary<Ifc2x3DateSelect, int> _selects = new(ReferenceEqualityComparer.Instance);
        private int _utc;

        public string Ref(DateTime? date) => date.HasValue ? StepWriter.Ref(Add(date.Value)) : "$";

        public string ScheduleRef(DateTime? value, Dictionary<int, Ifc2x3DateSelect>? sourceDates, int index, DateTime? fallback = null) =>
            sourceDates?.TryGetValue(index, out var original) == true ? SelectRef(original) : Ref(value ?? fallback);

        public string SelectRef(Ifc2x3DateSelect? date)
        {
            if (date is null) return "$";
            if (_selects.TryGetValue(date, out int id)) return StepWriter.Ref(id);
            string args = date.Type switch
            {
                "IFCDATEANDTIME" => $"{SelectRef(date.Date)},{SelectRef(date.TimeOrZone)}",
                "IFCLOCALTIME" => $"{date.Arguments[0]},{date.Arguments[1]},{date.Arguments[2]},{SelectRef(date.TimeOrZone)},{date.Arguments[4]}",
                _ => string.Join(',', date.Arguments),
            };
            id = writer.Add(date.Type, args);
            _selects.Add(date, id);
            return StepWriter.Ref(id);
        }

        private int Add(DateTime date)
        {
            var utc = date.Kind == DateTimeKind.Local ? date.ToUniversalTime() : date;
            bool hasZone = utc.Kind != DateTimeKind.Unspecified;
            if (_written.TryGetValue((utc, hasZone), out int id)) return id;
            if (hasZone && _utc == 0) _utc = writer.Add("IFCCOORDINATEDUNIVERSALTIMEOFFSET", "0,$,.AHEAD.");
            int day = writer.Add("IFCCALENDARDATE", $"{utc.Day},{utc.Month},{utc.Year}");
            double seconds = utc.Second + (utc.Ticks % TimeSpan.TicksPerSecond / (double)TimeSpan.TicksPerSecond);
            int time = writer.Add("IFCLOCALTIME", $"{utc.Hour},{utc.Minute},{StepWriter.RealRoundTrip(seconds)},{(hasZone ? StepWriter.Ref(_utc) : "$")},$");
            id = writer.Add("IFCDATEANDTIME", $"{StepWriter.Ref(day)},{StepWriter.Ref(time)}");
            _written.Add((utc, hasZone), id);
            return id;
        }
    }
}
