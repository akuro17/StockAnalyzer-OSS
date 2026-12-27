using System.Buffers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class OrderedStructureEvidenceMath
{
    internal enum SetupStage
    {
        Idle = 0,
        Swept = 1,
        Shifted = 2,
    }

    internal struct State
    {
        internal SetupStage Stage;
        internal int Direction;
        internal int SweepIndex;

        internal void Reset()
        {
            Stage = SetupStage.Idle;
            Direction = 0;
            SweepIndex = 0;
        }

        internal (decimal? Event, decimal? Stage) Step(int t, decimal? liquidity, decimal? structure, decimal? imbalance)
        {
            if (!TryReadSign(liquidity, out int l) || !TryReadSign(structure, out int s) || !TryReadSign(imbalance, out int i))
            {
                Reset();
                return (null, null);
            }

            if (Stage != SetupStage.Idle && t - SweepIndex > CoreOrderedStructureEvidenceParameter.MaxAgeBars)
            {
                Reset();
            }

            int evt = 0;
            if (l != 0)
            {
                Stage = SetupStage.Swept;
                Direction = l;
                SweepIndex = t;
            }
            else if (Stage == SetupStage.Idle)
            {
                // Hold Idle.
            }
            else if (s == -Direction)
            {
                Reset();
            }
            else if (Stage == SetupStage.Swept)
            {
                if (s == Direction)
                {
                    Stage = SetupStage.Shifted;
                }
            }
            else if (i == -Direction)
            {
                Reset();
            }
            else if (i == Direction)
            {
                evt = Direction;
                Reset();
            }

            return (evt, (int)Stage);
        }

        private static bool TryReadSign(decimal? value, out int sign)
        {
            if (value == -1m)
            {
                sign = -1;
                return true;
            }

            if (value == 0m)
            {
                sign = 0;
                return true;
            }

            if (value == 1m)
            {
                sign = 1;
                return true;
            }

            sign = 0;
            return false;
        }
    }

    internal static void Fill(
        IReadOnlyList<CandleData> bars,
        int count,
        StructureConfluenceMath.Calculation calc,
        Span<decimal?> events,
        Span<decimal?> stages,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (events.Length < count || stages.Length < count)
        {
            throw new ArgumentException("Destination spans must be at least as long as count.");
        }

        if (count == 0)
        {
            return;
        }

        decimal?[] scratch = ArrayPool<decimal?>.Shared.Rent(count * 4);
        try
        {
            Span<decimal?> structure = scratch.AsSpan(0, count);
            Span<decimal?> liquidity = scratch.AsSpan(count, count);
            Span<decimal?> imbalance = scratch.AsSpan(count * 2, count);
            Span<decimal?> agreement = scratch.AsSpan(count * 3, count);
            StructureConfluenceMath.Fill(bars, count, calc, structure, liquidity, imbalance, agreement, token);
            Project(liquidity, structure, imbalance, events, stages, token);
        }
        finally
        {
            ArrayPool<decimal?>.Shared.Return(scratch);
        }
    }

    internal static void Project(
        ReadOnlySpan<decimal?> liquidity,
        ReadOnlySpan<decimal?> structure,
        ReadOnlySpan<decimal?> imbalance,
        Span<decimal?> events,
        Span<decimal?> stages,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int count = liquidity.Length;
        if (structure.Length < count || imbalance.Length < count || events.Length < count || stages.Length < count)
        {
            throw new ArgumentException("All spans must be at least as long as liquidity.");
        }

        State state = default;
        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            (events[t], stages[t]) = state.Step(t, liquidity[t], structure[t], imbalance[t]);
        }
    }
}
