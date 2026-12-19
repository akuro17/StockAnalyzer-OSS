using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests;

/// <summary>Pins the Core-specific regression sentinels for the shared host coverage policy.</summary>
public sealed class SlowTestTraitGuardTests
{
    [Fact]
    public void TestTraits_SlowConstantsMatchCanonicalStrings()
    {
        Assert.Equal("Category", TestTraits.CategoryKey);
        Assert.Equal("Slow", TestTraits.Slow);
    }

    [Fact]
    public void CoreSlowCandidateSentinelsRemainCovered()
    {
        Assert.Superset(
            new HashSet<string>(StringComparer.Ordinal)
            {
                "GeometricRobustFitAndPromotionTests",
                "CoreVolumeProfileLevelsIndicatorTests",
                "PythonServiceReconnectionTests",
                "RlWorkerProcessTests",
                "StrictOnnxVerifierTests",
                "RlPortfolioTrainingSmokeTests",
                "RlQualificationTests",
            },
            SlowTestTraitCoverageTests.CurrentHostReport.Candidates.Select(candidate => candidate.Type.Name)
                .ToHashSet(StringComparer.Ordinal));
    }
}
