using System;
using System.Collections.Generic;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.ChartSpec;

namespace StockAnalyzer.Avalonia.Services.ChartSpec;

/// <summary>
/// Read-only bridge converting Avalonia chart/drawing manager state and <see cref="WorkspaceSettings"/>
/// to and from <see cref="ChartSpecV1"/> without performing disk I/O or mutating live settings.
/// </summary>
public static class AvaloniaWorkspaceChartSpecBridge
{
    public static ChartSpecProjectionResult<ChartSpecV1> CaptureSpec(
        WorkspaceSettings workspace,
        ChartObjectManager? objectManager = null,
        IReadOnlyList<DrawingLayerRecord>? layers = null,
        ChartAppearanceSnapshot? appearance = null,
        ChartSpecWorkspaceProjectionOptions? options = null,
        ChartSpecProjectionMode mode = ChartSpecProjectionMode.Strict,
        SymbolLookupSnapshot? symbolSnapshot = null)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        DrawingDocumentState? drawingState = null;
        if (objectManager is not null && !string.IsNullOrWhiteSpace(workspace.SelectedTicker))
        {
            TimeframeType tf = TimeframeType.Daily;
            if (!string.IsNullOrWhiteSpace(workspace.SelectedTimeframe)
                && Enum.TryParse(workspace.SelectedTimeframe.Trim(), ignoreCase: true, out TimeframeType parsedTf)
                && MonitoringTimeframes.IsSupported(parsedTf))
            {
                tf = parsedTf;
            }

            var key = new DrawingDocumentKey(workspace.SelectedTicker, tf);
            drawingState = DrawingDocumentCodec.Capture(
                objectManager,
                key,
                revision: 0,
                layers: layers);
        }

        return WorkspaceChartSpecAdapter.FromWorkspace(
            workspace,
            appearance,
            drawingState,
            options,
            mode,
            symbolSnapshot);
    }

    public static ChartSpecProjectionResult<WorkspaceSettings> ApplySpecToWorkspace(
        ChartSpecV1 spec,
        WorkspaceSettings? baseSettings = null,
        ChartSpecProjectionMode mode = ChartSpecProjectionMode.Strict,
        SymbolLookupSnapshot? symbolSnapshot = null)
    {
        return WorkspaceChartSpecAdapter.ToWorkspaceSettings(
            spec,
            baseSettings,
            mode,
            symbolSnapshot);
    }
}
