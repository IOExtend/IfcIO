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

    private static (PropertyDecimal? ScaleFactor, PropertyDecimal? PropertyFactor, bool IsAbsent) ReadProjectUnitFactors(
        StepFile step, StepEntity? assignment, string unitType, IfcSchema schema)
    {
        // IfcUnitAssignment has one attribute, its Units list
        if (assignment is not { Type: "IFCUNITASSIGNMENT" } || ReadUnitRecord(assignment) is not { Arguments: [var list] })
            return (null, null, false);
        // Every member is read: a broken reference does not establish that a default was absent.
        if (!TryReadUnitReferences(list, out var ids)) return (null, null, false);
        var members = ids.Select(id => step.Find(id)).ToList();
        if (members.Count == 0 || members.Any(member => !IsIfcUnitMember(member, schema))) return (null, null, false);
        // IfcUnitAssignment.WR01: the unordered set cannot declare two defaults of the same type.
        var matches = members.Where(unit => unit!.GetToken(1).Equals(unitType, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        if (matches.Count != 1) return (null, null, matches.Count == 0);
        // Properties retain offset units for affine comparison. Quantities and product attributes can still
        // use a scale when every offset in the chain is zero.
        var propertyFactor = ReadPropertyUnitFactor(step, matches[0], unitType, schema, allowZeroOffset: false);
        return (propertyFactor ?? ReadPropertyUnitFactor(step, matches[0], unitType, schema), propertyFactor, false);
    }

    // The Units list of an IfcUnitAssignment: a parenthesised list of references
    private static bool TryReadUnitReferences(string list, out List<int> ids, bool digitsOnly = false)
    {
        ids = [];
        if (list.Length < 2 || list[0] != '(' || list[^1] != ')' || !TryReadStepMembers(list[1..^1], out var members))
            return false;
        foreach (string member in members)
        {
            if ((digitsOnly ? ParseCopiedUnitRef(member) : StepEntity.ParseRef(member)) is not int id) return false;
            ids.Add(id);
        }
        return true;
    }

    // The members of a record or aggregate without the print control directives around them. False when one is empty,
    // including the one after a trailing comma, which the argument scanner does not report
    private static bool TryReadStepMembers(string text, out List<string> members)
    {
        members = StepEntity.ParseArguments(text);
        for (int i = 0; i < members.Count; i++)
        {
            members[i] = StepWriter.TrimSeparators(members[i]).ToString();
            if (members[i].Length == 0) return false;
        }
        return !StepWriter.TrimSeparators(text).EndsWith(",");
    }

    // A record that a property unit factor is read from, with its arguments as bare tokens; null when one is missing
    private static StepEntity? ReadUnitRecord(StepEntity? entity) =>
        entity is not null && TryReadStepMembers(entity.RawArgs, out var members)
            ? new StepEntity { Id = entity.Id, Type = entity.Type, RawArgs = string.Join(',', members), Revision = entity.Revision }
            : null;

    // IfcUnit SELECT: IfcDerivedUnit, IfcMonetaryUnit or a named unit (IfcSIUnit, IfcConversionBasedUnit, IfcContextDependentUnit)
    private static bool IsIfcUnitMember(StepEntity? unit, IfcSchema schema) => unit?.Type.ToUpperInvariant() switch
    {
        "IFCDERIVEDUNIT" or "IFCMONETARYUNIT" or "IFCSIUNIT" or "IFCCONVERSIONBASEDUNIT" or "IFCCONTEXTDEPENDENTUNIT" => true,
        "IFCCONVERSIONBASEDUNITWITHOFFSET" => schema != IfcSchema.Ifc2x3,
        _ => false,
    };

    private static PropertyDecimal? ReadPropertyUnitFactor(StepFile step, StepEntity? unit, string unitType, IfcSchema schema,
        int depth = 0, bool allowZeroOffset = true)
    {
        unit = ReadUnitRecord(unit);
        if (unit is null || depth > 8 || !string.Equals(unit.GetRaw(1), unitType, StringComparison.OrdinalIgnoreCase)) return null;
        if (unit.Type == "IFCSIUNIT")
        {
            // Dimensions are derived; only the optional Prefix may be omitted with '$'.
            if (unit.Arguments is not ["*", _, var prefixToken, _] ||
                (prefixToken != "$" && (prefixToken.Length < 3 || prefixToken[0] != '.' || prefixToken[^1] != '.' ||
                    prefixToken.AsSpan(1, prefixToken.Length - 2).Contains('.')))) return null;
            if (ReadSiUnitPrefix(unit, unitType) is not { } prefix) return null;
            int power = unitType switch { ".AREAUNIT." => 2, ".VOLUMEUNIT." => 3, _ => 1 };
            return new PropertyDecimal(1, power * prefix.Exponent - (unitType == ".MASSUNIT." ? 3 : 0));
        }

        bool withOffset = unit.Type == "IFCCONVERSIONBASEDUNITWITHOFFSET";
        if (unit.Type != "IFCCONVERSIONBASEDUNIT"
            && !(allowZeroOffset && schema != IfcSchema.Ifc2x3 && withOffset
                && unit.GetRaw(4) is { } offset && IsPropertyReal(offset, out bool zero) && zero)) return null;
        // A conversion unit declares its dimensions, type, required name and factor, and an offset unit its offset too
        if (unit.Arguments.Count != (withOffset ? 5 : 4) || unit.GetRaw(2) is not { } name || !IsPropertyString(name, unit.Revision))
            return null;
        if (!HasPropertyUnitDimensions(ReadUnitRecord(step.Find(unit.GetRef(0))), unitType)) return null;
        var measure = ReadUnitRecord(step.Find(unit.GetRef(3)));
        if (measure is not { Type: "IFCMEASUREWITHUNIT", Arguments.Count: 2 } || measure.GetRaw(0) is not { } raw) return null;
        // The wrapper and its value may carry print control directives around their tokens, as a nominal value may
        int open = raw.IndexOf('(');
        if (open <= 0 || raw[^1] != ')') return null;
        string type = StepWriter.TrimSeparators(raw.AsSpan(0, open)).ToString().ToUpperInvariant();
        var literal = StepWriter.TrimSeparators(raw.AsSpan(open + 1, raw.Length - open - 2));
        bool valid = type switch
        {
            "IFCREAL" or "IFCRATIOMEASURE" => IsPropertyReal(literal, out _),
            "IFCINTEGER" => IsPropertyInteger(literal),
            "IFCPOSITIVEINTEGER" => schema != IfcSchema.Ifc2x3 && IsPropertyInteger(literal),
            "IFCNUMERICMEASURE" or "IFCCOUNTMEASURE" => IsPropertyInteger(literal) || IsPropertyReal(literal, out _),
            "IFCMASSMEASURE" when unitType == ".MASSUNIT." => IsPropertyReal(literal, out _),
            "IFCTIMEMEASURE" when unitType == ".TIMEUNIT." => IsPropertyReal(literal, out _),
            _ => PropertyUnitType(type) == unitType && IsPropertyMeasure(literal, type, schema),
        };
        if (!valid || PropertyDecimal.Parse(literal) is not { } factor || factor.Significand.Sign <= 0) return null;
        return ReadPropertyUnitFactor(step, step.Find(measure.GetRef(1)), unitType, schema, depth + 1, allowZeroOffset) is { } inner
            ? factor.Multiply(inner) : null;
    }

    // IfcNamedUnit.WR1: a unit's dimensions must be those of its type.
    private static bool HasPropertyUnitDimensions(StepEntity? dimensions, string unitType)
    {
        if (dimensions is not { Type: "IFCDIMENSIONALEXPONENTS", Arguments.Count: 7 }) return false;
        int length = unitType switch { ".LENGTHUNIT." => 1, ".AREAUNIT." => 2, ".VOLUMEUNIT." => 3, _ => 0 };
        int mass = unitType == ".MASSUNIT." ? 1 : 0;
        int time = unitType == ".TIMEUNIT." ? 1 : 0;
        for (int i = 0; i < 7; i++)
            if (dimensions.GetInt(i) != (i switch { 0 => length, 1 => mass, 2 => time, _ => 0 })) return false;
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

    // Whether this positive value is the other one rounded to the digits this one states. No more than 15 are compared:
    // the rest is binary64 noise, where IfcIO's degree and π/180 already differ
    internal bool IsRoundingOf(PropertyDecimal other)
    {
        int digits = Math.Min(Significand.ToString(CultureInfo.InvariantCulture).Length, 15);
        return RoundTo(digits) == other.RoundTo(digits);
    }

    private PropertyDecimal RoundTo(int digits)
    {
        int excess = Significand.ToString(CultureInfo.InvariantCulture).Length - digits;
        if (excess <= 0) return this;
        var scale = BigInteger.Pow(10, excess);
        // Multiplying by one drops the trailing zeros, as in every other value of this type
        return new PropertyDecimal((Significand + scale / 2) / scale, Exponent + excess).Multiply(new PropertyDecimal(1, 0));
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

    internal PropertyDecimal? Add(PropertyDecimal other)
    {
        if (Significand.IsZero) return other;
        if (other.Significand.IsZero) return this;
        long shift = Exponent - other.Exponent;
        // Bound the amount of decimal alignment work on input with widely separated exponents.
        if (Math.Abs(shift) > 10 * MaxDigits + 400) return null;
        return shift >= 0
            ? new(Significand * BigInteger.Pow(10, (int)shift) + other.Significand, other.Exponent)
            : new(Significand + other.Significand * BigInteger.Pow(10, (int)-shift), Exponent);
    }
}
