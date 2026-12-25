using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class SpreadVolumeMath
{
    internal static PatternFlagOutcome? At(PatternSeriesContext ctx, int t)
    {
        const int n = CoreSpreadVolumeParameter.MeanPeriod;
        var bar = ctx[t];
        decimal spread = bar.High - bar.Low;
        if (spread == 0m || bar.Volume == 0) return null;
        if (!PatternMath.TryAverageVolume(ctx, t - 1, n, out decimal meanVolume) || meanVolume <= 0m) return null;

        decimal sum = 0m;
        for (int i = t - n; i < t; i++)
            sum = checked(sum + (ctx[i].High - ctx[i].Low));
        decimal meanSpread = sum / n;
        if (meanSpread == 0m) return null;

        var previous = ctx[t - 1];
        if (spread >= meanSpread || bar.Volume >= previous.Volume ||
            bar.Volume >= ctx[t - 2].Volume || bar.Volume >= meanVolume)
            return PatternFlagOutcome.None;

        decimal location = (bar.Close - bar.Low) / spread;
        if (bar.Close > previous.Close && location <= CoreSpreadVolumeParameter.Midpoint)
            return PatternFlagOutcome.Bearish;
        if (bar.Close < previous.Close && location >= CoreSpreadVolumeParameter.Midpoint)
            return PatternFlagOutcome.Bullish;
        return PatternFlagOutcome.None;
    }
}
