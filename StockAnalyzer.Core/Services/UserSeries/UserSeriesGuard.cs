using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <inheritdoc cref="IUserSeriesGuard"/>
public sealed class UserSeriesGuard : IUserSeriesGuard
{
    private readonly IUserSeriesRegistryReader _registry;
    private readonly ILogger<UserSeriesGuard> _logger;

    public UserSeriesGuard(IUserSeriesRegistryReader registry, ILogger<UserSeriesGuard>? logger = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _logger = logger ?? NullLogger<UserSeriesGuard>.Instance;
    }

    public bool IsReserved(string? symbol) =>
        !string.IsNullOrWhiteSpace(symbol) && UserSeriesSymbolPolicy.IsReserved(TickerSymbol.Canonicalize(symbol));

    public async Task<bool> IsUserSeriesAsync(string? symbol, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return false;
        }

        if (IsReserved(symbol))
        {
            return true;
        }

        try
        {
            IReadOnlyList<string> symbols = await _registry.GetSymbolsAsync(cancellationToken).ConfigureAwait(false);
            string canonical = TickerSymbol.Canonicalize(symbol);
            return symbols.Any(listed => string.Equals(listed, canonical, StringComparison.OrdinalIgnoreCase));
        }
        catch (UserSeriesRegistryUnreadableException ex)
        {
            // The prefix already said "no"; with an unreadable registry nothing else can say "yes".
            _logger.LogWarning(ex, "The user-series registry is unreadable; only the reserved prefix protects {Symbol}.", symbol);
            return false;
        }
    }
}
