using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Chart;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class NativeIndicatorGeometryTests(ITestOutputHelper output)
{
    private static readonly DateTime Start = new(2024, 1, 2);
    private static readonly CoreCandleData[] Bars =
    [
        new(Start, 100m, 102m, 99m, 101m, 10),
        new(Start.AddDays(1), 101m, 116m, 100m, 115m, 20),
        new(Start.AddDays(3), 115m, 120m, 110m, 112m, 30),
        new(Start.AddDays(4), 112m, 125m, 110m, 124m, 40),
    ];

    [Fact]
    public void CandidateCatalogMatchesTheUnchangedTwelveWithoutAdvertisingSupport()
    {
        var entries = IndicatorGeometryCatalog.Capabilities;
        Assert.Equal(12, entries.Count);
        Assert.Equal(AiChartUndrawableTypes.All.Order(), entries.Keys.Order());
        Assert.Equal(BlockChartOverlayTypes.All.Order(), entries.Values.Where(c => c.Kind == NativeGeometryKind.TimeBarSteps).Select(c => c.Type).Order());
        Assert.Equal(3, entries.Count(p => !IndicatorFactory.Default.IsRegistered(p.Key)));
        Assert.False(AiChartUndrawableTypes.Contains(IndicatorType.ParabolicSAR));
        Assert.False(AiChartUndrawableTypes.Contains(IndicatorType.Ichimoku));
        Assert.False(entries.ContainsKey(IndicatorType.ParabolicSAR));
        Assert.False(entries.ContainsKey(IndicatorType.Ichimoku));
        Assert.Equal(NativeGeometryDisposition.OutsideCatalog, Evaluate(IndicatorType.Ichimoku, Evidence(IndicatorType.Volume)).Disposition);
        Assert.Equal("UNSUPPORTED_INDICATOR_RENDERING", NativeGeometryDecision.NotRenderableCode);
        var dll = typeof(IndicatorGeometryCatalog).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; arch={System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; pid={Environment.ProcessId}; Core MVID={dll.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(dll.Location)))}");
    }

    [Fact]
    public void VolumeUsesActualRawBarVolumesAndDoesNotUsePriceOrLegacyPanelAsASubstitute()
    {
        var type = IndicatorType.Volume;
        IIndicatorResult actual = Calculate(type);
        var e = Evidence(type, actual);
        Assert.Equal(new decimal?[] { 10m, 20m, 30m, 40m }, actual.MainValues);
        Assert.Equal(NativeGeometryKind.VolumeBars, IndicatorGeometryCatalog.Capabilities[type].Kind);
        Assert.Equal(NativeGeometryDisposition.RendererNotImplemented, Evaluate(type, e).Disposition);
        Assert.Equal(NativeGeometryDisposition.PanelMismatch, Evaluate(type, e with { Panel = NativeGeometryPanel.Price }).Disposition);
        Assert.Equal(NativeGeometryDisposition.UnitMismatch, Evaluate(type, e with { AxisUnit = NativeGeometryUnit.Price }).Disposition);
        Assert.Equal(NativeGeometryDisposition.MissingInput, Evaluate(type, e with { TimeBars = null }).Disposition);
        Assert.Equal(NativeGeometryDisposition.InvalidInput, Evaluate(type,
            e with { Calculation = IndicatorResult.Success(new decimal?[] { 10m, 21m, 30m, 40m }) }).Disposition);
        Assert.Equal(NativeGeometryDisposition.UnavailableInput, Evaluate(type,
            e with { Calculation = IndicatorResult.Failure("fixture") }).Disposition);
        Assert.True(AiChartUndrawableTypes.Contains(type));
    }

    [Theory]
    // VP's 50 equal bins at 0.52 price width: the four candles touch 6, 32, 20, 29 bins respectively.
    // Existing integer distribution gives 6*1 + 32*0 + 20*1 + 29*1 = 55.
    [InlineData(IndicatorType.VolumeProfile, (int)NativeGeometryKind.VolumeBins, (int)NativeGeometryUnit.Volume, 55)]
    [InlineData(IndicatorType.TimeAtPrice, (int)NativeGeometryKind.ResidenceTimeBins, (int)NativeGeometryUnit.Bars, 4)]
    public void ProfilesRequireAuthoritativeCurrentViewportRatherThanPlainPocNumbers(
        IndicatorType type, int kind, int quantity, int expectedTotal)
    {
        var candidate = IndicatorGeometryCatalog.Capabilities[type];
        const string key = "synthetic-view";
        var actual = type == IndicatorType.VolumeProfile
            ? VolumeProfileViewportCalculator.Calculate(key, Bars, 0, Bars.Length, TimeframeType.Daily, new())
            : TimeAtPriceViewportCalculator.Calculate(key, Bars, 0, Bars.Length, TimeframeType.Daily, new());
        Assert.Equal((NativeGeometryKind)kind, candidate.Kind);
        Assert.Equal(NativeGeometryUnit.Price, candidate.AxisUnit);
        Assert.Equal((NativeGeometryUnit)quantity, candidate.HorizontalQuantity);
        Assert.Equal(VolumeProfileResultStatus.Success, actual.Status);
        Assert.Equal((long)expectedTotal, actual.Segments.SelectMany(s => s.Bins).Sum(b => b.TotalVolume));
        var e = Evidence(type, Calculate(type));
        Assert.Equal(NativeGeometryDisposition.MissingInput, Evaluate(type, e).Disposition);
        e = e with { ViewportProfile = actual };
        Assert.Equal(NativeGeometryDisposition.MissingProvenance, Evaluate(type, e).Disposition);
        Assert.Equal(NativeGeometryDisposition.StaleGeneration, Evaluate(type, e, Domain() with { ViewportRequestKey = "previous" }).Disposition);
        Assert.Equal(NativeGeometryDisposition.NonCausalInput, Evaluate(type, e, Domain() with { ViewportRequestKey = key }).Disposition);
        output.WriteLine($"{type}: unit of bins={candidate.AxisUnit}, horizontal measure={quantity}, total expected={expectedTotal}, actual={actual.Segments.SelectMany(s => s.Bins).Sum(b => b.TotalVolume)}; shape not implemented");
    }

    [Theory]
    [InlineData(IndicatorType.Renko)]
    [InlineData(IndicatorType.Kagi)]
    [InlineData(IndicatorType.PointAndFigure)]
    [InlineData(IndicatorType.ThreeLineBreak)]
    public void BlockIndicatorsAreTimeBarStepsWithMaskedAlignedValues(IndicatorType type)
    {
        var candidate = IndicatorGeometryCatalog.Capabilities[type];
        Assert.Equal(NativeGeometryKind.TimeBarSteps, candidate.Kind);
        var values = new decimal?[] { null, 110m, null, 120m };
        var e = Evidence(type, IndicatorResult.Success(values));
        Assert.Equal(NativeGeometryDisposition.UnverifiedContract, Evaluate(type, e).Disposition);
        var block = new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = values,
            [nameof(CoreBlockChartOverlayIndicatorBase.Reversal)] = new decimal?[] { null, 90m, null, 100m },
            [IndicatorSeriesNames.UpTrendFlag] = new decimal?[] { null, 1m, null, 0m },
        };
        string update = CoreBlockChartOverlayIndicatorBase.UpdateSeriesName;
        bool expectsUpdate = type is IndicatorType.Renko or IndicatorType.PointAndFigure;
        if (expectsUpdate)
        {
            Assert.Equal(NativeGeometryDisposition.UnverifiedContract, Evaluate(type, e with
            {
                Calculation = IndicatorResult.Success(block),
            }).Disposition);
            block[update] = new decimal?[] { 111m, 120m, null, null };
            Assert.Equal(NativeGeometryDisposition.InvalidInput, Evaluate(type, e with
            {
                Calculation = IndicatorResult.Success(block),
            }).Disposition);
            block[update] = new decimal?[] { null, 120m, null, null };
        }
        else
        {
            block[update] = new decimal?[] { null, 120m, null, null };
            Assert.Equal(NativeGeometryDisposition.InvalidInput, Evaluate(type, e with
            {
                Calculation = IndicatorResult.Success(block),
            }).Disposition);
            block.Remove(update);
        }

        Assert.Equal(NativeGeometryDisposition.RendererNotImplemented, Evaluate(type, e with
        {
            Calculation = IndicatorResult.Success(block),
        }).Disposition);
        block[IndicatorSeriesNames.UpTrendFlag] = new decimal?[] { 0m, 1m, null, 2m };
        Assert.Equal(NativeGeometryDisposition.InvalidInput, Evaluate(type, e with
        {
            Calculation = IndicatorResult.Success(block),
        }).Disposition);
        Assert.Equal(new decimal?[] { null, 110m, null, 120m }, values);
        Assert.Equal(NativeGeometryDisposition.InvalidInput,
            Evaluate(type, e with { Calculation = IndicatorResult.Success(new decimal?[] { null, 110m }) }).Disposition);
        Assert.Equal(NativeGeometryDisposition.UnsupportedChartDomain,
            IndicatorGeometryCatalog.Evaluate(type, Chart(ChartType.Renko), Domain(), e).Disposition);
    }

    [Theory]
    [InlineData(IndicatorType.RenkoOverlay)]
    [InlineData(IndicatorType.KagiOverlay)]
    [InlineData(IndicatorType.PointAndFigureOverlay)]
    public void PlaceholderAliasesStayEnumeratedButUnregistered(IndicatorType type)
    {
        Assert.False(BlockChartOverlayTypes.Contains(type));
        Assert.False(IndicatorFactory.Default.IsRegistered(type));
        var e = Evidence(IndicatorType.Volume);
        Assert.Equal(NativeGeometryKind.Unverified, IndicatorGeometryCatalog.Capabilities[type].Kind);
        Assert.Equal(NativeGeometryDisposition.UnregisteredIndicator, Evaluate(type, e).Disposition);
    }

    [Fact]
    public void ActualThreeLineBreakTimeSeriesPassesEligibilityWithoutRendering()
    {
        var type = IndicatorType.ThreeLineBreak;
        var factory = IndicatorFactory.CreateStatic(type, new CoreThreeLineBreakChartParameter { NumberOfLines = 3, MinimumMove = 0m });
        Assert.NotNull(factory);
        var actual = factory.Calculate(Bars);
        Assert.Equal(Bars.Length, actual.MainValues.Count);
        Assert.Contains(actual.MainValues, value => value.HasValue);
        var assessed = Evaluate(type, Evidence(type, actual));
        Assert.True(assessed.HasEligibleEvidence);
        Assert.Equal(NativeGeometryDisposition.RendererNotImplemented, assessed.Disposition);
    }

    [Fact]
    public void MarketStructureShiftIsCanonicallyNonCausalEvenWithACallerStamp()
    {
        var type = IndicatorType.MarketStructureShift;
        Assert.Equal(NativeGeometryKind.MarketStructureMarks, IndicatorGeometryCatalog.Capabilities[type].Kind);
        var claimed = Evidence(type);
        Assert.Equal(NativeGeometryCausalEvidence.Causal, claimed.Provenance!.Causality);
        Assert.Equal(NativeGeometryDisposition.NonCausalInput, Evaluate(type, claimed).Disposition);
        Assert.Equal(NativeGeometryDisposition.NonCausalInput, Evaluate(type, claimed with { Calculation = Calculate(type) }).Disposition);
        Assert.False(Evaluate(type, claimed).HasEligibleEvidence);
    }

    [Fact]
    public void GranvilleKeepsMovingAverageAndSignalCodesInTheirDistinctDomains()
    {
        var type = IndicatorType.GranvilleLaw;
        var noSignal = IndicatorResult.Success(new decimal?[] { null, 110m, 112m, 114m });
        Assert.Equal(NativeGeometryDisposition.MissingInput, Evaluate(type, Evidence(type, noSignal)).Disposition);
        var onlyMa = IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>> { { "MA", noSignal.MainValues } });
        Assert.Equal(NativeGeometryDisposition.RendererNotImplemented, Evaluate(type, Evidence(type, onlyMa)).Disposition);
        var good = new Dictionary<string, IReadOnlyList<decimal?>>
        {
            { "MA", noSignal.MainValues },
            { "Signals", new decimal?[] { null, (int)GranvilleLawSignalType.Buy1_NewBuy, 0m, (int)GranvilleLawSignalType.Sell1_NewSell } },
        };
        var e = Evidence(type, IndicatorResult.Success(good));
        Assert.Equal(NativeGeometryDisposition.RendererNotImplemented, Evaluate(type, e).Disposition);
        var signals = e with { Panel = NativeGeometryPanel.OptionalSignalSubwindow, AxisUnit = NativeGeometryUnit.SignalOrdinal };
        Assert.Equal(NativeGeometryDisposition.MissingInput, Evaluate(type, signals).Disposition);
        Assert.Equal(NativeGeometryDisposition.PanelMismatch,
            Evaluate(type, signals with { GranvilleSignalSubwindowVisible = false }).Disposition);
        signals = signals with { GranvilleSignalSubwindowVisible = true };
        Assert.Equal(NativeGeometryDisposition.RendererNotImplemented, Evaluate(type, signals).Disposition);
        Assert.Equal(NativeGeometryDisposition.UnitMismatch, Evaluate(type, signals with { AxisUnit = NativeGeometryUnit.Price }).Disposition);
        good["Signals"] = new decimal?[] { null, 1.5m, 0m, -1m };
        Assert.Equal(NativeGeometryDisposition.InvalidInput, Evaluate(type, signals with { Calculation = IndicatorResult.Success(good) }).Disposition);
    }

    [Theory]
    [InlineData(int.MaxValue, 1)]
    [InlineData(1, int.MaxValue)]
    public void ProfileSegmentBoundsFailBeforeArrayAccessWithoutOverflow(int start, int count)
    {
        var type = IndicatorType.VolumeProfile;
        const string key = "synthetic-view";
        var malformed = new VolumeProfileViewportResult
        {
            RequestKey = key,
            Status = VolumeProfileResultStatus.Success,
            Segments = [new VolumeProfileSegment { StartIndex = start, Count = count, StartTime = Bars[0].Timestamp, EndTime = Bars[^1].Timestamp }],
        };
        var e = Evidence(type) with { ViewportProfile = malformed };
        Assert.Equal(NativeGeometryDisposition.InvalidInput, Evaluate(type, e, Domain() with { ViewportRequestKey = key }).Disposition);
    }

    [Fact]
    public void ProvenanceSeparatesMissingWrongOwnerOldGenerationFutureAndUnverifiedCausality()
    {
        var type = IndicatorType.Volume;
        var e = Evidence(type, Calculate(type));
        var good = e.Provenance!;
        Assert.Equal(NativeGeometryDisposition.MissingProvenance, Evaluate(type, e with { Provenance = null }).Disposition);
        Assert.Equal(NativeGeometryDisposition.OwnerMismatch, Evaluate(type, e with { Provenance = good with { CanonicalSymbol = "MSFT" } }).Disposition);
        Assert.Equal(NativeGeometryDisposition.OwnerMismatch, Evaluate(type, e with { Provenance = good with { Timeframe = TimeFrame.W1 } }).Disposition);
        Assert.Equal(NativeGeometryDisposition.StaleGeneration, Evaluate(type, e with { Provenance = good with { Generation = good.Generation - 1 } }).Disposition);
        Assert.Equal(NativeGeometryDisposition.FutureInput, Evaluate(type, e with { Provenance = good with { End = good.End.AddDays(1) } }).Disposition);
        Assert.Equal(NativeGeometryDisposition.NonCausalInput, Evaluate(type, e with { Provenance = good with { Causality = NativeGeometryCausalEvidence.NonCausal } }).Disposition);
        Assert.Equal(NativeGeometryDisposition.UnverifiedCausality, Evaluate(type, e with { Provenance = good with { Causality = NativeGeometryCausalEvidence.Unverified } }).Disposition);
        Assert.Equal(NativeGeometryDisposition.InvalidInput, Evaluate(type, e with { TimeBars = new[] { Bars[0], Bars[2], Bars[1], Bars[3] } }).Disposition);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VolumeImage_UsesDedicatedGuiGeometryAndOnlyTheResolvedVolumeAxis(bool useUpDown)
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            NativeVolumeFixture(useUpDown);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        AiChartImageRequest request = NativeVolumeRequest(typed);
        var legacy = AiChartImageRenderer.Render(request with { IncludeVolume = true }, profile);

        // Existing GUI panel auto-range for visible {10,20,30,0} with zero anchor:
        // (30-0)*0.05 = 1.5, so the resolved axis is [-1.5,31.5]. No recomputation by the Core geometry.
        const decimal min = -1.5m;
        const decimal max = 31.5m;
        var image = AiChartImageRenderer.RenderNativeVolume(request, profile, domain, input, setting, min, max);
        var volume = Assert.Single(image.Panels.Where(p => p.Kind == AiChartPanelKind.Volume));
        Assert.Equal(min, volume.ValueMin);
        Assert.Equal(max, volume.ValueMax);
        Assert.Equal(legacy.Bars, image.Bars);
        Assert.Equal(legacy.Axes, image.Axes);
        Assert.Equal(legacy.Png, AiChartImageRenderer.Render(request with { IncludeVolume = true }, profile).Png);
        Assert.NotEqual(legacy.Png, image.Png);
        Assert.Equal(new decimal?[] { 10m, 20m, 30m, 0m }, input.Calculation!.MainValues);

        double left = image.Axes.PricePlotLeftPx, width = image.Axes.PricePlotRightPx - left;
        double row = volume.TopPx, height = volume.BottomPx - row;
        double Y(decimal value) => row + height * (double)((max - value) / (max - min));
        var transform = new AiChartPlotTransform((int)left, (int)row, (int)width, (int)height, min, max, raw.Length);
        using var raster = SKBitmap.Decode(image.Png);
        Assert.NotNull(raster);
        SKColor[] directional = [new(0x14, 0xA0, 0x50), new(0xCC, 0x20, 0x30), new(0x14, 0xA0, 0x50)];
        SKColor single = new(0x24, 0x40, 0xA8);
        SKColor expectedBackground = profile.Palette.Background.ToSKColor();
        for (int i = 0; i < raw.Length; i++)
        {
            long value = raw[i].Volume;
            double expectedLeft = left + (i + .1d) * width / raw.Length;
            double expectedRight = left + (i + .9d) * width / raw.Length;
            double expectedTop = Y(value);
            double expectedBottom = Y(0m);
            SKRect actual = NativeIndicatorGeometryRenderer.VolumeRect(transform, i, value);
            Assert.InRange(Math.Abs(actual.Left - expectedLeft), 0d, .01d);
            Assert.InRange(Math.Abs(actual.Right - expectedRight), 0d, .01d);
            Assert.InRange(Math.Abs(actual.Top - expectedTop), 0d, .01d);
            Assert.InRange(Math.Abs(actual.Bottom - expectedBottom), 0d, .01d);
            int x = (int)Math.Floor((expectedLeft + expectedRight) / 2d);
            if (value == 0)
                Assert.Equal(expectedBackground, raster.GetPixel(x, (int)Math.Floor(expectedBottom)));
            else
            {
                SKColor expected = useUpDown ? directional[i] : single;
                Assert.Equal(expected, raster.GetPixel(x, (int)Math.Floor((expectedTop + expectedBottom) / 2d)));
                Assert.Equal(expectedBackground, raster.GetPixel((int)Math.Floor(expectedLeft - 2),
                    (int)Math.Floor((expectedTop + expectedBottom) / 2d)));
            }
            output.WriteLine($"native Volume bar={i} value={value} expected=({expectedLeft:R},{expectedTop:R},{expectedRight:R},{expectedBottom:R}) actual={actual}; useUpDown={useUpDown}");
        }

        var dll = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; pid={Environment.ProcessId}; Core MVID={dll.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(dll.Location)))}");
    }

    [Fact]
    public void VolumeImage_RefusesUnsupportedExistingStylesAndWrongSourceWithoutRaster()
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            NativeVolumeFixture(true);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed);
        // An invalid pixel dimension identifies admission ordering without adding a renderer hook.
        var invalidImage = request with { WidthPx = AiChartImageRenderer.MaxImageDimensionPx + 1 };
        void Refused(Action action, string detail)
        {
            var error = Assert.Throws<AiChartRenderException>(action);
            Assert.Equal(NativeGeometryDecision.NotRenderableCode, error.ErrorCode);
            Assert.Contains(detail, error.Message);
        }
        Refused(() => AiChartImageRenderer.RenderNativeVolume(invalidImage, profile, domain with { CanonicalSymbol = "MSFT" },
            input, setting, 0m, 30m), "OwnerMismatch");
        Refused(() => AiChartImageRenderer.RenderNativeVolume(invalidImage, profile, domain with { Cutoff = raw[0].Timestamp },
            input, setting, 0m, 30m), "FutureInput");
        CoreCandleData[] changedBars = raw.ToArray();
        changedBars[0] = raw[0] with { Open = 99m };
        Refused(() => AiChartImageRenderer.RenderNativeVolume(invalidImage, profile, domain, input with { TimeBars = changedBars },
            setting, 0m, 30m), "rendered bar source");
        Refused(() => AiChartImageRenderer.RenderNativeVolume(invalidImage with { IncludeVolume = true }, profile, domain,
            input, setting, 0m, 30m), "panel combination");
        Refused(() => AiChartImageRenderer.RenderNativeVolume(invalidImage, profile, domain, input, setting, 30m, 30m),
            "axis range");
        setting.Offset = 1;
        Refused(() => AiChartImageRenderer.RenderNativeVolume(invalidImage, profile, domain, input, setting, 0m, 30m),
            "unshifted");
        setting.Offset = 0;
        setting.MainRenderPrimitive = SeriesPrimitiveType.Line;
        Refused(() => AiChartImageRenderer.RenderNativeVolume(invalidImage, profile, domain, input, setting, 0m, 30m),
            "histogram");
        setting.MainRenderPrimitive = null;
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => AiChartImageRenderer.RenderNativeVolume(
            invalidImage, profile, domain, input, setting, 0m, 30m, canceled.Token));
    }

    [Fact]
    public void VolumeImage_ClipsExtremeProjectionBeforeNativeFloatAndLeavesFullyOutsideBarsBlank()
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            NativeVolumeFixture(false);
        raw[0] = raw[0] with { Volume = long.MaxValue };
        input = input with { Calculation = IndicatorFactory.CreateStatic(IndicatorType.Volume)!.Calculate(raw) };
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed);
        const decimal tinyMax = 0.0000000000000000000000000001m;
        var image = AiChartImageRenderer.RenderNativeVolume(request, profile, domain, input, setting, 0m, tinyMax);
        var panel = Assert.Single(image.Panels.Where(p => p.Kind == AiChartPanelKind.Volume));
        Assert.Equal(0m, panel.ValueMin);
        Assert.Equal(tinyMax, panel.ValueMax);
        var axes = image.Axes;
        var projection = new AiChartPlotTransform((int)axes.PricePlotLeftPx, (int)panel.TopPx,
            (int)(axes.PricePlotRightPx - axes.PricePlotLeftPx), (int)(panel.BottomPx - panel.TopPx), 0m, tinyMax, raw.Length);
        double unbounded = projection.YPx(long.MaxValue);
        Assert.True(double.IsFinite(unbounded));
        Assert.False(float.IsFinite((float)unbounded));
        SKRect rect = NativeIndicatorGeometryRenderer.VolumeRect(projection, 0, long.MaxValue);
        Assert.Equal((float)panel.TopPx, rect.Top);
        Assert.Equal((float)panel.BottomPx, rect.Bottom);
        var fill = new SKColor(0x24, 0x40, 0xA8);
        int x = (int)Math.Floor(projection.CenterXPx(0));
        using var png = SKBitmap.Decode(image.Png);
        Assert.NotNull(png);
        Assert.Equal(fill, png.GetPixel(x, (int)panel.TopPx + 1));
        Assert.Equal(fill, png.GetPixel(x, (int)panel.BottomPx - 2));

        // Both endpoints of the 20-volume bar and the 0 baseline lie below this resolved panel.
        // It must not leave a row of pixels on the bottom border after clamping.
        var clipped = AiChartImageRenderer.RenderNativeVolume(request, profile, domain, input, setting, 100m, 200m);
        var clippedPanel = Assert.Single(clipped.Panels.Where(p => p.Kind == AiChartPanelKind.Volume));
        var clip = new AiChartPlotTransform((int)axes.PricePlotLeftPx, (int)clippedPanel.TopPx,
            (int)(axes.PricePlotRightPx - axes.PricePlotLeftPx), (int)(clippedPanel.BottomPx - clippedPanel.TopPx),
            100m, 200m, raw.Length);
        SKRect outside = NativeIndicatorGeometryRenderer.VolumeRect(clip, 1, raw[1].Volume);
        Assert.Equal((float)clippedPanel.BottomPx, outside.Top);
        Assert.Equal(outside.Top, outside.Bottom);
        using var clippedPng = SKBitmap.Decode(clipped.Png);
        Assert.NotNull(clippedPng);
        int blankX = (int)Math.Floor(clip.CenterXPx(1));
        SKColor bg = profile.Palette.Background.ToSKColor();
        for (int row = (int)clippedPanel.TopPx + 1; row < (int)clippedPanel.BottomPx; row++)
            Assert.Equal(bg, clippedPng.GetPixel(blankX, row));
        output.WriteLine($"extreme Volume rawY={unbounded:R} rawFloatFinite={float.IsFinite((float)unbounded)}; pane={panel.TopPx:R}..{panel.BottomPx:R}; clipped={rect.Top:R}..{rect.Bottom:R}; outside height={outside.Height:R}");
    }

    private static (CoreCandleData[], NativeGeometryDomain, NativeGeometryInput, CoreIndicatorSettings) NativeVolumeFixture(bool useUpDown)
    {
        CoreCandleData[] bars =
        [
            new(Start, 100m, 102m, 99m, 101m, 10L),
            new(Start.AddDays(1), 102m, 105m, 99m, 100m, 20L),
            new(Start.AddDays(2), 101m, 105m, 99m, 101m, 30L),
            new(Start.AddDays(3), 101m, 105m, 99m, 103m, 0L),
        ];
        var type = IndicatorType.Volume;
        var source = new NativeGeometryProvenance(type, "AAPL", TimeFrame.D1, 77, bars[0].Timestamp,
            bars[^1].Timestamp, NativeGeometryCausalEvidence.Causal);
        var domain = new NativeGeometryDomain("AAPL", TimeFrame.D1, 77, bars[^1].Timestamp);
        var input = new NativeGeometryInput(NativeGeometryPanel.DedicatedVolume, NativeGeometryUnit.Volume,
            source, bars, IndicatorFactory.CreateStatic(type)!.Calculate(bars));
        var setting = new CoreIndicatorSettings
        {
            TypeEnum = type, IsEnabled = true, IsOverlay = false, UseUpDownColors = useUpDown,
            Color = new(255, 0x24, 0x40, 0xA8), UpColor = new(255, 0x14, 0xA0, 0x50), DownColor = new(255, 0xCC, 0x20, 0x30),
        };
        return (bars, domain, input, setting);
    }

    private static CandleData[] Drawn(CoreCandleData[] raw) =>
        raw.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();

    private static ChartRenderProfile NativeVolumeProfile() => ChartRenderProfile.CreateUserSettings(
        new ChartAppearanceSnapshot(new GlobalChartSettings(), AppThemeMode.Light, ThemeColors.Light,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);

    private static AiChartImageRequest NativeVolumeRequest(ChartTypeSeries typed) =>
        new(typed.Candles, 940, 540, AiChartBackground.White, false, LayoutOptions:
            new(Minimal: new(IncludeTimeAxis: false, IncludeLegend: false, IncludeGrid: false)), TypedSeries: typed);

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(-4)]
    [InlineData(0)]
    public void GranvilleImage_UsesActualCalculatedOrdinalAndSavedSlotWithoutDrawingMa(int expected)
    {
        (CoreCandleData[] raw, CoreIndicatorSettings setting, NativeGeometryDomain domain, NativeGeometryInput input) =
            GranvilleFixture(expected);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed);
        var comparableLegacy = AiChartImageRenderer.Render(request, profile);
        IReadOnlyList<decimal?> actualSignals = input.Calculation!.GetSeries("Signals");
        Assert.Null(actualSignals[0]);
        Assert.Equal((decimal)expected, actualSignals[^1]);
        long before = budget.CurrentReservedBytes;
        var result = AiChartImageRenderer.RenderNativeGranvilleSignals(request, profile, domain, input, setting,
            IndicatorDefaultConstants.GranvilleHistogramMin, IndicatorDefaultConstants.GranvilleHistogramMax, budget);
        Assert.Equal(before, budget.CurrentReservedBytes);
        Assert.Equal(2, result.Panels.Count);
        var panel = Assert.Single(result.Panels.Where(p => p.Id == "granville-signals"));
        Assert.Equal(AiChartPanelKind.Oscillator, panel.Kind);
        Assert.Equal(-4m, panel.ValueMin);
        Assert.Equal(4m, panel.ValueMax);
        Assert.Equal(comparableLegacy.Png, AiChartImageRenderer.Render(request, profile).Png);
        Assert.Empty(result.Legend);
        Assert.Equal(raw.Select(c => c.Timestamp), result.Bars.Select(c => c.Date));
        Assert.Equal(raw.Length - 1, result.TypedSeries!.Sources[^1].SourceIndex);
        using var png = SKBitmap.Decode(result.Png);
        Assert.NotNull(png);
        var bg = profile.Palette.Background.ToSKColor();
        double Y(int ordinal) => panel.TopPx + (panel.BottomPx - panel.TopPx) * ((4d - ordinal) / 8d);
        int startX = (int)Math.Floor(result.Bars[0].XPx);
        int x = (int)Math.Floor(result.Bars[^1].XPx);
        Assert.Equal(bg, png.GetPixel(startX, (int)(Y(0) - 3)));
        Assert.Equal(bg, png.GetPixel(startX, (int)(Y(0) + 3)));
        int delta = expected > 0 ? -3 : 3;
        if (expected == 0)
        {
            Assert.Equal(bg, png.GetPixel(x, (int)(Y(0) - 3)));
            Assert.Equal(bg, png.GetPixel(x, (int)(Y(0) + 3)));
        }
        else
        {
            SKColor expectedColor = expected switch
            {
                1 => new(0x41, 0x77, 0xDA),
                -1 => new(0xBD, 0x3C, 0x91),
                4 => IndicatorDefaultConstants.GranvilleBuy4Color.ToSKColor(),
                _ => IndicatorDefaultConstants.GranvilleSell4Color.ToSKColor(),
            };
            Assert.Equal(expectedColor, png.GetPixel(x, (int)Math.Floor((Y(0) + Y(expected)) / 2d)));
            Assert.Equal(bg, png.GetPixel(x, (int)Y(0) - delta));
            if (Math.Abs(expected) == 1)
                Assert.Equal(bg, png.GetPixel(x, (int)Y(expected) + delta));
            double left = result.Axes.PricePlotLeftPx, width = result.Axes.PricePlotRightPx - left;
            float x0 = (float)(left + width / raw.Length / 2d);
            float x1 = (float)(left + width / raw.Length * 1.5d);
            float expectedStrokeWidth = Math.Max(1f, x1 - x0) + 0.5f;
            int edgeInterior = (int)Math.Ceiling(x + 0.5f - expectedStrokeWidth / 2f) + 1;
            Assert.Equal(expectedColor, png.GetPixel(edgeInterior, (int)Math.Floor((Y(0) + Y(expected)) / 2d)));
        }
        output.WriteLine($"Granville actual={actualSignals[^1]}, expected={expected}, warmup={actualSignals[0]?.ToString() ?? "null"}, actual source={result.TypedSeries.Sources[^1].SourceDate:o}; zeroY={Y(0):R}; endY={Y(expected):R}; bytes={result.Png.Length}; lease returned");
        var dll = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; pid={Environment.ProcessId}; Core MVID={dll.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(dll.Location)))}");
    }

    [Fact]
    public void GranvilleImage_RejectsBadOrdinalOrUnavailablePanelBeforeRasterAndClipsResolvedBounds()
    {
        (CoreCandleData[] raw, CoreIndicatorSettings setting, NativeGeometryDomain domain, NativeGeometryInput input) =
            GranvilleFixture(4);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed);
        var bad = request with { WidthPx = AiChartImageRenderer.MaxImageDimensionPx + 1 };
        long before = budget.CurrentReservedBytes;
        var badValues = input.Calculation!.GetSeries("Signals").ToArray();
        badValues[^1] = 1.5m;
        var badInput = input with { Calculation = IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>> { ["Signals"] = badValues }) };
        var error = Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeGranvilleSignals(bad, profile, domain, badInput, setting, -4m, 4m, budget));
        Assert.Equal(NativeGeometryDecision.NotRenderableCode, error.ErrorCode);
        Assert.Contains("InvalidInput", error.Message);
        Assert.Equal(before, budget.CurrentReservedBytes);
        var param = Assert.IsType<CoreGranvilleLawParameter>(setting.ParameterObject);
        param.ShowSubWindowBar = false;
        Assert.Contains("not visible", Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeGranvilleSignals(bad, profile, domain, input, setting, -4m, 4m, budget)).Message);
        param.ShowSubWindowBar = true;
        var result = AiChartImageRenderer.RenderNativeGranvilleSignals(request, profile, domain, input, setting, -1m, 1m, budget);
        Assert.Equal(before, budget.CurrentReservedBytes);
        var panel = Assert.Single(result.Panels.Where(p => p.Id == "granville-signals"));
        Assert.Equal(-1m, panel.ValueMin);
        Assert.Equal(1m, panel.ValueMax);
        int x = (int)Math.Floor(result.Bars[^1].XPx);
        using var png = SKBitmap.Decode(result.Png);
        Assert.NotNull(png);
        Assert.Equal(IndicatorDefaultConstants.GranvilleBuy4Color.ToSKColor(), png.GetPixel(x, (int)panel.TopPx + 2));
        Assert.Equal(profile.Palette.Background.ToSKColor(), png.GetPixel(x, (int)panel.TopPx - 2));

        using var refusedBudget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1);
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeGranvilleSignals(bad, profile, domain, input, setting, -4m, 4m, refusedBudget)).ErrorCode);
        Assert.Equal(0L, refusedBudget.CurrentReservedBytes);
    }

    [Fact]
    public void GranvilleImage_RejectsLegalSignalSubstitutionAndStaleSlopeAgainstActualCurrentCalculation()
    {
        (CoreCandleData[] raw, CoreIndicatorSettings setting, NativeGeometryDomain domain, NativeGeometryInput input) =
            GranvilleFixture(4);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var substituted = input.Calculation!.GetSeries("Signals").ToArray();
        Assert.Equal(4m, substituted[^1]);
        substituted[^1] = -4m;
        var fake = IndicatorResult.Success(new Dictionary<string, IReadOnlyList<decimal?>> { ["Signals"] = substituted });
        long reservedBefore = budget.CurrentReservedBytes;
        Assert.Equal(NativeGeometryDisposition.RendererNotImplemented, IndicatorGeometryCatalog.Evaluate(IndicatorType.GranvilleLaw,
            Chart(ChartType.Candlestick), domain, input with { Calculation = fake }).Disposition);
        var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderNativeGranvilleSignals(
            NativeVolumeRequest(typed), profile, domain, input with { Calculation = fake }, setting, -4m, 4m, budget));
        Assert.Equal(NativeGeometryDecision.NotRenderableCode, error.ErrorCode);
        Assert.Contains("current source and parameters", error.Message);
        Assert.Equal(reservedBefore, budget.CurrentReservedBytes);

        decimal[] closes = [100m, 60m, 100m, 100m, 100m, 100m, 150m, 100m, 80m];
        CoreCandleData[] alternate = closes.Select((p, i) => new CoreCandleData(Start.AddDays(i), p, p, p, p, 100)).ToArray();
        var actualParameters = Assert.IsType<CoreGranvilleLawParameter>(setting.ParameterObject);
        var current = new CoreGranvilleLawIndicator();
        current.Configure(actualParameters);
        var currentResult = current.Calculate(alternate);
        var stale = new CoreGranvilleLawIndicator();
        stale.Configure(new CoreGranvilleLawParameter { MaPeriod = 5, SlopePeriod = 3, DeviationThreshold = 10m, ShowSubWindowBar = true });
        var staleResult = stale.Calculate(alternate);
        Assert.Equal(4m, currentResult.GetSeries("Signals")[^1]); // SMA(8)=106, SMA(6)=110; falling and >10% below
        Assert.Equal(0m, staleResult.GetSeries("Signals")[^1]); // SMA(5)=92; rising with previous price already below SMA
        using var typedAlternate = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(alternate), 0, alternate.Length, budget);
        var currentDomain = domain with { Cutoff = alternate[^1].Timestamp };
        var alternateInput = input with
        {
            TimeBars = alternate, Calculation = staleResult,
            Provenance = input.Provenance! with { End = alternate[^1].Timestamp },
        };
        reservedBefore = budget.CurrentReservedBytes;
        var staleError = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderNativeGranvilleSignals(
            NativeVolumeRequest(typedAlternate), profile, currentDomain, alternateInput, setting, -4m, 4m, budget));
        Assert.Equal(NativeGeometryDecision.NotRenderableCode, staleError.ErrorCode);
        Assert.Contains("current source and parameters", staleError.Message);
        Assert.Equal(reservedBefore, budget.CurrentReservedBytes);
        Assert.NotEmpty(AiChartImageRenderer.RenderNativeGranvilleSignals(NativeVolumeRequest(typedAlternate), profile,
            currentDomain, alternateInput with { Calculation = currentResult }, setting, -4m, 4m, budget).Png);
        Assert.Equal(reservedBefore, budget.CurrentReservedBytes);
        output.WriteLine("Actual same-owner +4 accepted; substituted -4 rejected; same bars slope2 +4 vs slope3 0; stale refused; reservation restored.");
    }

    [Fact]
    public void GranvilleImage_RejectsInvalidSettingsEvenIfDirectProducerAndSuppliedSignalAgree()
    {
        (CoreCandleData[] raw, CoreIndicatorSettings setting, NativeGeometryDomain domain, NativeGeometryInput input) =
            GranvilleFixture(4);
        var parameters = Assert.IsType<CoreGranvilleLawParameter>(setting.ParameterObject);
        parameters.DeviationThreshold = 0m;
        Assert.Throws<ArgumentException>(parameters.Validate);
        var uncheckedProducer = new CoreGranvilleLawIndicator();
        uncheckedProducer.Configure(parameters);
        var uncheckedResult = uncheckedProducer.Calculate(raw);
        Assert.True(uncheckedResult.IsSuccessful);
        Assert.Equal(4m, uncheckedResult.GetSeries("Signals")[^1]);

        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var invalidRaster = NativeVolumeRequest(typed) with { WidthPx = AiChartImageRenderer.MaxImageDimensionPx + 1 };
        long reservedBefore = budget.CurrentReservedBytes;
        var error = Assert.Throws<AiChartRenderException>(() => AiChartImageRenderer.RenderNativeGranvilleSignals(
            invalidRaster, profile, domain, input with { Calculation = uncheckedResult }, setting, -4m, 4m, budget));
        Assert.Equal(NativeGeometryDecision.NotRenderableCode, error.ErrorCode);
        Assert.Contains("Deviation Threshold must be greater than 0", error.Message);
        Assert.Equal(reservedBefore, budget.CurrentReservedBytes);
        output.WriteLine("Direct producer returned +4 despite invalid threshold; authority Validate rejected before raster, reservation delta=0.");
    }

    private static (CoreCandleData[], CoreIndicatorSettings, NativeGeometryDomain, NativeGeometryInput) GranvilleFixture(int expected)
    {
        decimal[] prices = expected switch
        {
            1 => [100, 100, 100, 100, 100, 100, 90, 110],
            -1 => [100, 100, 100, 100, 100, 100, 110, 90],
            4 => [100, 98, 96, 94, 92, 90, 88, 70],
            -4 => [100, 102, 104, 106, 108, 110, 112, 130],
            _ => [100, 100, 100, 100, 100, 100, 100, 100],
        };
        CoreCandleData[] raw = prices.Select((p, i) => new CoreCandleData(Start.AddDays(i), p, p, p, p, 100)).ToArray();
        var parameters = new CoreGranvilleLawParameter { MaPeriod = 5, SlopePeriod = 2, DeviationThreshold = 10m, ShowSubWindowBar = true };
        var setting = new CoreIndicatorSettings { TypeEnum = IndicatorType.GranvilleLaw, IsEnabled = true, ParameterObject = parameters };
        setting.SeriesColors.Add(new SeriesColorConfig { Name = "Buy1", Color = new(255, 0x41, 0x77, 0xDA) });
        setting.SeriesColors.Add(new SeriesColorConfig { Name = "Sell1", Color = new(255, 0xBD, 0x3C, 0x91) });
        var producer = new CoreGranvilleLawIndicator();
        producer.Configure(parameters);
        var domain = new NativeGeometryDomain("AAPL", TimeFrame.D1, 21, raw[^1].Timestamp);
        var provenance = new NativeGeometryProvenance(IndicatorType.GranvilleLaw, "AAPL", TimeFrame.D1, 21,
            raw[0].Timestamp, raw[^1].Timestamp, NativeGeometryCausalEvidence.Causal);
        var input = new NativeGeometryInput(NativeGeometryPanel.OptionalSignalSubwindow, NativeGeometryUnit.SignalOrdinal,
            provenance, raw, producer.Calculate(raw), GranvilleSignalSubwindowVisible: true);
        return (raw, setting, domain, input);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void KagiImage_DrawsArrivalColorStepsAndReversalDotsWithoutBridgingNull(bool useUpDown)
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            KagiImageFixture(useUpDown);
        string reversal = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        var series = input.Calculation!;
        Assert.Equal(new decimal?[] { null, 112m, 118m, null, 106m, 100m, 114m }, series.MainValues);
        Assert.Equal(new decimal?[] { null, 102m, 108m, null, 116m, 110m, 104m }, series.GetSeries(reversal));
        Assert.Equal(new decimal?[] { null, 1m, 1m, null, 0m, 0m, 1m }, series.GetSeries(IndicatorSeriesNames.UpTrendFlag));
        Assert.False(series.HasSeries(CoreBlockChartOverlayIndicatorBase.UpdateSeriesName));
        Assert.False(BlockChartOverlayMapper.IsValidBar(raw[3]));

        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        var source = Drawn(raw);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), source, 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed);
        var old = AiChartImageRenderer.Render(request, profile);
        long before = budget.CurrentReservedBytes;
        var actual = AiChartImageRenderer.RenderNativeKagi(request, profile, domain, input, setting, budget);
        Assert.Equal(before, budget.CurrentReservedBytes);
        Assert.Single(actual.Panels);
        Assert.Empty(actual.Legend);
        Assert.Equal(raw.Select(c => c.Timestamp), actual.TypedSeries!.Sources.Select(value => value.SourceDate));
        Assert.Equal(old.Png, AiChartImageRenderer.Render(request, profile).Png);
        Assert.Equal(AiChartRenderException.UnsupportedIndicatorCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.Render(request with
            {
                // The prior standalone indicator gateway performs the original
                // unsupported-indicator check; a typed candle route is not that gateway.
                TypedSeries = null,
                LayoutOptions = request.LayoutOptions! with { SeriesType = AiChartPrimarySeriesType.None },
                Overlays = [new("kagi", IndicatorType.Kagi, null, [])]
            }, profile)).ErrorCode);

        var axes = actual.Axes;
        double X(int i) => axes.PricePlotLeftPx + (i + .5d) * (axes.PricePlotRightPx - axes.PricePlotLeftPx) / raw.Length;
        double Y(decimal y) => axes.PricePlotBottomPx - (axes.PricePlotBottomPx - axes.PricePlotTopPx)
            * (double)((y - axes.PriceMin) / (axes.PriceMax - axes.PriceMin));
        for (int i = 0; i < raw.Length; i++)
            Assert.InRange(Math.Abs(actual.Bars[i].XPx - X(i)), 0d, .01d);
        using var png = SKBitmap.Decode(actual.Png);
        Assert.NotNull(png);
        var up = (useUpDown ? setting.UpColor : setting.Color).ToSKColor();
        var down = (useUpDown ? setting.DownColor : setting.Color).ToSKColor();
        var dot = new SKColor(0x82, 0x26, 0xCE);
        var bg = profile.Palette.Background.ToSKColor();
        SKColor At(double x, double y) => png.GetPixel((int)Math.Floor(x), (int)Math.Floor(y));
        // Different heights distinguish horizontal -> vertical from a diagonal or a vertical -> horizontal step.
        Assert.Equal(up, At((X(1) + X(2)) / 2, Y(112m)));
        Assert.NotEqual(up, At((X(1) + X(2)) / 2, Y(118m)));
        Assert.Equal(up, At(X(2), Y(115m)));
        Assert.Equal(bg, At(X(3), Y(118m)));
        Assert.Equal(bg, At(X(3), Y(106m)));
        Assert.Equal(down, At((X(4) + X(5)) / 2, Y(106m)));
        Assert.Equal(down, At(X(5), Y(103m)));
        Assert.Equal(up, At((X(5) + X(6)) / 2, Y(100m)));
        Assert.Equal(up, At(X(6), Y(107m)));
        Assert.Equal(dot, At(X(1), Y(102m)));
        Assert.Equal(dot, At(X(4), Y(116m)));
        // The arriving vertical runs through the dot center at 104, so the
        // step must overpaint that center; the dot remains at the side of the stroke.
        Assert.Equal(up, At(X(6), Y(104m)));
        Assert.Equal(dot, At(X(6) + 3d, Y(104m)));

        // The underlying source may contain future data, but the selected prefix and its
        // calculation stamps remain the same and never add a point at the future date.
        CandleData[] longer = [..source, new(raw[^1].Timestamp.AddDays(1), 1000m, 1000m, 1000m, 1000m, 1)];
        using var appended = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), longer, 0, raw.Length, budget);
        var causal = AiChartImageRenderer.RenderNativeKagi(NativeVolumeRequest(appended), profile, domain, input, setting, budget);
        Assert.Equal(actual.Png, causal.Png);

        output.WriteLine($"Fixed10 Kagi Close=_,112,118,_,106,100,114; Reversal=_,102,108,_,116,110,104; clip={axes.PricePlotTopPx}..{axes.PricePlotBottomPx}; up/down={useUpDown}; gap slot3; 13 sampled PNG coordinates; no future difference.");
        var dll = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; pid={Environment.ProcessId}; Core MVID={dll.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(dll.Location)))}");
    }

    [Fact]
    public void KagiImage_RefusesForgedOwnerClockBarShapeAndStaleSettingsBeforeRaster()
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            KagiImageFixture(true);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var invalidImage = NativeVolumeRequest(typed) with { WidthPx = AiChartImageRenderer.MaxImageDimensionPx + 1 };
        long before = budget.CurrentReservedBytes;
        void Refuse(NativeGeometryDomain chosen, NativeGeometryInput supplied, string expected)
        {
            var error = Assert.Throws<AiChartRenderException>(() =>
                AiChartImageRenderer.RenderNativeKagi(invalidImage, profile, chosen, supplied, setting, budget));
            Assert.Equal(NativeGeometryDecision.NotRenderableCode, error.ErrorCode);
            Assert.Contains(expected, error.Message);
            Assert.Equal(before, budget.CurrentReservedBytes);
        }

        Refuse(domain with { CanonicalSymbol = "MSFT" }, input, "OwnerMismatch");
        Refuse(domain with { Timeframe = TimeFrame.W1 }, input, "OwnerMismatch");
        Refuse(domain with { Generation = domain.Generation + 1 }, input, "StaleGeneration");
        Refuse(domain with { Cutoff = raw[^2].Timestamp }, input, "FutureInput");
        Refuse(domain, input with { Provenance = input.Provenance! with
            { End = DateTime.SpecifyKind(raw[^1].Timestamp, DateTimeKind.Unspecified) } }, "source clock");
        var alteredBars = raw.ToArray();
        alteredBars[2] = raw[2] with { Volume = raw[2].Volume + 1 };
        Refuse(domain, input with { TimeBars = alteredBars }, "rendered bar source");

        string trendName = IndicatorSeriesNames.UpTrendFlag;
        string reversalName = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        var canonical = input.Calculation!;
        var forgedReversal = canonical.GetSeries(reversalName).ToArray();
        forgedReversal[2] = 109m;
        var forged = new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = canonical.MainValues,
            [reversalName] = forgedReversal,
            [trendName] = canonical.GetSeries(trendName),
        };
        Refuse(domain, input with { Calculation = IndicatorResult.Success(forged) }, "current source and parameters");
        forged[CoreBlockChartOverlayIndicatorBase.UpdateSeriesName] = forgedReversal;
        Refuse(domain, input with { Calculation = IndicatorResult.Success(forged) }, "InvalidInput");

        var parameters = Assert.IsType<CoreKagiChartParameter>(setting.ParameterObject);
        parameters.ManualSize = 20m;
        Refuse(domain, input, "current source and parameters");
        parameters.ManualSize = 0m;
        Refuse(domain, input, "Invalid Kagi parameters");
        parameters.ManualSize = 10m;
        Assert.Equal(NativeGeometryDecision.NotRenderableCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeKagi(invalidImage with { PriceScale = PriceScaleType.Log },
                profile, domain, input, setting, budget)).ErrorCode);
        using var primaryBlock = ChartTypeSeriesBuilder.Build(Chart(ChartType.Kagi), Drawn(raw), 0, raw.Length, budget);
        Assert.Equal(NativeGeometryDecision.NotRenderableCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeKagi(NativeVolumeRequest(primaryBlock), profile, domain, input, setting, budget)).ErrorCode);
    }

    [Fact]
    public void KagiImage_AdmissionDenialAndCancellationCannotPublishOrRetainReservations()
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            KagiImageFixture(true);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var overlayBudget = new ResourceBudgetCoordinator(explicitCeilingBytes: 1);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed) with { WidthPx = AiChartImageRenderer.MaxImageDimensionPx + 1 };
        var refused = Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeKagi(request, profile, domain, input, setting, overlayBudget));
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, refused.ErrorCode);
        Assert.Equal(0L, overlayBudget.CurrentReservedBytes);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        long before = budget.CurrentReservedBytes;
        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
            AiChartImageRenderer.RenderNativeKagi(request, profile, domain, input, setting, budget, canceled.Token));
        Assert.Equal(canceled.Token, error.CancellationToken);
        Assert.Equal(before, budget.CurrentReservedBytes);
    }

    private static (CoreCandleData[], NativeGeometryDomain, NativeGeometryInput, CoreIndicatorSettings) KagiImageFixture(bool useUpDown)
    {
        DateTime start = DateTime.SpecifyKind(Start, DateTimeKind.Utc);
        CoreCandleData[] bars = new decimal[] { 100m, 112m, 118m, 0m, 106m, 100m, 114m }.Select((price, index) =>
            new CoreCandleData(start.AddDays(index), price, price, price, price, 10L)).ToArray();
        var parameters = new CoreKagiChartParameter { SizingMode = ChartSizingMode.Fixed, ManualSize = 10m, RoundingMode = ChartRoundingMode.None };
        var producer = new CoreKagiChartIndicator();
        producer.Configure(parameters);
        var result = producer.Calculate(bars);
        var domain = new NativeGeometryDomain("AAPL", TimeFrame.D1, 31, bars[^1].Timestamp);
        var source = new NativeGeometryProvenance(IndicatorType.Kagi, "AAPL", TimeFrame.D1, 31,
            bars[0].Timestamp, bars[^1].Timestamp, NativeGeometryCausalEvidence.Causal);
        var input = new NativeGeometryInput(NativeGeometryPanel.Price, NativeGeometryUnit.Price, source, bars, result);
        var setting = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.Kagi, ParameterObject = parameters, IsEnabled = true, IsOverlay = true,
            UseUpDownColors = useUpDown, Thickness = 4d, DotSize = 8d,
            Color = new(255, 0x31, 0x43, 0x71), UpColor = new(255, 0x21, 0x8A, 0xD0), DownColor = new(255, 0xCF, 0x52, 0x15),
        };
        setting.SeriesColors.Add(new SeriesColorConfig
            { Name = nameof(CoreBlockChartOverlayIndicatorBase.Reversal),
                TargetSeries = [nameof(CoreBlockChartOverlayIndicatorBase.Reversal)], Color = new(255, 0x82, 0x26, 0xCE) });
        return (bars, domain, input, setting);
    }

    [Fact]
    public void RenkoImage_DrawsExactThresholdStepsUpdateAndReversalWithoutBridgingNull()
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            RenkoImageFixture();
        const string update = CoreBlockChartOverlayIndicatorBase.UpdateSeriesName;
        const string reversal = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        var result = input.Calculation!;
        Assert.Equal(new decimal?[] { null, null, 120m, 130m, null, 100m, 90m, 120m }, result.MainValues);
        Assert.Equal(new decimal?[] { null, null, 90m, 100m, null, 130m, 120m, 90m }, result.GetSeries(reversal));
        Assert.Equal(new decimal?[] { null, null, 130m, 140m, null, 90m, 80m, 130m }, result.GetSeries(update));
        Assert.Equal(new decimal?[] { null, null, 1m, 1m, null, 0m, 0m, 1m }, result.GetSeries(IndicatorSeriesNames.UpTrendFlag));

        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed);
        var old = AiChartImageRenderer.Render(request, profile);
        long before = budget.CurrentReservedBytes;
        var image = AiChartImageRenderer.RenderNativeRenko(request, profile, domain, input, setting, budget);
        Assert.Equal(before, budget.CurrentReservedBytes);
        Assert.Single(image.Panels);
        Assert.Empty(image.Legend);
        Assert.True(old.Axes.PriceMax < 140m);
        Assert.True(image.Axes.PriceMax > 140m);
        Assert.Equal(old.Png, AiChartImageRenderer.Render(request, profile).Png);
        Assert.Equal(AiChartRenderException.UnsupportedIndicatorCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.Render(request with
            {
                TypedSeries = null,
                LayoutOptions = request.LayoutOptions! with { SeriesType = AiChartPrimarySeriesType.None },
                Overlays = [new("renko", IndicatorType.Renko, null, [])],
            }, profile)).ErrorCode);

        var axes = image.Axes;
        double X(int i) => axes.PricePlotLeftPx + (i + .5d) * (axes.PricePlotRightPx - axes.PricePlotLeftPx) / raw.Length;
        double Y(decimal value) => axes.PricePlotBottomPx - (axes.PricePlotBottomPx - axes.PricePlotTopPx)
            * (double)((value - axes.PriceMin) / (axes.PriceMax - axes.PriceMin));
        for (int i = 0; i < raw.Length; i++)
        {
            Assert.InRange(Math.Abs(image.Bars[i].XPx - X(i)), 0d, .01d);
            Assert.Equal(raw[i].Timestamp, image.TypedSeries!.Sources[i].SourceDate);
        }

        using var png = SKBitmap.Decode(image.Png);
        Assert.NotNull(png);
        SKColor Pixel(double x, double y) => png.GetPixel((int)Math.Floor(x), (int)Math.Floor(y));
        SKColor up = setting.UpColor.ToSKColor(), down = setting.DownColor.ToSKColor();
        var reversalColor = new SKColor(0x93, 0x27, 0xBC);
        var updateColor = new SKColor(0x27, 0xB2, 0x83);
        var bg = profile.Palette.Background.ToSKColor();
        Assert.Equal(up, Pixel((X(2) + X(3)) / 2d, Y(120m)));
        Assert.NotEqual(up, Pixel((X(2) + X(3)) / 2d, Y(130m)));
        Assert.Equal(up, Pixel(X(3), Y(125m)));
        Assert.Equal(bg, Pixel(X(4), Y(130m)));
        Assert.Equal(bg, Pixel(X(4), Y(100m)));
        Assert.Equal(down, Pixel((X(5) + X(6)) / 2d, Y(100m)));
        Assert.Equal(down, Pixel(X(6), Y(95m)));
        Assert.Equal(up, Pixel((X(6) + X(7)) / 2d, Y(90m)));
        Assert.Equal(up, Pixel(X(7), Y(108m)));
        Assert.Equal(reversalColor, Pixel(X(3), Y(100m)));
        Assert.Equal(updateColor, Pixel(X(3), Y(140m)));
        Assert.Equal(reversalColor, Pixel(X(6), Y(120m)));
        Assert.Equal(updateColor, Pixel(X(6), Y(80m)));
        output.WriteLine($"Renko S10/R2 inclusive 120/100/120; Close=_,_,120,130,_,100,90,120; Reversal=_,_,90,100,_,130,120,90; Update=_,_,130,140,_,90,80,130. X/Y reference and PNG colors verified. Price max {old.Axes.PriceMax}->{image.Axes.PriceMax}.");
        var core = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; pid={Environment.ProcessId}; Core MVID={core.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(core.Location)))}");
    }

    [Fact]
    public void RenkoImage_OverlappingDotsPreserveUpdateReversalThenStepZOrder()
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            RenkoImageFixture();
        // The invalid 0-close bar stays a gap for Renko, but its raw candle
        // range widens the shared main panel so the two native dots overlap.
        raw[4] = raw[4] with { High = 10_000m };
        setting.DotSize = IndicatorDefaultConstants.BlockChartOverlayMaxDotSize;
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var image = AiChartImageRenderer.RenderNativeRenko(NativeVolumeRequest(typed), profile, domain, input, setting, budget);
        var axes = image.Axes;
        double Y(decimal value) => axes.PricePlotBottomPx - (axes.PricePlotBottomPx - axes.PricePlotTopPx)
            * (double)((value - axes.PriceMin) / (axes.PriceMax - axes.PriceMin));
        double x = axes.PricePlotLeftPx + 3.5d * (axes.PricePlotRightPx - axes.PricePlotLeftPx) / raw.Length;
        Assert.InRange(Math.Abs(Y(100m) - Y(140m)), .1d, setting.DotSize / 4d);
        using var png = SKBitmap.Decode(image.Png);
        Assert.NotNull(png);
        Assert.Equal(new SKColor(0x93, 0x27, 0xBC), png.GetPixel((int)Math.Floor(x + 4d), (int)Math.Floor(Y(100m))));
        Assert.Equal(setting.UpColor.ToSKColor(), png.GetPixel((int)Math.Floor(x), (int)Math.Floor(Y(125m))));
        output.WriteLine($"Renko three-layer overlap; reversal and update centers separated by {Math.Abs(Y(100m) - Y(140m)):R}px; reversal covers Update, step covers both.");
    }

    [Fact]
    public void RenkoImage_RequiresCanonicalUpdateFrozenFixedSizeAndAdmission()
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            RenkoImageFixture();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed) with { WidthPx = AiChartImageRenderer.MaxImageDimensionPx + 1 };
        long before = budget.CurrentReservedBytes;
        void Refuse(NativeGeometryInput candidate, string message)
        {
            var error = Assert.Throws<AiChartRenderException>(() =>
                AiChartImageRenderer.RenderNativeRenko(request, profile, domain, candidate, setting, budget));
            Assert.Equal(NativeGeometryDecision.NotRenderableCode, error.ErrorCode);
            Assert.Contains(message, error.Message);
            Assert.Equal(before, budget.CurrentReservedBytes);
        }

        const string reversal = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        const string update = CoreBlockChartOverlayIndicatorBase.UpdateSeriesName;
        var canonical = input.Calculation!;
        var series = new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = canonical.MainValues,
            [reversal] = canonical.GetSeries(reversal),
            [IndicatorSeriesNames.UpTrendFlag] = canonical.GetSeries(IndicatorSeriesNames.UpTrendFlag),
        };
        Refuse(input with { Calculation = IndicatorResult.Success(series) }, "UnverifiedContract");
        decimal?[] fake = canonical.GetSeries(update).ToArray();
        fake[3] = 139m; // Legal price, wrong existing next brick level.
        series[update] = fake;
        Refuse(input with { Calculation = IndicatorResult.Success(series) }, "current source and parameters");
        fake[3] = null; // Valid optional cell shape, wrong canonical null mask.
        Refuse(input with { Calculation = IndicatorResult.Success(series) }, "current source and parameters");
        Refuse(input with { Provenance = input.Provenance! with { Generation = domain.Generation + 1 } }, "StaleGeneration");
        Refuse(input with { Provenance = input.Provenance! with { CanonicalSymbol = "MSFT" } }, "OwnerMismatch");

        var parameters = Assert.IsType<CoreRenkoChartParameter>(setting.ParameterObject);
        parameters.ReversalBricks = 1;
        Refuse(input, "current source and parameters");
        parameters.ReversalBricks = 2;
        parameters.ManualSize = 0m;
        Refuse(input, "Invalid Renko parameters");
        parameters.ManualSize = 10m;
        parameters.SizingMode = ChartSizingMode.Percentage;
        Refuse(input, "fixed size");
        parameters.SizingMode = ChartSizingMode.Fixed;

        using var tiny = new ResourceBudgetCoordinator(explicitCeilingBytes: 1);
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeRenko(request, profile, domain, input, setting, tiny)).ErrorCode);
        Assert.Equal(0L, tiny.CurrentReservedBytes);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(cts.Token, Assert.ThrowsAny<OperationCanceledException>(() =>
            AiChartImageRenderer.RenderNativeRenko(request, profile, domain, input, setting, budget, cts.Token)).CancellationToken);
        Assert.Equal(before, budget.CurrentReservedBytes);
    }

    private static (CoreCandleData[], NativeGeometryDomain, NativeGeometryInput, CoreIndicatorSettings) RenkoImageFixture()
    {
        DateTime start = DateTime.SpecifyKind(Start, DateTimeKind.Utc);
        CoreCandleData[] bars = new decimal[] { 100m, 119m, 120m, 130m, 0m, 100m, 90m, 120m }.Select((price, index) =>
            new CoreCandleData(start.AddDays(index), price, price, price, price, 10L)).ToArray();
        var parameters = new CoreRenkoChartParameter
            { SizingMode = ChartSizingMode.Fixed, ManualSize = 10m, RoundingMode = ChartRoundingMode.None, ReversalBricks = 2 };
        var producer = Assert.IsType<CoreRenkoChartIndicator>(IndicatorFactory.Default.Create(IndicatorType.Renko, parameters));
        var result = producer.Calculate(bars);
        var domain = new NativeGeometryDomain("AAPL", TimeFrame.D1, 32, bars[^1].Timestamp);
        var source = new NativeGeometryProvenance(IndicatorType.Renko, "AAPL", TimeFrame.D1, 32,
            bars[0].Timestamp, bars[^1].Timestamp, NativeGeometryCausalEvidence.Causal);
        var input = new NativeGeometryInput(NativeGeometryPanel.Price, NativeGeometryUnit.Price, source, bars, result);
        var settings = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.Renko, ParameterObject = parameters, IsEnabled = true, IsOverlay = true,
            UseUpDownColors = true, Thickness = 4d, DotSize = 8d,
            Color = new(255, 0x31, 0x43, 0x71), UpColor = new(255, 0x23, 0x86, 0xCE), DownColor = new(255, 0xD1, 0x55, 0x13),
        };
        const string reversal = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        const string update = CoreBlockChartOverlayIndicatorBase.UpdateSeriesName;
        settings.SeriesColors.Add(new SeriesColorConfig
            { Name = reversal, TargetSeries = [reversal], Color = new(255, 0x93, 0x27, 0xBC) });
        settings.SeriesColors.Add(new SeriesColorConfig
            { Name = update, TargetSeries = [update], Color = new(255, 0x27, 0xB2, 0x83) });
        return (bars, domain, input, settings);
    }

    [Fact]
    public void PointAndFigureImage_DrawsPriceStepWithRealHighLowPriorityInclusiveTurnsAndUpdateRange()
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            PointAndFigureImageFixture();
        const string reversal = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        const string update = CoreBlockChartOverlayIndicatorBase.UpdateSeriesName;
        var actual = input.Calculation!;
        // Box5/R3, Close100 seed. At H/L 115/90 the X extends rather than
        // reversing; 114/100 reverses at exactly 115-15. The O similarly
        // extends on 115/95 before taking the exact 95+15 turn at 110/96.
        Assert.Equal(new decimal?[] { null, 110m, 115m, null, 100m, 95m, 110m }, actual.MainValues);
        Assert.Equal(new decimal?[] { null, 95m, 100m, null, 115m, 110m, 95m }, actual.GetSeries(reversal));
        Assert.Equal(new decimal?[] { null, 115m, 120m, null, 95m, 90m, 115m }, actual.GetSeries(update));
        Assert.Equal(new decimal?[] { null, 1m, 1m, null, 0m, 0m, 1m }, actual.GetSeries(IndicatorSeriesNames.UpTrendFlag));

        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed);
        long before = budget.CurrentReservedBytes;
        var legacy = AiChartImageRenderer.Render(request, profile);
        var image = AiChartImageRenderer.RenderNativePointAndFigure(request, profile, domain, input, setting, budget);
        Assert.Equal(before, budget.CurrentReservedBytes);
        Assert.Single(image.Panels);
        Assert.Empty(image.Legend);
        Assert.True(legacy.Axes.PriceMax < 120m);
        Assert.True(image.Axes.PriceMax > 120m);
        Assert.Equal(legacy.Png, AiChartImageRenderer.Render(request, profile).Png);
        Assert.Equal(AiChartRenderException.UnsupportedIndicatorCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.Render(request with
            {
                TypedSeries = null,
                LayoutOptions = request.LayoutOptions! with { SeriesType = AiChartPrimarySeriesType.None },
                Overlays = [new("pnf", IndicatorType.PointAndFigure, null, [])],
            }, profile)).ErrorCode);

        var axes = image.Axes;
        double X(int i) => axes.PricePlotLeftPx + (i + .5d) * (axes.PricePlotRightPx - axes.PricePlotLeftPx) / raw.Length;
        double Y(decimal value) => axes.PricePlotBottomPx - (axes.PricePlotBottomPx - axes.PricePlotTopPx)
            * (double)((value - axes.PriceMin) / (axes.PriceMax - axes.PriceMin));
        for (int i = 0; i < raw.Length; i++)
        {
            Assert.InRange(Math.Abs(image.Bars[i].XPx - X(i)), 0d, .01d);
            Assert.Equal(raw[i].Timestamp, image.TypedSeries!.Sources[i].SourceDate);
        }

        using var png = SKBitmap.Decode(image.Png);
        Assert.NotNull(png);
        SKColor Pixel(double x, double y) => png.GetPixel((int)Math.Floor(x), (int)Math.Floor(y));
        SKColor up = setting.UpColor.ToSKColor(), down = setting.DownColor.ToSKColor();
        var reversalColor = new SKColor(0x92, 0x26, 0xBD);
        var updateColor = new SKColor(0x2A, 0xB7, 0x80);
        var bg = profile.Palette.Background.ToSKColor();
        Assert.Equal(up, Pixel((X(1) + X(2)) / 2d, Y(110m)));
        Assert.NotEqual(up, Pixel((X(1) + X(2)) / 2d, Y(115m)));
        Assert.Equal(up, Pixel(X(2), Y(112.5m)));
        Assert.Equal(bg, Pixel(X(3), Y(115m)));
        Assert.Equal(bg, Pixel(X(3), Y(100m)));
        Assert.Equal(down, Pixel((X(4) + X(5)) / 2d, Y(100m)));
        Assert.Equal(down, Pixel(X(5), Y(97.5m)));
        Assert.Equal(up, Pixel((X(5) + X(6)) / 2d, Y(95m)));
        Assert.Equal(up, Pixel(X(6), Y(102.5m)));
        Assert.Equal(reversalColor, Pixel(X(2), Y(100m)));
        Assert.Equal(updateColor, Pixel(X(2), Y(120m)));
        Assert.Equal(reversalColor, Pixel(X(4), Y(115m)));
        Assert.Equal(updateColor, Pixel(X(4), Y(95m)));
        output.WriteLine($"P&F Box5/R3 genuine H/L: Close=_,110,115,_,100,95,110; Reversal=_,95,100,_,115,110,95; Update=_,115,120,_,95,90,115; Trend=_,1,1,_,0,0,1. Inclusive both turns and extension priority; price max {legacy.Axes.PriceMax}->{image.Axes.PriceMax}.");
        var core = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; pid={Environment.ProcessId}; Core MVID={core.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(core.Location)))}");
    }

    [Fact]
    public void PointAndFigureImage_RefusesStaleOrForgedUpdateOwnerAndPrimaryXoBeforeRaster()
    {
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            PointAndFigureImageFixture();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var bad = NativeVolumeRequest(typed) with { WidthPx = AiChartImageRenderer.MaxImageDimensionPx + 1 };
        long before = budget.CurrentReservedBytes;
        void Refuse(NativeGeometryInput candidate, string detail)
        {
            var error = Assert.Throws<AiChartRenderException>(() =>
                AiChartImageRenderer.RenderNativePointAndFigure(bad, profile, domain, candidate, setting, budget));
            Assert.Equal(NativeGeometryDecision.NotRenderableCode, error.ErrorCode);
            Assert.Contains(detail, error.Message);
            Assert.Equal(before, budget.CurrentReservedBytes);
        }

        const string reversal = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        const string update = CoreBlockChartOverlayIndicatorBase.UpdateSeriesName;
        var actual = input.Calculation!;
        var data = new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = actual.MainValues,
            [reversal] = actual.GetSeries(reversal),
            [IndicatorSeriesNames.UpTrendFlag] = actual.GetSeries(IndicatorSeriesNames.UpTrendFlag),
        };
        Refuse(input with { Calculation = IndicatorResult.Success(data) }, "UnverifiedContract");
        decimal?[] forged = actual.GetSeries(update).ToArray();
        forged[2] = 119m;
        data[update] = forged;
        Refuse(input with { Calculation = IndicatorResult.Success(data) }, "current source and parameters");
        Refuse(input with { Provenance = input.Provenance! with { CanonicalSymbol = "MSFT" } }, "OwnerMismatch");
        Refuse(input with { Provenance = input.Provenance! with { Generation = domain.Generation + 1 } }, "StaleGeneration");
        Refuse(input with { Provenance = input.Provenance! with { End = raw[^1].Timestamp.AddDays(1) } }, "FutureInput");

        var settings = Assert.IsType<CorePointAndFigureChartParameter>(setting.ParameterObject);
        settings.ReversalBoxes = 2;
        Refuse(input, "current source and parameters");
        settings.ReversalBoxes = 3;
        settings.ManualSize = 0m;
        Refuse(input, "Invalid PointAndFigure parameters");
        settings.ManualSize = 5m;
        settings.SizingMode = ChartSizingMode.Percentage;
        Refuse(input, "fixed size");
        settings.SizingMode = ChartSizingMode.Fixed;
        setting.TypeEnum = IndicatorType.PointAndFigureOverlay;
        Refuse(input, "requires an enabled unshifted price-panel");
        setting.TypeEnum = IndicatorType.PointAndFigure;

        using var tiny = new ResourceBudgetCoordinator(explicitCeilingBytes: 1);
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativePointAndFigure(bad, profile, domain, input, setting, tiny)).ErrorCode);
        Assert.Equal(0L, tiny.CurrentReservedBytes);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Equal(cancelled.Token, Assert.ThrowsAny<OperationCanceledException>(() =>
            AiChartImageRenderer.RenderNativePointAndFigure(bad, profile, domain, input, setting, budget, cancelled.Token)).CancellationToken);
        Assert.Equal(before, budget.CurrentReservedBytes);

        var primarySpec = ChartTypeRenderContract.Resolve(ChartType.PointAndFigure,
            new ChartTypeParameterOverrides(SizingMode: ChartSizingMode.Fixed, Size: 5m, Reversal: 3),
            new GlobalChartSettings());
        using var xo = ChartTypeSeriesBuilder.Build(primarySpec, Drawn(raw), 0, raw.Length, budget);
        Assert.Equal(ChartRenderAxisKind.Index, xo.Metadata.AxisKind);
        Assert.Contains("combination", Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativePointAndFigure(NativeVolumeRequest(xo), profile, domain, input, setting, budget)).Message);
    }

    private static (CoreCandleData[], NativeGeometryDomain, NativeGeometryInput, CoreIndicatorSettings) PointAndFigureImageFixture()
    {
        DateTime start = DateTime.SpecifyKind(Start, DateTimeKind.Utc);
        (decimal High, decimal Low)[] points = [(101m, 99m), (110m, 95m), (115m, 90m), (0m, 0m), (114m, 100m), (115m, 95m), (110m, 96m)];
        CoreCandleData[] bars = points.Select((p, index) =>
            new CoreCandleData(start.AddDays(index), index == 3 ? 0m : 100m, p.High, p.Low, index == 3 ? 0m : 100m, 10L)).ToArray();
        var parameters = new CorePointAndFigureChartParameter
            { SizingMode = ChartSizingMode.Fixed, ManualSize = 5m, RoundingMode = ChartRoundingMode.None, ReversalBoxes = 3 };
        var producer = Assert.IsType<CorePointAndFigureChartIndicator>(IndicatorFactory.Default.Create(IndicatorType.PointAndFigure, parameters));
        var result = producer.Calculate(bars);
        var domain = new NativeGeometryDomain("AAPL", TimeFrame.D1, 33, bars[^1].Timestamp);
        var source = new NativeGeometryProvenance(IndicatorType.PointAndFigure, "AAPL", TimeFrame.D1, 33,
            bars[0].Timestamp, bars[^1].Timestamp, NativeGeometryCausalEvidence.Causal);
        var input = new NativeGeometryInput(NativeGeometryPanel.Price, NativeGeometryUnit.Price, source, bars, result);
        var settings = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.PointAndFigure, ParameterObject = parameters, IsEnabled = true, IsOverlay = true,
            UseUpDownColors = true, Thickness = 4d, DotSize = 8d,
            Color = new(255, 0x31, 0x43, 0x71), UpColor = new(255, 0x24, 0x86, 0xCD), DownColor = new(255, 0xD2, 0x55, 0x14),
        };
        const string reversal = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        const string update = CoreBlockChartOverlayIndicatorBase.UpdateSeriesName;
        settings.SeriesColors.Add(new SeriesColorConfig
            { Name = reversal, TargetSeries = [reversal], Color = new(255, 0x92, 0x26, 0xBD) });
        settings.SeriesColors.Add(new SeriesColorConfig
            { Name = update, TargetSeries = [update], Color = new(255, 0x2A, 0xB7, 0x80) });
        return (bars, domain, input, settings);
    }

    [Fact]
    public void ThreeLineBreakImage_UsesStrictToleranceAndThreeLineWindowWithNoUpdate()
    {
        decimal[] prices = [100m, 100.0001m, 101m, 103m, 105m, 107m, 100.9999m, 100.9998m, 99m, 0m, 107.0001m, 107.0002m];
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            ThreeLineBreakImageFixture(prices, minimumMove: 0m);
        const string reversal = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        var calculated = input.Calculation!;
        Assert.Equal(new decimal?[] { null, null, 101m, 103m, 105m, 107m, 107m, 100.9998m, 99m, null, 99m, 107.0002m }, calculated.MainValues);
        Assert.Equal(new decimal?[] { null, null, 100m, 100m, 100m, 101m, 101m, 107m, 107m, null, 107m, 99m }, calculated.GetSeries(reversal));
        Assert.Equal(new decimal?[] { null, null, 1m, 1m, 1m, 1m, 1m, 0m, 0m, null, 0m, 1m }, calculated.GetSeries(IndicatorSeriesNames.UpTrendFlag));
        Assert.False(calculated.HasSeries(CoreBlockChartOverlayIndicatorBase.UpdateSeriesName));

        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed);
        long before = budget.CurrentReservedBytes;
        var old = AiChartImageRenderer.Render(request, profile);
        var image = AiChartImageRenderer.RenderNativeThreeLineBreak(request, profile, domain, input, setting, budget);
        Assert.Equal(before, budget.CurrentReservedBytes);
        Assert.Single(image.Panels);
        Assert.Equal(old.Png, AiChartImageRenderer.Render(request, profile).Png);
        Assert.Equal(AiChartRenderException.UnsupportedIndicatorCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.Render(request with
            {
                TypedSeries = null,
                LayoutOptions = request.LayoutOptions! with { SeriesType = AiChartPrimarySeriesType.None },
                Overlays = [new("tlb", IndicatorType.ThreeLineBreak, null, [])],
            }, profile)).ErrorCode);

        var axes = image.Axes;
        double X(int i) => axes.PricePlotLeftPx + (i + .5d) * (axes.PricePlotRightPx - axes.PricePlotLeftPx) / raw.Length;
        double Y(decimal value) => axes.PricePlotBottomPx - (axes.PricePlotBottomPx - axes.PricePlotTopPx)
            * (double)((value - axes.PriceMin) / (axes.PriceMax - axes.PriceMin));
        for (int i = 0; i < raw.Length; i++)
        {
            Assert.InRange(Math.Abs(image.Bars[i].XPx - X(i)), 0d, .01d);
            Assert.Equal(raw[i].Timestamp, image.TypedSeries!.Sources[i].SourceDate);
        }

        using var png = SKBitmap.Decode(image.Png);
        Assert.NotNull(png);
        SKColor Pixel(double x, double y) => png.GetPixel((int)Math.Floor(x), (int)Math.Floor(y));
        SKColor up = setting.UpColor.ToSKColor(), down = setting.DownColor.ToSKColor();
        var dot = new SKColor(0x91, 0x2B, 0xB9);
        var bg = profile.Palette.Background.ToSKColor();
        Assert.Equal(up, Pixel((X(3) + X(4)) / 2d, Y(103m)));
        Assert.NotEqual(up, Pixel((X(3) + X(4)) / 2d, Y(105m)));
        Assert.Equal(up, Pixel(X(4), Y(104m)));
        Assert.Equal(down, Pixel((X(6) + X(7)) / 2d, Y(107m)));
        Assert.Equal(down, Pixel(X(7), Y(104m)));
        Assert.Equal(bg, Pixel(X(9), Y(99m)));
        Assert.Equal(bg, Pixel(X(9), Y(107m)));
        Assert.Equal(up, Pixel((X(10) + X(11)) / 2d, Y(99m)));
        Assert.Equal(up, Pixel(X(11), Y(103m)));
        Assert.Equal(dot, Pixel(X(3), Y(100m)));
        Assert.Equal(down, Pixel(X(7), Y(107m)));
        Assert.Equal(dot, Pixel(X(7) + 3d, Y(107m)));
        output.WriteLine("TLB N3: exact seed tolerance, rolling floor moves 100->101, equal reversal boundaries 100.9999/107.0001 do not flip, strict 100.9998/107.0002 do; 0 gap, 12 PNG checks, no Update.");
        var core = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; pid={Environment.ProcessId}; Core MVID={core.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(core.Location)))}");
    }

    [Fact]
    public void ThreeLineBreakImage_UsesExactMinimumMoveAndRefusesStaleWindowOrForgedSeries()
    {
        decimal[] prices = [100m, 110m, 111m, 112m, 114m, 100m, 99.9999m, 99.9998m, 98.9998m, 97.9998m, 0m, 114.0001m, 114.0002m];
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            ThreeLineBreakImageFixture(prices, minimumMove: 2m);
        var actual = input.Calculation!;
        Assert.Equal(new decimal?[] { null, 110m, 110m, 112m, 114m, 114m, 114m, 99.9998m, 99.9998m, 97.9998m, null, 97.9998m, 114.0002m },
            actual.MainValues);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, budget);
        using var profile = NativeVolumeProfile();
        var request = NativeVolumeRequest(typed);
        Assert.NotEmpty(AiChartImageRenderer.RenderNativeThreeLineBreak(request, profile, domain, input, setting, budget).Png);
        long before = budget.CurrentReservedBytes;
        var bad = request with { WidthPx = AiChartImageRenderer.MaxImageDimensionPx + 1 };
        void Refuse(NativeGeometryInput candidate, string wanted)
        {
            var error = Assert.Throws<AiChartRenderException>(() =>
                AiChartImageRenderer.RenderNativeThreeLineBreak(bad, profile, domain, candidate, setting, budget));
            Assert.Equal(NativeGeometryDecision.NotRenderableCode, error.ErrorCode);
            Assert.Contains(wanted, error.Message);
            Assert.Equal(before, budget.CurrentReservedBytes);
        }

        const string reversal = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        var substituted = actual.GetSeries(reversal).ToArray();
        substituted[4] = 101m;
        var forged = new Dictionary<string, IReadOnlyList<decimal?>>
        {
            [IndicatorResult.MainSeriesName] = actual.MainValues,
            [reversal] = substituted,
            [IndicatorSeriesNames.UpTrendFlag] = actual.GetSeries(IndicatorSeriesNames.UpTrendFlag),
        };
        Refuse(input with { Calculation = IndicatorResult.Success(forged) }, "current source and parameters");
        forged[CoreBlockChartOverlayIndicatorBase.UpdateSeriesName] = substituted;
        Refuse(input with { Calculation = IndicatorResult.Success(forged) }, "InvalidInput");
        Refuse(input with { Provenance = input.Provenance! with { CanonicalSymbol = "MSFT" } }, "OwnerMismatch");
        Refuse(input with { Provenance = input.Provenance! with { End = raw[^1].Timestamp.AddDays(1) } }, "FutureInput");

        var parameters = Assert.IsType<CoreThreeLineBreakChartParameter>(setting.ParameterObject);
        parameters.NumberOfLines = 2;
        Refuse(input, "current source and parameters");
        parameters.NumberOfLines = 3;
        parameters.MinimumMove = 0m;
        Refuse(input, "current source and parameters");
        parameters.MinimumMove = 2m;
        parameters.NumberOfLines = 0;
        Refuse(input, "Invalid ThreeLineBreak parameters");
        output.WriteLine("MinimumMove=2: +1/-1 ignored; +2/-2 accepted, with strict reversals. Fake Reversal, fake Update, owner/future and different real settings refused before raster.");
    }

    [Fact]
    public void ThreeLineBreakImage_AccountsForFullConfiguredWindowBeforeCalculate()
    {
        decimal[] prices = [100m, 104m, 108m, 106m, 103m, 100m];
        (CoreCandleData[] raw, NativeGeometryDomain domain, NativeGeometryInput input, CoreIndicatorSettings setting) =
            ThreeLineBreakImageFixture(prices, minimumMove: 0m);
        using var baseBudget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var typed = ChartTypeSeriesBuilder.Build(Chart(ChartType.Candlestick), Drawn(raw), 0, raw.Length, baseBudget);
        using var profile = NativeVolumeProfile();
        using var small = new RecordingThreeLineBreakBudget(100_000_000);
        using var big = new RecordingThreeLineBreakBudget(100_000_000);
        var request = NativeVolumeRequest(typed);
        _ = AiChartImageRenderer.RenderNativeThreeLineBreak(request, profile, domain, input, setting, small);
        Assert.Equal(0L, small.CurrentReservedBytes);
        var parameters = Assert.IsType<CoreThreeLineBreakChartParameter>(setting.ParameterObject);
        parameters.NumberOfLines = IndicatorDefaultConstants.BlockChartOverlayMaxLineCount;
        var producer = Assert.IsType<CoreThreeLineBreakChartIndicator>(IndicatorFactory.Default.Create(IndicatorType.ThreeLineBreak, parameters));
        var longer = input with { Calculation = producer.Calculate(raw) };
        _ = AiChartImageRenderer.RenderNativeThreeLineBreak(request, profile, domain, longer, setting, big);
        long expectedExtra = (parameters.NumberOfLines - 3L) * System.Runtime.CompilerServices.Unsafe.SizeOf<ThreeLineBreakBlock>();
        Assert.Equal(expectedExtra, big.LastRequested - small.LastRequested);
        Assert.Equal(0L, big.CurrentReservedBytes);
        using var smallOnly = new RecordingThreeLineBreakBudget(small.LastRequested);
        var noRaster = request with { WidthPx = AiChartImageRenderer.MaxImageDimensionPx + 1 };
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeThreeLineBreak(noRaster, profile, domain, longer, setting, smallOnly)).ErrorCode);
        Assert.Equal(big.LastRequested, smallOnly.LastRequested);
        Assert.Equal(0L, smallOnly.CurrentReservedBytes);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(cts.Token, Assert.ThrowsAny<OperationCanceledException>(() =>
            AiChartImageRenderer.RenderNativeThreeLineBreak(noRaster, profile, domain, longer, setting, big, cts.Token)).CancellationToken);
        output.WriteLine($"TLB window3 reserves {small.LastRequested} bytes, window{parameters.NumberOfLines} reserves {big.LastRequested}, exact extra block payload {expectedExtra}; refusal before raster/cancel and zero retained.");
    }

    private sealed class RecordingThreeLineBreakBudget(long ceiling) : IResourceBudgetCoordinator, IDisposable
    {
        private readonly ResourceBudgetCoordinator _inner = new(explicitCeilingBytes: ceiling);
        public long EffectiveCeilingBytes => _inner.EffectiveCeilingBytes;
        public long CurrentReservedBytes => _inner.CurrentReservedBytes;
        public long LastRequested { get; private set; }
        public bool TryAcquire(long estimatedBytes, out IDisposable? lease)
        {
            LastRequested = estimatedBytes;
            return _inner.TryAcquire(estimatedBytes, out lease);
        }
        public ValueTask<IDisposable> AcquireAsync(long estimatedBytes, CancellationToken cancellationToken = default)
            => _inner.AcquireAsync(estimatedBytes, cancellationToken);
        public void Dispose() => _inner.Dispose();
    }

    private static (CoreCandleData[], NativeGeometryDomain, NativeGeometryInput, CoreIndicatorSettings) ThreeLineBreakImageFixture(
        decimal[] prices, decimal minimumMove)
    {
        DateTime start = DateTime.SpecifyKind(Start, DateTimeKind.Utc);
        CoreCandleData[] bars = prices.Select((price, index) =>
            new CoreCandleData(start.AddDays(index), price, price, price, price, 10L)).ToArray();
        var parameters = new CoreThreeLineBreakChartParameter { NumberOfLines = 3, MinimumMove = minimumMove };
        var producer = Assert.IsType<CoreThreeLineBreakChartIndicator>(IndicatorFactory.Default.Create(IndicatorType.ThreeLineBreak, parameters));
        var result = producer.Calculate(bars);
        var domain = new NativeGeometryDomain("AAPL", TimeFrame.D1, 34, bars[^1].Timestamp);
        var source = new NativeGeometryProvenance(IndicatorType.ThreeLineBreak, "AAPL", TimeFrame.D1, 34,
            bars[0].Timestamp, bars[^1].Timestamp, NativeGeometryCausalEvidence.Causal);
        var input = new NativeGeometryInput(NativeGeometryPanel.Price, NativeGeometryUnit.Price, source, bars, result);
        var settings = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.ThreeLineBreak, ParameterObject = parameters, IsEnabled = true, IsOverlay = true,
            UseUpDownColors = true, Thickness = 4d, DotSize = 8d,
            Color = new(255, 0x31, 0x43, 0x71), UpColor = new(255, 0x23, 0x83, 0xCE), DownColor = new(255, 0xD0, 0x55, 0x14),
        };
        const string reversal = nameof(CoreBlockChartOverlayIndicatorBase.Reversal);
        settings.SeriesColors.Add(new SeriesColorConfig
            { Name = reversal, TargetSeries = [reversal], Color = new(255, 0x91, 0x2B, 0xB9) });
        return (bars, domain, input, settings);
    }

    [Fact]
    public void KagiHistoryImage_WarmPrefixSeedsVisibleStepsAndPhysicalFutureNeverEntersBudgetOrPrice()
    {
        var (history, setting) = KagiHistoryImageFixture();
        using var profile = NativeVolumeProfile();
        using var first = new KagiHistoryImageBudget(100_000_000);
        var request = KagiHistoryTemplate();
        using var inspected = NativeIndicatorGeometryRenderer.PrepareKagiHistory(history, setting, first, CancellationToken.None);
        Assert.Equal(new decimal?[] { 118m, 118m, 106m, 100m, 114m }, inspected.Overlay.Close);
        Assert.Equal(new decimal?[] { 108m, 108m, 116m, 110m, 104m }, inspected.Overlay.Reversal);
        Assert.Null(inspected.Overlay.Update);
        Assert.Equal(history.Source.Skip(2).Select(c => c.Timestamp), inspected.Typed.Candles.Select(c => c.Timestamp));
        inspected.Dispose();
        Assert.Equal(0L, first.CurrentReservedBytes);

        first.Requests.Clear();
        var image = AiChartImageRenderer.RenderNativeKagiWithHistory(request, profile, history, setting, first);
        Assert.Equal(2, first.Requests.Count); // native causal/shape admission, then the existing builder admission.
        Assert.Equal(0L, first.CurrentReservedBytes);
        Assert.Equal(7, image.TypedSeries!.SourceBarCount);
        Assert.Equal(2, image.TypedSeries.VisibleStart);
        Assert.Equal(5, image.TypedSeries.VisibleCount);
        Assert.Equal(new[] { 2, 3, 4, 5, 6 }, image.TypedSeries.Sources.Select(c => c.SourceIndex));

        var futureBars = Enumerable.Range(1, 64).Select(i => new CoreCandleData(
            history.Domain.Cutoff.AddDays(i), decimal.MaxValue, decimal.MaxValue, decimal.MinValue, 0m, long.MaxValue));
        var withFuture = history with { Source = history.Source.AddRange(futureBars) };
        using var futureBudget = new KagiHistoryImageBudget(100_000_000);
        var unchanged = AiChartImageRenderer.RenderNativeKagiWithHistory(request, profile, withFuture, setting, futureBudget);
        Assert.Equal(image.Png, unchanged.Png);
        Assert.Equal(first.Requests, futureBudget.Requests);
        Assert.Equal(0L, futureBudget.CurrentReservedBytes);
        Assert.Equal(image.Axes.PriceMax, unchanged.Axes.PriceMax);

        // Re-seeding with only the visible five bars is a different calculation.
        var visible = history.Source.Skip(history.Start).ToArray();
        var standalone = Assert.IsType<CoreKagiChartIndicator>(IndicatorFactory.Default.Create(IndicatorType.Kagi, setting.ParameterObject));
        Assert.Null(standalone.Calculate(visible).MainValues[0]);
        using var png = SKBitmap.Decode(image.Png);
        Assert.NotNull(png);
        var axes = image.Axes;
        double x = (image.Bars[0].XPx + image.Bars[1].XPx) / 2d;
        double y = axes.PricePlotBottomPx - (axes.PricePlotBottomPx - axes.PricePlotTopPx)
            * (double)((118m - axes.PriceMin) / (axes.PriceMax - axes.PriceMin));
        Assert.Equal(setting.UpColor.ToSKColor(), png.GetPixel((int)Math.Floor(x), (int)Math.Floor(y)));
        output.WriteLine($"Warm Kagi visible Close=118,118,106,100,114; Reversal=108,108,116,110,104; visible-only seed=null, first H segment at ({x:R},{y:R}) up; appended64 extreme future rows: PNG/budget unchanged {string.Join(",", first.Requests)}.");
        var core = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}; pid={Environment.ProcessId}; Core MVID={core.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(core.Location)))}");
    }

    [Fact]
    public void KagiHistoryImage_HiddenAxisDataIsNotRenderedAndUntrustedPrefixIsRejected()
    {
        var (history, setting) = KagiHistoryImageFixture();
        using var profile = NativeVolumeProfile();
        using var budget = new KagiHistoryImageBudget(100_000_000);
        var request = KagiHistoryTemplate();
        var hiddenLarge = history.Source[0] with { Open = 500m, High = 500m, Low = 500m, Close = 500m };
        var fork = history with { Source = history.Source.SetItem(0, hiddenLarge) };
        var rejected = Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeKagiWithHistory(request, profile, fork, setting, budget));
        Assert.Equal(NativeGeometryDecision.NotRenderableCode, rejected.ErrorCode);
        Assert.Contains("full admitted prefix", rejected.Message);
        Assert.Equal(0L, budget.CurrentReservedBytes);

        var hiddenChanged = history with { ExpectedClose = history.ExpectedClose.SetItem(1, 111m) };
        Assert.Contains("full admitted prefix", Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeKagiWithHistory(request, profile, hiddenChanged, setting, budget)).Message);
        Assert.Equal(0L, budget.CurrentReservedBytes);

        var matched = fork with
        {
            ExpectedClose = [null, 112m, 112m, 112m, 106m, 100m, 114m],
            ExpectedReversal = [null, 122m, 122m, 122m, 116m, 110m, 104m],
            ExpectedTrend = [null, 0m, 0m, 0m, 0m, 0m, 1m],
        };
        var image = AiChartImageRenderer.RenderNativeKagiWithHistory(request, profile, matched, setting, budget);
        Assert.InRange(image.Axes.PriceMax, 122m, 124m);
        Assert.Equal(0L, budget.CurrentReservedBytes);
        output.WriteLine($"Hidden warm bar 500 changes admitted direction but is not projected; visible max includes Reversal122 then existing padding ({image.Axes.PriceMax}); old supplied prefix refuses.");
    }

    [Fact]
    public void KagiHistoryImage_RejectsWrongCutoffClockOrOwnerBeforeAnyReservation()
    {
        var (history, setting) = KagiHistoryImageFixture();
        using var profile = NativeVolumeProfile();
        using var budget = new KagiHistoryImageBudget(100_000_000);
        var request = KagiHistoryTemplate();
        void Refuse(NativeKagiHistory candidate, string message)
        {
            var error = Assert.Throws<AiChartRenderException>(() =>
                AiChartImageRenderer.RenderNativeKagiWithHistory(request, profile, candidate, setting, budget));
            Assert.Equal(NativeGeometryDecision.NotRenderableCode, error.ErrorCode);
            Assert.Contains(message, error.Message);
            Assert.Empty(budget.Requests);
        }

        Refuse(history with { Start = int.MaxValue }, "overflow");
        Refuse(history with { Start = 0 }, "cropped");
        Refuse(history with { Domain = history.Domain with { CanonicalSymbol = "MSFT" } }, "owner");
        Refuse(history with { Domain = history.Domain with { Generation = history.Domain.Generation + 1 } }, "generation");
        Refuse(history with { Domain = history.Domain with { Cutoff = history.Domain.Cutoff.AddDays(-1) } }, "cutoff prefix");
        var next = history.Source[^1] with { Timestamp = history.Domain.Cutoff.AddDays(1) };
        Refuse(history with
        {
            Source = history.Source.Add(next),
            Domain = history.Domain with { Cutoff = next.Timestamp },
        }, "cutoff prefix");
        var badClock = next with { Timestamp = DateTime.SpecifyKind(next.Timestamp, DateTimeKind.Unspecified) };
        Refuse(history with { Source = history.Source.Add(badClock) }, "clock");
        Refuse(history with
        {
            Source = history.Source.SetItem(3, history.Source[3] with { Timestamp = history.Source[2].Timestamp }),
        }, "chronological");
        Refuse(history with { ExpectedTrend = history.ExpectedTrend.RemoveAt(0) }, "entire causal prefix");

        Assert.Contains("competing candle source", Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeKagiWithHistory(request with { Candles = Drawn(history.Source.ToArray()) },
                profile, history, setting, budget)).Message);
        using var outsideBudget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var alternativelyBuilt = ChartTypeSeriesBuilder.Build(history.Spec, Drawn(history.Source.ToArray()),
            history.Start, history.Count, outsideBudget);
        Assert.Contains("competing candle source", Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeKagiWithHistory(request with { TypedSeries = alternativelyBuilt },
                profile, history, setting, budget)).Message);
        Assert.Empty(budget.Requests);

        using var denied = new KagiHistoryImageBudget(1);
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, Assert.Throws<AiChartRenderException>(() =>
            AiChartImageRenderer.RenderNativeKagiWithHistory(request, profile, history, setting, denied)).ErrorCode);
        Assert.Single(denied.Requests); // builder has not started.
        Assert.Equal(0L, denied.CurrentReservedBytes);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var canceled = Assert.ThrowsAny<OperationCanceledException>(() =>
            AiChartImageRenderer.RenderNativeKagiWithHistory(request, profile, history, setting, budget, cts.Token));
        Assert.Equal(cts.Token, canceled.CancellationToken);
        Assert.Empty(budget.Requests);
    }

    private sealed class KagiHistoryImageBudget(long ceiling) : IResourceBudgetCoordinator, IDisposable
    {
        private readonly ResourceBudgetCoordinator _inner = new(explicitCeilingBytes: ceiling);
        public List<long> Requests { get; } = [];
        public long EffectiveCeilingBytes => _inner.EffectiveCeilingBytes;
        public long CurrentReservedBytes => _inner.CurrentReservedBytes;
        public bool TryAcquire(long estimatedBytes, out IDisposable? lease)
        {
            Requests.Add(estimatedBytes);
            return _inner.TryAcquire(estimatedBytes, out lease);
        }
        public ValueTask<IDisposable> AcquireAsync(long estimatedBytes, CancellationToken cancellationToken = default)
            => _inner.AcquireAsync(estimatedBytes, cancellationToken);
        public void Dispose() => _inner.Dispose();
    }

    private static AiChartImageRequest KagiHistoryTemplate() => new([], 940, 540, AiChartBackground.White, false,
        LayoutOptions: new(Minimal: new(IncludeTimeAxis: false, IncludeLegend: false, IncludeGrid: false)));

    private static (NativeKagiHistory, CoreIndicatorSettings) KagiHistoryImageFixture()
    {
        DateTime first = DateTime.SpecifyKind(Start, DateTimeKind.Utc);
        ImmutableArray<CoreCandleData> source = new decimal[] { 100m, 112m, 118m, 116m, 106m, 100m, 114m }
            .Select((price, i) => new CoreCandleData(first.AddDays(i), price, price, price, price, 10)).ToImmutableArray();
        var domain = new NativeGeometryDomain("AAPL", TimeFrame.D1, 35, source[^1].Timestamp);
        var provenance = new NativeGeometryProvenance(IndicatorType.Kagi, "AAPL", TimeFrame.D1, 35,
            first, source[^1].Timestamp, NativeGeometryCausalEvidence.Causal);
        var history = new NativeKagiHistory(Chart(ChartType.Candlestick), source, 2, 5, domain, provenance,
            [null, 112m, 118m, 118m, 106m, 100m, 114m], [null, 102m, 108m, 108m, 116m, 110m, 104m],
            [null, 1m, 1m, 1m, 0m, 0m, 1m]);
        var setting = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.Kagi, IsEnabled = true, IsOverlay = true, UseUpDownColors = true,
            Thickness = 4d, DotSize = 8d, Color = new(255, 0x32, 0x44, 0x71),
            UpColor = new(255, 0x24, 0x8B, 0xD1), DownColor = new(255, 0xCF, 0x52, 0x15),
            ParameterObject = new CoreKagiChartParameter
                { SizingMode = ChartSizingMode.Fixed, ManualSize = 10m, RoundingMode = ChartRoundingMode.None },
        };
        return (history, setting);
    }

    private static IIndicatorResult Calculate(IndicatorType type) => IndicatorFactory.CreateStatic(type)!.Calculate(Bars);
    private static NativeGeometryDomain Domain() => new("AAPL", TimeFrame.D1, 12, Bars[^1].Timestamp);
    private static ResolvedChartRenderSpec Chart(ChartType type) => ChartTypeRenderContract.Resolve(type, null, new GlobalChartSettings());
    private static NativeGeometryInput Evidence(IndicatorType type, IIndicatorResult? values = null)
    {
        var candidate = IndicatorGeometryCatalog.Capabilities[type];
        return new(candidate.Panel!.Value, candidate.AxisUnit!.Value,
            new(type, "AAPL", TimeFrame.D1, 12, Bars[0].Timestamp, Bars[^1].Timestamp, NativeGeometryCausalEvidence.Causal),
            Bars, values);
    }

    private static NativeGeometryDecision Evaluate(IndicatorType type, NativeGeometryInput evidence, NativeGeometryDomain? domain = null)
        => IndicatorGeometryCatalog.Evaluate(type, Chart(ChartType.Candlestick), domain ?? Domain(), evidence);
}
