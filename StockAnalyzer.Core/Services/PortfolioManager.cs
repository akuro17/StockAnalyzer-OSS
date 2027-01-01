using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Services;

public class PortfolioManager : IPortfolioManager
{
    private readonly IUserPortfolioRepository _portfolioRepository;
    private readonly ILogger<PortfolioManager> _logger;

    public PortfolioManager(
        IUserPortfolioRepository? portfolioRepository = null,
        ILogger<PortfolioManager>? logger = null)
    {
        _portfolioRepository = portfolioRepository ?? NullUserPortfolioRepository.Instance;
        _logger = logger ?? NullLogger<PortfolioManager>.Instance;
    }

    private sealed class OpenLot
    {
        public Transaction Transaction { get; }
        public decimal RemainingQuantity { get; set; }

        public OpenLot(Transaction transaction)
        {
            Transaction = transaction;
            RemainingQuantity = transaction.Quantity;
        }
    }

    private sealed class ProcessResult
    {
        public decimal Cash { get; set; }
        public Dictionary<CurrencyCode, decimal> CashBalances { get; set; } = new();
        public Dictionary<string, Position> Positions { get; set; } = new();
        public List<ClosedPosition> ClosedPositions { get; set; } = new();
        public decimal TotalRealizedPnL { get; set; }
        public Dictionary<CurrencyCode, decimal> RealizedPnLByCurrency { get; set; } = new();
        public Dictionary<string, List<OpenLot>> OpenLots { get; set; } = new();
    }

    /// <summary>
    /// Deterministic id of a closed position: SHA-256 over (exit transaction id, entry transaction id, k) where k counts the closed positions already emitted
    /// in this rebuild for the same pair (always 0 unless the ledger holds duplicate transaction ids). Identical ledgers therefore yield identical ids.
    /// </summary>
    private static Guid NextClosedPositionId(ref Dictionary<(Guid Exit, Guid Entry), int>? counts, Guid exitId, Guid entryId)
    {
        counts ??= new Dictionary<(Guid Exit, Guid Entry), int>();
        counts.TryGetValue((exitId, entryId), out int k);
        counts[(exitId, entryId)] = k + 1;

        Span<byte> input = stackalloc byte[ClosedPositionIdInputLength];
        exitId.TryWriteBytes(input[..16]);
        entryId.TryWriteBytes(input.Slice(16, 16));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(input.Slice(32, 4), k);
        Span<byte> hash = stackalloc byte[System.Security.Cryptography.SHA256.HashSizeInBytes];
        System.Security.Cryptography.SHA256.HashData(input, hash);
        return new Guid(hash[..16]);
    }

    private const int ClosedPositionIdInputLength = 36;

