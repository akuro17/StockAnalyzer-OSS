using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// Characterization tests: they pin what <see cref="PortfolioManager"/>, <see cref="Transaction"/>, <see cref="Position"/> and <see cref="Portfolio"/> do today
/// in the places where the specification is silent, so that a later change is a conscious one and not a side effect. They are not a statement that the
/// behavior is the specified one.
/// <list type="bullet">
/// <item>Zero quantity. The Transaction constructor accepts it for every type (Deposit and Withdrawal need it) and the UI refuses to save a buy or sell with a
/// quantity of 0 or less. A Long of quantity 0 that would open a position is stopped by the Position invariant (quantity greater than 0), so the division by
/// the summed quantity in PortfolioManager is never reached with a zero total. The Transaction constructor was left alone on purpose: the loader turns any
/// exception into an empty portfolio (UserPortfolioRepository.LoadPortfolioAsync).</item>
/// <item>The default currency of the commission is JPY even when the price is in another currency. The production callers always pass the commission with its currency.</item>
/// <item>A negative JPY cash balance is refused by the Portfolio invariant when the portfolio is built; a foreign-currency balance is not checked.</item>
/// </list>
/// </summary>
public sealed class PortfolioManagerCharacterizationTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _trace;
    public PortfolioManagerCharacterizationTests(Xunit.Abstractions.ITestOutputHelper trace)=>_trace=trace;

    [Fact]
    public async System.Threading.Tasks.Task Top7OfflineAudit_CompleteIsolatedLedgers_UseActualReaderAndBothMethods()
    {
        var baseDir=new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        string configuration=baseDir.Parent!.Name;
        while(baseDir!=null && !System.IO.File.Exists(System.IO.Path.Combine(baseDir.FullName,"TestRunner","TestRunner.csproj")))baseDir=baseDir.Parent;
        Assert.NotNull(baseDir);
        string dll=System.IO.Path.Combine(baseDir.FullName,"TestRunner","bin",configuration,"net8.0","TestRunner.dll");
        Assert.True(System.IO.File.Exists(dll),"Build TestRunner before the E6 target.");
        if(!OperatingSystem.IsWindows()){
            var guardStart=new System.Diagnostics.ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
            foreach(var a in new[]{dll,"portfolio-order-audit","fixture","not-a-file","1","1","1","256"})guardStart.ArgumentList.Add(a);
            using var guard=System.Diagnostics.Process.Start(guardStart);
            Assert.NotNull(guard);
            var stdout=guard.StandardOutput.ReadToEndAsync();
            using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(5));
            try{await guard.WaitForExitAsync(timeout.Token);}finally{if(!guard.HasExited)guard.Kill(entireProcessTree:true);}
            Assert.Equal(2,guard.ExitCode);Assert.Contains("SNAPSHOT_LOCK_UNVERIFIED",await stdout);return;
        }
        string root=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"sa_e6_fixture_"+Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(root);
        try {
            var files=new List<object>();
            var t=new DateTimeOffset(2025,1,2,0,0,0,TimeSpan.Zero);
            static Guid G(int i)=>Guid.Parse($"00000000-0000-0000-0000-{i:D12}");
            Transaction New(int id,DateTimeOffset time,TransactionType type,decimal q=0m,decimal px=0m,decimal cash=0m,int? related=null)=>
                new(time,type,type is TransactionType.Deposit or TransactionType.Withdrawal?null:"TEST",q,px,cash,
                    notes:"private note should never be printed",id:G(id),relatedTransactionId:related.HasValue?G(related.Value):null);
            var sample=new Dictionary<string,Transaction[]>{
                ["empty"]=Array.Empty<Transaction>(),
                ["single"]=[New(1,t,TransactionType.Deposit,cash:100m)],
                ["prefix"]=[New(2,t,TransactionType.Deposit,cash:100000m),New(1,t.ToOffset(TimeSpan.FromHours(9)),TransactionType.Long,1m,80000m)],
                ["ambiguous"]=[New(2,t,TransactionType.Deposit,cash:100m),New(2,t,TransactionType.Deposit,cash:100m)],
                ["distinct"]=[New(2,t,TransactionType.Deposit,cash:100m),New(2,t.AddDays(1),TransactionType.Deposit,cash:100m)],
                ["exit"]=[New(1,t.AddDays(-1),TransactionType.Deposit,cash:1000m),New(3,t,TransactionType.Long,2m,10m),New(2,t,TransactionType.ExitLong,1m,15m)],
                ["withdraw"]=[New(2,t,TransactionType.Deposit,cash:100m),New(1,t,TransactionType.Withdrawal,cash:80m)],
                ["partial"]=[New(1,t.AddDays(-1),TransactionType.Deposit,cash:1000m),New(4,t,TransactionType.Long,2m,10m),New(3,t,TransactionType.Long,2m,20m),
                    New(5,t.AddDays(1),TransactionType.ExitLong,1m,30m),New(6,t.AddDays(2),TransactionType.ExitLong,1m,30m,related:3)],
                ["opposing"]=[New(1,t.AddDays(-1),TransactionType.Deposit,cash:1000m),New(4,t,TransactionType.Long,1m,10m),New(3,t,TransactionType.Long,1m,20m),
                    New(5,t.AddDays(1),TransactionType.ExitLong,1m,30m),New(7,t.AddDays(2),TransactionType.Deposit,cash:10m),
                    New(6,t.AddDays(2),TransactionType.Withdrawal,cash:10m),New(8,t.AddDays(3),TransactionType.ExitLong,1m,30m)]};
            async System.Threading.Tasks.Task SavePair(KeyValuePair<string,Transaction[]> pair){
                string dir=System.IO.Path.Combine(root,pair.Key);System.IO.Directory.CreateDirectory(dir);
                using(var db=new DuckDBConnectionManager()){
                    using var gate=await db.AcquireLockAsync("E6 fixture");
                    using var cmd=db.GetConnection().CreateCommand();
                    // Write only synthetic fixtures, without constructing a writable user repository.
                    string sqlLiteral(string s)=>s==null?"NULL":"'"+s.Replace("'","''")+"'";
                    string num(decimal d)=>d.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    string file(string n)=>sqlLiteral(System.IO.Path.Combine(dir,n));
                    cmd.CommandText="CREATE TABLE tx(ExecutedAt TIMESTAMP,Type INTEGER,Ticker VARCHAR,Quantity DECIMAL(18,4),PricePerUnit DECIMAL(18,4),CashAmount DECIMAL(18,4),Fee DECIMAL(18,4),Notes VARCHAR,TargetPrice DECIMAL(18,4),StopLoss DECIMAL(18,4),Id VARCHAR,RelatedTransactionId VARCHAR);";
                    cmd.ExecuteNonQuery();
                    foreach(var x in pair.Value){
                        cmd.CommandText=$"INSERT INTO tx VALUES ('{x.ExecutedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss}',{(int)x.Type},{sqlLiteral(x.Ticker)},{num(x.Quantity)},{num(x.PricePerUnit)},{num(x.CashAmount)},0,{sqlLiteral(x.Notes)},NULL,NULL,{sqlLiteral(x.Id.ToString())},{sqlLiteral(x.RelatedTransactionId?.ToString())})";
                        cmd.ExecuteNonQuery();
                    }
                    cmd.CommandText=$"COPY tx TO {file("transactions.parquet")} (FORMAT PARQUET);COPY (SELECT 0::DECIMAL(18,4) AS CashBalance) TO {file("cash.parquet")} (FORMAT PARQUET);COPY (SELECT ''::VARCHAR AS Ticker,1::DECIMAL(18,4) AS Quantity,1::DECIMAL(18,4) AS AverageCostPerUnit,false AS IsShort WHERE false) TO {file("positions.parquet")} (FORMAT PARQUET)";
                    cmd.ExecuteNonQuery();
                }
                var digest=new Dictionary<string,string>();foreach(var f in System.IO.Directory.EnumerateFiles(dir))
                    digest.Add(System.IO.Path.GetFileName(f),Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(f))));
                files.Add(new{Folder=pair.Key,LedgerId=pair.Key,Complete=true,TimeZone="UTC",CostMethod="FifoRemainingLots",OpeningCash=0m,Transactions=pair.Value.Length,Files=digest});
            }
            foreach(var pair in sample)await SavePair(pair);
            var manifest=new{Kind="fixture",OriginReceipt=new string('A',64),Complete=true,ReaderBuild=typeof(PortfolioManager).Module.ModuleVersionId,Ledgers=files};
            string path=System.IO.Path.Combine(root,"manifest.json");
            System.IO.File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(manifest));
            int calls=0;
            async System.Threading.Tasks.Task<System.Text.Json.JsonElement> Execute(string bytes="16000000",string work="100000",string[] directArgs=null,bool capture=false){
                var start=new System.Diagnostics.ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
                foreach(var a in new[]{dll,"portfolio-order-audit"}.Concat(directArgs??new[]{"fixture",path,bytes,work,"30","1048576"}))start.ArgumentList.Add(a);
                using var child=System.Diagnostics.Process.Start(start)!;
                try{
                    var stdout=child.StandardOutput.ReadToEndAsync();
                    using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(35));
                    await child.WaitForExitAsync(timeout.Token);
                    string raw=await stdout;
                    if(++calls==1 || capture) _trace.WriteLine(raw);
                    Assert.DoesNotContain(root,raw);Assert.DoesNotContain("private note",raw);
                    using var doc=System.Text.Json.JsonDocument.Parse(raw);
                    return doc.RootElement.Clone();
                }finally{if(!child.HasExited){child.Kill(entireProcessTree:true);child.WaitForExit(1000);}}
            }
            var result=await Execute();
            Assert.Equal("FAIL",result.GetProperty("verdict").GetString());
            Assert.Equal("COMPLETE",result.GetProperty("coverage").GetString());Assert.Equal("HOLD",result.GetProperty("activation").GetString());
            var ledgers=result.GetProperty("ledgers");
            Assert.Equal(9,ledgers.GetArrayLength());
            foreach(int i in new[]{0,1,4}){Assert.Equal("PASS",ledgers[i].GetProperty("verdict").GetString());Assert.Equal(2,ledgers[i].GetProperty("primaryActual").GetInt32());}
            var pre=ledgers[2];Assert.Equal(1,pre.GetProperty("localMidnightGroups").GetInt32());Assert.Equal(6,pre.GetProperty("primaryActual").GetInt32());
            foreach(int i in new[]{0,3}){
                var cmp=pre.GetProperty("comparisons");var before=cmp[i].GetProperty("metrics");var after=cmp[i+1].GetProperty("metrics");
                Assert.Equal(20000m,before.GetProperty("Final").GetProperty("Cash").GetProperty("JPY").GetDecimal());
                Assert.Equal(20000m,after.GetProperty("Final").GetProperty("Cash").GetProperty("JPY").GetDecimal());
                Assert.Equal(0m,before.GetProperty("Minimum").GetProperty("JPY").GetDecimal());
                Assert.Equal(-80000m,after.GetProperty("Minimum").GetProperty("JPY").GetDecimal());
                Assert.Equal(System.Text.Json.JsonValueKind.Null,after.GetProperty("FullError").ValueKind);
                Assert.True(cmp[i+1].GetProperty("worsenedMinimum").GetBoolean());
                Assert.True(ledgers[5].GetProperty("comparisons")[i+1].GetProperty("newError").GetBoolean());
                Assert.Equal("INSUFFICIENT_SHARES",ledgers[5].GetProperty("comparisons")[i+1].GetProperty("metrics").GetProperty("FullError").GetString());
                Assert.Equal("INSUFFICIENT_WITHDRAWAL",ledgers[6].GetProperty("comparisons")[i+1].GetProperty("metrics").GetProperty("FullError").GetString());
                var partial=ledgers[7].GetProperty("comparisons");
                var first=partial[i].GetProperty("metrics").GetProperty("Final");var second=partial[i+1].GetProperty("metrics").GetProperty("Final");
                Assert.Equal(30m,first.GetProperty("Realized").GetProperty("JPY").GetDecimal());Assert.Equal(20m,second.GetProperty("Realized").GetProperty("JPY").GetDecimal());
                Assert.Equal(15m,first.GetProperty("Positions").EnumerateObject().Single().Value.GetProperty("AverageCostPerUnit").GetDecimal());
                Assert.Equal(i==0?15m:10m,second.GetProperty("Positions").EnumerateObject().Single().Value.GetProperty("AverageCostPerUnit").GetDecimal());
            }
            Assert.True(ledgers[3].GetProperty("ties")[0].GetProperty("sameId").GetBoolean());
            Assert.Equal(8,ledgers[8].GetProperty("primaryActual").GetInt32()); // G=2, 2*(2+2)
            for(int i=0;i<8;i+=4){
                var cmp=ledgers[8].GetProperty("comparisons");
                Assert.Equal(30m,cmp[i].GetProperty("metrics").GetProperty("Final").GetProperty("Realized").GetProperty("JPY").GetDecimal());
                Assert.Equal(30m,cmp[i+1].GetProperty("metrics").GetProperty("Final").GetProperty("Realized").GetProperty("JPY").GetDecimal());
                Assert.NotEmpty(cmp[i+2].GetProperty("changedEndpoints").EnumerateArray());
                Assert.Empty(cmp[i+3].GetProperty("changedEndpoints").EnumerateArray());
            }
            // Direct invocation cannot pass a ledger path or bypass the parent using the former worker flag.
            var bypass=await Execute(directArgs:new[]{"--worker","fixture",path,"16000000","100000","30","1048576"},capture:true);
            Assert.StartsWith("USAGE:",bypass.GetProperty("reason").GetString());
            var invalidChannel=await Execute(directArgs:new[]{"__portfolio_audit_pipe","not-an-inherited-handle","1"},capture:true);
            Assert.Equal("UNKNOWN",invalidChannel.GetProperty("verdict").GetString());
            // Use the actual child path but deliberately never send a request: the dedicated child deadline
            // must terminate the owned blocked worker. No fake command or productive ledger is invoked.
            using(var pipe=new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out,System.IO.HandleInheritability.Inheritable)){
                var childStart=new System.Diagnostics.ProcessStartInfo("dotnet"){UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true};
                foreach(var a in new[]{dll,"portfolio-order-audit","__portfolio_audit_pipe",pipe.GetClientHandleAsString(),"1"})childStart.ArgumentList.Add(a);
                using var child=System.Diagnostics.Process.Start(childStart);
                Assert.NotNull(child);pipe.DisposeLocalCopyOfClientHandle();
                var timer=System.Diagnostics.Stopwatch.StartNew();
                try {
                    using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(8));await child.WaitForExitAsync(timeout.Token);
                    Assert.NotEqual(0,child.ExitCode);Assert.InRange(timer.ElapsedMilliseconds,800L,8000L);
                    _trace.WriteLine($"Blocked inherited-pipe worker exit={child.ExitCode}, elapsedMs={timer.ElapsedMilliseconds}");
                }finally{if(!child.HasExited){child.Kill(entireProcessTree:true);child.WaitForExit(1000);}}
            }
            var manifestBytes=new System.IO.FileInfo(path).Length;
            var tooSmall=await Execute(bytes:(3*manifestBytes-1).ToString(System.Globalization.CultureInfo.InvariantCulture),capture:true);
            Assert.Equal("INPUT_BUDGET",tooSmall.GetProperty("reason").GetString());
            var exact=await Execute(bytes:(3*manifestBytes).ToString(System.Globalization.CultureInfo.InvariantCulture),capture:true);
            Assert.Equal("UNKNOWN",exact.GetProperty("verdict").GetString());
            Assert.Equal("INPUT_BUDGET",exact.GetProperty("ledgers")[0].GetProperty("reason").GetString());
            // A prefix cash deficit larger than the exact observation deposit leaves that prefix unobserved.
            // The next group starts at genuinely unknown cash, not the last observed +1000;
            // after recovery, a later group again has an exact opening balance.
            await SavePair(new("unknownprefix",[
                New(1,t.AddDays(-1),TransactionType.Deposit,cash:1000m),
                New(2,t,TransactionType.Long,1000000000000.1234m,10000000000.5678m),
                New(3,t.AddDays(1),TransactionType.Short,1000000000000.1234m,10000000000.5678m),
                New(4,t.AddDays(1),TransactionType.Deposit,cash:1m),
                New(5,t.AddDays(2),TransactionType.Deposit,cash:2m),
                New(6,t.AddDays(2),TransactionType.Deposit,cash:3m)]));
            System.IO.File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(manifest));
            var gap=await Execute();
            var gapLedger=gap.GetProperty("ledgers")[9];
            _trace.WriteLine(gapLedger.GetRawText());
            Assert.Equal("UNKNOWN",gapLedger.GetProperty("verdict").GetString());
            Assert.Equal("FAIL",gap.GetProperty("verdict").GetString()); // Known adverse in independent ledger wins.
            foreach(var scenario in gapLedger.GetProperty("comparisons").EnumerateArray()){
                var metric=scenario.GetProperty("metrics");
                Assert.True(metric.GetProperty("Missing").GetBoolean());
                Assert.Equal(1006m,metric.GetProperty("Final").GetProperty("Cash").GetProperty("JPY").GetDecimal());
                Assert.False(metric.GetProperty("GroupMin").TryGetProperty("0",out _));
                Assert.Equal(1000m,metric.GetProperty("ObservedGroupMin").GetProperty("0").GetProperty("JPY").GetDecimal());
                Assert.Equal(1001m,metric.GetProperty("GroupMin").GetProperty("1").GetProperty("JPY").GetDecimal());
                Assert.Contains(metric.GetProperty("UnknownGroups").EnumerateArray(),x=>x.GetInt32()==0);
                Assert.DoesNotContain(metric.GetProperty("UnknownGroups").EnumerateArray(),x=>x.GetInt32()==1);
                if(scenario.TryGetProperty("worseGroups",out var worse))Assert.Empty(worse.EnumerateArray());
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(root,"single","portfolio.swap"),"pending");
            var swap=await Execute();Assert.Equal("FAIL",swap.GetProperty("verdict").GetString());Assert.Equal("UNKNOWN",swap.GetProperty("ledgers")[1].GetProperty("verdict").GetString());
            Assert.True(System.IO.File.Exists(System.IO.Path.Combine(root,"single","portfolio.swap")));
            System.IO.File.AppendAllText(System.IO.Path.Combine(root,"prefix","cash.parquet"),"changed");
            var stale=await Execute();Assert.Equal("FINGERPRINT",stale.GetProperty("ledgers")[2].GetProperty("reason").GetString());
            // A complete file inventory need not yield a valid baseline. Change only this synthetic
            // ledger and provide its new hash; a failure in the shared reader is not a T1 failure.
            string invalid=System.IO.Path.Combine(root,"empty","cash.parquet");
            System.IO.File.Delete(invalid);
            using(var db=new DuckDBConnectionManager()){
                using var gate=await db.AcquireLockAsync("E6 invalid baseline fixture");
                using var cmd=db.GetConnection().CreateCommand();cmd.CommandText="COPY (SELECT -1::DECIMAL(18,4) AS CashBalance) TO '"+invalid.Replace("'","''")+"' (FORMAT PARQUET)";cmd.ExecuteNonQuery();
            }
            var updated=System.Text.Json.Nodes.JsonNode.Parse(System.IO.File.ReadAllText(path))!;
            updated["Ledgers"]![0]!["Files"]!["cash.parquet"]=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(invalid)));
            System.IO.File.WriteAllText(path,updated.ToJsonString());
            var refused=await Execute();
            Assert.Equal("UNKNOWN",refused.GetProperty("ledgers")[0].GetProperty("verdict").GetString());
            Assert.Equal("DataUnavailableException",refused.GetProperty("ledgers")[0].GetProperty("reason").GetString());
            Assert.Equal("FAIL",refused.GetProperty("verdict").GetString());
            var bounded=await Execute(work:"1");Assert.Equal("UNKNOWN",bounded.GetProperty("ledgers")[8].GetProperty("verdict").GetString());
        }finally{System.IO.Directory.Delete(root,true);}
    }

    private static DateTimeOffset Day(int daysAgo) => DateTimeOffset.UtcNow.AddDays(-daysAgo);

    [Fact]
    public void RebuildPortfolio_ZeroQuantityLongThatWouldOpenAPosition_IsStoppedByThePositionInvariant()
    {
        var transactions = new List<Transaction>
        {
            new(Day(2), TransactionType.Deposit, null, 0m, 0m, 1000m),
            new(Day(1), TransactionType.Long, "AAPL", 0m, 10m, 0m),
        };

        var error = Assert.Throws<ArgumentOutOfRangeException>(() => new PortfolioManager().RebuildPortfolio(0m, transactions));

        Assert.Equal("quantity", error.ParamName);
    }

    [Fact]
    public void RebuildPortfolio_TwoZeroQuantityLongsOnOneTicker_NeverReachTheDivisionByAZeroTotal()
    {
        var transactions = new List<Transaction>
        {
            new(Day(3), TransactionType.Deposit, null, 0m, 0m, 1000m),
            new(Day(2), TransactionType.Long, "AAPL", 0m, 10m, 0m),
            new(Day(1), TransactionType.Long, "AAPL", 0m, 10m, 0m),
        };

        Assert.Throws<ArgumentOutOfRangeException>(() => new PortfolioManager().RebuildPortfolio(0m, transactions));
    }

    [Fact]
    public void RebuildPortfolio_ZeroQuantityLongOnAnExistingPosition_CostsOnlyTheCommissionAndKeepsThePosition()
    {
        var transactions = new List<Transaction>
        {
            new(Day(3), TransactionType.Deposit, null, 0m, 0m, 1000m),
            new(Day(2), TransactionType.Long, "AAPL", 5m, 10m, 0m),
            new(Day(1), TransactionType.Long, "AAPL", 0m, 10m, 0m, fee: 2m),
        };

        var portfolio = new PortfolioManager().RebuildPortfolio(0m, transactions);

        Assert.Equal(948m, portfolio.CashBalance);   // 1000 - 5 x 10 - 2
        Assert.Equal(5m, portfolio.Positions["AAPL"].Quantity);
        Assert.Equal(10m, portfolio.Positions["AAPL"].AverageCostPerUnit);
    }

    [Fact]
    public void Transaction_PriceInUsdWithoutAnExplicitCommission_HasAJpyCommission()
    {
        var transaction = new Transaction(Day(1), TransactionType.Long, "AAPL", 1m, 10m, 0m, fee: 5m, price: new Money(10m, CurrencyCode.USD));

        Assert.Equal(CurrencyCode.USD, transaction.Price.Currency);
        Assert.Equal(CurrencyCode.JPY, transaction.Commission.Currency);
        Assert.Equal(5m, transaction.Commission.Amount);
    }

    [Fact]
    public void RebuildPortfolio_UsdLongWithAJpyDefaultCommission_SubtractsTheCommissionAmountFromTheUsdBalance()
    {
        var transactions = new List<Transaction>
        {
            new(Day(2), TransactionType.Deposit, null, 0m, 0m, 1000m, price: new Money(0m, CurrencyCode.USD)),
            new(Day(1), TransactionType.Long, "AAPL", 1m, 10m, 0m, fee: 5m, price: new Money(10m, CurrencyCode.USD)),
        };

        var portfolio = new PortfolioManager().RebuildPortfolio(0m, transactions);

        Assert.Equal(985m, portfolio.CashBalances[CurrencyCode.USD]);   // 1000 - (1 x 10 + 5): the 5 is a JPY amount subtracted from USD
    }

    [Fact]
    public void RebuildPortfolio_JpyLongBeyondTheCash_IsRefusedByThePortfolioInvariant()
    {
        var transactions = new List<Transaction>
        {
            new(Day(1), TransactionType.Long, "AAPL", 1m, 10m, 0m),
        };

        var error = Assert.Throws<ArgumentOutOfRangeException>(() => new PortfolioManager().RebuildPortfolio(0m, transactions));

        Assert.Equal("cashBalance", error.ParamName);
    }

    [Fact]
    public void RebuildPortfolio_UsdLongBeyondTheUsdCash_LeavesANegativeUsdBalanceWithoutAnError()
    {
        var transactions = new List<Transaction>
        {
            new(Day(1), TransactionType.Long, "AAPL", 1m, 10m, 0m, price: new Money(10m, CurrencyCode.USD), commission: new Money(0m, CurrencyCode.USD)),
        };

        var portfolio = new PortfolioManager().RebuildPortfolio(0m, transactions);

        Assert.Equal(-10m, portfolio.CashBalances[CurrencyCode.USD]);
    }

    [Fact]
    public void RebuildPortfolio_WithdrawalBeyondTheBalance_IsRefused()
    {
        var transactions = new List<Transaction>
        {
            new(Day(2), TransactionType.Deposit, null, 0m, 0m, 100m),
            new(Day(1), TransactionType.Withdrawal, null, 0m, 0m, 150m),
        };

        Assert.Throws<InvalidOperationException>(() => new PortfolioManager().RebuildPortfolio(0m, transactions));
    }
}
