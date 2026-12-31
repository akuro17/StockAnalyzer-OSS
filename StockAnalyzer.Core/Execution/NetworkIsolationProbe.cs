namespace StockAnalyzer.Core.Execution;

/// <summary>Result of probing OS network isolation support for MCP execution.</summary>
public enum NetworkIsolationStatus
{
    /// <summary>Isolation capability could not be verified or probe failed (must fail closed; never treated as Unavailable).</summary>
    Unknown = 0,

    /// <summary>Verified OS-level network isolation is active for the launched job.</summary>
    Verified = 1,

    /// <summary>OS-level network isolation is explicitly unavailable on this host.</summary>
    Unavailable = 2,
}

public interface INetworkIsolationProbe
{
    NetworkIsolationStatus Probe();
}

/// <summary>
/// Default probe reflecting that OS-level network isolation is not yet installed in this build.
/// Reports <see cref="NetworkIsolationStatus.Unavailable"/> explicitly so Windows may use the conditional
/// <c>--allow-unisolated-execution</c> exception when all mandatory non-network controls and durable auditing pass.
/// </summary>
public sealed class DefaultNetworkIsolationProbe : INetworkIsolationProbe
{
    public NetworkIsolationStatus Probe() => NetworkIsolationStatus.Unavailable;
}
