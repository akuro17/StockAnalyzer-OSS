using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Text;
using StockAnalyzer.Core.Drawing;
using Xunit;

namespace StockAnalyzer.Core.Tests.Drawing;

[Collection("ChildProcess")]
[Trait(StockAnalyzer.TestSupport.TestTraits.CategoryKey, StockAnalyzer.TestSupport.TestTraits.Slow)]
public sealed class GroupAdoptionFileTransactionTests
{
    private const string Prefix="SA-GROUP-TXTEST-";
    private static string[] Paths(string u)
    {
        var key=Path.GetFileNameWithoutExtension(u);
        var root=Path.GetDirectoryName(u)!;
        return [u, Path.Combine(root,"AI",key+".ai.json"),Path.Combine(root,"AI","audit",key+".audit.jsonl")];
    }
    private static byte[] Bytes(string s)=>Encoding.UTF8.GetBytes(s);
    private static byte[]? Old(int i,bool missing)=>i==0 && missing ? null : Bytes("old-"+i);
    private static byte[] New(int i)=>Bytes("new-"+i);
    private static GroupAdoptionFileTransaction.Candidate Candidate(bool missing)=>
        new(GroupAdoptionFileTransaction.Image.For(Old(0,missing)),New(0),GroupAdoptionFileTransaction.Image.For(Old(1,missing)),New(1),
            GroupAdoptionFileTransaction.Image.For(Old(2,missing)),New(2));

