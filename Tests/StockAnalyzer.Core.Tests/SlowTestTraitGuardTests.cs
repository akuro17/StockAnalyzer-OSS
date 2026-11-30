using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests;

/// <summary>
/// Enforces that every test class in <c>StockAnalyzer.Core.Tests</c> assigned to a heavy or external-process serial
/// collection (<c>LongRunningMeasurement</c>, <c>PythonIpc</c>, or <c>ChildProcess</c>), or declaring heavy opt-in
/// worker/qualification facts (<c>SmokeFact</c>, <c>AblationFact</c>, <c>RealQualification</c>), also carries
/// <c>[Trait(TestTraits.CategoryKey, TestTraits.Slow)]</c> so <c>Category!=Slow</c> fast-loop runs remain reliable.
/// </summary>
public sealed class SlowTestTraitGuardTests
{
    private static readonly HashSet<string> SlowCollections = new(StringComparer.Ordinal)
    {
        "LongRunningMeasurement",
        "PythonIpc",
        "ChildProcess",
    };

    private static readonly HashSet<string> HeavyFactAttributeNames = new(StringComparer.Ordinal)
    {
        "SmokeFactAttribute",
        "AblationFactAttribute",
        "RealQualificationAttribute",
        "ChildProcessFactAttribute",
        "ChildProcessTheoryAttribute",
    };

    private static bool HasTests(Type type)
        => type.GetMethods().Any(method => method.GetCustomAttributes(typeof(FactAttribute), inherit: true).Length > 0);

    private static bool HasHeavyOptInFact(Type type)
        => type.GetMethods().Any(method =>
            method.GetCustomAttributes(typeof(FactAttribute), inherit: true)
                .Any(attr => HeavyFactAttributeNames.Contains(attr.GetType().Name)));

    private static string? CollectionNameOf(Type type)
        => type.CustomAttributes
            .Where(attribute => attribute.AttributeType == typeof(CollectionAttribute) && attribute.ConstructorArguments.Count == 1)
            .Select(attribute => attribute.ConstructorArguments[0].Value as string)
            .FirstOrDefault(name => name is not null);

    private static bool HasSlowTrait(Type type)
        => type.CustomAttributes.Any(attribute =>
            attribute.AttributeType == typeof(TraitAttribute)
            && attribute.ConstructorArguments.Count == 2
            && string.Equals(attribute.ConstructorArguments[0].Value as string, TestTraits.CategoryKey, StringComparison.Ordinal)
            && string.Equals(attribute.ConstructorArguments[1].Value as string, TestTraits.Slow, StringComparison.Ordinal));

    private static IReadOnlyList<Type> SlowCandidateTestClasses()
        => typeof(SlowTestTraitGuardTests).Assembly.GetTypes()
            .Where(type => HasTests(type) &&
                ((CollectionNameOf(type) is { } collection && SlowCollections.Contains(collection)) || HasHeavyOptInFact(type)))
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void TestTraits_SlowConstantsMatchCanonicalStrings()
    {
        Assert.Equal("Category", TestTraits.CategoryKey);
        Assert.Equal("Slow", TestTraits.Slow);
    }

    [Fact]
    public void EverySlowCandidateTestClassCarriesSlowCategoryTrait()
    {
        IReadOnlyList<Type> candidates = SlowCandidateTestClasses();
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
            candidates.Select(type => type.Name).ToHashSet(StringComparer.Ordinal));

        List<string> missing = candidates
            .Where(type => !HasSlowTrait(type))
            .Select(type => $"{type.FullName} ([Collection(\"{CollectionNameOf(type) ?? "none"}\")])")
            .ToList();

        Assert.True(
            missing.Count == 0,
            "These heavy test classes are missing [Trait(TestTraits.CategoryKey, TestTraits.Slow)]: "
            + string.Join(", ", missing));
    }
}
