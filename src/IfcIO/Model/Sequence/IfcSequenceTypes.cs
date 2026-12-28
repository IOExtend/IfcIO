using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;

namespace IfcIO.Model.Sequence;

/// <summary>
/// Predefined classification for construction schedule tasks conforming to buildingSMART standard IFCTASKTYPEENUM.
/// </summary>
public enum IfcTaskType
{
    Construction,
    Demolition,
    Installation,
    Maintenance,
    Move,
    Operation,
    Renovation,
    Safety,
    UserDefined,
    NotDefined,
    Attendance,
    Dismantle,
    Disposal,
    Logistic,
    Removal
}

/// <summary>
/// Predefined sequence dependency relationship between construction tasks conforming to buildingSMART IFCRELSEQUENCE.
/// </summary>
public enum IfcSequenceType
{
    StartToStart,
    StartToFinish,
    FinishToStart,
    FinishToFinish,
    UserDefined,
    NotDefined
}

/// <summary>
/// Temporal state of a building element during 4D construction schedule simulation.
/// </summary>
public enum IfcElementSimulationState
{
    /// <summary>Element construction has not yet started.</summary>
    Unstarted,

    /// <summary>Element is actively being constructed/installed at the target simulation date.</summary>
    InProgress,

    /// <summary>Element construction is fully complete.</summary>
    Constructed,

    /// <summary>Element was demolished as part of demolition tasks.</summary>
    Demolished
}

/// <summary>
/// Captures planned and actual scheduling time attributes for an IFC task.
/// Conforms to buildingSMART IFCTASKTIME (IFC4) and IFCSCHEDULETIMECONTROL (IFC2x3).
/// </summary>
public sealed class IfcTaskTime
{
    public string? Name { get; set; }
    private TimeSpan? _duration;
    public TimeSpan? Duration
    {
        get => _duration;
        set
        {
            _duration = value;
            UneditedIfc2x3DurationSeconds = null;
            Ifc2x3DurationNotImported = false;
            Ifc2x3DurationEdited = true;
        }
    }
    /// <summary>The original or explicit IFC duration lexeme. Saving IFC4 rejects invalid duration strings.</summary>
    public string? ScheduleDuration { get; set; }
    internal string? Ifc4DurationType { get; set; }
    internal Dictionary<int, Ifc2x3DateSelect>? Ifc2x3Dates { get; set; }
    internal bool Ifc2x3DurationNotImported { get; set; }
    internal bool Ifc2x3DurationEdited { get; set; }
    internal double? UneditedIfc2x3DurationSeconds { get; set; }
    internal Ifc2x3TaskStatus? Ifc2x3Status { get; set; }
    internal TimeSpan? Ifc4InferredDuration { get; set; }
    private DateTime? _actualStart, _earlyStart, _lateStart, _plannedStart;
    private DateTime? _actualFinish, _earlyFinish, _lateFinish, _plannedFinish;
    public DateTime? EarlyStartDate { get => _earlyStart; set => SetDate(ref _earlyStart, value, 6); }
    public DateTime? EarlyFinishDate { get => _earlyFinish; set => SetDate(ref _earlyFinish, value, 10); }
    public DateTime? LateStartDate { get => _lateStart; set => SetDate(ref _lateStart, value, 7); }
    public DateTime? LateFinishDate { get => _lateFinish; set => SetDate(ref _lateFinish, value, 11); }
    public DateTime? PlannedStartDate { get => _plannedStart; set => SetDate(ref _plannedStart, value, 8); }
    public DateTime? PlannedFinishDate { get => _plannedFinish; set => SetDate(ref _plannedFinish, value, 12); }
    public DateTime? ActualStartDate { get => _actualStart; set => SetDate(ref _actualStart, value, 5); }
    public DateTime? ActualFinishDate { get => _actualFinish; set => SetDate(ref _actualFinish, value, 9); }

    private void SetDate(ref DateTime? target, DateTime? value, int slot)
    {
        target = value;
        Ifc2x3Dates?.Remove(slot);
    }

    /// <summary>Task completion ratio ranging from 0.0 (unstarted) to 1.0 (completed).</summary>
    public double? Completion { get; set; }

    /// <summary>True if this task represents a zero-duration project milestone.</summary>
    public bool IsMilestone => ScheduleDuration is { } text ? IfcLagTime.IsValidDuration(text) && IfcLagTime.IsZeroDuration(text)
        : UneditedIfc2x3DurationSeconds is double seconds ? seconds == 0 : Duration == TimeSpan.Zero;

    public IfcTaskTime() { }

    public IfcTaskTime(DateTime? plannedStart, DateTime? plannedFinish, double? completion = null)
    {
        PlannedStartDate = plannedStart;
        PlannedFinishDate = plannedFinish;
        Duration = DurationBetween(plannedStart, plannedFinish);
        Completion = completion;
    }

