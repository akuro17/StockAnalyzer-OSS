namespace StockAnalyzer.Core.LiveChartIpc;

/// <summary>
/// Single source of truth for bounded protocol, transport, and validation limits
/// used by the Live Chart IPC Bridge.
/// </summary>
public static class LiveChartIpcLimits
{
    public const int WireVersion = 1;
    public const string PipeNamePrefix = "StockAnalyzer.Avalonia.LiveChart.v1";

    /// <summary>Maximum serialized UTF-8 line length in bytes, excluding the trailing LF byte.</summary>
    public const int MaxLineBytes = 1_048_576;

    public const int MaxConnections = 8;
    public const int ConnectTimeoutMs = 1_500;
    public const int RequestTimeoutMs = 5_000;
    public const int ReadTimeoutMs = 5_000;
    public const int DrainTimeoutMs = 1_000;
    public const int ShutdownWaitMs = 2_000;
    public const int AcceptRetryMs = 20;

    public const int MaxTabCountReported = 64;
    public const int MaxErrorsReturned = 16;
    public const int MaxCallerLength = 128;
    public const int MaxRequestIdLength = 64;
    public const int MaxJsonDepth = 32;
    public const int MaxTestSuffixLength = 32;
    public const int ReadChunkBytes = 8_192;
}
