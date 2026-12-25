using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace StockAnalyzer.Core.Models.Watchlist;

/// <summary>
/// Represents a user-defined watchlist profile.
/// This record is immutable and contains a collection of tickers.
/// A profile is a watchlist, a portfolio (<see cref="IsPortfolio"/>) or a user time-series list (<see cref="IsUserSeriesList"/>); the last two are exclusive.
/// </summary>
public sealed record WatchlistProfile
{
    internal const int MaximumNameLength = 64;
    public Guid Id { get; init; }
    public string Name { get; init; }
    public IndicatorColor Color { get; init; }
    public bool IsPortfolio { get; init; }
    public IReadOnlyList<WatchlistItem> Items { get; init; }

    /// <summary>
    /// True for a list of imported user time series (the "User Time Series" node of the Tickers tab). It is neither a watchlist nor a portfolio, so
    /// every place that lists watchlists must use <see cref="IsWatchlist"/> and not <c>!IsPortfolio</c>. Missing in a stored profile = false.
    /// </summary>
    public bool IsUserSeriesList { get; init; }

    /// <summary>The single definition of "this profile is a watchlist": neither a portfolio nor a user time-series list. Derived; never stored.</summary>
    [JsonIgnore]
    public bool IsWatchlist => !IsPortfolio && !IsUserSeriesList;

    public WatchlistProfile(Guid id, string name, IndicatorColor color, bool isPortfolio = false, IReadOnlyList<WatchlistItem>? items = null, bool isUserSeriesList = false)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("Id cannot be empty.", nameof(id));

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Name cannot be null or empty.", nameof(name));

        if (name.Length > MaximumNameLength)
            throw new ArgumentOutOfRangeException(nameof(name), $"Name must be {MaximumNameLength} characters or less.");

        if (isPortfolio && isUserSeriesList)
            throw new ArgumentException("A profile cannot be a portfolio and a user time-series list at once.", nameof(isUserSeriesList));

        Id = id;
        Name = name.Trim();
        Color = color;
        IsPortfolio = isPortfolio;
        Items = items ?? Array.Empty<WatchlistItem>();
        IsUserSeriesList = isUserSeriesList;
    }
}