    internal static TimeSpan? DurationBetween(DateTime? plannedStart, DateTime? plannedFinish)
    {
        if (plannedStart is not { } start || plannedFinish is not { } finish) return null;
        if (start.Kind == DateTimeKind.Local) start = start.ToUniversalTime();
        if (finish.Kind == DateTimeKind.Local) finish = finish.ToUniversalTime();
        return finish >= start ? finish - start : null;
    }
}

/// <summary>Identifies whether a lag is elapsed time, working time or unspecified.</summary>
public enum IfcLagDurationType
{
    NotDefined,
    ElapsedTime,
    WorkTime
}

/// <summary>The duration or predecessor-duration ratio of an IFC4/IFC4X3 sequence lag.</summary>
public sealed class IfcLagTime
{
    // IFC4 uses the XML Schema duration syntax, independently of the TimeSpan range.
    private static readonly Regex DurationPattern = new(
        @"\A-?P(?:[0-9]+Y)?(?:[0-9]+M)?(?:[0-9]+D)?(?:T(?:[0-9]+H)?(?:[0-9]+M)?(?:[0-9]+(?:\.[0-9]+)?S)?)?\z",
        RegexOptions.NonBacktracking);

    /// <summary>Original ISO 8601 duration, including calendar months or years if supplied.</summary>
    public string? Duration { get; }

    /// <summary>Ratio of the predecessor task duration, not a fixed number of seconds.</summary>
    public double? Ratio { get; }

    public IfcLagDurationType DurationType { get; }
    internal double? Ifc2x3Seconds { get; init; }

    /// <summary>Creates a lag from a valid IFC duration string.</summary>
    /// <exception cref="ArgumentException">The duration string does not conform to IfcDuration syntax.</exception>
    public IfcLagTime(string duration, IfcLagDurationType durationType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(duration);
        if (!IsValidDuration(duration))
            throw new ArgumentException("Expected an IFC duration, such as PT2H or P1M.", nameof(duration));
        Duration = duration;
        DurationType = durationType;
    }

    public IfcLagTime(double ratio, IfcLagDurationType durationType)
    {
        if (!double.IsFinite(ratio)) throw new ArgumentOutOfRangeException(nameof(ratio));
        Ratio = ratio;
        DurationType = durationType;
    }

    // At least one component is required, and T must be followed by a time component.
    internal static bool IsValidDuration(string duration) =>
        duration.Length >= 3 && duration[^1] is not ('P' or 'T') && DurationPattern.IsMatch(duration);

    // After validating the syntax, a duration is exactly zero iff every digit is zero, at any precision.
    internal static bool IsZeroDuration(string duration) => !duration.AsSpan().ContainsAnyInRange('1', '9');

    internal TimeSpan? FixedElapsedTime => DurationType == IfcLagDurationType.ElapsedTime && Duration is { } duration
        ? ReadFixedDuration(duration) : null;

    internal static TimeSpan? ReadFixedDuration(string text)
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
}

/// <summary>
/// Dependency sequence connection between two tasks conforming to buildingSMART IFCRELSEQUENCE.
/// </summary>
public sealed class IfcTaskRelationship
{
    public required IfcTask RelatingProcess { get; init; }
    public required IfcTask RelatedProcess { get; init; }
    public IfcSequenceType SequenceType { get; set; } = IfcSequenceType.FinishToStart;
    /// <summary>Full lag definition, including ratios, work time and calendar duration.</summary>
    public IfcLagTime? Lag { get; set; }

    /// <summary>Fixed elapsed delay, when representable without a calendar. Setting this replaces the full lag definition.</summary>
    public TimeSpan? TimeLag
    {
        get => Lag?.FixedElapsedTime;
        set => Lag = value is { } duration ? new IfcLagTime(XmlConvert.ToString(duration), IfcLagDurationType.ElapsedTime) : null;
    }
    public string? Description { get; set; }
}

/// <summary>
/// A scheduled construction or operational task within a work schedule conforming to buildingSMART IFCTASK.
/// </summary>
public sealed class IfcTask
{
    public string GlobalId { get; set; } = Core.IfcGuid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>Work Breakdown Structure (WBS) identification code (e.g. "1.2.3").</summary>
    public string? Identification { get; set; }

    public string? Status { get; set; }
    public int? Priority { get; set; }
    public IfcTaskType TaskType { get; set; } = IfcTaskType.Construction;
    public IfcTaskTime? Time { get; set; }