    private ProcessResult ProcessTransactions(decimal initialCash, IEnumerable<Transaction> transactions, CostBasisMethod costBasisMethod = CostBasisMethod.LegacyAveragePreserve)
    {
        var result = new ProcessResult();
        result.Cash = initialCash;
        result.CashBalances[CurrencyCode.JPY] = initialCash;

        void AdjustCash(CurrencyCode currency, decimal amount)
        {
            if (currency == CurrencyCode.JPY)
            {
                result.Cash += amount;
            }
            result.CashBalances[currency] = result.CashBalances.GetValueOrDefault(currency, 0m) + amount;
        }

        var sorted = transactions.OrderBy(t => t.ExecutedAt).ToList();
        Dictionary<(Guid Exit, Guid Entry), int>? closedPositionCounts = null;
        bool isMultiCurrency = sorted.Any(t => t.Price.Currency == CurrencyCode.USD);

        for (int i = 0; i < sorted.Count; i++)
        {
            var transaction = sorted[i];
            switch (transaction.Type)
            {
                case TransactionType.Deposit:
                    AdjustCash(transaction.Price.Currency, transaction.CashAmount);
                    break;

                case TransactionType.Withdrawal:
                    AdjustCash(transaction.Price.Currency, -transaction.CashAmount);
                    if (result.CashBalances[transaction.Price.Currency] < 0)
                    {
                        throw new InvalidOperationException($"Insufficient funds for withdrawal of {transaction.Price.Currency}.");
                    }
                    break;

                case TransactionType.Long:
                    {
                        var currency = transaction.Price.Currency;
                        var totalCost = (transaction.Quantity * transaction.Price.Amount) + transaction.Commission.Amount;
                        AdjustCash(currency, -totalCost);

                        var key = transaction.Ticker!;
                        if (result.Positions.TryGetValue(key, out var existing))
                        {
                            var totalQty = existing.Quantity + transaction.Quantity;
                            var newAvg = ((existing.Quantity * existing.AverageCostPerUnit) + (transaction.Quantity * transaction.Price.Amount)) / totalQty;
                            result.Positions[key] = new Position(transaction.Ticker!, totalQty, newAvg, averageCost: new Money(newAvg, currency));
                        }
                        else
                        {
                            result.Positions[key] = new Position(transaction.Ticker!, transaction.Quantity, transaction.Price.Amount, averageCost: transaction.Price);
                        }

                        if (!result.OpenLots.TryGetValue(key, out var lots))
                        {
                            lots = new List<OpenLot>();
                            result.OpenLots[key] = lots;
                        }
                        lots.Add(new OpenLot(transaction));
                    }
                    break;

                case TransactionType.Short:
                    {
                        var currency = transaction.Price.Currency;
                        var totalProceeds = (transaction.Quantity * transaction.Price.Amount) - transaction.Commission.Amount;
                        AdjustCash(currency, totalProceeds);

                        var key = transaction.Ticker! + "_Short";
                        if (result.Positions.TryGetValue(key, out var existing))
                        {
                            var totalQty = existing.Quantity + transaction.Quantity;
                            var newAvg = ((existing.Quantity * existing.AverageCostPerUnit) + (transaction.Quantity * transaction.Price.Amount)) / totalQty;
                            result.Positions[key] = new Position(transaction.Ticker!, totalQty, newAvg, isShort: true, averageCost: new Money(newAvg, currency));
                        }
                        else
                        {
                            result.Positions[key] = new Position(transaction.Ticker!, transaction.Quantity, transaction.Price.Amount, isShort: true, averageCost: transaction.Price);
                        }

                        if (!result.OpenLots.TryGetValue(key, out var lots))
                        {
                            lots = new List<OpenLot>();
                            result.OpenLots[key] = lots;
                        }
                        lots.Add(new OpenLot(transaction));
                    }
                    break;

                case TransactionType.ExitLong:
                case TransactionType.ExitShort:
                    {
                        var currency = transaction.Price.Currency;
                        var key = transaction.Ticker! + (transaction.Type == TransactionType.ExitShort ? "_Short" : "");
                        if (!result.Positions.TryGetValue(key, out var existing) || existing.Quantity < transaction.Quantity)
                        {
                            _logger.LogWarning("Insufficient shares to sell/exit for {Ticker}. Required: {Required}, Current: {Current}", transaction.Ticker, transaction.Quantity, existing?.Quantity ?? 0);
                            throw new InvalidOperationException("Insufficient shares to sell/exit.");
                        }

                        if (existing.IsShort)
                        {
                            var totalCoverCost = (transaction.Quantity * transaction.Price.Amount) + transaction.Commission.Amount;
                            AdjustCash(currency, -totalCoverCost);
                        }
                        else
                        {
                            var totalProceeds = (transaction.Quantity * transaction.Price.Amount) - transaction.Commission.Amount;
                            AdjustCash(currency, totalProceeds);
                        }

                        if (!result.OpenLots.TryGetValue(key, out var lots) || lots.Count == 0)
                        {
                            throw new InvalidOperationException("No open lots to exit.");
                        }

                        decimal exitQtyRemaining = transaction.Quantity;

                        if (transaction.RelatedTransactionId.HasValue)
                        {
                            var targetLot = lots.FirstOrDefault(l => l.Transaction.Id == transaction.RelatedTransactionId.Value);
                            if (targetLot != null)
                            {
                                var matchQty = Math.Min(exitQtyRemaining, targetLot.RemainingQuantity);
                                if (matchQty > 0)
                                {
                                    var entryFeeAllocated = Math.Round(targetLot.Transaction.Fee * (matchQty / targetLot.Transaction.Quantity), 4);
                                    var exitFeeAllocated = Math.Round(transaction.Fee * (matchQty / transaction.Quantity), 4);

                                    decimal pnl = 0;
                                    if (existing.IsShort)
                                    {
                                        pnl = matchQty * (targetLot.Transaction.PricePerUnit - transaction.PricePerUnit) - exitFeeAllocated - entryFeeAllocated;
                                    }
                                    else
                                    {
                                        pnl = matchQty * (transaction.PricePerUnit - targetLot.Transaction.PricePerUnit) - exitFeeAllocated - entryFeeAllocated;
                                    }

                                    result.ClosedPositions.Add(new ClosedPosition(
                                        NextClosedPositionId(ref closedPositionCounts, transaction.Id, targetLot.Transaction.Id),
                                        transaction.Ticker!,
                                        targetLot.Transaction.Type,
                                        matchQty,
                                        targetLot.Transaction.PricePerUnit,
                                        transaction.PricePerUnit,
                                        targetLot.Transaction.ExecutedAt,
                                        transaction.ExecutedAt,
                                        pnl,
                                        exitFeeAllocated + entryFeeAllocated,
                                        targetLot.Transaction.Id,
                                        transaction.Id
                                    ));
                                    decimal pnlInBase = pnl;
                                    if (transaction.Price.Currency != CurrencyCode.USD)
                                    {
                                        if (isMultiCurrency && !transaction.AppliedRate.HasValue)
                                        {
                                            throw new InvalidOperationException($"Applied rate must be specified for non-USD exit transaction {transaction.Id} to calculate realized PnL in base currency USD.");
                                        }
                                        if (transaction.AppliedRate.HasValue)
                                        {
                                            pnlInBase = transaction.AppliedRate.Value.Convert(new Money(pnl, transaction.Price.Currency)).Amount;
                                        }
                                    }
                                    result.TotalRealizedPnL += pnlInBase;
                                    result.RealizedPnLByCurrency[currency] = result.RealizedPnLByCurrency.GetValueOrDefault(currency, 0m) + pnl;

                                    targetLot.RemainingQuantity -= matchQty;
                                    exitQtyRemaining -= matchQty;

                                    if (targetLot.RemainingQuantity <= 0)
                                    {
                                        lots.Remove(targetLot);
                                    }
                                }
                            }
                        }

                        while (exitQtyRemaining > 0 && lots.Count > 0)
                        {
                            var oldestLot = lots[0];
                            var matchQty = Math.Min(exitQtyRemaining, oldestLot.RemainingQuantity);

                            var entryFeeAllocated = Math.Round(oldestLot.Transaction.Fee * (matchQty / oldestLot.Transaction.Quantity), 4);
                            var exitFeeAllocated = Math.Round(transaction.Fee * (matchQty / transaction.Quantity), 4);

                            decimal pnl = 0;
                            if (existing.IsShort)
                            {
                                pnl = matchQty * (oldestLot.Transaction.PricePerUnit - transaction.PricePerUnit) - exitFeeAllocated - entryFeeAllocated;
                            }
                            else
                            {
                                pnl = matchQty * (transaction.PricePerUnit - oldestLot.Transaction.PricePerUnit) - exitFeeAllocated - entryFeeAllocated;
                            }

                            result.ClosedPositions.Add(new ClosedPosition(
                                NextClosedPositionId(ref closedPositionCounts, transaction.Id, oldestLot.Transaction.Id),
                                transaction.Ticker!,
                                oldestLot.Transaction.Type,
                                matchQty,
                                oldestLot.Transaction.PricePerUnit,
                                transaction.PricePerUnit,
                                oldestLot.Transaction.ExecutedAt,
                                transaction.ExecutedAt,
                                pnl,
                                exitFeeAllocated + entryFeeAllocated,
                                oldestLot.Transaction.Id,
                                transaction.Id
                            ));
                            decimal pnlInBase = pnl;
                            if (transaction.Price.Currency != CurrencyCode.USD)
                            {
                                if (isMultiCurrency && !transaction.AppliedRate.HasValue)
                                {
                                    throw new InvalidOperationException($"Applied rate must be specified for non-USD exit transaction {transaction.Id} to calculate realized PnL in base currency USD.");
                                }
                                if (transaction.AppliedRate.HasValue)
                                {
                                    pnlInBase = transaction.AppliedRate.Value.Convert(new Money(pnl, transaction.Price.Currency)).Amount;
                                }
                            }
                            result.TotalRealizedPnL += pnlInBase;
                            result.RealizedPnLByCurrency[currency] = result.RealizedPnLByCurrency.GetValueOrDefault(currency, 0m) + pnl;

                            oldestLot.RemainingQuantity -= matchQty;
                            exitQtyRemaining -= matchQty;

                            if (oldestLot.RemainingQuantity <= 0)
                            {
                                lots.RemoveAt(0);
                            }
                        }

                        if (exitQtyRemaining > 0)
                        {
                            throw new InvalidOperationException("Insufficient open lots matching the exit quantity.");
                        }

                        key = transaction.Ticker! + (existing.IsShort ? "_Short" : "");
                        var remainingQty = existing.Quantity - transaction.Quantity;
                        if (remainingQty == 0)
                        {
                            result.Positions.Remove(key);
                            result.OpenLots.Remove(key);
                        }
                        else
                        {
                            var averageCostPerUnit = costBasisMethod == CostBasisMethod.FifoRemainingLots
                                ? AverageOfOpenLots(lots)
                                : existing.AverageCostPerUnit;
                            var averageCost = costBasisMethod == CostBasisMethod.FifoRemainingLots
                                ? new Money(averageCostPerUnit, existing.AverageCost.Currency)
                                : existing.AverageCost;
                            result.Positions[key] = new Position(transaction.Ticker!, remainingQty, averageCostPerUnit, existing.IsShort, averageCost: averageCost);
                        }
                    }
                    break;

                default:
                    throw new NotSupportedException($"Transaction type {transaction.Type} is not supported.");
            }
        }

        return result;
    }

