using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// ClosedPosition.Id is a deterministic function of (exit transaction id, entry transaction id, k) so that repeated rebuilds of the same ledger agree.
/// </summary>
public sealed class PortfolioClosedPositionIdentityTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid ExitId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid EntryId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    private static Transaction Deposit() => new(Start, TransactionType.Deposit, null, 0m, 0m, 1_000_000m);

    private static Transaction Trade(int day, TransactionType type, decimal quantity, decimal price, Guid? id = null, Guid? related = null) =>
        new(Start.AddDays(day), type, "AAPL", quantity, price, 0m, id: id, relatedTransactionId: related);

    private static Portfolio Rebuild(params Transaction[] history) =>
        new PortfolioManager().RebuildPortfolio(0m, history.Prepend(Deposit()).ToList(), CostBasisMethod.FifoRemainingLots);

    [Fact]
    public void Rebuild_TwiceOnSameHistory_GivesIdenticalClosedPositionIds()
    {
        var history = new[]
        {
            Trade(1, TransactionType.Long, 10m, 100m),
            Trade(2, TransactionType.Long, 10m, 110m),
            Trade(3, TransactionType.ExitLong, 15m, 120m),
            Trade(4, TransactionType.ExitLong, 5m, 130m),
        };

        var first = Rebuild(history).ClosedPositions;
        var second = Rebuild(history).ClosedPositions;

        Assert.Equal(3, first.Count);
        Assert.Equal(first.Select(c => c.Id), second.Select(c => c.Id));
        Assert.Equal(3, first.Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public void Id_MatchesTestVector_K0()
    {
        var portfolio = Rebuild(
            Trade(1, TransactionType.Long, 10m, 100m, id: EntryId),
            Trade(2, TransactionType.ExitLong, 10m, 110m, id: ExitId));

        var closed = Assert.Single(portfolio.ClosedPositions);
        Assert.Equal(Guid.Parse("d76f21ac-5987-a83a-bd7d-3b3c9422d20c"), closed.Id);
        Assert.Equal(EntryId, closed.EntryTransactionId);
        Assert.Equal(ExitId, closed.ExitTransactionId);
    }

    [Fact]
    public void Id_MatchesTestVector_K1_ForDuplicateTransactionIds()
    {
        var portfolio = Rebuild(
            Trade(1, TransactionType.Long, 10m, 100m, id: EntryId),
            Trade(2, TransactionType.Long, 10m, 100m, id: EntryId),
            Trade(3, TransactionType.ExitLong, 20m, 110m, id: ExitId));

        Assert.Equal(2, portfolio.ClosedPositions.Count);
        Assert.Equal(Guid.Parse("d76f21ac-5987-a83a-bd7d-3b3c9422d20c"), portfolio.ClosedPositions[0].Id);
        Assert.Equal(Guid.Parse("a75c97e8-614c-4d7b-99f0-464f51cd4577"), portfolio.ClosedPositions[1].Id);
    }

    [Fact]
    public void OneExitConsumingManyLots_SharesExitIdAndHasDistinctEntryIds()
    {
        var e1 = Guid.NewGuid();
        var e2 = Guid.NewGuid();
        var x = Guid.NewGuid();
        var portfolio = Rebuild(
            Trade(1, TransactionType.Long, 5m, 100m, id: e1),
            Trade(2, TransactionType.Long, 5m, 100m, id: e2),
            Trade(3, TransactionType.ExitLong, 10m, 110m, id: x));

        Assert.Equal(new Guid?[] { e1, e2 }, portfolio.ClosedPositions.Select(c => c.EntryTransactionId));
        Assert.All(portfolio.ClosedPositions, c => Assert.Equal(x, c.ExitTransactionId));
    }

    [Fact]
    public void OneLotClosedByManyExits_SharesEntryIdAndHasDistinctExitIds()
    {
        var e = Guid.NewGuid();
        var x1 = Guid.NewGuid();
        var x2 = Guid.NewGuid();
        var portfolio = Rebuild(
            Trade(1, TransactionType.Long, 10m, 100m, id: e),
            Trade(2, TransactionType.ExitLong, 4m, 110m, id: x1),
            Trade(3, TransactionType.ExitLong, 6m, 110m, id: x2));

        Assert.All(portfolio.ClosedPositions, c => Assert.Equal(e, c.EntryTransactionId));
        Assert.Equal(new Guid?[] { x1, x2 }, portfolio.ClosedPositions.Select(c => c.ExitTransactionId));
        Assert.NotEqual(portfolio.ClosedPositions[0].Id, portfolio.ClosedPositions[1].Id);
    }

    [Fact]
    public void RelatedTransactionId_TargetsTheNamedLot()
    {
        var e1 = Guid.NewGuid();
        var e2 = Guid.NewGuid();
        var x = Guid.NewGuid();
        var portfolio = Rebuild(
            Trade(1, TransactionType.Long, 5m, 100m, id: e1),
            Trade(2, TransactionType.Long, 5m, 120m, id: e2),
            Trade(3, TransactionType.ExitLong, 7m, 130m, id: x, related: e2));

        Assert.Equal(new Guid?[] { e2, e1 }, portfolio.ClosedPositions.Select(c => c.EntryTransactionId));
        Assert.Equal(new[] { 5m, 2m }, portfolio.ClosedPositions.Select(c => c.Quantity));
    }

    [Fact]
    public void RelatedTransactionId_NamingNoOpenLot_FallsBackToFifo()
    {
        var e1 = Guid.NewGuid();
        var portfolio = Rebuild(
            Trade(1, TransactionType.Long, 5m, 100m, id: e1),
            Trade(2, TransactionType.ExitLong, 5m, 130m, related: Guid.NewGuid()));

        Assert.Equal(e1, Assert.Single(portfolio.ClosedPositions).EntryTransactionId);
    }

    [Fact]
    public void NoExit_ProducesNoClosedPositions()
    {
        Assert.Empty(Rebuild(Trade(1, TransactionType.Long, 5m, 100m)).ClosedPositions);
        Assert.Empty(Rebuild().ClosedPositions);
    }
}
