using System.Globalization;
using System.Text;
using IfcIO.Schema;

namespace IfcIO.Model;

/// <summary>
/// A property of a property set or of a complex property. Conforms to buildingSMART IFCPROPERTY: the concrete kinds
/// are <see cref="IfcPropertySingleValue"/>, <see cref="IfcPropertyEnumeratedValue"/>, <see cref="IfcPropertyListValue"/>,
/// <see cref="IfcPropertyBoundedValue"/>, <see cref="IfcPropertyTableValue"/> and <see cref="IfcComplexProperty"/>.
/// </summary>
public abstract class IfcProperty
{
    private protected IfcProperty() { }

    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>The property's value as text.</summary>
    public abstract override string ToString();

    // A copy for another model, without child properties. Values are copied, but their enumeration and imported units
    // are shared, as materials are.
    internal abstract IfcProperty Clone();

    // Values joined as text, for display and comparison
    private protected static string Join(IEnumerable<IfcValue> values) => string.Join("; ", values.Select(v => v.Value));
}

/// <summary>
/// One value of a property: its IFC type, such as IfcLabel, IfcReal or IfcLengthMeasure, and its text.
/// Imported types may use uppercase STEP names. A compatible text-only edit keeps the imported type;
/// explicitly setting <see cref="Type"/> discards the imported representation.
/// </summary>
public sealed class IfcValue
{
    private string _type = "IfcText";

    public IfcValue() { }

    public IfcValue(string type, string value)
    {
        Type = type;
        Value = value;
    }

    public string Value { get; set; } = string.Empty;

    public string Type
    {
        get => _type;
        set
        {
            _type = value;
            ImportedNominalType = null;
            ImportedStepValue = null;
        }
    }

    // The STEP type and supported typed literal, decoded value and schema as read
    internal string? ImportedNominalType { get; set; }
    internal string? ImportedStepValue { get; set; }
    internal string? ImportedValue { get; set; }
    internal IfcSchema ImportedSchema { get; set; }
    // A supported dimensional measure keeps the source unit's factor to SI; a measure of another kind keeps a copy of
    // its unit, written as the Unit of the property or table column that holds it
    internal PropertyDecimal? ImportedUnitFactor { get; set; }
    internal ImportedPropertyUnit? ImportedUnit { get; set; }
    // Distinguishes a missing or invalid unit reference/assignment from a measure with no declared unit.
    internal bool ImportedUnitUnresolved { get; set; }

    public static IfcValue FromText(string value) => new("IfcText", value);
    public static IfcValue FromInt(int value) => new("IfcInteger", value.ToString(CultureInfo.InvariantCulture));
    public static IfcValue FromReal(double value) => new("IfcReal", IfcPropertySingleValue.RealText(value));
    public static IfcValue FromBool(bool value) => new("IfcBoolean", value ? ".T." : ".F.");

    public override string ToString() => Value;

    internal IfcValue Clone() => new()
    {
        Value = Value,
        Type = Type,
        ImportedNominalType = ImportedNominalType,
        ImportedStepValue = ImportedStepValue,
        ImportedValue = ImportedValue,
        ImportedSchema = ImportedSchema,
        ImportedUnitFactor = ImportedUnitFactor,
        ImportedUnit = ImportedUnit,
        ImportedUnitUnresolved = ImportedUnitUnresolved,
    };
}


/// <summary>
/// A list of named values of which a property takes one or more, such as the finishes a door can have.
/// Conforms to buildingSMART IFCPROPERTYENUMERATION. Its name is unique within a file.
/// </summary>
public sealed class IfcPropertyEnumeration
{
    public required string Name { get; set; }
    public List<IfcValue> Values { get; } = [];
}

/// <summary>
/// A property that takes one or more values of an enumeration. Conforms to buildingSMART IFCPROPERTYENUMERATEDVALUE.
/// </summary>
public sealed class IfcPropertyEnumeratedValue : IfcProperty
{
    /// <summary>The values chosen. They are written in order; when <see cref="Enumeration"/> is set, each must be one of its values.</summary>
    public List<IfcValue> Values { get; } = [];

    /// <summary>The enumeration the values come from, or null.</summary>
    public IfcPropertyEnumeration? Enumeration { get; set; }


    /// <summary>The values as text, separated by "; ".</summary>
    public override string ToString() => Join(Values);

    internal override IfcProperty Clone()
    {
        var copy = new IfcPropertyEnumeratedValue { Name = Name, Description = Description, Enumeration = Enumeration };
        copy.Values.AddRange(Values.Select(v => v.Clone()));
        return copy;
    }
}

/// <summary>
/// A property with an ordered list of values of one type, such as layer thicknesses. Conforms to buildingSMART
/// IFCPROPERTYLISTVALUE.
/// </summary>
public sealed class IfcPropertyListValue : IfcProperty
{
    public List<IfcValue> Values { get; } = [];
    internal ImportedPropertyUnit? DeclaredUnit { get; set; }

    /// <summary>The values as text, separated by "; ".</summary>
    public override string ToString() => Join(Values);

    internal override IfcProperty Clone()
    {
        var copy = new IfcPropertyListValue { Name = Name, Description = Description, DeclaredUnit = DeclaredUnit };
        copy.Values.AddRange(Values.Select(v => v.Clone()));
        return copy;
    }
}

/// <summary>
/// A property with a range: an upper bound, a lower bound and a set point, each optional and all of one type.
/// Conforms to buildingSMART IFCPROPERTYBOUNDEDVALUE. IFC2X3 has no set point, so it is not written there.
/// </summary>
public sealed class IfcPropertyBoundedValue : IfcProperty
{
    public IfcValue? UpperBound { get; set; }
    public IfcValue? LowerBound { get; set; }
    public IfcValue? SetPoint { get; set; }

