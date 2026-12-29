using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit.Abstractions;
using StockAnalyzer.McpServer.Tools;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer;
using StockAnalyzer.McpServer.CommandLine;
using StockAnalyzer.McpServer.Execution;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Protocol;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Tests.McpServer;

/// <summary>
/// The portfolio transaction tools of <c>--enable-portfolio-write</c> through the real composition, on a throw-away data tree.
/// </summary>
public sealed class PortfolioWriteToolsTests : IDisposable
{
    private static readonly string[] PortfolioWriteTools =
    {
        "sa_add_portfolio_transaction",
        "sa_delete_portfolio_transaction",
        "sa_get_portfolio_transaction",
        "sa_update_portfolio_transaction",
    };

    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(5, "msft", "7203.T");
    private readonly List<McpServerRuntime> _runtimes = new();
    private int _requestId = 100;
    private readonly ITestOutputHelper _output;

    public PortfolioWriteToolsTests(ITestOutputHelper output) => _output = output;

    private const string LegacyGetDescription =
        "Returns one portfolio transaction by id with the revision required by update and delete, and whether MCP created it. " +
        "Turning on AllowModifyAppTransactions lets the client read the notes, target and stop loss of manually entered rows. " +
        "Rows entered in the application with a calendar date may carry local midnight of that date and then sort before timed rows of the same day. " +
        "Read-only. ";

    private sealed class CountingPortfolioReader(Func<Guid, CancellationToken, Task<PortfolioGetResult>> read) : IPortfolioExternalWriteService
    {
        public int Reads { get; private set; }
        public Task<PortfolioGetResult> GetAsync(Guid id, CancellationToken ct = default)
        {
            Reads++;
            return read(id, ct);
        }
        public Task<PortfolioWriteResult> AddAsync(PortfolioAddRequest request, string? clientName, CancellationToken ct = default)
            => throw new InvalidOperationException("The get tool must not write.");
        public Task<PortfolioWriteResult> UpdateAsync(PortfolioUpdateRequest request, string? clientName, CancellationToken ct = default)
            => throw new InvalidOperationException("The get tool must not write.");
        public Task<PortfolioWriteResult> DeleteAsync(Guid id, string expectedRevision, string? clientName, CancellationToken ct = default)
            => throw new InvalidOperationException("The get tool must not write.");
    }

