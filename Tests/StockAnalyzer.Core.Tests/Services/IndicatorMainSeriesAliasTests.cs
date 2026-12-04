#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Statistics;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Backtest.Verification;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// The main series of an indicator must be selectable by name. Before the fix, 37 types listed their secondary series only (choosing "ADX"
/// evaluated +DI, and some statistical tests defaulted to a constant line).
/// </summary>
public class IndicatorMainSeriesAliasTests
{
    private const int BarCount = 600;
    private const int PrimarySeed = 20261204;
    private const int SecondarySeed = 20261205;
    private const decimal StartPrice = 100m;
    private const string ComparisonSymbolName = "BENCH";

    /// <summary>The types whose main values equal none of their other listed series; their main series is listed under the type name.</summary>
    private static readonly IndicatorType[] TypeNameAliasTypes =
    {
        IndicatorType.ADX, IndicatorType.AdaptiveRSI, IndicatorType.ADFStationarity, IndicatorType.Aroon, IndicatorType.BipowerVariation,
        IndicatorType.ClothoidMovingAverage, IndicatorType.ClothoidOscillator, IndicatorType.CointegrationSpread, IndicatorType.CornishFisherVaR,
        IndicatorType.Donchian, IndicatorType.DownsideDeviation, IndicatorType.ElderRay, IndicatorType.FFTCycle, IndicatorType.FisherTransform,
        IndicatorType.GrangerCausality, IndicatorType.HilbertTransform, IndicatorType.JarqueBera, IndicatorType.JohansenCointegration,
        IndicatorType.Keltner, IndicatorType.KpssStationarity, IndicatorType.KsTwoSampleTest, IndicatorType.LjungBoxQ,
        IndicatorType.MannWhitneyUTest, IndicatorType.McClellanOscillator, IndicatorType.MESA, IndicatorType.NonlinearRegression,
        IndicatorType.OneSampleTTest, IndicatorType.QuantileBands, IndicatorType.Ratiocator, IndicatorType.RollingBeta, IndicatorType.RVI,
        IndicatorType.SkewnessKurtosis, IndicatorType.SMI, IndicatorType.TheilSenRegression, IndicatorType.TwoSampleTTest,
        IndicatorType.VarianceRatio, IndicatorType.Vortex,
    };

    private readonly ITestOutputHelper _output;

    public IndicatorMainSeriesAliasTests(ITestOutputHelper output) => _output = output;

    public static IEnumerable<object[]> AliasTypes() => TypeNameAliasTypes.Select(type => new object[] { type });

    [Theory]
    [MemberData(nameof(AliasTypes))]
    public void TheFirstListedSeriesIsTheTypeName_AndMeansMain(IndicatorType type)
    {
        IReadOnlyList<string> names = IndicatorOutputSeriesResolver.GetDisplayNames(type);

        Assert.Equal(type.ToString(), names[0]);
        Assert.Equal(IndicatorResult.MainSeriesName, IndicatorOutputSeriesResolver.Normalize(type, type.ToString()));
        Assert.All(names.Skip(1), name => Assert.NotEqual(IndicatorResult.MainSeriesName, IndicatorOutputSeriesResolver.Normalize(type, name)));
    }

    [Theory]
    [MemberData(nameof(AliasTypes))]
    public void NoPublicSeriesPropertyHasTheAliasName(IndicatorType type)
    {
        ICoreIndicator indicator = Assert.IsAssignableFrom<ICoreIndicator>(IndicatorFactory.Default.Create(type));

        Assert.Null(indicator.GetType().GetProperty(type.ToString(), BindingFlags.Public | BindingFlags.Instance));
    }

    [Theory]
    [InlineData(IndicatorType.ADX, "ADX,PlusDI,MinusDI")]
    [InlineData(IndicatorType.Stoch, null)]
    [InlineData(IndicatorType.Ichimoku, null)]
    [InlineData(IndicatorType.DMI, null)]
    public void OnlyTheListedTypesGainAName_AndTheOtherNamesKeepTheirOrder(IndicatorType type, string? expected)
    {
        IReadOnlyList<string> names = IndicatorOutputSeriesResolver.GetDisplayNames(type);

        if (expected is null)
        {
            Assert.DoesNotContain(type.ToString(), names);
        }
        else
        {
            Assert.Equal(expected.Split(','), names);
        }
    }