    // Entry solely for a disposable child process. No production file can match this fresh fixture identity.
    public static void CrashChild(string u,string cut,bool missing,bool recover)
    {
        if(Environment.GetEnvironmentVariable("SA_GROUP_CRASH_FIXTURE")!=u || !Path.GetFileName(u).StartsWith(Prefix,StringComparison.Ordinal))
            throw new InvalidOperationException("Not an authorized temporary fixture.");
        var tx=GroupAdoptionFileTransaction.FromUserPath(u);
        tx.Boundary=b=>{if(b==cut) Environment.Exit(73);};
        tx.Guard(()=>{ if(recover) tx.RecoverUnderGuard(); else tx.CommitUnderGuard(Candidate(missing)); return true; });
        throw new InvalidOperationException("Requested interruption was not reached.");
    }
    private sealed class Fixture : IDisposable
    {
        internal string U {get;}
        internal string[] P=>Paths(U);
        internal GroupAdoptionFileTransaction Tx=>GroupAdoptionFileTransaction.FromUserPath(U);
        internal Fixture(bool missing)
        {
            string root=Environment.GetEnvironmentVariable("SA_GROUP_TEST_ROOT") ?? Path.Combine(Path.GetTempPath(),"StockAnalyzer.GroupTransaction.Tests");
            Directory.CreateDirectory(Path.Combine(root,"AI","audit"));
            U=Path.Combine(root,Prefix+Guid.NewGuid().ToString("N")+".Daily.json");
            for(int i=0;i<3;i++) if(Old(i,missing) is {} old) File.WriteAllBytes(P[i],old);
        }
        public void Dispose()
        {
            foreach(var p in P) foreach(var suffix in new[]{"",".group-adopt.tmp",".group-adopt.bak",".group-adopt.swap",".group-adopt.swap.tmp",".group-adopt.committed",".swap"})
                File.Delete(p+suffix);
        }
        internal void Verify(bool missing,bool committed)
        {
            for(int i=0;i<3;i++) Assert.Equal(committed?New(i):Old(i,missing),File.Exists(P[i])?File.ReadAllBytes(P[i]):null);
            Tx.EnsureOrdinary(true);
        }
    }
    public static void HoldFixtureGuardForPeer(string u)
    {
        string approved=Environment.GetEnvironmentVariable("SA_GROUP_PEER_USER")??throw new InvalidOperationException("Isolated path required.");
        if(approved!=u || !Path.GetFileName(u).StartsWith("XG",StringComparison.Ordinal) ||
            !Path.GetFullPath(u).StartsWith(Path.GetFullPath(Environment.GetEnvironmentVariable("SA_UI_TEST_DATA_ROOT")??throw new InvalidOperationException())+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Not the isolated test drawing.");
        GroupAdoptionFileTransaction.FromUserPath(u).Guard(()=>{Console.WriteLine("DRAWING-GUARD-HELD");Console.Out.Flush();
            return Console.ReadLine();});
    }

    public static IEnumerable<object[]> Cuts()
    {
        var cuts=new List<string>{"T","M","C","cleanup-0","cleanup-1","cleanup-2","clean-marker"};
        for(int i=0;i<3;i++) foreach(var op in new[]{"before-backup-","backup-","stage-","before-install-","install-"}) cuts.Add(op+i);
        foreach(bool missing in new[]{false,true}) foreach(var cut in cuts) yield return [missing,cut];
    }
    [Theory][MemberData(nameof(Cuts))]
    public async Task ProcessDeath_RestoresExactlyOneTriplet(bool missing,string cut)
    {
        if(!OperatingSystem.IsWindows()) return;
        using var f=new Fixture(missing);
        await KillAt(f.U,cut,missing,false);
        var resolved=f.Tx;
        bool committed=cut=="C" || cut.StartsWith("clean",StringComparison.Ordinal);
        if(cut!="clean-marker") Assert.Throws<IOException>(()=>resolved.EnsureOrdinary(true));
        if(cut=="install-2")
        {
            for(int i=0;i<3;i++) await KillAt(f.U,"restore-"+i,missing,true);
            await KillAt(f.U,"cleanup-0",missing,true);
        }
        resolved.Guard(()=>{resolved.RecoverUnderGuard(); return 0;});
        f.Verify(missing,committed);
    }

    private static async Task KillAt(string u,string point,bool missing,bool recover)
    {
        var start=new ProcessStartInfo(Environment.GetEnvironmentVariable("SA_GROUP_PWSH")??"pwsh"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
        start.Environment["SA_GROUP_CRASH_FIXTURE"]=u;
        start.Environment["SA_GROUP_PHASE"]=point;
        start.Environment["SA_GROUP_TEST_ASSEMBLY"]=typeof(GroupAdoptionFileTransactionTests).Assembly.Location;
        start.Environment["SA_GROUP_FLAGS"]=(missing?"1":"0")+(recover?"1":"0");
        foreach(var a in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",
            "$ErrorActionPreference='Stop';$a=[Reflection.Assembly]::LoadFrom($env:SA_GROUP_TEST_ASSEMBLY);"+
            "$t=$a.GetType('StockAnalyzer.Core.Tests.Drawing.GroupAdoptionFileTransactionTests',$true);"+
            "$t::CrashChild($env:SA_GROUP_CRASH_FIXTURE,$env:SA_GROUP_PHASE,($env:SA_GROUP_FLAGS[0] -eq '1'),($env:SA_GROUP_FLAGS[1] -eq '1'))"}) start.ArgumentList.Add(a);
        using var p=Process.Start(start)!;
        var err=p.StandardError.ReadToEndAsync(); var output=p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(p.ExitCode==73,$"point={point} exit={p.ExitCode}: {await err} {await output}");
    }
    [Theory][InlineData(0,-1)][InlineData(0,0)][InlineData(0,1)][InlineData(1,-1)][InlineData(1,0)][InlineData(1,1)][InlineData(2,-1)][InlineData(2,0)][InlineData(2,1)]
    public void StrictTriplet_LimitsAreIndependentBeforePublishing(int role,int delta)
    {
        if(!OperatingSystem.IsWindows())return;
        using var f=new Fixture(false);var set=Candidate(false);
        var bytes=new byte[1024*1024+delta];
        set=role switch{0=>set with{User=bytes},1=>set with{Document=bytes},_=>set with{Audit=bytes}};
        var tx=f.Tx;
        if(delta>0)
        {
            Assert.Throws<IOException>(()=>tx.Guard(()=>{tx.CommitUnderGuard(set);return true;}));
            f.Verify(false,false);
        }
        else
        {
            tx.Guard(()=>{tx.CommitUnderGuard(set);return true;});
            for(int i=0;i<3;i++)Assert.True(File.ReadAllBytes(f.P[i]).AsSpan().SequenceEqual(i==role?bytes:New(i)));
            tx.EnsureOrdinary(true);
        }
    }

    [Theory][InlineData("unknown-current")][InlineData("missing-backup")][InlineData("wrong-backup")][InlineData("two-markers")][InlineData("p19")][InlineData("malformed")]
    public void Contradiction_PreservesAllFilesBeforeAnyRecovery(string fault)
    {
        if(!OperatingSystem.IsWindows()) return;
        using var f=new Fixture(false);
        var tx=f.Tx; tx.Boundary=b=>{if(b=="install-2") throw new EndOfStreamException();};
        Assert.Throws<EndOfStreamException>(()=>tx.CommitUnderGuard(Candidate(false)));
        string marker=f.U+".group-adopt.swap";
        switch(fault)
        {
            case "unknown-current": File.WriteAllText(f.P[2],"unknown"); break;
            case "missing-backup": File.Delete(f.P[2]+".group-adopt.bak"); break;
            case "wrong-backup": File.WriteAllText(f.P[2]+".group-adopt.bak","wrong"); break;
            case "two-markers": File.Copy(marker,f.U+".group-adopt.committed"); break;
            case "p19": File.WriteAllText(f.P[1]+".swap","1\n2");break;
            default: File.WriteAllText(marker,"unknown");break;
        }
        var names=f.P.SelectMany(p=>new[]{"",".group-adopt.bak",".group-adopt.tmp",".group-adopt.swap",".group-adopt.committed",".swap"}.Select(s=>p+s)).ToArray();
        var before=names.Select(p=>File.Exists(p)?Convert.ToBase64String(File.ReadAllBytes(p)):null).ToArray();
        Assert.Throws<IOException>(()=>f.Tx.RecoverUnderGuard());
        Assert.Equal(before,names.Select(p=>File.Exists(p)?Convert.ToBase64String(File.ReadAllBytes(p)):null).ToArray());
    }
}