    /// <summary>
    /// The average entry price of the quantity still open: sum(remaining quantity x lot price) / sum(remaining quantity). The commission is not part of it (owner decision D-7=A).
    /// Called only while a position remains after an exit, which means its lots hold the remaining quantity.
    /// </summary>
    private static decimal AverageOfOpenLots(List<OpenLot> lots)
    {
        decimal quantity = 0m;
        decimal cost = 0m;
        foreach (var lot in lots)
        {
            quantity += lot.RemainingQuantity;
            cost += lot.RemainingQuantity * lot.Transaction.Price.Amount;
        }

        return cost / quantity;
    }

    public Portfolio RebuildPortfolio(decimal initialCash, IReadOnlyList<Transaction> transactions)
        => RebuildPortfolio(initialCash, transactions, CostBasisMethod.LegacyAveragePreserve);

    public Portfolio RebuildPortfolio(decimal initialCash, IReadOnlyList<Transaction> transactions, CostBasisMethod costBasisMethod)
    {
        if (!Enum.IsDefined(typeof(CostBasisMethod), costBasisMethod))
        {
            throw new ArgumentOutOfRangeException(nameof(costBasisMethod), costBasisMethod, "Unknown cost basis method.");
        }

        var result = ProcessTransactions(initialCash, transactions, costBasisMethod);
        return new Portfolio(
            result.Cash,
            result.Positions.ToImmutableDictionary(),
            transactions.OrderBy(t => t.ExecutedAt).ToImmutableList(),
            result.ClosedPositions.ToImmutableList(),
            result.TotalRealizedPnL,
            cashBalances: result.CashBalances.ToImmutableDictionary(),
            realizedPnLByCurrency: result.RealizedPnLByCurrency.ToImmutableDictionary()
        );
    }

