using System.Buffers;
using System.Globalization;
using System.Text;
using IfcIO.Core;
using IfcIO.Schema;

namespace IfcIO;

public sealed partial class IfcModel
{
    private static readonly SearchValues<char> PropertyHexDigits = SearchValues.Create("0123456789ABCDEF");

    // Only keep supported members of IfcValue. Each parser consumes its entire literal, so neither extra
    // wrapper arguments nor nested references can be written back by this path.
    private static string? ReadImportedPropertyLiteral(ReadOnlySpan<char> tail, string type, string value, IfcSchema schema, Iso8859Revision revision)
    {
        if (tail.IsEmpty || tail[^1] != ')') return null;
        var literal = StepWriter.TrimSeparators(tail[..^1]);
        // The written form of the literal; a complex number or binary drops the print controls between its tokens
        string canonical = literal.ToString();
        bool ifc4 = schema != IfcSchema.Ifc2x3;
        bool valid = type switch
        {
            "IFCLABEL" or "IFCIDENTIFIER" => IsPropertyString(literal, revision)
                && (!ifc4 || value.Length <= 255 || value.EnumerateRunes().Count() <= 255),
            "IFCTEXT" or "IFCDESCRIPTIVEMEASURE" => IsPropertyString(literal, revision),
            "IFCDATE" or "IFCDATETIME" or "IFCDURATION" or "IFCTIME" => ifc4 && IsPropertyString(literal, revision) && IsIfc4Temporal(type, value),
            "IFCBINARY" => ifc4 && TryReadPropertyBinary(literal, out canonical),
            "IFCBOOLEAN" => literal is ".T." or ".F.",
            "IFCLOGICAL" => literal is ".T." or ".F." or ".U.",
            "IFCINTEGER" or "IFCTIMESTAMP" => IsPropertyInteger(literal),
            "IFCPOSITIVEINTEGER" => ifc4 && IsPositivePropertyInteger(literal),
            "IFCCOUNTMEASURE" or "IFCNUMERICMEASURE" => IsPropertyInteger(literal) || TryReadPropertyReal(literal, out _),
            "IFCCOMPLEXNUMBER" => TryReadPropertyComplexNumber(literal, out canonical),
            "IFCREAL" or "IFCCONTEXTDEPENDENTMEASURE" or "IFCPARAMETERVALUE" or "IFCRATIOMEASURE" => TryReadPropertyReal(literal, out _),
            "IFCPOSITIVERATIOMEASURE" => IsPositivePropertyRatio(literal),
            "IFCNORMALISEDRATIOMEASURE" => IsNormalisedPropertyRatio(literal),
            _ => PropertyUnitType(type) is not null ? IsPropertyMeasure(literal, type, schema)
                : OtherMeasureUnitType(type, schema) is not null && IsOtherMeasure(literal, type),
        };
        if (!valid) return null;
        // A string is written again from its decoded value, so that the file holds only the escapes the writer uses: a
        // raw non-ASCII character or a legacy surrogate pair in \X2\ is not kept as it was read
        return IsPropertyStringType(type) ? $"{type}({StepWriter.Str(value)})" : $"{type}({canonical})";
    }

    private static bool IsPropertyStringType(string type) => type is "IFCLABEL" or "IFCIDENTIFIER" or "IFCTEXT" or "IFCDESCRIPTIVEMEASURE"
        or "IFCDATE" or "IFCDATETIME" or "IFCDURATION" or "IFCTIME";

    private static bool IsPositivePropertyInteger(ReadOnlySpan<char> literal) => IsPropertyInteger(literal)
        && literal[0] != '-' && UnsignedPropertyNumber(literal).IndexOfAnyExcept('0') >= 0;

    private static bool IsPositivePropertyRatio(ReadOnlySpan<char> literal) =>
        TryReadPropertyReal(literal, out double positive) && positive > 0;

    private static bool IsNormalisedPropertyRatio(ReadOnlySpan<char> literal) =>
        TryReadPropertyReal(literal, out double ratio) && ratio is >= 0 and <= 1
            && (ratio < 1 || IsPropertyRealAtMostOne(literal));

