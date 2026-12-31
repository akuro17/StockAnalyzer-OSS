using System;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Single source of truth for cross-process portfolio ledger lock timing and protocol marker constants.
/// Authorized lock acquisition creates/opens <see cref="LockFileName"/> (<c>portfolio.lock</c>) with exclusive
/// OS handle sharing (<see cref="System.IO.FileShare.None"/>) as a non-fatal persistence side effect; ownership
/// is defined solely by the live handle (never by file existence, timestamps, or PIDs, and never stolen).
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