    public Portfolio ApplyTransaction(Portfolio current, Transaction transaction)
    {
        var nextHistory = current.History.Concat(new[] { transaction }).ToList();

        var oldResult = ProcessTransactions(0m, current.History);
        var newResult = ProcessTransactions(0m, nextHistory);

        decimal finalCash = current.CashBalance + (newResult.Cash - oldResult.Cash);

        var finalCashBalances = new Dictionary<CurrencyCode, decimal>(current.CashBalances);
        foreach (var kvp in newResult.CashBalances)
        {
            var diff = kvp.Value - oldResult.CashBalances.GetValueOrDefault(kvp.Key, 0m);
            if (diff != 0)
            {
                finalCashBalances[kvp.Key] = finalCashBalances.GetValueOrDefault(kvp.Key, 0m) + diff;
            }
        }

        return new Portfolio(
            finalCash,
            newResult.Positions.ToImmutableDictionary(),
            nextHistory.ToImmutableList(),
            newResult.ClosedPositions.ToImmutableList(),
            newResult.TotalRealizedPnL,
            cashBalances: finalCashBalances.ToImmutableDictionary(),
            realizedPnLByCurrency: newResult.RealizedPnLByCurrency.ToImmutableDictionary()
        );
    }

    public PortfolioEvaluationResult Evaluate(Portfolio portfolio, IReadOnlyDictionary<string, decimal> latestPrices)
    {
        var positionValues = new Dictionary<string, decimal>();
        var positionPLs = new Dictionary<string, decimal>();
        var metrics = Calculate(portfolio, latestPrices, positionValues, positionPLs);

        return new PortfolioEvaluationResult(
            metrics,
            positionValues.ToImmutableDictionary(),
            positionPLs.ToImmutableDictionary()
        );
    }

    public PortfolioEvaluationResult Evaluate(
        Portfolio portfolio,
        IReadOnlyDictionary<string, decimal> latestPrices,
        IReadOnlyDictionary<CurrencyCode, ExchangeRate> latestRates,
        CurrencyCode targetBaseCurrency)
        => EvaluateWithMarketRates(portfolio, latestPrices, latestRates, targetBaseCurrency);

    /// <summary>Optionally records the selected market-value conversion legs by the exact position key.</summary>
    internal PortfolioEvaluationResult EvaluateWithMarketRates(
        Portfolio portfolio,
        IReadOnlyDictionary<string, decimal> latestPrices,
        IReadOnlyDictionary<CurrencyCode, ExchangeRate> latestRates,
        CurrencyCode targetBaseCurrency,
        Dictionary<string, (ExchangeRate? First, ExchangeRate? Second)>? marketRates = null)
    {
        var positionValues = new Dictionary<string, decimal>();
        var positionPLs = new Dictionary<string, decimal>();
        var unconverted = new HashSet<CurrencyCode>();
        var metrics = Calculate(portfolio, latestPrices, latestRates, targetBaseCurrency, positionValues, positionPLs, unconverted, marketRates);

        return new PortfolioEvaluationResult(
            metrics,
            positionValues.ToImmutableDictionary(),
            positionPLs.ToImmutableDictionary(),
            unconverted.Count == 0 ? null : unconverted.OrderBy(c => c.Value, StringComparer.Ordinal).ToImmutableList()
        );
    }

    public PortfolioMetrics GetMetrics(Portfolio portfolio, IReadOnlyDictionary<string, decimal> latestPrices)
    {
        return Calculate(portfolio, latestPrices, null, null);
    }

