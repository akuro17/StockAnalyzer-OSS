#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.TestSupport;

/// <summary>Each declared host compiles this once and inspects exactly its own assembly.</summary>
public sealed class SlowTestTraitCoverageTests
{
    private static readonly Lazy<SlowTestTraitPolicy.Report> HostReport = new(() =>
        SlowTestTraitPolicy.Inspect(new[] { typeof(SlowTestTraitCoverageTests).Assembly }));

    private readonly ITestOutputHelper _output;

    public SlowTestTraitCoverageTests(ITestOutputHelper output) => _output = output;

    internal static SlowTestTraitPolicy.Report CurrentHostReport => HostReport.Value;

    [Fact]
    public void DeclaredHostHasNoMissingClassLevelTraits()
    {
        var report = CurrentHostReport;
        Assert.Equal(typeof(SlowTestTraitCoverageTests).Assembly.FullName, Assert.Single(report.AssemblyIdentities));
        _output.WriteLine($"Covered assembly: {report.AssemblyIdentities[0]} | Candidates: {report.Candidates.Count}");
        var missing = report.MissingSlowTraits.ToArray();
        Assert.True(missing.Length == 0,
            "These test classes are missing [Trait(TestTraits.CategoryKey, TestTraits.Slow)]:\n"
            + string.Join("\n", missing.Select(candidate => candidate.ToString())));
    }

    [Fact]
    public void ExplicitAssemblyList_RejectsNullEmptyAndNullMembers()
    {
        Assert.Throws<ArgumentNullException>(() => SlowTestTraitPolicy.Inspect(null!));
        Assert.Throws<ArgumentException>(() => SlowTestTraitPolicy.Inspect(Array.Empty<Assembly>()));
        Assert.Throws<ArgumentException>(() => SlowTestTraitPolicy.Inspect(new Assembly[] { null! }));
    }

    [Fact]
    public void ExplicitNonHostAssembly_ReportsMissingTraitsAndPassesAfterCorrection()
    {
        var bad = BuildFixture("SlowPolicyFixture.Missing", corrected: false);
        var good = BuildFixture("SlowPolicyFixture.Corrected", corrected: true);
        var host = typeof(SlowTestTraitCoverageTests).Assembly;

        // Declare the second assembly explicitly and verify repeat entries do not change coverage.
        var badReport = SlowTestTraitPolicy.Inspect(new[] { host, bad, bad });
        var reversed = SlowTestTraitPolicy.Inspect(new[] { bad, host });
        Assert.Equal(2, badReport.AssemblyIdentities.Count);
        Assert.Equal(reversed.AssemblyIdentities.ToArray(), badReport.AssemblyIdentities.ToArray());
        Assert.Equal(reversed.Candidates.Select(candidate => candidate.ToString()).ToArray(),
            badReport.Candidates.Select(candidate => candidate.ToString()).ToArray());

        Assert.Equal(new[] { "Fixture.A_CollectionFact", "Fixture.B_CollectionTheory", "Fixture.C_HeavyFact" },
            badReport.Candidates.Where(candidate => candidate.AssemblyIdentity == bad.FullName)
                .Select(candidate => candidate.Type.FullName).ToArray());
        var missing = badReport.MissingSlowTraits.Where(candidate => candidate.AssemblyIdentity == bad.FullName).ToArray();
        Assert.Equal(new[] { "Fixture.A_CollectionFact", "Fixture.C_HeavyFact" },
            missing.Select(candidate => candidate.Type.FullName).ToArray());
        Assert.Equal(new[] { "collection LongRunningMeasurement", "SmokeFactAttribute" },
            missing.Select(candidate => candidate.Reason).ToArray());

        var corrected = SlowTestTraitPolicy.Inspect(new[] { host, good });
        Assert.Equal(3, corrected.Candidates.Count(candidate => candidate.AssemblyIdentity == good.FullName));
        Assert.DoesNotContain(corrected.MissingSlowTraits, candidate => candidate.AssemblyIdentity == good.FullName);
    }

