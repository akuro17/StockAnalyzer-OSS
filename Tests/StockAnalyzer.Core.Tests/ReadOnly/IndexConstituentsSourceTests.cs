#nullable enable
using System;
using System.IO;
using System.Text;
using StockAnalyzer.Core.ReadOnly.SharedData;
using Xunit;

namespace StockAnalyzer.Core.Tests.ReadOnly;

public sealed class IndexConstituentsSourceTests : IDisposable
{
    private readonly string _tempRoot;

    public IndexConstituentsSourceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sa_index_constituents_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "04_jpx-and-other"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ListConstituents_WhenWeightIsNull_SucceedsForListAndBlocksWeightedCalculation()
    {
        var csvPath = Path.Combine(_tempRoot, "04_jpx-and-other", "constituents-snapshot.csv");
        var lines = new[]
        {
            "index_or_etf_code,constituent_code,weight,as_of,source,schema_version",
            "topix500,7203,,2026-12-11,index-constituents.json,1.0.0",
            "topix500,6758,null,2026-12-11,index-constituents.json,1.0.0",
            "sp500,AAPL,0.065,2026-12-11,index-constituents.json,1.0.0"
        };
        File.WriteAllLines(csvPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var source = new IndexConstituentsSource(new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot }));
        var result = source.ListConstituents(new IndexConstituentsQuery("topix500"));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Count);
        Assert.False(result.WeightAvailable);
        Assert.Equal("7203-T", result.Constituents[0].CanonicalSymbol);
        Assert.Null(result.Constituents[0].Weight);
        Assert.Null(result.Constituents[1].Weight);

        var guard = IndexConstituentsSource.EnsureWeightAvailableForWeightedCalculation(result);
        Assert.False(guard.IsAllowed);
        Assert.Equal(SharedDataErrorCodes.WeightDataUnavailable, guard.ErrorCode);
    }

    [Fact]
    public void ListConstituents_WhenAllWeightsPresent_AllowsWeightedCalculation()
    {
        var csvPath = Path.Combine(_tempRoot, "04_jpx-and-other", "constituents-snapshot.csv");
        var lines = new[]
        {
            "index_or_etf_code,constituent_code,weight,as_of,source,schema_version",
            "sp500,AAPL,0.065,2026-12-11,index-constituents.json,1.0.0",
            "sp500,MSFT,0.060,2026-12-11,index-constituents.json,1.0.0"
        };
        File.WriteAllLines(csvPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var source = new IndexConstituentsSource(new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot }));
        var result = source.ListConstituents(new IndexConstituentsQuery("sp500"));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Count);
        Assert.True(result.WeightAvailable);
        Assert.Equal(0.065m, result.Constituents[0].Weight);

        var guard = IndexConstituentsSource.EnsureWeightAvailableForWeightedCalculation(result);
        Assert.True(guard.IsAllowed);
    }

    [Fact]
    public void ListConstituents_WhenIndexCodeEmpty_ReturnsInvalidArgument()
    {
        var source = new IndexConstituentsSource(new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot }));
        var result = source.ListConstituents(new IndexConstituentsQuery("   "));

        Assert.False(result.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.InvalidArgument, result.ErrorCode);
    }
}
