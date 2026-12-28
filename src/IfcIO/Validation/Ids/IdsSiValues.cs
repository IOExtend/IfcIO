using System.Globalization;
using IfcIO.Model;

namespace IfcIO.Validation.Ids;

// IDS 1.0 states numerical measure values in SI units: a length in metres, a mass in kilograms, a temperature in
// kelvin, a power in watts. A value read from a file is converted with the unit it was read with before comparison
internal static class IdsSiValues
{
    private static readonly PropertyDecimal One = new(1, 0);

    // Null means there was a unit, but its SI value could not be determined. Preserve the original spelling for an
    // identity conversion so that an INTEGER never passes through binary64 just to compare it with another INTEGER.
    internal static string? Text(IfcValue value, string? literal, out bool converted)
    {
        converted = false;
        if (value.ImportedNominalType is null || (literal is null && value.Value != value.ImportedValue)) return value.Value;
        if (value.ImportedUnitUnresolved) return null;
        if (value.ImportedUnitFactor is { } factor)
        {
            if (literal is null || PropertyDecimal.Parse(Inner(literal)) is not { } length) return null;
            return length.Multiply(factor).DivideAndRound(One)?.ToString("R", CultureInfo.InvariantCulture);
        }

        if (value.ImportedUnit is not { } unit) return value.Value;
        if (Conversion(unit.Records, unit.Records.Count - 1, 0) is not var (scale, offset)
            || !double.IsFinite(scale) || scale <= 0 || !double.IsFinite(offset) || literal is null) return null;
        if (scale == 1 && offset == 0) return value.Value;
        if (!double.TryParse(Inner(literal), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)) return null;
        double si = Math.FusedMultiplyAdd(number, scale, offset);
        if (!double.IsFinite(si) || (si == 0 && offset == 0 && number != 0)) return null;
        converted = true;
        return si.ToString("R", CultureInfo.InvariantCulture);
    }

    // The scale and offset from the unit to SI. A monetary or context dependent unit has no conversion to SI.
    private static (double Scale, double Offset)? Conversion(IReadOnlyList<ImportedUnitRecord> records, int index, int depth)
    {
        if (depth > 8 || index < 0 || index >= records.Count) return null;
        var record = records[index];
        var arguments = record.Arguments;
        switch (record.Type)
        {
            case "IFCSIUNIT" when arguments.Count == 4 && Token(arguments[2]) is var prefix && Token(arguments[3]) is { } name:
            {
                if (Prefix(prefix) is not double multiplier) return null;
                return name.Trim('.').ToUpperInvariant() switch
                {
                    "DEGREE_CELSIUS" => (multiplier, 273.15),
                    "GRAM" => (multiplier * 1e-3, 0),
                    "SQUARE_METRE" => (multiplier * multiplier, 0),
                    "CUBIC_METRE" => (multiplier * multiplier * multiplier, 0),
                    _ => (multiplier, 0),
                };
            }
            case "IFCCONVERSIONBASEDUNIT":
            case "IFCCONVERSIONBASEDUNITWITHOFFSET":
            {
                bool withOffset = record.Type == "IFCCONVERSIONBASEDUNITWITHOFFSET";
                if (arguments.Count != (withOffset ? 5 : 4) || arguments[3] is not ImportedUnitReference measure) return null;
                var measureRecord = records[measure.Index];
                if (measureRecord.Type != "IFCMEASUREWITHUNIT" || measureRecord.Arguments.Count != 2
                    || Token(measureRecord.Arguments[0]) is not { } valueToken || measureRecord.Arguments[1] is not ImportedUnitReference inner
                    || !double.TryParse(Inner(valueToken), NumberStyles.Float, CultureInfo.InvariantCulture, out double factor)
                    || !double.IsFinite(factor) || factor <= 0
                    || Conversion(records, inner.Index, depth + 1) is not var (innerScale, innerOffset)) return null;
                if (!withOffset) return (factor * innerScale, innerOffset);
                if (!double.TryParse(Token(arguments[4]), NumberStyles.Float, CultureInfo.InvariantCulture, out double offset)) return null;

                // IFC4 defines the offset subtype in the other direction: stored = base * factor + offset.
                double scale = innerScale / factor;
                return (scale, Math.FusedMultiplyAdd(-offset, scale, innerOffset));
            }
            case "IFCDERIVEDUNIT" when arguments.Count >= 1 && arguments[0] is ImportedUnitReferences elements:
            {
                // A derived unit scales by its elements' scales; a temperature in it is a difference, so offsets drop out
                double scale = 1;
                foreach (int elementIndex in elements.Indices)
                {
                    var element = records[elementIndex];
                    if (element.Type != "IFCDERIVEDUNITELEMENT" || element.Arguments.Count != 2
                        || element.Arguments[0] is not ImportedUnitReference unit || Token(element.Arguments[1]) is not { } exponentToken
                        || !int.TryParse(exponentToken, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int exponent)
                        || Conversion(records, unit.Index, depth + 1) is not var (unitScale, _)
                        || !double.IsFinite(unitScale) || unitScale <= 0) return null;
                    scale *= Math.Pow(unitScale, exponent);
                }
                return (scale, 0);
            }
            default:
                return null;
        }
    }

    private static string? Token(ImportedUnitArgument argument) => argument is ImportedUnitToken token ? token.Token : null;

    private static string Inner(string typed) =>
        typed.IndexOf('(') is int open and >= 0 && typed.EndsWith(')') ? typed[(open + 1)..^1] : typed;

    private static double? Prefix(string? token) => token?.Trim('.').ToUpperInvariant() switch
    {
        null or "$" or "" => 1.0,
        "EXA" => 1e18,
        "PETA" => 1e15,
        "TERA" => 1e12,
        "GIGA" => 1e9,
        "MEGA" => 1e6,
        "KILO" => 1e3,
        "HECTO" => 1e2,
        "DECA" => 1e1,
        "DECI" => 1e-1,
        "CENTI" => 1e-2,
        "MILLI" => 1e-3,
        "MICRO" => 1e-6,
        "NANO" => 1e-9,
        "PICO" => 1e-12,
        "FEMTO" => 1e-15,
        "ATTO" => 1e-18,
        _ => null,
    };
}
