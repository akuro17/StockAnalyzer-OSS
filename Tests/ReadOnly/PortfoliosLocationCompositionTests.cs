using System.IO;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Factories;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Tests.ReadOnly;

/// <summary>One registration of the portfolios folder serves the read-only source and the test-isolation redirect.</summary>
public sealed class PortfoliosLocationCompositionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_portfolios_location_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* best-effort */ }
    }

    private static IServiceCollection Compose(IServiceCollection services)
        => services.AddStockAnalyzerReadOnlyCore(new ConfigurationBuilder().Build());

    [Fact]
    public async Task TheReadOnlySource_UsesTheRegisteredPortfoliosLocation()
    {
        Directory.CreateDirectory(_directory);
        var portfolioDir = Path.Combine(_directory, "Portfolios");
        using (var repository = new UserPortfolioRepository(_directory))
        {
            var tx = new Transaction(new DateTimeOffset(2024, 1, 2, 0, 0, 0, TimeSpan.Zero), TransactionType.Deposit, null, 0m, 0m, 50_000m);
            await repository.SavePortfolioAsync(new PortfolioManager().RebuildPortfolio(0m, new[] { tx }));
        }

        var services = new ServiceCollection();
        services.AddSingleton(PortfoliosLocation.FromDirectory(portfolioDir));
        using var provider = Compose(services).BuildServiceProvider();

        var loaded = await provider.GetRequiredService<IReadOnlyPortfolioSource>().LoadAsync();

        Assert.True(loaded.Found);
        Assert.Single(loaded.Portfolio.History);
        Assert.Equal(50_000m, loaded.Portfolio.CashBalance);
    }

    [Fact]
    public void TheDefaultLocationOfATestRun_IsBelowTheTemporaryFolder()
    {
        using var provider = Compose(new ServiceCollection()).BuildServiceProvider();

        Assert.StartsWith(Path.GetTempPath(), provider.GetRequiredService<PortfoliosLocation>().PortfolioDirectory, StringComparison.OrdinalIgnoreCase);
    }
}