    public PortfolioMetrics GetMetrics(
        Portfolio portfolio,
        IReadOnlyDictionary<string, decimal> latestPrices,
        IReadOnlyDictionary<CurrencyCode, ExchangeRate> latestRates,
        CurrencyCode targetBaseCurrency)
    {
        return Calculate(portfolio, latestPrices, latestRates, targetBaseCurrency, null, null);
    }

    /// <summary>
    /// Core calculation logic for portfolio valuation. 
    /// Optionally populates detail dictionaries if they are not null.
    /// </summary>
    private PortfolioMetrics Calculate(
        Portfolio portfolio,
        IReadOnlyDictionary<string, decimal> latestPrices,
        Dictionary<string, decimal>? positionValues,
        Dictionary<string, decimal>? positionPLs)
    {
        decimal totalPositionValue = 0;
        decimal totalUnrealizedPL = 0;

        foreach (var kvp in portfolio.Positions)
        {
            var key = kvp.Key;
            var position = kvp.Value;
            decimal currentPrice;
            decimal pl = 0;

            if (latestPrices.TryGetValue(position.Ticker, out var price))
            {
                currentPrice = price;
                pl = position.IsShort
                    ? position.Quantity * (position.AverageCostPerUnit - currentPrice)
                    : position.Quantity * (currentPrice - position.AverageCostPerUnit);
                totalUnrealizedPL += pl;
            }
            else
            {
                currentPrice = position.AverageCostPerUnit;
            }

            var value = position.IsShort
                ? -position.Quantity * currentPrice
                : position.Quantity * currentPrice;
            totalPositionValue += value;

            if (positionValues != null) positionValues[key] = value;
            if (positionPLs != null) positionPLs[key] = pl;
        }

        var totalValue = portfolio.CashBalance + totalPositionValue;
        var cashRatio = totalValue == 0 ? 0 : (portfolio.CashBalance / totalValue) * 100;

        return new PortfolioMetrics(
            totalValue,
            totalUnrealizedPL,
            portfolio.TotalRealizedPnL,
            portfolio.CashBalance,
            cashRatio
        );
    }

    private PortfolioMetrics Calculate(
        Portfolio portfolio,
        IReadOnlyDictionary<string, decimal> latestPrices,
        IReadOnlyDictionary<CurrencyCode, ExchangeRate> latestRates,
        CurrencyCode targetBaseCurrency,
        Dictionary<string, decimal>? positionValues,
        Dictionary<string, decimal>? positionPLs,
        ISet<CurrencyCode>? unconverted = null,
        Dictionary<string, (ExchangeRate? First, ExchangeRate? Second)>? marketRates = null)
    {
        // A holding that cannot be converted is left out of every total (and reported in 'unconverted') instead of being
        // added at 1x. The one exception is a portfolio that holds a single currency: nothing is mixed, so its amounts stay native.
        var heldCurrencies = CollectHeldCurrencies(portfolio);
        var isSingleCurrency = heldCurrencies.Count == 1;

        bool TryAmount(Money money, out decimal amount, out (ExchangeRate? First, ExchangeRate? Second) legs, bool observe = false)
        {
            legs = default;
            if (money.Amount == 0m)
            {
                amount = 0m;
                return true;
            }
            if (TryConvertToTarget(money, targetBaseCurrency, latestRates, out amount, out legs, observe)) return true;
            if (isSingleCurrency)
            {
                amount = money.Amount;
                return true;
            }
            unconverted?.Add(money.Currency);
            amount = 0m;
            return false;
        }

        decimal totalPositionValueInBase = 0;
        decimal totalUnrealizedPLInBase = 0;

        foreach (var kvp in portfolio.Positions)
        {
            var key = kvp.Key;
            var position = kvp.Value;
            var assetCurrency = position.AverageCost.Currency;
            decimal currentPriceLocal;

            if (latestPrices.TryGetValue(position.Ticker, out var price))
            {
                currentPriceLocal = price;
            }
            else
            {
                currentPriceLocal = position.AverageCostPerUnit;
            }

            // Calculate valuation and PnL in asset's native currency
            var marketValueLocal = position.IsShort
                ? -position.Quantity * currentPriceLocal
                : position.Quantity * currentPriceLocal;

            var plLocal = position.IsShort
                ? position.Quantity * (position.AverageCostPerUnit - currentPriceLocal)
                : position.Quantity * (currentPriceLocal - position.AverageCostPerUnit);

            // Convert to target base currency
            if (!TryAmount(new Money(marketValueLocal, assetCurrency), out var marketValueBase, out var legs, marketRates != null)
                || !TryAmount(new Money(plLocal, assetCurrency), out var plBase, out _))
            {
                continue;
            }

            totalPositionValueInBase += marketValueBase;
            totalUnrealizedPLInBase += plBase;

            if (positionValues != null) positionValues[key] = marketValueBase;
            if (positionPLs != null) positionPLs[key] = plBase;
            if (legs.First.HasValue || legs.Second.HasValue) marketRates![key] = legs;
        }

        // Calculate Cash in target base currency
        decimal totalCashInBase = 0;
        foreach (var kvp in portfolio.CashBalances)
        {
            if (TryAmount(new Money(kvp.Value, kvp.Key), out var cashBase, out _))
            {
                totalCashInBase += cashBase;
            }
        }

        var totalValueInBase = totalCashInBase + totalPositionValueInBase;
        var cashRatio = totalValueInBase == 0 ? 0 : (totalCashInBase / totalValueInBase) * 100;

        // Realized PnL: per exit currency at the latest rate (like cash). A portfolio without the per-currency figures
        // only knows the USD book value (exit-time rate applied), which is converted as one USD amount.
        decimal totalRealizedPLInBase = 0;
        if (portfolio.RealizedPnLByCurrency != null)
        {
            foreach (var realized in portfolio.RealizedPnLByCurrency)
            {
                if (TryAmount(new Money(realized.Value, realized.Key), out var realizedBase, out _))
                {
                    totalRealizedPLInBase += realizedBase;
                }
            }
        }
        else if (TryAmount(new Money(portfolio.TotalRealizedPnL, CurrencyCode.USD), out var realizedUsdBase, out _))
        {
            totalRealizedPLInBase = realizedUsdBase;
        }

        return new PortfolioMetrics(
            totalValueInBase,
            totalUnrealizedPLInBase,
            totalRealizedPLInBase,
            totalCashInBase,
            cashRatio
        );
    }

