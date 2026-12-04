using System;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.TestSupport;

/// <summary>
/// An <see cref="ITrainingLimitSource"/> with an injected snapshot, so no file and no hardware of the test machine is read. Compiled into the
/// test projects that link it. Without <c>settings</c>, reading <see cref="ResourceSettings"/> fails the test that did not expect it.
/// </summary>
internal sealed class FixedTrainingLimitSource(TrainingLimitSnapshot snapshot, ITrainingResourceSettings? settings = null) : ITrainingLimitSource
{
    public TrainingLimitSnapshot Capture() => snapshot;

    public ITrainingResourceSettings ResourceSettings => settings ?? throw new NotSupportedException();
}