    // The ObjectType label of a user-defined task read from IFC4, and its milestone flag, written back with it
    internal string? Ifc4ObjectType { get; set; }
    internal bool? ImportedIsMilestone { get; set; }
    internal (IfcTaskType Type, string? Label)? Ifc2x3ObjectType { get; set; }
    internal (IfcTaskTime? Time, DateTime? Start, DateTime? Finish, TimeSpan? Duration, string? ScheduleDuration) Ifc2x3ImportedTiming { get; set; }
    internal (IfcTaskTime? Time, DateTime? Start, DateTime? Finish, TimeSpan? Duration, string? ScheduleDuration) CurrentTiming =>
        (Time, Time?.PlannedStartDate, Time?.PlannedFinishDate, Time?.Duration, Time?.ScheduleDuration);

    /// <summary>Hierarchical subtasks subordinate to this task.</summary>
    public List<IfcTask> SubTasks { get; } = [];

    /// <summary>Building elements assigned to be constructed or demolished by this task.</summary>
    public List<IfcElement> AssignedElements { get; } = [];

    /// <summary>Predecessor sequence dependencies leading into this task.</summary>
    public List<IfcTaskRelationship> Predecessors { get; } = [];

    /// <summary>Successor sequence dependencies leading out of this task.</summary>
    public List<IfcTaskRelationship> Successors { get; } = [];

    public IfcTask() { }

    public IfcTask(string name, string? identification = null, IfcTaskType taskType = IfcTaskType.Construction)
    {
        Name = name;
        Identification = identification;
        TaskType = taskType;
    }

    /// <summary>Adds a nested subtask under this task.</summary>
    public IfcTask AddSubTask(string name, string? identification = null, DateTime? start = null, DateTime? finish = null)
    {
        var subTask = new IfcTask(name, identification, TaskType)
        {
            Time = (start.HasValue || finish.HasValue) ? new IfcTaskTime(start, finish) : null
        };
        SubTasks.Add(subTask);
        return subTask;
    }

    /// <summary>Assigns a physical building element to this task.</summary>
    public void AssignElement(IfcElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!AssignedElements.Contains(element))
        {
            AssignedElements.Add(element);
        }
    }

    /// <summary>Assigns multiple building elements to this task.</summary>
    public void AssignElements(IEnumerable<IfcElement> elements)
    {
        ArgumentNullException.ThrowIfNull(elements);
        foreach (var el in elements)
        {
            AssignElement(el);
        }
    }

    /// <summary>Links a successor task with an optional sequence type and lag.</summary>
    public IfcTaskRelationship AddSuccessor(IfcTask successor, IfcSequenceType sequenceType = IfcSequenceType.FinishToStart, TimeSpan? lag = null)
    {
        ArgumentNullException.ThrowIfNull(successor);
        var rel = new IfcTaskRelationship
        {
            RelatingProcess = this,
            RelatedProcess = successor,
            SequenceType = sequenceType,
            TimeLag = lag
        };
        Successors.Add(rel);
        successor.Predecessors.Add(rel);
        return rel;
    }
}

/// <summary>
/// A collection of scheduled tasks representing a construction or operational schedule.
/// Conforms to buildingSMART standard IFCWORKSCHEDULE.
/// </summary>
public sealed class IfcWorkSchedule
{
    internal string? Ifc2x3Identifier { get; set; }
    internal Dictionary<int, Ifc2x3DateSelect>? Ifc2x3Dates { get; set; }
    internal string? Ifc2x3Purpose { get; set; }
    internal double? Ifc2x3DurationSeconds { get; set; }
    internal string? Ifc2x3ControlType { get; set; }
    internal string? Ifc2x3UserDefinedControlType { get; set; }
    internal string? Ifc4PredefinedType { get; set; }
    internal string? Ifc4ObjectType { get; set; }
    public string GlobalId { get; set; } = Core.IfcGuid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    private DateTime _creationDate = DateTime.UtcNow;
    private DateTime? _startTime, _finishTime;
    public DateTime CreationDate { get => _creationDate; set { _creationDate = value; Ifc2x3Dates?.Remove(6); } }
    public DateTime? StartTime { get => _startTime; set { _startTime = value; Ifc2x3Dates?.Remove(11); } }
    public DateTime? FinishTime { get => _finishTime; set { _finishTime = value; Ifc2x3Dates?.Remove(12); } }
    private TimeSpan? _totalFloat;
    internal double? Ifc2x3TotalFloatSeconds { get; set; }
    public TimeSpan? TotalFloat
    {
        get => _totalFloat;
        set
        {
            _totalFloat = value;
            Ifc2x3TotalFloatSeconds = null;
        }
    }

    /// <summary>Root-level tasks in the schedule Work Breakdown Structure (WBS).</summary>
    public List<IfcTask> RootTasks { get; } = [];

    public IfcWorkSchedule() { }

    public IfcWorkSchedule(string name, string? description = null)
    {
        Name = name;
        Description = description;
    }

