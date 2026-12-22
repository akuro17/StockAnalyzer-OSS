using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Export;

public sealed class ChartImageResourceAdmissionTests(ITestOutputHelper output)
{
    private const int Width = 480, Height = 320;

    private static ChartImageResourceEstimate FixtureEstimate(int width = Width, int height = Height) => new(width, height,
        surfaceCount: 1, pixelCopyCount: 1, maxEncodedBytes: 96 * 1024,
        nativeWorkspaceBytes: 32 * 1024, sharedAssetBytes: 4096);

    private static AiChartImageRequest Request(int width = Width, int height = Height)
    {
        DateTime epoch = DateTime.UnixEpoch;
        var bars = Enumerable.Range(0, 8).Select(i =>
            new CandleData(epoch.AddDays(i), 100m + i, 102m + i, 99m + i, 101m + i, 1000)).ToArray();
        return new AiChartImageRequest(bars, width, height, AiChartBackground.White, false);
    }

    [Fact]
    public void ChargesEveryBufferAndRefusesOverflow()
    {
        var estimate = FixtureEstimate();
        Assert.Equal(1_228_800, estimate.PixelBytes);
        Assert.Equal(196_608, estimate.EncodedBytes);
        Assert.Equal(1_462_272, estimate.TotalBytes);
        Assert.Throws<OverflowException>(() => new ChartImageResourceEstimate(int.MaxValue, int.MaxValue, 1, 0, 100, 100, 0));
        Assert.Throws<OverflowException>(() => new ChartImageResourceEstimate(1, 1, 1, 0, long.MaxValue, 100, 0));
        output.WriteLine($"pixels={estimate.PixelBytes} encoded={estimate.EncodedBytes} total={estimate.TotalBytes}");
    }

