#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services.ReinforcementLearning;
using Xunit;

namespace StockAnalyzer.Core.Tests.Execution;

/// <summary>
/// Each reinforcement-learning runner checks the trainer script it starts itself (not the other runner's), and a script that is not installed is told apart
/// from an environment that is not set up. A start of either kind is then refused before any job or folder exists.
/// </summary>
public sealed class RlRunnerScriptResolutionTests
{
    private static Func<string, (string Script, string PythonRoot, string Python)> Missing(List<string> asked)
        => relative =>
        {
            asked.Add(relative);
            throw new FileNotFoundException("not installed");
        };

    [Fact]
    public async Task TheSingleSymbolRunnerAsksForItsOwnTrainer()
    {
        var asked = new List<string>();
        var folders = RlLocalSourceFolders.FromSettings(new MarketDataSettings { DailyDataPath = Path.GetTempPath(), MetadataPath = Path.GetTempPath() });
        var runner = new EphemeralRlRunner(folders, resolveInterpreter: Missing(asked));

        RlEnvironmentStatus status = await runner.CheckEnvironmentAsync(CancellationToken.None);

        Assert.True(status.ScriptsMissing);
        Assert.False(status.Available);
        Assert.Equal(new[] { RlFiles.TrainerScript }, asked);
    }

    [Fact]
    public async Task ThePortfolioRunnerAsksForItsOwnTrainer()
    {
        var asked = new List<string>();
        var runner = new EphemeralPortfolioRlRunner(resolveInterpreter: Missing(asked));

        RlEnvironmentStatus status = await runner.CheckEnvironmentAsync(CancellationToken.None);

        Assert.True(status.ScriptsMissing);
        Assert.False(status.Available);
        Assert.Equal(new[] { "training/train_rl_portfolio.py" }, asked);
    }
}
