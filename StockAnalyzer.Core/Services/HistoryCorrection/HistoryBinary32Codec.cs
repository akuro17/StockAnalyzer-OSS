using System;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Lossless decimal-to-IEEE-754 binary32 nearest-ties-to-even encoder and exact decimal expansion formatter.
/// Avoids <c>double</c> intermediaries and avoids <c>Convert.ToDecimal(float)</c> 7-digit rounding artifacts.
/// </summary>
public static class HistoryBinary32Codec
{
    private const int Binary32PrecisionBits = 24;
    private const int Binary32MaxExponent = 127;
    private const int Binary32MinNormalExponent = -126;
    private const int Binary32MinSubnormalQuantum = -149;

    public static bool TryEncodeExactDecimalToBinary32(
        decimal value,
        out float encodedFloat,
        out uint rawBits,
        out string? error)
    {
        int[] bits = decimal.GetBits(value);
        uint lo = unchecked((uint)bits[0]);
        uint mid = unchecked((uint)bits[1]);
        uint hi = unchecked((uint)bits[2]);
        int flags = bits[3];
        uint sign = (unchecked((uint)flags) & 0x8000_0000u) != 0 ? 1u : 0u;
        int scale = (flags >> 16) & 0xFF;

        BigInteger mantissa = ((BigInteger)hi << 64) | ((BigInteger)mid << 32) | lo;
        if (mantissa.IsZero)
        {
            rawBits = sign << 31;
            encodedFloat = BitConverter.UInt32BitsToSingle(rawBits);
            error = null;
            return true;
        }

        BigInteger pow10 = scale == 0 ? BigInteger.One : BigInteger.Pow(10, scale);
        int e = FindFloorLog2(mantissa, pow10);
        if (e > Binary32MaxExponent)
        {
            encodedFloat = 0f;
            rawBits = 0u;
            error = "Value overflows finite IEEE-754 binary32 range.";
            return false;
        }

        int q = Math.Max(e - (Binary32PrecisionBits - 1), Binary32MinSubnormalQuantum);
        BigInteger pow5 = scale == 0 ? BigInteger.One : BigInteger.Pow(5, scale);

        int shiftPow2 = -q - scale;
        BigInteger num;
        BigInteger den;
        if (shiftPow2 >= 0)
        {
            num = mantissa << shiftPow2;
            den = pow5;
        }
        else
        {
            num = mantissa;
            den = pow5 << (-shiftPow2);
        }

        BigInteger sig = BigInteger.DivRem(num, den, out BigInteger rem);
        BigInteger twiceRem = rem << 1;
        int cmp = twiceRem.CompareTo(den);
        if (cmp > 0 || (cmp == 0 && !sig.IsEven))
        {
            sig += BigInteger.One;
        }

        BigInteger normalCarryLimit = BigInteger.One << Binary32PrecisionBits;
        if (sig >= normalCarryLimit)
        {
            sig >>= 1;
            q++;
            int biasedCheck = q + (Binary32PrecisionBits - 1) + Binary32MaxExponent;
            if (biasedCheck >= 255)
            {
                encodedFloat = 0f;
                rawBits = 0u;
                error = "Value rounds above finite IEEE-754 binary32 maximum.";
                return false;
            }
        }

        if (sig.IsZero)
        {
            encodedFloat = 0f;
            rawBits = 0u;
            error = "Non-zero value underflows to zero in IEEE-754 binary32.";
            return false;
        }

        BigInteger normalMin = BigInteger.One << (Binary32PrecisionBits - 1);
        if (sig >= normalMin)
        {
            int biasedExp = (q + (Binary32PrecisionBits - 1)) + Binary32MaxExponent;
            if (biasedExp <= 0 || biasedExp >= 255)
            {
                encodedFloat = 0f;
                rawBits = 0u;
                error = "Exponent out of finite IEEE-754 binary32 bounds.";
                return false;
            }

            uint frac = (uint)(sig & (normalMin - 1));
            rawBits = (sign << 31) | ((uint)biasedExp << 23) | frac;
        }
        else
        {
            // Subnormal (biased exponent == 0).
            rawBits = (sign << 31) | (uint)sig;
        }

        encodedFloat = BitConverter.UInt32BitsToSingle(rawBits);
        if (!float.IsFinite(encodedFloat))
        {
            rawBits = 0u;
            error = "Encoded IEEE-754 binary32 result is non-finite.";
            return false;
        }

        error = null;
        return true;
    }

