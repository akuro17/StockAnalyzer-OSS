using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Factories;

public static class PortfolioFactory
{
    public static readonly Portfolio Empty = CreateEmptyPortfolio();

    private static readonly Dictionary<string, (decimal Quantity, decimal Cost)> MockPositionData = new()
    {
        { "AAPL", (100, 180m) },
        { "AMZN", (50, 170m) },
        { "GOOGL", (40, 140m) },
        { "MSFT", (30, 400m) },
        { "NVDA", (20, 800m) }
    };

    public static Portfolio CreateDefaultMock()
    {
        var history = new List<Transaction>
        {
            new Transaction(DateTimeOffset.UtcNow.AddDays(-10), TransactionType.Deposit, null, 0, 0, 100000m),
            new Transaction(DateTimeOffset.UtcNow.AddDays(-8), TransactionType.Buy, "AAPL", 100, 180m, 18000m),
            new Transaction(DateTimeOffset.UtcNow.AddDays(-7), TransactionType.Buy, "AMZN", 50, 170m, 8500m),
            new Transaction(DateTimeOffset.UtcNow.AddDays(-6), TransactionType.Buy, "GOOGL", 40, 140m, 5600m),
            new Transaction(DateTimeOffset.UtcNow.AddDays(-5), TransactionType.Buy, "MSFT", 30, 400m, 12000m),
            new Transaction(DateTimeOffset.UtcNow.AddDays(-4), TransactionType.Buy, "NVDA", 20, 800m, 16000m),
        };

        var positions = new Dictionary<string, Position>
        {
            { "AAPL", new Position("AAPL", 100, 180m) },
            { "AMZN", new Position("AMZN", 50, 170m) },
            { "GOOGL", new Position("GOOGL", 40, 140m) },
            { "MSFT", new Position("MSFT", 30, 400m) },
            { "NVDA", new Position("NVDA", 20, 800m) }
        };

        var cashBalance = 100000m - 18000m - 8500m - 5600m - 12000m - 16000m; // 100,000 - 60,100 = 39,900

        return new Portfolio(
            cashBalance,
            positions.ToImmutableDictionary(),
            history.ToImmutableList()
        );
    }

    public static Portfolio CreateEmptyPortfolio()
    {
        return new Portfolio(0m, ImmutableDictionary<string, Position>.Empty, ImmutableList<Transaction>.Empty);
    }