    // The caller has already checked the syntax. Locate the first nonzero digit relative to the
    // shifted decimal point, and check the remaining digits only if that digit is in the ones place.
    private static bool IsPropertyRealAtMostOne(ReadOnlySpan<char> token)
    {
        var unsigned = UnsignedPropertyNumber(token);
        int marker = unsigned.IndexOf('E');
        int exponent = 0;
        if (marker >= 0 && !int.TryParse(unsigned[(marker + 1)..], NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out exponent)) return false;
        var digits = marker < 0 ? unsigned : unsigned[..marker];
        int point = digits.IndexOf('.');
        int first = digits.IndexOfAnyExcept('0', '.');
        long places = (long)point + exponent - first - (first < point ? 1 : 0);
        return first < 0 || places < 0 || places == 0 && digits[first] == '1'
            && digits[(first + 1)..].IndexOfAnyExcept('0', '.') < 0;
    }

    // IFC4 temporal values in their lexical forms. In IfcDateTime the zone belongs after the time only.
    private const string Ifc4ZonePattern = @"(?<zone>Z|[+-](?<zh>[0-9]{2}):(?<zm>[0-9]{2}))?";

    private static readonly System.Text.RegularExpressions.Regex Ifc4DatePattern = new(
        @"\A-?(?<y>[0-9]{4}|[1-9][0-9]{4,})-(?<m>[0-9]{2})-(?<d>[0-9]{2})" + Ifc4ZonePattern + @"\z",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex Ifc4TimePattern = new(
        @"\A(?<h>[0-9]{2}):(?<min>[0-9]{2}):(?<s>[0-9]{2})(?:\.(?<f>[0-9]+))?" + Ifc4ZonePattern + @"\z",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static bool IsIfc4Temporal(string type, string value)
    {
        switch (type)
        {
            case "IFCDURATION":
                return Model.Sequence.IfcLagTime.IsValidDuration(value);
            case "IFCDATE":
                return IsIfc4Date(value, allowZone: true);
            case "IFCTIME":
                return IsIfc4Time(value);
            default:
                int t = value.IndexOf('T', StringComparison.Ordinal);
                return t > 0 && IsIfc4Date(value[..t], allowZone: false) && IsIfc4Time(value[(t + 1)..]);
        }
    }

    private static bool IsIfc4Date(string value, bool allowZone)
    {
        var match = Ifc4DatePattern.Match(value);
        if (!match.Success || (allowZone ? !IsIfc4Zone(match) : match.Groups["zone"].Success))
            return false;
        var digits = match.Groups["y"].ValueSpan;
        if (digits.IndexOfAnyExcept('0') < 0) return false;
        // The leap-year rule repeats every 400 years, so only the last four digits are needed.
        int year = int.Parse(digits[^4..], CultureInfo.InvariantCulture);
        int month = int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture);
        int day = int.Parse(match.Groups["d"].Value, CultureInfo.InvariantCulture);
        if (month is < 1 or > 12 || day < 1) return false;
        // Years outside DateTime's range follow the proleptic Gregorian leap rule
        int days = month == 2 ? (year % 4 == 0 && (year % 100 != 0 || year % 400 == 0) ? 29 : 28)
            : month is 4 or 6 or 9 or 11 ? 30 : 31;
        return day <= days;
    }

    private static bool IsIfc4Time(string value)
    {
        var match = Ifc4TimePattern.Match(value);
        if (!match.Success) return false;
        int hour = int.Parse(match.Groups["h"].Value, CultureInfo.InvariantCulture);
        int minute = int.Parse(match.Groups["min"].Value, CultureInfo.InvariantCulture);
        int second = int.Parse(match.Groups["s"].Value, CultureInfo.InvariantCulture);
        if (hour > 24 || minute > 59 || second > 59) return false;
        if (hour == 24 && (minute != 0 || second != 0 || match.Groups["f"].ValueSpan.IndexOfAnyExcept('0') >= 0)) return false;
        return IsIfc4Zone(match);
    }

    private static bool IsIfc4Zone(System.Text.RegularExpressions.Match match)
    {
        if (!match.Groups["zh"].Success) return true;
        int hour = int.Parse(match.Groups["zh"].Value, CultureInfo.InvariantCulture);
        int minute = int.Parse(match.Groups["zm"].Value, CultureInfo.InvariantCulture);
        return hour <= 14 && minute <= 59 && (hour != 14 || minute == 0);
    }

    private static bool IsPropertyString(ReadOnlySpan<char> literal, Iso8859Revision revision)
    {
        if (literal.IsEmpty || literal[0] != '\'') return false;
        var state = new StepStringState();
        state.Read(literal[0]);
        for (int i = 1; i < literal.Length; i++)
        {
            state.Read(literal[i]);
            if (state.InString) continue;
            if (i == literal.Length - 1) return StepWriter.HasValidStringEscapes(literal[1..^1], revision);
            // A quote closes the literal unless immediately doubled. The reader's state handles \S\ operands.
            if (literal[i + 1] != '\'') return false;
            state.Read(literal[++i]);
        }
        return false;
    }

    // STEP binary: the count of unused bits, then hex digits; the unused bits, at the left of the first digit, are zero.
    // Print control directives between the digits contribute no bits, so they are removed before the check.
    private static bool TryReadPropertyBinary(ReadOnlySpan<char> literal, out string canonical)
    {
        canonical = literal.ToString();
        if (literal.Length < 2 || literal[0] != '"' || literal[^1] != '"') return false;
        var content = RemovePrintControls(literal[1..^1]);
        if (content.Length == 0 || content[0] is < '0' or > '3') return false;
        var hex = content.AsSpan(1);
        bool valid = hex.IndexOfAnyExcept(PropertyHexDigits) < 0
            && (!hex.IsEmpty || content[0] == '0')
            && (hex.IsEmpty || HexValue(hex[0]) < 16 >> (content[0] - '0'));
        if (!valid) return false;
        canonical = '"' + content + '"';
        return true;
    }

    // Print control directives are removed wherever they occur; a valid binary has no other backslash
    private static string RemovePrintControls(ReadOnlySpan<char> text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && (text[i..].StartsWith("\\N\\", StringComparison.Ordinal)
                || text[i..].StartsWith("\\F\\", StringComparison.Ordinal)))
                i += 2;
            else
                sb.Append(text[i]);
        }
        return sb.ToString();
    }

    private static int HexValue(char digit) => digit <= '9' ? digit - '0' : digit - 'A' + 10;

    private static ReadOnlySpan<char> UnsignedPropertyNumber(ReadOnlySpan<char> token) =>
        !token.IsEmpty && token[0] is '+' or '-' ? token[1..] : token;

    private static bool IsPropertyInteger(ReadOnlySpan<char> token)
    {
        var digits = UnsignedPropertyNumber(token);
        return !digits.IsEmpty && digits.IndexOfAnyExceptInRange('0', '9') < 0;
    }

    private static bool TryReadPropertyReal(ReadOnlySpan<char> token, out double value)
    {
        value = 0;
        return IsPropertyReal(token, out bool zero)
            && double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value) && (value != 0 || zero);
    }

    private static bool IsPropertyReal(ReadOnlySpan<char> token, out bool zero)
    {
        zero = false;
        // STEP REAL = signed digits, a decimal point, optional digits and optional signed E exponent.
        var unsigned = UnsignedPropertyNumber(token);
        int dot = unsigned.IndexOf('.');
        if (dot <= 0 || unsigned[..dot].IndexOfAnyExceptInRange('0', '9') >= 0) return false;
        var fraction = unsigned[(dot + 1)..];
        int exponent = fraction.IndexOf('E');
        if (exponent >= 0)
        {
            if (!IsPropertyInteger(fraction[(exponent + 1)..])) return false;
            fraction = fraction[..exponent];
        }
        zero = unsigned[..dot].IndexOfAnyExcept('0') < 0 && fraction.IndexOfAnyExcept('0') < 0;
        return fraction.IndexOfAnyExceptInRange('0', '9') < 0;
    }

    // Print control directives may separate the parentheses and each token of the pair. They are trimmed from the
    // ends of each token only, so a separator inside a numeric token still makes the literal invalid.
    private static bool TryReadPropertyComplexNumber(ReadOnlySpan<char> literal, out string canonical)
    {
        canonical = literal.ToString();
        if (literal.Length < 2 || literal[0] != '(' || literal[^1] != ')') return false;
        var pair = StepWriter.TrimSeparators(literal[1..^1]);
        int comma = pair.IndexOf(',');
        if (comma < 0) return false;
        var real = StepWriter.TrimSeparators(pair[..comma]);
        var imaginary = StepWriter.TrimSeparators(pair[(comma + 1)..]);
        if (!TryReadPropertyReal(real, out _) || !TryReadPropertyReal(imaginary, out _)) return false;
        canonical = $"({real.ToString()},{imaginary.ToString()})";
        return true;
    }
}