    [Fact]
    public void DistinctAssembliesWithSameIdentity_AreScannedRegardlessOfDeclarationOrder()
    {
        const string name = "SlowPolicyFixture.SameIdentity";
        var untagged = BuildFixture(name, corrected: false);
        var tagged = BuildFixture(name, corrected: true);
        Assert.NotSame(untagged, tagged);
        Assert.Equal(untagged.FullName, tagged.FullName);

        var first = SlowTestTraitPolicy.Inspect(new[] { untagged, tagged, untagged });
        var reversed = SlowTestTraitPolicy.Inspect(new[] { tagged, untagged, tagged });

        Assert.Equal(2, first.AssemblyIdentities.Count);
        Assert.Equal(6, first.Candidates.Count);
        var missing = first.MissingSlowTraits.ToArray();
        Assert.Equal(2, missing.Length);
        Assert.All(missing, candidate =>
            Assert.Same(untagged.GetType(candidate.Type.FullName!, throwOnError: true), candidate.Type));
        Assert.Equal(first.Candidates.Select(candidate => (candidate.ToString(), candidate.HasSlowTrait)).ToArray(),
            reversed.Candidates.Select(candidate => (candidate.ToString(), candidate.HasSlowTrait)).ToArray());
        Assert.Equal(missing.Select(candidate => candidate.ToString()).ToArray(),
            reversed.MissingSlowTraits.Select(candidate => candidate.ToString()).ToArray());
    }

    private static Assembly BuildFixture(string name, bool corrected)
    {
        // This runtime-only assembly is not a test project or a discovery source. Its methods/attributes would throw if invoked.
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule(name);

        AddFixture("A_CollectionFact", typeof(FixtureFactAttribute), "LongRunningMeasurement", corrected, methodSlow: true);
        AddFixture("B_CollectionTheory", typeof(FixtureTheoryAttribute), "PythonIpc", classSlow: true);
        AddFixture("C_HeavyFact", typeof(SmokeFactAttribute), null, corrected);
        AddFixture("D_QuickFact", typeof(FixtureFactAttribute), null, classSlow: false);
        AddFixture("E_CollectionWithoutTest", null, "ChildProcess", classSlow: false);
        return assembly;

        void AddFixture(string typeName, Type? fact, string? collection, bool classSlow, bool methodSlow = false)
        {
            var type = module.DefineType($"Fixture.{typeName}", TypeAttributes.Public | TypeAttributes.Sealed);
            if (collection is not null)
            {
                type.SetCustomAttribute(new CustomAttributeBuilder(
                    typeof(CollectionAttribute).GetConstructor(new[] { typeof(string) })!, new object[] { collection }));
            }

            if (classSlow)
            {
                type.SetCustomAttribute(CreateSlowTrait());
            }

            var method = type.DefineMethod("Sample", MethodAttributes.Public, typeof(void), Type.EmptyTypes);
            if (fact is not null)
            {
                method.SetCustomAttribute(new CustomAttributeBuilder(fact.GetConstructor(Type.EmptyTypes)!, Array.Empty<object>()));
            }

            if (methodSlow)
            {
                method.SetCustomAttribute(CreateSlowTrait());
            }

            var il = method.GetILGenerator();
            il.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor(Type.EmptyTypes)!);
            il.Emit(OpCodes.Throw);
            type.CreateType();
        }

        static CustomAttributeBuilder CreateSlowTrait() => new(
            typeof(TraitAttribute).GetConstructor(new[] { typeof(string), typeof(string) })!,
            new object[] { TestTraits.CategoryKey, TestTraits.Slow });
    }

    public sealed class FixtureFactAttribute : FactAttribute
    {
        public FixtureFactAttribute() => throw new InvalidOperationException("Metadata fixture attributes must not be constructed.");
    }

    public sealed class FixtureTheoryAttribute : TheoryAttribute
    {
        public FixtureTheoryAttribute() => throw new InvalidOperationException("Metadata fixture attributes must not be constructed.");
    }

    public sealed class SmokeFactAttribute : FactAttribute
    {
        public SmokeFactAttribute() => throw new InvalidOperationException("Metadata fixture attributes must not be constructed.");
    }
}