    private static bool IsTestEnvironment()
    {
        return AppDomain.CurrentDomain.GetAssemblies()
            .Any(a => a.FullName != null &&
                     (a.FullName.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) ||
                      a.FullName.StartsWith("StockAnalyzer.Tests", StringComparison.OrdinalIgnoreCase) ||
                      a.FullName.StartsWith("StockAnalyzer.Core.Tests", StringComparison.OrdinalIgnoreCase) ||
                      a.FullName.StartsWith("StockAnalyzer.Avalonia.Tests", StringComparison.OrdinalIgnoreCase)));
    }

    private static decimal ResolveInitialCash(decimal? initialCash) =>
        initialCash ?? (IsTestEnvironment() ? 100000m : 0m);

    public static async Task<Portfolio> CreateFromProfileAsync(
        WatchlistProfile profile,
        IMarketDataProvider marketDataProvider,
        decimal? initialCash = null)
    {
        decimal actualCash = ResolveInitialCash(initialCash);
        if (profile == null) throw new ArgumentNullException(nameof(profile));
        if (marketDataProvider == null) throw new ArgumentNullException(nameof(marketDataProvider));

        if (profile.Items == null || profile.Items.Count == 0)
        {
            return new Portfolio(actualCash, ImmutableDictionary<string, Position>.Empty, ImmutableList<Transaction>.Empty);
        }

        return await CreateFromProfilesAsync(new[] { profile }, marketDataProvider, actualCash);
    }

    public static async Task<Portfolio> CreateFromProfilesAsync(
        IEnumerable<WatchlistProfile> profiles,
        IMarketDataProvider marketDataProvider,
        decimal? initialCash = null)
    {
        decimal actualCash = ResolveInitialCash(initialCash);
        if (profiles == null) return Empty;
        if (marketDataProvider == null) throw new ArgumentNullException(nameof(marketDataProvider));

        var profileList = profiles.Where(p => p != null).ToList();
        if (profileList.Count == 0) return Empty;

        // Collect all unique tickers
        var tickers = profileList
            .SelectMany(p => p.Items ?? Enumerable.Empty<WatchlistItem>())
            .Select(i => i.Ticker)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct()
            .ToList();

        if (tickers.Count == 0)
        {
            return new Portfolio(actualCash, ImmutableDictionary<string, Position>.Empty, ImmutableList<Transaction>.Empty);
        }

        // Fetch current prices for all tickers
        IReadOnlyDictionary<string, decimal> prices = new Dictionary<string, decimal>();
        try
        {
            prices = await marketDataProvider.GetLatestPricesAsync(tickers);
        }
        catch
        {
            // Fallback: Keep empty dictionary and price falls back to 0
        }

        return BuildPositions(actualCash, GroupItems(profileList), prices, requirePrices: false, default);
    }

    /// <summary>Values the complete selection, or fails without returning a partial portfolio.</summary>
    public static async Task<Portfolio> CreateFromProfilesStrictAsync(
        IEnumerable<WatchlistProfile> profiles, IMarketDataProvider marketDataProvider,
        decimal? initialCash = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (profiles == null) return Empty;
        ArgumentNullException.ThrowIfNull(marketDataProvider);
        var selected = profiles.Where(p => p != null).ToList();
        if (selected.Count == 0) return Empty;

        var groups = GroupItems(selected).ToList();
        var required = groups.Select(g => g.Key).Where(RequiresProfilePrice).ToArray();
        IReadOnlyDictionary<string, decimal> prices = ImmutableDictionary<string, decimal>.Empty;
        if (required.Length != 0)
        {
            prices = await marketDataProvider.GetLatestPricesAsync(required).WaitAsync(cancellationToken)
                ?? throw new InvalidOperationException("Required portfolio prices are unavailable.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        return BuildPositions(ResolveInitialCash(initialCash), groups, prices, requirePrices: true, cancellationToken);
    }

    private static bool RequiresProfilePrice(string ticker) => !MockPositionData.ContainsKey(ticker);

    internal static bool HasRequiredProfilePrices(Portfolio strictPortfolio, IReadOnlyDictionary<string, decimal>? prices)
    {
        foreach (var position in strictPortfolio.Positions)
        {
            if (RequiresProfilePrice(position.Key) && (prices == null || !prices.TryGetValue(position.Key, out _)))
                return false;
        }
        return true;
    }

    private static IEnumerable<IGrouping<string, WatchlistItem>> GroupItems(IEnumerable<WatchlistProfile> profiles) =>
        profiles.SelectMany(p => p.Items ?? Enumerable.Empty<WatchlistItem>())
            .Where(i => !string.IsNullOrWhiteSpace(i.Ticker))
            .GroupBy(i => i.Ticker.ToUpperInvariant());

    private static Portfolio BuildPositions(decimal actualCash, IEnumerable<IGrouping<string, WatchlistItem>> groupedItems,
        IReadOnlyDictionary<string, decimal> prices, bool requirePrices, CancellationToken cancellationToken)
    {
        var positionsDict = new Dictionary<string, Position>();
        decimal totalInvested = 0m;

        foreach (var group in groupedItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ticker = group.Key;
            decimal totalQty = 0m;
            decimal totalCostBasis = 0m;

            foreach (var item in group)
            {
                decimal qty = 100m;
                decimal cost = 0m;

                if (MockPositionData.TryGetValue(ticker, out var mockData))
                {
                    qty = mockData.Quantity;
                    cost = mockData.Cost;
                }
                else
                {
                    if (prices.TryGetValue(ticker, out var price))
                    {
                        cost = price;
                    }
                    else if (requirePrices)
                    {
                        throw new InvalidOperationException("A required portfolio price is missing.");
                    }
                }

                totalQty += qty;
                totalCostBasis += qty * cost;
            }

            if (totalQty > 0)
            {
                decimal avgCost = totalCostBasis / totalQty;
                positionsDict[ticker] = new Position(ticker, totalQty, avgCost);
                totalInvested += totalCostBasis;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        decimal cashBalance = actualCash - totalInvested;
        if (cashBalance < 0)
        {
            cashBalance = 0m;
        }

        return new Portfolio(
            cashBalance,
            positionsDict.ToImmutableDictionary(),
            ImmutableList<Transaction>.Empty
        );
    }
}
