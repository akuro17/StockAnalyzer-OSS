using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.Tests
{
    public class PythonTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        [Fact]
        public async Task PythonProcessManager_CanStartAndConnect()
        {
            var settings = new StockAnalyzer.Avalonia.Services.MockStockAnalyzerSettings();
            await using var svc = new PythonService(settings) { IsUpdateSuppressed = true };
            
            try 
            {
                await svc.InitializeExternalProcessAsync();
                using var reply = System.Text.Json.JsonDocument.Parse(await svc.PingExternalProcessAsync());
                output.WriteLine("ping: " + reply.RootElement.GetRawText());
                Assert.Equal("pong", reply.RootElement.GetProperty("result").GetString());
                var rows = new List<StockAnalyzer.Core.Models.CandleData>();
                int attempts = 0;
                string complete = await svc.ExecuteTransactionAsync(async () =>
                {
                    using var empty = System.Text.Json.JsonDocument.Parse(await svc.SendCandlesAsync(rows));
                    output.WriteLine("empty transfer: " + empty.RootElement.GetRawText());
                    Assert.Equal(0, empty.RootElement.GetProperty("rows").GetInt32());
                    if (++attempts == 1) throw new System.IO.IOException("Test: repeat the whole transaction.");
                    rows.Add(new(new DateTime(2025, 1, 2), 10m, 12m, 9m, 11m, 4));
                    return await svc.SendCandlesAsync(rows);
                });
                Assert.Equal(2, attempts);
                using var one = System.Text.Json.JsonDocument.Parse(complete);
                output.WriteLine("one-row transfer: " + one.RootElement.GetRawText());
                Assert.Equal(1, one.RootElement.GetProperty("rows").GetInt32());
            }
            catch (Exception ex)
            {
                Console.WriteLine("PYTHON FAIL: " + ex.Message);
                throw;
            }
        }

        [Fact]
        public async Task ProfileChangeBetweenUploadAndCalculation_ReplaysTheEntireTransaction()
        {
            var caps = new StockAnalyzer.Core.Models.Settings.HardwareCapabilitySnapshot(16, 16L << 30, true);
            var profiles = new PerformanceProfileService(configFilePath: System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                Guid.NewGuid().ToString("N"), "profiles.json"), snapshot: caps, startupGpuOverrideBytes: null,
                legacyRenderingOptions: null, legacyInfrastructureOptions: null);
            var settings = new StockAnalyzer.Avalonia.Services.MockStockAnalyzerSettings();
            await using var svc = new PythonService(settings, performanceProfileService: profiles) { IsUpdateSuppressed = true };
            await svc.InitializeExternalProcessAsync();
            var rows = new List<StockAnalyzer.Core.Models.CandleData>();
            for (int i = 0; i < 4; i++)
                rows.Add(new(new DateTime(2025, 1, 1).AddDays(i), 10m, 11m, 9m, 10m, 1));
            int attempts = 0;
            string response = await svc.ExecuteTransactionAsync(async () =>
            {
                ++attempts;
                using var upload = System.Text.Json.JsonDocument.Parse(await svc.SendCandlesAsync(rows));
                Assert.Equal(4, upload.RootElement.GetProperty("rows").GetInt32());
                output.WriteLine($"attempt={attempts}; upload={upload.RootElement.GetRawText()}");
                if (attempts == 1)
                    await profiles.CreateCustomProfileAsync("Two", StockAnalyzer.Core.Models.Settings.PerformanceProfile.BuiltInEcoId,
                        profiles.ActiveProfile.Parameters with { AutoScaleParallelism = false, MaxParallelism = 2 }, setActive: true);
                return await svc.CalculateFftTrendFilterAsync(4, 1);
            });
            output.WriteLine($"attempts={attempts}; calculation={response}");
            using var reply = System.Text.Json.JsonDocument.Parse(response);
            Assert.Equal("ok", reply.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, attempts);
            Assert.Equal(10d, reply.RootElement.GetProperty("result").GetProperty("trend")[3].GetDouble());
        }

        [Fact]
        public async Task PythonProcessManager_WithInvalidCustomPythonPath_ThrowsFileNotFoundException()
        {
            var baseSettings = new StockAnalyzer.Avalonia.Services.MockStockAnalyzerSettings();
            var settings = new CustomPythonSettings(baseSettings, "C:\\invalid_python_path_xyz\\python.exe");
            
            await using var manager = new PythonProcessManager(settings);
            
            await Assert.ThrowsAsync<System.IO.FileNotFoundException>(async () => 
            {
                await manager.StartAsync();
            });
        }

        private class CustomPythonSettings : IStockAnalyzerSettings
        {
            private readonly IStockAnalyzerSettings _base;
            public CustomPythonSettings(IStockAnalyzerSettings baseSettings, string pythonPath)
            {
                _base = baseSettings;
                PythonPath = pythonPath;
            }
            public string? PythonPath { get; }
            public string PythonScriptDirectory => _base.PythonScriptDirectory;
            public string PythonServerScriptName => _base.PythonServerScriptName;
            public int PythonMaxRetries => _base.PythonMaxRetries;
            public int PythonBackoffMs => _base.PythonBackoffMs;
            public int PythonHealthCheckIntervalMs => _base.PythonHealthCheckIntervalMs;
            public int PipeConnectPollIntervalMs => _base.PipeConnectPollIntervalMs;
            public int SyncTimeoutMinutes => _base.SyncTimeoutMinutes;
            public IReadOnlyList<string> PythonEssentialPackages => _base.PythonEssentialPackages;
            public int DisposeWaitMs => _base.DisposeWaitMs;
            public string DefaultSymbol => _base.DefaultSymbol;
            public string RenkoUpColor => _base.RenkoUpColor;
            public string RenkoDownColor => _base.RenkoDownColor;
            public string KagiUpColor => _base.KagiUpColor;
            public string KagiDownColor => _base.KagiDownColor;
            public string PnfUpColor => _base.PnfUpColor;
            public string PnfDownColor => _base.PnfDownColor;
            public string GetReverseWatchPhaseColor(int phase) => _base.GetReverseWatchPhaseColor(phase);
            public string? ScreeningDataPath => _base.ScreeningDataPath;
            public IReadOnlyList<string> DefaultScreenerSymbols => _base.DefaultScreenerSymbols;
            public string PipeName => _base.PipeName;
            public int PipeConnectionTimeoutMs => _base.PipeConnectionTimeoutMs;
            public int ScreenerMaxParallelism => _base.ScreenerMaxParallelism;
            public decimal ZigzagThresholdPercent => _base.ZigzagThresholdPercent;
            public int PatternRecognitionMinWindow => _base.PatternRecognitionMinWindow;
            public int PatternRecognitionMaxWindow => _base.PatternRecognitionMaxWindow;
            public int PatternRecognitionWindowStep => _base.PatternRecognitionWindowStep;
            public double PatternRecognitionDefaultThreshold => _base.PatternRecognitionDefaultThreshold;
            public int CircuitBreakerMinimumThroughput => _base.CircuitBreakerMinimumThroughput;
            public double CircuitBreakerFailureRatio => _base.CircuitBreakerFailureRatio;
            public int CircuitBreakerBreakDurationMs => _base.CircuitBreakerBreakDurationMs;
            public int CircuitBreakerSamplingDurationMs => _base.CircuitBreakerSamplingDurationMs;
            public string PredictionModelPath => _base.PredictionModelPath;
            public int PredictionWindowSize => _base.PredictionWindowSize;
            public StockAnalyzer.Core.Models.PredictionFeatureMode PredictionFeatureMode => _base.PredictionFeatureMode;
            public float PredictionConfidenceThreshold => _base.PredictionConfidenceThreshold;
            public string? PredictionInputNodeName => _base.PredictionInputNodeName;
            public string? PredictionOutputNodeName => _base.PredictionOutputNodeName;
            public System.Collections.Generic.IReadOnlyList<string> PredictionClassLabels => _base.PredictionClassLabels;
            public int PredictionRetryMaxAttempts => _base.PredictionRetryMaxAttempts;
            public int PredictionRetryBaseDelayMs => _base.PredictionRetryBaseDelayMs;
            public int PredictionRetryMaxDelayMs => _base.PredictionRetryMaxDelayMs;
            public string? LocaleResourcePath => _base.LocaleResourcePath;
        }
    }
}
