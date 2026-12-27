using System.Globalization;
using System.Numerics;
using IfcIO.Core;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static readonly string[] PropertyUnitTypes = [".LENGTHUNIT.", ".AREAUNIT.", ".VOLUMEUNIT.", ".PLANEANGLEUNIT."];

    // Use the factors written to STEP, not their binary approximations.
    private PropertyDecimal? WrittenPropertyUnitFactor(string? unitType) => unitType switch
    {
        ".LENGTHUNIT." when LengthUnit is IfcLengthUnit.Foot or IfcLengthUnit.Inch =>
            PropertyDecimal.Parse(StepWriter.Real(LengthUnit.MetresPerUnit())),
        ".LENGTHUNIT." => new PropertyDecimal(1, LengthUnit == IfcLengthUnit.Millimetre ? -3 : 0),
        ".AREAUNIT." or ".VOLUMEUNIT." => new PropertyDecimal(1, 0),
        ".PLANEANGLEUNIT." when AngleUnit == IfcPlaneAngleUnit.Degree =>
            PropertyDecimal.Parse(StepWriter.RealRoundTrip(DegreeInRadians)),
        ".PLANEANGLEUNIT." => new PropertyDecimal(1, 0),
        _ => null,
    };

    private static bool IsPropertyMeasure(ReadOnlySpan<char> literal, string type, IfcSchema schema)
    {
        if (!IsPropertyReal(literal, out bool zero)) return false;
        return type switch
        {
            "IFCPOSITIVELENGTHMEASURE" or "IFCPOSITIVEPLANEANGLEMEASURE" => !zero && literal[0] != '-',
            "IFCNONNEGATIVELENGTHMEASURE" => schema != IfcSchema.Ifc2x3 && (zero || literal[0] != '-'),
            _ => true,
        };
    }

    private static PropertyDecimal? ReadProjectPropertyUnitFactor(StepFile step, StepEntity? assignment, string unitType, IfcSchema schema)
    {
        if (assignment is not { Type: "IFCUNITASSIGNMENT" }) return null;
        // Every member is read: an omitted member or one that is not a reference to an IfcUnit leaves no default
        if (!TryReadUnitReferences(assignment.GetRaw(0), out var ids)) return null;
        var members = ids.Select(id => step.Find(id)).ToList();
        if (members.Count == 0 || members.Any(member => !IsIfcUnitMember(member, schema))) return null;
        // IfcUnitAssignment.WR01: the unordered set cannot declare two defaults of the same type.
        var matches = members.Where(unit => string.Equals(unit!.GetRaw(1), unitType, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return matches.Count == 1 ? ReadPropertyUnitFactor(step, matches[0], unitType, schema) : null;
    }

    // The Units list of an IfcUnitAssignment: a parenthesised list of references, each optionally surrounded by print controls
    private static bool TryReadUnitReferences(string? list, out List<int> ids)
    {
        ids = [];
        if (list is null) return false;
        var trimmed = StepWriter.TrimSeparators(list);
        if (trimmed.Length < 2 || trimmed[0] != '(' || trimmed[^1] != ')') return false;
        foreach (var item in StepEntity.ParseArguments(trimmed[1..^1].ToString()))
        {
            var reference = StepWriter.TrimSeparators(item);
            if (reference.Length < 2 || reference[0] != '#'
                || !int.TryParse(reference[1..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) return false;
            ids.Add(id);
        }
        return true;
    }

    // IfcUnit SELECT: IfcDerivedUnit, IfcMonetaryUnit or a named unit (IfcSIUnit, IfcConversionBasedUnit, IfcContextDependentUnit)
    private static bool IsIfcUnitMember(StepEntity? unit, IfcSchema schema) => unit?.Type.ToUpperInvariant() switch
    {
        "IFCDERIVEDUNIT" or "IFCMONETARYUNIT" or "IFCSIUNIT" or "IFCCONVERSIONBASEDUNIT" or "IFCCONTEXTDEPENDENTUNIT" => true,
        "IFCCONVERSIONBASEDUNITWITHOFFSET" => schema != IfcSchema.Ifc2x3,
        _ => false,
    };

    // IfcConversionBasedUnit.Name is a required IfcLabel: a single quoted STEP string
    private static bool IsRequiredPropertyLabel(string? raw) => raw is not null && IsPropertyString(StepWriter.TrimSeparators(raw));

    private static PropertyDecimal? ReadPropertyUnitFactor(StepFile step, StepEntity? unit, string unitType, IfcSchema schema, int depth = 0)
    {
        if (unit is null || depth > 8 || !string.Equals(unit.GetRaw(1), unitType, StringComparison.OrdinalIgnoreCase)) return null;
        if (unit.Type == "IFCSIUNIT")
        {
            // Dimensions are derived; only the optional Prefix may be omitted with '$'.
            if (unit.Arguments is not ["*", _, var prefixToken, _] ||
                (prefixToken != "$" && (prefixToken.Length < 3 || prefixToken[0] != '.' || prefixToken[^1] != '.' ||
                    prefixToken.AsSpan(1, prefixToken.Length - 2).Contains('.')))) return null;
            if (ReadSiUnitPrefix(unit, unitType) is not { } prefix) return null;
            int power = unitType switch { ".AREAUNIT." => 2, ".VOLUMEUNIT." => 3, _ => 1 };
            return new PropertyDecimal(1, power * prefix.Exponent);
        }

        bool withOffset = unit.Type == "IFCCONVERSIONBASEDUNITWITHOFFSET";
        if (unit.Type != "IFCCONVERSIONBASEDUNIT"
            && !(schema != IfcSchema.Ifc2x3 && withOffset
                && unit.GetRaw(4) is { } offset && IsPropertyReal(offset, out bool zero) && zero)) return null;
        // A conversion unit declares its dimensions, type, required name and factor, and an offset unit its offset too
        if (unit.Arguments.Count != (withOffset ? 5 : 4) || !IsRequiredPropertyLabel(unit.GetRaw(2))) return null;
        if (!HasPropertyUnitDimensions(step.Find(unit.GetRef(0)), unitType)) return null;
        var measure = step.Find(unit.GetRef(3));
        if (measure is not { Type: "IFCMEASUREWITHUNIT", Arguments.Count: 2 } || measure.GetRaw(0) is not { } rawMeasure) return null;
        // The wrapper and its value may carry print control directives around their tokens, as a nominal value may
        var raw = StepWriter.TrimSeparators(rawMeasure);
        int open = raw.IndexOf('(');
        if (open <= 0 || raw[^1] != ')') return null;
        string type = StepWriter.TrimSeparators(raw[..open]).ToString().ToUpperInvariant();
        var literal = StepWriter.TrimSeparators(raw[(open + 1)..^1]);
        bool valid = type switch
        {
            "IFCREAL" or "IFCRATIOMEASURE" => IsPropertyReal(literal, out _),
            "IFCINTEGER" => IsPropertyInteger(literal),
            "IFCPOSITIVEINTEGER" => schema != IfcSchema.Ifc2x3 && IsPropertyInteger(literal),
            "IFCNUMERICMEASURE" or "IFCCOUNTMEASURE" => IsPropertyInteger(literal) || IsPropertyReal(literal, out _),
            _ => PropertyUnitType(type) == unitType && IsPropertyMeasure(literal, type, schema),
        };
        if (!valid || PropertyDecimal.Parse(literal) is not { } factor || factor.Significand.Sign <= 0) return null;
        return ReadPropertyUnitFactor(step, step.Find(measure.GetRef(1)), unitType, schema, depth + 1) is { } inner
            ? factor.Multiply(inner) : null;
    }

    // IfcNamedUnit.WR1: a unit's dimensions must be those of its type. Only the length exponent is ever nonzero here.
    private static bool HasPropertyUnitDimensions(StepEntity? dimensions, string unitType)
    {
        if (dimensions is not { Type: "IFCDIMENSIONALEXPONENTS", Arguments.Count: 7 }) return false;
        int length = unitType switch { ".LENGTHUNIT." => 1, ".AREAUNIT." => 2, ".VOLUMEUNIT." => 3, _ => 0 };
        for (int i = 0; i < 7; i++)
            if (dimensions.GetInt(i) != (i == 0 ? length : 0)) return false;
        return true;
    }
}

// A validated STEP number or a product of unit factors: significand × 10^exponent.
// The stored factors can be reused on every save, including after copying to a project with other units.
internal readonly record struct PropertyDecimal(BigInteger Significand, long Exponent)
{
    private const int MaxDigits = 256;

    internal static PropertyDecimal? Parse(ReadOnlySpan<char> token)
    {
        bool negative = token[0] == '-';
        if (token[0] is '+' or '-') token = token[1..];
        int marker = token.IndexOf('E');
        var mantissa = marker < 0 ? token : token[..marker];
        int first = mantissa.IndexOfAnyExcept('0', '.');
        if (first < 0) return default(PropertyDecimal);
        int last = mantissa.LastIndexOfAnyExcept('0', '.');
        int dot = mantissa.IndexOf('.');
        int exponent = 0;
        if (marker >= 0 && !int.TryParse(token[(marker + 1)..], NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out exponent)) return null;
        if (last - first > MaxDigits) return null;

        Span<char> digits = stackalloc char[last - first + 1];
        int length = 0;
        for (int i = first; i <= last; i++)
            if (mantissa[i] != '.') digits[length++] = mantissa[i];
        if (length > MaxDigits) return null;
        var significand = BigInteger.Parse(digits[..length], NumberStyles.None, CultureInfo.InvariantCulture);
        long places = (dot < 0 ? mantissa.Length : dot) - last - (dot < 0 || last < dot ? 1 : 0);
        return new PropertyDecimal(negative ? -significand : significand, exponent + places);
    }

    internal PropertyDecimal Multiply(PropertyDecimal other)
    {
        var significand = Significand * other.Significand;
        if (significand.IsZero) return default;
        long exponent = Exponent + other.Exponent;
        while (significand % 10 == 0)
        {
            significand /= 10;
            exponent++;
        }
        return new PropertyDecimal(significand, exponent);
    }

    internal double? DivideAndRound(PropertyDecimal divisor)
    {
        if (Significand.IsZero) return 0;
        var numerator = BigInteger.Abs(Significand);
        var denominator = divisor.Significand;
        long exponent = Exponent - divisor.Exponent;
        // Bound the powers of ten using the maximum chain depth and parsed significand length.
        // Outside this bound neither significand can bring the ratio back into binary64 range.
        if (Math.Abs(exponent) > 10 * MaxDigits + 400) return null;
        if (exponent >= 0) numerator *= BigInteger.Pow(10, (int)exponent);
        else denominator *= BigInteger.Pow(10, (int)-exponent);

        // Find the binary exponent and express the ratio in units of its last representable bit.
        int topBit = (int)(numerator.GetBitLength() - denominator.GetBitLength());
        if (topBit >= 0 ? numerator < (denominator << topBit) : (numerator << -topBit) < denominator) topBit--;
        if (topBit > 1023 || topBit < -1075) return null;
        int lowBit = Math.Max(-1074, topBit - 52);
        if (lowBit < 0) numerator <<= -lowBit;
        else denominator <<= lowBit;
        var mantissa = BigInteger.DivRem(numerator, denominator, out var remainder);
        if (2 * remainder > denominator || (2 * remainder == denominator && !mantissa.IsEven))
        {
            mantissa++;
            remainder = denominator - remainder;
        }
        // Do not turn a severely rounded (or vanished) subnormal into an asserted physical value.
        if (remainder * 1_000_000_000_000_000L > numerator) return null;
        double result = Math.ScaleB((double)mantissa, lowBit);
        return double.IsFinite(result) ? Math.CopySign(result, Significand.Sign) : null;
    }
}
