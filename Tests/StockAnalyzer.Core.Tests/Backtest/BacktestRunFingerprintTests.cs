#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Backtest.Verification;
using Xunit;

namespace StockAnalyzer.Core.Tests.Backtest;

/// <summary>
/// T6 (A1 (Run fingerprint), owner decision G5): the additive, versioned canonical run fingerprint. Two runs share a fingerprint only
/// when every input, configuration and strategy setting, the full ordered output, the status and the diagnostic are identical. The legacy ReproducibilityHash is untouched.
/// Distinctness is checked on the exact preimage bytes as well as on the digest.
/// </summary>
public class BacktestRunFingerprintTests
{
    // Closes chosen so "Close > SMA(3)" opens a Long at bar 3 (fills bar 4), "Close < SMA(3)" closes it at bar 5 (fills bar 6) and the next entry is left open.
    private static readonly decimal[] Closes = { 100m, 100m, 100m, 110m, 112m, 90m, 88m, 100m, 110m, 95m };

    private static ImmutableArray<CandleData> Bars()
    {
        var bars = new List<CandleData>();
        for (int i = 0; i < Closes.Length; i++)
        {
            decimal open = i == 0 ? Closes[0] : Closes[i - 1];
            bars.Add(SyntheticBars.Bar(i, open, Math.Max(open, Closes[i]) + 1m, Math.Min(open, Closes[i]) - 1m, Closes[i]));
        }
        return bars.ToImmutableArray();
    }

    /// <summary>A built-in strategy, so its fingerprint is available (a custom strategy has none - see the dedicated test).</summary>
    private static ConditionBasedBacktestStrategy Strategy() => VerificationHarness.SmaTrendStrategy(3);

    private static BacktestConfiguration Config() => VerificationHarness.MakeConfig(initialCapital: 1000m, sizingParameter: 3m);

    private sealed record Run(BacktestRunFingerprint Fingerprint, byte[] Preimage, BacktestResult Result);

    /// <summary>Freeze, run (the real engine), seal: the intended sequence. Only conditions/entries the built-in manifest supports.</summary>
    private static Run Execute(BacktestInput input, BacktestConfiguration config, IBacktestStrategy strategy)
    {
        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(input, config, strategy);
        BacktestResult result = VerificationHarness.CreateEngine().Run(input, config, strategy);
        return new Run(frozen.Seal(result), frozen.EncodePreimage(result, null) ?? Array.Empty<byte>(), result);
    }

    private static Run Execute(ImmutableArray<CandleData> bars, BacktestConfiguration? config = null, IBacktestStrategy? strategy = null)
        => Execute(VerificationHarness.MakeInput(bars), config ?? Config(), strategy ?? Strategy());

    private static void AssertDiffers(Run baseline, Run variant, string what)
    {
        Assert.False(baseline.Preimage.AsSpan().SequenceEqual(variant.Preimage), $"preimage unchanged: {what}");
        Assert.NotEqual(baseline.Fingerprint, variant.Fingerprint);
    }

    [Fact]
    public void EqualExactInputs_GiveTheSameFingerprintAndPreimage()
    {
        Run a = Execute(Bars());
        Run b = Execute(Bars());

        Assert.True(a.Fingerprint.IsAvailable);
        Assert.Equal(a.Fingerprint, b.Fingerprint);
        Assert.Equal(a.Fingerprint.ToHexString(), b.Fingerprint.ToHexString());
        Assert.True(a.Preimage.AsSpan().SequenceEqual(b.Preimage));
        Assert.Equal(2, a.Fingerprint.SchemaVersion);
        Assert.Equal(BacktestExecutionSemantics.Version, a.Fingerprint.ExecutionSemanticsVersion);
    }

    [Fact]
    public void PreimageStartsWithTheDomainTagSchemaVersionAndExecutionSemanticsVersion()
    {
        byte[] preimage = Execute(Bars()).Preimage;

        using var stream = new System.IO.MemoryStream(preimage);
        using var reader = new System.IO.BinaryReader(stream);
        Assert.True(reader.ReadBoolean());
        int tagLength = reader.ReadInt32();
        Assert.Equal("StockAnalyzer.Core.Backtest.RunFingerprint", System.Text.Encoding.UTF8.GetString(reader.ReadBytes(tagLength)));
        Assert.Equal(BacktestRunFingerprintBuilder.SchemaVersion, reader.ReadInt32());
        Assert.Equal(BacktestExecutionSemantics.Version, reader.ReadInt32());
    }

    [Fact]
    public void EveryBarField_IsPartOfTheIdentity()
    {
        Run baseline = Execute(Bars());

        foreach ((string what, Func<CandleData, CandleData> change) in new (string, Func<CandleData, CandleData>)[]
                 {
                     ("open", b => b with { Open = b.Open + 0.01m }),
                     ("high", b => b with { High = b.High + 0.01m }),
                     ("low", b => b with { Low = b.Low - 0.01m }),
                     ("close", b => b with { Close = b.Close - 0.01m }),
                     ("volume", b => b with { Volume = b.Volume + 1 }),
                     ("timestamp", b => b with { Timestamp = b.Timestamp.AddHours(1) }),
                 })
        {
            // The last bar only: no order interacts with it, so the change is confined to the frozen input (plus, for the timestamp, its equity point).
            ImmutableArray<CandleData> bars = Bars();
            bars = bars.SetItem(bars.Length - 1, change(bars[^1]));
            AssertDiffers(baseline, Execute(bars), what);
        }
    }

    [Fact]
    public void EveryInputAndConfigurationField_IsPartOfTheIdentity()
    {
        Run baseline = Execute(Bars());
        ImmutableArray<CandleData> bars = Bars();
        BacktestInput Input(string? symbol = null, TimeFrame? frame = null, DateTime? start = null, DateTime? end = null, int history = 0, int trading = 0)
            => new(bars, symbol ?? "TEST", frame ?? TimeFrame.D1, BacktestInput.CurrentDataVersion,
                start ?? SyntheticBars.Start, end ?? SyntheticBars.Start.AddDays(bars.Length + 1), history, trading);

        AssertDiffers(baseline, Execute(Input(symbol: "OTHER"), Config(), Strategy()), "symbol");
        AssertDiffers(baseline, Execute(Input(frame: TimeFrame.W1), Config(), Strategy()), "frame");
        AssertDiffers(baseline, Execute(Input(start: SyntheticBars.Start.AddDays(1)), Config(), Strategy()), "evaluation start");
        AssertDiffers(baseline, Execute(Input(end: SyntheticBars.Start.AddDays(99)), Config(), Strategy()), "evaluation end");
        AssertDiffers(baseline, Execute(Input(history: 1, trading: 1), Config(), Strategy()), "history/trading start");

        foreach ((string what, BacktestConfiguration config) in new (string, BacktestConfiguration)[]
                 {
                     ("initial capital", new() { InitialCapital = 2000m, SizingModel = PositionSizingModel.FixedQuantity, SizingParameter = 3m, InitialMarginRatio = 1m, MaintenanceMarginRatio = 0.5m }),
                     ("commission flat", Cfg(c => c with { CommissionFlat = 1m })),
                     ("commission per unit", Cfg(c => c with { CommissionPerUnit = 0.1m })),
                     ("slippage", Cfg(c => c with { SlippageRatio = 0.001m })),
                     ("trading days", Cfg(c => c with { TradingDaysPerYear = 365 })),
                     ("sizing model", new() { InitialCapital = 1000m, SizingModel = PositionSizingModel.PercentOfEquity, SizingParameter = 0.1m, InitialMarginRatio = 1m, MaintenanceMarginRatio = 0.5m }),
                     ("sizing parameter", Cfg(c => c with { SizingParameter = 4m })),
                     ("initial margin", Cfg(c => c with { InitialMarginRatio = 0.9m })),
                     ("maintenance margin", Cfg(c => c with { MaintenanceMarginRatio = 0.4m })),
                     ("liquidation penalty", Cfg(c => c with { LiquidationPenaltyRatio = 0.01m })),
                 })
        {
            AssertDiffers(baseline, Execute(Input(), config, Strategy()), what);
        }
    }

