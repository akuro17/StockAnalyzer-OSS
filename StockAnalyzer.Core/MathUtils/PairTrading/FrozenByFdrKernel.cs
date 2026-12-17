#nullable enable

using System;
using System.Numerics;
using System.Threading;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>Benjamini-Yekutieli (2001), Theorem 1.3, with the frozen family as denominator.</summary>
internal static class FrozenByFdrKernel
{
    private const int Binary64FractionBits = 52;
    private const int Binary64Bias = 1023;
    private const int MinimumBinary64Exponent = 1 - Binary64Bias - Binary64FractionBits;
    private const ulong Binary64HiddenBit = 1UL << Binary64FractionBits;

    internal static bool IsValidPValue(double value) => double.IsFinite(value) && value is >= 0.0 and <= 1.0;

    internal static double HarmonicFactor(int familySize, CancellationToken cancellationToken = default)
    {
        if (familySize < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(familySize));
        }

        cancellationToken.ThrowIfCancellationRequested();
        double sum = 0.0;
        double compensation = 0.0;
        for (int i = 0; i < familySize; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double term = 1.0 / (i + 1) - compensation;
            double updated = sum + term;
            compensation = (updated - sum) - term;
            sum = updated;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return sum;
    }

    internal static BhFdrResultItem[] Apply(int familySize, ReadOnlySpan<BhFdrInput> validInputs, double alpha,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PairTradingDefaults.ValidateBhFdrAlpha(alpha);
        if (familySize < validInputs.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(familySize), "The frozen family cannot be smaller than its valid subset.");
        }

        if (validInputs.IsEmpty)
        {
            return [];
        }

        var ids = new System.Collections.Generic.HashSet<string>(validInputs.Length, StringComparer.Ordinal);
        foreach (BhFdrInput entry in validInputs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Pair is null || !ids.Add(entry.Pair.PairId) || !IsValidPValue(entry.RawPValue))
            {
                throw new ArgumentException("BY requires unique pairs and finite p-values in [0, 1].", nameof(validInputs));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        BhFdrInput[] sorted = validInputs.ToArray();
        Array.Sort(sorted, BhFdrKernel.CompareInputs);
        cancellationToken.ThrowIfCancellationRequested();
        var results = new BhFdrResultItem[sorted.Length];
        double multiplier = familySize * HarmonicFactor(familySize, cancellationToken);
        (double lower, double upper) = GetMultiplierBounds(familySize, cancellationToken);
        ExactMultiplier? exactMultiplier = null;
        double runningMin = 1.0;
        bool suffixPasses = false;
        for (int i = sorted.Length - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int rank = i + 1;
            BhFdrInput entry = sorted[i];
            double p = entry.RawPValue;
            double candidate = (multiplier * p) / rank;
            if (p == 0.0)
            {
                suffixPasses = true;
            }
            else
            {
                // Expand after each rounded operation. All operands are nonnegative and the order
                // of multiplication/division preserves bounds, including at subnormal inputs.
                double lowerCandidate = RoundDown(RoundDown(lower * p) / rank);
                double upperCandidate = RoundUp(RoundUp(upper * p) / rank);
                if (upperCandidate <= alpha)
                {
                    suffixPasses = true;
                }
                else if (lowerCandidate <= alpha)
                {
                    exactMultiplier ??= ExactMultiplier.Create(familySize, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    (candidate, bool passes) = exactMultiplier.Evaluate(p, rank, alpha);
                    suffixPasses |= passes;
                }
            }

            runningMin = Math.Min(runningMin, candidate);
            results[i] = new(entry.Pair, rank, entry.RawPValue, runningMin, suffixPasses);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return results;
    }

    private static (double Lower, double Upper) GetMultiplierBounds(int familySize, CancellationToken cancellationToken)
    {
        // Apply has a nonempty valid subset, so H_M starts with the exact term 1.
        double lower = 1.0;
        double upper = 1.0;
        for (int i = 1; i < familySize; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double term = 1.0 / (i + 1);
            lower = RoundDown(lower + RoundDown(term));
            upper = RoundUp(upper + RoundUp(term));
        }

        return (RoundDown(familySize * lower), RoundUp(familySize * upper));
    }

    private static double RoundDown(double value) => Math.Max(0.0, Math.BitDecrement(value));
    private static double RoundUp(double value) => Math.BitIncrement(value);

    private static (ulong Significand, int Exponent) GetBinaryParts(double value)
    {
        ulong bits = BitConverter.DoubleToUInt64Bits(value);
        int exponent = (int)(bits >> Binary64FractionBits);
        ulong fraction = bits & (Binary64HiddenBit - 1);
        return exponent == 0
            ? (fraction, MinimumBinary64Exponent)
            : (fraction | Binary64HiddenBit, exponent - Binary64Bias - Binary64FractionBits);
    }

    private static int CompareScaled(BigInteger left, BigInteger right, int leftExponent) =>
        leftExponent >= 0 ? (left << leftExponent).CompareTo(right) : left.CompareTo(right << -leftExponent);

    // Constructed at most once per admitted family, and only if directed bounds straddle alpha.
    private sealed class ExactMultiplier(BigInteger numerator, BigInteger denominator)
    {
        internal static ExactMultiplier Create(int familySize, CancellationToken cancellationToken)
        {
            BigInteger sum = BigInteger.One;
            BigInteger denominator = BigInteger.One;
            for (int i = 1; i < familySize; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int termDenominator = i + 1;
                BigInteger gcd = BigInteger.GreatestCommonDivisor(denominator, termDenominator);
                BigInteger scale = termDenominator / gcd;
                // Keep a common denominator of LCM(1..i+1), not the product of denominators.
                sum = sum * scale + denominator / gcd;
                denominator *= scale;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new(sum * familySize, denominator);
        }

        internal (double Rounded, bool Passes) Evaluate(double p, int rank, double alpha)
        {
            (ulong pSignificand, int pExponent) = GetBinaryParts(p);
            (ulong alphaSignificand, int alphaExponent) = GetBinaryParts(alpha);
            BigInteger top = numerator * pSignificand;
            BigInteger bottom = denominator * rank;
            bool passes = CompareScaled(top, bottom * alphaSignificand, pExponent - alphaExponent) <= 0;
            return (RoundRatio(top, bottom, pExponent), passes);
        }

        private static double RoundRatio(BigInteger top, BigInteger bottom, int binaryExponent)
        {
            int magnitude = checked((int)(top.GetBitLength() - bottom.GetBitLength()));
            if (CompareScaled(top, bottom, -magnitude) < 0)
            {
                magnitude--;
            }

            int exponent = Math.Max(MinimumBinary64Exponent, binaryExponent + magnitude - Binary64FractionBits);
            int shift = binaryExponent - exponent;
            if (shift >= 0)
            {
                top <<= shift;
            }
            else
            {
                bottom <<= -shift;
            }

            BigInteger significand = BigInteger.DivRem(top, bottom, out BigInteger remainder);
            int halfway = (remainder << 1).CompareTo(bottom);
            if (halfway > 0 || (halfway == 0 && !significand.IsEven))
            {
                significand++;
            }

            // The rounded significand has at most 53 bits, or is the exact carry 2^53.
            return Math.ScaleB((double)significand, exponent);
        }
    }
}
