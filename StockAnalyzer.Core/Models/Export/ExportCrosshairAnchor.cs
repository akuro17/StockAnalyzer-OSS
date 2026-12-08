using System;

namespace StockAnalyzer.Core.Models.Export;

/// <summary>
/// Platform-agnostic crosshair position captured in both data coordinates and normalized ChartArea coordinates
/// so exported charts can re-project the crosshair accurately onto any target output resolution.
/// </summary>
public readonly record struct ExportCrosshairAnchor(
    DateTime? Timestamp,
    decimal Price,
    int CandleIndex,
    double NormalizedX,
    double NormalizedY);