    private void RecordAnnotationEvidence(string name, string text)
    {
        _output.WriteLine(name + ": " + text);
        string? directory = Environment.GetEnvironmentVariable("SA_IP06_EVIDENCE_DIR");
        if (!string.IsNullOrEmpty(directory))
        {
            string caseDirectory = Path.Combine(directory, Path.GetFileName(_fixture.Root));
            Directory.CreateDirectory(caseDirectory);
            string destination = Path.Combine(caseDirectory, name);
            string staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (var writer = new StreamWriter(stream)) writer.Write(text);
                File.Move(staging, destination, overwrite: false);
            }
            finally
            {
                File.Delete(staging);
            }
        }
    }

    private string PortfoliosDirectory => Path.Combine(_fixture.Root, "Portfolios");
    private string CustomRepoPath => Path.Combine(_fixture.Root, "portfolio.json");
    private string LockPath => Path.Combine(_fixture.Root, PortfolioStorageLimits.LockFileName);
    private string JournalPath => Path.Combine(PortfoliosDirectory, UserPortfolioRepository.ExternalChangesFileName);

    public void Dispose()
    {
        foreach (McpServerRuntime runtime in _runtimes)
        {
            runtime.Dispose();
        }

        _fixture.Dispose();
    }

    private async Task InitializeProtocolAsync()
    {
        using var repo = new UserPortfolioRepository(CustomRepoPath);
        await repo.LoadPortfolioAsync();
    }

    private async Task SaveAppPortfolioAsync(params Transaction[] transactions)
    {
        using var repo = new UserPortfolioRepository(CustomRepoPath);
        Portfolio rebuilt = new PortfolioManager().RebuildPortfolio(0m, transactions, PortfolioAccountingDefaults.CostBasis);
        await repo.SavePortfolioAsync(rebuilt);
    }

    private async Task<McpServerRuntime> StartAsync(
        bool enablePortfolioWrite = true,
        bool enableDiscussion = false,
        bool progressiveDiscovery = false,
        IReadOnlyList<string>? toolsets = null,
        string? portfoliosDirectory = null,
        params (string Key, string Value)[] settings)
    {
        Dictionary<string, string?> values = McpTestSupport.DataTreeConfiguration(_fixture);
        foreach ((string key, string value) in settings)
        {
            values[key] = value;
        }

        McpServerRuntime runtime = McpServerComposition.Create(
            new ConfigurationBuilder().AddInMemoryCollection(values).Build(),
            new LogSink(new StringWriter()),
            enableDiscussion: enableDiscussion,
            toolsets: toolsets,
            progressiveDiscovery: progressiveDiscovery,
            enablePortfolioWrite: enablePortfolioWrite,
            portfoliosDirectory: portfoliosDirectory ?? PortfoliosDirectory);
        _runtimes.Add(runtime);
        await runtime.Dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        return runtime;
    }

    private async Task<JsonDocument> CallAsync(McpServerRuntime runtime, string tool, object arguments)
        => (await McpTestSupport.CallAsync(runtime.Dispatcher, tool, JsonSerializer.Serialize(arguments), Interlocked.Increment(ref _requestId)))!;

    private async Task<JsonElement> SucceedAsync(McpServerRuntime runtime, string tool, object arguments)
    {
        using JsonDocument response = await CallAsync(runtime, tool, arguments);
        Assert.False(McpTestSupport.IsError(response), $"{tool}: {McpTestSupport.Structured(response)}");
        return McpTestSupport.Structured(response).Clone();
    }

    private async Task<JsonElement> FailAsync(McpServerRuntime runtime, string expectedCode, string tool, object arguments)
    {
        using JsonDocument response = await CallAsync(runtime, tool, arguments);
        Assert.True(McpTestSupport.IsError(response), $"{tool} succeeded: {McpTestSupport.Structured(response)}");
        JsonElement error = McpTestSupport.Structured(response);
        Assert.True(error.GetProperty("code").GetString() == expectedCode, $"{tool}: {error}");
        Assert.DoesNotContain(_fixture.Root, error.ToString(), StringComparison.OrdinalIgnoreCase);
        return error.Clone();
    }

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    private static async Task<JsonElement> ListToolsAsync(McpServerRuntime runtime)
    {
        string json = (await runtime.Dispatcher.DispatchAsync("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", CancellationToken.None))!;
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty("result").GetProperty("tools").Clone();
    }

    private static string[] Names(JsonElement tools) => tools.EnumerateArray().Select(tool => Text(tool, "name")).ToArray();

    private IReadOnlyList<string> SnapshotWithoutAllowedPortfolioTargets()
        => _fixture.Snapshot().Where(entry =>
            !entry.Contains("Portfolios", StringComparison.Ordinal)
            && !entry.Contains("portfolio.lock", StringComparison.Ordinal)
            && !entry.Contains("PortfolioBackups", StringComparison.Ordinal)).ToList();

    private Dictionary<string, byte[]> SnapshotPortfolioFiles()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string sub in new[] { PortfoliosDirectory, Path.Combine(_fixture.Root, PortfolioBackupManager.BackupsFolderName) })
        {
            if (Directory.Exists(sub))
            {
                foreach (string path in Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories))
                {
                    files[path] = File.ReadAllBytes(path);
                }
            }
        }

        return files;
    }

    [Fact]
    public async Task WithoutTheFlag_TheToolsDoNotExist_ToolsListIsUnchanged_NothingIsWritten_AndSettingsAreNotRead()
    {
        await InitializeProtocolAsync();
        var before = _fixture.Snapshot();

        McpServerRuntime runtime = await StartAsync(
            enablePortfolioWrite: false,
            settings: (PortfolioWriteSettings.SectionName + ":AllowModifyAppTransactions", "not a boolean"));

        Assert.Empty(Names(await ListToolsAsync(runtime)).Intersect(PortfolioWriteTools));
        foreach (string tool in PortfolioWriteTools)
        {
            using JsonDocument response = await CallAsync(runtime, tool, new { transactionId = Guid.NewGuid() });
            Assert.Equal(-32602, response.RootElement.GetProperty("error").GetProperty("code").GetInt32());
        }

        Assert.Null(runtime.Services.GetService<IPortfolioExternalWriteService>());
        Assert.Equal(before, _fixture.Snapshot());
    }

    [Fact]
    public async Task CreateReadUpdateDelete_Lifecycle_ChangesOnlyAllowedTargets_AndPassesRevisionUnchanged()
    {
        await InitializeProtocolAsync();
        var beforeOutside = SnapshotWithoutAllowedPortfolioTargets();
        McpServerRuntime runtime = await StartAsync();

        Guid depositId = Guid.NewGuid();
        var depositArgs = new
        {
            transactionId = depositId,
            type = "Deposit",
            executedAt = "2026-12-01T09:00:00+09:00",
            currency = "JPY",
            cashAmount = 500000m,
            exchangeRateToUsd = 0.0065m,
            notes = "Initial JPY deposit",
        };
        JsonElement depositCreated = await SucceedAsync(runtime, "sa_add_portfolio_transaction", depositArgs);
        Assert.Equal("added", Text(depositCreated, "status"));
        Assert.Equal(depositId.ToString(), Text(depositCreated, "transactionId"));
        Assert.Equal("alreadyExists", Text(await SucceedAsync(runtime, "sa_add_portfolio_transaction", depositArgs), "status"));
        await FailAsync(runtime, "CONFLICT", "sa_add_portfolio_transaction", new
        {
            transactionId = depositId,
            type = "Deposit",
            executedAt = "2026-12-01T09:00:00+09:00",
            currency = "JPY",
            cashAmount = 600000m,
            exchangeRateToUsd = 0.0065m,
        });

        Guid buyId = Guid.NewGuid();
        JsonElement buyCreated = await SucceedAsync(runtime, "sa_add_portfolio_transaction", new
        {
            transactionId = buyId,
            type = "Long",
            executedAt = "2026-12-01T10:15:30+09:00",
            ticker = "7203.t",
            currency = "JPY",
            quantity = 100m,
            pricePerUnit = 2500m,
            fee = 500m,
            exchangeRateToUsd = 0.0065m,
            notes = "Toyota entry",
            targetPrice = 3000m,
            stopLoss = 2200m,
        });
        Assert.Equal("added", Text(buyCreated, "status"));

        JsonElement read = await SucceedAsync(runtime, "sa_get_portfolio_transaction", new { transactionId = buyId });
        Assert.True(read.GetProperty("createdByMcp").GetBoolean());
        Assert.Equal(Text(buyCreated, "revision"), Text(read, "revision"));
        JsonElement tx = read.GetProperty("transaction");
        Assert.Equal("7203-T", Text(tx, "ticker"));
        Assert.Equal("Long", Text(tx, "type"));
        Assert.Equal("JPY", Text(tx, "priceCurrency"));
        Assert.Equal("JPY", Text(tx, "commissionCurrency"));
        Assert.Equal("Toyota entry", Text(tx, "notes"));
        Assert.Equal(3000m, tx.GetProperty("targetPrice").GetDecimal());
        Assert.Equal(2200m, tx.GetProperty("stopLoss").GetDecimal());
        Assert.Equal("JPY", Text(tx.GetProperty("appliedRate"), "baseCurrency"));
        Assert.Equal("USD", Text(tx.GetProperty("appliedRate"), "quoteCurrency"));

        // Verify journal recorded client identity ("test")
        using (JsonDocument journalDoc = JsonDocument.Parse(File.ReadAllText(JournalPath)))
        {
            Assert.Equal("test", journalDoc.RootElement.GetProperty("entries")[0].GetProperty("clientName").GetString());
        }

        // Update + idempotent unchanged + stale conflict + clearFields
        string rev1 = Text(read, "revision");
        var updateArgs = new
        {
            transactionId = buyId,
            expectedRevision = rev1,
            quantity = 120m,
            notes = "Toyota scaled",
            clearFields = new[] { "targetPrice", "targetPrice" },
        };
        JsonElement updated = await SucceedAsync(runtime, "sa_update_portfolio_transaction", updateArgs);
        Assert.Equal("updated", Text(updated, "status"));
        Assert.Equal("unchanged", Text(await SucceedAsync(runtime, "sa_update_portfolio_transaction", updateArgs), "status"));
        await FailAsync(runtime, "CONFLICT", "sa_update_portfolio_transaction", new
        {
            transactionId = buyId,
            expectedRevision = rev1,
            notes = "stale",
        });

        JsonElement afterUpdate = await SucceedAsync(runtime, "sa_get_portfolio_transaction", new { transactionId = buyId });
        JsonElement updatedTx = afterUpdate.GetProperty("transaction");
        Assert.Equal(120m, updatedTx.GetProperty("quantity").GetDecimal());
        Assert.Equal("Toyota scaled", Text(updatedTx, "notes"));
        Assert.False(updatedTx.TryGetProperty("targetPrice", out _));
        Assert.Equal(2200m, updatedTx.GetProperty("stopLoss").GetDecimal());

        // Delete + alreadyDeleted + TRANSACTION_NOT_FOUND + retired id conflict
        var deleteArgs = new { transactionId = buyId, expectedRevision = Text(updated, "revision") };
        JsonElement deleted = await SucceedAsync(runtime, "sa_delete_portfolio_transaction", deleteArgs);
        Assert.Equal("deleted", Text(deleted, "status"));
        Assert.Equal(JsonValueKind.Null, deleted.GetProperty("revision").ValueKind);

        JsonElement alreadyDeleted = await SucceedAsync(runtime, "sa_delete_portfolio_transaction", deleteArgs);
        Assert.Equal("alreadyDeleted", Text(alreadyDeleted, "status"));
        Assert.Equal(JsonValueKind.Null, alreadyDeleted.GetProperty("revision").ValueKind);

        await FailAsync(runtime, "TRANSACTION_NOT_FOUND", "sa_get_portfolio_transaction", new { transactionId = buyId });
        await FailAsync(runtime, "CONFLICT", "sa_add_portfolio_transaction", new
        {
            transactionId = buyId,
            type = "Long",
            executedAt = "2026-12-01T10:15:30+09:00",
            ticker = "7203-T",
            currency = "JPY",
            quantity = 100m,
            pricePerUnit = 2500m,
            exchangeRateToUsd = 0.0065m,
        });

        // Summary remains unaffected in shape and omits notes/targetPrice/stopLoss
        JsonElement summary = await SucceedAsync(runtime, "sa_get_portfolio_summary", new { includeTransactions = true });
        JsonElement summaryItems = summary.GetProperty("transactions").GetProperty("items");
        Assert.Equal(1, summaryItems.GetArrayLength());
        Assert.False(summaryItems[0].TryGetProperty("notes", out _));
        Assert.False(summaryItems[0].TryGetProperty("targetPrice", out _));
        Assert.False(summaryItems[0].TryGetProperty("stopLoss", out _));

        Assert.Equal(beforeOutside, SnapshotWithoutAllowedPortfolioTargets());
    }

    [Fact]
    public async Task CurrencySwitchOnUpdate_DropsAppliedRateWhenUsd_AndRequiresItWhenNonUsd()
    {
        await InitializeProtocolAsync();
        McpServerRuntime runtime = await StartAsync();

        Guid id = Guid.NewGuid();
        JsonElement created = await SucceedAsync(runtime, "sa_add_portfolio_transaction", new
        {
            transactionId = id,
            type = "Deposit",
            executedAt = "2026-12-01T09:00:00Z",
            currency = "JPY",
            cashAmount = 100000m,
            exchangeRateToUsd = 0.0065m,
        });
        string rev1 = Text(created, "revision");

        JsonElement toUsd = await SucceedAsync(runtime, "sa_update_portfolio_transaction", new
        {
            transactionId = id,
            expectedRevision = rev1,
            currency = "USD",
            cashAmount = 650m,
        });
        JsonElement usdRead = await SucceedAsync(runtime, "sa_get_portfolio_transaction", new { transactionId = id });
        Assert.False(usdRead.GetProperty("transaction").TryGetProperty("appliedRate", out _));
        Assert.Equal("USD", Text(usdRead.GetProperty("transaction"), "priceCurrency"));

        string rev2 = Text(toUsd, "revision");
        // Supplying exchangeRateToUsd while staying USD (currency omitted) must be rejected as INVALID_ARGUMENT
        JsonElement rateOnUsd = await FailAsync(runtime, "INVALID_ARGUMENT", "sa_update_portfolio_transaction", new
        {
            transactionId = id,
            expectedRevision = rev2,
            exchangeRateToUsd = 1.05m,
        });
        Assert.Equal("exchangeRateToUsd", Text(rateOnUsd, "param"));

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_update_portfolio_transaction", new
        {
            transactionId = id,
            expectedRevision = rev2,
            currency = "EUR",
        });

        await SucceedAsync(runtime, "sa_update_portfolio_transaction", new
        {
            transactionId = id,
            expectedRevision = rev2,
            currency = "EUR",
            exchangeRateToUsd = 1.08m,
        });
        JsonElement eurRead = await SucceedAsync(runtime, "sa_get_portfolio_transaction", new { transactionId = id });
        Assert.Equal("EUR", Text(eurRead.GetProperty("transaction"), "priceCurrency"));
        Assert.Equal(1.08m, eurRead.GetProperty("transaction").GetProperty("appliedRate").GetProperty("rate").GetDecimal());
    }

    [Fact]
    public async Task D9_AppRowAnnotationFieldsAreHiddenWhenSettingFalse_AndReturnedAndModifiableWhenTrue()
    {
        var appRow = new Transaction(
            executedAt: new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
            type: TransactionType.Deposit,
            ticker: null,
            quantity: 0m,
            pricePerUnit: 0m,
            cashAmount: 100000m,
            fee: 0m,
            notes: "App private memo",
            targetPrice: 500m,
            stopLoss: 200m,
            price: new Money(100000m, CurrencyCode.USD),
            commission: new Money(0m, CurrencyCode.USD));
        await SaveAppPortfolioAsync(appRow);

        McpServerRuntime restricted = await StartAsync(enablePortfolioWrite: true);
        JsonElement hidden = await SucceedAsync(restricted, "sa_get_portfolio_transaction", new { transactionId = appRow.Id });
        Assert.False(hidden.GetProperty("createdByMcp").GetBoolean());
        JsonElement hiddenTx = hidden.GetProperty("transaction");
        Assert.False(hiddenTx.TryGetProperty("notes", out _));
        Assert.False(hiddenTx.TryGetProperty("targetPrice", out _));
        Assert.False(hiddenTx.TryGetProperty("stopLoss", out _));
        await FailAsync(restricted, "FORBIDDEN_OPERATION", "sa_update_portfolio_transaction", new
        {
            transactionId = appRow.Id,
            expectedRevision = Text(hidden, "revision"),
            notes = "hijack",
        });
        await FailAsync(restricted, "FORBIDDEN_OPERATION", "sa_delete_portfolio_transaction", new
        {
            transactionId = appRow.Id,
            expectedRevision = Text(hidden, "revision"),
        });

        McpServerRuntime allowed = await StartAsync(
            enablePortfolioWrite: true,
            settings: (PortfolioWriteSettings.SectionName + ":AllowModifyAppTransactions", "true"));
        JsonElement visible = await SucceedAsync(allowed, "sa_get_portfolio_transaction", new { transactionId = appRow.Id });
        Assert.False(visible.GetProperty("createdByMcp").GetBoolean());
        JsonElement visibleTx = visible.GetProperty("transaction");
        Assert.Equal("App private memo", Text(visibleTx, "notes"));
        Assert.Equal(500m, visibleTx.GetProperty("targetPrice").GetDecimal());
        Assert.Equal(200m, visibleTx.GetProperty("stopLoss").GetDecimal());

        JsonElement updated = await SucceedAsync(allowed, "sa_update_portfolio_transaction", new
        {
            transactionId = appRow.Id,
            expectedRevision = Text(visible, "revision"),
            notes = "Updated with permission",
        });
        Assert.Equal("updated", Text(updated, "status"));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task AnnotationStatus_RealStoreAndStdio_PreserveLegacyBytesAndPrivateValues(
        bool createdByMcp, bool allowApp, bool populated)
    {
        const decimal price = 123.456789m, target = 500.123456789m, stop = 100.987654321m;
        Guid id = Guid.NewGuid();
        if (!createdByMcp)
        {
            await SaveAppPortfolioAsync(
                new Transaction(new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero), TransactionType.Deposit,
                    null, 0m, 0m, 1000m, price: new Money(1000m, CurrencyCode.USD), commission: new Money(0m, CurrencyCode.USD)),
                new Transaction(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), TransactionType.Long,
                    "MSFT", 1m, price, 0m, notes: populated ? "Synthetic private memo" : null,
                    targetPrice: populated ? target : null, stopLoss: populated ? stop : null, id: id,
                    price: new Money(price, CurrencyCode.USD), commission: new Money(0m, CurrencyCode.USD)));
        }
        else
        {
            await InitializeProtocolAsync();
        }

        McpServerRuntime runtime = await StartAsync(settings:
            (PortfolioWriteSettings.SectionName + ":AllowModifyAppTransactions", allowApp ? "true" : "false"));
        if (createdByMcp)
        {
            await SucceedAsync(runtime, "sa_add_portfolio_transaction", new
            {
                type = "Deposit", executedAt = "2026-12-01T08:00:00Z", currency = "USD", cashAmount = 1000m,
            });
            await SucceedAsync(runtime, "sa_add_portfolio_transaction", new
            {
                transactionId = id, type = "Long", executedAt = "2026-12-01T09:00:00Z", currency = "USD",
                ticker = "MSFT", quantity = 1m, pricePerUnit = price, notes = populated ? "Synthetic private memo" : null,
                targetPrice = populated ? (decimal?)target : null, stopLoss = populated ? (decimal?)stop : null,
            });
        }

        var reader = new CountingPortfolioReader(runtime.Services.GetRequiredService<IPortfolioExternalWriteService>().GetAsync);
        var tool = new GetPortfolioTransactionTool(reader, new PortfolioWriteSettings(allowApp));
        string[] arguments =
        {
            JsonSerializer.Serialize(new { transactionId = id }),
            JsonSerializer.Serialize(new { transactionId = id, includeAnnotationStatus = false }),
            JsonSerializer.Serialize(new { transactionId = id, includeAnnotationStatus = true }),
            JsonSerializer.Serialize(new { transactionId = id, includeAnnotationStatus = (bool?)null }),
        };
        var direct = new List<string>();
        var before = SnapshotPortfolioFiles();
        foreach (string argument in arguments)
        {
            using JsonDocument args = JsonDocument.Parse(argument);
            int previousReads = reader.Reads;
            direct.Add(await tool.InvokeAsync(args.RootElement, CancellationToken.None));
            Assert.Equal(previousReads + 1, reader.Reads);
        }
        Assert.Equal(direct[0], direct[1]);
        Assert.Equal(direct[0], direct[3]);
        using JsonDocument legacy = JsonDocument.Parse(direct[0]);
        using JsonDocument optIn = JsonDocument.Parse(direct[2]);
        Assert.Equal(new[] { "revision", "createdByMcp", "transaction" }, legacy.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal(new[] { "revision", "createdByMcp", "transaction", "annotationStatus" }, optIn.RootElement.EnumerateObject().Select(p => p.Name));
        JsonObject projected = JsonNode.Parse(direct[2])!.AsObject();
        Assert.True(projected.Remove("annotationStatus"));
        Assert.Equal(direct[0], projected.ToJsonString());
        JsonElement status = optIn.RootElement.GetProperty("annotationStatus");
        Assert.Equal(new[] { "included", "reason" }, status.EnumerateObject().Select(p => p.Name));
        Assert.Equal(createdByMcp || allowApp, status.GetProperty("included").GetBoolean());
        Assert.Equal(createdByMcp ? "mcpOwned" : allowApp ? "appPermission" : "withheldByPolicy", Text(status, "reason"));
        Assert.Equal(createdByMcp, legacy.RootElement.GetProperty("createdByMcp").GetBoolean());
        JsonElement transaction = optIn.RootElement.GetProperty("transaction");
        Assert.Equal(price, transaction.GetProperty("pricePerUnit").GetDecimal());
        Assert.Equal(1m, transaction.GetProperty("quantity").GetDecimal());
        foreach (string name in new[] { "notes", "targetPrice", "stopLoss" })
            Assert.Equal(populated && (createdByMcp || allowApp), transaction.TryGetProperty(name, out _));
        if (populated && (createdByMcp || allowApp))
        {
            Assert.Equal("Synthetic private memo", Text(transaction, "notes"));
            Assert.Equal(target, transaction.GetProperty("targetPrice").GetDecimal());
            Assert.Equal(stop, transaction.GetProperty("stopLoss").GetDecimal());
        }
        else
        {
            Assert.DoesNotContain("Synthetic private memo", direct[2], StringComparison.Ordinal);
        }

        string configDirectory = Path.Combine(_fixture.Root, PathDiscovery.ConfigFolderName);
        Directory.CreateDirectory(configDirectory);
        await File.WriteAllTextAsync(Path.Combine(configDirectory, StockAnalyzer.Core.Models.Settings.McpServerSettings.UserConfigFileName),
            JsonSerializer.Serialize(new { AiIntegration = new { PortfolioWrite = new { AllowModifyAppTransactions = allowApp } } }));
        var requests = new List<string> { McpTestSupport.InitializeMessage };
        requests.AddRange(arguments.Select((argument, index) => McpTestSupport.CallMessage(index + 1, tool.Name, argument)));
        requests.Add(McpTestSupport.CallMessage(5, tool.Name, JsonSerializer.Serialize(new { transactionId = Guid.NewGuid(), includeAnnotationStatus = true })));
        var responses = new List<string>();
        using Process process = McpServerHostTests.StartIsolatedServer(_fixture.Root, McpCommandLine.EnablePortfolioWriteToken);
        string stderr;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            foreach (string request in requests)
            {
                await process.StandardInput.WriteLineAsync(request);
                responses.Add((await process.StandardOutput.ReadLineAsync(timeout.Token))!);
                using JsonDocument sent = JsonDocument.Parse(request);
                using JsonDocument received = JsonDocument.Parse(responses[^1]);
                Assert.Equal(sent.RootElement.GetProperty("id").GetInt32(), received.RootElement.GetProperty("id").GetInt32());
            }
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            Assert.Equal(0, process.ExitCode);
            stderr = await McpServerHostTests.ErrorOutputAsync(process);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        string namePrefix = $"annotations-{createdByMcp}-{allowApp}-{populated}";
        RecordAnnotationEvidence(namePrefix + "-requests.jsonl", string.Join('\n', requests));
        RecordAnnotationEvidence(namePrefix + "-responses.jsonl", string.Join('\n', responses));
        RecordAnnotationEvidence(namePrefix + "-stderr.txt", stderr);
        string assembly = McpServerHostTests.LocateServerAssembly();
        RecordAnnotationEvidence(namePrefix + "-runtime.json", JsonSerializer.Serialize(new
        {
            runtime = Environment.Version.ToString(), assembly,
            sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(assembly))), exitCode = process.ExitCode,
        }));
        Assert.Equal(8, Environment.Version.Major);
        for (int index = 0; index < direct.Count; index++)
        {
            using JsonDocument response = JsonDocument.Parse(responses[index + 1]);
            Assert.False(McpTestSupport.IsError(response), responses[index + 1]);
            Assert.Equal(direct[index], McpTestSupport.Structured(response).GetRawText());
            Assert.Equal(direct[index], McpTestSupport.Result(response).GetProperty("content")[0].GetProperty("text").GetString());
        }
        using JsonDocument notFound = JsonDocument.Parse(responses[^1]);
        Assert.True(McpTestSupport.IsError(notFound));
        Assert.Equal("TRANSACTION_NOT_FOUND", McpTestSupport.ErrorCodeOf(notFound));
        Assert.False(McpTestSupport.Structured(notFound).TryGetProperty("annotationStatus", out _));
        Dictionary<string, byte[]> after = SnapshotPortfolioFiles();
        Assert.Equal(before.Keys.OrderBy(p => p), after.Keys.OrderBy(p => p));
        foreach (string path in before.Keys) Assert.Equal(before[path], after[path]);
    }

    [Theory]
    [InlineData(PortfolioWriteStatus.NotFound, "TRANSACTION_NOT_FOUND")]
    [InlineData(PortfolioWriteStatus.Busy, "SERVER_BUSY")]
    [InlineData(PortfolioWriteStatus.Unavailable, "DATA_UNAVAILABLE")]
    [InlineData(PortfolioWriteStatus.NotReady, "DATA_UNAVAILABLE")]
    [InlineData(PortfolioWriteStatus.InvalidArgument, "INVALID_ARGUMENT")]
    [InlineData(PortfolioWriteStatus.Found, "INTERNAL_ERROR")]
    public async Task AnnotationStatus_FailureResultsAreUnchangedAndContainNoMetadata(PortfolioWriteStatus status, string code)
    {
        var reader = new CountingPortfolioReader((_, _) => Task.FromResult(new PortfolioGetResult(status, null)));
        var tool = new GetPortfolioTransactionTool(reader, new PortfolioWriteSettings(true));
        var dispatcher = McpTestSupport.CreateDispatcher(new[] { tool });
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        string? first = null;
        foreach (bool? option in new bool?[] { null, false, true })
        {
            var args = new Dictionary<string, object?> { ["transactionId"] = "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b" };
            if (option.HasValue) args["includeAnnotationStatus"] = option.Value;
            int previousReads = reader.Reads;
            using JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, tool.Name, JsonSerializer.Serialize(args)))!;
            Assert.Equal(previousReads + 1, reader.Reads);
            Assert.True(McpTestSupport.IsError(response));
            Assert.Equal(code, McpTestSupport.ErrorCodeOf(response));
            string result = McpTestSupport.Result(response).GetRawText();
            Assert.DoesNotContain("annotationStatus", result, StringComparison.Ordinal);
            first ??= result;
            Assert.Equal(first, result);
        }
        RecordAnnotationEvidence("failure-" + status + ".json", first!);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"transactionId\":\"\",\"includeAnnotationStatus\":true}")]
    [InlineData("{\"transactionId\":\"00000000-0000-0000-0000-000000000000\",\"includeAnnotationStatus\":true}")]
    [InlineData("{\"transactionId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"includeAnnotationStatus\":\"true\"}")]
    [InlineData("{\"transactionId\":\"3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b\",\"includeAnnotationStatus\":1}")]
    public async Task AnnotationStatus_InvalidArgumentsFailBeforeRead(string arguments)
    {
        var reader = new CountingPortfolioReader((_, _) => throw new InvalidOperationException("Must not read."));
        var tool = new GetPortfolioTransactionTool(reader, new PortfolioWriteSettings());
        var dispatcher = McpTestSupport.CreateDispatcher(new[] { tool });
        await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
        using JsonDocument response = (await McpTestSupport.CallAsync(dispatcher, tool.Name, arguments))!;
        Assert.True(McpTestSupport.IsError(response));
        Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(response));
        Assert.False(McpTestSupport.Structured(response).TryGetProperty("annotationStatus", out _));
        Assert.Equal(0, reader.Reads);
    }

    [Fact]
    public async Task AnnotationStatus_SchemaIsOptionalAndLegacyDiscoveryDescriptionRemainsIntact()
    {
        McpServerRuntime runtime = await StartAsync(progressiveDiscovery: true);
        IMcpTool tool = Assert.Single(runtime.Tools.CallableTools.Where(entry => entry.Tool.Name == "sa_get_portfolio_transaction")).Tool;
        Assert.Equal(LegacyGetDescription + ToolJson.DocLink(tool.Name), tool.Description);
        Assert.Null(tool.OutputSchemaJson);
        string oldSchema = ToolSchema.Object().String(PortfolioWriteToolSupport.TransactionIdArgument,
            "Id of the transaction (UUID), for example from sa_get_portfolio_summary.", required: true).Build();
        JsonObject projected = JsonNode.Parse(tool.InputSchemaJson)!.AsObject();
        JsonObject properties = projected["properties"]!.AsObject();
        Assert.Equal("boolean", properties["includeAnnotationStatus"]!["type"]!.GetValue<string>());
        Assert.Equal("boolean", properties["includeFailureDetails"]!["type"]!.GetValue<string>());
        Assert.True(properties.Remove("includeAnnotationStatus"));
        Assert.True(properties.Remove("includeFailureDetails"));
        Assert.Equal(oldSchema, projected.ToJsonString());
        Assert.Equal(114 + 97, Encoding.UTF8.GetByteCount(tool.InputSchemaJson) - Encoding.UTF8.GetByteCount(oldSchema));
        foreach (string word in new[] { "manually", "notes", "midnight", "local", "revision", "calendar", "stop" })
        {
            JsonElement result = await SucceedAsync(runtime, "sa_search_tools", new
            {
                query = word, toolNames = new[] { tool.Name }, includeSchema = false,
            });
            Assert.Equal(tool.Name, Text(Assert.Single(result.GetProperty("tools").EnumerateArray()), "name"));
        }
    }

    [Theory]
    [InlineData(McpResponseFormat.Dual)]
    [InlineData(McpResponseFormat.TextOnly)]
    public async Task FailureDetailsAreAtomicAtTheExactEnvelopeBound(McpResponseFormat format)
    {
        var reader = new CountingPortfolioReader((_, _) => Task.FromResult(new PortfolioGetResult(PortfolioWriteStatus.NotReady, null)));
        var tool = new GetPortfolioTransactionTool(reader, new PortfolioWriteSettings(true));
        async Task<JsonElement> Call(bool? details, int budget)
        {
            var sink = new LogSink(TextWriter.Null);
            var limits = new McpLimits { MaxResponseBytes = budget };
            var executor = new ToolExecutor(limits, new ErrorMessageSanitizer(Array.Empty<string?>()), sink, responseFormat: format);
            var dispatcher = new McpMessageDispatcher(sink, new McpToolRegistry(new IMcpTool[] { tool }), executor);
            await dispatcher.DispatchAsync(McpTestSupport.InitializeMessage, CancellationToken.None);
            var args = new Dictionary<string, object?> { ["transactionId"] = "3f2b8c1e-5d4a-4e7f-9b6c-1a2d3e4f5a6b" };
            if (details is bool d) args["includeFailureDetails"] = d;
            using var doc = (await McpTestSupport.CallAsync(dispatcher, tool.Name, JsonSerializer.Serialize(args)))!;
            return doc.RootElement.GetProperty("result").Clone();
        }
        static JsonElement Error(JsonElement env) => JsonDocument.Parse(env.GetProperty("content")[0].GetProperty("text").GetString()!).RootElement.Clone();
        var full = await Call(true, 65536);
        int bytes = Encoding.UTF8.GetByteCount(full.GetRawText());
        var exact = await Call(true, bytes);
        Assert.Equal(full.GetRawText(), exact.GetRawText());
        var payload = Error(exact);
        Assert.Equal("notReady", payload.GetProperty("reason").GetString());
        Assert.Equal("initializeOrRepair", payload.GetProperty("retryPolicy").GetString());
        if (format == McpResponseFormat.Dual) Assert.Equal(payload.GetRawText(), exact.GetProperty("structuredContent").GetRawText());
        else Assert.False(exact.TryGetProperty("structuredContent", out _));
        var shortResult = await Call(true, bytes - 1);
        Assert.True(Encoding.UTF8.GetByteCount(shortResult.GetRawText()) <= bytes - 1);
        var shortError = Error(shortResult);
        Assert.Equal("LIMIT_EXCEEDED", shortError.GetProperty("code").GetString());
        Assert.False(shortError.TryGetProperty("retryPolicy", out _));
        Assert.False(shortError.TryGetProperty("reason", out _));
        var legacy = await Call(null, bytes - 1);
        Assert.Equal(legacy.GetRawText(), (await Call(false, bytes - 1)).GetRawText());
        Assert.Equal("DATA_UNAVAILABLE", Error(legacy).GetProperty("code").GetString());
        Assert.Equal(5, reader.Reads);
        _output.WriteLine($"{format}: exact={bytes} OK; one-byte-short={bytes-1} returns LIMIT_EXCEEDED. " + shortResult.GetRawText());
    }

    [Fact]
    public async Task LedgerInvalid_ReturnsFixedMessage()
    {
        await InitializeProtocolAsync();
        McpServerRuntime runtime = await StartAsync();

        // Buying in JPY without a JPY Deposit leaves negative JPY cash balance -> LedgerInvalid
        JsonElement error = await FailAsync(runtime, "INVALID_ARGUMENT", "sa_add_portfolio_transaction", new
        {
            type = "Long",
            executedAt = "2026-12-01T10:00:00+09:00",
            ticker = "7203-T",
            currency = "JPY",
            quantity = 100m,
            pricePerUnit = 2500m,
            exchangeRateToUsd = 0.0065m,
        });

        Assert.Equal(
            "The resulting ledger is not valid (not enough shares or cash, or a missing exchange rate).",
            Text(error, "message"));
    }

    [Fact]
    public async Task SymbolResolution_RejectsUnregisteredAndSynthetic_AndAllowsExitOfHeldUnregistered()
    {
        var unregisteredBuy = new Transaction(
            executedAt: new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero),
            type: TransactionType.Long,
            ticker: "NVDA",
            quantity: 10m,
            pricePerUnit: 100m,
            cashAmount: 0m,
            price: new Money(100m, CurrencyCode.USD),
            commission: new Money(0m, CurrencyCode.USD));
        await SaveAppPortfolioAsync(unregisteredBuy);

        McpServerRuntime runtime = await StartAsync();
        await FailAsync(runtime, "SYMBOL_NOT_FOUND", "sa_add_portfolio_transaction", new
        {
            type = "Long",
            executedAt = "2026-12-02T09:00:00Z",
            ticker = "UNKNOWN",
            currency = "USD",
            quantity = 1m,
            pricePerUnit = 10m,
        });

        await FailAsync(runtime, "INVALID_ARGUMENT", "sa_add_portfolio_transaction", new
        {
            type = "Long",
            executedAt = "2026-12-02T09:00:00Z",
            ticker = "AAPL + MSFT",
            currency = "USD",
            quantity = 1m,
            pricePerUnit = 10m,
        });

        JsonElement exit = await SucceedAsync(runtime, "sa_add_portfolio_transaction", new
        {
            type = "ExitLong",
            executedAt = "2026-12-02T09:00:00Z",
            ticker = "nvda",
            currency = "USD",
            quantity = 5m,
            pricePerUnit = 120m,
        });
        Assert.Equal("added", Text(exit, "status"));
    }

    [Fact]
    public async Task BadAndHostileArguments_AreRefused_AndWriteNothing()
    {
        await InitializeProtocolAsync();
        McpServerRuntime runtime = await StartAsync();
        var validId = Guid.NewGuid();
        var deposit = new
        {
            transactionId = validId,
            type = "Deposit",
            executedAt = "2026-12-01T09:00:00Z",
            currency = "USD",
            cashAmount = 1000m,
        };
        string revision = Text(await SucceedAsync(runtime, "sa_add_portfolio_transaction", deposit), "revision");

        Dictionary<string, byte[]> before = SnapshotPortfolioFiles();

        string[] rawBadCalls =
        {
            """{"name":"sa_get_portfolio_transaction","arguments":{"transactionId":""}}""",
            """{"name":"sa_get_portfolio_transaction","arguments":{"transactionId":"00000000-0000-0000-0000-000000000000"}}""",
            """{"name":"sa_get_portfolio_transaction","arguments":{"transactionId":"../x"}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Long","executedAt":"2026-12-01T09:00:00","currency":"USD","ticker":"MSFT","quantity":1,"pricePerUnit":10}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Long","executedAt":"","currency":"USD","ticker":"MSFT","quantity":1,"pricePerUnit":10}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Long","executedAt":"2099-01-01T00:00:00Z","currency":"USD","ticker":"MSFT","quantity":1,"pricePerUnit":10}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Long","executedAt":"2026-12-01T09:00:00Z","currency":"USD","ticker":"","quantity":1,"pricePerUnit":10}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Long","executedAt":"2026-12-01T09:00:00Z","currency":"USD","ticker":"MSFT","quantity":"10","pricePerUnit":10}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Long","executedAt":"2026-12-01T09:00:00Z","currency":"USD","ticker":"MSFT","quantity":1e50,"pricePerUnit":10}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Long","executedAt":"2026-12-01T09:00:00Z","currency":"USD","ticker":"MSFT","quantity":0,"pricePerUnit":10}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Long","executedAt":"2026-12-01T09:00:00Z","currency":"USD","ticker":"MSFT","quantity":1,"pricePerUnit":10,"cashAmount":100}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Long","executedAt":"2026-12-01T09:00:00Z","currency":"USD","ticker":"MSFT","quantity":1,"pricePerUnit":10,"exchangeRateToUsd":1.0}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Long","executedAt":"2026-12-01T09:00:00Z","currency":"JPY","ticker":"7203-T","quantity":1,"pricePerUnit":10}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Deposit","executedAt":"2026-12-01T09:00:00Z","currency":"USD","cashAmount":100,"ticker":"MSFT"}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Deposit","executedAt":"2026-12-01T09:00:00Z","currency":"USD","cashAmount":100,"notes":""}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Deposit","executedAt":"2026-12-01T09:00:00Z","currency":"USD","cashAmount":100,"notes":"   "}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Deposit","executedAt":"2026-12-01T09:00:00Z","currency":"USD","cashAmount":100,"notes":"bad\u0000text"}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Deposit","executedAt":"2026-12-01T09:00:00Z","currency":"USD","cashAmount":100,"notes":"bad\ud800text"}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Dividend","executedAt":"2026-12-01T09:00:00Z","currency":"USD","cashAmount":100}}""",
            """{"name":"sa_add_portfolio_transaction","arguments":{"type":"Deposit","executedAt":"2026-12-01T09:00:00Z","currency":"GBP","cashAmount":100}}""",
            $$$"""{"name":"sa_update_portfolio_transaction","arguments":{"transactionId":"{{{validId}}}","expectedRevision":""}}""",
            $$$"""{"name":"sa_update_portfolio_transaction","arguments":{"transactionId":"{{{validId}}}","expectedRevision":"{{{revision}}}"}}""",
            $$$"""{"name":"sa_update_portfolio_transaction","arguments":{"transactionId":"{{{validId}}}","expectedRevision":"{{{revision}}}","notes":"a","clearFields":["notes"]}}""",
            $$$"""{"name":"sa_update_portfolio_transaction","arguments":{"transactionId":"{{{validId}}}","expectedRevision":"{{{revision}}}","clearFields":["quantity"]}}""",
            $$$"""{"name":"sa_update_portfolio_transaction","arguments":{"transactionId":"{{{validId}}}","expectedRevision":"{{{revision}}}","clearFields":null}}""",
            $$$"""{"name":"sa_delete_portfolio_transaction","arguments":{"transactionId":"{{{validId}}}","expectedRevision":""}}""",
        };

        foreach (string rawParams in rawBadCalls)
        {
            string message = $$"""{"jsonrpc":"2.0","id":{{Interlocked.Increment(ref _requestId)}},"method":"tools/call","params":{{rawParams}}}""";
            using JsonDocument response = JsonDocument.Parse((await runtime.Dispatcher.DispatchAsync(message, CancellationToken.None))!);
            Assert.True(McpTestSupport.IsError(response), $"Expected error for {rawParams}");
            Assert.Equal("INVALID_ARGUMENT", McpTestSupport.ErrorCodeOf(response));
        }

        Dictionary<string, byte[]> after = SnapshotPortfolioFiles();
        Assert.Equal(before.Keys.OrderBy(k => k), after.Keys.OrderBy(k => k));
        foreach (string key in before.Keys)
        {
            Assert.Equal(before[key], after[key]);
        }
    }

    [Fact]
    public async Task NotReadyWithoutProtocolMarker_IsDataUnavailable_AndCreatesNothing()
    {
        McpServerRuntime runtime = await StartAsync();
        var before = SnapshotWithoutAllowedPortfolioTargets();

        JsonElement addNotReady = await FailAsync(runtime, "DATA_UNAVAILABLE", "sa_add_portfolio_transaction", new
        {
            type = "Deposit",
            executedAt = "2026-12-01T09:00:00Z",
            currency = "USD",
            cashAmount = 100m,
        });
        // Owner decision D-8: the hint an AI client reads must not point it at a command to run (--init-portfolio is for a person).
        string notReadyHint = addNotReady.GetProperty("hint").GetString()!;
        Assert.Contains("Start the current StockAnalyzer application once", notReadyHint, StringComparison.Ordinal);
        Assert.Contains("--init-portfolio", notReadyHint, StringComparison.Ordinal);
        Assert.DoesNotContain("<path>", notReadyHint, StringComparison.Ordinal);
        Assert.DoesNotContain("Data/", notReadyHint, StringComparison.Ordinal);
        JsonElement getNotReadyError = await FailAsync(runtime, "DATA_UNAVAILABLE", "sa_get_portfolio_transaction", new { transactionId = Guid.NewGuid() });
        string getNotReadyHint = getNotReadyError.GetProperty("hint").GetString()!;
        Assert.Contains("--init-portfolio", getNotReadyHint, StringComparison.Ordinal);
        Assert.DoesNotContain("<path>", getNotReadyHint, StringComparison.Ordinal);
        Assert.DoesNotContain("Data/", getNotReadyHint, StringComparison.Ordinal);

        Assert.Equal(before, SnapshotWithoutAllowedPortfolioTargets());
        Assert.False(Directory.Exists(PortfoliosDirectory));
    }

    [Fact]
    public async Task ALockedStore_ReturnsServerBusy()
    {
        await InitializeProtocolAsync();
        McpServerRuntime runtime = await StartAsync();

        await using var lockHolder = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        await FailAsync(runtime, "SERVER_BUSY", "sa_add_portfolio_transaction", new
        {
            type = "Deposit",
            executedAt = "2026-12-01T09:00:00Z",
            currency = "USD",
            cashAmount = 100m,
        });
        await FailAsync(runtime, "SERVER_BUSY", "sa_get_portfolio_transaction", new { transactionId = Guid.NewGuid() });
    }

    [Fact]
    public async Task ASettingThatIsNotABoolean_IsReportedAsPortfolioWriteSettingsException()
    {
        await InitializeProtocolAsync();

        Exception error = await Assert.ThrowsAnyAsync<Exception>(
            () => StartAsync(settings: (PortfolioWriteSettings.SectionName + ":AllowModifyAppTransactions", "not a boolean")));

        Assert.Equal("PortfolioWriteSettingsException", error.GetType().Name);
        Assert.Equal($"{PortfolioWriteSettings.SectionName}:AllowModifyAppTransactions must be true or false.", error.Message);
    }

    [Theory]
    [InlineData("MaxJournalEntries", "0")]
    [InlineData("MaxJournalEntries", "not-an-int")]
    [InlineData("MaxJournalBytes", "4095")]
    [InlineData("MaxJournalBytes", "not-a-long")]
    [InlineData("JournalOverflowAction", "99")]
    [InlineData("JournalOverflowAction", "Drop")]
    public async Task InvalidRetentionSettings_AreReportedAsPortfolioWriteSettingsException(string key, string rawValue)
    {
        await InitializeProtocolAsync();

        Exception error = await Assert.ThrowsAnyAsync<Exception>(
            () => StartAsync(settings: ($"{PortfolioWriteSettings.SectionName}:{key}", rawValue)));

        Assert.Equal("PortfolioWriteSettingsException", error.GetType().Name);
        Assert.Contains($"{PortfolioWriteSettings.SectionName}:{key}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AWriteThatTimesOut_ReturnsExactTimeoutHint()
    {
        await InitializeProtocolAsync();
        McpServerRuntime runtime = await StartAsync(settings: new[]
        {
            ("AiIntegration:ToolTimeoutSeconds", "1"),
            ("AiIntegration:MaxConcurrentReadOnlyCalls", "1"),
        });

        Guid id = Guid.NewGuid();
        string revision = Text(await SucceedAsync(runtime, "sa_add_portfolio_transaction", new
        {
            transactionId = id,
            type = "Deposit",
            executedAt = "2026-12-01T09:00:00Z",
            currency = "USD",
            cashAmount = 500m,
        }), "revision");

        await using (var lockHolder = new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            JsonElement add = await FailAsync(runtime, "EXECUTION_TIMEOUT", "sa_add_portfolio_transaction", new
            {
                transactionId = Guid.NewGuid(),
                type = "Deposit",
                executedAt = "2026-12-01T09:00:00Z",
                currency = "USD",
                cashAmount = 100m,
            });
            JsonElement update = await FailAsync(runtime, "EXECUTION_TIMEOUT", "sa_update_portfolio_transaction", new
            {
                transactionId = id,
                expectedRevision = revision,
                cashAmount = 600m,
            });
            JsonElement delete = await FailAsync(runtime, "EXECUTION_TIMEOUT", "sa_delete_portfolio_transaction", new
            {
                transactionId = id,
                expectedRevision = revision,
            });

            Assert.Contains("repeat with the same transactionId; without one check includeTransactions first", Text(add, "hint"), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("read with sa_get_portfolio_transaction before retrying", Text(update, "hint"), StringComparison.OrdinalIgnoreCase);
            Assert.Contains("read with sa_get_portfolio_transaction before retrying", Text(delete, "hint"), StringComparison.OrdinalIgnoreCase);
        }

        // Subsequent unlocked read takes the concurrency slot after abandoned timed-out writes settle
        JsonElement verify = await SucceedAsync(runtime, "sa_get_portfolio_transaction", new { transactionId = id });
        Assert.Equal(500m, verify.GetProperty("transaction").GetProperty("cashAmount").GetDecimal());
    }

    [Fact]
    public async Task Annotations_Descriptions_ToolsetRetention_ProgressiveDiscovery_And_DiscussionRefusal()
    {
        await InitializeProtocolAsync();
        McpServerRuntime runtime = await StartAsync(enableDiscussion: true, toolsets: new[] { "core" });

        JsonElement listed = await ListToolsAsync(runtime);
        Assert.Equal(PortfolioWriteTools, Names(listed).Intersect(PortfolioWriteTools).Order(StringComparer.Ordinal));

        Dictionary<string, (bool ReadOnly, bool Destructive, bool Idempotent)> annotations = listed.EnumerateArray()
            .Where(t => PortfolioWriteTools.Contains(Text(t, "name")))
            .ToDictionary(
                t => Text(t, "name"),
                t =>
                {
                    JsonElement a = t.GetProperty("annotations");
                    return (a.GetProperty("readOnlyHint").GetBoolean(), a.GetProperty("destructiveHint").GetBoolean(), a.GetProperty("idempotentHint").GetBoolean());
                });

        Assert.Equal((true, false, true), annotations["sa_get_portfolio_transaction"]);
        Assert.Equal((false, false, false), annotations["sa_add_portfolio_transaction"]);
        Assert.Equal((false, true, false), annotations["sa_update_portfolio_transaction"]);
        Assert.Equal((false, true, false), annotations["sa_delete_portfolio_transaction"]);

        string allDescriptions = string.Join("\n", listed.EnumerateArray()
            .Where(t => PortfolioWriteTools.Contains(Text(t, "name")))
            .Select(t => Text(t, "description")));
        Assert.Contains("Deposit first", allDescriptions, StringComparison.Ordinal);
        Assert.Contains("aggregate view", allDescriptions, StringComparison.Ordinal);
        Assert.Contains("local midnight", allDescriptions, StringComparison.Ordinal);
        Assert.Contains("AllowModifyAppTransactions", allDescriptions, StringComparison.Ordinal);

        // Discussion attach refusal
        string sessionId = Text(await SucceedAsync(runtime, "sa_discussion_create", new { title = "portfolio " + Guid.NewGuid() }), "sessionId");
        string token = Text(await SucceedAsync(runtime, "sa_discussion_join", new { sessionId, displayName = "a" }), "participantToken");
        foreach (string tool in PortfolioWriteTools)
        {
            JsonElement refused = await FailAsync(runtime, "INVALID_ARGUMENT", "sa_discussion_attach_analysis",
                new { sessionId, participantToken = token, tool, arguments = new { transactionId = Guid.NewGuid() } });
            Assert.Contains("not an analysis tool", refused.ToString(), StringComparison.Ordinal);
        }

        // Progressive discovery split
        McpServerRuntime discovery = await StartAsync(progressiveDiscovery: true);
        Assert.Contains("sa_invoke_action", Names(await ListToolsAsync(discovery)));
        Guid txId = Guid.NewGuid();
        await FailAsync(discovery, "INVALID_ARGUMENT", "sa_invoke_tool", new
        {
            toolName = "sa_add_portfolio_transaction",
            arguments = new { transactionId = txId, type = "Deposit", executedAt = "2026-12-01T09:00:00Z", currency = "USD", cashAmount = 100m },
        });
        JsonElement added = await SucceedAsync(discovery, "sa_invoke_action", new
        {
            toolName = "sa_add_portfolio_transaction",
            arguments = new { transactionId = txId, type = "Deposit", executedAt = "2026-12-01T09:00:00Z", currency = "USD", cashAmount = 100m },
        });
        JsonElement fetched = await SucceedAsync(discovery, "sa_invoke_tool", new
        {
            toolName = "sa_get_portfolio_transaction",
            arguments = new { transactionId = Text(added, "transactionId") },
        });
        Assert.Equal(100m, fetched.GetProperty("transaction").GetProperty("cashAmount").GetDecimal());
    }

    [Theory]
    [InlineData(new[] { "--enable-portfolio-write" }, true)]
    [InlineData(new[] { "--enable-portfolio-write", "--enable-notes-write", "--enable-discussion" }, true)]
    [InlineData(new[] { "--toolset", "core", "--enable-portfolio-write" }, true)]
    [InlineData(new[] { "--enable-notes-write" }, false)]
    public void CommandLineFlag_IsReadInAnyPosition(string[] args, bool expected)
    {
        McpCommandLineResult result = McpCommandLine.Parse(args);

        Assert.IsType<McpCommand.Run>(result.Command);
        Assert.Equal(expected, result.EnablePortfolioWrite);
    }

    [Fact]
    public async Task HelpOverviewAndDocsResource_ExposeTheFlagAndFourTools()
    {
        McpServerRuntime runtime = await StartAsync();

        string help = McpHelpText.Overview(runtime.Tools, includeExecutionTools: false);
        Assert.Contains(McpCommandLine.EnablePortfolioWriteToken, help, StringComparison.Ordinal);
        Assert.All(PortfolioWriteTools, tool => Assert.Contains(tool, help, StringComparison.Ordinal));

        foreach (string tool in PortfolioWriteTools)
        {
            string readRequest = $$$"""{"jsonrpc":"2.0","id":{{{Interlocked.Increment(ref _requestId)}}},"method":"resources/read","params":{"uri":"stockanalyzer://docs/tools/{{{tool}}}"}}""";
            using JsonDocument response = JsonDocument.Parse((await runtime.Dispatcher.DispatchAsync(readRequest, CancellationToken.None))!);
            Assert.False(response.RootElement.TryGetProperty("error", out _), $"Missing tool doc resource for {tool}");
            string text = response.RootElement.GetProperty("result").GetProperty("contents")[0].GetProperty("text").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(text));
        }
    }
}