    public static string FormatExactBinary32Decimal(uint rawBits)
    {
        uint sign = (rawBits >> 31) & 1u;
        int biasedExp = (int)((rawBits >> 23) & 0xFFu);
        uint frac = rawBits & 0x7F_FFFFu;

        if (biasedExp == 0xFF)
        {
            return frac == 0 ? (sign != 0 ? "-Infinity" : "Infinity") : "NaN";
        }

        if (biasedExp == 0 && frac == 0)
        {
            return sign != 0 ? "-0" : "0";
        }

        BigInteger sig;
        int exp2;
        if (biasedExp == 0)
        {
            sig = frac;
            exp2 = Binary32MinSubnormalQuantum;
        }
        else
        {
            sig = (1u << 23) | frac;
            exp2 = (biasedExp - Binary32MaxExponent) - (Binary32PrecisionBits - 1);
        }

        while (exp2 < 0 && sig.IsEven)
        {
            sig >>= 1;
            exp2++;
        }

        string prefix = sign != 0 ? "-" : string.Empty;
        if (exp2 >= 0)
        {
            BigInteger integerValue = sig << exp2;
            return prefix + integerValue.ToString(CultureInfo.InvariantCulture);
        }

        int decDigits = -exp2;
        BigInteger scaled = sig * BigInteger.Pow(5, decDigits);
        string digits = scaled.ToString(CultureInfo.InvariantCulture);
        if (digits.Length <= decDigits)
        {
            return prefix + "0." + new string('0', decDigits - digits.Length) + digits;
        }

        int split = digits.Length - decDigits;
        return prefix + digits[..split] + "." + digits[split..];
    }

    public static string FormatHex(uint rawBits) => $"0x{rawBits:X8}";

    public static bool TryCanonicalizePlainDecimalText(string rawText, out string canonicalText)
    {
        canonicalText = string.Empty;
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return false;
        }

        ReadOnlySpan<char> span = rawText.AsSpan().Trim();
        bool negative = false;
        if (span[0] == '+' || span[0] == '-')
        {
            negative = span[0] == '-';
            span = span[1..];
        }

        if (span.IsEmpty)
        {
            return false;
        }

        int dot = span.IndexOf('.');
        ReadOnlySpan<char> intPart = dot >= 0 ? span[..dot] : span;
        ReadOnlySpan<char> fracPart = dot >= 0 ? span[(dot + 1)..] : ReadOnlySpan<char>.Empty;

        if (intPart.IsEmpty || (dot >= 0 && fracPart.IsEmpty))
        {
            return false;
        }

        foreach (char c in intPart)
        {
            if (!char.IsAsciiDigit(c)) return false;
        }

        foreach (char c in fracPart)
        {
            if (!char.IsAsciiDigit(c)) return false;
        }

        intPart = intPart.TrimStart('0');
        fracPart = fracPart.TrimEnd('0');

        if (intPart.IsEmpty && fracPart.IsEmpty)
        {
            canonicalText = "0";
            return true;
        }

        var sb = new StringBuilder(intPart.Length + fracPart.Length + 3);
        if (negative)
        {
            sb.Append('-');
        }

        sb.Append(intPart.IsEmpty ? "0" : intPart);
        if (!fracPart.IsEmpty)
        {
            sb.Append('.').Append(fracPart);
        }

        canonicalText = sb.ToString();
        return true;
    }

    public static bool HasNoLexicalDecimalLoss(string rawText, decimal parsedDecimal)
    {
        if (!TryCanonicalizePlainDecimalText(rawText, out string rawCanonical))
        {
            return false;
        }

        string decText = parsedDecimal.ToString(CultureInfo.InvariantCulture);
        return TryCanonicalizePlainDecimalText(decText, out string decCanonical)
            && string.Equals(rawCanonical, decCanonical, StringComparison.Ordinal);
    }

    private static int FindFloorLog2(BigInteger num, BigInteger den)
    {
        int diffBits = (int)(num.GetBitLength() - den.GetBitLength());
        int e = diffBits;

        // Compare num vs den * 2^e
        static int CompareRatioToPow2(BigInteger n, BigInteger d, int exp)
        {
            return exp >= 0 ? n.CompareTo(d << exp) : (n << (-exp)).CompareTo(d);
        }

        while (CompareRatioToPow2(num, den, e) < 0)
        {
            e--;
        }

        while (CompareRatioToPow2(num, den, e + 1) >= 0)
        {
            e++;
        }

        return e;
    }
}