    // The declared IFC4 unit can exist independently of the bounds and set point.
    internal ImportedPropertyUnit? DeclaredUnit { get; set; }

    /// <summary>The range as text: "lower..upper", with "; set point" after it when there is one.</summary>
    public override string ToString()
    {
        string range = $"{LowerBound?.Value}..{UpperBound?.Value}";
        return SetPoint is null ? range : $"{range}; {SetPoint.Value}";
    }

    internal override IfcProperty Clone() => new IfcPropertyBoundedValue
    {
        Name = Name,
        Description = Description,
        UpperBound = UpperBound?.Clone(),
        LowerBound = LowerBound?.Clone(),
        SetPoint = SetPoint?.Clone(),
        DeclaredUnit = DeclaredUnit,
    };
}

/// <summary>
/// A property that is a table of pairs: each defining value gives the defined value at the same position.
/// Conforms to buildingSMART IFCPROPERTYTABLEVALUE. IFC2X3 has no curve interpolation, so it is not written there.
/// </summary>
public sealed class IfcPropertyTableValue : IfcProperty
{
    public List<IfcValue> DefiningValues { get; } = [];
    public List<IfcValue> DefinedValues { get; } = [];

    internal ImportedPropertyUnit? DeclaredDefiningUnit { get; set; }
    internal ImportedPropertyUnit? DeclaredDefinedUnit { get; set; }

    /// <summary>The expression that the table follows, as text.</summary>
    public string? Expression { get; set; }

    /// <summary>IFC4 IfcCurveInterpolationEnum name: LINEAR, LOG_LINEAR, LOG_LOG or NOTDEFINED.</summary>
    public string? CurveInterpolation { get; set; }


    /// <summary>The pairs as text: "defining: defined", separated by "; ".</summary>
    public override string ToString() =>
        string.Join("; ", DefiningValues.Zip(DefinedValues, (a, b) => $"{a.Value}: {b.Value}"));

    internal override IfcProperty Clone()
    {
        var copy = new IfcPropertyTableValue
        {
            Name = Name,
            Description = Description,
            Expression = Expression,
            CurveInterpolation = CurveInterpolation,
            DeclaredDefiningUnit = DeclaredDefiningUnit,
            DeclaredDefinedUnit = DeclaredDefinedUnit,
        };
        copy.DefiningValues.AddRange(DefiningValues.Select(v => v.Clone()));
        copy.DefinedValues.AddRange(DefinedValues.Select(v => v.Clone()));
        return copy;
    }
}

/// <summary>
/// Limits for property graphs displayed as text or projected into a scene. A shared property graph is expanded
/// within the same budget everywhere so that repeated references cannot grow the display without bound.
/// </summary>
public static class IfcPropertyDisplayLimits
{
    /// <summary>
    /// The most property entries visited when formatting a complex property's contents or projecting a property
    /// set that contains complex properties. A shared child counts each time a path reaches it.
    /// </summary>
    public const int MaxEntries = 10_000;

    /// <summary>The most complex property levels followed on one path; the root complex property is level 1.</summary>
    public const int MaxDepth = 32;

    /// <summary>The text appended when <see cref="IfcComplexProperty.ToString"/> stops at a display limit.</summary>
    internal const string OmittedText = "... (display limit reached)";
}

/// <summary>
/// A property made of other properties, such as the panes of a glazing unit. Conforms to buildingSMART
/// IFCCOMPLEXPROPERTY. Traversals skip members that refer to a complex property already on the current path.
/// </summary>
public sealed class IfcComplexProperty : IfcProperty
{
    /// <summary>What the complex property is used for; it identifies its kind.</summary>
    public string UsageName { get; set; } = string.Empty;

    public List<IfcProperty> Properties { get; } = [];
    internal List<string>? OmittedChildren { get; set; }

    /// <summary>
    /// The nested properties as text: "name: text", separated by "; ". Shared children are expanded once for
    /// each path that reaches them, skipping edges back to an ancestor. At most
    /// <see cref="IfcPropertyDisplayLimits.MaxEntries"/> entries and
    /// <see cref="IfcPropertyDisplayLimits.MaxDepth"/> complex property levels are rendered; when a limit is
    /// reached, the text ends with <see cref="IfcPropertyDisplayLimits.OmittedText"/>.
    /// </summary>
    public override string ToString()
    {
        int remaining = IfcPropertyDisplayLimits.MaxEntries;
        var text = new StringBuilder();
        var active = new HashSet<IfcComplexProperty> { this };
        if (!AppendChildren(this, 1))
        {
            if (text.Length != 0) text.Append("; ");
            text.Append(IfcPropertyDisplayLimits.OmittedText);
        }
        return text.ToString();

        bool AppendChildren(IfcComplexProperty parent, int depth)
        {
            bool first = true;
            foreach (var property in parent.Properties)
            {
                if (remaining-- == 0) return false;
                var complex = property as IfcComplexProperty;
                if (complex is not null)
                {
                    if (!active.Add(complex)) continue;
                    if (depth == IfcPropertyDisplayLimits.MaxDepth) return false;
                }
                if (!first) text.Append("; ");
                first = false;
                text.Append(property.Name).Append(": ");
                if (complex is null) text.Append(property.ToString());
                else
                {
                    if (!AppendChildren(complex, depth + 1)) return false;
                    active.Remove(complex);
                }
            }
            return true;
        }
    }

    internal override IfcProperty Clone() => new IfcComplexProperty
    {
        Name = Name,
        Description = Description,
        UsageName = UsageName,
        OmittedChildren = OmittedChildren is null ? null : [.. OmittedChildren],
    };
}
