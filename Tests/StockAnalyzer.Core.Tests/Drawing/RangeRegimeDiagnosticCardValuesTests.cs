using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using Xunit;

namespace StockAnalyzer.Core.Tests.Drawing;

/// <summary>The range regime diagnostic card (DSL expansion run D-8, decisions DX-9 and DX-9b).</summary>
public sealed class RangeRegimeDiagnosticCardValuesTests
{
    private static readonly DateTime Start = new(2026, 1, 1);

    private static List<CoreCandleData> Candles(int count, decimal first = 100m)
    {
        double state = 11.0;
        var list = new List<CoreCandleData>(count);
        decimal close = first;
        for (int i = 0; i < count; i++)
        {
            state = ((state * 1103515245.0) + 12345.0) % 2147483648.0;
            close += Math.Round((decimal)((state / 2147483648.0) - 0.5) * 2m, 4) + 0.04m;
            list.Add(new CoreCandleData(Start.AddDays(i), close, close, close, close, 1000L));
        }

        return list;
    }

    private static RegimeExtendedResult Extended(List<CoreCandleData> b, int mask = 7, MultipleTestingMethod method = MultipleTestingMethod.Holm, int? budget = null)
        => RangeRegimeDiagnosticCardValues.CalculateExtended(StatisticalRangeWindow.Resolve(b, b[0].Timestamp, b[^1].Timestamp), 365, (RegimeCardSection)mask, method, budget);

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)] [InlineData(9)]
    [InlineData(29)] [InlineData(30)] [InlineData(31)] [InlineData(64)] [InlineData(65)] [InlineData(512)] [InlineData(513)]
    public void ExtendedSamplesRespectEveryMinimumAndLowN(int n)
    {
        var c = Candles(n + 1); var r = Extended(c);
        int[] minimum = [8,2,2,5,6,4,2,3,3];
        var rows = RangeRegimeDiagnosticCardValues.RowsExtended(r, IndicatorColor.Gray);
        Assert.Equal(19, rows.Count);
        for (int i = 0; i < minimum.Length; i++)
        {
            if (n < minimum[i]) Assert.Equal("-", rows[10+i].FormattedText);
            else Assert.NotNull(rows[10+i].NumericValue);
            Assert.Equal(n < 30 && rows[10+i].NumericValue.HasValue, rows[10+i].FormattedText.EndsWith(" (Low N)"));
        }
        Assert.Equal(RangeRegimeDiagnosticCardValues.Calculate(r.Prefix, IndicatorColor.Gray), rows.Take(10).ToArray());
        if (n >= 2) Assert.Contains(n < 8 ? "incomplete family" : "Holm m=4", rows[11].FormattedText);
    }

    [Theory]
    [InlineData(1999)] [InlineData(2000)] [InlineData(2001)]
    public void ExtendedRangeCeilingAndTenLegacyValues(int count)
    {
        // Guard the <=2000-bar stack contract of the legacy EmpiricalCvar boundary, including the final possible 1999 returns.
        var c = Candles(count); var r = Extended(c);
        var rows = RangeRegimeDiagnosticCardValues.RowsExtended(r, IndicatorColor.Gray);
        Assert.Equal(count, r.Window.RequestedBars);
        Assert.Equal(Math.Min(count, 2000), r.Window.Count);
        Assert.Equal(count > 2000, r.Window.IsTruncated);
        Assert.Equal(c[count-r.Window.Count].Timestamp, r.Window.EffectiveStartTime);
        Assert.Equal(Math.Min(count-1,1999), r.ReturnCount);
        Assert.Equal(count > 2000 ? 1 : 0, rows.Count(x => x.Key == "RangeTruncated"));
        var prefix = RangeRegimeDiagnosticCardValues.Calculate(c, count-r.Window.Count, count-1, 365);
        Assert.Equal(RangeRegimeDiagnosticCardValues.Calculate(prefix, IndicatorColor.Gray),rows.Take(10).ToArray());
    }

    [Theory]
    [InlineData(MultipleTestingMethod.Holm)] [InlineData(MultipleTestingMethod.BenjaminiYekutieli)]
    public void HiddenTestsNeverChangeCorrectionFamily(MultipleTestingMethod method)
    {
        var c=Candles(48); var r=Extended(c,7,method); int[] family=[0,1,3,4];
        decimal[] adjusted=new decimal[4];
        Assert.Equal(MathErrorCode.None,DslMultipleTestingMath.PAdjust(family.Select(i=>r.Cells[i].RawP!.Value).ToArray(),method,adjusted));
        foreach(int mask in new[]{1,2,3,7})
        {
            var x=Extended(c,mask,method);
            for(int j=0;j<4;j++) Assert.Equal(adjusted[j], x.Cells[family[j]].AdjustedP);
        }
        Assert.Equal(MathErrorCode.None,DslMultipleTestingMath.PAdjust([.01m,.04m,.03m,.20m],MultipleTestingMethod.Holm,adjusted));
        Assert.Equal(new[]{.04m,.09m,.09m,.20m},adjusted);
        Assert.Equal(MathErrorCode.DomainError,DslMultipleTestingMath.PAdjust([.01m,.01m,-.01m,.20m],method,adjusted));
        Assert.Equal(MathErrorCode.None,DslMultipleTestingMath.PAdjust([.01m,.01m,.03m,.20m],method,adjusted)); Assert.Equal(adjusted[0],adjusted[1]);
    }

    [Fact]
    public void FiniteVarianceRatioWithoutRawPDoesNotPadTheFamily()
    {
        decimal[] prices=[100m,101m,101m,99.99m,99.99m,99.99m,99.99m,99.99m,99.99m];
        var b=prices.Select((p,i)=>new CoreCandleData(Start.AddDays(i),p,p,p,p,1000)).ToList();
        var r=Extended(b);
        Assert.NotNull(r.Cells[4].Value);Assert.Null(r.Cells[4].RawP);
        foreach(int i in new[]{0,1,3,4})Assert.Null(r.Cells[i].AdjustedP);
        var text=RangeRegimeDiagnosticCardValues.RowsExtended(r,IndicatorColor.Gray)[14].FormattedText;
        Assert.Contains("p=-, adj=- incomplete family",text);
    }

    [Fact]
    public void NewCloseValidationFlatJumpIndependenceAndFiniteBudget()
    {
        var c=Candles(40); var low=Extended(c,budget:0);
        Assert.Equal(MathErrorCode.BudgetExceeded,low.Cells[5].KernelError);
        c[^1]=c[^1] with {Close=0};var invalid=Extended(c);
        Assert.Equal(0,invalid.ReturnCount);Assert.All(invalid.Cells,x=>Assert.Equal(StockAnalyzer.Core.Analysis.DistributionStatisticState.DomainViolation,x.State));
        var flat=Extended(Flat(20)); Assert.Equal(0m,flat.Cells[7].Value); Assert.Null(flat.Cells[8].Value);
        Assert.Contains("Flat series",RangeRegimeDiagnosticCardValues.RowsExtended(flat,IndicatorColor.Gray)[10].FormattedText);
        Assert.True(JumpVariationMath.TryCompute([.01,.01,.01],out var jump));
        Assert.Equal(.0001, Math.Pow(jump.TotalVolatility,2),12);Assert.Equal(Math.PI/2*.0001,Math.Pow(jump.BipowerVolatility,2),12);Assert.Equal(0,jump.JumpRatio);
        var extreme=Flat(12);extreme[3]=extreme[3] with {Close=1e-20m};Assert.Throws<OverflowException>(()=>Extended(extreme));
        var rising=Flat(18);for(int i=0;i<rising.Count;i++) rising[i]=rising[i] with {Close=100+i*i};
        Assert.Equal(0m, Extended(rising).Cells[6].Value);
        Assert.Throws<OperationCanceledException>(()=>RangeRegimeDiagnosticCardValues.CalculateExtended(flat.Window,365,(RegimeCardSection)7,cancellationToken:new System.Threading.CancellationToken(true)));
    }


    [Fact]
    public void NamedDescriptorsKeepTheirOwnExtendedValuesWithMixedOptions()
    {
        var b = Candles(48);
        var r = new DrawingValueRequest([new(b[0].Timestamp,100m),new(b[^1].Timestamp,100m)],
            b[^1].Timestamp,100m,IndicatorColor.Gray,new DrawingValueOptions(),b);
        Assert.True(DrawingValueCatalog.TryGet(DrawingValueCatalog.DistributionRangeName,out var d));
        Assert.True(DrawingValueCatalog.TryGet(DrawingValueCatalog.RegimeCardName,out var g));
        var dOptions = r.Options with { ShowExtendedStatistics = true, DistributionReferenceDistribution = StockAnalyzer.Core.Analysis.ReferenceDistributionType.Beta };
        var gOptions = r.Options with { VisibleSections = (RegimeCardSection)7, PAdjustMethod = MultipleTestingMethod.BenjaminiYekutieli };
        var mixed = r with { Options = dOptions with { VisibleSections = gOptions.VisibleSections, PAdjustMethod = gOptions.PAdjustMethod } };
        var expectedD = d.Calculate(r with { Options = dOptions });
        var expectedG = g.Calculate(r with { Options = gOptions });
        Assert.True(expectedD.Count > 0);
        Assert.Equal(19,expectedG.Count);
        Assert.NotEqual(expectedD[0].Key,expectedG[0].Key);
        Assert.Equal(expectedG,g.Calculate(mixed));
        Assert.Equal(expectedD,d.Calculate(mixed));
        Assert.Equal(expectedD,DrawingValueCatalog.CalculateExtended(r with { Options = dOptions }).Values);
        Assert.Equal(expectedG,DrawingValueCatalog.CalculateExtended(r with { Options = gOptions }).Values);
    }

    [Theory]
    [InlineData(false,0)] [InlineData(true,0)] [InlineData(true,-1)]
    public void DefinedButUnrepresentableCagrFailsEvenOnEarlyBranches(bool interior, int middle)
    {
        var b = Prices(interior ? [1m,middle,100000000m] : [1m,100000000m]);
        int annual = interior ? 8 : 4;
        var prefix = RangeRegimeDiagnosticCardValues.Calculate(b,0,b.Count-1,annual);
        Assert.True(prefix.HasRange);
        Assert.Null(prefix.Cagr);
        Assert.Equal(MathErrorCode.ArithmeticOverflow,DslFinanceMath.Cagr(1m,100000000m,.25m).Error);
        var window = StatisticalRangeWindow.Resolve(b,b[0].Timestamp,b[^1].Timestamp);
        Assert.Throws<OverflowException>(()=>RangeRegimeDiagnosticCardValues.CalculateExtended(window,annual,(RegimeCardSection)7));
    }

    [Fact]
    public void LegitimatelyUndefinedOrDefinedCagrWithShortOrInvalidClosesIsNotRejected()
    {
        foreach (var prices in new decimal[][] { [1m], [1m,100000000m], [0m,100m], [100m,0m], [100m,0m,101m] })
        {
            var b = Prices(prices);
            const int annual = 8;
            var legacy = RangeRegimeDiagnosticCardValues.Calculate(b,0,b.Count-1,annual);
            var r = RangeRegimeDiagnosticCardValues.CalculateExtended(StatisticalRangeWindow.Resolve(b,b[0].Timestamp,b[^1].Timestamp),annual,(RegimeCardSection)7);
            Assert.Equal(legacy.Cagr,r.Prefix.Cagr);
            Assert.Equal(RangeRegimeDiagnosticCardValues.Calculate(legacy,IndicatorColor.Gray),RangeRegimeDiagnosticCardValues.RowsExtended(r,IndicatorColor.Gray).Take(10).ToArray());
        }
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void CancellationAfterResolveAndDuringLegacyPrefixCannotReturnEarlySuccess(bool invalid)
    {
        using var cts = new System.Threading.CancellationTokenSource();
        var b = Prices(invalid ? [100m,0m,101m] : [100m,101m]);
        var source = new CancelOnIndexedRead(b,cts);
        var window = StatisticalRangeWindow.Resolve(source,b[0].Timestamp,b[^1].Timestamp);
        Assert.False(cts.IsCancellationRequested);
        source.Armed = true;
        Assert.Throws<OperationCanceledException>(()=>RangeRegimeDiagnosticCardValues.CalculateExtended(window,8,(RegimeCardSection)7,cancellationToken:cts.Token));
        Assert.True(cts.IsCancellationRequested);
    }

    private sealed class CancelOnIndexedRead(IReadOnlyList<CoreCandleData> bars,System.Threading.CancellationTokenSource cts) : IReadOnlyList<CoreCandleData>
    {
        public bool Armed { get; set; }
        public int Count => bars.Count;
        public CoreCandleData this[int index] { get { if (Armed) cts.Cancel(); return bars[index]; } }
        public IEnumerator<CoreCandleData> GetEnumerator() => bars.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static List<CoreCandleData> Prices(decimal[] prices) =>
        prices.Select((p,i)=>new CoreCandleData(Start.AddDays(i),p,p,p,p,1000)).ToList();

    [Fact]
    public void LogJumpStatisticsPreserveTinyChangesInLargeDecimalPrices()
    {
        var b = Prices([10000000000000000m,10000000000000001m,10000002000000001m,10000002000000002m]);
        var result = Extended(b,4);
        // Independent log1p oracle for the exact decimal relative changes:
        // RV=1.3333330666667153e-14, BV=3.1415920252713985e-23.
        const double bv = 3.1415920252713985e-23;
        Assert.InRange(Math.Abs((double)result.Cells[7].Value!.Value - Math.Sqrt(bv)),0,1e-20);
        Assert.InRange(Math.Abs((double)result.Cells[8].Value!.Value - .9999999976438055),0,2e-14);
    }

    [Fact]
    public void LogJumpStatisticsKeepLargePositivePriceRatiosFiniteOnSevereDeclines()
    {
        var b = Prices([1e28m,1m,2m,3m]);
        var r = Extended(b,4);
        double[] logs = [Math.Log(1e-28),Math.Log(2),Math.Log(1.5)];
        double rv = logs.Select(x=>x*x).Average();
        double bv = Math.PI/2*(Math.Abs(logs[0]*logs[1])+Math.Abs(logs[1]*logs[2]))/2;
        Assert.Equal(Math.Sqrt(bv),(double)r.Cells[7].Value!.Value,12);
        Assert.Equal(Math.Max(0,rv-bv)/rv,(double)r.Cells[8].Value!.Value,12);
    }


    [Theory]
    [InlineData(0)] [InlineData(-1)]
    public void LastNonPositiveCloseMustNotHideArithmeticOverflowInDefinedLegacySortino(int last)
    {
        var b = Prices([1m,10000000000000000m,last]);
        var old = RangeRegimeDiagnosticCardValues.Calculate(b,0,b.Count-1,252);
        decimal[] returns = SimpleReturns(b,0,b.Count-1);
        Assert.Equal(9999999999999999m,returns[0]);
        Assert.Equal(MathErrorCode.ArithmeticOverflow,DslFinanceMath.SortinoRatio(returns,0m,252m).Error);
        Assert.Null(old.Sortino);
        Assert.NotNull(old.Sharpe);
        Assert.NotNull(old.Cvar);
        Assert.Throws<OverflowException>(()=>RangeRegimeDiagnosticCardValues.CalculateExtended(
            StatisticalRangeWindow.Resolve(b,b[0].Timestamp,b[^1].Timestamp),252,(RegimeCardSection)7));
    }

    [Fact]
    public void LastNegativeCloseMustNotHideArithmeticOverflowInDefinedLegacyCvar()
    {
        // Forty returns, so the lower tail includes the last return and the two earlier -0.99 returns.
        var b = Prices(Enumerable.Repeat(10000m,38).Concat([100m,1m,decimal.MinValue+2m]).ToArray());
        decimal[] returns = SimpleReturns(b,0,b.Count-1);
        Assert.Equal(40,returns.Length);
        Assert.Equal(decimal.MinValue+1m,returns[^1]);
        Assert.Equal(MathErrorCode.ArithmeticOverflow,DslQuantAndInfoMath.EmpiricalCvar(returns,RangeRegimeDiagnosticCardValues.CvarConfidence).Error);
        var old = RangeRegimeDiagnosticCardValues.Calculate(b,0,b.Count-1,252);
        Assert.Null(old.Cvar);
        Assert.Throws<OverflowException>(()=>RangeRegimeDiagnosticCardValues.CalculateExtended(
            StatisticalRangeWindow.Resolve(b,b[0].Timestamp,b[^1].Timestamp),252,(RegimeCardSection)7));
    }

    [Fact]
    public void NaturalLegacyNullsAndValidFinalNonPositiveReturnAreNotArithmeticFailures()
    {
        foreach(decimal[] prices in new decimal[][]
        {
            [100m,0m], [100m,-1m], [100m,101m,0m], [100m,101m,-1m], [100m,101m,102m],
            [100m,100m,100m], [1m,10000000000000000m,-1m,100m], [0m,100m], [100m]
        })
        {
            var b = Prices(prices);
            var old = RangeRegimeDiagnosticCardValues.Calculate(b,0,b.Count-1,252);
            var result = RangeRegimeDiagnosticCardValues.CalculateExtended(
                StatisticalRangeWindow.Resolve(b,b[0].Timestamp,b[^1].Timestamp),252,(RegimeCardSection)7);
            Assert.Equal(RangeRegimeDiagnosticCardValues.Calculate(old,IndicatorColor.Gray),
                RangeRegimeDiagnosticCardValues.RowsExtended(result,IndicatorColor.Gray).Take(10).ToArray());
            if(prices.Any(x=>x<=0m))
            {
                Assert.Equal(0,result.ReturnCount);
                if(prices.Length>1)Assert.All(result.Cells,x=>Assert.Equal(StockAnalyzer.Core.Analysis.DistributionStatisticState.DomainViolation,x.State));
            }
        }
        Assert.Equal(MathErrorCode.DivisionByZero,DslFinanceMath.SortinoRatio([.01m,.01m],0m,252m).Error);
    }


    [Fact]
    public void FullSizeLastInvalidCloseUsesBoundedLegacyValidationAndRecoversAfterFailure()
    {
        var b = Flat(2000);
        b[^1]=b[^1] with { Close=0m };
        var expected=RangeRegimeDiagnosticCardValues.Calculate(RangeRegimeDiagnosticCardValues.Calculate(b,0,b.Count-1,252),IndicatorColor.Gray);
        RegimeExtendedResult Run()=>RangeRegimeDiagnosticCardValues.CalculateExtended(
            StatisticalRangeWindow.Resolve(b,b[0].Timestamp,b[^1].Timestamp),252,(RegimeCardSection)7);
        Assert.Equal(expected,RangeRegimeDiagnosticCardValues.RowsExtended(Run(),IndicatorColor.Gray).Take(10).ToArray());
        var restore=b[^2];
        b[^2]=b[^2] with { Close=1e18m };
        Assert.Throws<OverflowException>(()=>Run());
        b[^2]=restore;
        var recovered=Run();
        Assert.Equal(0,recovered.ReturnCount);
        Assert.Equal(expected,RangeRegimeDiagnosticCardValues.RowsExtended(recovered,IndicatorColor.Gray).Take(10).ToArray());
    }

    private static List<CoreCandleData> Flat(int count, decimal price = 100m)
        => Enumerable.Range(0, count).Select(i => new CoreCandleData(Start.AddDays(i), price, price, price, price, 1000L)).ToList();

    private static decimal[] SimpleReturns(List<CoreCandleData> candles, int first, int last)
    {
        var returns = new decimal[last - first];
        for (int i = 0; i < returns.Length; i++)
        {
            returns[i] = (candles[first + i + 1].Close - candles[first + i].Close) / candles[first + i].Close;
        }

        return returns;
    }

    [Fact]
    public void Rows_AreTheAnnualisationHeader_TheEightStatistics_AndTheBarCount_InThisOrder()
    {
        var candles = Candles(300);

        RangeRegimeDiagnosticCard card = RangeRegimeDiagnosticCardValues.Calculate(candles, 20, 272, 252);
        IReadOnlyList<DrawingCalculatedValue> rows = RangeRegimeDiagnosticCardValues.Calculate(card, IndicatorColor.Gray);

        Assert.Equal(
            new[] { "RegimeAnnualization", "RegimeSharpe", "RegimeSortino", "RegimeCvar95", "RegimeCagr", "RegimeHurstRs", "RegimeHurstDfa", "RegimeAdf", "RegimeKpss", "RangeBars" },
            rows.Select(r => r.Key).ToArray());
        Assert.Equal("Ann: 252/yr", rows[0].FormattedText);
        Assert.Equal(253, rows.Single(r => r.Key == "RangeBars").NumericValue);
        Assert.All(rows.Skip(1).Take(8), r => Assert.NotNull(r.NumericValue));   // a 253-bar range has every statistic
        Assert.Equal(10, DatePriceRangeValues.ValueCount);                       // the contract of the date-price range tool is untouched
    }

    [Fact]
    public void Statistics_EqualTheirKernels_OnTheSimpleReturnsOfTheRange()
    {
        var candles = Candles(300);
        RangeRegimeDiagnosticCard card = RangeRegimeDiagnosticCardValues.Calculate(candles, 20, 272, 252);
        decimal[] returns = SimpleReturns(candles, 20, 272);
        double[] asDouble = returns.Select(r => (double)r).ToArray();

        Assert.Equal(252, returns.Length);
        Assert.Equal((decimal)DslFinanceMath.SharpeRatio(asDouble, 0.0, 252).Value, card.Sharpe!.Value, 9);
        Assert.Equal(DslFinanceMath.SortinoRatio(returns, 0m, 252m).Value, card.Sortino);
        Assert.Equal(DslQuantAndInfoMath.EmpiricalCvar(returns, 0.95m).Value, card.Cvar);
        Assert.Equal((decimal)HurstMath.Exponent(asDouble), card.HurstRescaledRange!.Value, 9);
        Assert.Equal((decimal)HurstMath.DetrendedFluctuationExponent(asDouble), card.HurstDfa!.Value, 9);
        double[] closes = candles.Skip(20).Take(253).Select(c => (double)c.Close).ToArray();
        Assert.Equal((decimal)ArimaMath.ComputeKpssStatistic(closes), card.Kpss!.Value, 9);
        Assert.True(card.Cvar > 0m);   // a positive loss ratio
    }

    [Fact]
    public void Cagr_UsesElapsedStepsOverPeriodsPerYear_ADailyYearOf253BarsIsOneYear()
    {
        var candles = Candles(300);

        RangeRegimeDiagnosticCard daily = RangeRegimeDiagnosticCardValues.Calculate(candles, 20, 272, 252);
        decimal expected = (candles[272].Close / candles[20].Close) - 1m;   // years = (253 - 1) / 252 = 1
        Assert.Equal(expected, daily.Cagr!.Value, 9);

        // The same bars read as weekly (52 per year) are five years: the annualised growth is the fifth root.
        RangeRegimeDiagnosticCard weekly = RangeRegimeDiagnosticCardValues.Calculate(candles, 20, 272, 52);
        double years = 252.0 / 52.0;
        Assert.Equal(Math.Pow((double)(candles[272].Close / candles[20].Close), 1.0 / years) - 1.0, (double)weekly.Cagr!.Value, 6);
        Assert.Equal(52, weekly.PeriodsPerYear);
    }

    [Theory]
    [InlineData(63, false)]   // 62 / 252 = 0.246 years: below the 0.25 limit
    [InlineData(64, true)]    // 63 / 252 = 0.25 years: shown
    [InlineData(65, true)]
    public void Cagr_IsHiddenBelowAQuarterOfAYear(int bars, bool shown)
    {
        var candles = Candles(100);

        RangeRegimeDiagnosticCard card = RangeRegimeDiagnosticCardValues.Calculate(candles, 0, bars - 1, 252);

        Assert.Equal(shown, card.Cagr.HasValue);
        IReadOnlyList<DrawingCalculatedValue> rows = RangeRegimeDiagnosticCardValues.Calculate(card, IndicatorColor.Gray);
        if (!shown)
        {
            Assert.Equal("-", rows.Single(r => r.Key == "RegimeCagr").FormattedText);
        }

        Assert.Equal(0.25m, RangeRegimeDiagnosticCardValues.MinCagrYears);
    }

    [Fact]
    public void Sharpe_IsAnnualisedByTheSquareRootOfPeriodsPerYear()
    {
        var candles = Candles(300);

        decimal daily = RangeRegimeDiagnosticCardValues.Calculate(candles, 20, 272, 252).Sharpe!.Value;
        decimal weekly = RangeRegimeDiagnosticCardValues.Calculate(candles, 20, 272, 52).Sharpe!.Value;

        Assert.Equal((double)daily * Math.Sqrt(52.0 / 252.0), (double)weekly, 6);
    }

    [Theory]
    [InlineData(7, false)]
    [InlineData(8, true)]
    public void Kpss_NeedsEightCloses(int bars, bool shown)
        => Assert.Equal(shown, RangeRegimeDiagnosticCardValues.Calculate(Candles(60), 0, bars - 1, 252).Kpss.HasValue);

    [Theory]
    [InlineData(16, false)]   // 15 returns
    [InlineData(17, true)]    // 16 returns
    public void HurstDfa_NeedsSixteenReturns(int bars, bool shown)
        => Assert.Equal(shown, RangeRegimeDiagnosticCardValues.Calculate(Candles(60), 0, bars - 1, 252).HurstDfa.HasValue);

    [Theory]
    [InlineData(19, false)]
    [InlineData(20, true)]
    public void Adf_NeedsTheSmallestWindowOfTheIndicator(int bars, bool shown)
        => Assert.Equal(shown, RangeRegimeDiagnosticCardValues.Calculate(Candles(60), 0, bars - 1, 252).AdfTau.HasValue);

    [Fact]
    public void Hurst_RescaledRange_NeedsTwoScales_FifteenReturnsGiveNothing()
    {
        Assert.False(RangeRegimeDiagnosticCardValues.Calculate(Candles(60), 0, 15, 252).HurstRescaledRange.HasValue);   // 15 returns: one scale
        Assert.True(RangeRegimeDiagnosticCardValues.Calculate(Candles(60), 0, 16, 252).HurstRescaledRange.HasValue);    // 16 returns: 16 and 8
    }

    [Fact]
    public void ShortRange_ShowsDashesForWhatItCannotCalculate_AndKeepsTheRest()
    {
        var candles = Candles(60);

        RangeRegimeDiagnosticCard card = RangeRegimeDiagnosticCardValues.Calculate(candles, 0, 4, 252);   // 5 bars, 4 returns

        Assert.NotNull(card.Sharpe);
        Assert.NotNull(card.Cvar);
        Assert.Null(card.Cagr);
        Assert.Null(card.HurstRescaledRange);
        Assert.Null(card.HurstDfa);
        Assert.Null(card.AdfTau);
        Assert.Null(card.Kpss);
        IReadOnlyList<DrawingCalculatedValue> rows = RangeRegimeDiagnosticCardValues.Calculate(card, IndicatorColor.Gray);
        Assert.Equal("-", rows.Single(r => r.Key == "RegimeKpss").FormattedText);
        Assert.Null(rows.Single(r => r.Key == "RegimeAdf").NumericValue);
    }

    [Fact]
    public void SingleBar_HasNoReturns_EveryStatisticIsADash()
    {
        RangeRegimeDiagnosticCard card = RangeRegimeDiagnosticCardValues.Calculate(Candles(10), 3, 3, 252);

        Assert.Equal(1, card.RangeBars);
        Assert.Null(card.Sharpe);
        Assert.Null(card.Sortino);
        Assert.Null(card.Cvar);
        Assert.Null(card.Cagr);
        Assert.Null(card.Kpss);
    }

    [Fact]
    public void FlatPrices_GiveDashesWhereTheKernelCannotTest_AndZeroWhereItCan()
    {
        var candles = Flat(300);

        RangeRegimeDiagnosticCard card = RangeRegimeDiagnosticCardValues.Calculate(candles, 0, 299, 252);

        Assert.Null(card.Sharpe);
        Assert.Null(card.Sortino);
        Assert.Null(card.HurstRescaledRange);
        Assert.Null(card.HurstDfa);
        Assert.Null(card.AdfTau);
        Assert.Null(card.Kpss);   // the kernel would answer 0.0: the flat-window guard shows a dash instead
        Assert.Equal(0m, card.Cvar);
        Assert.Equal(0m, card.Cagr);
    }

    [Fact]
    public void ANonPositiveClose_RemovesTheReturnAndLogRows_ButNotTheLevelKpss()
    {
        var candles = Candles(80);
        candles[40] = new CoreCandleData(candles[40].Timestamp, 0m, 0m, 0m, 0m, 1L);

        RangeRegimeDiagnosticCard card = RangeRegimeDiagnosticCardValues.Calculate(candles, 0, 79, 252);

        Assert.Null(card.Sharpe);
        Assert.Null(card.Cvar);
        Assert.Null(card.HurstRescaledRange);
        Assert.Null(card.AdfTau);
        Assert.NotNull(card.Kpss);
    }

    [Fact]
    public void TheBarBeforeTheRange_IsNeverRead()
    {
        var candles = Candles(300);
        RangeRegimeDiagnosticCard baseline = RangeRegimeDiagnosticCardValues.Calculate(candles, 20, 272, 252);

        var changed = candles.ToList();
        changed[19] = new CoreCandleData(changed[19].Timestamp, 0m, 0m, 0m, 0m, 1L);
        changed[273] = new CoreCandleData(changed[273].Timestamp, 0m, 0m, 0m, 0m, 1L);
        RangeRegimeDiagnosticCard again = RangeRegimeDiagnosticCardValues.Calculate(changed, 20, 272, 252);

        Assert.Equal(
            (baseline.Sharpe, baseline.Sortino, baseline.Cvar, baseline.Cagr, baseline.HurstRescaledRange, baseline.HurstDfa, baseline.AdfTau, baseline.Kpss),
            (again.Sharpe, again.Sortino, again.Cvar, again.Cagr, again.HurstRescaledRange, again.HurstDfa, again.AdfTau, again.Kpss));
    }

    [Fact]
    public void PeriodsPerYear_IsClamped_AndTheHeaderAlwaysShowsIt()
    {
        var candles = Candles(100);

        Assert.Equal(1, RangeRegimeDiagnosticCardValues.Calculate(candles, 0, 99, 0).PeriodsPerYear);
        Assert.Equal(366, RangeRegimeDiagnosticCardValues.Calculate(candles, 0, 99, 99999).PeriodsPerYear);
        Assert.Equal("Ann: 52/yr", RangeRegimeDiagnosticCardValues.AnnualizationText(52));
        string header = RangeRegimeDiagnosticCardValues.Lines(RangeRegimeDiagnosticCardValues.Calculate(candles, 0, 99, 52))[0];
        Assert.Equal("Annualization: Ann: 52/yr", header);
    }

    [Fact]
    public void NoRange_HasNoValues_AndNoLines()
    {
        var candles = Candles(50);

        Assert.Same(RangeRegimeDiagnosticCard.Empty, RangeRegimeDiagnosticCardValues.Calculate(candles, 5, 3, 252));
        Assert.Same(RangeRegimeDiagnosticCard.Empty, RangeRegimeDiagnosticCardValues.Calculate(candles, 0, 50, 252));
        Assert.Empty(RangeRegimeDiagnosticCardValues.Calculate(RangeRegimeDiagnosticCard.Empty, IndicatorColor.Gray));
        Assert.Empty(RangeRegimeDiagnosticCardValues.Lines(RangeRegimeDiagnosticCard.Empty));
    }

    [Fact]
    public void AnchorOverload_FindsTheBarsBetweenTheAnchorTimes_InEitherOrder()
    {
        var candles = Candles(300);
        var early = new DrawingAnchor(candles[20].Timestamp, 100m);
        var late = new DrawingAnchor(candles[272].Timestamp, 100m);

        IReadOnlyList<DrawingCalculatedValue> forward = RangeRegimeDiagnosticCardValues.Calculate(early, late, candles, 252, IndicatorColor.Gray);
        IReadOnlyList<DrawingCalculatedValue> backward = RangeRegimeDiagnosticCardValues.Calculate(late, early, candles, 252, IndicatorColor.Gray);

        Assert.Equal(forward.Select(v => (v.Key, v.NumericValue)), backward.Select(v => (v.Key, v.NumericValue)));
        Assert.Equal(253, forward.Single(v => v.Key == "RangeBars").NumericValue);
        Assert.Empty(RangeRegimeDiagnosticCardValues.Calculate(early, late, null, 252, IndicatorColor.Gray));
    }

    [Fact]
    public void Catalogue_ListsTheTwoToolsLast_ReadsTheOptionsAndKeepsTheOldOptionsDefault()
    {
        var candles = Candles(300);
        var anchors = new[] { new DrawingAnchor(candles[20].Timestamp, 100m), new DrawingAnchor(candles[272].Timestamp, 100m) };
        Assert.True(DrawingValueCatalog.TryGet("RangeRegimeDiagnosticCard", out DrawingValueDescriptor card));
        Assert.True(DrawingValueCatalog.TryGet("GarchVolatilityCone", out DrawingValueDescriptor garch));
        Assert.Equal(new[] { "GarchVolatilityCone", "RangeRegimeDiagnosticCard" }, DrawingValueCatalog.All.TakeLast(2).Select(d => d.Name).ToArray());
        Assert.True(card.RequiresCandles && garch.RequiresCandles);

        var defaults = new DrawingValueRequest(anchors, candles[272].Timestamp, 100m, IndicatorColor.Gray, new DrawingValueOptions(), candles);
        Assert.Equal(252, defaults.Options.RegimeCardPeriodsPerYear);
        Assert.Equal(GarchVolatilityConeValues.DefaultHorizon, defaults.Options.GarchForecastBars);
        Assert.Equal("Ann: 252/yr", card.Calculate(defaults).First().FormattedText);

        var weekly = defaults with { Options = new DrawingValueOptions { RegimeCardPeriodsPerYear = 52 } };
        Assert.Equal("Ann: 52/yr", card.Calculate(weekly).First().FormattedText);
        Assert.Equal(
            GarchVolatilityConeValues.Calculate(GarchVolatilityConeValues.Calculate(candles, 20, 272, 40), IndicatorColor.Gray).Select(v => v.NumericValue),
            garch.Calculate(defaults with { Options = new DrawingValueOptions { GarchForecastBars = 40 } }).Select(v => v.NumericValue));
    }

    [Fact]
    public void CanvasPresentation_ConsolidatesHeader_EvaluatesCudSeverity_AndGuardsIncompleteFamily()
    {
        var candles = Candles(48);
        var window = StatisticalRangeWindow.Resolve(candles, candles[0].Timestamp, candles[^1].Timestamp);
        var ext = RangeRegimeDiagnosticCardValues.CalculateExtended(window, 252, RangeRegimeDiagnosticCardValues.SectionMask);

        string header = RangeRegimeDiagnosticCardValues.FormatCanvasHeader(ext.Prefix, ext.Sections, ext.ReturnCount);
        Assert.Equal($"Simple+Log | Close | Ann: 252 | Bars: {ext.Prefix.RangeBars} (N={ext.ReturnCount})", header);

        // KPSS 3-interval thresholds (0.463m, 0.739m) and negative signed metrics
        Assert.Equal(MetricDisplaySeverity.Neutral, CanvasMetricLayoutHelper.EvaluateKpssSeverity(0.463m));
        Assert.Equal(MetricDisplaySeverity.Caution, CanvasMetricLayoutHelper.EvaluateKpssSeverity(0.464m));
        Assert.Equal(MetricDisplaySeverity.Caution, CanvasMetricLayoutHelper.EvaluateKpssSeverity(0.739m));
        Assert.Equal(MetricDisplaySeverity.Alert, CanvasMetricLayoutHelper.EvaluateKpssSeverity(0.740m));
        Assert.Equal(MetricDisplaySeverity.Alert, CanvasMetricLayoutHelper.EvaluateSignedNegativeSeverity(-0.001m));
        Assert.Equal(MetricDisplaySeverity.Neutral, CanvasMetricLayoutHelper.EvaluateSignedNegativeSeverity(0m));

        // Incomplete family guard: AdjustedP == null must stay Neutral even if RawP < 0.05
        Assert.Equal(MetricDisplaySeverity.Neutral, CanvasMetricLayoutHelper.EvaluateMultipleTestingSeverity(null));
        Assert.Equal(MetricDisplaySeverity.Caution, CanvasMetricLayoutHelper.EvaluateMultipleTestingSeverity(0.049m));
        Assert.Equal(MetricDisplaySeverity.Neutral, CanvasMetricLayoutHelper.EvaluateMultipleTestingSeverity(0.05m));

        // Reordering & hiding on canvas preserves full Data-tab RowsExtended output
        var customLayout = new[]
        {
            new StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord { Key = "RegimeKpss", IsVisible = true },
            new StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord { Key = "RegimeSharpe", IsVisible = false },
            new StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord { Key = "RegimeCagr", IsVisible = true }
        };
        var canvasRows = RangeRegimeDiagnosticCardValues.BuildCanvasRows(ext.Prefix, ext, customLayout);
        Assert.Equal("RegimeKpss", canvasRows[0].Key);
        Assert.Equal("RegimeCagr", canvasRows[1].Key);
        Assert.DoesNotContain(canvasRows, r => r.Key == "RegimeSharpe");
        Assert.Equal(19, RangeRegimeDiagnosticCardValues.RowsExtended(ext, IndicatorColor.Gray).Count);
    }
}