    [Fact]
    public void EveryEvaluableIndicator_NamesItsMainSeries_OrItsMainEqualsAListedSeries()
    {
        var factory = new IndicatorFactory();
        CoreCandleData[] primary = Walk(PrimarySeed);
        CoreCandleData?[] secondary = Walk(SecondarySeed).Select(c => (CoreCandleData?)c).ToArray();
        var violations = new List<string>();
        var unevaluated = new List<string>();
        int evaluated = 0;

        foreach (IndicatorType type in factory.GetRegisteredTypes().OrderBy(t => t.ToString(), StringComparer.Ordinal))
        {
            if (BacktestIndicatorEligibility.NonCausalIndicatorTypes.Contains(type)) continue;

            try
            {
                ICoreIndicator indicator = factory.Create(type)!;
                if (indicator is IUniverseBreadthIndicator)
                {
                    unevaluated.Add($"{type} : needs market-breadth data");
                    continue;
                }

                CoreIndicatorParameterBase? parameters = indicator.GetDefaultSettings().ParameterObject;
                if (parameters is ICrossTickerParameter cross) cross.ComparisonSymbol = ComparisonSymbolName;
                if (parameters is not null) indicator.Configure(parameters);
                if (indicator is ICrossTickerIndicator crossTicker) crossTicker.SetSecondaryCandles(secondary);

                IIndicatorResult result = indicator.Calculate(primary);
                if (!result.IsSuccessful)
                {
                    unevaluated.Add($"{type} : calculation unsuccessful ({result.ErrorMessage})");
                    continue;
                }

                IReadOnlyList<decimal?> main = result.MainValues;
                if (!main.Any(v => v.HasValue))
                {
                    unevaluated.Add($"{type} : main all null");
                    continue;
                }

                evaluated++;
                IReadOnlyList<string> names = IndicatorOutputSeriesResolver.GetDisplayNames(type, factory);
                if (names.Any(n => IndicatorOutputSeriesResolver.Normalize(type, n, indicatorFactory: factory) == IndicatorResult.MainSeriesName))
                {
                    continue;
                }

                bool equalsListed = names.Any(n =>
                    IndicatorOutputSeriesResolver.TryResolveSeries(result, type, n, (PriceType?)null, out IReadOnlyList<decimal?> series) && series.SequenceEqual(main));
                if (!equalsListed) violations.Add($"{type} : {string.Join(",", names)}");
            }
            catch (Exception ex)
            {
                unevaluated.Add($"{type} : calculation unsuccessful ({ex.GetType().Name}: {ex.Message})");
            }
        }

        _output.WriteLine($"evaluated: {evaluated}; unevaluated: {unevaluated.Count}; violations: {violations.Count}");
        foreach (string line in unevaluated)
        {
            string name = line[..line.IndexOf(' ')];
            _output.WriteLine(TypeNameAliasTypes.Any(t => t.ToString() == name) ? $"{line} [one of the 37]" : line);
        }

        Assert.True(evaluated > 0);
        Assert.True(violations.Count == 0, $"{violations.Count} types have an unnamed main series:{Environment.NewLine}{string.Join(Environment.NewLine, violations)}");
    }

    [Fact]
    public void AdxByItsTypeName_IsTheMainSeries_AndPlusDiStaysPlusDi()
    {
        ICoreIndicator indicator = IndicatorFactory.Default.Create(IndicatorType.ADX)!;
        IIndicatorResult result = indicator.Calculate(Walk(PrimarySeed));

        Assert.True(IndicatorOutputSeriesResolver.TryResolveSeries(result, IndicatorType.ADX, "ADX", (PriceType?)null, out IReadOnlyList<decimal?> adx));
        Assert.True(IndicatorOutputSeriesResolver.TryResolveSeries(result, IndicatorType.ADX, "PlusDI", (PriceType?)null, out IReadOnlyList<decimal?> plusDi));

        Assert.Equal(result.MainValues, adx);
        Assert.Equal(result.GetSeries("PlusDI"), plusDi);
        Assert.NotEqual(adx, plusDi);
    }

