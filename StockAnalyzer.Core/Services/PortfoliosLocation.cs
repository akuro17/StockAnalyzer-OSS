using System.IO;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Where the portfolio ledger lives (<c>Data/Portfolios</c>): one definition for the application (<see cref="UserPortfolioRepository"/>),
/// the read-only source, and the external writer, so they cannot point at different folders.
/// </summary>
public sealed record PortfoliosLocation(string PortfolioDirectory)
{
    /// <summary>Test isolation only: replaces the default portfolios folder, so no test reaches the real ledger.</summary>
    public static string? DefaultDirectoryOverride { get; set; }

    public static PortfoliosLocation FromDirectory(string portfolioDirectory)
        => new(portfolioDirectory);

    /// <summary>The application's portfolios folder. Resolving it creates nothing.</summary>
    public static PortfoliosLocation Default() => FromDirectory(DefaultDirectory());

    /// <summary>The folder of <see cref="Default"/>. Resolving it creates nothing.</summary>
    internal static string DefaultDirectory()
        => DefaultDirectoryOverride ?? Path.Combine(PathDiscovery.ResolveDataRootWithoutCreating(), PathDiscovery.PortfoliosFolderName);
}
