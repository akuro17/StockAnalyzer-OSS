using System;
using System.Threading;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services;

/// <summary>Shared load-only diagnostics; each settings source owns its own lifetime guard.</summary>
internal static class ChartExportSettingsDiagnostics
{
    internal const string ReservedNormalizationMessage =
        "exportExtension.defaultNormalizationBars is deprecated/reserved and ignored by MCP/CLI. " +
        "Use AiIntegration:DefaultNormalizationBars or explicit per-call barCount instead.";

    internal static void WarnIfReservedNormalizationIsPersisted(
        GlobalChartSettings? settings, ILogger logger, ref int warningEmitted)
    {
        if (settings?.ExportExtension?.DefaultNormalizationBars is not null
            && Interlocked.CompareExchange(ref warningEmitted, 1, 0) == 0)
        {
            try
            {
                logger.LogWarning(ReservedNormalizationMessage);
            }
            catch (Exception)
            {
                // Deliberate: a diagnostic must not turn a successful settings load into a failure.
            }
        }
    }
}
