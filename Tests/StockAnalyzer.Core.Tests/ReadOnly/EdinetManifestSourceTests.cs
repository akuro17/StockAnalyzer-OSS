#nullable enable
using System;
using System.IO;
using System.Text;
using StockAnalyzer.Core.ReadOnly.SharedData;
using Xunit;

namespace StockAnalyzer.Core.Tests.ReadOnly;

public sealed class EdinetManifestSourceTests : IDisposable
{
    private readonly string _tempRoot;

    public EdinetManifestSourceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sa_edinet_manifest_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_tempRoot, "02_edinet"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ListFilings_Item1_Correction130Precedes120AndNullPathReturnsArtifactNotReady()
    {
        var manifestPath = Path.Combine(_tempRoot, "02_edinet", "edinet-constituent-manifest.jsonl");
        var lines = new[]
        {
            "{\"code\":\"7203\",\"docID\":\"S100A001\",\"docTypeCode\":\"120\",\"filedDate\":\"2026-06-20\",\"periodStart\":\"2025-04-01\",\"periodEnd\":\"2026-03-31\",\"filerName\":\"Toyota\",\"path\":\"raw_constituent_20261212/7203_2026-03-31_S100A001_120-annual-csv.zip\",\"as_of\":\"2026-12-12\",\"source\":\"edinet_constituent\",\"schema_version\":\"1.0.0\"}",
            "{\"code\":\"7203\",\"docID\":\"S100A002\",\"docTypeCode\":\"130\",\"filedDate\":\"2026-07-05\",\"periodStart\":\"2025-04-01\",\"periodEnd\":\"2026-03-31\",\"filerName\":\"Toyota\",\"path\":null,\"as_of\":\"2026-12-12\",\"source\":\"edinet_constituent\",\"schema_version\":\"1.0.0\"}",
            "{invalid json line"
        };
        File.WriteAllLines(manifestPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var source = new EdinetManifestSource(new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot }));
        var result = source.ListFilings(new EdinetFilingsQuery(Symbol: "7203.T", Bundle: "constituent"));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.TotalCount);
        Assert.Equal(1, result.SkippedInvalidLines);
        Assert.Equal("130", result.Filings[0].DocTypeCode);
        Assert.False(result.Filings[0].FileAvailable);
        Assert.Equal("120", result.Filings[1].DocTypeCode);
        Assert.True(result.Filings[1].FileAvailable);

        var artifact = EdinetManifestSource.ResolveArtifactPath(result.Filings[0]);
        Assert.False(artifact.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.ArtifactNotReady, artifact.ErrorCode);
    }

    [Fact]
    public void ListFilings_Item2_Interim160AndFreshnessDelayDaysComputedCorrectly()
    {
        var interimPath = Path.Combine(_tempRoot, "02_edinet", "edinet-interim-manifest.jsonl");
        var line = "{\"code\":\"6758\",\"docID\":\"S100B001\",\"docTypeCode\":\"160\",\"filedDate\":\"2026-11-14\",\"periodStart\":\"2026-04-01\",\"periodEnd\":\"2026-09-30\",\"filerName\":\"Sony\",\"path\":\"raw_latest_all/6758_160.zip\",\"as_of\":\"2026-12-12\",\"source\":\"edinet_interim\",\"schema_version\":\"1.0.0\"}";
        File.WriteAllText(interimPath, line + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var source = new EdinetManifestSource(new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot }));
        var result = source.ListFilings(new EdinetFilingsQuery(
            Symbol: "67580",
            Bundle: "interim",
            DocTypeCode: "160",
            JQuantsMaxDisclosedDate: "2026-09-17",
            ReferenceJstDate: new DateOnly(2026, 12, 12)));

        Assert.True(result.IsSuccess);
        Assert.Single(result.Filings);
        Assert.Equal("6758-T", result.Filings[0].CanonicalSymbol);
        Assert.Equal("2026-09-17", result.Freshness.MaxDisclosedDate);
        Assert.Equal(86, result.Freshness.DataDelayDays);
        Assert.Equal(EdinetManifestSource.DefaultFreshnessPolicy, result.Freshness.FreshnessPolicy);
    }

    [Fact]
    public void ListFilings_AbolishedDocType140OrInvalidLimit_ReturnsInvalidArgument()
    {
        var source = new EdinetManifestSource(new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot }));

        var doc140 = source.ListFilings(new EdinetFilingsQuery(DocTypeCode: "140"));
        Assert.False(doc140.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.InvalidArgument, doc140.ErrorCode);

        var badLimit = source.ListFilings(new EdinetFilingsQuery(Limit: 501));
        Assert.False(badLimit.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.InvalidArgument, badLimit.ErrorCode);
    }
}
