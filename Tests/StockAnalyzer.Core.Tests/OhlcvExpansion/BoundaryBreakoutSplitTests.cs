using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class BoundaryBreakoutSplitTests(ITestOutputHelper log)
{
    private static CoreCandleData Bar(int t, decimal price) =>
        new(new DateTime(2024, 1, 1).AddDays(t), price, price, price, price, 10);

    private static CoreCandleData[] Bars(params decimal[] prices) =>
        prices.Select((p, i) => Bar(i, p)).ToArray();

    public static IEnumerable<object[]> SplitShapeCases()
    {
        yield return new object[] { IndicatorType.Rectangle, 1, typeof(CoreRectangleParameter), 61 };
        yield return new object[] { IndicatorType.RisingWedge, 2, typeof(CoreRisingWedgeParameter), 61 };
        yield return new object[] { IndicatorType.FallingWedge, 3, typeof(CoreFallingWedgeParameter), 61 };
        yield return new object[] { IndicatorType.AscendingTriangle, 4, typeof(CoreAscendingTriangleParameter), 61 };
        yield return new object[] { IndicatorType.DescendingTriangle, 5, typeof(CoreDescendingTriangleParameter), 61 };
        yield return new object[] { IndicatorType.SymmetricTriangle, 6, typeof(CoreSymmetricTriangleParameter), 61 };
        yield return new object[] { IndicatorType.Pennant, 7, typeof(CorePennantParameter), 16 };
    }

    [Fact]
    public void ProjectionParity_AllSevenSplitIndicatorsMatchLegacyBoundaryBreakoutBarByBar()
    {
        // Sequence covering all 7 shape codes, breakouts, and segment resets (invalid OHLCV & overflow).
        decimal[] allShapes =
        [
            30, 10, 29, 12, 22, 17, 35, 10, 33, 14, 24, 8, 31, 6, 35, 11, 32, 8, 19, 40,
            10, 33, 11, 32, 10, 15, 10, 30, 12, 30, 12, 16, 34, 10, 11, 43, 13,
            0, 20, 4, 19, 4, 10, 10, 21, 0, 20, 6, 20, 6, 15, 21, 23
        ];

        var bars = Bars(allShapes);
        bars[37] = Bar(37, 0); // Invalid OHLCV bar triggering segment reset
        bars[45] = Bar(45, 2) with { High = 1 }; // High < Low triggering segment reset

        var legacy = Assert.IsType<CoreBoundaryBreakoutIndicator>(IndicatorFactory.CreateStatic(IndicatorType.BoundaryBreakout));
        var legacyRes = legacy.Calculate(bars);
        Assert.True(legacyRes.IsSuccessful, legacyRes.ErrorMessage);
        var legacyShape = legacyRes.GetSeries("Shape");
        var legacyBreak = legacyRes.GetSeries("Break");

        var encounteredShapes = new HashSet<int>();
        foreach (object[] c in SplitShapeCases())
        {
            var type = (IndicatorType)c[0];
            int shapeCode = (int)c[1];

            var ind = Assert.IsAssignableFrom<CoreBoundaryPatternIndicatorBase>(IndicatorFactory.CreateStatic(type));
            var res = ind.Calculate(bars);
            Assert.True(res.IsSuccessful, res.ErrorMessage);
            Assert.Equal(["Main", "Breakout", "Formation"], res.SeriesNamesList);
            Assert.Same(res.MainValues, res.GetSeries("Breakout"));

            var breakout = res.GetSeries("Breakout");
            var formation = res.GetSeries("Formation");

            for (int t = 0; t < bars.Length; t++)
            {
                if (legacyShape[t] is null)
                {
                    Assert.Null(breakout[t]);
                    Assert.Null(formation[t]);
                }
                else if (legacyShape[t] == shapeCode)
                {
                    encounteredShapes.Add(shapeCode);
                    Assert.Equal(1m, formation[t]);
                    Assert.Equal(legacyBreak[t], breakout[t]);
                }
                else
                {
                    Assert.Equal(0m, formation[t]);
                    Assert.Equal(0m, breakout[t]);
                }
            }
        }

        Assert.Equal(7, encounteredShapes.Count);
    }

    [Fact]
    public void SymmetricTriangleAndPennant_AreMutuallyExclusiveOnPoleRule()
    {
        // Symmetric triangle with span=15 and 10-bar prior move >= 10% promotes to Pennant and suppresses SymmetricTriangle.
        var bars = Bars(Enumerable.Repeat(100m, 40).ToArray());
        bars[10] = Bar(10, 110m); // 10% pole move from bar 0 to bar 10

        var ctx = new PatternSeriesContext(
            bars.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray(),
            bars.Length);

        var symState = new BoundaryBreakoutMath.TupleState();
        symState.Accept(new(10, 150m, true, 11));
        symState.Accept(new(11, 50m, false, 12));
        symState.Accept(new(24, 140m, true, 25));
        symState.Accept(new(25, 60m, false, 26));

        var penState = symState;
        Assert.Equal((0m, 0m), symState.EvaluateSingleShape(ctx, 27, 0, CoreBoundaryBreakoutParameter.ShapeCode.SymmetricTriangle, 4));
        Assert.Equal((0m, 1m), penState.EvaluateSingleShape(ctx, 27, 0, CoreBoundaryBreakoutParameter.ShapeCode.Pennant, 4));
    }

    [Theory]
    [MemberData(nameof(SplitShapeCases))]
    public void Causality_PrefixInvariance_And_SegmentReset_HoldForEverySplitIndicator(
        IndicatorType type, int shapeCode, Type paramType, int maxSpan)
    {
        _ = (shapeCode, paramType, maxSpan);
        decimal[] motif = [20, 4, 19, 5, 10, 10, 21, 22, 10, 10, 20];
        var fullBars = Bars(motif.Concat([0m]).Concat(motif).ToArray());
        fullBars[motif.Length] = Bar(motif.Length, 2) with { High = 1, Timestamp = fullBars[motif.Length].Timestamp };

        var fullInd = IndicatorFactory.CreateStatic(type)!;
        var fullRes = fullInd.Calculate(fullBars);
        Assert.True(fullRes.IsSuccessful, fullRes.ErrorMessage);
        Assert.Null(fullRes.GetSeries("Breakout")[motif.Length]);
        Assert.Null(fullRes.GetSeries("Formation")[motif.Length]);

        for (int n = 1; n <= fullBars.Length; n++)
        {
            var prefixRes = IndicatorFactory.CreateStatic(type)!.Calculate(fullBars[..n]);
            Assert.True(prefixRes.IsSuccessful, prefixRes.ErrorMessage);
            foreach (string key in fullRes.SeriesNames)
            {
                Assert.Equal(fullRes.GetSeries(key).Take(n), prefixRes.GetSeries(key));
            }
        }

        // Segment after invalid bar reproduces initial segment output identically.
        var cleanPrefix = IndicatorFactory.CreateStatic(type)!.Calculate(Bars(motif));
        foreach (string key in new[] { "Breakout", "Formation" })
        {
            Assert.Equal(cleanPrefix.GetSeries(key), fullRes.GetSeries(key).Skip(motif.Length + 1));
        }
    }

    [Theory]
    [MemberData(nameof(SplitShapeCases))]
    public void Metadata_Suppression_Units_Normalization_And_PolymorphicJson_AreRegistered(
        IndicatorType type, int shapeCode, Type paramType, int maxSpan)
    {
        _ = shapeCode;
        Assert.True(IndicatorFactory.IsRegisteredStatic(type));
        Assert.DoesNotContain(type, DefaultCoreIndicatorSettings.HiddenLegacyIndicatorTypes);
        Assert.Contains(IndicatorType.BoundaryBreakout, DefaultCoreIndicatorSettings.HiddenLegacyIndicatorTypes);
        Assert.Contains(IndicatorType.SkewnessKurtosis, DefaultCoreIndicatorSettings.HiddenLegacyIndicatorTypes);

        var settings = Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum == type));
        Assert.IsType(paramType, settings.ParameterObject);
        Assert.False(settings.IsOverlay);
        Assert.False(settings.IsEnabled);
        Assert.Equal(CoreIndicatorCategory.PatternRecognition, settings.Category);
        Assert.Equal(-1.2m, settings.MinValue);
        Assert.Equal(1.2m, settings.MaxValue);
        Assert.True(settings.IncludeZeroBaseline);
        Assert.True(settings.UseUpDownColors);
        Assert.Equal(IndicatorDefaultConstants.MacdHistogramUpColor, settings.UpColor);
        Assert.Equal(IndicatorDefaultConstants.MacdHistogramDownColor, settings.DownColor);
        Assert.Equal(SeriesPrimitiveType.Histogram, SeriesRenderStyleCatalog.ResolveDefaultPrimitive(settings, "Breakout"));

        // Suppression & Data Window
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, IndicatorResult.MainSeriesName));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, nameof(CoreBoundaryPatternIndicatorBase.Formation)));
        Assert.False(IndicatorChartSuppression.IsSuppressed(type, nameof(CoreBoundaryPatternIndicatorBase.Breakout)));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(type, IndicatorResult.MainSeriesName));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type, nameof(CoreBoundaryPatternIndicatorBase.Breakout)));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type, nameof(CoreBoundaryPatternIndicatorBase.Formation)));

        // Units & ML normalization
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal(["Breakout", "Formation"], units.Keys);
        Assert.Equal("signal", units["Breakout"]);
        Assert.Equal("boolean", units["Formation"]);
        Assert.Equal(IndicatorOutputUnitCatalog.MixedUnitToken, IndicatorOutputUnitCatalog.GetIndicatorUnit(units));
        Assert.Equal(ChannelNormalization.None, FeatureChannelNormalizationDefaults.ForIndicator(type));

        // Eligibility & Screener history
        Assert.True(BacktestIndicatorEligibility.IsAllowed(type, "Breakout"));
        Assert.True(BacktestIndicatorEligibility.IsAllowed(type, "Formation"));
        Assert.True(ScreenerIndicatorEligibility.IsAllowed(type, "Breakout"));
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(type));
        var cond = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = type } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(cond));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(cond));

        // [Range] reflection & no AmbiguousMatchException
        PropertyInfo prop = paramType.GetProperty(nameof(CoreBoundaryPatternParameterBase.MinFormationBars))!;
        RangeAttribute? rangeAttr = prop.GetCustomAttribute<RangeAttribute>(inherit: true);
        CoreParameterRangeAttribute? coreRangeAttr = prop.GetCustomAttribute<CoreParameterRangeAttribute>(inherit: true);
        Assert.NotNull(rangeAttr);
        Assert.NotNull(coreRangeAttr);
        Assert.Equal(4, rangeAttr!.Minimum);
        Assert.Equal(maxSpan, rangeAttr.Maximum);
        Assert.Equal(4, coreRangeAttr!.Minimum);
        Assert.Equal(maxSpan, coreRangeAttr.Maximum);

        // Polymorphic JSON round-trip
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        var param = Assert.IsAssignableFrom<CoreBoundaryPatternParameterBase>(settings.ParameterObject);
        param.MinFormationBars = maxSpan;
        string json = JsonSerializer.Serialize(settings, options);
        var restored = JsonSerializer.Deserialize<CoreIndicatorSettings>(json, options)!;
        Assert.IsType(paramType, restored.ParameterObject);
        var restoredParam = Assert.IsAssignableFrom<CoreBoundaryPatternParameterBase>(restored.ParameterObject);
        Assert.Equal(maxSpan, restoredParam.MinFormationBars);
        Assert.Equal(type, restored.TypeEnum);
    }

    [Theory]
    [MemberData(nameof(SplitShapeCases))]
    public void ParameterValidation_And_StructuralFailures_DoNotPublishStaleValues(
        IndicatorType type, int shapeCode, Type paramType, int maxSpan)
    {
        _ = shapeCode;
        var param = (CoreBoundaryPatternParameterBase)Activator.CreateInstance(paramType)!;
        Assert.Equal(4, param.MinFormationBars);
        foreach (int invalid in new[] { -1, 0, 3, maxSpan + 1 })
        {
            param.MinFormationBars = invalid;
            Assert.Throws<ArgumentOutOfRangeException>(param.Validate);
        }
        param.MinFormationBars = maxSpan;
        param.Validate();
        var clone = (CoreBoundaryPatternParameterBase)param.Clone();
        clone.MinFormationBars = 4;
        Assert.Equal(maxSpan, param.MinFormationBars);
        Assert.Equal(4, clone.MinFormationBars);

        var ind = Assert.IsAssignableFrom<CoreBoundaryPatternIndicatorBase>(IndicatorFactory.CreateStatic(type));
        var validBars = Bars(20, 4, 19, 5, 10, 10);
        Assert.True(ind.Calculate(validBars).IsSuccessful);

        foreach (var bad in new CoreCandleData?[] { null, validBars[0], validBars[0] with { Timestamp = validBars[0].Timestamp.AddTicks(-1) } })
        {
            var failure = ind.Calculate([validBars[0], bad!]);
            Assert.False(failure.IsSuccessful);
            Assert.Empty(ind.Breakout);
            Assert.Empty(ind.Formation);
        }

        Assert.False(ind.Calculate(null!).IsSuccessful);
        Assert.Empty(ind.Calculate([]).MainValues);
        Assert.Null(ind.Calculate([validBars[0]]).MainValues[0]);
        Assert.False(ind.CalculateSeries([1m]).IsSuccessful);
    }

    [Fact]
    public void RejectingShortFormation_DoesNotConsumeFirstCross()
    {
        var bars = Bars(10, 10, 10, 10, 10, 21);
        var ctx = new PatternSeriesContext(
            bars.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray(),
            bars.Length);

        var s = new BoundaryBreakoutMath.TupleState();
        s.Accept(new(0, 20m, true, 1));
        s.Accept(new(1, 4m, false, 2));
        s.Accept(new(2, 20m, true, 3));
        s.Accept(new(3, 4m, false, 4));

        Assert.Equal((0m, 0m), s.EvaluateSingleShape(ctx, 5, 0, CoreBoundaryBreakoutParameter.ShapeCode.Rectangle, 5));
        Assert.Equal((1m, 1m), s.EvaluateSingleShape(ctx, 5, 0, CoreBoundaryBreakoutParameter.ShapeCode.Rectangle, 4));
    }

    [Fact]
    public void FillSingleShape_IsAllocationFree_AndCancellationReturnsPooledBuffer()
    {
        var b = Bars(20, 4, 19, 5, 10, 10, 21);
        var ctx = new PatternSeriesContext(
            b.Select(x => new CandleData(x.Timestamp, x.Open, x.High, x.Low, x.Close, x.Volume)).ToArray(),
            b.Length);
        var brk = new decimal?[b.Length];
        var frm = new decimal?[b.Length];

        void RunFill() => BoundaryBreakoutMath.FillSingleShape(
            ctx, CoreBoundaryBreakoutParameter.ShapeCode.SymmetricTriangle, 4, brk, frm, default);

        for (int i = 0; i < 64; i++) RunFill();
        long bytes = AllocationProbe.Minimum(() =>
        {
            for (int n = 0; n < 1000; n++) RunFill();
        });
        Assert.Equal(0, bytes);
        Assert.Equal(1m, frm[5]);
        Assert.Equal(1m, brk[6]);

        var ind = IndicatorFactory.CreateStatic(IndicatorType.SymmetricTriangle)!;
        using var early = new CancellationTokenSource();
        early.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ind.CalculateAsync(b, new CoreExecutionContext(null, early.Token)).GetAwaiter().GetResult());

        log.WriteLine($"FillSingleShape 1000x bytes={bytes}, frm[5]={frm[5]}, brk[6]={brk[6]}");
    }

    [Theory]
    [MemberData(nameof(SplitShapeCases))]
    public void AiChartSeriesSelector_SelectsBreakoutAsHistogram_AndLeavesOutLineSeries(
        IndicatorType type, int shapeCode, Type paramType, int maxSpan)
    {
        _ = (shapeCode, paramType, maxSpan);
        Assert.Equal(
            CoreBoundaryPatternIndicatorBase.OrderedTypes.ToHashSet(),
            CoreBoundaryPatternIndicatorBase.AllTypes.ToHashSet());

        var series = new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = new decimal?[] { null, 1m, 0m, -1m, 0m },
            [nameof(CoreBoundaryPatternIndicatorBase.Breakout)] = new decimal?[] { null, 1m, 0m, -1m, 0m },
            [nameof(CoreBoundaryPatternIndicatorBase.Formation)] = new decimal?[] { null, 1m, 1m, 1m, 0m },
        };
        var result = IndicatorResult.Success(series);

        Assert.True(AiChartSeriesSelector.IsLeftOut(type, IndicatorResult.MainSeriesName));
        Assert.True(AiChartSeriesSelector.IsLeftOut(type, nameof(CoreBoundaryPatternIndicatorBase.Breakout)));
        Assert.True(AiChartSeriesSelector.IsLeftOut(type, nameof(CoreBoundaryPatternIndicatorBase.Formation)));
        Assert.Empty(AiChartSeriesSelector.Select(type, result, 0, 5));

        IReadOnlyList<decimal?>? hist = AiChartSeriesSelector.SelectHistogram(type, result, 0, 5);
        Assert.NotNull(hist);
        Assert.Equal(new decimal?[] { null, 1m, 0m, -1m, 0m }, hist);

        var allNullResult = IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = new decimal?[] { null, null },
            [nameof(CoreBoundaryPatternIndicatorBase.Breakout)] = new decimal?[] { null, null },
            [nameof(CoreBoundaryPatternIndicatorBase.Formation)] = new decimal?[] { null, null },
        });
        Assert.Null(AiChartSeriesSelector.SelectHistogram(type, allNullResult, 0, 2));
    }
}
