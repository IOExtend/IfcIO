using System.Collections.Frozen;

namespace IfcIO.Schema;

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

    internal static string? PortTypeName(string? value) => Member(value, PortTypes);
    internal static string? SystemTypeName(string? value) => Member(value, SystemTypes);
    internal static string EnumOrUnset(string? name) => name is null ? "$" : "." + name + ".";
    internal static string? EnumName(string? token) =>
        token is { Length: >= 3 } && token[0] == '.' && token[^1] == '.' ? token[1..^1] : null;

    private static string? Member(string? value, FrozenSet<string> members)
    {
        string? name = value?.Trim();
        return name is not null && members.Contains(name) ? name.ToUpperInvariant() : null;
    }
}
