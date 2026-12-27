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
    private static string? ReadImportedPropertyLiteral(ReadOnlySpan<char> tail, string type, string value, IfcSchema schema)
    {
        if (tail.IsEmpty || tail[^1] != ')') return null;
        var literal = tail[..^1].Trim();
        bool ifc4 = schema != IfcSchema.Ifc2x3;
        bool valid = type switch
        {
            "IFCLABEL" or "IFCIDENTIFIER" => IsPropertyString(literal)
                && (!ifc4 || value.Length <= 255 || value.EnumerateRunes().Count() <= 255),
            "IFCTEXT" or "IFCDESCRIPTIVEMEASURE" => IsPropertyString(literal),
            "IFCDATE" or "IFCDATETIME" or "IFCDURATION" or "IFCTIME" => ifc4 && IsPropertyString(literal),
            "IFCBINARY" => ifc4 && IsPropertyBinary(literal),
            "IFCBOOLEAN" => literal is ".T." or ".F.",
            "IFCLOGICAL" => literal is ".T." or ".F." or ".U.",
            "IFCINTEGER" or "IFCTIMESTAMP" => IsPropertyInteger(literal),
            "IFCPOSITIVEINTEGER" => ifc4 && IsPropertyInteger(literal)
                && literal[0] != '-' && UnsignedPropertyNumber(literal).IndexOfAnyExcept('0') >= 0,
            "IFCCOUNTMEASURE" or "IFCNUMERICMEASURE" => IsPropertyInteger(literal) || TryReadPropertyReal(literal, out _),
            "IFCCOMPLEXNUMBER" => IsPropertyComplexNumber(literal),
            "IFCREAL" or "IFCPARAMETERVALUE" or "IFCRATIOMEASURE" or "IFCLENGTHMEASURE" or "IFCAREAMEASURE"
                or "IFCVOLUMEMEASURE" or "IFCPLANEANGLEMEASURE" => TryReadPropertyReal(literal, out _),
            "IFCPOSITIVELENGTHMEASURE" or "IFCPOSITIVEPLANEANGLEMEASURE" or "IFCPOSITIVERATIOMEASURE" =>
                TryReadPropertyReal(literal, out double positive) && positive > 0,
            "IFCNONNEGATIVELENGTHMEASURE" => ifc4 && TryReadPropertyReal(literal, out double length) && length >= 0,
            "IFCNORMALISEDRATIOMEASURE" => TryReadPropertyReal(literal, out double ratio) && ratio is >= 0 and <= 1,
            _ => false,
        };
        return valid ? $"{type}({literal})" : null;
    }

    private static bool IsPropertyString(ReadOnlySpan<char> literal)
    {
        if (literal.IsEmpty || literal[0] != '\'') return false;
        var state = new StepStringState();
        state.Read(literal[0]);
        for (int i = 1; i < literal.Length; i++)
        {
            state.Read(literal[i]);
            if (state.InString) continue;
            if (i == literal.Length - 1) return StepWriter.HasValidStringEscapes(literal[1..^1]);
            // A quote closes the literal unless immediately doubled. The reader's state handles \S\ operands.
            if (literal[i + 1] != '\'') return false;
            state.Read(literal[++i]);
        }
        return false;
    }

    private static bool IsPropertyBinary(ReadOnlySpan<char> literal) =>
        literal.Length >= 3 && literal[0] == '"' && literal[^1] == '"' && literal[1] is >= '0' and <= '3'
        && (literal.Length > 3 || literal[1] == '0')
        && literal[2..^1].IndexOfAnyExcept(PropertyHexDigits) < 0;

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
        return fraction.IndexOfAnyExceptInRange('0', '9') < 0
            && double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value)
            && (value != 0 || (unsigned[..dot].IndexOfAnyExcept('0') < 0 && fraction.IndexOfAnyExcept('0') < 0));
    }

    private static bool IsPropertyComplexNumber(ReadOnlySpan<char> literal)
    {
        if (literal.Length < 2 || literal[0] != '(' || literal[^1] != ')') return false;
        var pair = literal[1..^1];
        int comma = pair.IndexOf(',');
        return comma >= 0 && TryReadPropertyReal(pair[..comma].Trim(), out _)
            && TryReadPropertyReal(pair[(comma + 1)..].Trim(), out _);
    }
}
