#nullable enable
using System;
using Xunit;
using Xunit.Sdk;

namespace StockAnalyzer.TestSupport;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
[XunitTestCaseDiscoverer("StockAnalyzer.TestSupport.PrerequisiteFactDiscoverer", "StockAnalyzer.Core.Tests")]
public sealed class PrerequisiteFactAttribute : FactAttribute
{
}

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
[XunitTestCaseDiscoverer("StockAnalyzer.TestSupport.PrerequisiteTheoryDiscoverer", "StockAnalyzer.Core.Tests")]
public sealed class PrerequisiteTheoryAttribute : TheoryAttribute
{
}
