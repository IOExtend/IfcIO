using System.Collections.Frozen;

namespace IfcIO.Schema;

/// <summary>
/// IFC4 distribution vocabulary used when writing and reading IFCDISTRIBUTIONPORT and dynamic port attachments.
/// </summary>
internal static class IfcDistributionSchema
{
    // IfcDistributionPortTypeEnum (IFC4)
    private static readonly FrozenSet<string> PortTypes = new[]
    {
        "CABLE", "CABLECARRIER", "DUCT", "PIPE", "USERDEFINED", "NOTDEFINED",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    // IfcDistributionSystemEnum (IFC4)
    private static readonly FrozenSet<string> SystemTypes = new[]
    {
        "AIRCONDITIONING", "AUDIOVISUAL", "CHEMICAL", "CHILLEDWATER", "COMMUNICATION", "COMPRESSEDAIR",
        "CONDENSERWATER", "CONTROL", "CONVEYING", "DATA", "DISPOSAL", "DOMESTICCOLDWATER", "DOMESTICHOTWATER",
        "DRAINAGE", "EARTHING", "ELECTRICAL", "ELECTROACOUSTIC", "EXHAUST", "FIREPROTECTION", "FUEL", "GAS",
        "HAZARDOUS", "HEATING", "LIGHTING", "LIGHTNINGPROTECTION", "MUNICIPALSOLIDWASTE", "OIL", "OPERATIONAL",
        "POWERGENERATION", "RAINWATER", "REFRIGERATION", "SECURITY", "SEWAGE", "SIGNAL", "STORMWATER",
        "TELEPHONE", "TV", "VACUUM", "VENT", "VENTILATION", "WASTEWATER", "WATERSUPPLY", "USERDEFINED",
        "NOTDEFINED",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns true for the IFC type names that the writer emits as an IFC4 distribution element, the only hosts of
    /// IFCRELCONNECTSPORTTOELEMENT. Keep in step with the distribution cases of the writer's element type switch: any
    /// other element is written as a non-distribution type, and its ports are nested instead.
    /// </summary>
    public static bool IsWrittenDistributionElement(string ifcType) =>
        ifcType is "IFCDUCTSEGMENT" or "IFCPIPESEGMENT";

    /// <summary>Returns the enumeration name when it is a member of the IFC4 IfcDistributionPortTypeEnum.</summary>
    public static string? PortTypeName(string? value) => Member(value, PortTypes);

    /// <summary>Returns the enumeration name when it is a member of the IFC4 IfcDistributionSystemEnum.</summary>
    public static string? SystemTypeName(string? value) => Member(value, SystemTypes);

    /// <summary>Formats an enumeration name as a STEP enumeration literal, or $ when the value is unset or not a member.</summary>
    public static string EnumOrUnset(string? name) => name is null ? "$" : "." + name + ".";

    /// <summary>Returns the name inside a STEP enumeration literal such as .DUCT., or null when the argument is not one.</summary>
    public static string? EnumName(string? raw)
    {
        string? text = raw?.Trim();
        return text is { Length: >= 3 } && text[0] == '.' && text[^1] == '.' ? text[1..^1] : null;
    }

    private static string? Member(string? value, FrozenSet<string> members)
    {
        string? name = value?.Trim();
        return !string.IsNullOrEmpty(name) && members.Contains(name) ? name.ToUpperInvariant() : null;
    }
}
