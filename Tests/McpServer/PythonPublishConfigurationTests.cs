using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// A release package must hold the Python scripts (data, training, reinforcement learning). A development run cannot show a package without them, because
/// the script locator then finds the source tree, so the include rule of the project and the check of both publish workflows are pinned here.
/// </summary>
public sealed class PythonPublishConfigurationTests
{
    private const string PythonInclude = @"..\StockAnalyzer.Python\**\*";
    private const string StepHeader = "- name: Verify Python sources in publish output";
    private const string NextStepHeader = "\n    - name:";
    private const string PublishCheckHeader = "- name: Verify MCP server in publish output";
    private const string ArchiveCommand = "Compress-Archive";
    private const string ContractFile = "training/contracts/IndicatorType.cs";

    private static readonly Lazy<string> RepoRoot = new(TestRepositoryRoot.Find);

    private static readonly string[] ApplicationProjects = { "StockAnalyzer.Core", "StockAnalyzer.Avalonia", "StockAnalyzer.McpServer" };

    /// <summary>
    /// Script names of the sources that are not files of <c>StockAnalyzer.Python</c>: <c>server.py</c> and <c>smart_screener.py</c> are in
    /// <c>StockAnalyzer.Core/Scripts</c>; <c>get-pip.py</c> is downloaded when the embedded Python is installed.
    /// </summary>
    private static readonly string[] NamesOutsideThePythonFolder = { "server.py", "smart_screener.py", "get-pip.py" };

    private static readonly Regex ScriptLiteral = new(@"""(?<file>(?:[\w\-]+/)*(?:[\w\-]+\.py|requirements\.txt))""");
    private static readonly Regex TrainerEntry = new(@"^\s*""\w+"": \(""(?<module>train_\w+)"",");
    private static readonly Regex SiblingImport = new(@"^(?:import|from) (?<module>\w+)");

    private static readonly string[] ExpectedExcludes =
    {
        @"..\StockAnalyzer.Python\**\__pycache__\**",
        @"..\StockAnalyzer.Python\**\*.pyc",
        @"..\StockAnalyzer.Python\.venv*\**",
        @"..\StockAnalyzer.Python\venv\**",
        @"..\StockAnalyzer.Python\**\.venv*\**",
        @"..\StockAnalyzer.Python\**\venv\**",
        @"..\StockAnalyzer.Python\training\artifacts\**",
        @"..\StockAnalyzer.Python\tests\**",
        @"..\StockAnalyzer.Python\tickers.json",
    };

