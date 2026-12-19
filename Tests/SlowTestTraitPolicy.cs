#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;

namespace StockAnalyzer.TestSupport;

/// <summary>Classifies only the explicitly supplied xUnit test assemblies without instantiating attributes or tests.</summary>
internal static class SlowTestTraitPolicy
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

    private static readonly HashSet<string> MeasurementSentinels = new(StringComparer.Ordinal)
    {
        "StockAnalyzer.Benchmarks.PatternFlagPerformanceMeasurementTests",
        "StockAnalyzer.Benchmarks.DslIndicatorBridgePerformanceMeasurementTests",
    };

    internal sealed record Candidate(string AssemblyIdentity, Type Type, string Reason, bool HasSlowTrait)
    {
        public override string ToString() => $"{AssemblyIdentity} | {Type.FullName} | {Reason}";
    }

    internal sealed record Report(IReadOnlyList<string> AssemblyIdentities, IReadOnlyList<Candidate> Candidates)
    {
        internal IEnumerable<Candidate> MissingSlowTraits => Candidates.Where(candidate => !candidate.HasSlowTrait);
    }

    internal static Report Inspect(IReadOnlyList<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        if (assemblies.Count == 0)
        {
            throw new ArgumentException("Declare at least one test assembly.", nameof(assemblies));
        }

        var declared = new HashSet<Assembly>(ReferenceEqualityComparer.Instance);
        var inspected = new List<(Assembly Assembly, string Identity)>();
        foreach (var assembly in assemblies)
        {
            if (assembly is null)
            {
                throw new ArgumentException("Declared test assemblies cannot contain null.", nameof(assemblies));
            }

            if (declared.Add(assembly))
            {
                var identity = assembly.FullName ?? throw new ArgumentException("A declared assembly has no identity.", nameof(assemblies));
                inspected.Add((assembly, identity));
            }
        }

        var ordered = inspected.OrderBy(entry => entry.Identity, StringComparer.Ordinal).ToArray();
        var identities = ordered.Select(entry => entry.Identity).ToArray();
        var candidates = new List<Candidate>();
        foreach (var (assembly, identity) in ordered)
        {
            try
            {
                foreach (var type in assembly.GetTypes())
                {
                    if (type.IsClass && !type.IsAbstract && TryGetCandidate(type, identity) is { } candidate)
                    {
                        candidates.Add(candidate);
                    }
                }
            }
            catch (ReflectionTypeLoadException error)
            {
                var failures = error.LoaderExceptions
                    .Where(failure => failure is not null)
                    .Select(failure => failure!.Message)
                    .OrderBy(message => message, StringComparer.Ordinal);
                throw new InvalidOperationException(
                    $"Cannot inspect declared test assembly '{identity}': {string.Join("; ", failures)}", error);
            }
            catch (Exception error) when (error is TypeLoadException or FileNotFoundException or FileLoadException
                                         or BadImageFormatException or NotSupportedException or CustomAttributeFormatException)
            {
                throw new InvalidOperationException($"Cannot inspect declared test assembly '{identity}': {error.Message}", error);
            }
        }

        return new Report(identities, candidates
            .OrderBy(candidate => candidate.AssemblyIdentity, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.Type.FullName, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.Reason, StringComparer.Ordinal)
            .ThenBy(candidate => candidate.HasSlowTrait)
            .ToArray());
    }

    private static Candidate? TryGetCandidate(Type type, string assemblyIdentity)
    {
        var isMeasurement = MeasurementSentinels.Contains(type.FullName ?? type.Name);
        var classAttributes = type.CustomAttributes;
        var collection = classAttributes
            .Where(attribute => attribute.AttributeType == typeof(CollectionAttribute) && attribute.ConstructorArguments.Count == 1)
            .Select(attribute => attribute.ConstructorArguments[0].Value as string)
            .FirstOrDefault(name => name is not null);
        var isSlowCollection = collection is not null && SlowCollections.Contains(collection);

        var hasTestMethod = false;
        var heavyFacts = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var method in type.GetMethods())
        {
            foreach (var attribute in GetFactMetadata(method))
            {
                hasTestMethod = true;
                if (HeavyFactAttributeNames.Contains(attribute.AttributeType.Name))
                {
                    heavyFacts.Add(attribute.AttributeType.Name);
                }
            }
        }

        if (!isMeasurement && (!hasTestMethod || (!isSlowCollection && heavyFacts.Count == 0)))
        {
            return null;
        }

        var reasons = new List<string>();
        if (isMeasurement)
        {
            reasons.Add("measurement sentinel");
        }

        if (isSlowCollection && hasTestMethod)
        {
            reasons.Add($"collection {collection}");
        }

        reasons.AddRange(heavyFacts);
        var hasSlowTrait = classAttributes.Any(attribute =>
            attribute.AttributeType == typeof(TraitAttribute)
            && attribute.ConstructorArguments.Count == 2
            && string.Equals(attribute.ConstructorArguments[0].Value as string, TestTraits.CategoryKey, StringComparison.Ordinal)
            && string.Equals(attribute.ConstructorArguments[1].Value as string, TestTraits.Slow, StringComparison.Ordinal));

        return new Candidate(assemblyIdentity, type, string.Join(", ", reasons), hasSlowTrait);
    }

    private static IEnumerable<CustomAttributeData> GetFactMetadata(MethodInfo method)
    {
        var baseDefinition = method.GetBaseDefinition();
        for (MethodInfo? declaration = method; declaration is not null;)
        {
            foreach (var attribute in declaration.CustomAttributes)
            {
                if (typeof(FactAttribute).IsAssignableFrom(attribute.AttributeType))
                {
                    yield return attribute;
                }
            }

            if (declaration.Equals(baseDefinition))
            {
                yield break;
            }

            // Inherited test metadata can live on an intermediate override. Stop at this virtual slot's base.
            const BindingFlags DeclaredInstanceMethods = BindingFlags.DeclaredOnly | BindingFlags.Instance
                                                       | BindingFlags.Public | BindingFlags.NonPublic;
            MethodInfo? previous = null;
            for (var ancestor = declaration.DeclaringType?.BaseType; ancestor is not null; ancestor = ancestor.BaseType)
            {
                previous = ancestor.GetMethods(DeclaredInstanceMethods)
                    .FirstOrDefault(candidate => candidate.IsVirtual && candidate.GetBaseDefinition().Equals(baseDefinition));
                if (previous is not null)
                {
                    break;
                }
            }

            declaration = previous;
        }
    }
}