    [Fact]
    public void SameGuiGeometryAndPngAtSharedCeilingThenReturnsToZero()
    {
        var estimate = FixtureEstimate();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: estimate.TotalBytes);
        var request = Request();
        using var profile = ChartRenderProfile.CreateAiRecognitionV1(request.Background);
        var prior = AiChartImageRenderer.Render(request, profile);
        using var result = AiChartImageRenderer.RenderEncoded(request, profile, ImageExportFormat.Png, null, estimate, budget);
        Assert.Equal(prior.Png, result.Image.Bytes.ToArray());
        Assert.Equal(prior.Bars, result.Geometry.Bars);
        Assert.Empty(result.Geometry.Png);
        Assert.Equal(estimate.TotalBytes, budget.CurrentReservedBytes);
        Assert.Throws<ChartImageResourceLimitException>(() =>
            AiChartImageRenderer.RenderEncoded(request, profile, ImageExportFormat.Png, null, estimate, budget));
        output.WriteLine($"ceiling={estimate.TotalBytes} held={budget.CurrentReservedBytes} pngDelta=0");
        result.Dispose();
        result.Dispose();
        Assert.Equal(0, budget.CurrentReservedBytes);
        using var shortBudget = new ResourceBudgetCoordinator(explicitCeilingBytes: estimate.TotalBytes - 1);
        Assert.Throws<ChartImageResourceLimitException>(() =>
            AiChartImageRenderer.RenderEncoded(request, profile, ImageExportFormat.Png, null, estimate, shortBudget));
        Assert.Equal(0, shortBudget.CurrentReservedBytes);
    }

    [Fact]
    public void ReturnsReservationOnRendererAndEncodingFailureAndCancellation()
    {
        var request = Request();
        var estimate = FixtureEstimate();
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: estimate.TotalBytes);
        using var profile = ChartRenderProfile.CreateAiRecognitionV1(request.Background);
        Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderEncoded(
            request with { Candles = Array.Empty<CandleData>() }, profile, ImageExportFormat.Jpeg, null, estimate, budget));
        Assert.Equal(0, budget.CurrentReservedBytes);
        var tiny = new ChartImageResourceEstimate(Width, Height, 1, 1, 1, 32768, 0);
        Assert.Throws<InvalidOperationException>(() =>
            AiChartImageRenderer.RenderEncoded(request, profile, ImageExportFormat.Webp, null, tiny, budget));
        Assert.Equal(0, budget.CurrentReservedBytes);
        using var stop = new CancellationTokenSource();
        var cancelOnAdmission = new CancelOnAdmission(budget, stop);
        Assert.ThrowsAny<OperationCanceledException>(() =>
            AiChartImageRenderer.RenderEncoded(request, profile, ImageExportFormat.Webp, null, estimate, cancelOnAdmission, stop.Token));
        Assert.Equal(0, budget.CurrentReservedBytes);
        output.WriteLine("rendererError=0 encodedOutputError=0 cancelledAfterAdmission=0");
    }

    [Theory]
    [InlineData(ChartType.Candlestick, ImageExportFormat.Png, SKEncodedImageFormat.Png)]
    [InlineData(ChartType.Line, ImageExportFormat.Webp, SKEncodedImageFormat.Webp)]
    public void IntegratedTypedRouteKeepsGeometryAndEncodesOnlyTheChosenSurface(
        ChartType type, ImageExportFormat format, SKEncodedImageFormat expectedCodec)
    {
        var options = new GlobalChartSettings();
        var estimate = FixtureEstimate();
        using var seriesBudget = new ResourceBudgetCoordinator(explicitCeilingBytes: estimate.TotalBytes);
        using var imageBudget = new ResourceBudgetCoordinator(explicitCeilingBytes: estimate.TotalBytes);
        var raw = Request();
        using var series = ChartTypeSeriesBuilder.Build(
            ChartTypeRenderContract.Resolve(type, null, options), raw.Candles, 0, raw.Candles.Count, seriesBudget);
        using var profile = ChartRenderProfile.CreateUserSettings(
            new ChartAppearanceSnapshot(options, AppThemeMode.Light, ThemeColors.Light,
                new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>()), includeHeader: false);
        var request = raw with
        {
            Background = AiChartBackground.Transparent,
            TypedSeries = series,
            LayoutOptions = new AiChartLayoutOptions(Minimal: new(IncludeGrid: false, IncludeLegend: false, IncludeTimeAxis: false)),
        };
        var baseline = AiChartImageRenderer.Render(request, profile);
        var jpeg = Assert.Throws<ArgumentException>(() => AiChartImageRenderer.RenderEncoded(
            request, profile, ImageExportFormat.Jpeg, null, estimate, imageBudget));
        Assert.Equal("transparentBackground", jpeg.ParamName);
        Assert.Equal(0, imageBudget.CurrentReservedBytes);

        using var encoded = AiChartImageRenderer.RenderEncoded(request, profile, format, null, estimate, imageBudget);
        using var content = SKData.CreateCopy(encoded.Image.Bytes.ToArray());
        using var codec = SKCodec.Create(content);
        using var pixels = SKBitmap.Decode(content);
        Assert.NotNull(codec);
        Assert.NotNull(pixels);
        Assert.Equal(expectedCodec, codec.EncodedFormat);
        Assert.Equal((Width, Height), (pixels.Width, pixels.Height));
        Assert.Equal((byte)0, pixels.GetPixel(0, 0).Alpha);
        Assert.Equal(baseline.Bars, encoded.Geometry.Bars);
        Assert.Equal(baseline.Axes, encoded.Geometry.Axes);
        Assert.Empty(encoded.Geometry.Png);
        Assert.Equal(estimate.TotalBytes, imageBudget.CurrentReservedBytes);
        if (format == ImageExportFormat.Png)
            Assert.Equal(baseline.Png, encoded.Image.Bytes.ToArray());
        encoded.Dispose();
        Assert.Equal(0, imageBudget.CurrentReservedBytes);
        Assembly core = typeof(AiChartImageRenderer).Assembly;
        output.WriteLine($"type={type}; format={codec.EncodedFormat}; pixels={pixels.Width}x{pixels.Height}; alpha={pixels.GetPixel(0, 0).Alpha}; bytes={encoded.Image.Bytes.Length}; geometryDelta=0; afterDispose=0; runtime={RuntimeInformation.FrameworkDescription}; pid={Environment.ProcessId}; Core MVID={core.ManifestModule.ModuleVersionId}; Core SHA={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(core.Location)))}");
    }

    [Theory]
    [InlineData(Width, Height)]
    [InlineData(1920, 1200)]
    public async Task ConcurrentActualPngJpegAndWebpWorkersHoldOnlyTheirOwnReservations(int width, int height)
    {
        var estimate = FixtureEstimate(width, height);
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        long priorPeak = process.PeakWorkingSet64;
        ImageExportFormat[] formats = [ImageExportFormat.Png, ImageExportFormat.Jpeg, ImageExportFormat.Webp];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: estimate.TotalBytes * formats.Length);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = formats.Select(_ => new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
        var workers = formats.Select((format, index) => Task.Run(async () =>
        {
            try
            {
                var request = Request(width, height);
                using var profile = ChartRenderProfile.CreateAiRecognitionV1(request.Background);
                using var result = AiChartImageRenderer.RenderEncoded(request, profile, format, null, estimate, budget, stop.Token);
                Assert.Equal(width, result.Image.Width);
                Assert.Equal(height, result.Image.Height);
                Assert.Equal(format, result.Image.Format);
                arrived[index].TrySetResult($"{format}={result.Image.Bytes.Length}");
                await release.Task.WaitAsync(stop.Token);
            }
            catch (Exception error)
            {
                arrived[index].TrySetException(error);
                throw;
            }
        })).ToArray();

        try
        {
            string[] payloads = await Task.WhenAll(arrived.Select(x => x.Task)).WaitAsync(stop.Token);
            Assert.Equal(estimate.TotalBytes * formats.Length, budget.CurrentReservedBytes);
            process.Refresh();
            output.WriteLine($"{width}x{height} {string.Join(" ", payloads)} held={budget.CurrentReservedBytes} "
                + $"processPeakWorkingSetBefore={priorPeak} processPeakWorkingSetAfter={process.PeakWorkingSet64}");
        }
        finally
        {
            release.TrySetResult();
            await Task.WhenAll(workers).WaitAsync(stop.Token);
        }

        Assert.Equal(0, budget.CurrentReservedBytes);
        output.WriteLine("drained=0 fixture lease accounting only; not a codec workspace peak measurement");
    }

    [Fact]
    [Trait(TestTraits.CategoryKey, TestTraits.Slow)]
    public void Png1920RasterEvidencePinsLoadedCodecAndPngLayout()
    {
        const int width = 1920, height = 1200, rowBytes = width * 4, seed = 20261221;
        const int maxRawPngBytes = 9_233_598;
        const int maxIdatBytes = 9_220_025;

        // Exercise the actual chart renderer once with its existing fixture reservation.
        var request = Request(width, height);
        var estimate = FixtureEstimate(width, height);
        using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: estimate.TotalBytes);
        using var profile = ChartRenderProfile.CreateAiRecognitionV1(request.Background);
        using (var chart = AiChartImageRenderer.RenderEncoded(
            request, profile, ImageExportFormat.Png, null, estimate, coordinator))
        {
            Assert.Equal(width, chart.Image.Width);
            Assert.Equal(height, chart.Image.Height);
            Assert.Equal("image/png", chart.Image.MimeType);
            Assert.Equal(estimate.TotalBytes, coordinator.CurrentReservedBytes);
            RecordPngLayout(chart.Image.Bytes.Span, "actual-chart");
        }

        Assert.Equal(0, coordinator.CurrentReservedBytes);

        // Use the identical owning raster + full snapshot route, not SKImage.FromBitmap.
        // The source bitmap and paint are disposed before snapshot. This is an output
        // and provenance measurement, not a native working-memory measurement.
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var raster = SKSurface.Create(info)
            ?? throw new InvalidOperationException("Cannot create the test raster.");
        using (var input = new SKBitmap(info))
        using (var paint = new SKPaint { BlendMode = SKBlendMode.Src })
        {
            var random = new Random(seed);
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int value = random.Next();
                    input.SetPixel(x, y, new SKColor((byte)value, (byte)(value >> 8),
                        (byte)(value >> 16), (byte)(value >> 23)));
                }
            }

            input.SetPixel(0, 0, SKColors.Transparent);
            raster.Canvas.DrawBitmap(input, 0, 0, paint);
        }

        using (var pixmap = raster.PeekPixels())
        {
            Assert.NotNull(pixmap);
            Assert.Equal(rowBytes, pixmap.RowBytes);
        }

        using var image = raster.Snapshot();
        Assert.NotNull(image);
        Assert.False(image.IsTextureBacked);
        Assert.Equal(SKColorType.Rgba8888, image.ColorType);
        Assert.Equal(SKAlphaType.Premul, image.AlphaType);
        Assert.Null(image.ColorSpace);

        ChartEncodedImage encoded = ChartImageEncodingService.EncodeValidated(
            image, ImageExportFormat.Png, null, transparentBackground: true, maxEncodedBytes: maxRawPngBytes);
        Assert.Equal(width, encoded.Width);
        Assert.Equal(height, encoded.Height);
        Assert.Equal("image/png", encoded.MimeType);
        Assert.InRange(encoded.Bytes.Length, 9_000_001, maxRawPngBytes);
        RecordPngLayout(encoded.Bytes.Span, "high-entropy-raster");

        using var process = Process.GetCurrentProcess();
        output.WriteLine($"pid={process.Id}; runtime={RuntimeInformation.FrameworkDescription}; arch={RuntimeInformation.ProcessArchitecture}; seed={seed}; rasterRowBytes={rowBytes}; nativeWorkspace=NotMeasured");
        RecordManaged("core", typeof(ChartImageEncodingService).Assembly);
        RecordManaged("tests", typeof(ChartImageResourceAdmissionTests).Assembly);
        RecordManaged("skia-managed", typeof(SKImage).Assembly);
        if (OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == Architecture.X64)
        {
            ProcessModule module = Assert.Single(process.Modules.Cast<ProcessModule>().Where(m =>
                string.Equals(m.ModuleName, "libSkiaSharp.dll", StringComparison.OrdinalIgnoreCase)));
            output.WriteLine($"skia-native path={module.FileName}; size={new FileInfo(module.FileName).Length}; sha256={FileSha(module.FileName)}");
        }

        void RecordPngLayout(ReadOnlySpan<byte> png, string route)
        {
            Assert.InRange(png.Length, 61, maxRawPngBytes);
            Assert.Equal(0x89504E470D0A1A0AUL, BinaryPrimitives.ReadUInt64BigEndian(png));
            int offset = 8, chunks = 0, idat = 0, idatBytes = 0, previousIdat = 0;
            byte cmf = 0, flg = 0;
            bool end = false;
            while (offset <= png.Length - 12)
            {
                Assert.False(end);
                int size = BinaryPrimitives.ReadInt32BigEndian(png.Slice(offset, 4));
                Assert.InRange(size, 0, png.Length - offset - 12);
                uint kind = BinaryPrimitives.ReadUInt32BigEndian(png.Slice(offset + 4, 4));
                ReadOnlySpan<byte> payload = png.Slice(offset + 8, size);
                if (chunks == 0)
                {
                    Assert.Equal(0x49484452U, kind); // IHDR
                    Assert.Equal(13, size);
                    Assert.Equal(width, BinaryPrimitives.ReadInt32BigEndian(payload));
                    Assert.Equal(height, BinaryPrimitives.ReadInt32BigEndian(payload[4..]));
                    Assert.Equal(8, (int)payload[8]);
                    Assert.Equal(6, (int)payload[9]); // RGBA
                    Assert.Equal(0, (int)(payload[10] | payload[11] | payload[12]));
                }
                else if (chunks == 1)
                {
                    Assert.Equal(0x73424954U, kind); // sBIT
                    Assert.Equal(4, size);
                    Assert.Equal(0x08080808U, BinaryPrimitives.ReadUInt32BigEndian(payload));
                }
                else if (kind == 0x49454E44U) // IEND
                {
                    Assert.Equal(0, size);
                    end = true;
                }
                else
                {
                    Assert.Equal(0x49444154U, kind); // IDAT only: no ICC or comments
                    Assert.InRange(size, 1, 8192);
                    if (idat == 0)
                    {
                        Assert.True(size >= 2);
                        cmf = payload[0];
                        flg = payload[1];
                        Assert.Equal(0x78, (int)cmf); // 32 KiB deflate window
                        Assert.Equal(0, flg & 0x20); // no preset dictionary
                        Assert.Equal(0, ((cmf << 8) + flg) % 31);
                    }
                    else
                    {
                        Assert.Equal(8192, previousIdat);
                    }

                    previousIdat = size;
                    idat++;
                    idatBytes += size;
                }

                offset += size + 12;
                chunks++;
            }

            Assert.True(end);
            Assert.Equal(png.Length, offset);
            Assert.InRange(idat, 1, 1126);
            Assert.InRange(idatBytes, 1, maxIdatBytes);
            Assert.Equal(61 + idatBytes + 12 * idat, png.Length);
            output.WriteLine($"route={route}; size={width}x{height}; pngBytes={png.Length}; idatCount={idat}; idatBytes={idatBytes}; lastIdat={previousIdat}; cmf={cmf:X2}; flg={flg:X2}; ancillary=sBIT-only");
        }

        void RecordManaged(string label, Assembly assembly)
        {
            string path = assembly.Location;
            output.WriteLine($"{label} path={path}; mvid={assembly.ManifestModule.ModuleVersionId}; sha256={FileSha(path)}");
        }

        static string FileSha(string path)
        {
            using var file = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(file));
        }
    }

    [Fact]
    [Trait(TestTraits.CategoryKey, TestTraits.Slow)]
    public async Task PngBatchMemoryProbe_MeasuresActualWorkingMemoryAndEncodedSize()
    {
        (int Width, int Height)[] sizes = [(1200, 800), (1920, 1080), (1920, 1200)];
        int[] workerCounts = [1, 2, 4];
        var options = new GlobalChartSettings();
        var appearance = new ChartAppearanceSnapshot(options, AppThemeMode.Light, ThemeColors.Light,
            new Dictionary<IndicatorType, CoreIndicatorSettings>(), Array.Empty<string>());

        // Warmup Skia/typefaces once outside baseline measurement
        using (var warmupBudget = new ResourceBudgetCoordinator(explicitCeilingBytes: 512L * 1024 * 1024))
        using (var warmupProfile = ChartRenderProfile.CreateUserSettings(appearance, includeHeader: true))
        {
            var warmReq = BuildProbeRequest(1200, 800, out _);
            var warmEst = new ChartImageResourceEstimate(1200, 800, 1, 1, 1200L * 800 * 4 + 32768, 32L * 1024 * 1024, 1024 * 1024);
            using var warmRes = AiChartImageRenderer.RenderEncoded(warmReq, warmupProfile, ImageExportFormat.Png, null, warmEst, warmupBudget);
            Assert.True(warmRes.Image.Bytes.Length > 0);
        }

        using var process = Process.GetCurrentProcess();
        long ceilingPrivateBytes = 0;

        foreach (var (width, height) in sizes)
        {
            AiChartImageRequest templateReq = BuildProbeRequest(width, height, out int barCount);
            long maxRawPngBytes = checked((long)width * height * 4L + height * 16L + 8192L);
            long rgbaBytes = (long)width * height * 4L;

            foreach (int parallelism in workerCounts)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                process.Refresh();
                long basePrivateBytes = process.PrivateMemorySize64;
                long baseWorkingSetBytes = process.WorkingSet64;
                long baseManagedBytes = GC.GetTotalMemory(forceFullCollection: true);

                // Hold active SKSurface + SKImage snapshot + SKData encoded buffer simultaneously across all workers
                // to observe actual peak live native + encoder footprint in ascending order.
                using var startBarrier = new Barrier(parallelism);
                using var holdBarrier = new Barrier(parallelism + 1);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                int maxPngBytes = 0;

                Task[] tasks = Enumerable.Range(0, parallelism).Select(_ => Task.Run(() =>
                {
                    using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul))!;
                    using var profile = ChartRenderProfile.CreateUserSettings(appearance, includeHeader: true);
                    var render = AiChartImageRenderer.Render(templateReq, profile, cts.Token);
                    using var decoded = SKBitmap.Decode(render.Png);
                    surface.Canvas.DrawBitmap(decoded, 0, 0);
                    startBarrier.SignalAndWait(cts.Token);
                    using SKImage image = surface.Snapshot();
                    using SKData encodedData = image.Encode(SKEncodedImageFormat.Png, AiChartImageStyle.PngQuality);
                    byte[] managedCopy = encodedData.ToArray();
                    InterlockedMax(ref maxPngBytes, managedCopy.Length);
                    holdBarrier.SignalAndWait(cts.Token);
                }, cts.Token)).ToArray();

                holdBarrier.SignalAndWait(cts.Token);
                process.Refresh();
                long peakPrivate = process.PrivateMemorySize64;
                if (peakPrivate > ceilingPrivateBytes) ceilingPrivateBytes = peakPrivate;
                long livePrivateDelta = peakPrivate - basePrivateBytes;
                long liveWorkingSetDelta = process.WorkingSet64 - baseWorkingSetBytes;
                long liveManagedDelta = GC.GetTotalMemory(forceFullCollection: false) - baseManagedBytes;
                long liveNativeDelta = Math.Max(0, livePrivateDelta - Math.Max(0, liveManagedDelta));
                await Task.WhenAll(tasks).WaitAsync(cts.Token);

                // Also verify RenderEncoded lease accounting on exact same geometry
                var probeEst = new ChartImageResourceEstimate(width, height, 1, 1, maxRawPngBytes, Math.Max(rgbaBytes, 4L * 1024 * 1024), 1024 * 1024);
                using var coordinator = new ResourceBudgetCoordinator(explicitCeilingBytes: probeEst.TotalBytes * parallelism);
                using var prof2 = ChartRenderProfile.CreateUserSettings(appearance, includeHeader: true);
                using var encodedRes = AiChartImageRenderer.RenderEncoded(templateReq, prof2, ImageExportFormat.Png, null, probeEst, coordinator);
                Assert.True(encodedRes.Image.Bytes.Length > 0);
                encodedRes.Dispose();
                Assert.Equal(0, coordinator.CurrentReservedBytes);

                output.WriteLine(
                    $"PROBE size={width}x{height} bars={barCount} workers={parallelism} rgbaBytes={rgbaBytes} "
                    + $"maxPngBytes={maxPngBytes} livePrivateDelta={livePrivateDelta} liveWorkingSetDelta={liveWorkingSetDelta} "
                    + $"liveManagedDelta={liveManagedDelta} liveNativeDelta={liveNativeDelta} perWorkerNative={(parallelism > 0 ? liveNativeDelta / parallelism : 0)}");
            }
        }

        static AiChartImageRequest BuildProbeRequest(int w, int h, out int barsUsed)
        {
            int maxAllowedBars = AiChartLayout.CheckSize(w, h, 10, includeVolume: true, oscillatorCount: 1, headerHeightPx: 40).MaxBarsForWidth;
            barsUsed = Math.Clamp(maxAllowedBars, 10, 500);
            DateTime epoch = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            int n = barsUsed;
            var bars = Enumerable.Range(0, n).Select(i =>
            {
                decimal o = 100m + (i % 17) * 1.2m + i * 0.05m;
                decimal c = o + ((i % 2 == 0) ? 1.5m : -1.1m);
                return new CandleData(epoch.AddDays(i), o, Math.Max(o, c) + 1.2m, Math.Min(o, c) - 1.0m, c, 100_000 + i * 500L);
            }).ToArray();
            decimal?[] sma = Enumerable.Range(0, n).Select(i => i >= 20 ? (decimal?)(102m + i * 0.05m) : null).ToArray();
            decimal?[] rsi = Enumerable.Range(0, n).Select(i => i >= 14 ? (decimal?)(45m + (i % 25)) : null).ToArray();
            return new AiChartImageRequest(bars, w, h, AiChartBackground.White, true,
                [new AiChartOverlay("sma20", IndicatorType.SMA, 20, [new AiChartLineSeries("Main", sma)])],
                [new AiChartOscillator("rsi14", [new AiChartLineSeries("Main", rsi)], 0m, 100m, IncludeZeroBaseline: false)]);
        }

        static void InterlockedMax(ref int target, int value)
        {
            int current;
            do
            {
                current = Volatile.Read(ref target);
                if (value <= current) return;
            } while (Interlocked.CompareExchange(ref target, value, current) != current);
        }
    }

    private sealed class CancelOnAdmission(IResourceBudgetCoordinator inner, CancellationTokenSource stop) : IResourceBudgetCoordinator
    {
        public long EffectiveCeilingBytes => inner.EffectiveCeilingBytes;
        public long CurrentReservedBytes => inner.CurrentReservedBytes;

        public bool TryAcquire(long estimatedBytes, out IDisposable? lease)
        {
            bool admitted = inner.TryAcquire(estimatedBytes, out lease);
            stop.Cancel();
            return admitted;
        }

        public ValueTask<IDisposable> AcquireAsync(long estimatedBytes, CancellationToken cancellationToken = default)
            => inner.AcquireAsync(estimatedBytes, cancellationToken);
    }
}
