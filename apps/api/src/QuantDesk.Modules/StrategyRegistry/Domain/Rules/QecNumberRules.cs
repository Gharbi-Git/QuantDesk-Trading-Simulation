using System.Globalization;
using System.Numerics;

namespace QuantDesk.Modules.StrategyRegistry.Domain.Rules;

public static class QecNumberRules
{
    public const int MaxTokenLength = 128;

    public const long MaxSafeInteger =
        9_007_199_254_740_991L;

    public static void Validate(string token)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);

        if (token.Length > MaxTokenLength)
        {
            throw new ArgumentException(
                "The numeric token exceeds its permitted length.",
                nameof(token));
        }

        // The token must already have passed JSON syntax
        // validation through Utf8JsonReader.

        if (!double.TryParse(
                token,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var approximate) ||
            !double.IsFinite(approximate))
        {
            throw new ArgumentException(
                "The number is not finite.",
                nameof(token));
        }

        if (Math.Abs(approximate) > MaxSafeInteger)
        {
            throw new ArgumentException(
                "The number exceeds the QEC safe numeric range.",
                nameof(token));
        }

        var exact = NormalizeDecimal(token);

        var roundTrip = NormalizeDecimal(
            approximate.ToString(
                "R",
                CultureInfo.InvariantCulture));

        if (exact != roundTrip)
        {
            throw new ArgumentException(
                "The number cannot preserve its decimal value " +
                "through binary64 round-trip serialization. " +
                "Use a string when exact precision is required.",
                nameof(token));
        }
    }

    internal static int GetCompactByteCount(string token)
    {
        // Used only after successful validation.
        // Estimate the reference Python compact JSON
        // representation using its integer/float notation.

        if (!token.Contains('.') &&
            !token.Contains('e') &&
            !token.Contains('E'))
        {
            return token == "-0" ? 1 : token.Length;
        }

        var value = NormalizeDecimal(token);

        if (value.Digits == "0")
        {
            return token.StartsWith('-') ? 4 : 3;
        }

        var signBytes = value.Negative ? 1 : 0;

        var exponent = (int)value.Exponent;

        var scientificExponent =
            exponent + value.Digits.Length - 1;

        if (scientificExponent < -4 ||
            scientificExponent >= 16)
        {
            var mantissaBytes =
                value.Digits.Length == 1
                    ? 1
                    : value.Digits.Length + 1;

            var exponentDigits = Math.Max(
                2,
                Math.Abs(scientificExponent)
                    .ToString(CultureInfo.InvariantCulture)
                    .Length);

            return signBytes +
                mantissaBytes +
                2 +
                exponentDigits;
        }

        var decimalPosition =
            value.Digits.Length + exponent;

        if (decimalPosition <= 0)
        {
            return signBytes +
                2 -
                decimalPosition +
                value.Digits.Length;
        }

        if (decimalPosition >= value.Digits.Length)
        {
            return signBytes +
                decimalPosition +
                2;
        }

        return signBytes +
            value.Digits.Length +
            1;
    }

    private static DecimalRepresentation NormalizeDecimal(
        string token)
    {
        var negative = token.StartsWith('-');

        var unsigned = negative
            ? token[1..]
            : token;

        var exponentIndex = unsigned.IndexOfAny(
            new[] { 'e', 'E' });

        var mantissa = exponentIndex >= 0
            ? unsigned[..exponentIndex]
            : unsigned;

        var exponent = exponentIndex >= 0
            ? BigInteger.Parse(
                unsigned[(exponentIndex + 1)..],
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture)
            : BigInteger.Zero;

        var decimalIndex = mantissa.IndexOf('.');

        var fractionalDigits = decimalIndex >= 0
            ? mantissa.Length - decimalIndex - 1
            : 0;

        exponent -= fractionalDigits;

        var digits = mantissa
            .Replace(".", string.Empty)
            .TrimStart('0');

        if (digits.Length == 0)
        {
            return new DecimalRepresentation(
                false,
                "0",
                BigInteger.Zero);
        }

        var trimmed = digits.TrimEnd('0');

        exponent += digits.Length - trimmed.Length;

        return new DecimalRepresentation(
            negative,
            trimmed,
            exponent);
    }

    private readonly record struct DecimalRepresentation(
        bool Negative,
        string Digits,
        BigInteger Exponent);
}