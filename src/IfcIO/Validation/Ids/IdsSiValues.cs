using System.Globalization;
using System.Numerics;
using IfcIO.Model;
using IfcIO.Schema;

namespace IfcIO.Validation.Ids;

// IDS 1.0 compares measures in SI units. Keep the nominal and unit factors in decimal form until the
// physical result is known: even a product of finite factors need not itself fit in binary64.
internal static class IdsSiValues
{
    private static readonly PropertyDecimal One = new(1, 0);
    private static readonly UnitConversion Identity = new(One, One, default);

    // Null means there was a unit, but its SI value could not be determined. Preserve integer spelling for
    // an identity conversion so two distinct integers never compare equal just because of binary64 rounding.
    internal static string? Text(IfcValue value, string? literal, out bool compareAsReal)
    {
        compareAsReal = false;
        if (value.ImportedNominalType is null || (literal is null && value.Value != value.ImportedValue)) return value.Value;
        // An amount of money has no SI value: IDS compares it in its own currency. A plain number or a count is not a measure,
        // so IDS compares it as written even when the property names a unit.
        if (value.ImportedNominalType is "IFCMONETARYMEASURE" or "IFCREAL" or "IFCINTEGER" or "IFCCOUNTMEASURE") return value.Value;
        if (value.ImportedUnitUnresolved) return null;
        if (value.ImportedUnitFactor is { } factor)
        {
            if (literal is null || PropertyDecimal.Parse(Inner(literal)) is not { } length) return null;
            return length.Multiply(factor).DivideAndRound(One)?.ToString("R", CultureInfo.InvariantCulture);
        }

        if (value.ImportedUnit is not { } unit) return value.Value;
        if (literal is null || Conversion(unit.Records, unit.Records.Count - 1, value.ImportedSchema, 0) is not { } conversion) return null;
        string text = Inner(literal);
        // A generic number with a unit represents a physical measure even if its unit is already SI.
        compareAsReal = value.ImportedNominalType == "IFCNUMERICMEASURE";
        if (conversion.Numerator == conversion.Denominator && conversion.Offset.Significand.IsZero) return text;
        if (PropertyDecimal.Parse(text) is not { } nominal
            || nominal.Multiply(conversion.Numerator).Add(conversion.Offset) is not { } numerator) return null;
        compareAsReal = true;
        return numerator.DivideAndRound(conversion.Denominator)?.ToString("R", CultureInfo.InvariantCulture);
    }

    // The number of a literal in a retained unit, expressed in a unit of the given SI factor. The conversion is the one
    // of the SI comparison, so a number saved this way is audited as before. Null when the unit has no conversion.
    internal static double? ConvertToUnit(ImportedPropertyUnit unit, IfcSchema schema, string literal, PropertyDecimal targetFactor)
    {
        if (Conversion(unit.Records, unit.Records.Count - 1, schema, 0) is not { } conversion
            || PropertyDecimal.Parse(Inner(literal)) is not { } nominal
            || nominal.Multiply(conversion.Numerator).Add(conversion.Offset) is not { } numerator) return null;
        return numerator.DivideAndRound(conversion.Denominator.Multiply(targetFactor));
    }

    // (nominal * Numerator + Offset) / Denominator. A context dependent or monetary unit has no SI conversion.
    private readonly record struct UnitConversion(PropertyDecimal Numerator, PropertyDecimal Denominator, PropertyDecimal Offset);