    /// <summary>
    /// SchemaVersion 2 encodes every <see cref="BacktestConfiguration"/> property. These are the ten that SchemaVersion 1 left out
    /// (ExecutionModel and the nine mode/limit properties added by TASK-BT-01..06); each one must change the preimage and the digest.
    /// </summary>
    [Fact]
    public void EveryRemainingConfigurationProperty_IsPartOfTheIdentity()
    {
        Run baseline = Execute(Bars());

        foreach ((string what, BacktestConfiguration config) in new (string, BacktestConfiguration)[]
                 {
                     ("execution model", CfgExtended(executionModel: ExecutionModel.YFinanceApproximate)),
                     ("short borrow annual rate", CfgExtended(shortBorrowAnnualRate: 0.02m)),
                     ("borrow fee basis mode", CfgExtended(borrowFeeBasisMode: BorrowFeeBasisMode.MarkToMarketDaily)),
                     ("volume constraint mode", CfgExtended(volumeConstraintMode: VolumeConstraintMode.ClampAndCancelRemainder)),
                     ("max volume participation ratio", CfgExtended(maxVolumeParticipationRatio: 0.5m)),
                     ("corporate action handling mode", CfgExtended(corporateActionHandlingMode: CorporateActionHandlingMode.AutoAdjustHistorical)),
                     ("price path conflict mode", CfgExtended(pricePathConflictMode: PricePathConflictMode.CanonicalOHLC)),
                     ("margin liquidation deficit mode", CfgExtended(marginLiquidationDeficitMode: MarginLiquidationDeficitMode.AllowNegativeEquity)),
                     ("price limit fill mode", CfgExtended(priceLimitFillMode: PriceLimitFillMode.RejectIfAtLimitPrice)),
                     ("intrabar path mode", CfgExtended(intrabarPathMode: IntrabarPathMode.CanonicalOHLC)),
                 })
        {
            AssertDiffers(baseline, Execute(Bars(), config), what);
        }
    }

