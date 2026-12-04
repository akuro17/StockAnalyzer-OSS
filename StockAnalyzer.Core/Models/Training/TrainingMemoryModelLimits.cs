using System;

namespace StockAnalyzer.Core.Models.Training;

/// <summary>
/// The measured memory model of one supervised training process, used by <c>TrainingCapPolicy</c>:
/// <c>estimate = Base + K100 / 100 * samples * window * channels * bytes per element</c>.
/// </summary>
/// <remarks>
/// <para>
/// Measured 2026-12-04 on Windows, CPU only, 31.4 GiB RAM, 12 logical processors, 8 threads: Python 3.13.17, NumPy 2.5.2, TensorFlow 2.22.0,
/// PyTorch 2.13.0+cpu, LightGBM 4.7.0, Polars 1.44.1, ONNX Runtime 1.29.0, tf2onnx 1.17.0. Window 60, horizon 5, 5 walk-forward splits,
/// classification, LSTM (PyTorch, TensorFlow), no ensemble, no CPCV, no calibration, price channels only. Peak = process peak working set.
/// <c>Base</c> is the largest peak at 1,000 samples (the 64-channel run; that size used a purge gap of 0). <c>K100</c> is the largest measured
/// ratio per population sample (what the sample limit is compared with) times 1.5, rounded up once.
/// </para>
/// <para>
/// Largest measured size (total windows) per framework: LightGBM 5 channels 25,000 (population 20,505) and 64 channels 10,000; PyTorch and
/// TensorFlow 5 channels 50,000 (population 41,010) and 64 channels 4,000; fixed z-score 10,000. LightGBM with 5 channels peaked at only
/// 411 MiB at 25,000, below its <c>Base</c>; its <c>K100</c> comes from the 64-channel run. For PyTorch and TensorFlow the largest ratio is
/// the 5-channel run at 50,000.
/// </para>
/// <para>
/// Not every job under the automatic ceiling is inside the measured range: LightGBM with 5 channels was measured to about half of it, and
/// <see cref="MeasuredAutoCapCeiling"/> counts population samples, so with fewer than about 1,900 windows per symbol the total windows can
/// exceed 50,000, and with 2 splits reach about 61,000 (feature modes bounded by the population only).
/// </para>
/// <para>
/// Not measured: cnn, gru and attention, other windows, ensemble, CPCV, calibration, indicator channels, Linux, macOS. The Python requirements
/// pin only lower bounds: measure again when a training library changes its major version.
/// </para>
/// </remarks>
public static class TrainingMemoryModelLimits
{
    public const long LightGbmBaseBytes = 635_260_928L;
    public const long PyTorchBaseBytes = 1_087_549_440L;
    public const long TensorFlowBaseBytes = 1_087_832_064L;

    /// <summary>The ratio in hundredths. Every value is at least 100: an automatic tensor limit then always fits the hard memory budget.</summary>
    public const long LightGbmRatioPercent = 695;
    public const long PyTorchRatioPercent = 2701;
    public const long TensorFlowRatioPercent = 715;

    /// <summary>The largest sample limit chosen without a user or environment value (population samples).</summary>
    public const int MeasuredAutoCapCeiling = 40_000;

    /// <summary>The largest expanded channel count whose automatic limit is raised.</summary>
    public const int MeasuredChannels = TrainingResourceOverrides.RawOhlcvChannels;

    /// <summary>The largest window whose automatic limit is raised.</summary>
    public const int MeasuredWindowSize = 60;

    /// <summary>The network architecture that was measured; LightGBM has one architecture and needs no name.</summary>
    public const string MeasuredNetworkArchitecture = "lstm";

    /// <summary>The framework of the reference shape the settings page quotes: the one with the largest memory ratio.</summary>
    public const TrainingFramework ReferenceFramework = TrainingFramework.PyTorch;

    /// <summary>Bytes per tensor element of an ordinary run and of a fixed z-score run (which keeps float64 data).</summary>
    public const int ElementBytes = TrainingResourceOverrides.Float32Bytes;
    public const int FixedZScoreElementBytes = sizeof(double);

    public static (long BaseBytes, long RatioPercent) For(TrainingFramework framework) => framework switch
    {
        TrainingFramework.LightGBM => (LightGbmBaseBytes, LightGbmRatioPercent),
        TrainingFramework.PyTorch => (PyTorchBaseBytes, PyTorchRatioPercent),
        TrainingFramework.TensorFlow => (TensorFlowBaseBytes, TensorFlowRatioPercent),
        _ => throw new ArgumentOutOfRangeException(nameof(framework), framework, "No memory model for this framework."),
    };
}
