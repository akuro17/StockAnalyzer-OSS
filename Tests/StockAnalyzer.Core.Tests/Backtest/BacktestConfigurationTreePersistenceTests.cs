using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Configuration;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services.Backtest.Configuration;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Backtest.Verification;
using System.Collections.Immutable;
using Xunit;

namespace StockAnalyzer.Core.Tests.Backtest;

/// <summary>Condition-tree persistence, schema version 2 and legacy migration (MP-1 Phase 4). See docs/sa_analysis_BacktestConditionTree B6.</summary>
public class BacktestConfigurationTreePersistenceTests : IDisposable
{
    private readonly string _tempFilePath = Path.Combine(Path.GetTempPath(), $"backtest_tree_configuration_test_{Guid.NewGuid():N}.json");

    private static JsonSerializerOptions MakeOptions() => new()
    {
        WriteIndented = true,
        TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver(),
        IncludeFields = true,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public void Dispose()
    {
        if (File.Exists(_tempFilePath)) File.Delete(_tempFilePath);
    }

    // ---- builders ---------------------------------------------------------------------------------------------------------

    private static BacktestConditionSideDto SideDto(IndicatorType type = IndicatorType.SMA, int offset = 0) => new() { IndicatorType = type, Offset = offset };

    private static BacktestConditionEntryDto EntryDto(decimal value = 1m, int offset = 0) => new()
    {
        Left = SideDto(offset: offset),
        Operator = ComparisonOperator.GreaterThan,
        TargetMode = RightHandTargetMode.NumericValue,
        RightNumericValue = value,
    };

    private static BacktestConditionNodeDto LeafNode(decimal value = 1m, int offset = 0) => new() { Kind = BacktestConditionNodeKind.Leaf, Comparison = EntryDto(value, offset) };

    private static BacktestConditionNodeDto GroupNode(LogicalOperator op, params BacktestConditionNodeDto[] children)
        => new() { Kind = BacktestConditionNodeKind.Group, Operator = op, Children = children.ToList() };

    private static BacktestConfigurationDto Config(
        int schemaVersion,
        IEnumerable<BacktestConditionEntryDto>? entries = null,
        BacktestConditionTreeDto? tree = null) => new()
        {
            SchemaVersion = schemaVersion,
            Symbol = "AAPL",
            Frame = TimeFrame.D1,
            EvaluationStartUtc = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            EvaluationEndUtc = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            InitialCapital = 1_000_000m,
            SizingModel = PositionSizingModel.FixedQuantity,
            SizingParameter = 1m,
            InitialMarginRatio = 0.30m,
            MaintenanceMarginRatio = 0.20m,
            LiquidationPenaltyRatio = 0.005m,
            ConditionEntries = entries?.ToList() ?? new List<BacktestConditionEntryDto>(),
            ConditionTree = tree,
        };

    private static BacktestConfigurationDto V2(BacktestConditionTreeDto tree)
        => Config(BacktestConfigurationDto.ConditionTreeSchemaVersion, tree: tree);

    /// <summary>(A AND B) OR (C AND (D OR E)) in EntryLong, one leaf in ExitShort.</summary>
    private static BacktestConditionTreeDto SampleTree() => new()
    {
        EntryLong = GroupNode(LogicalOperator.Or,
            GroupNode(LogicalOperator.And, LeafNode(1m), LeafNode(2m)),
            GroupNode(LogicalOperator.And, LeafNode(3m), GroupNode(LogicalOperator.Or, LeafNode(4m), LeafNode(5m)))),
        ExitShort = GroupNode(LogicalOperator.And, LeafNode(6m)),
    };

    /// <summary>Structure + values of a persisted tree as one comparable string.</summary>
    private static string Dump(BacktestConditionNodeDto node) => node.Kind == BacktestConditionNodeKind.Leaf
        ? FormattableString.Invariant($"L({node.Comparison!.Left.IndicatorType}|{node.Comparison.Operator}|{node.Comparison.TargetMode}|{node.Comparison.RightNumericValue}|{node.Comparison.Left.Offset})")
        : $"{node.Operator}[{string.Join(",", node.Children.Select(Dump))}]";

    private static string Dump(BacktestConditionTreeDto tree)
        => string.Join(";", new[] { tree.EntryLong, tree.EntryShort, tree.ExitLong, tree.ExitShort, tree.ReverseLong, tree.ReverseShort }.Select(Dump));

    private static BacktestConfigurationLoadResult Validate(BacktestConfigurationDto dto, int? depth = null, int? nodes = null)
        => BacktestConfigurationValidation.Validate(dto, maxConditionTreeDepth: depth, maxConditionTreeNodes: nodes);

    // ---- round trip -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task V2_RoundTripsThroughARealFile_WithExactStructure()
    {
        BacktestConfigurationDto original = V2(SampleTree());

        await AtomicJsonFile.SaveAsync(_tempFilePath, original, MakeOptions());
        BacktestConfigurationDto? restored = await AtomicJsonFile.LoadAsync<BacktestConfigurationDto?>(_tempFilePath, MakeOptions());

        Assert.NotNull(restored);
        Assert.Equal(BacktestConfigurationDto.ConditionTreeSchemaVersion, restored!.SchemaVersion);
        Assert.Equal(Dump(SampleTree()), Dump(restored.ConditionTree!));
        Assert.Equal(BacktestConfigurationLoadStatus.Loaded, Validate(restored).Status);
    }

    [Fact]
    public void LegacyDefaultSideJson_MatchesFrozenGoldenCapturedBeforeAlignmentChange()
    {
        const string expectedJsonB64 =
            "ew0KICAiU2NoZW1hVmVyc2lvbiI6IDIsDQogICJFeGVjdXRpb25Nb2RlbCI6IDAsDQogICJTeW1ib2wiOiAiQUFQTCIsDQogICJGcmFtZSI6IDYsDQogICJFdmFsdWF0aW9uU3RhcnRVdGMiOiAiMjAyMC0wMS0wMVQwMDowMDowMFoiLA0KICAiRXZhbHVhdGlvbkVuZFV0YyI6ICIyMDIxLTAxLTAxVDAwOjAwOjAwWiIsDQogICJJbml0aWFsQ2FwaXRhbCI6IDEwMDAwMDAsDQogICJDb21taXNzaW9uRmxhdCI6IDAsDQogICJDb21taXNzaW9uUGVyVW5pdCI6IDAsDQogICJTbGlwcGFnZVJhdGlvIjogMCwNCiAgIlNpemluZ01vZGVsIjogMCwNCiAgIlNpemluZ1BhcmFtZXRlciI6IDEsDQogICJJbml0aWFsTWFyZ2luUmF0aW8iOiAwLjMwLA0KICAiTWFpbnRlbmFuY2VNYXJnaW5SYXRpbyI6IDAuMjAsDQogICJMaXF1aWRhdGlvblBlbmFsdHlSYXRpbyI6IDAuMDA1LA0KICAiQm9vdHN0cmFwU2VlZCI6IDQyLA0KICAiQm9vdHN0cmFwSXRlcmF0aW9ucyI6IDIwMDAsDQogICJTZWxlY3RlZEluZGljYXRvcnMiOiBbXSwNCiAgIkNvbmRpdGlvbkVudHJpZXMiOiBbXSwNCiAgIlJpc2tNYW5hZ2VtZW50IjogbnVsbCwNCiAgIkNvbmRpdGlvblRyZWUiOiB7DQogICAgIkVudHJ5TG9uZyI6IHsNCiAgICAgICJLaW5kIjogMSwNCiAgICAgICJPcGVyYXRvciI6IDEsDQogICAgICAiQ2hpbGRyZW4iOiBbDQogICAgICAgIHsNCiAgICAgICAgICAiS2luZCI6IDEsDQogICAgICAgICAgIk9wZXJhdG9yIjogMCwNCiAgICAgICAgICAiQ2hpbGRyZW4iOiBbDQogICAgICAgICAgICB7DQogICAgICAgICAgICAgICJLaW5kIjogMCwNCiAgICAgICAgICAgICAgIk9wZXJhdG9yIjogMCwNCiAgICAgICAgICAgICAgIkNoaWxkcmVuIjogW10sDQogICAgICAgICAgICAgICJDb21wYXJpc29uIjogew0KICAgICAgICAgICAgICAgICJMZWZ0Ijogew0KICAgICAgICAgICAgICAgICAgIkluZGljYXRvclR5cGUiOiAwLA0KICAgICAgICAgICAgICAgICAgIlBhcmFtZXRlcnMiOiBudWxsLA0KICAgICAgICAgICAgICAgICAgIk91dHB1dE5hbWUiOiAiTWFpbiIsDQogICAgICAgICAgICAgICAgICAiT2Zmc2V0IjogMCwNCiAgICAgICAgICAgICAgICAgICJGcmFtZSI6IG51bGwsDQogICAgICAgICAgICAgICAgICAiUHJpY2VTb3VyY2UiOiBudWxsDQogICAgICAgICAgICAgICAgfSwNCiAgICAgICAgICAgICAgICAiT3BlcmF0b3IiOiAwLA0KICAgICAgICAgICAgICAgICJUYXJnZXRNb2RlIjogMCwNCiAgICAgICAgICAgICAgICAiUmlnaHROdW1lcmljVmFsdWUiOiAxLA0KICAgICAgICAgICAgICAgICJSaWdodCI6IG51bGwsDQogICAgICAgICAgICAgICAgIkxvZ2ljYWxPcGVyYXRvciI6IDAsDQogICAgICAgICAgICAgICAgIlJvbGUiOiAyLA0KICAgICAgICAgICAgICAgICJQb3NpdGlvbiI6IDANCiAgICAgICAgICAgICAgfSwNCiAgICAgICAgICAgICAgIk5hbWUiOiBudWxsDQogICAgICAgICAgICB9LA0KICAgICAgICAgICAgew0KICAgICAgICAgICAgICAiS2luZCI6IDAsDQogICAgICAgICAgICAgICJPcGVyYXRvciI6IDAsDQogICAgICAgICAgICAgICJDaGlsZHJlbiI6IFtdLA0KICAgICAgICAgICAgICAiQ29tcGFyaXNvbiI6IHsNCiAgICAgICAgICAgICAgICAiTGVmdCI6IHsNCiAgICAgICAgICAgICAgICAgICJJbmRpY2F0b3JUeXBlIjogMCwNCiAgICAgICAgICAgICAgICAgICJQYXJhbWV0ZXJzIjogbnVsbCwNCiAgICAgICAgICAgICAgICAgICJPdXRwdXROYW1lIjogIk1haW4iLA0KICAgICAgICAgICAgICAgICAgIk9mZnNldCI6IDAsDQogICAgICAgICAgICAgICAgICAiRnJhbWUiOiBudWxsLA0KICAgICAgICAgICAgICAgICAgIlByaWNlU291cmNlIjogbnVsbA0KICAgICAgICAgICAgICAgIH0sDQogICAgICAgICAgICAgICAgIk9wZXJhdG9yIjogMCwNCiAgICAgICAgICAgICAgICAiVGFyZ2V0TW9kZSI6IDAsDQogICAgICAgICAgICAgICAgIlJpZ2h0TnVtZXJpY1ZhbHVlIjogMiwNCiAgICAgICAgICAgICAgICAiUmlnaHQiOiBudWxsLA0KICAgICAgICAgICAgICAgICJMb2dpY2FsT3BlcmF0b3IiOiAwLA0KICAgICAgICAgICAgICAgICJSb2xlIjogMiwNCiAgICAgICAgICAgICAgICAiUG9zaXRpb24iOiAwDQogICAgICAgICAgICAgIH0sDQogICAgICAgICAgICAgICJOYW1lIjogbnVsbA0KICAgICAgICAgICAgfQ0KICAgICAgICAgIF0sDQogICAgICAgICAgIkNvbXBhcmlzb24iOiBudWxsLA0KICAgICAgICAgICJOYW1lIjogbnVsbA0KICAgICAgICB9LA0KICAgICAgICB7DQogICAgICAgICAgIktpbmQiOiAxLA0KICAgICAgICAgICJPcGVyYXRvciI6IDAsDQogICAgICAgICAgIkNoaWxkcmVuIjogWw0KICAgICAgICAgICAgew0KICAgICAgICAgICAgICAiS2luZCI6IDAsDQogICAgICAgICAgICAgICJPcGVyYXRvciI6IDAsDQogICAgICAgICAgICAgICJDaGlsZHJlbiI6IFtdLA0KICAgICAgICAgICAgICAiQ29tcGFyaXNvbiI6IHsNCiAgICAgICAgICAgICAgICAiTGVmdCI6IHsNCiAgICAgICAgICAgICAgICAgICJJbmRpY2F0b3JUeXBlIjogMCwNCiAgICAgICAgICAgICAgICAgICJQYXJhbWV0ZXJzIjogbnVsbCwNCiAgICAgICAgICAgICAgICAgICJPdXRwdXROYW1lIjogIk1haW4iLA0KICAgICAgICAgICAgICAgICAgIk9mZnNldCI6IDAsDQogICAgICAgICAgICAgICAgICAiRnJhbWUiOiBudWxsLA0KICAgICAgICAgICAgICAgICAgIlByaWNlU291cmNlIjogbnVsbA0KICAgICAgICAgICAgICAgIH0sDQogICAgICAgICAgICAgICAgIk9wZXJhdG9yIjogMCwNCiAgICAgICAgICAgICAgICAiVGFyZ2V0TW9kZSI6IDAsDQogICAgICAgICAgICAgICAgIlJpZ2h0TnVtZXJpY1ZhbHVlIjogMywNCiAgICAgICAgICAgICAgICAiUmlnaHQiOiBudWxsLA0KICAgICAgICAgICAgICAgICJMb2dpY2FsT3BlcmF0b3IiOiAwLA0KICAgICAgICAgICAgICAgICJSb2xlIjogMiwNCiAgICAgICAgICAgICAgICAiUG9zaXRpb24iOiAwDQogICAgICAgICAgICAgIH0sDQogICAgICAgICAgICAgICJOYW1lIjogbnVsbA0KICAgICAgICAgICAgfSwNCiAgICAgICAgICAgIHsNCiAgICAgICAgICAgICAgIktpbmQiOiAxLA0KICAgICAgICAgICAgICAiT3BlcmF0b3IiOiAxLA0KICAgICAgICAgICAgICAiQ2hpbGRyZW4iOiBbDQogICAgICAgICAgICAgICAgew0KICAgICAgICAgICAgICAgICAgIktpbmQiOiAwLA0KICAgICAgICAgICAgICAgICAgIk9wZXJhdG9yIjogMCwNCiAgICAgICAgICAgICAgICAgICJDaGlsZHJlbiI6IFtdLA0KICAgICAgICAgICAgICAgICAgIkNvbXBhcmlzb24iOiB7DQogICAgICAgICAgICAgICAgICAgICJMZWZ0Ijogew0KICAgICAgICAgICAgICAgICAgICAgICJJbmRpY2F0b3JUeXBlIjogMCwNCiAgICAgICAgICAgICAgICAgICAgICAiUGFyYW1ldGVycyI6IG51bGwsDQogICAgICAgICAgICAgICAgICAgICAgIk91dHB1dE5hbWUiOiAiTWFpbiIsDQogICAgICAgICAgICAgICAgICAgICAgIk9mZnNldCI6IDAsDQogICAgICAgICAgICAgICAgICAgICAgIkZyYW1lIjogbnVsbCwNCiAgICAgICAgICAgICAgICAgICAgICAiUHJpY2VTb3VyY2UiOiBudWxsDQogICAgICAgICAgICAgICAgICAgIH0sDQogICAgICAgICAgICAgICAgICAgICJPcGVyYXRvciI6IDAsDQogICAgICAgICAgICAgICAgICAgICJUYXJnZXRNb2RlIjogMCwNCiAgICAgICAgICAgICAgICAgICAgIlJpZ2h0TnVtZXJpY1ZhbHVlIjogNCwNCiAgICAgICAgICAgICAgICAgICAgIlJpZ2h0IjogbnVsbCwNCiAgICAgICAgICAgICAgICAgICAgIkxvZ2ljYWxPcGVyYXRvciI6IDAsDQogICAgICAgICAgICAgICAgICAgICJSb2xlIjogMiwNCiAgICAgICAgICAgICAgICAgICAgIlBvc2l0aW9uIjogMA0KICAgICAgICAgICAgICAgICAgfSwNCiAgICAgICAgICAgICAgICAgICJOYW1lIjogbnVsbA0KICAgICAgICAgICAgICAgIH0sDQogICAgICAgICAgICAgICAgew0KICAgICAgICAgICAgICAgICAgIktpbmQiOiAwLA0KICAgICAgICAgICAgICAgICAgIk9wZXJhdG9yIjogMCwNCiAgICAgICAgICAgICAgICAgICJDaGlsZHJlbiI6IFtdLA0KICAgICAgICAgICAgICAgICAgIkNvbXBhcmlzb24iOiB7DQogICAgICAgICAgICAgICAgICAgICJMZWZ0Ijogew0KICAgICAgICAgICAgICAgICAgICAgICJJbmRpY2F0b3JUeXBlIjogMCwNCiAgICAgICAgICAgICAgICAgICAgICAiUGFyYW1ldGVycyI6IG51bGwsDQogICAgICAgICAgICAgICAgICAgICAgIk91dHB1dE5hbWUiOiAiTWFpbiIsDQogICAgICAgICAgICAgICAgICAgICAgIk9mZnNldCI6IDAsDQogICAgICAgICAgICAgICAgICAgICAgIkZyYW1lIjogbnVsbCwNCiAgICAgICAgICAgICAgICAgICAgICAiUHJpY2VTb3VyY2UiOiBudWxsDQogICAgICAgICAgICAgICAgICAgIH0sDQogICAgICAgICAgICAgICAgICAgICJPcGVyYXRvciI6IDAsDQogICAgICAgICAgICAgICAgICAgICJUYXJnZXRNb2RlIjogMCwNCiAgICAgICAgICAgICAgICAgICAgIlJpZ2h0TnVtZXJpY1ZhbHVlIjogNSwNCiAgICAgICAgICAgICAgICAgICAgIlJpZ2h0IjogbnVsbCwNCiAgICAgICAgICAgICAgICAgICAgIkxvZ2ljYWxPcGVyYXRvciI6IDAsDQogICAgICAgICAgICAgICAgICAgICJSb2xlIjogMiwNCiAgICAgICAgICAgICAgICAgICAgIlBvc2l0aW9uIjogMA0KICAgICAgICAgICAgICAgICAgfSwNCiAgICAgICAgICAgICAgICAgICJOYW1lIjogbnVsbA0KICAgICAgICAgICAgICAgIH0NCiAgICAgICAgICAgICAgXSwNCiAgICAgICAgICAgICAgIkNvbXBhcmlzb24iOiBudWxsLA0KICAgICAgICAgICAgICAiTmFtZSI6IG51bGwNCiAgICAgICAgICAgIH0NCiAgICAgICAgICBdLA0KICAgICAgICAgICJDb21wYXJpc29uIjogbnVsbCwNCiAgICAgICAgICAiTmFtZSI6IG51bGwNCiAgICAgICAgfQ0KICAgICAgXSwNCiAgICAgICJDb21wYXJpc29uIjogbnVsbCwNCiAgICAgICJOYW1lIjogbnVsbA0KICAgIH0sDQogICAgIkVudHJ5U2hvcnQiOiB7DQogICAgICAiS2luZCI6IDEsDQogICAgICAiT3BlcmF0b3IiOiAwLA0KICAgICAgIkNoaWxkcmVuIjogW10sDQogICAgICAiQ29tcGFyaXNvbiI6IG51bGwsDQogICAgICAiTmFtZSI6IG51bGwNCiAgICB9LA0KICAgICJFeGl0TG9uZyI6IHsNCiAgICAgICJLaW5kIjogMSwNCiAgICAgICJPcGVyYXRvciI6IDAsDQogICAgICAiQ2hpbGRyZW4iOiBbXSwNCiAgICAgICJDb21wYXJpc29uIjogbnVsbCwNCiAgICAgICJOYW1lIjogbnVsbA0KICAgIH0sDQogICAgIkV4aXRTaG9ydCI6IHsNCiAgICAgICJLaW5kIjogMSwNCiAgICAgICJPcGVyYXRvciI6IDAsDQogICAgICAiQ2hpbGRyZW4iOiBbDQogICAgICAgIHsNCiAgICAgICAgICAiS2luZCI6IDAsDQogICAgICAgICAgIk9wZXJhdG9yIjogMCwNCiAgICAgICAgICAiQ2hpbGRyZW4iOiBbXSwNCiAgICAgICAgICAiQ29tcGFyaXNvbiI6IHsNCiAgICAgICAgICAgICJMZWZ0Ijogew0KICAgICAgICAgICAgICAiSW5kaWNhdG9yVHlwZSI6IDAsDQogICAgICAgICAgICAgICJQYXJhbWV0ZXJzIjogbnVsbCwNCiAgICAgICAgICAgICAgIk91dHB1dE5hbWUiOiAiTWFpbiIsDQogICAgICAgICAgICAgICJPZmZzZXQiOiAwLA0KICAgICAgICAgICAgICAiRnJhbWUiOiBudWxsLA0KICAgICAgICAgICAgICAiUHJpY2VTb3VyY2UiOiBudWxsDQogICAgICAgICAgICB9LA0KICAgICAgICAgICAgIk9wZXJhdG9yIjogMCwNCiAgICAgICAgICAgICJUYXJnZXRNb2RlIjogMCwNCiAgICAgICAgICAgICJSaWdodE51bWVyaWNWYWx1ZSI6IDYsDQogICAgICAgICAgICAiUmlnaHQiOiBudWxsLA0KICAgICAgICAgICAgIkxvZ2ljYWxPcGVyYXRvciI6IDAsDQogICAgICAgICAgICAiUm9sZSI6IDIsDQogICAgICAgICAgICAiUG9zaXRpb24iOiAwDQogICAgICAgICAgfSwNCiAgICAgICAgICAiTmFtZSI6IG51bGwNCiAgICAgICAgfQ0KICAgICAgXSwNCiAgICAgICJDb21wYXJpc29uIjogbnVsbCwNCiAgICAgICJOYW1lIjogbnVsbA0KICAgIH0sDQogICAgIlJldmVyc2VMb25nIjogew0KICAgICAgIktpbmQiOiAxLA0KICAgICAgIk9wZXJhdG9yIjogMCwNCiAgICAgICJDaGlsZHJlbiI6IFtdLA0KICAgICAgIkNvbXBhcmlzb24iOiBudWxsLA0KICAgICAgIk5hbWUiOiBudWxsDQogICAgfSwNCiAgICAiUmV2ZXJzZVNob3J0Ijogew0KICAgICAgIktpbmQiOiAxLA0KICAgICAgIk9wZXJhdG9yIjogMCwNCiAgICAgICJDaGlsZHJlbiI6IFtdLA0KICAgICAgIkNvbXBhcmlzb24iOiBudWxsLA0KICAgICAgIk5hbWUiOiBudWxsDQogICAgfQ0KICB9DQp9";

        string expectedJson = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(expectedJsonB64)).Replace("\r\n", "\n");
        BacktestConfigurationDto original = V2(SampleTree());
        string actualJson = JsonSerializer.Serialize(original, MakeOptions()).Replace("\r\n", "\n");

        Assert.Equal(expectedJson, actualJson);
        Assert.DoesNotContain("OffsetUnit", actualJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DomainTree_ToDtoToTree_IsAnIdentityOnStructure()
    {
        BacktestConditionTree tree = BacktestConditionTreeDtoMapper.ToTree(SampleTree());

        BacktestConditionTreeDto dto = BacktestConditionTreeDtoMapper.ToDto(tree);

        Assert.Equal(Dump(SampleTree()), Dump(dto));
        Assert.Equal(Dump(dto), Dump(BacktestConditionTreeDtoMapper.ToDto(BacktestConditionTreeDtoMapper.ToTree(dto))));
    }

    [Fact]
    public void EntryConversion_RoundTripsEveryField_AndOwnsItsParameters()
    {
        var dto = new BacktestConditionEntryDto
        {
            Left = new BacktestConditionSideDto { IndicatorType = IndicatorType.SMA, Parameters = new CoreSmaParameter { Period = 7 }, Offset = 2, Frame = TimeFrame.H1 },
            Operator = ComparisonOperator.LessThanOrEqual,
            TargetMode = RightHandTargetMode.Indicator,
            RightNumericValue = 3m,
            Right = new BacktestConditionSideDto { IndicatorType = IndicatorType.Price, PriceSource = PriceType.High },
            LogicalOperator = LogicalOperator.Or,
            Role = BacktestConditionRole.Reversal,
            Position = TradeSide.Short,
        };

        BacktestConditionEntry entry = BacktestConditionTreeDtoMapper.ToEntry(dto);
        BacktestConditionEntryDto back = BacktestConditionTreeDtoMapper.ToEntryDto(entry);

        Assert.Equal(dto.Operator, entry.Operator);
        Assert.Equal(dto.TargetMode, entry.TargetMode);
        Assert.Equal(dto.RightNumericValue, entry.RightNumericValue);
        Assert.Equal(dto.LogicalOperator, entry.LogicalOperator);
        Assert.Equal(dto.Role, entry.Role);
        Assert.Equal(dto.Position, entry.Position);
        Assert.Equal(TimeFrame.H1, entry.Left.Frame);
        Assert.Equal(2, entry.Left.Offset);
        Assert.Equal(PriceType.High, entry.Right!.PriceSource);
        Assert.Equal(dto.Role, back.Role);
        Assert.Equal(dto.Position, back.Position);
        Assert.Equal(7, ((CoreSmaParameter)back.Left.Parameters!).Period);
        Assert.NotSame(dto.Left.Parameters, entry.Left.Parameters);
        Assert.NotSame(entry.Left.Parameters, back.Left.Parameters);
    }

    [Fact]
    public async Task OffsetUnit_RoundTripsDtoDomainDto_Snapshot_AndPersistsOnlyWhenNonDefault()
    {
        var nonDefaultDto = new BacktestConditionEntryDto
        {
            Left = new BacktestConditionSideDto
            {
                IndicatorType = IndicatorType.SMA,
                Parameters = new CoreSmaParameter { Period = 5 },
                Offset = 2,
                Frame = TimeFrame.W1,
                OffsetUnit = BacktestOffsetUnit.SideFrameBar,
            },
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.Indicator,
            Right = new BacktestConditionSideDto
            {
                IndicatorType = IndicatorType.EMA,
                Parameters = new CoreEmaParameter { Period = 10 },
                Offset = 1,
                Frame = TimeFrame.MN1,
                OffsetUnit = BacktestOffsetUnit.SideFrameBar,
            },
        };

        // F4: DTO -> domain -> DTO preserves OffsetUnit on both Left and Right.
        BacktestConditionEntry domain = BacktestConditionTreeDtoMapper.ToEntry(nonDefaultDto);
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, domain.Left.OffsetUnit);
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, domain.Right!.OffsetUnit);

        BacktestConditionEntryDto roundTripped = BacktestConditionTreeDtoMapper.ToEntryDto(domain);
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, roundTripped.Left.OffsetUnit);
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, roundTripped.Right!.OffsetUnit);

        // SnapshotTree & BacktestConfigurationSnapshot preserve OffsetUnit.
        BacktestConditionTree tree = ConditionTreeTestKit.Tree(
            entryLong: ConditionTreeTestKit.And(new BacktestConditionLeaf(domain)));
        BacktestConditionTree snapshottedTree = BacktestConditionValidator.SnapshotTree(tree, maxOffset: 500, maxDepth: 8, maxNodes: 64);
        var snapshottedLeaf = (BacktestConditionLeaf)snapshottedTree.EntryLong.Children[0];
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, snapshottedLeaf.Comparison.Left.OffsetUnit);
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, snapshottedLeaf.Comparison.Right!.OffsetUnit);

        BacktestConfigurationDto configDto = V2(BacktestConditionTreeDtoMapper.ToDto(snapshottedTree));
        BacktestConfigurationDto configSnapshot = BacktestConfigurationSnapshot.Create(configDto);
        BacktestConditionEntryDto snappedDto = configSnapshot.ConditionTree!.EntryLong.Children[0].Comparison!;
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, snappedDto.Left.OffsetUnit);
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, snappedDto.Right!.OffsetUnit);

        // Non-default JSON emits OffsetUnit and round-trips through file.
        await AtomicJsonFile.SaveAsync(_tempFilePath, configSnapshot, MakeOptions());
        string json = await File.ReadAllTextAsync(_tempFilePath);
        Assert.Contains("\"OffsetUnit\": 1", json);
        BacktestConfigurationDto? reloaded = await AtomicJsonFile.LoadAsync<BacktestConfigurationDto?>(_tempFilePath, MakeOptions());
        Assert.NotNull(reloaded);
        Assert.Equal(BacktestConfigurationLoadStatus.Loaded, Validate(reloaded!).Status);
        BacktestConditionTree reloadedTree = BacktestConditionTreeDtoMapper.ResolveTree(reloaded!, 500, 8, 64);
        var reloadedLeaf = (BacktestConditionLeaf)reloadedTree.EntryLong.Children[0];
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, reloadedLeaf.Comparison.Left.OffsetUnit);
        Assert.Equal(BacktestOffsetUnit.SideFrameBar, reloadedLeaf.Comparison.Right!.OffsetUnit);

        // Legacy JSON without OffsetUnit deserializes to BaseBar.
        string strippedLegacyJson = System.Text.RegularExpressions.Regex.Replace(
            json,
            @",\r?\n\s*""OffsetUnit"":\s*1",
            string.Empty);
        Assert.DoesNotContain("OffsetUnit", strippedLegacyJson);
        BacktestConfigurationDto? legacyLoaded = JsonSerializer.Deserialize<BacktestConfigurationDto>(strippedLegacyJson, MakeOptions());
        Assert.NotNull(legacyLoaded);
        BacktestConditionEntryDto legacyEntry = legacyLoaded!.ConditionTree!.EntryLong.Children[0].Comparison!;
        Assert.Equal(BacktestOffsetUnit.BaseBar, legacyEntry.Left.OffsetUnit);
        Assert.Equal(BacktestOffsetUnit.BaseBar, legacyEntry.Right!.OffsetUnit);
    }

    [Fact]
    public void OffsetUnit_Validation_RejectsNullFrameForSideFrameBar_AndUndefinedEnum()
    {
        // T-D: SideFrameBar with Frame == null rejected by ValidateSide (via Snapshot and SnapshotTree).
        var missingFrameEntry = new BacktestConditionEntry
        {
            Left = new BacktestConditionSide
            {
                IndicatorType = IndicatorType.SMA,
                Frame = null,
                OffsetUnit = BacktestOffsetUnit.SideFrameBar,
            },
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 1m,
        };

        var exList = Assert.Throws<ArgumentException>(() => BacktestConditionValidator.Snapshot(new[] { missingFrameEntry }, 500));
        Assert.Contains("OffsetUnit SideFrameBar requires a Frame", exList.Message);

        BacktestConditionTree badTree = ConditionTreeTestKit.Tree(
            entryLong: ConditionTreeTestKit.And(new BacktestConditionLeaf(missingFrameEntry)));
        var exTree = Assert.Throws<ArgumentException>(() => BacktestConditionValidator.SnapshotTree(badTree, 500, 8, 64));
        Assert.Contains("OffsetUnit SideFrameBar requires a Frame", exTree.Message);

        // R-V2: Undefined OffsetUnit rejected.
        var undefinedUnitEntry = new BacktestConditionEntry
        {
            Left = new BacktestConditionSide
            {
                IndicatorType = IndicatorType.SMA,
                Frame = TimeFrame.W1,
                OffsetUnit = (BacktestOffsetUnit)99,
            },
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 1m,
        };

        var exUndefined = Assert.Throws<ArgumentException>(() => BacktestConditionValidator.Snapshot(new[] { undefinedUnitEntry }, 500));
        Assert.Contains("OffsetUnit is undefined", exUndefined.Message);
    }

    [Fact]
    public void EntryConversion_NormalizesADisplayAliasToTheCanonicalSeriesName()
    {
        var dto = new BacktestConditionEntryDto { Left = new BacktestConditionSideDto { IndicatorType = IndicatorType.Price, PriceSource = PriceType.High, OutputName = nameof(PriceType.High) }, RightNumericValue = 1m };

        Assert.Equal("Main", BacktestConditionTreeDtoMapper.ToEntry(dto).Left.OutputName);
        Assert.Equal("Main", BacktestConditionTreeDtoMapper.ToEntryDto(new BacktestConditionEntry { Left = new BacktestConditionSide { IndicatorType = IndicatorType.Price, PriceSource = PriceType.High, OutputName = nameof(PriceType.High) } }).Left.OutputName);
    }

    [Fact]
    public void EntryConversion_KeepsARealNamedSeriesInsteadOfReadingTheMainSeries()
    {
        // Bollinger's Upper is its own series (Main is the middle band); normalizing it to Main would silently compare the wrong band.
        var dto = new BacktestConditionEntryDto { Left = new BacktestConditionSideDto { IndicatorType = IndicatorType.BB, OutputName = "Upper" }, RightNumericValue = 1m };

        Assert.Equal("Upper", BacktestConditionTreeDtoMapper.ToEntry(dto).Left.OutputName);
        Assert.Equal("Upper", BacktestConditionTreeDtoMapper.ToEntryDto(new BacktestConditionEntry { Left = new BacktestConditionSide { IndicatorType = IndicatorType.BB, OutputName = "Upper" } }).Left.OutputName);
    }

    [Fact]
    public void Snapshot_DeepCopiesTheTree()
    {
        BacktestConfigurationDto source = V2(SampleTree());

        BacktestConfigurationDto copy = BacktestConfigurationSnapshot.Create(source);

        Assert.NotSame(source.ConditionTree, copy.ConditionTree);
        Assert.NotSame(source.ConditionTree!.EntryLong, copy.ConditionTree!.EntryLong);
        Assert.NotSame(source.ConditionTree.EntryLong.Children[0], copy.ConditionTree.EntryLong.Children[0]);
        Assert.Equal(Dump(source.ConditionTree), Dump(copy.ConditionTree));
        Assert.Null(BacktestConfigurationSnapshot.Create(Config(BacktestConfigurationDto.CurrentSchemaVersion)).ConditionTree);
    }

    // ---- version 1 (legacy) -----------------------------------------------------------------------------------------------

    [Fact]
    public void V1_LegacyList_ResolvesToTheMigratorTree()
    {
        var entries = new[]
        {
            new BacktestConditionEntryDto { Left = SideDto(), RightNumericValue = 1m, Role = BacktestConditionRole.EntryOnly, LogicalOperator = LogicalOperator.Or },
            new BacktestConditionEntryDto { Left = SideDto(), RightNumericValue = 2m, Role = BacktestConditionRole.EntryOnly },
            new BacktestConditionEntryDto { Left = SideDto(), RightNumericValue = 3m, Role = BacktestConditionRole.ExitOnly },
        };
        BacktestConfigurationDto dto = Config(BacktestConfigurationDto.CurrentSchemaVersion, entries);

        Assert.Equal(BacktestConfigurationLoadStatus.Loaded, Validate(dto).Status);
        BacktestConditionTree resolved = BacktestConditionTreeDtoMapper.ResolveTree(dto, 500, 8, 64);
        BacktestConditionTree expected = BacktestConditionTreeMigrator.Migrate(BacktestConditionValidator.SnapshotDtos(entries, 500));

        Assert.Equal(Dump(BacktestConditionTreeDtoMapper.ToDto(expected)), Dump(BacktestConditionTreeDtoMapper.ToDto(resolved)));
        Assert.True(resolved.ExitLong.HasLeaf && resolved.ExitShort.HasLeaf);
    }

    [Fact]
    public void V1_AllAndList_MigratesToOneFlatGroup()
    {
        BacktestConditionEntryDto[] entries = Enumerable.Range(1, 10)
            .Select(i => new BacktestConditionEntryDto { Left = SideDto(), RightNumericValue = i, Role = BacktestConditionRole.EntryOnly })
            .ToArray();

        BacktestConditionTree tree = BacktestConditionTreeDtoMapper.ResolveTree(Config(BacktestConfigurationDto.CurrentSchemaVersion, entries), 500, 8, 64);

        Assert.Equal(LogicalOperator.And, tree.EntryLong.Operator);
        Assert.Equal(10, tree.EntryLong.Children.Length);
        Assert.All(tree.EntryLong.Children, child => Assert.IsType<BacktestConditionLeaf>(child));
    }

    [Fact]
    public void V1_EntryCopiedIntoSeveralRoots_SharesNoMutableSideStateBetweenRoots()
    {
        var entry = new BacktestConditionEntryDto
        {
            Left = new BacktestConditionSideDto { IndicatorType = IndicatorType.SMA, Parameters = new CoreSmaParameter { Period = 5 } },
            RightNumericValue = 1m,
            Role = BacktestConditionRole.Both,
        };

        BacktestConditionTree tree = BacktestConditionTreeDtoMapper.ResolveTree(Config(BacktestConfigurationDto.CurrentSchemaVersion, new[] { entry }), 500, 8, 64);

        var copies = new[] { tree.EntryLong, tree.ExitLong, tree.ExitShort }
            .Select(root => ((BacktestConditionLeaf)root.Children.Single()).Comparison.Left)
            .ToArray();
        Assert.Equal(copies.Length, copies.Select(side => side.Parameters).Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.Equal(copies.Length, copies.Distinct(ReferenceEqualityComparer.Instance).Count());

        ((CoreSmaParameter)copies[0].Parameters!).Period = 99;
        Assert.All(copies.Skip(1), side => Assert.Equal(5, ((CoreSmaParameter)side.Parameters!).Period));
    }

    /// <summary>The decisions a tree takes over 40 bars in every position state, so two trees can be compared by behavior.</summary>
    private static string Behavior(BacktestConditionTree tree)
    {
        ConditionBasedBacktestStrategy strategy = ConditionBasedBacktestStrategy.FromTree(tree);
        var series = new Dictionary<string, System.Collections.Immutable.ImmutableArray<decimal?>>();
        int k = 0;
        foreach (StrategyIndicatorRequest request in strategy.GetRequiredIndicators())
        {
            int shift = k++;
            series[request.Key] = Enumerable.Range(0, 40).Select(bar => (decimal?)((bar + shift) % 5)).ToImmutableArray();
        }
        var set = new IndicatorSeriesSet(series);
        var log = new System.Text.StringBuilder();
        for (int bar = 0; bar < 40; bar++)
        {
            foreach (TradeSide? position in new TradeSide?[] { null, TradeSide.Long, TradeSide.Short })
            {
                var context = new StrategyContext { BarIndex = bar, Bar = SyntheticBars.Bar(bar, 100m, 100m, 100m, 100m), PositionSide = position, Indicators = set };
                log.Append(strategy.Evaluate(context)?.SignalType.ToString() ?? "-").Append('/').Append(strategy.EvaluateExit(context)?.SignalType.ToString() ?? "-").Append(';');
            }
        }
        return log.ToString();
    }

    [Fact]
    public async Task V1_List_ToTree_ToV2Dto_RealFile_ToTree_KeepsStructureAndBehavior()
    {
        var entries = new[]
        {
            new BacktestConditionEntryDto { Left = SideDto(), RightNumericValue = 1m, Role = BacktestConditionRole.EntryOnly, LogicalOperator = LogicalOperator.Or },
            new BacktestConditionEntryDto { Left = SideDto(), RightNumericValue = 2m, Role = BacktestConditionRole.EntryOnly },
            new BacktestConditionEntryDto { Left = SideDto(), RightNumericValue = 3m, Role = BacktestConditionRole.ExitOnly },
            new BacktestConditionEntryDto { Left = SideDto(), RightNumericValue = 3m, Role = BacktestConditionRole.Reversal, Position = TradeSide.Short },
        };
        BacktestConditionTree fromV1 = BacktestConditionTreeDtoMapper.ResolveTree(Config(BacktestConfigurationDto.CurrentSchemaVersion, entries), 500, 8, 64);

        BacktestConfigurationDto v2 = V2(BacktestConditionTreeDtoMapper.ToDto(fromV1));
        await AtomicJsonFile.SaveAsync(_tempFilePath, v2, MakeOptions());
        BacktestConfigurationDto? restored = await AtomicJsonFile.LoadAsync<BacktestConfigurationDto?>(_tempFilePath, MakeOptions());
        BacktestConditionTree fromV2 = BacktestConditionTreeDtoMapper.ResolveTree(restored!, 500, 8, 64);

        Assert.Equal(Dump(BacktestConditionTreeDtoMapper.ToDto(fromV1)), Dump(BacktestConditionTreeDtoMapper.ToDto(fromV2)));
        string behavior = Behavior(fromV1);
        Assert.Equal(behavior, Behavior(fromV2));
        Assert.Contains("LongEntry", behavior);
    }

    [Fact]
    public void V1_LegacyFile_IsNeverRejectedByTheTreeLimits()
    {
        // Alternating connectors nest one level per change: deeper than any sensible limit, but a v1 file predates the limits.
        BacktestConditionEntryDto[] entries = Enumerable.Range(0, 20)
            .Select(i => new BacktestConditionEntryDto
            {
                Left = SideDto(),
                RightNumericValue = i,
                Role = BacktestConditionRole.EntryOnly,
                LogicalOperator = i % 2 == 0 ? LogicalOperator.And : LogicalOperator.Or,
            })
            .ToArray();

        BacktestConfigurationLoadResult result = Validate(Config(BacktestConfigurationDto.CurrentSchemaVersion, entries), depth: 2, nodes: 2);

        Assert.Equal(BacktestConfigurationLoadStatus.Loaded, result.Status);
    }

    [Fact]
    public void V1_WithAConditionTree_IsAnError()
    {
        BacktestConfigurationLoadResult result = Validate(Config(BacktestConfigurationDto.CurrentSchemaVersion, tree: SampleTree()));

        Assert.Equal(BacktestConfigurationLoadStatus.Error, result.Status);
        Assert.Contains("ConditionTree is not allowed", result.ErrorMessage);
    }

    // ---- version 2 rules --------------------------------------------------------------------------------------------------

    [Fact]
    public void V2_WithoutATree_IsAnError()
    {
        BacktestConfigurationLoadResult result = Validate(Config(BacktestConfigurationDto.ConditionTreeSchemaVersion));

        Assert.Equal(BacktestConfigurationLoadStatus.Error, result.Status);
        Assert.Contains("ConditionTree is required", result.ErrorMessage);
    }

    [Fact]
    public void V2_WithConditionEntries_IsAnError_SoThereIsOneSourceOfTruth()
    {
        BacktestConfigurationDto dto = Config(BacktestConfigurationDto.ConditionTreeSchemaVersion, new[] { EntryDto() }, SampleTree());

        BacktestConfigurationLoadResult result = Validate(dto);

        Assert.Equal(BacktestConfigurationLoadStatus.Error, result.Status);
        Assert.Contains("ConditionEntries must be empty", result.ErrorMessage);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(-1)]
    public void UnknownSchemaVersion_IsAnErrorNamingBothSupportedVersions(int version)
    {
        BacktestConfigurationLoadResult result = Validate(Config(version));

        Assert.Equal(BacktestConfigurationLoadStatus.Error, result.Status);
        Assert.Contains("expected 1 or 2", result.ErrorMessage);
    }

    [Fact]
    public void V2_EmptyTree_IsValid_AndResolvesToInactiveRoots()
    {
        BacktestConfigurationDto dto = V2(new BacktestConditionTreeDto());

        Assert.Equal(BacktestConfigurationLoadStatus.Loaded, Validate(dto).Status);
        BacktestConditionTree tree = BacktestConditionTreeDtoMapper.ResolveTree(dto, 500, 8, 64);
        Assert.False(tree.EntryLong.HasLeaf);
    }

    // ---- bounds (never clamped) -------------------------------------------------------------------------------------------

    [Fact]
    public void V2_DepthAtTheLimitLoads_OneAboveIsAnError()
    {
        static BacktestConditionNodeDto Chain(int depth)
        {
            BacktestConditionNodeDto node = GroupNode(LogicalOperator.And, LeafNode());
            for (int level = 1; level < depth; level++) node = GroupNode(LogicalOperator.Or, node);
            return node;
        }

        Assert.Equal(BacktestConfigurationLoadStatus.Loaded, Validate(V2(new BacktestConditionTreeDto { EntryLong = Chain(4) }), depth: 4).Status);

        BacktestConfigurationLoadResult above = Validate(V2(new BacktestConditionTreeDto { EntryLong = Chain(5) }), depth: 4);
        Assert.Equal(BacktestConfigurationLoadStatus.Error, above.Status);
        Assert.Contains("Backtest:MaxConditionTreeDepth", above.ErrorMessage);
    }

    [Fact]
    public void V2_NodeCountAtTheLimitLoads_OneAboveIsAnError()
    {
        BacktestConditionNodeDto Fan(int leaves) => GroupNode(LogicalOperator.Or, Enumerable.Range(0, leaves).Select(_ => LeafNode()).ToArray());

        Assert.Equal(BacktestConfigurationLoadStatus.Loaded, Validate(V2(new BacktestConditionTreeDto { EntryLong = Fan(9) }), nodes: 10).Status);

        BacktestConfigurationLoadResult above = Validate(V2(new BacktestConditionTreeDto { EntryLong = Fan(10) }), nodes: 10);
        Assert.Equal(BacktestConfigurationLoadStatus.Error, above.Status);
        Assert.Contains("Backtest:MaxConditionTreeNodes", above.ErrorMessage);
    }

    // ---- malformed shapes -------------------------------------------------------------------------------------------------

    [Fact]
    public void V2_MalformedNodes_AreLoadErrors()
    {
        var cases = new (string Name, BacktestConditionTreeDto Tree, string Expected)[]
        {
            ("leaf with children", new BacktestConditionTreeDto { EntryLong = GroupNode(LogicalOperator.And, new BacktestConditionNodeDto { Kind = BacktestConditionNodeKind.Leaf, Comparison = EntryDto(), Children = new() { LeafNode() } }) }, "must not have Children"),
            ("leaf without comparison", new BacktestConditionTreeDto { EntryLong = GroupNode(LogicalOperator.And, new BacktestConditionNodeDto { Kind = BacktestConditionNodeKind.Leaf }) }, "requires a Comparison"),
            ("group with comparison", new BacktestConditionTreeDto { EntryLong = new BacktestConditionNodeDto { Kind = BacktestConditionNodeKind.Group, Comparison = EntryDto() } }, "must not carry a Comparison"),
            ("root is a leaf", new BacktestConditionTreeDto { EntryLong = LeafNode() }, "root must be a Group"),
            ("undefined kind", new BacktestConditionTreeDto { EntryLong = GroupNode(LogicalOperator.And, new BacktestConditionNodeDto { Kind = (BacktestConditionNodeKind)9 }) }, "Kind"),
            ("undefined operator", new BacktestConditionTreeDto { EntryLong = new BacktestConditionNodeDto { Operator = (LogicalOperator)9, Children = new() { LeafNode() } } }, "operator is undefined"),
            ("empty nested group", new BacktestConditionTreeDto { EntryLong = GroupNode(LogicalOperator.And, LeafNode(), GroupNode(LogicalOperator.Or)) }, "at least one condition"),
            ("leaf carrying a role", new BacktestConditionTreeDto { EntryLong = GroupNode(LogicalOperator.And, new BacktestConditionNodeDto { Kind = BacktestConditionNodeKind.Leaf, Comparison = new BacktestConditionEntryDto { Left = SideDto(), Role = BacktestConditionRole.Reversal } }) }, "must not carry Role"),
            ("negative offset", new BacktestConditionTreeDto { ExitLong = GroupNode(LogicalOperator.And, LeafNode(offset: -1)) }, "Offset"),
            ("offset above the limit", new BacktestConditionTreeDto { ExitLong = GroupNode(LogicalOperator.And, LeafNode(offset: BacktestConfigurationValidation.DefaultMaxConditionOffset + 1)) }, "Offset"),
        };

        foreach (var (name, tree, expected) in cases)
        {
            BacktestConfigurationLoadResult result = Validate(V2(tree));
            Assert.True(result.Status == BacktestConfigurationLoadStatus.Error, $"{name}: expected an error");
            Assert.True(result.ErrorMessage!.Contains(expected, StringComparison.OrdinalIgnoreCase), $"{name}: message was '{result.ErrorMessage}'");
        }
    }

    [Fact]
    public void V2_NullRootOrNullChild_IsALoadError_NotACrash()
    {
        var nullRoot = new BacktestConditionTreeDto { EntryLong = null! };
        var nullChild = new BacktestConditionTreeDto { EntryLong = new BacktestConditionNodeDto { Children = new() { null! } } };
        var nullChildren = new BacktestConditionTreeDto { EntryLong = new BacktestConditionNodeDto { Children = null! } };

        foreach (BacktestConditionTreeDto tree in new[] { nullRoot, nullChild, nullChildren })
        {
            Assert.Equal(BacktestConfigurationLoadStatus.Error, Validate(V2(tree)).Status);
        }
    }

    [Fact]
    public async Task V2_JsonNestedBeyondTheReaderLimit_FailsToLoadInsteadOfOverflowing()
    {
        BacktestConditionNodeDto node = GroupNode(LogicalOperator.And, LeafNode());
        for (int level = 0; level < 80; level++) node = GroupNode(LogicalOperator.Or, node);
        await AtomicJsonFile.SaveAsync(_tempFilePath, V2(new BacktestConditionTreeDto { EntryLong = node }), new JsonSerializerOptions(MakeOptions()) { MaxDepth = 1000 });

        await Assert.ThrowsAsync<JsonException>(async () => await AtomicJsonFile.LoadAsync<BacktestConfigurationDto?>(_tempFilePath, MakeOptions()));
    }

    [Fact]
    public void ExistingV1Validation_MessagesAreUnchanged()
    {
        var negativeOffset = new[] { new BacktestConditionEntryDto { Left = SideDto(offset: -1) } };

        BacktestConfigurationLoadResult result = Validate(Config(BacktestConfigurationDto.CurrentSchemaVersion, negativeOffset));

        Assert.Equal(BacktestConfigurationLoadStatus.Error, result.Status);
        Assert.Contains("ConditionEntries[0].Left.Offset", result.ErrorMessage);
    }

    // ---- migrator: same-operator runs are one group -----------------------------------------------------------------------

    [Fact]
    public void Migrator_ChangeOfOperatorNestsTheRunningResult_AsTheLegacyLeftFoldDoes()
    {
        // A AND B OR C AND D  ==  (((A AND B) OR C) AND D)
        BacktestConditionEntry E(decimal v, LogicalOperator connector) => new()
        {
            Left = new BacktestConditionSide { IndicatorType = IndicatorType.SMA },
            RightNumericValue = v,
            Role = BacktestConditionRole.EntryOnly,
            LogicalOperator = connector,
        };

        BacktestConditionTree tree = BacktestConditionTreeMigrator.Migrate(new[]
        {
            E(1, LogicalOperator.And), E(2, LogicalOperator.Or), E(3, LogicalOperator.And), E(4, LogicalOperator.And),
        });

        Assert.Equal("And[Or[And[L1,L2],L3],L4]", Shape(tree.EntryLong));
    }

    private static string Shape(IBacktestConditionNode node) => node switch
    {
        BacktestConditionLeaf leaf => FormattableString.Invariant($"L{leaf.Comparison.RightNumericValue}"),
        BacktestConditionGroup group => $"{group.Operator}[{string.Join(",", group.Children.Select(Shape))}]",
        _ => "?",
    };
}