    /// <summary>Enumerates all tasks in the schedule across the hierarchical WBS tree.</summary>
    public IEnumerable<IfcTask> AllTasks
    {
        get
        {
            // Pushed last first, so the root tasks come out in their own order, as subtasks do
            var stack = new Stack<IfcTask>(Enumerable.Reverse(RootTasks));
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                yield return current;
                for (int i = current.SubTasks.Count - 1; i >= 0; i--)
                {
                    stack.Push(current.SubTasks[i]);
                }
            }
        }
    }

    /// <summary>Adds a new root task to the schedule.</summary>
    public IfcTask AddTask(string name, string? identification = null, DateTime? start = null, DateTime? finish = null, IfcTaskType taskType = IfcTaskType.Construction)
    {
        var task = new IfcTask(name, identification, taskType)
        {
            Time = (start.HasValue || finish.HasValue) ? new IfcTaskTime(start, finish) : null
        };
        RootTasks.Add(task);
        return task;
    }

    /// <summary>Finds a task by its WBS identification code or task name.</summary>
    public IfcTask? FindTask(string identificationOrName)
    {
        ArgumentNullException.ThrowIfNull(identificationOrName);
        return AllTasks.FirstOrDefault(t =>
            string.Equals(t.Identification, identificationOrName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.Name, identificationOrName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Gets all active tasks at the specified target simulation date.
    /// </summary>
    public IReadOnlyList<IfcTask> GetActiveTasksAt(DateTime date)
    {
        var result = new List<IfcTask>();
        foreach (var task in AllTasks)
        {
            var start = task.Time?.ActualStartDate ?? task.Time?.PlannedStartDate;
            var finish = task.Time?.ActualFinishDate ?? task.Time?.PlannedFinishDate;

            if (start.HasValue && finish.HasValue && date >= start.Value && date <= finish.Value)
            {
                result.Add(task);
            }
        }
        return result;
    }

    /// <summary>
    /// Determines the temporal 4D construction state of an element at the specified date.
    /// </summary>
    public IfcElementSimulationState GetElementStateAt(IfcElement element, DateTime date)
    {
        ArgumentNullException.ThrowIfNull(element);

        // Find all tasks assigned to this element
        var assignedTasks = AllTasks.Where(t => t.AssignedElements.Contains(element)).ToList();
        if (assignedTasks.Count == 0)
        {
            return IfcElementSimulationState.Constructed;
        }

        bool anyActive = false;
        bool allFinished = true;
        bool anyDemolished = false;

        foreach (var task in assignedTasks)
        {
            var start = task.Time?.ActualStartDate ?? task.Time?.PlannedStartDate;
            var finish = task.Time?.ActualFinishDate ?? task.Time?.PlannedFinishDate;

            if (!start.HasValue || !finish.HasValue)
            {
                continue;
            }

            if (date < start.Value)
            {
                allFinished = false;
            }
            else if (date >= start.Value && date <= finish.Value)
            {
                anyActive = true;
                allFinished = false;
                if (task.TaskType == IfcTaskType.Demolition)
                {
                    anyDemolished = true;
                }
            }
            else if (date > finish.Value)
            {
                if (task.TaskType == IfcTaskType.Demolition)
                {
                    anyDemolished = true;
                }
            }
        }

        if (anyDemolished) return IfcElementSimulationState.Demolished;
        if (anyActive) return IfcElementSimulationState.InProgress;
        if (allFinished) return IfcElementSimulationState.Constructed;

        return IfcElementSimulationState.Unstarted;
    }

    /// <summary>
    /// Calculates the overall schedule progress percentage (0.0 to 100.0) at the specified date.
    /// </summary>
    public double GetProgressAt(DateTime date)
    {
        var tasksWithDates = AllTasks.Where(t =>
            (t.Time?.ActualStartDate ?? t.Time?.PlannedStartDate).HasValue &&
            (t.Time?.ActualFinishDate ?? t.Time?.PlannedFinishDate).HasValue).ToList();

        if (tasksWithDates.Count == 0) return 100.0;

        double completedWeight = 0;
        foreach (var task in tasksWithDates)
        {
            var start = (task.Time?.ActualStartDate ?? task.Time?.PlannedStartDate)!.Value;
            var finish = (task.Time?.ActualFinishDate ?? task.Time?.PlannedFinishDate)!.Value;

            if (date >= finish)
            {
                completedWeight += 1.0;
            }
            else if (date > start && finish > start)
            {
                double fraction = (date - start).TotalSeconds / (finish - start).TotalSeconds;
                completedWeight += Math.Clamp(fraction, 0.0, 1.0);
            }
        }

        return Math.Round((completedWeight / tasksWithDates.Count) * 100.0, 2);
    }
}