    /// <summary>Currencies in which the portfolio holds a non-zero amount (cash, open positions, realized PnL).</summary>
    private static HashSet<CurrencyCode> CollectHeldCurrencies(Portfolio portfolio)
    {
        var held = new HashSet<CurrencyCode>();
        foreach (var balance in portfolio.CashBalances)
        {
            if (balance.Value != 0m) held.Add(balance.Key);
        }
        foreach (var position in portfolio.Positions.Values)
        {
            held.Add(position.AverageCost.Currency);
        }
        if (portfolio.RealizedPnLByCurrency != null)
        {
            foreach (var realized in portfolio.RealizedPnLByCurrency)
            {
                if (realized.Value != 0m) held.Add(realized.Key);
            }
        }
        else if (portfolio.TotalRealizedPnL != 0m)
        {
            held.Add(CurrencyCode.USD);
        }
        return held;
    }

    /// <summary>
    /// Currencies held in <paramref name="portfolio"/> (plus <paramref name="baseCurrency"/>) that need a USD conversion rate.
    /// A single-currency portfolio (including an empty one) needs no lookup and returns an empty list; otherwise returns <c>(S \ {USD})</c> ordered ordinal ascending.
    /// </summary>
    public static IReadOnlyList<CurrencyCode> CurrenciesNeedingUsdRate(Portfolio portfolio, CurrencyCode baseCurrency)
    {
        ArgumentNullException.ThrowIfNull(portfolio);

        HashSet<CurrencyCode> currencies = CollectHeldCurrencies(portfolio);
        currencies.Add(baseCurrency);
        if (currencies.Count < 2)
        {
            return Array.Empty<CurrencyCode>();
        }

        return currencies
            .Where(c => c != CurrencyCode.USD)
            .OrderBy(c => c.Value, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Converts <paramref name="money"/> into <paramref name="target"/> without assuming anything about the rate dictionary:
    /// same currency, then a direct rate (money currency to target), then a cross through USD (money currency to USD divided by target to USD).
    /// Returns false when none of these rates is available. A rate whose quote currency is not the one needed is never used.
    /// </summary>
    private static bool TryConvertToTarget(
        Money money,
        CurrencyCode target,
        IReadOnlyDictionary<CurrencyCode, ExchangeRate> rates,
        out decimal converted,
        out (ExchangeRate? First, ExchangeRate? Second) legs,
        bool observe)
    {
        legs = default;
        if (money.Currency == target)
        {
            converted = money.Amount;
            return true;
        }

        if (rates.TryGetValue(money.Currency, out var direct)
            && direct.BaseCurrency == money.Currency
            && direct.QuoteCurrency == target)
        {
            converted = direct.Convert(money).Amount;
            if (observe) legs = (direct, null);
            return true;
        }

        if (TryGetRateToUsd(money.Currency, rates, out var fromRate, out var fromLeg)
            && TryGetRateToUsd(target, rates, out var toRate, out var toLeg))
        {
            converted = money.Amount * fromRate / toRate;
            if (observe) legs = (fromLeg, toLeg);
            return true;
        }

        converted = 0m;
        return false;
    }

    private static bool TryGetRateToUsd(CurrencyCode currency, IReadOnlyDictionary<CurrencyCode, ExchangeRate> rates, out decimal rateToUsd, out ExchangeRate? leg)
    {
        leg = null;
        if (currency == CurrencyCode.USD)
        {
            rateToUsd = 1m;
            return true;
        }
        if (rates.TryGetValue(currency, out var rate) && rate.BaseCurrency == currency && rate.QuoteCurrency == CurrencyCode.USD)
        {
            rateToUsd = rate.Rate;
            leg = rate;
            return true;
        }
        rateToUsd = 0m;
        return false;
    }

    public async Task<AllocationResult> GetAllocationAsync(
        Portfolio portfolio,
        IReadOnlyDictionary<string, decimal> latestPrices,
        IMarketDataProvider marketDataProvider)
    {
        decimal totalEquityValue = 0;
        var sectorValueMap = new Dictionary<string, decimal>();

        // 1. Fetch metadata and accumulate sector values in parallel
        var tasks = portfolio.Positions.Values.Select(async position =>
        {
            if (!latestPrices.TryGetValue(position.Ticker, out var price))
            {
                price = position.AverageCostPerUnit;
            }

            var marketValue = position.Quantity * price;
            var metadata = await marketDataProvider.GetMetadataAsync(position.Ticker);
            var sector = string.IsNullOrEmpty(metadata.Sector) ? StockAnalyzer.Core.Constants.LayoutConstants.CategoryUnknown : metadata.Sector;

            return (Sector: sector, Value: marketValue);
        });

        var posResults = await Task.WhenAll(tasks);

        foreach (var res in posResults)
        {
            totalEquityValue += res.Value;
            if (!sectorValueMap.TryGetValue(res.Sector, out var current)) current = 0;
            sectorValueMap[res.Sector] = current + res.Value;
        }

        var totalValue = totalEquityValue + portfolio.CashBalance;

        // 2. Perform LRM for Asset Allocations (Equity vs Cash)
        var assetRaw = new List<(string Category, decimal Value)>
        {
            (StockAnalyzer.Core.Constants.LayoutConstants.CategoryEquity, totalEquityValue),
            (StockAnalyzer.Core.Constants.LayoutConstants.CategoryCash, portfolio.CashBalance)
        };
        var assetAllocations = ApplyLrm(assetRaw, totalValue);

        // 3. Perform LRM for Sector Allocations
        var sectorRaw = sectorValueMap
            .Select(kvp => (Category: kvp.Key, Value: kvp.Value))
            .ToList();

        if (portfolio.CashBalance > 0)
        {
            sectorRaw.Add((Category: StockAnalyzer.Core.Constants.LayoutConstants.CategoryCash, Value: portfolio.CashBalance));
        }

        var sectorAllocations = ApplyLrm(sectorRaw, totalValue);

        return new AllocationResult(sectorAllocations, assetAllocations, totalValue);
    }

    public async Task<IReadOnlyList<HeatmapEntry>> GetPerformanceHeatmapAsync(
        Portfolio portfolio,
        PerformancePeriod period,
        IMarketDataProvider marketDataProvider,
        CancellationToken cancellationToken = default)
    {
        var symbols = portfolio.Positions.Keys.ToList();
        if (symbols.Count == 0) return Array.Empty<HeatmapEntry>();

        var latestPrices = await marketDataProvider.GetLatestPricesAsync(symbols);
        var entries = new List<HeatmapEntry>();
        decimal totalValue = 0;

        // First pass: Calculate current values and total for weights
        var posValues = new Dictionary<string, decimal>();
        foreach (var symbol in symbols)
        {
            var pos = portfolio.Positions[symbol];
            if (latestPrices.TryGetValue(symbol, out var price))
            {
                var val = pos.Quantity * price;
                posValues[symbol] = val;
                totalValue += val;
            }
        }

        if (totalValue == 0) return Array.Empty<HeatmapEntry>();

        // Pre-fetch ALL ticker data to avoid N×lock-acquire pattern.
        // Each GetTickersDataAsync call acquires/releases the DB lock once,
        // but we yield between calls to prevent lock starvation of other consumers.
        var allTickerData = new Dictionary<string, IReadOnlyList<CandleData>>();
        foreach (var symbol in symbols)
        {
            if (cancellationToken.IsCancellationRequested) break;
            allTickerData[symbol] = await marketDataProvider.GetTickersDataAsync(symbol, TimeFrame.D1);
            // Yield to allow other DB consumers (Chart Load, PortfolioSummary) to acquire the lock
            await Task.Yield();
        }

        // One reference date for every symbol, taken from the stored data (not from the clock): the newest bar date over all symbols.
        // No stored bar at all -> MinValue; GetStartPriceFromData then returns 0 for every symbol.
        var referenceDate = DateTime.MinValue;
        foreach (var data in allTickerData.Values)
        {
            if (data is null || data.Count == 0) continue; // a provider answering null means "no data", as GetStartPriceFromData treats it
            var lastBarDate = data[data.Count - 1].Timestamp.Date;
            if (lastBarDate > referenceDate) referenceDate = lastBarDate;
        }

        // Second pass: Compute entries from pre-fetched data (no further DB access needed)
        foreach (var symbol in symbols)
        {
            if (cancellationToken.IsCancellationRequested) break;

            var pos = portfolio.Positions[symbol];
            if (!latestPrices.TryGetValue(symbol, out var endPrice)) continue;

            var metadata = await marketDataProvider.GetMetadataAsync(symbol);
            var startPrice = GetStartPriceFromData(allTickerData.GetValueOrDefault(symbol), period, referenceDate);

            float ret = 0;
            if (startPrice > 0)
            {
                ret = (float)((endPrice - startPrice) / startPrice);
            }
            else
            {
                ret = float.NaN;
            }

            float weight = totalValue > 0 ? (float)(posValues[symbol] / totalValue) : 0;

            entries.Add(new HeatmapEntry(
                Ticker: symbol,
                Region: string.IsNullOrEmpty(metadata.Region) ? StockAnalyzer.Core.Constants.LayoutConstants.CategoryUnknown : metadata.Region,
                Sector: string.IsNullOrEmpty(metadata.Sector) ? StockAnalyzer.Core.Constants.LayoutConstants.CategoryUnknown : metadata.Sector,
                Return: ret,
                Weight: weight
            ));
        }

        return entries;
    }

    /// <summary>
    /// Computes the start price from pre-fetched candle data. Pure in-memory computation, no DB access.
    /// <paramref name="referenceDate"/> is the date of the newest stored bar (decided by the caller), never the current clock.
    /// </summary>
    private static decimal GetStartPriceFromData(IReadOnlyList<CandleData>? data, PerformancePeriod period, DateTime referenceDate)
    {
        if (data == null || data.Count == 0) return 0;

        int index = -1;
        switch (period)
        {
            case PerformancePeriod.OneDay:
                // Previous trading day's close
                index = data.Count - 2;
                break;
            case PerformancePeriod.FiveDays:
                // 5 trading days ago close
                index = data.Count - 6;
                break;
            case PerformancePeriod.MonthToDate:
                // Close of the newest bar strictly before the first day of the month; no such bar -> start price 0.
                var firstOfMonth = new DateTime(referenceDate.Year, referenceDate.Month, 1);
                index = FindNearestIndex(data, firstOfMonth) - 1;
                if (index < 0) return 0;
                break;
            case PerformancePeriod.YearToDate:
                // Close of the newest bar strictly before 1 January; no such bar -> start price 0.
                var firstOfYear = new DateTime(referenceDate.Year, 1, 1);
                index = FindNearestIndex(data, firstOfYear) - 1;
                if (index < 0) return 0;
                break;
            case PerformancePeriod.OneYear:
                // Close of the newest bar strictly before the same day one year earlier; no such bar -> start price 0.
                var yearAgo = referenceDate.AddYears(-1);
                index = FindNearestIndex(data, yearAgo) - 1;
                if (index < 0) return 0;
                break;
        }

        // OneDay / FiveDays with a series shorter than 2 / 6 bars use the first bar.
        if (index < 0) index = 0;
        if (index >= data.Count) return 0;

        return data[index].Close;
    }

    private static int FindNearestIndex(IReadOnlyList<CandleData> data, DateTime target)
    {
        for (int i = 0; i < data.Count; i++)
        {
            if (data[i].Timestamp >= target) return i;
        }
        return data.Count;
    }

    private static IReadOnlyList<AllocationEntry> ApplyLrm(IEnumerable<(string Category, decimal Value)> rawEntries, decimal totalValue)
    {
        if (totalValue <= 0) return Array.Empty<AllocationEntry>();

        // Target 100.00% as 10000 units
        const int targetUnits = 10000;

        var temp = rawEntries.Select(e =>
        {
            decimal exactUnits = (e.Value / totalValue) * targetUnits;
            int floorUnits = (int)Math.Floor(exactUnits);
            decimal remainder = exactUnits - floorUnits;
            return new { Category = e.Category, Value = e.Value, Units = floorUnits, Remainder = remainder };
        }).OrderByDescending(x => x.Remainder).ToList();

        int currentSum = temp.Sum(x => x.Units);
        int deficit = targetUnits - currentSum;

        // Distribute deficit to highest remainders
        var finalized = new List<AllocationEntry>(temp.Count);
        for (int i = 0; i < temp.Count; i++)
        {
            int units = temp[i].Units;
            if (i < deficit) units++;

            finalized.Add(new AllocationEntry(temp[i].Category, temp[i].Value, units / 100m));
        }

        // Return in original order (or sorted by market value) - let's sort by market value for better UX
        return finalized.OrderByDescending(a => a.MarketValue).ToList();
    }

    public ValueTask<Portfolio> LoadPortfolioAsync(CancellationToken ct = default)
    {
        return _portfolioRepository.LoadPortfolioAsync(ct);
    }

    public ValueTask SavePortfolioAsync(Portfolio portfolio, CancellationToken ct = default)
    {
        return _portfolioRepository.SavePortfolioAsync(portfolio, ct);
    }
}