    [Fact]
    public void TheApplicationProjectExcludesOnlyEnvironmentsCachesArtifactsTestsAndTickersJson()
    {
        XDocument project = XDocument.Load(Path.Combine(RepoRoot.Value, "StockAnalyzer.Avalonia", "StockAnalyzer.Avalonia.csproj"));
        XElement item = Assert.Single(project.Descendants("None"), element => (string?)element.Attribute("Include") == PythonInclude);

        string[] excludes = ((string)item.Attribute("Exclude")!).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(ExpectedExcludes.Order(StringComparer.Ordinal), excludes.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("publish-dev.yml")]
    [InlineData("publish-release.yml")]
    public void ThePublishWorkflowChecksTheRequiredAndTheForbiddenPythonFiles(string workflow)
    {
        string step = VerificationStep(workflow);

        Assert.Contains("shell: pwsh", step, StringComparison.Ordinal);
        Assert.Contains("git ls-files StockAnalyzer.Python", step, StringComparison.Ordinal);
        Assert.Contains("training/contracts/IndicatorType.cs", step, StringComparison.Ordinal);
        Assert.Contains("-Recurse -Force", step, StringComparison.Ordinal);
        Assert.Contains("Missing from ./publish", step, StringComparison.Ordinal);
        Assert.Contains("Forbidden in ./publish", step, StringComparison.Ordinal);
    }

    [Fact]
    public void BothPublishWorkflowsRunTheSameCheck()
        => Assert.Equal(VerificationStep("publish-release.yml"), VerificationStep("publish-dev.yml"));

    [Theory]
    [InlineData("publish-dev.yml")]
    [InlineData("publish-release.yml")]
    public void ThePublishWorkflowFailsOnAMissingNamedFileAndOnAForbiddenFile(string workflow)
    {
        string step = VerificationStep(workflow);

        // A list that is written but not checked, or a finding that does not stop the job, would let an incomplete package through.
        Assert.Contains("$required = @(@($tracked) + @($named) | Sort-Object -Unique)", step, StringComparison.Ordinal);
        Assert.Contains("$missing = @($required | Where-Object { -not (Test-Path", step, StringComparison.Ordinal);
        Assert.Matches(@"if \(\$missing\.Count -gt 0\) \{[^\n]*; exit 1 \}", step);
        Assert.Matches(@"if \(\$forbidden\.Count -gt 0\) \{[^\n]*; exit 1 \}", step);
    }

    [Theory]
    [InlineData("publish-dev.yml")]
    [InlineData("publish-release.yml")]
    public void ThePublishWorkflowRequiresEveryFileTheApplicationNames(string workflow)
    {
        Match list = Regex.Match(VerificationStep(workflow), @"\$named = @\((?<body>[^)]*)\)");
        Assert.True(list.Success, $"{workflow} has no list of named files.");
        string[] required = Regex.Matches(list.Groups["body"].Value, "'(?<file>[^']+)'").Select(match => match.Groups["file"].Value).ToArray();
        string[] named = ScriptNamesInTheApplicationSources();
        Assert.All(NamesOutsideThePythonFolder, name => Assert.Contains(name, named));

        string[] expected = named.Except(NamesOutsideThePythonFolder, StringComparer.Ordinal)
            .Concat(ModulesSupervisedTrainingLoadsFirst())
            .Append(ContractFile)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(expected.Order(StringComparer.Ordinal), required.Order(StringComparer.Ordinal));
        // The contract is linked into the package by the project; every other file must exist in the source tree.
        Assert.All(required.Where(file => file != ContractFile), file => Assert.True(File.Exists(Path.Combine(RepoRoot.Value, "StockAnalyzer.Python", file)), file));
    }

    /// <summary>Every string literal of the application's C# sources that is the name of a Python script or of the requirements file.</summary>
    private static string[] ScriptNamesInTheApplicationSources()
        => ApplicationProjects
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(RepoRoot.Value, project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !Path.GetRelativePath(RepoRoot.Value, path).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .SelectMany(File.ReadLines)
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .SelectMany(line => ScriptLiteral.Matches(line).Select(match => match.Groups["file"].Value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>The trainer of every framework and the sibling modules <c>run_training.py</c> imports right after it adds its own folder to the path.</summary>
    private static IEnumerable<string> ModulesSupervisedTrainingLoadsFirst()
    {
        string[] lines = File.ReadAllLines(Path.Combine(RepoRoot.Value, "StockAnalyzer.Python", "training", "run_training.py"));

        string[] trainers = lines.Select(line => TrainerEntry.Match(line)).Where(match => match.Success).Select(match => match.Groups["module"].Value).ToArray();
        Assert.Equal(Enum.GetValues<TrainingFramework>().Length, trainers.Length);

        int pathInsert = Array.FindIndex(lines, line => line.StartsWith("sys.path.insert(", StringComparison.Ordinal));
        Assert.True(pathInsert >= 0, "run_training.py no longer adds its folder to the path.");
        string[] siblings = lines.Skip(pathInsert + 1)
            .Select(line => SiblingImport.Match(line))
            .TakeWhile(match => match.Success)
            .Select(match => match.Groups["module"].Value)
            .ToArray();
        Assert.NotEmpty(siblings);

        return trainers.Concat(siblings).Select(module => $"training/{module}.py");
    }

    [Theory]
    [InlineData("publish-dev.yml")]
    [InlineData("publish-release.yml")]
    public void ThePublishWorkflowChecksAfterPublishingAndBeforeTheArchive(string workflow)
    {
        string content = ActiveLines(workflow);
        int published = content.IndexOf(PublishCheckHeader, StringComparison.Ordinal);
        int check = content.IndexOf(StepHeader, StringComparison.Ordinal);
        int archive = content.IndexOf(ArchiveCommand, StringComparison.Ordinal);

        Assert.True(published >= 0 && published < check && check < archive, $"{workflow}: publish {published}, check {check}, archive {archive}.");
        Assert.True(content.LastIndexOf("dotnet publish", StringComparison.Ordinal) < check, $"{workflow} publishes after the check.");
    }

    /// <summary>The workflow without its comment lines, so that a step that was commented out does not count.</summary>
    private static string ActiveLines(string workflow)
        => string.Join('\n', File.ReadAllLines(Path.Combine(RepoRoot.Value, ".github", "workflows", workflow))
            .Where(line => !line.TrimStart().StartsWith('#')));

    private static string VerificationStep(string workflow)
    {
        string content = ActiveLines(workflow);
        int start = content.IndexOf(StepHeader, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{workflow} has no step '{StepHeader}'.");
        int end = content.IndexOf(NextStepHeader, start + StepHeader.Length, StringComparison.Ordinal);
        return content[start..(end < 0 ? content.Length : end)].TrimEnd();
    }
}
