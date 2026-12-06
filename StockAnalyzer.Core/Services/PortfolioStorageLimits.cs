using System;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Single source of truth for cross-process portfolio ledger lock timing and protocol marker constants.
/// </summary>
internal static class PortfolioStorageLimits
{
    internal const string LockFileName = "portfolio.lock";
    internal const string ProtocolMarkerFileName = "portfolio.protocol.json";
    internal const int ProtocolVersion = 1;

    internal static readonly TimeSpan LockRetryInterval = TimeSpan.FromMilliseconds(50);
    internal static readonly TimeSpan ApplicationLockTimeout = TimeSpan.FromMilliseconds(30_000);
    internal static readonly TimeSpan ExternalLockTimeout = TimeSpan.FromMilliseconds(5_000);
}

internal sealed record PortfolioProtocolMarker(
    [property: JsonPropertyName("protocol")] int Protocol);
