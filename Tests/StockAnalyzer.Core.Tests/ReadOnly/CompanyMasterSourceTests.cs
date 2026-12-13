#nullable enable
using System;
using System.IO;
using System.Text;
using StockAnalyzer.Core.ReadOnly.SharedData;
using Xunit;

namespace StockAnalyzer.Core.Tests.ReadOnly;

public sealed class CompanyMasterSourceTests : IDisposable
{
    private readonly string _tempRoot;

    public CompanyMasterSourceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "sa_company_master_test_" + Guid.NewGuid().ToString("N"));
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
    public void Query_AndFiltersAndNullListingDates_WorkAsSpecified()
    {
        var csvPath = Path.Combine(_tempRoot, "04_jpx-and-other", "company-master.csv");
        var lines = new[]
        {
            "code,name,market,sector33,sector17,scale,is_stock,registered,fiscal_month,edinet_code,accounting_standard,consolidated_flag,listing_date,delisting_date,as_of,source,schema_version",
            "7203,Toyota,Prime,Transport,Auto,Core30,true,true,3,E02144,IFRS,Consolidated,,,2026-12-12,company_master_local_merge,1.0.0",
            "1306,TOPIX ETF,ETF,,,,false,false,,null,,,null,null,2026-12-12,company_master_local_merge,1.0.0"
        };
        File.WriteAllLines(csvPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var source = new CompanyMasterSource(new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot }));

        var stockResult = source.Query(new CompanyMasterQuery(
            Market: "Prime",
            FiscalMonth: 3,
            AccountingStandard: "IFRS",
            IsStock: true));

        Assert.True(stockResult.IsSuccess);
        Assert.Single(stockResult.Companies);
        Assert.Equal("7203-T", stockResult.Companies[0].CanonicalSymbol);
        Assert.Null(stockResult.Companies[0].ListingDate);
        Assert.Null(stockResult.Companies[0].DelistingDate);
        Assert.Equal(CompanyMasterSource.DefaultDataSourceNote, stockResult.DataSourceNote);

        // Unregistered ETF: missing columns remain null, never 0
        var etfResult = source.Query(new CompanyMasterQuery(Symbol: "1306"));
        Assert.True(etfResult.IsSuccess);
        Assert.Single(etfResult.Companies);
        Assert.False(etfResult.Companies[0].IsStock);
        Assert.Null(etfResult.Companies[0].FiscalMonth);
        Assert.Null(etfResult.Companies[0].EdinetCode);
        Assert.Null(etfResult.Companies[0].Sector33);
    }

    [Fact]
    public void Query_InvalidFiscalMonthOrLimit_ReturnsInvalidArgument()
    {
        var source = new CompanyMasterSource(new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = _tempRoot }));

        var badMonth = source.Query(new CompanyMasterQuery(FiscalMonth: 0));
        Assert.False(badMonth.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.InvalidArgument, badMonth.ErrorCode);

        var badLimit = source.Query(new CompanyMasterQuery(Limit: 501));
        Assert.False(badLimit.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.InvalidArgument, badLimit.ErrorCode);
    }
}
