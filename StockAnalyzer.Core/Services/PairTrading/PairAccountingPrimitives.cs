#nullable enable

using System;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Pure decimal accounting primitives extracted from <see cref="PairBacktestEngine"/>.
/// Uses checked arithmetic and preserves exact Phase 1 operation order.
/// </summary>
internal static class PairAccountingPrimitives
{
    private const decimal DefaultBorrowDayCountDenominator = 252m;

    /// <summary>
    /// Computes the fixed committed capital base for the selected mode.
    /// </summary>
    internal static decimal ComputeCapitalBase(decimal allocatedGrossCapital, PairCapitalBaseMode mode)
    {
        if (allocatedGrossCapital <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(allocatedGrossCapital),
                allocatedGrossCapital,
                "Allocated gross capital must be strictly positive.");
        }

        return mode switch
        {
            PairCapitalBaseMode.GrossNotional => allocatedGrossCapital,
            PairCapitalBaseMode.SingleLeg => allocatedGrossCapital / 2m,
            PairCapitalBaseMode.Margin30Percent => checked(allocatedGrossCapital * 0.30m),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported capital base mode."),
        };
    }

    /// <summary>
    /// Computes net ex-dividend-date cashflow for an open pair position held across the prior close.
    /// Applies dividend withholding symmetrically to both long and short legs when factor != 1.0.
    /// </summary>
    internal static decimal ComputeDailyDividends(
        PairPositionSide side,
        int sharesY,
        int sharesX,
        decimal rawDividendY,
        decimal rawDividendX,
        decimal dividendWithholdingFactor = PairTradingDefaults.DefaultDividendWithholdingFactor)
    {
        PairTradingDefaults.ValidateDividendWithholdingFactor(dividendWithholdingFactor);

        int signY = side switch
        {
            PairPositionSide.Flat => 0,
            PairPositionSide.LongYShortX => 1,
            PairPositionSide.ShortYLongX => -1,
            _ => throw new ArgumentOutOfRangeException(nameof(side), side, "Unsupported pair position side."),
        };

        if (signY == 0)
        {
            return 0m;
        }

        int signX = -signY;

        checked
        {
            decimal legY = signY * sharesY * rawDividendY;
            decimal legX = signX * sharesX * rawDividendX;

            if (dividendWithholdingFactor != 1m)
            {
                legY *= dividendWithholdingFactor;
                legX *= dividendWithholdingFactor;
            }

            return legY + legX;
        }
    }

    /// <summary>
    /// Computes short borrow cost for a single short notional exposure using multiply-before-divide decimal arithmetic.
    /// Reusable by both pair-level backtests and ex-post netting diagnostics.
    /// </summary>
    internal static decimal ComputeShortBorrowCost(
        decimal shortNotionalClose,
        decimal annualBorrowRate,
        decimal dayCountDenominator = DefaultBorrowDayCountDenominator,
        int elapsedDays = 1)
    {
        if (dayCountDenominator <= 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dayCountDenominator),
                dayCountDenominator,
                "Borrow day-count denominator must be strictly positive.");
        }

        if (annualBorrowRate < 0m)
        {
            throw new ArgumentOutOfRangeException(
                nameof(annualBorrowRate),
                annualBorrowRate,
                "Annual borrow rate must be non-negative.");
        }

        if (elapsedDays <= 0 || shortNotionalClose <= 0m)
        {
            return 0m;
        }

        checked
        {
            return elapsedDays == 1
                ? shortNotionalClose * annualBorrowRate / dayCountDenominator
                : shortNotionalClose * annualBorrowRate * elapsedDays / dayCountDenominator;
        }
    }

    /// <summary>
    /// Computes daily short-leg borrow cost for a pair position by delegating to <see cref="ComputeShortBorrowCost"/>.
    /// </summary>
    internal static decimal ComputeDailyBorrowCost(
        PairPositionSide side,
        int sharesY,
        int sharesX,
        decimal evalCloseY,
        decimal evalCloseX,
        decimal annualBorrowRate,
        decimal dayCountDenominator = DefaultBorrowDayCountDenominator,
        int elapsedDays = 1)
    {
        decimal shortNotionalClose = side switch
        {
            PairPositionSide.Flat => 0m,
            PairPositionSide.LongYShortX => checked(sharesX * evalCloseX),
            PairPositionSide.ShortYLongX => checked(sharesY * evalCloseY),
            _ => throw new ArgumentOutOfRangeException(nameof(side), side, "Unsupported pair position side."),
        };

        return ComputeShortBorrowCost(
            shortNotionalClose,
            annualBorrowRate,
            dayCountDenominator,
            elapsedDays);
    }

    /// <summary>
    /// Computes combined gross traded notional across both pair legs.
    /// </summary>
    internal static decimal ComputeLegNotional(
        int sharesY,
        decimal priceY,
        int sharesX,
        decimal priceX)
    {
        return checked(sharesY * priceY + sharesX * priceX);
    }

    /// <summary>
    /// Computes one-way transaction cost from gross leg notional and cost rate.
    /// </summary>
    internal static decimal ComputeTransactionCost(decimal notional, decimal oneWayCostRate)
    {
        return checked(notional * oneWayCostRate);
    }

    /// <summary>
    /// Computes mark-to-market unrealized price PnL for an open pair position.
    /// </summary>
    internal static decimal ComputeUnrealizedPricePnl(
        PairPositionSide side,
        int sharesY,
        int sharesX,
        decimal entryPriceY,
        decimal entryPriceX,
        decimal evalCloseY,
        decimal evalCloseX)
    {
        int signY = side switch
        {
            PairPositionSide.Flat => 0,
            PairPositionSide.LongYShortX => 1,
            PairPositionSide.ShortYLongX => -1,
            _ => throw new ArgumentOutOfRangeException(nameof(side), side, "Unsupported pair position side."),
        };

        if (signY == 0)
        {
            return 0m;
        }

        int signX = -signY;

        return checked(
            signY * sharesY * (evalCloseY - entryPriceY)
            + signX * sharesX * (evalCloseX - entryPriceX));
    }

    /// <summary>
    /// Closes an open pair position and constructs the settled trade record.
    /// </summary>
    internal static PairTradeRecord ClosePosition(
        int tradeNumber,
        PairRuntimeOrthogonalState state,
        decimal entryPriceY,
        decimal entryPriceX,
        decimal entryTransactionCost,
        decimal exitPriceY,
        decimal exitPriceX,
        DateOnly exitDate,
        decimal oneWayCostRate,
        string exitReason,
        out decimal exitNotional)
    {
        if (state.PositionSide == PairPositionSide.Flat)
        {
            throw new ArgumentException("Cannot close a flat position.", nameof(state));
        }

        checked
        {
            decimal pricePnl = ComputeUnrealizedPricePnl(
                state.PositionSide,
                state.SharesY,
                state.SharesX,
                entryPriceY,
                entryPriceX,
                exitPriceY,
                exitPriceX);
            decimal grossPnl = pricePnl + state.CumulativeNetDividends;

            exitNotional = ComputeLegNotional(state.SharesY, exitPriceY, state.SharesX, exitPriceX);
            decimal exitTransactionCost = ComputeTransactionCost(exitNotional, oneWayCostRate);
            decimal totalTransactionCosts = entryTransactionCost + exitTransactionCost;
            decimal netPnl = grossPnl - totalTransactionCosts - state.CumulativeBorrowCost;

            return new PairTradeRecord(
                TradeNumber: tradeNumber,
                Side: state.PositionSide,
                EntryDate: state.EntryDate ?? exitDate,
                ExitDate: exitDate,
                HoldingTradingDays: Math.Max(1, state.HoldingTradingDays),
                SharesY: state.SharesY,
                SharesX: state.SharesX,
                EntryPriceY: entryPriceY,
                EntryPriceX: entryPriceX,
                ExitPriceY: exitPriceY,
                ExitPriceX: exitPriceX,
                GrossPnl: grossPnl,
                TransactionCosts: totalTransactionCosts,
                BorrowCosts: state.CumulativeBorrowCost,
                NetDividends: state.CumulativeNetDividends,
                NetPnl: netPnl,
                ExitReason: exitReason);
        }
    }
}
