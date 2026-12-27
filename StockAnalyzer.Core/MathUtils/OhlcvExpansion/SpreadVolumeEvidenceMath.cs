using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class SpreadVolumeEvidenceMath
{
    internal static void Fill(
        PatternSeriesContext ctx,
        int startIndex,
        IReadOnlyList<decimal?> parentDirections,
        Span<decimal?> directions,
        Span<decimal?> spreadRatios,
        Span<decimal?> volumeRatios,
        Span<decimal?> closeLocations,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        const int n = CoreSpreadVolumeParameter.MeanPeriod;
        int count = ctx.Count;
        int visibleCount = count - startIndex;
        if (startIndex < 0 || startIndex > count)
        {
            throw new ArgumentOutOfRangeException(nameof(startIndex));
        }

        if (parentDirections.Count < visibleCount ||
            directions.Length < visibleCount ||
            spreadRatios.Length < visibleCount ||
            volumeRatios.Length < visibleCount ||
            closeLocations.Length < visibleCount)
        {
            throw new ArgumentException("Destination buffers are shorter than the visible output slice.");
        }

        for (int t = startIndex; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            int output = t - startIndex;
            decimal? parentDirection = parentDirections[output];
            if (!parentDirection.HasValue || t < n || !ctx.IsValid(t))
            {
                directions[output] = spreadRatios[output] = volumeRatios[output] = closeLocations[output] = null;
                continue;
            }

            var bar = ctx[t];
            if (bar.Volume <= 0 || !PatternMath.TryAverageVolume(ctx, t - 1, n, out decimal meanVolume) || meanVolume <= 0m)
            {
                directions[output] = spreadRatios[output] = volumeRatios[output] = closeLocations[output] = null;
                continue;
            }

            try
            {
                decimal spread = checked(bar.High - bar.Low);
                if (spread <= 0m)
                {
                    directions[output] = spreadRatios[output] = volumeRatios[output] = closeLocations[output] = null;
                    continue;
                }

                decimal sum = 0m;
                for (int i = t - n; i < t; i++)
                {
                    sum = checked(sum + (ctx[i].High - ctx[i].Low));
                }

                decimal meanSpread = sum / n;
                if (meanSpread <= 0m)
                {
                    directions[output] = spreadRatios[output] = volumeRatios[output] = closeLocations[output] = null;
                    continue;
                }

                // Stage all companion values before publishing so a companion-only OverflowException discards the whole row.
                decimal spreadRatio = checked(spread / meanSpread);
                decimal volumeRatio = checked((decimal)bar.Volume / meanVolume);
                decimal closeLocation = checked((bar.Close - bar.Low) / spread);

                directions[output] = parentDirection.Value;
                spreadRatios[output] = spreadRatio;
                volumeRatios[output] = volumeRatio;
                closeLocations[output] = closeLocation;
            }
            catch (OverflowException)
            {
                directions[output] = spreadRatios[output] = volumeRatios[output] = closeLocations[output] = null;
            }
        }
    }
}
