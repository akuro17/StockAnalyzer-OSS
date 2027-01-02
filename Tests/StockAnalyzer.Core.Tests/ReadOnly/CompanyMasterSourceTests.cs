#nullable enable
using System;
using System.IO;
using System.Linq;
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

    // Real process, no nested build, no live MCP or deployed root. Existing reader checks below
    // use the same synthetic bytes rather than a second implementation of the candidate.
    private const string CompanyHeader = "code,name,market,is_stock,registered,fiscal_month,schema_version";
    private const string CompanyRow = "7203,Toyota,Prime,true,0,3,1.0.0";
    private const string IndexHeader = "index_or_etf_code,constituent_code,weight,as_of,schema_version";
    private const string IndexRow = "N225,72030,-0.125,,1.0.0";
    private const string Filing = "{\"code\":\"7203\",\"docID\":\"A\",\"docTypeCode\":\"120\",\"filedDate\":\"2026-01-01\",\"periodStart\":\"2025\",\"periodEnd\":\"2026\",\"filerName\":\"x\",\"schema_version\":\"1.0.0\"}";

    private (int Exit, System.Text.Json.JsonElement Json) Audit(string company, string? index=null,
        string? edinet=null, string? interim=null, bool producerGap=false, string keys="within-file-s1",
        bool restoreTime=false, bool omitCompany=false, bool emptyRoute=false, string outputBytes="50000", string readBytes="1000000", string maxMs="8000")
    {
        const string token="0000000000000000000000000000000000000000000000000000000000000000";
        var contents=new[] {
            (CompanyMasterSource.RelativePath, "company", company),
            (IndexConstituentsSource.RelativePath, "index", index ?? IndexHeader+"\n"+IndexRow),
            (EdinetManifestSource.ConstituentManifestRelativePath,"constituent",edinet ?? Filing),
            (EdinetManifestSource.InterimManifestRelativePath,"interim",interim ?? Filing)};
        string snapshot=Path.Combine(_tempRoot,"snapshot");
        var items=new System.Collections.Generic.List<object>();
        var hashes=new System.Collections.Generic.List<string>();
        foreach(var (path,kind,s) in contents) {
            string file=Path.Combine(snapshot,path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            byte[] bytes=Encoding.UTF8.GetBytes(s);
            var sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            if(!(omitCompany && kind=="company")) {
                File.WriteAllBytes(file,bytes);
                if(restoreTime) File.SetLastWriteTimeUtc(file,new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc));
            }
            items.Add(new {Path=path,Kind=kind,Producer="fixture",Sha256=sha});hashes.Add(sha);
        }
        string manifest=Path.Combine(_tempRoot,"manifest.json");
        File.WriteAllText(manifest,System.Text.Json.JsonSerializer.Serialize(new {
            ConfigRoot="fixture-origin",EnvRoot="unused",ResolvedOrigin="fixture-origin",Deployment="fixture",
            InventoryReceipt=token,Complete=true,Artifacts=items,
            Producers=new[]{new{Id="fixture",Version="v1",ConfigSha256=token,FreshOutputSha256=hashes.ToArray(),KeyContract=keys}},
            Routes=(producerGap?new[]{"manual"}:new[]{"scheduled","manual","export","recovery","backfill"})
                .Select(n=>new{Name=n,ProducerIds=emptyRoute&&n=="backfill"?Array.Empty<string>():new[]{"fixture"},Receipt=token})}));
        string dll=RunnerDll();
        var psi=new System.Diagnostics.ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
        foreach(var arg in new[]{dll,"shared-data-audit","fixture",manifest,readBytes,"100",maxMs,outputBytes})psi.ArgumentList.Add(arg);
        using var process=System.Diagnostics.Process.Start(psi)!;
        var stdout=process.StandardOutput.ReadToEndAsync();
        if(!process.WaitForExit(12000)){process.Kill(entireProcessTree:true);throw new TimeoutException("Isolated audit timed out.");}
        string raw=stdout.GetAwaiter().GetResult();
        using var parsed=System.Text.Json.JsonDocument.Parse(raw);
        return (process.ExitCode,parsed.RootElement.Clone());
    }
    private static int SuccessExit => OperatingSystem.IsWindows()?0:2;
    private string RunnerDll() {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);
        while(dir!=null && !File.Exists(Path.Combine(dir.FullName,"TestRunner","TestRunner.csproj")))dir=dir.Parent;
        Assert.NotNull(dir);
        // Test outputs and developer runner are built in the same configuration.
        string configuration=new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        string dll=Path.Combine(dir!.FullName,"TestRunner","bin",configuration,"net8.0","TestRunner.dll");
        Assert.True(File.Exists(dll),"Build TestRunner in the same configuration before running the offline checks.");
        return dll;
    }

    private static System.Text.Json.JsonElement Item(System.Text.Json.JsonElement report,string kind)=>
        report.GetProperty("files").EnumerateArray().Single(f=>f.GetProperty("Kind").GetString()==kind);

    [Fact]
    public void Audit_RealGoodBadGoodSameSizeAndTime_DoesNotReuseOldAcceptance()
    {
        string data=CompanyHeader+"\n"+CompanyRow;
        var first=Audit(data,restoreTime:true);
        var bad=Audit(data.Replace("1.0.0","1.0.1"),restoreTime:true);
        var last=Audit(data,restoreTime:true);
        Assert.Equal((SuccessExit,1,SuccessExit),(first.Exit,bad.Exit,last.Exit));
        var digest=Item(first.Json,"company").GetProperty("Sha256").GetString();
        Assert.NotEqual(digest,Item(bad.Json,"company").GetProperty("Sha256").GetString());
        if(OperatingSystem.IsWindows()) {
            Assert.True(Item(bad.Json,"company").GetProperty("OldAccepted").GetBoolean());
            Assert.True(Item(bad.Json,"company").GetProperty("AdditionalRefusal").GetBoolean());
            Assert.Equal(1,bad.Json.GetProperty("additionalRefusals").GetInt32());
        } else Assert.Equal("PLATFORM_UNVERIFIED",Item(bad.Json,"company").GetProperty("OldComparison").GetString());
        Assert.Equal(digest,Item(last.Json,"company").GetProperty("Sha256").GetString());
        Assert.Equal("UNKNOWN",last.Json.GetProperty("production").GetString());
        Assert.False(last.Json.GetProperty("activation").GetBoolean());
        var resolver=new SharedDataPathResolver(new SharedDataOptions{SharedDataRoot=Path.Combine(_tempRoot,"snapshot")},_=>null);
        var reader=new CompanyMasterSource(resolver);
        Assert.Equal("7203-T",Assert.Single(reader.Query(new CompanyMasterQuery()).Companies).CanonicalSymbol);
        Assert.Empty(reader.Query(new CompanyMasterQuery(Symbol:"IBM")).Companies);
        Assert.Equal(-0.125m,Assert.Single(new IndexConstituentsSource(resolver)
            .ListConstituents(new IndexConstituentsQuery("N225")).Constituents).Weight);
    }

    [Theory]
    [InlineData("", "SHARED_DATA_INVALID_SCHEMA","EMPTY_ARTIFACT")]
    [InlineData(" \n\t","SHARED_DATA_INVALID_SCHEMA","EMPTY_ARTIFACT")]
    [InlineData(CompanyHeader,"SHARED_DATA_INVALID_SCHEMA","NO_DATA_ROWS")]
    [InlineData("code,name,market,is_stock,registered,fiscal_month,dummy\n"+CompanyRow,"SHARED_DATA_INVALID_SCHEMA","MISSING_HEADER")]
    [InlineData(CompanyHeader+",Schema_Version\n"+CompanyRow+",1.0.0","SHARED_DATA_INVALID_SCHEMA","INVALID_HEADER")]
    [InlineData(CompanyHeader+"\n7203,T,Prime,1,0,3,","SHARED_DATA_SCHEMA_VERSION_MISSING",null)]
    [InlineData(CompanyHeader+"\n7203,T,Prime,1,0,3,\" 1.0.0\"","SHARED_DATA_SCHEMA_VERSION_UNSUPPORTED",null)]
    [InlineData(CompanyHeader+"\n7203,T,Prime,yes,0,3,1.0.0","SHARED_DATA_INVALID_FIELD",null)]
    [InlineData(CompanyHeader+"\n7203,T,Prime,1,0,13,1.0.0","SHARED_DATA_INVALID_FIELD",null)]
    [InlineData(CompanyHeader+"\nbad/code,T,Prime,1,0,,1.1.0","SHARED_DATA_SCHEMA_VERSION_UNSUPPORTED",null)]
    [InlineData(CompanyHeader+"\nbad/code,T,Prime,1,0,,1.0.0",null,"INVALID_SYMBOL_ONLY")]
    public void Audit_Company_StrictBeforeFilter(string content,string? primary,string? detail)
    {
        var result=Audit(content); Assert.Equal(primary==null?SuccessExit:1,result.Exit);
        var v=Item(result.Json,"company");
        Assert.Equal(primary,v.GetProperty("Primary").GetString()); Assert.Equal(detail,v.GetProperty("Detail").GetString());
    }

    [Fact]
    public void Audit_ProvenViolationBeatsCoverageGap_DuplicateIncludesFirstAndCapsSamples()
    {
        string rows=string.Join("\n",Enumerable.Range(0,23).Select(i=>CompanyRow.Replace("7203,",i%2==0?"72030,":"7203.T,")));
        var run=Audit(CompanyHeader+"\n"+rows,producerGap:true);
        var v=Item(run.Json,"company");
        Assert.Equal("FAIL",run.Json.GetProperty("inventory").GetString());
        Assert.Contains("ROUTE_COVERAGE",run.Json.GetProperty("unknown").EnumerateArray().Select(x=>x.GetString()));
        Assert.Equal(23,v.GetProperty("Issues").GetProperty("SHARED_DATA_DUPLICATE_KEY").GetInt64());
        Assert.Equal(Enumerable.Range(1,20),v.GetProperty("First").EnumerateArray().Select(x=>x.GetInt32()));
        Assert.Equal(3,v.GetProperty("Omitted").GetInt64());
        var absent=Audit(CompanyHeader+"\n"+CompanyRow,keys:"multiple-snapshots");
        Assert.Equal("UNKNOWN",absent.Json.GetProperty("inventory").GetString());
    }

    [Theory]
    [InlineData("123","SHARED_DATA_INVALID_TYPE")]
    [InlineData("null","SHARED_DATA_SCHEMA_VERSION_MISSING")]
    [InlineData("\" 1.0.0\"","SHARED_DATA_SCHEMA_VERSION_UNSUPPORTED")]
    [InlineData("\"1.0.0\",\"schema_version\":\"1.0.0\"","SHARED_DATA_INVALID_TYPE")]
    [InlineData("null,\"schema_version\":\"1.0.0\"","SHARED_DATA_INVALID_TYPE")]
    [InlineData("\"\",\"schema_version\":\"1.0.0\"","SHARED_DATA_INVALID_TYPE")]
    public void Audit_Edinet_SyntaxSkipAndParsedViolationAreSeparate(string value,string code)
    {
        string bad=Filing.Replace("\"schema_version\":\"1.0.0\"","\"schema_version\":"+value);
        var result=Audit(CompanyHeader+"\n"+CompanyRow,interim:"{\n"+bad);
        var v=Item(result.Json,"interim");
        Assert.Equal(1,result.Exit);Assert.Equal(code,v.GetProperty("Primary").GetString());
        Assert.Equal(1,v.GetProperty("SyntaxSkipped").GetInt64());Assert.Equal(2,v.GetProperty("Rows").GetInt64());
        Assert.Null(Item(result.Json,"constituent").GetProperty("Primary").GetString());
    }

    [Fact]
    public void Audit_DistinctFilingsPreservePaging_IndexTupleAndWeightBoundaries()
    {
        string a=CompanyHeader+"\n"+CompanyRow;
        string index=IndexHeader+"\n"+IndexRow+"\nN225,7203,,2026-01-01,1.0.0";
        var result=Audit(a,index,Filing+"\n"+Filing.Replace("\"A\"","\"B\""),"{");
        Assert.Equal(SuccessExit,result.Exit);Assert.Equal(1,Item(result.Json,"interim").GetProperty("SyntaxSkipped").GetInt64());
        var resolver=new SharedDataPathResolver(new SharedDataOptions{SharedDataRoot=Path.Combine(_tempRoot,"snapshot")},_=>null);
        var page=new EdinetManifestSource(resolver).ListFilings(new EdinetFilingsQuery(Bundle:"constituent",Limit:1,Offset:1));
        Assert.Equal(2,page.TotalCount);Assert.Equal("B",Assert.Single(page.Filings).DocId);
        var bad=Audit(a,index+"\nN225,7203,999999999999999999999999999999999999999999,2026,1.0.0");
        Assert.Equal("SHARED_DATA_INVALID_FIELD",Item(bad.Json,"index").GetProperty("Primary").GetString());
    }

    [Fact]
    public void Audit_MissingArtifactIsNotAnEmptyFile()
    {
        var result=Audit("",omitCompany:true);
        Assert.Equal("UNKNOWN",result.Json.GetProperty("inventory").GetString());
        Assert.Equal(SharedDataErrorCodes.SharedDataFileNotFound,Item(result.Json,"company").GetProperty("Detail").GetString());
    }


    [Fact]
    public void Audit_EmptyRouteAndUnknownKeyRemainUnknownWhileConfirmedViolationFails()
    {
        string valid=CompanyHeader+"\n"+CompanyRow;
        Assert.Equal("UNKNOWN",Audit(valid,emptyRoute:true).Json.GetProperty("inventory").GetString());
        var duplicates=Audit(valid+"\n"+CompanyRow,keys:"multiple-snapshots");
        Assert.Equal(2,duplicates.Exit);
        var row=Item(duplicates.Json,"company");
        Assert.Equal(2,row.GetProperty("DuplicateCandidates").GetInt64());
        Assert.False(row.GetProperty("KeyConfirmed").GetBoolean());
        Assert.Null(row.GetProperty("Primary").GetString());
        var invalid=Audit(valid.Replace("1.0.0","1.0.1")+"\n"+CompanyRow+"\n"+CompanyRow,keys:"multiple-snapshots");
        Assert.Equal(1,invalid.Exit);
        Assert.Equal("SHARED_DATA_SCHEMA_VERSION_UNSUPPORTED",Item(invalid.Json,"company").GetProperty("Primary").GetString());
    }
    [Fact]
    public void Audit_IndexLiteralNullAndEmptyAreDistinct_SchemaCsvKeepsScanningAfterMalformed()
    {
        var ok=Audit(CompanyHeader+"\n"+CompanyRow,
            IndexHeader+"\n"+IndexRow+"\nN225,7203,,null,1.0.0");
        Assert.Equal(SuccessExit,ok.Exit);
        Assert.Equal(0,Item(ok.Json,"index").GetProperty("DuplicateCandidates").GetInt64());
        var bad=Audit(CompanyHeader+"\n7203,\"bad\"x,Prime,1,0,3,1.0.0\n7203,T,Prime,1,0,3,1.0.1\n"+CompanyRow);
        var report=Item(bad.Json,"company");
        Assert.Equal(1,bad.Exit);
        Assert.Equal(3,report.GetProperty("Rows").GetInt64());
        Assert.Equal(1,report.GetProperty("Issues").GetProperty("SHARED_DATA_INVALID_TYPE").GetInt64());
        Assert.Equal(1,report.GetProperty("Issues").GetProperty("SHARED_DATA_SCHEMA_VERSION_UNSUPPORTED").GetInt64());
    }
    [Fact]
    public void Audit_Utf8BomMatchesCurrentReaders()
    {
        var v=Audit("\uFEFF"+CompanyHeader+"\n"+CompanyRow,"\uFEFF"+IndexHeader+"\n"+IndexRow,"\uFEFF"+Filing);
        Assert.Equal(SuccessExit,v.Exit);
        foreach(string kind in new[]{"company","index","constituent"}) {
            var file=Item(v.Json,kind);
            Assert.Equal(1,file.GetProperty("Rows").GetInt64());
            if(OperatingSystem.IsWindows()) {
                Assert.True(file.GetProperty("OldAccepted").GetBoolean());
                Assert.Equal(1,file.GetProperty("OldQueryCount").GetInt64());
            } else Assert.Equal("PLATFORM_UNVERIFIED",file.GetProperty("OldComparison").GetString());
            Assert.Equal(0,file.GetProperty("SyntaxSkipped").GetInt64());
        }
    }
    [Fact]
    public void Audit_ByteAndOutputBudgetsNeverPublishPartialSuccess()
    {
        string seed=CompanyHeader+"\n"+CompanyRow;
        var limited=Audit(seed,outputBytes:"128");
        Assert.Equal(2,limited.Exit);
        Assert.Equal("OUTPUT_BUDGET",limited.Json.GetProperty("reason").GetString());
        Assert.False(limited.Json.TryGetProperty("files",out _));
        var truncated=Audit(seed,readBytes:"1");
        Assert.Equal(2,truncated.Exit);
        Assert.Equal("BYTE_BUDGET",truncated.Json.GetProperty("reason").GetString());
        var timed=Audit(seed,maxMs:"1");
        Assert.Equal(2,timed.Exit);Assert.Equal("TIME_BUDGET",timed.Json.GetProperty("reason").GetString());
        Assert.False(timed.Json.TryGetProperty("files",out _));
    }

    [Fact]
    public void Audit_OwnedOldReaderWaitingForInput_TimesOutWithoutPartialResult()
    {
        var baseline=Audit(CompanyHeader+"\n"+CompanyRow);
        if(!OperatingSystem.IsWindows()) {
            Assert.Equal(2,baseline.Exit);
            Assert.Equal("PLATFORM_UNVERIFIED",Item(baseline.Json,"index").GetProperty("OldComparison").GetString());
            return;
        }
        Assert.Equal(0,baseline.Exit);
        string manifest=Path.Combine(_tempRoot,"manifest.json");
        string snapshot=Path.Combine(_tempRoot,"snapshot",IndexConstituentsSource.RelativePath);
        byte[] bytes=File.ReadAllBytes(snapshot);
        string sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        string dll=RunnerDll();
        var psi=new System.Diagnostics.ProcessStartInfo("dotnet") {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        foreach(var arg in new[]{dll,"shared-data-audit","__old-probe",manifest,"index",bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture),sha})psi.ArgumentList.Add(arg);
        using var child=System.Diagnostics.Process.Start(psi)!;
        try {
            // The real owned probe waits for its private query. Exercise the watchdog.
            var audit=System.Reflection.Assembly.LoadFrom(dll).GetType("StockAnalyzer.Tests.Top7SharedDataAudit",true)!;
            const System.Reflection.BindingFlags members=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static;
            var budgetType=audit.GetNestedType("Budget",System.Reflection.BindingFlags.NonPublic)!;
            var budget=Activator.CreateInstance(budgetType,System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance,null,new object[]{1000000L,100,200L},null)!;
            var exception=Assert.Throws<System.Reflection.TargetInvocationException>(()=>audit.GetMethod("WaitOwnedProbe",members)!.Invoke(null,new[]{child,budget}));
            Assert.Equal("TIME_BUDGET",Assert.IsType<InvalidDataException>(exception.InnerException).Message);
            Assert.True(child.HasExited);
            Assert.Empty(child.StandardOutput.ReadToEnd());
        } finally {
            if(!child.HasExited){child.Kill(entireProcessTree:true);child.WaitForExit(1000);}
        }
    }
}