    private static UnitConversion? Conversion(IReadOnlyList<ImportedUnitRecord> records, int index, IfcSchema schema, int depth)
    {
        if (depth > 8 || index < 0 || index >= records.Count) return null;
        var record = records[index];
        var arguments = record.Arguments;
        switch (record.Type)
        {
            case "IFCSIUNIT" when arguments is [_, _, ImportedUnitToken prefix, ImportedUnitToken name]:
            {
                if (IfcModel.SiPrefix(prefix.Token == "$" ? null : prefix.Token.Trim('.')) is not { } multiplier) return null;
                int exponent = name.Token switch
                {
                    ".GRAM." => multiplier.Exponent - 3,
                    ".SQUARE_METRE." => multiplier.Exponent * 2,
                    ".CUBIC_METRE." => multiplier.Exponent * 3,
                    _ => multiplier.Exponent,
                };
                return new(new PropertyDecimal(1, exponent), One, name.Token == ".DEGREE_CELSIUS." ? new(27315, -2) : default);
            }
            case "IFCCONVERSIONBASEDUNIT":
            case "IFCCONVERSIONBASEDUNITWITHOFFSET":
            {
                bool withOffset = record.Type == "IFCCONVERSIONBASEDUNITWITHOFFSET";
                if (arguments.Count != (withOffset ? 5 : 4) || arguments[3] is not ImportedUnitReference measure) return null;
                if (records[measure.Index] is not { Type: "IFCMEASUREWITHUNIT", Arguments: [ImportedUnitToken value, ImportedUnitReference inner] }
                    || PropertyDecimal.Parse(Inner(value.Token)) is not { Significand.Sign: > 0 } factor
                    || Conversion(records, inner.Index, schema, depth + 1) is not { } baseUnit) return null;
                if (!withOffset) return baseUnit with { Numerator = baseUnit.Numerator.Multiply(factor) };
                if (arguments[4] is not ImportedUnitToken offset || PropertyDecimal.Parse(offset.Token) is not { } shift) return null;

                // The IFC4 Fahrenheit definition stores 1.8; the IFC4.3 entity example stores 1/1.8.
                // In both, first remove the stored offset, then convert to the referenced unit.
                bool reciprocal = schema == IfcSchema.Ifc4x3;
                var scale = reciprocal ? baseUnit.Numerator.Multiply(factor) : baseUnit.Numerator;
                var denominator = reciprocal ? baseUnit.Denominator : baseUnit.Denominator.Multiply(factor);
                var offsetNumerator = reciprocal ? baseUnit.Offset : baseUnit.Offset.Multiply(factor);
                return offsetNumerator.Add(scale.Multiply(new(-shift.Significand, shift.Exponent))) is { } adjusted
                    ? new(scale, denominator, adjusted) : null;
            }
            case "IFCDERIVEDUNIT" when arguments.Count >= 1 && arguments[0] is ImportedUnitReferences elements:
            {
                // In a derived unit the element scales apply to differences; the offsets drop out.
                var result = Identity;
                foreach (int elementIndex in elements.Indices)
                {
                    if (records[elementIndex] is not { Type: "IFCDERIVEDUNITELEMENT", Arguments: [ImportedUnitReference unit, ImportedUnitToken power] }
                        || !int.TryParse(power.Token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int exponent)
                        || Conversion(records, unit.Index, schema, depth + 1) is not { } component) return null;
                    if (component.Numerator == component.Denominator) continue;
                    long magnitude = Math.Abs((long)exponent);
                    if (Power(exponent < 0 ? component.Denominator : component.Numerator, magnitude) is not { } top
                        || Power(exponent < 0 ? component.Numerator : component.Denominator, magnitude) is not { } bottom) return null;
                    result = new(result.Numerator.Multiply(top), result.Denominator.Multiply(bottom), default);
                    if (result.Numerator.Significand.GetBitLength() + result.Denominator.Significand.GetBitLength() > MaxScaleBits) return null;
                }
                return result;
            }
            default:
                return null;
        }
    }

    // Unit exponents come from the file. Bound the size of the exact integer powers before allocating them.
    private const int MaxScaleBits = 8192;

    private static PropertyDecimal? Power(PropertyDecimal factor, long power)
    {
        Int128 exponent = (Int128)factor.Exponent * power;
        if (exponent < int.MinValue || exponent > int.MaxValue) return null;
        if (factor.Significand.IsOne) return new(1, (long)exponent);
        if (factor.Significand.GetBitLength() * power > MaxScaleBits) return null;
        return new(BigInteger.Pow(factor.Significand, (int)power), (long)exponent);
    }

    private static string Inner(string typed) => typed[(typed.IndexOf('(') + 1)..^1];
}