    /// <summary>
    /// McClellanOscillator is the one alias type the sweep above cannot evaluate (it reads a universe's market breadth), so it is checked with a
    /// synthetic universe: its main series is its own, and a bar's value does not depend on how many bars follow it.
    /// </summary>
    [Fact]
    public void McClellan_MainIsItsOwnSeries_AndDoesNotDependOnLaterBars()
    {
        const int symbols = 7;
        var universe = Enumerable.Range(0, symbols)
            .ToDictionary(i => $"S{i}", i => SyntheticBars.SeededRandomWalk(PrimarySeed + i, BarCount, StartPrice), StringComparer.Ordinal);

        (IIndicatorResult Result, decimal?[] Main) Calculate(int count)
        {
            var bars = universe.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<CandleData>)pair.Value.Take(count).ToList(), StringComparer.Ordinal);
            var indicator = new CoreMcClellanOscillatorIndicator { UniverseGroupId = "6f9619ff-8b86-d011-b42d-00c04fc964ff" };
            indicator.SetUniverseBreadth(MarketBreadthCalculator.Calculate(bars, indicator.BreadthParameters), TimeFrame.D1);
            IIndicatorResult result = indicator.Calculate(ToCore(universe["S0"]).Take(count).ToArray());
            return (result, result.MainValues.ToArray());
        }

        (IIndicatorResult full, decimal?[] main) = Calculate(BarCount);

        Assert.Contains(main, v => v is not null);
        Assert.NotEqual(full.GetSeries(CoreMcClellanOscillatorIndicator.SummationIndexSeriesName), main);
        Assert.NotEqual(full.GetSeries(CoreMcClellanOscillatorIndicator.AdLineSeriesName), main);
        for (int count = 2; count <= 120; count++)
        {
            Assert.Equal(main.Take(count), Calculate(count).Main);
        }
    }

    /// <summary>
    /// A registered source indicator or period driver stores the output series name. The type name is not a series of the result, so it must read
    /// the main series; a name stored before ("PlusDI") must keep reading that series.
    /// </summary>
    [Theory]
    [InlineData("ADX", IndicatorResult.MainSeriesName)]
    [InlineData("PlusDI", "PlusDI")]
    public async Task AChainedIndicatorReadsTheSeriesItsUpstreamNameMeans(string storedName, string seriesRead)
    {
        CoreCandleData[] candles = Walk(PrimarySeed);
        CoreIndicatorSettings adx = IndicatorFactory.Default.Create(IndicatorType.ADX)!.GetDefaultSettings();
        adx.Id = "upstream";
        adx.OutputSeriesName = storedName;
        CoreIndicatorSettings sma = IndicatorFactory.Default.Create(IndicatorType.SMA)!.GetDefaultSettings();
        sma.Id = "chained";
        sma.SourceIndicatorId = adx.Id;
        adx.IsEnabled = sma.IsEnabled = true;

        var pipeline = new AnalysisPipelineService(pythonService: null, indicatorFactory: IndicatorFactory.Default);
        Dictionary<string, IIndicatorResult> results = await pipeline.CalculateIndicatorsAsync(candles, new[] { adx, sma });

        IReadOnlyList<decimal?> input = seriesRead == IndicatorResult.MainSeriesName ? results[adx.Id].MainValues : results[adx.Id].GetSeries(seriesRead);
        IReadOnlyList<decimal?> expected = IndicatorFactory.Default.Create(IndicatorType.SMA)!.CalculateSeries(input).MainValues;
        Assert.Contains(expected, v => v is not null);
        Assert.Equal(expected, results[sma.Id].MainValues);
    }

    [Theory]
    [InlineData("PlusDI", "PlusDI")]
    [InlineData("ADX", IndicatorResult.MainSeriesName)]
    [InlineData(IndicatorResult.MainSeriesName, IndicatorResult.MainSeriesName)]
    public void AnEngineConditionReadsTheSeriesItsStoredNameMeans(string storedName, string seriesRead)
    {
        ImmutableArray<CandleData> bars = SyntheticBars.SeededRandomWalk(PrimarySeed, BarCount, StartPrice);
        var side = new BacktestConditionSide { IndicatorType = IndicatorType.ADX, OutputName = storedName };
        var leaf = new BacktestConditionLeaf(new BacktestConditionEntry
        {
            Left = side,
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 0m,
        });
        var group = new BacktestConditionGroup(LogicalOperator.And, ImmutableArray.Create<IBacktestConditionNode>(leaf));

        (IReadOnlyList<StrategyIndicatorRequest> requests, IReadOnlyDictionary<BacktestConditionSide, string> mapping) =
            ConditionSeriesEvaluator.BuildIndicatorRequests(group);
        IndicatorSeriesSet series = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, bars, TimeFrame.D1, requests);

        ICoreIndicator direct = IndicatorFactory.Default.Create(IndicatorType.ADX)!;
        IIndicatorResult result = direct.Calculate(ToCore(bars));
        IReadOnlyList<decimal?> expected = seriesRead == IndicatorResult.MainSeriesName ? result.MainValues : result.GetSeries(seriesRead);

        Assert.Equal(expected[^1], series.ValueAt(mapping[side], BarCount - 1));
    }

    private static CoreCandleData[] ToCore(ImmutableArray<CandleData> bars)
        => bars.Select(b => new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();

    private static CoreCandleData[] Walk(int seed) => ToCore(SyntheticBars.SeededRandomWalk(seed, BarCount, StartPrice));
}