    /// <summary>
    /// Guard against the drift that left ten properties out of SchemaVersion 1: a new <see cref="BacktestConfiguration"/> property fails
    /// this test until the fingerprint layout (and a variant in the identity tests above) covers it.
    /// </summary>
    [Fact]
    public void EveryBacktestConfigurationProperty_IsListedAsFingerprintCovered()
    {
        string[] covered =
        {
            nameof(BacktestConfiguration.ExecutionModel),
            nameof(BacktestConfiguration.InitialCapital),
            nameof(BacktestConfiguration.CommissionFlat),
            nameof(BacktestConfiguration.CommissionPerUnit),
            nameof(BacktestConfiguration.SlippageRatio),
            nameof(BacktestConfiguration.TradingDaysPerYear),
            nameof(BacktestConfiguration.SizingModel),
            nameof(BacktestConfiguration.SizingParameter),
            nameof(BacktestConfiguration.InitialMarginRatio),
            nameof(BacktestConfiguration.MaintenanceMarginRatio),
            nameof(BacktestConfiguration.LiquidationPenaltyRatio),
            nameof(BacktestConfiguration.ShortBorrowAnnualRate),
            nameof(BacktestConfiguration.BorrowFeeBasisMode),
            nameof(BacktestConfiguration.VolumeConstraintMode),
            nameof(BacktestConfiguration.MaxVolumeParticipationRatio),
            nameof(BacktestConfiguration.CorporateActionHandlingMode),
            nameof(BacktestConfiguration.PricePathConflictMode),
            nameof(BacktestConfiguration.MarginLiquidationDeficitMode),
            nameof(BacktestConfiguration.PriceLimitFillMode),
            nameof(BacktestConfiguration.IntrabarPathMode),
        };

        string[] actual = typeof(BacktestConfiguration)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(p => p.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(covered.OrderBy(n => n, StringComparer.Ordinal).ToArray(), actual);
    }

    /// <summary>The base <see cref="Config"/> values with the given extended properties overridden; an omitted argument keeps the library default.</summary>
    private static BacktestConfiguration CfgExtended(
        ExecutionModel? executionModel = null,
        decimal? shortBorrowAnnualRate = null,
        BorrowFeeBasisMode? borrowFeeBasisMode = null,
        VolumeConstraintMode? volumeConstraintMode = null,
        decimal? maxVolumeParticipationRatio = null,
        CorporateActionHandlingMode? corporateActionHandlingMode = null,
        PricePathConflictMode? pricePathConflictMode = null,
        MarginLiquidationDeficitMode? marginLiquidationDeficitMode = null,
        PriceLimitFillMode? priceLimitFillMode = null,
        IntrabarPathMode? intrabarPathMode = null)
    {
        BacktestConfiguration b = Config();
        return new BacktestConfiguration
        {
            InitialCapital = b.InitialCapital,
            CommissionFlat = b.CommissionFlat,
            CommissionPerUnit = b.CommissionPerUnit,
            SlippageRatio = b.SlippageRatio,
            TradingDaysPerYear = b.TradingDaysPerYear,
            SizingModel = b.SizingModel,
            SizingParameter = b.SizingParameter,
            InitialMarginRatio = b.InitialMarginRatio,
            MaintenanceMarginRatio = b.MaintenanceMarginRatio,
            LiquidationPenaltyRatio = b.LiquidationPenaltyRatio,
            ExecutionModel = executionModel ?? b.ExecutionModel,
            ShortBorrowAnnualRate = shortBorrowAnnualRate ?? b.ShortBorrowAnnualRate,
            BorrowFeeBasisMode = borrowFeeBasisMode ?? b.BorrowFeeBasisMode,
            VolumeConstraintMode = volumeConstraintMode ?? b.VolumeConstraintMode,
            MaxVolumeParticipationRatio = maxVolumeParticipationRatio ?? b.MaxVolumeParticipationRatio,
            CorporateActionHandlingMode = corporateActionHandlingMode ?? b.CorporateActionHandlingMode,
            PricePathConflictMode = pricePathConflictMode ?? b.PricePathConflictMode,
            MarginLiquidationDeficitMode = marginLiquidationDeficitMode ?? b.MarginLiquidationDeficitMode,
            PriceLimitFillMode = priceLimitFillMode ?? b.PriceLimitFillMode,
            IntrabarPathMode = intrabarPathMode ?? b.IntrabarPathMode,
        };
    }

    /// <summary>The configuration type is immutable (init-only), so a variant is a re-creation with one field changed.</summary>
    private static BacktestConfiguration Cfg(Func<ConfigFields, ConfigFields> change)
    {
        ConfigFields fields = change(ConfigFields.From(Config()));
        return new BacktestConfiguration
        {
            InitialCapital = fields.InitialCapital,
            CommissionFlat = fields.CommissionFlat,
            CommissionPerUnit = fields.CommissionPerUnit,
            SlippageRatio = fields.SlippageRatio,
            TradingDaysPerYear = fields.TradingDaysPerYear,
            SizingModel = fields.SizingModel,
            SizingParameter = fields.SizingParameter,
            InitialMarginRatio = fields.InitialMarginRatio,
            MaintenanceMarginRatio = fields.MaintenanceMarginRatio,
            LiquidationPenaltyRatio = fields.LiquidationPenaltyRatio,
        };
    }

    private sealed record ConfigFields(decimal InitialCapital, decimal CommissionFlat, decimal CommissionPerUnit, decimal SlippageRatio, int TradingDaysPerYear,
        PositionSizingModel SizingModel, decimal SizingParameter, decimal InitialMarginRatio, decimal MaintenanceMarginRatio, decimal LiquidationPenaltyRatio)
    {
        public static ConfigFields From(BacktestConfiguration c) => new(c.InitialCapital, c.CommissionFlat, c.CommissionPerUnit, c.SlippageRatio, c.TradingDaysPerYear,
            c.SizingModel, c.SizingParameter, c.InitialMarginRatio, c.MaintenanceMarginRatio, c.LiquidationPenaltyRatio);
    }

    [Fact]
    public void DecimalScale_IsPartOfTheEncoding_NoSemanticNormalizationIsClaimed()
    {
        Run scaleOne = Execute(Bars(), Cfg(c => c with { InitialCapital = 1000.0m }));
        Run scaleTwo = Execute(Bars(), Cfg(c => c with { InitialCapital = 1000.00m }));

        AssertDiffers(scaleOne, scaleTwo, "decimal scale");
    }

    [Fact]
    public void EveryOutputField_IsPartOfTheIdentity()
    {
        // A richer run: a rejected order (Short entry while a Long is held is a reversal, so use a StopLimit + GTD that expires) to populate most fields.
        Run baseline = Execute(Bars());
        BacktestResult result = baseline.Result;
        Assert.NotEmpty(result.Orders);
        Assert.NotEmpty(result.Fills);
        Assert.NotEmpty(result.Trades);
        Assert.NotEmpty(result.Signals);

        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(VerificationHarness.MakeInput(Bars()), Config(), Strategy());
        byte[] Preimage(BacktestResult r, BacktestRunDiagnostic? d = null) => frozen.EncodePreimage(r, d)!;
        byte[] basePreimage = Preimage(result);

        BacktestResult With(
            Func<BacktestOrder, BacktestOrder>? order = null, Func<BacktestFill, BacktestFill>? fill = null, Func<BacktestTrade, BacktestTrade>? trade = null,
            Func<EquityPoint, EquityPoint>? point = null, Func<BacktestSignal, BacktestSignal>? signal = null, RunStatus? status = null, bool? insufficient = null)
            => new(
                order is null ? result.Orders : result.Orders.SetItem(0, order(result.Orders[0])),
                fill is null ? result.Fills : result.Fills.SetItem(0, fill(result.Fills[0])),
                trade is null ? result.Trades : result.Trades.SetItem(0, trade(result.Trades[0])),
                point is null ? result.EquityPoints : result.EquityPoints.SetItem(0, point(result.EquityPoints[0])),
                signal is null ? result.Signals : result.Signals.SetItem(0, signal(result.Signals[0])),
                result.Configuration, status ?? result.Status, result.StrategyName, result.ReproducibilityHash, insufficient ?? result.IsInsufficientData);

        var variants = new (string What, BacktestResult Result)[]
        {
            ("order id", With(order: o => o with { OrderId = o.OrderId + 100 })),
            ("order side", With(order: o => o with { Side = OrderSide.Sell })),
            ("order type", With(order: o => o with { Type = OrderType.Limit })),
            ("order quantity", With(order: o => o with { Quantity = o.Quantity + 1 })),
            ("order limit", With(order: o => o with { LimitPrice = 1m })),
            ("order stop", With(order: o => o with { StopPrice = 1m })),
            ("order status", With(order: o => o with { Status = OrderStatus.Cancelled })),
            ("order TIF kind", With(order: o => o with { TimeInForce = new TimeInForce(false, 3) })),
            ("order TIF expiry", With(order: o => o with { TimeInForce = new TimeInForce(true, 7) })),
            ("order submitted bar", With(order: o => o with { SubmittedBar = o.SubmittedBar + 1 })),
            ("order earliest fill bar", With(order: o => o with { EarliestFillBar = o.EarliestFillBar + 1 })),
            ("order stop activated", With(order: o => o with { StopActivated = !o.StopActivated })),
            ("order expired reason", With(order: o => o with { ExpiredReason = ExpiredReason.Insolvency })),
            ("order rejected reason", With(order: o => o with { RejectedReason = RejectedReason.InvalidQuantity })),
            ("fill id", With(fill: f => f with { FillId = f.FillId + 100 })),
            ("fill order id", With(fill: f => f with { OrderId = f.OrderId + 100 })),
            ("fill bar", With(fill: f => f with { BarIndex = f.BarIndex + 1 })),
            ("fill time", With(fill: f => f with { FillTime = f.FillTime.AddHours(1) })),
            ("fill side", With(fill: f => f with { Side = OrderSide.Sell })),
            ("fill price", With(fill: f => f with { Price = f.Price + 0.01m })),
            ("fill quantity", With(fill: f => f with { Quantity = f.Quantity + 1 })),
            ("fill commission", With(fill: f => f with { Commission = f.Commission + 0.01m })),
            ("fill slippage amount", With(fill: f => f with { SlippageAmount = f.SlippageAmount + 0.01m })),
            ("trade id", With(trade: t => t with { TradeId = t.TradeId + 100 })),
            ("trade side", With(trade: t => t with { Side = TradeSide.Short })),
            ("trade entry bar", With(trade: t => t with { EntryBar = t.EntryBar + 1 })),
            ("trade entry time", With(trade: t => t with { EntryTime = t.EntryTime.AddHours(1) })),
            ("trade entry price", With(trade: t => t with { EntryPrice = t.EntryPrice + 0.01m })),
            ("trade exit bar", With(trade: t => t with { ExitBar = t.ExitBar + 1 })),
            ("trade exit time", With(trade: t => t with { ExitTime = t.ExitTime.AddHours(1) })),
            ("trade exit price", With(trade: t => t with { ExitPrice = t.ExitPrice + 0.01m })),
            ("trade quantity", With(trade: t => t with { Quantity = t.Quantity + 1 })),
            ("trade gross", With(trade: t => t with { ClosedGross = t.ClosedGross + 0.01m })),
            ("trade net", With(trade: t => t with { ClosedNet = t.ClosedNet + 0.01m })),
            ("trade entry fee", With(trade: t => t with { EntryFee = t.EntryFee + 0.01m })),
            ("trade exit fee", With(trade: t => t with { ExitFee = t.ExitFee + 0.01m })),
            ("trade holding bars", With(trade: t => t with { HoldingBars = t.HoldingBars + 1 })),
            ("trade forced liquidation", With(trade: t => t with { IsForcedLiquidation = !t.IsForcedLiquidation })),
            ("equity bar", With(point: p => p with { BarIndex = p.BarIndex + 1 })),
            ("equity timestamp", With(point: p => p with { Timestamp = p.Timestamp.AddHours(1) })),
            ("equity value", With(point: p => p with { Equity = p.Equity + 0.01m })),
            ("equity cash", With(point: p => p with { Cash = p.Cash + 0.01m })),
            ("equity market value", With(point: p => p with { MarketValue = p.MarketValue + 0.01m })),
            ("equity held margin", With(point: p => p with { HeldMargin = p.HeldMargin + 0.01m })),
            ("signal type", With(signal: s => s with { Type = SignalType.ShortEntry })),
            ("signal bar", With(signal: s => s with { BarIndex = s.BarIndex + 1 })),
            ("signal time", With(signal: s => s with { SignalTime = s.SignalTime.AddHours(1) })),
            ("signal reason", With(signal: s => s with { Reason = s.Reason + "x" })),
            ("status", With(status: RunStatus.Insolvent)),
            ("insufficient data flag", With(insufficient: true)),
            // The strategy name is deliberately not varied here: a result of another strategy is rejected before encoding (see SealingAResultOfADifferentStrategy_IsRejected).
        };

        foreach ((string what, BacktestResult variant) in variants)
        {
            Assert.False(basePreimage.AsSpan().SequenceEqual(Preimage(variant)), $"preimage unchanged: {what}");
        }

        // Adding or removing an element changes the counts and therefore the encoding.
        BacktestResult fewerFills = new(result.Orders, result.Fills.RemoveAt(0), result.Trades, result.EquityPoints, result.Signals, result.Configuration, result.Status, result.StrategyName, result.ReproducibilityHash, result.IsInsufficientData);
        Assert.False(basePreimage.AsSpan().SequenceEqual(Preimage(fewerFills)));
    }

    [Fact]
    public void Diagnostic_IsPartOfTheIdentity_ButItsDisplayMessageIsNot()
    {
        Run baseline = Execute(Bars());
        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(VerificationHarness.MakeInput(Bars()), Config(), Strategy());

        var diagnostic = new BacktestRunDiagnostic(BacktestDiagnosticCode.ArithmeticOverflow, BacktestRunPhase.Bar, 3, BacktestArithmeticOperation.MarkToMarket, "message one");
        byte[] none = frozen.EncodePreimage(baseline.Result, null)!;
        byte[] withDiagnostic = frozen.EncodePreimage(baseline.Result, diagnostic)!;
        byte[] otherMessage = frozen.EncodePreimage(baseline.Result, diagnostic with { Message = "message two" })!;

        Assert.False(none.AsSpan().SequenceEqual(withDiagnostic));
        Assert.True(withDiagnostic.AsSpan().SequenceEqual(otherMessage));
        foreach (BacktestRunDiagnostic changed in new[]
                 {
                     diagnostic with { Phase = BacktestRunPhase.Preparation, BarIndex = null },
                     diagnostic with { BarIndex = 4 },
                     diagnostic with { Operation = BacktestArithmeticOperation.ExitAccounting },
                 })
        {
            Assert.False(withDiagnostic.AsSpan().SequenceEqual(frozen.EncodePreimage(baseline.Result, changed)!));
        }
    }

    [Fact]
    public void StrategySettings_ArePartOfTheIdentity_IncludingConditionOrderAndRiskManagement()
    {
        ImmutableArray<CandleData> bars = Enumerable.Range(0, 30)
            .Select(i => SyntheticBars.Bar(i, 100m + i % 5, 103m + i % 5, 98m, 100m + (i * 7 % 5)))
            .ToImmutableArray();

        Run period3 = Execute(bars, strategy: VerificationHarness.SmaTrendStrategy(3));
        Run period3Again = Execute(bars, strategy: VerificationHarness.SmaTrendStrategy(3));
        Run period5 = Execute(bars, strategy: VerificationHarness.SmaTrendStrategy(5));
        Run withRisk = Execute(bars, strategy: new ConditionBasedBacktestStrategy(Entries(3), new BacktestRiskManagementSettings { StopLossPercent = 0.05m }));
        Run withOtherRisk = Execute(bars, strategy: new ConditionBasedBacktestStrategy(Entries(3), new BacktestRiskManagementSettings { StopLossPercent = 0.06m }));
        Run reordered = Execute(bars, strategy: new ConditionBasedBacktestStrategy(Entries(3).Reverse().ToArray()));

        Assert.True(period3.Fingerprint.IsAvailable);
        Assert.Equal(period3.Fingerprint, period3Again.Fingerprint);
        AssertDiffers(period3, period5, "indicator parameter");
        AssertDiffers(period3, withRisk, "risk management");
        AssertDiffers(withRisk, withOtherRisk, "risk management value");
        AssertDiffers(period3, reordered, "condition order");
    }

    private static BacktestConditionEntry[] Entries(int period)
    {
        BacktestConditionSide Close() => new() { IndicatorType = IndicatorType.Price, PriceSource = PriceType.Close };
        BacktestConditionSide Sma() => new() { IndicatorType = IndicatorType.SMA, Parameters = new CoreSmaParameter { Period = period } };
        return new[]
        {
            new BacktestConditionEntry { Left = Close(), Operator = ComparisonOperator.GreaterThan, TargetMode = RightHandTargetMode.Indicator, Right = Sma(), Role = BacktestConditionRole.EntryOnly, Position = TradeSide.Long },
            new BacktestConditionEntry { Left = Close(), Operator = ComparisonOperator.LessThan, TargetMode = RightHandTargetMode.Indicator, Right = Sma(), Role = BacktestConditionRole.ExitOnly },
        };
    }

    [Fact]
    public void ACustomStrategy_HasNoCompleteFingerprint_AndItsNameIsNeverSubstituted()
    {
        BacktestInput input = VerificationHarness.MakeInput(Bars());
        ScriptedStrategy custom = new(new Dictionary<int, StrategyOrderRequest> { [0] = VerificationHarness.Req(SignalType.LongEntry) });

        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(input, Config(), custom);
        BacktestResult result = VerificationHarness.CreateEngine().Run(input, Config(), custom);
        BacktestRunFingerprint fingerprint = frozen.Seal(result);

        Assert.False(fingerprint.IsAvailable);
        Assert.Contains(typeof(ScriptedStrategy).FullName!, fingerprint.UnavailableReason);
        Assert.Empty(fingerprint.GetHash());
        Assert.Null(frozen.EncodePreimage(result, null));
    }

    [Fact]
    public void ANoOpStrategy_IsIdentifiedByItsRequestedIndicators()
    {
        StrategyIndicatorRequest Request(int period) => new("k", IndicatorType.SMA, new CoreSmaParameter { Period = period });
        ImmutableArray<CandleData> bars = Bars();

        Run a = Execute(bars, strategy: new NoOpBacktestStrategy(new[] { Request(3) }));
        Run same = Execute(bars, strategy: new NoOpBacktestStrategy(new[] { Request(3) }));
        Run other = Execute(bars, strategy: new NoOpBacktestStrategy(new[] { Request(4) }));

        Assert.True(a.Fingerprint.IsAvailable);
        Assert.Equal(a.Fingerprint, same.Fingerprint);
        AssertDiffers(a, other, "requested indicator parameter");
    }

    [Fact]
    public void ANoOpStrategy_ExposesItsRequestsAsData_AndThatIsWhatTheManifestEncodes()
    {
        StrategyIndicatorRequest[] requests = { new("k", IndicatorType.SMA, new CoreSmaParameter { Period = 3 }) };
        var noOp = new NoOpBacktestStrategy(requests);

        Assert.Same(requests, noOp.RequiredIndicators);
        Assert.Same(noOp.RequiredIndicators, noOp.GetRequiredIndicators());
    }

    [Fact]
    public void ForeignFrameMap_IsSortedByFrame_SoInsertionOrderDoesNotMatter()
    {
        ImmutableArray<CandleData> bars = Bars();
        ImmutableArray<CandleData> weekly = ImmutableArray.Create(SyntheticBars.Bar(0, 100m, 101m, 99m, 100m));
        ImmutableArray<CandleData> hourly = ImmutableArray.Create(SyntheticBars.Bar(0, 50m, 51m, 49m, 50m));

        BacktestInput With(params KeyValuePair<TimeFrame, ImmutableArray<CandleData>>[] frames)
            => new(bars, "TEST", TimeFrame.D1, BacktestInput.CurrentDataVersion, SyntheticBars.Start, SyntheticBars.Start.AddDays(9), 0, 0, new Dictionary<TimeFrame, ImmutableArray<CandleData>>(frames));

        var w = new KeyValuePair<TimeFrame, ImmutableArray<CandleData>>(TimeFrame.W1, weekly);
        var h = new KeyValuePair<TimeFrame, ImmutableArray<CandleData>>(TimeFrame.H1, hourly);

        Run forward = Execute(With(w, h), Config(), Strategy());
        Run backward = Execute(With(h, w), Config(), Strategy());
        Run without = Execute(new BacktestInput(bars, "TEST", TimeFrame.D1, BacktestInput.CurrentDataVersion, SyntheticBars.Start, SyntheticBars.Start.AddDays(9), 0, 0), Config(), Strategy());

        Assert.Equal(forward.Fingerprint, backward.Fingerprint);
        AssertDiffers(forward, without, "foreign frames present");
    }

    [Fact]
    public void MutatingTheSourceMapAfterFreeze_CannotChangeTheFrozenIdentity()
    {
        ImmutableArray<CandleData> bars = Bars();
        ImmutableArray<CandleData> weekly = ImmutableArray.Create(SyntheticBars.Bar(0, 100m, 101m, 99m, 100m));
        var map = new Dictionary<TimeFrame, ImmutableArray<CandleData>> { [TimeFrame.W1] = weekly };
        var input = new BacktestInput(bars, "TEST", TimeFrame.D1, BacktestInput.CurrentDataVersion, SyntheticBars.Start, SyntheticBars.Start.AddDays(9), 0, 0, map);

        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(input, Config(), Strategy());
        BacktestResult result = VerificationHarness.CreateEngine().Run(input, Config(), Strategy());
        BacktestRunFingerprint before = frozen.Seal(result);

        map[TimeFrame.H1] = ImmutableArray.Create(SyntheticBars.Bar(0, 1m, 2m, 1m, 1m)); // the caller mutates its own dictionary afterwards

        Assert.Equal(before, frozen.Seal(result));
    }

    [Fact]
    public void EmptyRuns_DifferWhenTheirInputsDiffer_WhileTheLegacyHashCannotTellThemApart()
    {
        BacktestInput Empty(string symbol) => new(ImmutableArray<CandleData>.Empty, symbol, TimeFrame.D1, BacktestInput.CurrentDataVersion, SyntheticBars.Start, SyntheticBars.Start.AddDays(1), 0, 0);

        Run a = Execute(Empty("AAA"), Config(), Strategy());
        Run b = Execute(Empty("BBB"), Config(), Strategy());

        Assert.True(a.Result.IsInsufficientData);
        Assert.Equal(a.Result.ReproducibilityHash, b.Result.ReproducibilityHash); // legacy CreateEmpty is a config-only placeholder: unchanged
        AssertDiffers(a, b, "symbol of an empty run");
    }

    [Fact]
    public void LegacyReproducibilityHash_IsUntouchedBySealing()
    {
        BacktestInput input = VerificationHarness.MakeInput(Bars());
        BacktestResult result = VerificationHarness.CreateEngine().Run(input, Config(), Strategy());
        byte[] legacyBefore = (byte[])result.ReproducibilityHash.Clone();

        _ = BacktestRunFingerprintBuilder.Freeze(input, Config(), Strategy()).Seal(result);

        Assert.Equal(legacyBefore, result.ReproducibilityHash);
        Assert.Equal(32, result.ReproducibilityHash.Length);
    }

    [Fact]
    public void ExposedBytes_AreDefensiveCopies()
    {
        BacktestRunFingerprint fingerprint = Execute(Bars()).Fingerprint;
        byte[] first = fingerprint.GetHash();
        string hexBefore = fingerprint.ToHexString();

        first[0] ^= 0xFF;

        Assert.Equal(hexBefore, fingerprint.ToHexString());
        Assert.NotEqual(first, fingerprint.GetHash());
    }

    [Fact]
    public void ADiagnosedFailedRun_HasItsOwnFingerprint()
    {
        // The entry signalled at bar 3 fills at bar 4's Open 5e28 and 3 * 5e28 overflows the entry notional.
        decimal[] closes = { 100m, 100m, 100m, 110m, 5e28m };
        BacktestInput input = VerificationHarness.MakeInput(closes.Select((close, i) => SyntheticBars.Bar(i, close, close, close, close)).ToImmutableArray());
        ConditionBasedBacktestStrategy strategy = Strategy();

        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(input, Config(), strategy);
        BacktestDiagnosedRun failed = VerificationHarness.CreateEngine().RunWithDiagnostics(input, Config(), strategy);

        Assert.Equal(RunStatus.Failed, failed.Result.Status);
        Assert.NotNull(failed.Diagnostic);
        Assert.False(frozen.EncodePreimage(failed.Result, failed.Diagnostic)!.AsSpan().SequenceEqual(frozen.EncodePreimage(failed.Result, null)!));
        Assert.True(frozen.Seal(failed.Result, failed.Diagnostic).IsAvailable);
    }

    [Fact]
    public void SealingAResultOfADifferentConfiguration_IsRejected_ForTheSealAndThePreimage()
    {
        BacktestInput input = VerificationHarness.MakeInput(Bars());
        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(input, Config(), Strategy());
        BacktestConfiguration other = VerificationHarness.MakeConfig(initialCapital: 2000m, sizingParameter: 3m);
        BacktestResult foreign = VerificationHarness.CreateEngine().Run(input, other, Strategy());

        Assert.Equal("result", Assert.Throws<ArgumentException>(() => frozen.Seal(foreign)).ParamName);
        Assert.Throws<ArgumentException>(() => frozen.EncodePreimage(foreign, null));
    }

    [Fact]
    public void SealingAResultOfADifferentStrategy_IsRejected()
    {
        BacktestInput input = VerificationHarness.MakeInput(Bars());
        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(input, Config(), Strategy());
        BacktestResult foreign = VerificationHarness.CreateEngine().Run(input, Config(), new NoOpBacktestStrategy(Array.Empty<StrategyIndicatorRequest>()));

        Assert.Throws<ArgumentException>(() => frozen.Seal(foreign));
    }

    [Fact]
    public void CompatibilitySeal_CannotRejectSameConfigurationAndStrategyNameFromDifferentBars()
    {
        ImmutableArray<CandleData> frozenBars = Bars();
        ImmutableArray<CandleData> otherBars = frozenBars.SetItem(
            frozenBars.Length - 1,
            frozenBars[^1] with { Close = frozenBars[^1].Close + 1m });
        BacktestConfiguration configuration = Config();
        ConditionBasedBacktestStrategy strategy = Strategy();
        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(
            VerificationHarness.MakeInput(frozenBars),
            configuration,
            strategy);
        BacktestResult foreign = VerificationHarness.CreateEngine().Run(
            VerificationHarness.MakeInput(otherBars),
            configuration,
            strategy);

        Assert.True(frozen.Seal(foreign).IsAvailable);
    }

    [Fact]
    public void AnUnavailableFingerprintBuilder_StillRejectsAResultOfAnotherRun()
    {
        BacktestInput input = VerificationHarness.MakeInput(Bars());
        ScriptedStrategy custom = new(new Dictionary<int, StrategyOrderRequest> { [0] = VerificationHarness.Req(SignalType.LongEntry) });
        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(input, Config(), custom);
        BacktestResult foreign = VerificationHarness.CreateEngine().Run(input, Config(), Strategy());

        Assert.Throws<ArgumentException>(() => frozen.Seal(foreign));
    }

    [Fact]
    public void AZeroBarInputResult_CarriesNoStrategyName_YetBelongsToItsFrozenRun_ButNotToAnotherConfiguration()
    {
        BacktestInput empty = new(ImmutableArray<CandleData>.Empty, "AAA", TimeFrame.D1, BacktestInput.CurrentDataVersion, SyntheticBars.Start, SyntheticBars.Start.AddDays(1), 0, 0);
        BacktestRunFingerprintBuilder frozen = BacktestRunFingerprintBuilder.Freeze(empty, Config(), Strategy());
        BacktestResult own = VerificationHarness.CreateEngine().Run(empty, Config(), Strategy());
        BacktestResult foreign = VerificationHarness.CreateEngine().Run(empty, VerificationHarness.MakeConfig(initialCapital: 2000m, sizingParameter: 3m), Strategy());

        Assert.Equal(string.Empty, own.StrategyName);
        Assert.True(frozen.Seal(own).IsAvailable);
        Assert.Throws<ArgumentException>(() => frozen.Seal(foreign));
    }

    [Fact]
    public void LegacyPreimageAndFingerprint_MatchFrozenGoldenCapturedBeforeAlignmentChange()
    {
        const string expectedListHex = "0A16E41ADFEFB5004D6F1A66AB2DFCE01B3E5C10797138FA11147CB847869913";
        const string expectedListB64 =
            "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";

        const string expectedTreeHex = "E1703BFA4EFA2D922B521EE67D3B8028828565AC3A1C1337F40B4BFDBDA3AAD5";
        const string expectedTreeB64 =
            "ASoAAABTdG9ja0FuYWx5emVyLkNvcmUuQmFja3Rlc3QuUnVuRmluZ2VycHJpbnQCAAAABAAAAAEEAAAAVEVTVAYAAAABAAAAAACfXu1L3ggAwFbc/1LeCAAAAAAAAAAACgAAAAAAn17tS94IZAAAAAAAAAAAAAAAAAAAAGUAAAAAAAAAAAAAAAAAAABjAAAAAAAAAAAAAAAAAAAAZAAAAAAAAAAAAAAAAAAAAOgDAAAAAAAAAMAIibZM3ghkAAAAAAAAAAAAAAAAAAAAZQAAAAAAAAAAAAAAAAAAAGMAAAAAAAAAAAAAAAAAAABkAAAAAAAAAAAAAAAAAAAA6AMAAAAAAAAAgHKzf03eCGQAAAAAAAAAAAAAAAAAAABlAAAAAAAAAAAAAAAAAAAAYwAAAAAAAAAAAAAAAAAAAGQAAAAAAAAAAAAAAAAAAADoAwAAAAAAAABA3N1ITt4IZAAAAAAAAAAAAAAAAAAAAG8AAAAAAAAAAAAAAAAAAABjAAAAAAAAAAAAAAAAAAAAbgAAAAAAAAAAAAAAAAAAAOgDAAAAAAAAAABGCBJP3ghuAAAAAAAAAAAAAAAAAAAAcQAAAAAAAAAAAAAAAAAAAG0AAAAAAAAAAAAAAAAAAABwAAAAAAAAAAAAAAAAAAAA6AMAAAAAAAAAwK8y20/eCHAAAAAAAAAAAAAAAAAAAABxAAAAAAAAAAAAAAAAAAAAWQAAAAAAAAAAAAAAAAAAAFoAAAAAAAAAAAAAAAAAAADoAwAAAAAAAACAGV2kUN4IWgAAAAAAAAAAAAAAAAAAAFsAAAAAAAAAAAAAAAAAAABXAAAAAAAAAAAAAAAAAAAAWAAAAAAAAAAAAAAAAAAAAOgDAAAAAAAAAECDh21R3ghYAAAAAAAAAAAAAAAAAAAAZQAAAAAAAAAAAAAAAAAAAFcAAAAAAAAAAAAAAAAAAABkAAAAAAAAAAAAAAAAAAAA6AMAAAAAAAAAAO2xNlLeCGQAAAAAAAAAAAAAAAAAAABvAAAAAAAAAAAAAAAAAAAAYwAAAAAAAAAAAAAAAAAAAG4AAAAAAAAAAAAAAAAAAADoAwAAAAAAAADAVtz/Ut4IbgAAAAAAAAAAAAAAAAAAAG8AAAAAAAAAAAAAAAAAAABeAAAAAAAAAAAAAAAAAAAAXwAAAAAAAAAAAAAAAAAAAOgDAAAAAAAAAQEAAAAHAAAAAQAAAAAAn17tS94IZAAAAAAAAAAAAAAAAAAAAGUAAAAAAAAAAAAAAAAAAABjAAAAAAAAAAAAAAAAAAAAZAAAAAAAAAAAAAAAAAAAAOgDAAAAAAAA6AMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAPwAAAAAAAAAAwAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAFAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAAAABDgAAAENvbmRpdGlvbkJhc2VkAwAAAAYAAAABAAAAAAIAAAAAAQMAAABTTUEBJwAAAHsiJHR5cGUiOiJDb3JlU21hUGFyYW1ldGVyIiwiUGVyaW9kIjozfQEEAAAATWFpbgEAAAABBwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEFAAAAUHJpY2UAAQQAAABNYWluAAAAAAABBQAAAENsb3NlAAAAAAAAAABkAAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAEAAAAAAQAAAAABBQAAAFByaWNlAAEEAAAATWFpbgAAAAAAAQUAAABDbG9zZQIAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAEBAwAAAFNNQQEnAAAAeyIkdHlwZSI6IkNvcmVTbWFQYXJhbWV0ZXIiLCJQZXJpb2QiOjN9AQQAAABNYWluAAAAAAAAAQAAAAAAAAAAAQAAAAAAAAAAAQAAAAAAAAAAAAEOAAAAQ29uZGl0aW9uQmFzZWQAAAAAAAAAAAAAAAAAAAAAAAoAAAAAAAAAAACfXu1L3gjoAwAAAAAAAAAAAAAAAAAA6AMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAADACIm2TN4I6AMAAAAAAAAAAAAAAAAAAOgDAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAAAAAgHKzf03eCOgDAAAAAAAAAAAAAAAAAADoAwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAADAAAAAEDc3UhO3gjoAwAAAAAAAAAAAAAAAAAA6AMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAAAAAAARggST94I6AMAAAAAAAAAAAAAAAAAAOgDAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAUAAAAAwK8y20/eCOgDAAAAAAAAAAAAAAAAAADoAwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAGAAAAAIAZXaRQ3gjoAwAAAAAAAAAAAAAAAAAA6AMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABwAAAABAg4dtUd4I6AMAAAAAAAAAAAAAAAAAAOgDAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAAAAAAO2xNlLeCOgDAAAAAAAAAAAAAAAAAADoAwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJAAAAAMBW3P9S3gjoAwAAAAAAAAAAAAAAAAAA6AMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

        const string expectedNoOpHex = "F3248CD2F447B30F2D4B44E8C9003708485FB77271234B102BF03664F5084F6B";
        const string expectedNoOpB64 =
            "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";

        Run listRun = Execute(Bars());

        BacktestConditionTree tree = ConditionTreeTestKit.Tree(
            entryLong: ConditionTreeTestKit.And(
                ConditionTreeTestKit.Leaf(new BacktestConditionSide { IndicatorType = IndicatorType.SMA, Parameters = new CoreSmaParameter { Period = 3 }, Offset = 1, Frame = TimeFrame.W1 }),
                ConditionTreeTestKit.CloseLeaf(ComparisonOperator.GreaterThan, 100m)),
            exitLong: ConditionTreeTestKit.And(
                new BacktestConditionLeaf(new BacktestConditionEntry
                {
                    Left = ConditionTreeTestKit.Close(),
                    Operator = ComparisonOperator.LessThan,
                    TargetMode = RightHandTargetMode.Indicator,
                    Right = ConditionTreeTestKit.Sma(3),
                })));
        var inputWithWeekly = new BacktestInput(
            Bars(),
            "TEST",
            TimeFrame.D1,
            BacktestInput.CurrentDataVersion,
            SyntheticBars.Start,
            SyntheticBars.Start.AddDays(9),
            0,
            0,
            new Dictionary<TimeFrame, ImmutableArray<CandleData>>
            {
                [TimeFrame.W1] = ImmutableArray.Create(SyntheticBars.Bar(0, 100m, 101m, 99m, 100m)),
            });
        Run treeRun = Execute(inputWithWeekly, Config(), ConditionBasedBacktestStrategy.FromTree(tree));

        Run noOpRun = Execute(
            inputWithWeekly,
            Config(),
            new NoOpBacktestStrategy(new[]
            {
                new StrategyIndicatorRequest("k1", IndicatorType.SMA, new CoreSmaParameter { Period = 3 }),
                new StrategyIndicatorRequest("k2", IndicatorType.Price, null, TimeFrame.W1, IndicatorResult.MainSeriesName, PriceType.High, StrictOutputName: true),
            }));

        Assert.Equal(expectedListHex, listRun.Fingerprint.ToHexString());
        Assert.Equal(Convert.FromBase64String(expectedListB64), listRun.Preimage);
        Assert.Equal(expectedTreeHex, treeRun.Fingerprint.ToHexString());
        Assert.Equal(Convert.FromBase64String(expectedTreeB64), treeRun.Preimage);
        Assert.Equal(expectedNoOpHex, noOpRun.Fingerprint.ToHexString());
        Assert.Equal(Convert.FromBase64String(expectedNoOpB64), noOpRun.Preimage);
    }

    [Fact]
    public void OffsetUnit_TreeAndList_DifferInPreimageAndDigest_AndSwitchWholeManifest_F2_F3()
    {
        var inputWithWeekly = new BacktestInput(
            Bars(),
            "TEST",
            TimeFrame.D1,
            BacktestInput.CurrentDataVersion,
            SyntheticBars.Start,
            SyntheticBars.Start.AddDays(9),
            0,
            0,
            new Dictionary<TimeFrame, ImmutableArray<CandleData>>
            {
                [TimeFrame.W1] = ImmutableArray.Create(SyntheticBars.Bar(0, 100m, 101m, 99m, 100m)),
            });

        ConditionBasedBacktestStrategy TreeStrategy(BacktestOffsetUnit unit)
        {
            var tree = ConditionTreeTestKit.Tree(
                entryLong: ConditionTreeTestKit.And(
                    ConditionTreeTestKit.Leaf(new BacktestConditionSide
                    {
                        IndicatorType = IndicatorType.SMA,
                        Parameters = new CoreSmaParameter { Period = 3 },
                        Offset = 1,
                        Frame = TimeFrame.W1,
                        OffsetUnit = unit,
                    }),
                    ConditionTreeTestKit.CloseLeaf(ComparisonOperator.GreaterThan, 100m)));
            return ConditionBasedBacktestStrategy.FromTree(tree);
        }

        Run baseTree = Execute(inputWithWeekly, Config(), TreeStrategy(BacktestOffsetUnit.BaseBar));
        Run sideTree = Execute(inputWithWeekly, Config(), TreeStrategy(BacktestOffsetUnit.SideFrameBar));
        AssertDiffers(baseTree, sideTree, "tree OffsetUnit");
        // Tree has 2 leaves (1 side each = 2 sides total) -> +8 bytes when whole manifest switches to version 5.
        Assert.Equal(baseTree.Preimage.Length + (2 * sizeof(int)), sideTree.Preimage.Length);

        ConditionBasedBacktestStrategy ListStrategy(BacktestOffsetUnit unit) => new(new[]
        {
            new BacktestConditionEntry
            {
                Left = new BacktestConditionSide
                {
                    IndicatorType = IndicatorType.SMA,
                    Parameters = new CoreSmaParameter { Period = 3 },
                    Offset = 1,
                    Frame = TimeFrame.W1,
                    OffsetUnit = unit,
                },
                Operator = ComparisonOperator.GreaterThan,
                TargetMode = RightHandTargetMode.NumericValue,
                RightNumericValue = 100m,
                Role = BacktestConditionRole.EntryOnly,
            },
        });

        Run baseList = Execute(inputWithWeekly, Config(), ListStrategy(BacktestOffsetUnit.BaseBar));
        Run sideList = Execute(inputWithWeekly, Config(), ListStrategy(BacktestOffsetUnit.SideFrameBar));
        AssertDiffers(baseList, sideList, "list OffsetUnit");
        // List has 1 side total -> +4 bytes when whole manifest switches to version 4.
        Assert.Equal(baseList.Preimage.Length + sizeof(int), sideList.Preimage.Length);
    }

    [Fact]
    public void OffsetUnit_LastLeafOfLastRoot_SwitchesWholeTreeManifest_F6()
    {
        var inputWithWeekly = new BacktestInput(
            Bars(),
            "TEST",
            TimeFrame.D1,
            BacktestInput.CurrentDataVersion,
            SyntheticBars.Start,
            SyntheticBars.Start.AddDays(9),
            0,
            0,
            new Dictionary<TimeFrame, ImmutableArray<CandleData>>
            {
                [TimeFrame.W1] = ImmutableArray.Create(SyntheticBars.Bar(0, 100m, 101m, 99m, 100m)),
            });

        ConditionBasedBacktestStrategy Build(BacktestOffsetUnit lastLeafUnit)
        {
            var tree = ConditionTreeTestKit.Tree(
                entryLong: ConditionTreeTestKit.And(
                    ConditionTreeTestKit.CloseLeaf(ComparisonOperator.GreaterThan, 100m)),
                reverseShort: ConditionTreeTestKit.And(
                    ConditionTreeTestKit.Or(
                        ConditionTreeTestKit.CloseLeaf(ComparisonOperator.LessThan, 90m),
                        ConditionTreeTestKit.Leaf(new BacktestConditionSide
                        {
                            IndicatorType = IndicatorType.SMA,
                            Parameters = new CoreSmaParameter { Period = 3 },
                            Offset = 1,
                            Frame = TimeFrame.W1,
                            OffsetUnit = lastLeafUnit,
                        }))));
            return ConditionBasedBacktestStrategy.FromTree(tree);
        }

        Run allBase = Execute(inputWithWeekly, Config(), Build(BacktestOffsetUnit.BaseBar));
        Run lastLeafSide = Execute(inputWithWeekly, Config(), Build(BacktestOffsetUnit.SideFrameBar));

        AssertDiffers(allBase, lastLeafSide, "last leaf of ReverseShort");
        // 3 sides across EntryLong + ReverseShort -> all 3 sides emit OffsetUnit (+12 bytes) with no partial mixing.
        Assert.Equal(allBase.Preimage.Length + (3 * sizeof(int)), lastLeafSide.Preimage.Length);
    }

    [Fact]
    public void OffsetUnit_NonNullRightSideUnderNumericValueMode_StillSwitchesManifest_F7()
    {
        var inputWithWeekly = new BacktestInput(
            Bars(),
            "TEST",
            TimeFrame.D1,
            BacktestInput.CurrentDataVersion,
            SyntheticBars.Start,
            SyntheticBars.Start.AddDays(9),
            0,
            0,
            new Dictionary<TimeFrame, ImmutableArray<CandleData>>
            {
                [TimeFrame.W1] = ImmutableArray.Create(SyntheticBars.Bar(0, 100m, 101m, 99m, 100m)),
            });

        BacktestConditionEntry EntryWithRight(BacktestOffsetUnit rightUnit) => new()
        {
            Left = ConditionTreeTestKit.Close(),
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 100m,
            Right = new BacktestConditionSide
            {
                IndicatorType = IndicatorType.SMA,
                Parameters = new CoreSmaParameter { Period = 3 },
                Frame = TimeFrame.W1,
                OffsetUnit = rightUnit,
            },
        };

        Run baseTree = Execute(
            inputWithWeekly,
            Config(),
            ConditionBasedBacktestStrategy.FromTree(ConditionTreeTestKit.Tree(
                entryLong: ConditionTreeTestKit.And(new BacktestConditionLeaf(EntryWithRight(BacktestOffsetUnit.BaseBar))))));
        Run sideTree = Execute(
            inputWithWeekly,
            Config(),
            ConditionBasedBacktestStrategy.FromTree(ConditionTreeTestKit.Tree(
                entryLong: ConditionTreeTestKit.And(new BacktestConditionLeaf(EntryWithRight(BacktestOffsetUnit.SideFrameBar))))));

        AssertDiffers(baseTree, sideTree, "Right side under NumericValue mode (tree)");
        Assert.Equal(baseTree.Preimage.Length + (2 * sizeof(int)), sideTree.Preimage.Length);

        Run baseList = Execute(inputWithWeekly, Config(), new ConditionBasedBacktestStrategy(new[] { EntryWithRight(BacktestOffsetUnit.BaseBar) }));
        Run sideList = Execute(inputWithWeekly, Config(), new ConditionBasedBacktestStrategy(new[] { EntryWithRight(BacktestOffsetUnit.SideFrameBar) }));

        AssertDiffers(baseList, sideList, "Right side under NumericValue mode (list)");
        Assert.Equal(baseList.Preimage.Length + (2 * sizeof(int)), sideList.Preimage.Length);
    }

    [Fact]
    public void NoOpStrategy_SingleNonDefaultAlignmentRequest_SwitchesWholeManifest_F8()
    {
        var inputWithWeekly = new BacktestInput(
            Bars(),
            "TEST",
            TimeFrame.D1,
            BacktestInput.CurrentDataVersion,
            SyntheticBars.Start,
            SyntheticBars.Start.AddDays(9),
            0,
            0,
            new Dictionary<TimeFrame, ImmutableArray<CandleData>>
            {
                [TimeFrame.W1] = ImmutableArray.Create(SyntheticBars.Bar(0, 100m, 101m, 99m, 100m)),
            });

        var reqDefault = new StrategyIndicatorRequest("k1", IndicatorType.SMA, new CoreSmaParameter { Period = 3 });
        var reqOffset = new StrategyIndicatorRequest(
            "k2", IndicatorType.Price, null, TimeFrame.W1, IndicatorResult.MainSeriesName, PriceType.High,
            StrictOutputName: true, ForeignPeriodOffset: 1, ClosureRule: HigherTimeframeClosureRule.StrictNextPeriodStart);
        var reqCalendar = reqOffset with { ForeignPeriodOffset = 0, ClosureRule = HigherTimeframeClosureRule.CalendarPeriodEnd };

        Run baseline = Execute(
            inputWithWeekly,
            Config(),
            new NoOpBacktestStrategy(new[] { reqDefault, reqOffset with { ForeignPeriodOffset = 0 } }));
        Run withOffset = Execute(inputWithWeekly, Config(), new NoOpBacktestStrategy(new[] { reqDefault, reqOffset }));
        Run withCalendar = Execute(inputWithWeekly, Config(), new NoOpBacktestStrategy(new[] { reqDefault, reqCalendar }));

        AssertDiffers(baseline, withOffset, "NoOp ForeignPeriodOffset");
        AssertDiffers(baseline, withCalendar, "NoOp ClosureRule");
        AssertDiffers(withOffset, withCalendar, "NoOp ForeignPeriodOffset vs ClosureRule");
        // 2 requests * (Int32 + Enum) = +16 bytes when NoOp manifest switches to version 3.
        Assert.Equal(baseline.Preimage.Length + (2 * 2 * sizeof(int)), withOffset.Preimage.Length);
        Assert.Equal(baseline.Preimage.Length + (2 * 2 * sizeof(int)), withCalendar.Preimage.Length);
    }
}
