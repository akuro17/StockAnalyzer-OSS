using System;
using System.Diagnostics;
using System.IO;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.UIA3;
using StockAnalyzer.Core.Common;
using Xunit;

namespace StockAnalyzer.Tests.E2E
{
    /// <summary>
    /// Base class for E2E integration tests using FlaUI.
    /// Handles application launch, cleanup, and common UI automation helpers.
    /// </summary>
    public abstract class E2ETestBase : IDisposable
    {
        protected Application? App { get; private set; }
        protected UIA3Automation? Automation { get; private set; }
        protected Window? MainWindow { get; private set; }

        private const int APP_LAUNCH_TIMEOUT_MS = 10000;
        private const int ELEMENT_WAIT_TIMEOUT_MS = 5000;

        // Same path the real app resolves via WorkspaceCoordinatorOptions.WorkspacePath.
        // Backed up before launch and restored in Dispose() so E2E runs never depend on -
        // or overwrite - the developer's real workspace, and never inherit a stray detached
        // window left over from manual use, which would otherwise race with GetMainWindow()
        // for the OS main window handle.
        private readonly string _workspaceFilePath = PathDiscovery.ResolveConfigPath(StockAnalyzer.Core.Constants.LayoutConstants.DefaultWorkspaceFileName);
        private string? _workspaceBackupPath;

        protected E2ETestBase()
        {
            // FlaUI setup
            Automation = new UIA3Automation();
        }

        /// <summary>
        /// Launches the StockAnalyzer application and waits for main window.
        /// </summary>
        protected void LaunchApplication()
        {
            BackupWorkspaceFile();

            // Find the application executable
            string appPath = FindApplicationPath();
            
            if (!File.Exists(appPath))
            {
                throw new FileNotFoundException($"Application not found at: {appPath}");
            }

            // Launch the application
            App = Application.Launch(appPath);
            
            // Wait for main window to appear
            var result = App.WaitWhileMainHandleIsMissing(TimeSpan.FromMilliseconds(APP_LAUNCH_TIMEOUT_MS));
            
            if (!result)
            {
                throw new TimeoutException("Application failed to launch within timeout period");
            }

            // Get main window
            MainWindow = App.GetMainWindow(Automation);
            
            if (MainWindow == null)
            {
                throw new InvalidOperationException("Failed to get main window");
            }

            // Additional wait for window to be ready
            System.Threading.Thread.Sleep(1000);
        }

        /// <summary>
        /// Moves the developer's local workspace settings file aside (if present) so the
        /// launched app starts from a clean default layout instead of restoring detached
        /// windows left over from manual use. Skips silently if a backup from a prior
        /// interrupted run is already present, to avoid clobbering it.
        /// </summary>
        private void BackupWorkspaceFile()
        {
            var backupPath = _workspaceFilePath + ".e2e_backup";
            if (File.Exists(_workspaceFilePath) && !File.Exists(backupPath))
            {
                File.Move(_workspaceFilePath, backupPath);
                _workspaceBackupPath = backupPath;
            }
        }

        /// <summary>
        /// Restores the workspace settings file backed up by <see cref="BackupWorkspaceFile"/>,
        /// if any. Best-effort: never throws, so cleanup always completes.
        /// </summary>
        private void RestoreWorkspaceFile()
        {
            if (_workspaceBackupPath == null) return;

            try
            {
                if (File.Exists(_workspaceBackupPath))
                {
                    if (File.Exists(_workspaceFilePath))
                    {
                        File.Delete(_workspaceFilePath);
                    }
                    File.Move(_workspaceBackupPath, _workspaceFilePath);
                }
            }
            catch
            {
                // Best-effort restore; do not fail test cleanup on I/O contention.
            }
            finally
            {
                _workspaceBackupPath = null;
            }
        }

        /// <summary>
        /// Finds the StockAnalyzer application executable path.
        /// </summary>
        private string FindApplicationPath()
        {
            // Try different possible locations
            var basePath = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", ".."));

            var possiblePaths = new System.Collections.Generic.List<string>();

            // Allows developers whose build output lives outside the repo-relative
            // locations below to point at it without hardcoding a machine-specific path.
            var envOverride = Environment.GetEnvironmentVariable("SA_E2E_APP_PATH");
            if (!string.IsNullOrWhiteSpace(envOverride))
            {
                possiblePaths.Add(envOverride);
            }

            possiblePaths.Add(Path.Combine(basePath, "StockAnalyzer.Avalonia", "bin", "Debug", "net8.0", "StockAnalyzer.Avalonia.exe"));
            possiblePaths.Add(Path.Combine(basePath, "StockAnalyzer.Avalonia", "bin", "Release", "net8.0", "StockAnalyzer.Avalonia.exe"));

            foreach (var path in possiblePaths)
            {
                if (File.Exists(path))
                {
                    return path;
                }
            }

            throw new FileNotFoundException("Could not find StockAnalyzer.exe in any expected location");
        }

        /// <summary>
        /// Waits for an element to appear with specified automation ID.
        /// </summary>
        protected AutomationElement? WaitForElement(string automationId, int timeoutMs = ELEMENT_WAIT_TIMEOUT_MS)
        {
            if (MainWindow == null) return null;

            var endTime = DateTime.Now.AddMilliseconds(timeoutMs);
            
            while (DateTime.Now < endTime)
            {
                try
                {
                    var element = MainWindow.FindFirstDescendant(cf => cf.ByAutomationId(automationId));
                    if (element != null)
                    {
                        return element;
                    }
                }
                catch
                {
                    // Element not found yet, continue waiting
                }

                System.Threading.Thread.Sleep(100);
            }

            return null;
        }

        /// <summary>
        /// Closes the application and cleans up resources.
        /// </summary>
        public void Dispose()
        {
            try
            {
                App?.Close();
                App?.Dispose();
            }
            catch
            {
                // Force kill if graceful close fails
                try
                {
                    if (App?.ProcessId != null)
                    {
                        var process = Process.GetProcessById(App.ProcessId);
                        process.Kill();
                    }
                }
                catch (Exception ex)
                {
                    // Best-effort cleanup, but a failed kill can leave StockAnalyzer.Avalonia.exe
                    // running and locking its own build output for subsequent builds/launches.
                    Trace.WriteLine($"[E2ETestBase] Failed to force-kill leaked process (PID {App?.ProcessId}): {ex}");
                }
            }
            
            Automation?.Dispose();

            RestoreWorkspaceFile();
        }
    }
}

namespace StockAnalyzer.Tests.E2E
{
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.TestHelpers;
using DuckDB.NET.Data;
using System.Drawing;
using SkiaSharp;


    // Independent of both legacy launchers. No static constructor, test fixture, or implicit acquisition.
    internal sealed class T10DesktopSession : IDisposable
    {
        internal const string AddCase = "StockAnalyzer.Tests.E2E.IndicatorTests.CanAddIndicator_ThroughUI";
        internal const string PlotCase = "StockAnalyzer.Tests.E2E.IndicatorTests.Indicator_AppearsOnChart_AfterAdding";
        internal const string RenkoCase = "StockAnalyzer.UITests.Tests.ChartInteractionTests.ChangeChartType_Renko_VerifiesContentChange";
        private const string Symbol = "T10SYN", Name = "Simple Moving Average", Row = "Simple Moving Average (5)";
        private const string Exe = "StockAnalyzer.Avalonia.exe", Marker = "owner.json";
        // The supplement authorizes only this dedicated parent on Y:. Never search for a replacement.
        private const string Parent = @"docs/AI2T10Desktop";
        private readonly List<SafeFileHandle> pins = new();
        private string root = "", data = "", evidence = "", exe = "";
        private readonly string which;
        private UIA3Automation? automation;
        private FlaUI.Core.Application? app;
        private Window window = null!;
        private Rectangle? canvasBounds;
        private int sequence;
        private object? runProvenance;
        private const int WaitMs = 5000, Interval = 100;
        internal T10DesktopSession(string which) { this.which = which; }
        internal static void Require(bool ok, string message) { if (!ok) throw new InvalidOperationException("T10: " + message); }
        private static string Env(string key) => Environment.GetEnvironmentVariable(key) ?? "";
        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        private static string ExactPath(string path)
        {
            Require(path.Length > 3 && path[1] == ':' && path[2] == '\\' && char.IsAsciiLetter(path[0]) &&
                !path[2..].Contains(':') && !path.Contains('/') && !path.Contains('"') && !path.Contains('\'') &&
                path[3..].Split('\\').All(p => p.Length > 0 && p.TrimEnd('.', ' ') == p && p.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                && Same(Path.GetFullPath(path), path), "absolute local canonical path required");
            return path;
        }
        internal static void CheckStartupTickerPath(string? configured,string ownedData)
        {
            // ResolveFilePath ignores UI test roots. For a relative path it probes every ancestor, even after finding a ticker list.
            Require(configured is not null && Same(ExactPath(configured),Path.Combine(ownedData,"tickers.json")),"relative or external startup ticker list: desktop launch prohibited");
        }
        private sealed record Ownership(string Case, string Nonce, string Run, string BuildId, string SourceManifestSha,
            string BuildManifestSha, Dictionary<string,string> Files, Dictionary<string,string> HostFiles);
        private sealed record BuildProof(string BuildId, string SourceManifestSha, Dictionary<string,string> AppFiles, Dictionary<string,string> HostFiles);
        private readonly Dictionary<string,SafeFileHandle> paths = new(StringComparer.OrdinalIgnoreCase);
        private byte[] ReadPinned(string path)
        {
            var handle=paths[path];
            long length=RandomAccess.GetLength(handle);
            Require(length<=int.MaxValue,"oversized verification input");
            var bytes=new byte[(int)length];
            int read=0;while(read<bytes.Length)
            {
                int n=RandomAccess.Read(handle,bytes.AsSpan(read),read);
                Require(n>0,"truncated retained verification input");
                read+=n;
            }
            return bytes;
        }
        private string HashPinned(string path)
        {
            var handle=paths[path];using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=new byte[65536];long offset=0,length=RandomAccess.GetLength(handle);
            while(offset<length)
            {
                int n=RandomAccess.Read(handle,buffer.AsSpan(0,(int)Math.Min(buffer.Length,length-offset)),offset);
                Require(n>0,"truncated verification stream");sha.AppendData(buffer,0,n);offset+=n;
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        private static bool Digest(string? text)=>text is {Length:64}&&text.All(c=>c>='0'&&c<='9'||c>='A'&&c<='F');
        private static bool EqualHashes(Dictionary<string,string>? a,Dictionary<string,string>? b) =>
            a!=null&&b!=null&&a.Count==b.Count&&a.All(p=>Digest(p.Value)&&b.TryGetValue(p.Key,out var value)&&p.Value==value);

        private void Qualify()
        {
            Require(OperatingSystem.IsWindows() && (which == AddCase || which == PlotCase || which == RenkoCase) &&
                Env("SA_UI_TESTS_ENABLED") == "1" && Env("SA_AI2_T10_DESKTOP") == "1" && Env("SA_AI2_T10_CASE") == which, "desktop host opt-in/case mismatch");
            root = ExactPath(Env("SA_AI2_T10_ROOT"));
            Require(Same(Path.GetDirectoryName(root)!, Parent) && Guid.TryParseExact(Path.GetFileName(root), "N", out _), "unowned run");
            data = Path.Combine(root, "Data"); evidence = Path.Combine(root, "Evidence");
            exe = Path.Combine(root, "App", Exe);
            var temp = Path.Combine(root, "Temp");
            Require(Same(ExactPath(Env("SA_E2E_APP_PATH")), exe) && Same(ExactPath(Env("STOCK_ANALYZER_PATH")), exe) &&
                Same(ExactPath(Env("TEMP")), temp) && Same(ExactPath(Env("TMP")), temp) &&
                Same(ExactPath(Env("SA_UI_TEST_DATA_ROOT")), data), "staged paths disagree");
            // Bind ancestors against rename/reparse before inspecting descendants. The pre-host retains corresponding leases.
            var ancestors = new Stack<string>();
            for (DirectoryInfo? d = new DirectoryInfo(root); d != null; d = d.Parent) ancestors.Push(d.FullName);
            foreach (var d in ancestors) Pin(d, true);
            var allowed = new HashSet<string>(new[]{ "Data","App","Evidence","Temp",Marker }, StringComparer.OrdinalIgnoreCase);
            Require(allowed.SetEquals(Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName)!), "unexpected run contents");
            foreach (var d in new[]{data,evidence,temp,Path.GetDirectoryName(exe)!}) { Pin(d,true); }
            Require(!Directory.EnumerateFileSystemEntries(data).Any() && !Directory.EnumerateFileSystemEntries(evidence).Any(), "existing data/evidence");
            string marker = Path.Combine(root,Marker);
            Require(Same(Path.Combine(PathDiscovery.ResolveDataRootWithoutCreating(),PathDiscovery.NotesFolderName),Path.Combine(data,PathDiscovery.NotesFolderName)),"notes data root");
            Pin(marker,false);
            string digest = Env("SA_AI2_T10_SNAPSHOT");
            Require(digest.Length == 64 && HashPinned(marker) == digest, "snapshot digest");
            var owner = JsonSerializer.Deserialize<Ownership>(ReadPinned(marker));
            Require(owner is not null && owner.Case == which && owner.Run == Path.GetFileName(root) &&
                Guid.TryParseExact(owner.Nonce,"N",out _) && owner.Nonce == Env("SA_AI2_T10_NONCE"), "ownership marker");
            var stage = Path.GetDirectoryName(exe)!;
            // All remaining Temp contents belong to this isolated host; reject foreign/reparse/hard-linked children before native fixture IO.
            void AuditTemp(string dir)
            {
                foreach(var item in Directory.EnumerateFileSystemEntries(dir))
                {
                    var a=File.GetAttributes(item);Require((a&FileAttributes.ReparsePoint)==0,"linked host temp");
                    if((a&FileAttributes.Directory)!=0){Pin(item,true);AuditTemp(item);}
                    else Pin(item,false);
                }
            }
            AuditTemp(temp);
            Require(owner!=null&&Guid.TryParseExact(owner.BuildId,"N",out _)&&Digest(owner.SourceManifestSha)&&Digest(owner.BuildManifestSha)&&
                owner.BuildManifestSha==Env("SA_AI2_T10_BUILD_SNAPSHOT"),"unverified isolated build identity");
            string proofRoot=Path.Combine(temp,"Proof"), hostRoot=Path.Combine(temp,"Host");
            string sourceProof=Path.Combine(proofRoot,"source-manifest.json"),buildProof=Path.Combine(proofRoot,"build-manifest.json");
            Require(paths.ContainsKey(sourceProof)&&paths.ContainsKey(buildProof)&&HashPinned(sourceProof)==owner.SourceManifestSha&&
                HashPinned(buildProof)==owner.BuildManifestSha,"isolated build/source manifest mismatch");
            var build=JsonSerializer.Deserialize<BuildProof>(ReadPinned(buildProof));
            Require(build!=null&&build.BuildId==owner.BuildId&&build.SourceManifestSha==owner.SourceManifestSha&&
                EqualHashes(build.AppFiles,owner.Files)&&EqualHashes(build.HostFiles,owner.HostFiles),"unbound build artifact inventory");
            string testAssembly=typeof(T10DesktopSession).Assembly.Location;
            string expectedTest=which==RenkoCase?"StockAnalyzer.UITests.dll":"StockAnalyzer.Tests.dll";
            Require(Same(testAssembly,Path.Combine(hostRoot,expectedTest))&&Same(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),hostRoot),"test host image not staged for case");
            var hostArtifacts=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var x in paths.Keys.Where(x=>x.StartsWith(hostRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))
            {
                Require(GetFileInformationByHandle(paths[x],out var retainedInfo),"missing retained host identity");
                if((retainedInfo.Attrs&0x10)!=0)continue;
                hostArtifacts.Add(Path.GetRelativePath(hostRoot,x).Replace('\\','/'),HashPinned(x));
            }
            Require(EqualHashes(hostArtifacts,owner.HostFiles)&&hostArtifacts.ContainsKey(expectedTest)&&hostArtifacts.ContainsKey(Path.ChangeExtension(expectedTest,".pdb")),
                "test DLL/PDB or host dependencies not from isolated build");
            runProvenance=new{owner.BuildId,owner.SourceManifestSha,owner.BuildManifestSha,snapshot=digest,
                testDll=hostArtifacts[expectedTest],testPdb=hostArtifacts[Path.ChangeExtension(expectedTest,".pdb")],owner.Case,owner.Run};
            var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Walk(string dir)
            {
                foreach(var entry in Directory.EnumerateFileSystemEntries(dir))
                {
                    var attrs = File.GetAttributes(entry);
                    Require(!attrs.HasFlag(FileAttributes.ReparsePoint), "linked stage entry");
                    bool folder = attrs.HasFlag(FileAttributes.Directory);
                    Pin(entry,folder);
                    if(folder){Walk(entry);continue;}
                    string rel=Path.GetRelativePath(stage,entry).Replace('\\','/');
                    Require(entries.Add(rel) && owner!.Files.TryGetValue(rel,out var expected) && HashPinned(entry)==expected, "unlisted or altered staged file: "+rel);
                }
            }
            Walk(stage);
            Require(entries.Contains("appsettings.json"),"staged settings absent");
            using(var c=JsonDocument.Parse(ReadPinned(Path.Combine(stage,"appsettings.json")),new JsonDocumentOptions{CommentHandling=JsonCommentHandling.Skip,AllowTrailingCommas=true}))
            {
                var market=c.RootElement.GetProperty("MarketDataSettings");
                CheckStartupTickerPath(market.GetProperty("TickerListPath").GetString(),data);
                foreach(var pair in new[]{("DailyDataPath","Data/Daily"),("WeeklyDataPath","Data/Weekly"),("MonthlyDataPath","Data/Monthly"),("MetadataPath","Data/Metadata")})
                    Require(Same(market.GetProperty(pair.Item1).GetString()!,pair.Item2),"unexpected persisted market path");
            }
            Require(!entries.Any(s=>s.StartsWith("Data/",StringComparison.OrdinalIgnoreCase)&&!s.StartsWith("Data/Drawings/",StringComparison.OrdinalIgnoreCase)||s.EndsWith(".e2e_backup",StringComparison.OrdinalIgnoreCase)||s.EndsWith(".parquet",StringComparison.OrdinalIgnoreCase)||s.EndsWith(".db",StringComparison.OrdinalIgnoreCase)||s.EndsWith("/tickers.json",StringComparison.OrdinalIgnoreCase)),"unexpected data in staged app");
            Require(entries.SetEquals(owner!.Files.Keys) && new[]{Exe,"StockAnalyzer.Avalonia.dll","StockAnalyzer.Avalonia.pdb","StockAnalyzer.Avalonia.deps.json","StockAnalyzer.Avalonia.runtimeconfig.json","StockAnalyzer.Core.dll"}.All(entries.Contains), "stage inventory");
            Require(Same(PathDiscovery.ResolveDataRootWithoutCreating(),data) && Same(PathDiscovery.ResolveDataPathWithoutCreating(null),Path.Combine(data,"Daily")) &&
                Same(PathDiscovery.ResolveConfigPathWithoutCreating("user_chart_settings.json"),Path.Combine(data,"Config","user_chart_settings.json")) &&
                Same(PathDiscovery.ResolveConfigPathWithoutCreating(StockAnalyzer.Core.Constants.LayoutConstants.DefaultWorkspaceFileName),
                     Path.Combine(data,"Config",StockAnalyzer.Core.Constants.LayoutConstants.DefaultWorkspaceFileName)) &&
                Same(PathDiscovery.ResolveIndicatorDefaultsPathWithoutCreating("user_indicator_defaults.json"),Path.Combine(data,PathDiscovery.IndicatorDefaultsFolderName,"user_indicator_defaults.json")),
                "production path discovery differs");
        }
        [DllImport("advapi32")]private static extern uint GetSecurityInfo(SafeFileHandle handle,uint objectType,uint information,
            out IntPtr owner,out IntPtr group,out IntPtr dacl,out IntPtr sacl,out IntPtr securityDescriptor);
        [DllImport("advapi32")]private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
        [DllImport("kernel32")]private static extern IntPtr LocalFree(IntPtr allocated);
        private static void Private(SafeFileHandle handle,string path)
        {
            // SE_FILE_OBJECT; owner and DACL come from the same retained object used for identity and byte reads.
            uint result=GetSecurityInfo(handle,1,5,out _,out _,out _,out _,out var descriptor);
            Require(result==0&&descriptor!=IntPtr.Zero,"retained object security unavailable: "+path);
            try
            {
                int length=checked((int)GetSecurityDescriptorLength(descriptor));Require(length>0,"invalid descriptor");
                var raw=new byte[length];Marshal.Copy(descriptor,raw,0,length);
                var acl=new RawSecurityDescriptor(raw,0);
                var me=WindowsIdentity.GetCurrent().User!;
                bool Trusted(SecurityIdentifier sid)=>me.Equals(sid)||sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)||sid.IsWellKnown(WellKnownSidType.LocalSystemSid);
                Require(acl.Owner!=null&&Trusted(acl.Owner)&&acl.DiscretionaryAcl!=null,"untrusted owner or absent DACL: "+path);
                // Include generic rights, delete-child, write-data, write-attributes, and security/owner changes.
                const uint mutatingRights=0x500D0156;
                foreach(GenericAce ace in acl.DiscretionaryAcl!)
                {
                    Require(ace is QualifiedAce,"unclassified ACL entry: "+path);
                    var q=(QualifiedAce)ace;
                    if(q.AceQualifier==AceQualifier.AccessAllowed && !Trusted(q.SecurityIdentifier))
                        Require(((uint)q.AccessMask&mutatingRights)==0,"untrusted mutating ACL: "+path);
                }
            }
            finally{LocalFree(descriptor);}
        }
        private SafeFileHandle Pin(string path,bool directory)
        {
            // FILE_READ_DATA / FILE_LIST_DIRECTORY + FILE_READ_ATTRIBUTES + READ_CONTROL. Attributes alone
            // do not participate in Win32 share-mode exclusion. No FILE_SHARE_DELETE; no writers for files.
            const uint access=0x20081, backup=0x02000000, openReparse=0x00200000;
            var h=CreateFileW(path,access,directory?3u:1u,IntPtr.Zero,3,backup|openReparse,IntPtr.Zero);
            pins.Add(h);
            Require(!h.IsInvalid, "cannot acquire retained read/list handle: "+path);
            Require(GetFileInformationByHandle(h,out var info) && (info.Attrs&0x400)==0 && ((info.Attrs&0x10)!=0)==directory && (directory || info.Links==1),"unexpected file identity: "+path);
            var b=new StringBuilder(32768);
            uint len=GetFinalPathNameByHandleW(h,b,(uint)b.Capacity,0);
            Require(len>0 && len<b.Capacity && Same(b.ToString().TrimEnd('\\'),(@"\\?\"+path).TrimEnd('\\')),"canonical handle mismatch: "+path);
            Private(h,path);
            Require(paths.TryAdd(path,h),"duplicate retained object: "+path);
            return h;
        }

        [StructLayout(LayoutKind.Sequential)] private struct Info {public uint Attrs; public System.Runtime.InteropServices.ComTypes.FILETIME Created,Access,Written;public uint Serial,SizeHi,SizeLo,Links,IdHi,IdLo;}
        [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr sec,uint mode,uint flags,IntPtr template);
        [DllImport("kernel32")] private static extern bool GetFileInformationByHandle(SafeFileHandle h,out Info i);
        [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h,StringBuilder b,uint n,uint flags);
        private void Record(string key,object value)
        {
            using var file=new FileStream(Path.Combine(evidence,$"{++sequence:D3}-{key}.json"),FileMode.CreateNew);
            JsonSerializer.Serialize(file,new{provenance=runProvenance,observation=value});
        }
        internal static decimal Close(int i)=>100m+2m*(i/4);
        internal static decimal Mean(int i)=>Enumerable.Range(i-4,5).Sum(Close)/5m;
        private void Seed()
        {
            string daily=Directory.CreateDirectory(Path.Combine(data,"Daily")).FullName;Pin(daily,true);
            ParquetFixtureBuilder.SeedDailyOhlcvFromCloses(daily,Symbol,Enumerable.Range(0,64).Select(Close).ToArray());
            string parquet=Path.Combine(daily,Symbol+".parquet");Pin(parquet,false);
            using(var c=new DuckDBConnection("DataSource=:memory:"))
            {
                c.Open();using var q=c.CreateCommand();
                q.CommandText="select date,open,high,low,close,volume from read_parquet(?) order by date";
                var param=q.CreateParameter();param.Value=parquet;q.Parameters.Add(param);
                using var rows=q.ExecuteReader();
                for(int i=0;i<64;i++){var p=Close(i);Require(rows.Read()&&rows.GetDateTime(0)==new DateTime(2024,1,1).AddDays(i)&&rows.GetDecimal(1)==p-0.2m&&rows.GetDecimal(2)==p+0.5m&&rows.GetDecimal(3)==p-0.5m&&rows.GetDecimal(4)==p&&Convert.ToInt64(rows.GetValue(5))==1000,"fixture row "+i);}
                Require(!rows.Read(),"extra fixture rows");
            }
            string settings=PathDiscovery.ResolveConfigPathWithoutCreating("user_chart_settings.json");Pin(Directory.CreateDirectory(Path.GetDirectoryName(settings)!).FullName,true);
            var cs=new GlobalChartSettings{CandlestickBullishColor="#206DB7",RenkoBullishColor="#00CB77",RenkoBearishColor="#E74C3C",RenkoSizingMode=ChartSizingMode.Fixed,
                RenkoBrickSize=1m,RenkoReversal=2,RenkoRoundingMode=ChartRoundingMode.None,RenkoShowGhostProjections=false,RenkoShowMultiWavePatterns=false,IsSubWindowVisible=false,ShowFloatingTooltip=false,ComparisonTargets=new(),ComparisonSeries=new(),UseSameAxisComparison=false,CrosshairLabelVisible=false};
            new ChartSettingsManager(settings).UpdateAsync(cs).GetAwaiter().GetResult();Pin(settings,false);
            var reader=new ChartSettingsManager(settings);reader.EnsureLoadedAsync().GetAwaiter().GetResult();
            var v=reader.Current;Require(File.Exists(settings)&&v.CandlestickBullishColor==cs.CandlestickBullishColor&&v.RenkoSizingMode==cs.RenkoSizingMode&&
                v.RenkoBrickSize==1m&&v.RenkoReversal==2&&v.RenkoRoundingMode==ChartRoundingMode.None&&v.RenkoBullishColor==cs.RenkoBullishColor&&v.RenkoBearishColor==cs.RenkoBearishColor&&
                !v.IsSubWindowVisible&&!v.RenkoShowGhostProjections&&!v.RenkoShowMultiWavePatterns&&!v.ShowFloatingTooltip&&!v.UseSameAxisComparison&&
                v.ComparisonTargets.Count==0&&v.ComparisonSeries.Count==0&&!v.CrosshairLabelVisible,"chart/volume/overlay settings readback");
            string defaultsPath=PathDiscovery.ResolveIndicatorDefaultsPathWithoutCreating("user_indicator_defaults.json");
            Pin(Directory.CreateDirectory(Path.GetDirectoryName(defaultsPath)!).FullName,true);
            using var defaults=new IndicatorUserDefaultService();
            var pink=new IndicatorColor(255,255,41,216);
            var sma=new CoreIndicatorSettings{TypeEnum=IndicatorType.SMA,ParameterObject=new CoreSmaParameter{Period=5},PriceSource=PriceType.Close,Thickness=3,
                Style=CoreLineStyle.Solid,Color=pink,UseShortName=false,IsEnabled=true};
            defaults.SaveUserDefaultAsync(sma).GetAwaiter().GetResult();Pin(defaultsPath,false);
            var d=defaults.LoadUserDefaults().Single().Value;
            Require(d.TypeEnum==IndicatorType.SMA&&d.ParameterObject is CoreSmaParameter {Period:5}&&d.Style==CoreLineStyle.Solid&&d.Color.Equals(pink)&&
                d.Thickness==3&&!d.UseShortName&&d.PriceSource==PriceType.Close&&d.DisplayName==Row&&d.IsMainSeriesVisible&&d.SeriesColors.Count==0,"SMA readback");
            Record("seed",new{symbol=Symbol,count=64,first=Close(0),last=Close(63),parquet=HashPinned(parquet),chart=HashPinned(settings),
                defaults=HashPinned(defaultsPath)});
        }

        internal sealed record Box(int Left,int Top,int Right,int Bottom)
        {
            internal double X=>(Left+Right)/2d; internal double Y=>(Top+Bottom)/2d;
            internal int W=>Right-Left+1; internal int H=>Bottom-Top+1;
        }
        internal sealed record Anchors(double[] X,double[] Top,double Slope,double Intercept);
        internal static class ImageOracle
        {
            internal static readonly SKColor Blue=new(32,109,183), Pink=new(255,41,216), Green=new(0,203,119), Red=new(231,76,60);
            internal static bool Near(SKColor v,SKColor target)=>Math.Abs(v.Red-target.Red)<=12&&Math.Abs(v.Green-target.Green)<=12&&Math.Abs(v.Blue-target.Blue)<=12;
            // Segment complete horizontal runs. Reject disjoint/sparse bodies instead of interpreting labels as bars.
            internal static List<Box> Bodies(SKBitmap b,Func<SKColor,bool> color)
            {
                var boxes=new List<Box>(); int first=-1,lo=b.Height,hi=-1;
                for(int x=0;x<=b.Width;x++)
                {
                    int top=b.Height,bottom=-1;
                    if(x<b.Width)for(int y=0;y<b.Height;y++)if(color(b.GetPixel(x,y))){top=Math.Min(top,y);bottom=y;}
                    if(bottom>=0){if(first<0)first=x;lo=Math.Min(top,lo);hi=Math.Max(bottom,hi);}
                    else if(first>=0){Require(first>0&&x<b.Width&&lo>0&&hi<b.Height-1,"clipped body");boxes.Add(new(first,lo,x-1,hi));first=-1;lo=b.Height;hi=-1;}
                }
                return boxes;
            }
            private static SKColor Blend(SKColor c,SKColor bg)=>new((byte)((178*c.Red+77*bg.Red+127)/255),(byte)((178*c.Green+77*bg.Green+127)/255),(byte)((178*c.Blue+77*bg.Blue+127)/255));
            internal static Anchors Calibrate(SKBitmap b)
            {
                // Final two batches have alpha 178 in CandleStickRenderer. Calibrate from a fixed adjacent background;
                // never relax SMA/Renko colours after inspecting a result.
                var bg=b.GetPixel(1,1);var dim=Blend(Blue,bg);
                var rows=Bodies(b,c=>Near(c,Blue)||Near(c,dim));Require(rows.Count==64,"64 independent blue candle bodies required: "+rows.Count);
                var xs=rows.Select(q=>q.X).ToArray();var ys=rows.Select(q=>(double)q.Top).ToArray();
                for(int i=0;i<64;i++){Require(rows[i].W>=2&&rows[i].H>=1,"candle bounds");if(i>0)Require(xs[i]-xs[i-1]>=6,"candle pitch");}
                var p=Enumerable.Range(0,64).Select(i=>(double)Close(i)).ToArray();
                double px=p.Average(),py=ys.Average(),s=p.Select((v,i)=>(v-px)*(ys[i]-py)).Sum()/p.Sum(v=>(v-px)*(v-px)),a=py-s*px;
                Require(s<0&&p.Select((v,i)=>Math.Abs(s*v+a-ys[i])).All(err=>err<=1),"non-linear, shifted or ambiguous price scale");
                return new(xs,ys,s,a);
            }
            internal sealed record SmaProbe(int Interval,int Quarter,int X,int Y,bool Match);
            internal static SmaProbe[] SmaProbes(SKBitmap b,Anchors a)
            {
                var result=new List<SmaProbe>(120);
                for(int i=12;i<52;i++)for(int j=1;j<=3;j++)
                {
                    double t=j/4d;
                    int x=(int)Math.Round(a.X[i]+t*(a.X[i+1]-a.X[i]));
                    double f=(x-a.X[i])/(a.X[i+1]-a.X[i]);
                    int y=(int)Math.Round(a.Intercept+a.Slope*((double)Mean(i)+f*(double)(Mean(i+1)-Mean(i))));
                    Require(x>a.X[i]&&x<a.X[i+1]&&y>=2&&y+2<b.Height,"SMA control outside plot");
                    bool hit=Enumerable.Range(y-2,5).Any(k=>Near(b.GetPixel(x,k),Pink));
                    result.Add(new(i,j,x,y,hit));
                }
                Require(result.Select(p=>p.X).Distinct().Count()==120,"overlapping SMA control points");
                return result.ToArray();
            }
            internal static int[] SmaSamples(SKBitmap b,Anchors a) =>
                SmaProbes(b,a).GroupBy(p=>p.Interval).Select(g=>g.Count(p=>p.Match)).ToArray();
            internal static List<Box> Bricks(SKBitmap b)
            {
                Require(!Enumerable.Range(0,b.Width).Any(x=>Enumerable.Range(0,b.Height).Any(y=>Near(b.GetPixel(x,y),Red))),"descending brick");
                var r=Bodies(b,c=>Near(c,Green));Require(r.Count==29,"expected 29 rising bricks, got "+r.Count);
                double dx=(r[^1].X-r[0].X)/28d, dy=(r[0].Y-r[^1].Y)/28d;
                Require(dx>=6&&dy>=6,"pitch too small or reversed");
                for(int i=0;i<29;i++)
                {
                    var q=r[i];Require(Math.Abs(q.X-(r[0].X+i*dx))<=1.5&&Math.Abs(q.Y-(r[0].Y-i*dy))<=1.5&&
                        Math.Abs(q.W-.9*dx)<=3&&Math.Abs(q.H-dy)<=3,"invalid brick geometry "+i);
                    bool GreenAt(double x,double y)
                    {
                        int ix=(int)Math.Round(x),iy=(int)Math.Round(y);
                        Require(ix>0&&iy>0&&ix<b.Width-1&&iy<b.Height-1,"control outside plot");
                        return Near(b.GetPixel(ix,iy),Green);
                    }
                    Require(GreenAt(q.X,q.Y)&&!GreenAt(q.X,q.Y-dy)&&!GreenAt(q.X,q.Y+dy),"brick/control at "+i);
                    foreach(double fx in new[]{-.25,.25})foreach(double fy in new[]{-.25,.25})Require(GreenAt(q.X+fx*q.W,q.Y+fy*q.H),"hollow brick "+i);
                    for(int x=q.Left;x<=q.Right;x++)for(int y=q.Top;y<=q.Bottom;y++)Require(Near(b.GetPixel(x,y),Green),"nonrectangular brick "+i);
                }
                return r;
            }
        }

        [DllImport("user32")]private static extern uint GetWindowThreadProcessId(IntPtr w,out int pid);
        [DllImport("user32")]private static extern uint GetDpiForWindow(IntPtr w);
        [DllImport("user32")]private static extern bool GetWindowRect(IntPtr w,out RectNative r);
        [DllImport("user32")]private static extern bool MoveWindow(IntPtr w,int x,int y,int width,int height,bool repaint);
        [DllImport("user32")]private static extern IntPtr GetWindow(IntPtr w,uint command);
        [DllImport("user32")]private static extern bool IsWindowVisible(IntPtr w);
        [DllImport("user32")]private static extern IntPtr GetForegroundWindow();
        [DllImport("user32")]private static extern bool SetCursorPos(int x,int y);
        [DllImport("user32")]private static extern IntPtr MonitorFromPoint(Point p,uint flags);
        [DllImport("user32")]private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [StructLayout(LayoutKind.Sequential)]private struct RectNative{public int L,T,R,B;public Rectangle Rect=>Rectangle.FromLTRB(L,T,R,B);}
        private IntPtr oldDpi;
        private static void Until(Func<bool> condition,string what,int limit=WaitMs)
        {
            var clock=Stopwatch.StartNew();
            while(clock.ElapsedMilliseconds<limit)
            {
                if(condition()&&clock.ElapsedMilliseconds<=limit)return;
                int remaining=limit-(int)clock.ElapsedMilliseconds;if(remaining>0)Thread.Sleep(Math.Min(Interval,remaining));
            }
            throw new TimeoutException("T10: "+what);
        }
        // The approved pre-host ownership/job proof does not exist. These are unconditional
        // stop gates, not test-time permissions or an environment-variable escape hatch.
        // In a later approved revision the host must already belong to the dedicated,
        // kill-on-close, non-breakaway job; the same retained ownership must control timeout.
        internal static void RequireVerifiedPreHostJob() =>
            throw new InvalidOperationException("T10 BLOCKED: dedicated pre-host job ownership and isolation are not verified; no desktop launch.");
        private static FlaUI.Core.Application LaunchInProvenJob(ProcessStartInfo start) =>
            throw new InvalidOperationException("T10 BLOCKED: no approved owned-job launch provider.");
        private void Start()
        {
            RequireVerifiedPreHostJob();
            Qualify();
            Require(Environment.UserInteractive&&Process.GetCurrentProcess().SessionId!=0,"interactive desktop required");
            var other=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe));
            try{Require(other.Length==0,"another StockAnalyzer instance exists");}finally{foreach(var p in other)p.Dispose();}
            Seed();
            oldDpi=SetThreadDpiAwarenessContext((IntPtr)(-4));Require(oldDpi!=IntPtr.Zero,"no per-monitor DPI awareness");
            var start=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=root};
            foreach(var key in new[]{"SA_UI_TESTS_ENABLED","SA_AI2_T10_DESKTOP","SA_UI_TEST_DATA_ROOT","SA_E2E_APP_PATH","STOCK_ANALYZER_PATH","TEMP","TMP","SA_AI2_T10_CASE","SA_AI2_T10_ROOT","SA_AI2_T10_SNAPSHOT","SA_AI2_T10_NONCE"})start.Environment[key]=Env(key);
            var clock=Stopwatch.StartNew();int limit=which==RenkoCase?15000:10000;
            app=LaunchInProvenJob(start);
            automation=new UIA3Automation();
            Until(()=>!app.HasExited&&app.MainWindowHandle!=IntPtr.Zero,"window creation",Math.Max(0,limit-(int)clock.ElapsedMilliseconds));
            var h=app.MainWindowHandle;
            GetWindowThreadProcessId(h,out int pid);Require(pid==app.ProcessId&&GetDpiForWindow(h)==96,"window identity or DPI");
            window=automation.FromHandle(h).AsWindow();window.Patterns.Window.Pattern.SetWindowVisualState(WindowVisualState.Normal);
            Require(GetWindowRect(h,out var initial),"no window bounds");
            var mon=MonitorFromPoint(new(initial.L,initial.T),0);
            Require(mon!=IntPtr.Zero&&MonitorFromPoint(new(initial.L+1279,initial.T+899),0)==mon,"1280x900 must fit one monitor");
            Require(MoveWindow(h,initial.L,initial.T,1280,900,true),"size window");
            Until(()=>GetWindowRect(h,out var r)&&r.Rect.Size==new Size(1280,900),"verify 1280x900");
            window.Focus();
        }
        // A future approved implementation must retain the unique owned job independent of any
        // potentially blocked launch operation. This disabled candidate cannot acquire a child.
        internal void StopOwnedChild() => Require(app==null,"no approved owned-child teardown");
        public void Dispose()
        {
            try{StopOwnedChild();}finally{automation?.Dispose();app?.Dispose();foreach(var h in pins)h.Dispose();if(oldDpi!=IntPtr.Zero)SetThreadDpiAwarenessContext(oldDpi);}
        }
        private bool Shown(AutomationElement a)=>a.IsAvailable&&!a.IsOffscreen&&a.Properties.ProcessId.ValueOrDefault==app!.ProcessId&&a.BoundingRectangle.Width>0&&a.BoundingRectangle.Height>0;
        private AutomationElement Single(AutomationElement owner,Func<AutomationElement,bool> match,string why)
        {
            AutomationElement? result=null;
            Until(()=>{var a=owner.FindAllDescendants().Where(e=>Shown(e)&&match(e)).ToArray();Require(a.Length<=1,"ambiguous "+why);return (result=a.SingleOrDefault())!=null;},why);
            return result!;
        }
        private AutomationElement Id(AutomationElement owner,string id)=>Single(owner,e=>e.AutomationId==id,id);
        private void Invoke(AutomationElement e){Require(Shown(e)&&e.IsEnabled,"disabled action "+e.AutomationId);e.Patterns.Invoke.Pattern.Invoke();}
        private static string Value(AutomationElement e)=>e.Patterns.Value.PatternOrDefault?.Value.ValueOrDefault??e.Name;
        private void Park()
        {
            var t=Id(window,"Menu_Tools").BoundingRectangle;
            Require(SetCursorPos(t.Left+1,t.Top+1),"cursor parking");
        }
        private void SelectSymbol()
        {
            var entry=Single(window,e=>e.ControlType==ControlType.Edit&&e.BoundingRectangle.Width>=100&&e.BoundingRectangle.Top<window.BoundingRectangle.Top+80,"toolbar symbol editor");
            entry.AsTextBox().Text=Symbol;
            var candidate=Single(window,e=>e.ControlType==ControlType.ListItem&&(e.Name==Symbol||e.FindAllDescendants().Any(c=>Shown(c)&&c.Name==Symbol)),Symbol+" candidate");
            candidate.Patterns.SelectionItem.Pattern.Select();
            var chart=Id(window,"ChartTypeComboBox").AsComboBox();chart.Select("Candlestick");Until(()=>chart.SelectedItem?.Name=="Candlestick","Candlestick");
            var day=Id(window,"Timeframe_Daily").AsRadioButton();if(day.IsChecked!=true)day.Click();Until(()=>day.IsChecked==true,"D1");
            var tab=Single(window,e=>e.ControlType==ControlType.TabItem&&e.Name=="Data","Data tab");tab.Patterns.SelectionItem.Pattern.Select();
            var market=Single(window,e=>e.ControlType==ControlType.ComboBox&&e.AsComboBox().SelectedItem?.Name=="Market Data","Market Data category");Require(Shown(market),"category");
            Park();
        }
        private void ObserveMarket(bool renko)
        {
            const string category="Market Data";
            object? observed=null;
            var canvas=Id(window,"ChartCanvas").BoundingRectangle;
            Until(()=>
            {
                var menus=window.FindAllDescendants().Where(e=>Shown(e)&&e.ControlType==ControlType.ComboBox&&
                    e.AsComboBox().SelectedItem?.Name==category&&e.BoundingRectangle.Left>=canvas.Right).ToArray();
                Require(menus.Length<=1,"ambiguous Market Data selector");
                if(menus.Length==0)return false;
                var menu=menus[0];
                for(var panel=menu.Parent;panel!=null;panel=panel.Parent)
                {
                    var bounds=panel.BoundingRectangle;
                    if(!Shown(panel)||bounds.IntersectsWith(canvas)||bounds.Left<canvas.Right)break;
                    var all=panel.FindAllDescendants().Where(e=>Shown(e)&&e.ControlType==ControlType.Text).ToArray();
                    var labels=all.Where(e=>e.Name=="Close").ToArray();
                    Require(labels.Length<=1,"ambiguous market Close");
                    var symbols=all.Where(e=>e.Name==Symbol).ToArray();
                    Require(symbols.Length<=1,"ambiguous market symbol");
                    if(labels.Length!=1||symbols.Length!=1)continue;
                    var label=labels[0];
                    AutomationElement[] Siblings(AutomationElement e)=>e.Parent.FindAllChildren().Where(x=>Shown(x)&&x.ControlType==ControlType.Text&&bounds.Contains(x.BoundingRectangle)).ToArray();
                    AutomationElement? Right(AutomationElement e)
                    {
                        var b=e.BoundingRectangle;
                        var values=Siblings(e).Where(c=>c.BoundingRectangle.Left>=b.Right&&Math.Abs((c.BoundingRectangle.Top+c.BoundingRectangle.Bottom)-(b.Top+b.Bottom))<=4).ToArray();
                        Require(values.Length<=1,"ambiguous market row "+e.Name);return values.SingleOrDefault();
                    }
                    var value=Right(label);if(value==null||!decimal.TryParse(value.Name,System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.GetCultureInfo("en-US"),out decimal p)||p!=130m)return false;
                    var count=all.Where(x=>x.Name=="Count:").ToArray();
                    Require(count.Length<=1,"ambiguous Count label");
                    if(count.Length!=(renko?1:0))return false;
                    var countValue=renko?Right(count.Single()):null;
                    if(renko&&countValue?.Name!="29")return false;
                    var dates=Siblings(symbols[0]).Where(t=>DateTime.TryParse(t.Name,System.Globalization.CultureInfo.GetCultureInfo("en-US"),System.Globalization.DateTimeStyles.None,out var dt)&&
                        (dt.Date==new DateTime(2024,3,4)||renko&&dt.Date==new DateTime(2024,3,1))).ToArray();
                    Require(dates.Length<=1,"ambiguous latest date");if(dates.Length!=1)return false;
                    observed=new{symbol=Symbol,date=dates[0].Name,close=value.Name,count=countValue?.Name,panel=bounds,
                        closeLabel=label.BoundingRectangle,closeValue=value.BoundingRectangle,countLabel=renko?count.Single().BoundingRectangle:(Rectangle?)null,countRow=countValue?.BoundingRectangle};
                    return true;
                }
                return false;
            },"same-pid Market Data panel/latest close and Count");
            Record("market",observed!);
        }

        private Window Manager()
        {
            var tools=Id(window,"Menu_Tools");tools.Patterns.ExpandCollapse.Pattern.Expand();
            var menu=Single(window,e=>e.AutomationId=="Menu_IndicatorSettings","indicator settings menu");
            Invoke(menu);Window? d=null;
            Until(()=>{var list=window.ModalWindows.Where(w=>Shown(w)).ToArray();Require(list.Length<=1,"ambiguous dialog");return (d=list.SingleOrDefault())!=null;},"owned manager");
            return d!;
        }
        private AutomationElement[] Rows(Window d)
        {
            var list=Id(d,"Settings_ActiveIndicatorList");
            var rows=list.FindAllChildren(e=>e.ByControlType(ControlType.ListItem));
            Require(rows.All(Shown)&&list.Patterns.Scroll.PatternOrDefault?.VerticallyScrollable.ValueOrDefault!=true,"virtualized active rows");
            return rows;
        }
        private void AssertNoSubWindowRows(Window d)
        {
            var sub=Id(d,"Settings_SubWindowIndicatorList");
            var rows=sub.FindAllChildren(e=>e.ByControlType(ControlType.ListItem));
            Require(rows.Length==0&&sub.Patterns.Scroll.PatternOrDefault?.VerticallyScrollable.ValueOrDefault!=true,"unverified volume/sub-window indicator set");
            Record("sub-window",new{count=0,volume=false});
        }
        private object ReadSmaControls(Window d,bool library)
        {
            // Match only exact, visible controls in this dialog. Fixture readback alone cannot prove that the UI restored them.
            var sourceLabel=Single(d,e=>e.ControlType==ControlType.Text&&e.Name=="Price Type","displayed price-type label");
            var sourceCombo=Single(sourceLabel.Parent,e=>e.ControlType==ControlType.ComboBox,"displayed source").AsComboBox();
            Require(sourceCombo.SelectedItem?.Name=="Close","SMA source must be Close");
            var colorLabel=Single(d,e=>e.ControlType==ControlType.Text&&e.Name=="Main Color","displayed main color");
            var style=Single(colorLabel.Parent,e=>e.ControlType==ControlType.ComboBox,"MainSeriesRenderStyleComboBox").AsComboBox();
            Require(style.SelectedItem?.Name=="Line","SMA stroke is not demonstrably solid");
            var swatch=Single(colorLabel.Parent,e=>e!=colorLabel&&
                Value(e).Equals("#FFFF29D8",StringComparison.OrdinalIgnoreCase),"displayed opaque SMA color");
            var stroke=Single(d,e=>e.ControlType==ControlType.Slider&&e.Patterns.RangeValue.PatternOrDefault?.Value.ValueOrDefault==3,"displayed SMA thickness 3");
            Require(Shown(swatch)&&Shown(stroke),"hidden style/color");
            return new{library,source=sourceCombo.SelectedItem!.Name,lineStyle=style.SelectedItem!.Name,color=Value(swatch),thickness=stroke.Patterns.RangeValue.Pattern.Value.Value};
        }

        private void VerifyRow(Window d)
        {
            var rows=Rows(d);Require(rows.Length==1,"expected one new row");
            var r=rows.Single();Require(r.Name==Row||r.FindAllDescendants().Count(e=>Shown(e)&&e.Name==Row)==1,"unexpected added indicator");
            r.Patterns.SelectionItem.Pattern.Select();
            Require(Id(d,"Settings_SelectedIndicatorTitle").Name==Row&&Single(r,e=>e.ControlType==ControlType.CheckBox,"enabled checkbox").AsCheckBox().IsChecked==true,"selected/enabled indicator");
            Record("active",new{count=rows.Length,name=Row,enabled=true,preset=ReadSmaControls(d,false)});
            AssertNoSubWindowRows(d);
        }
        private void CloseManager(Window d){Invoke(Id(d,"Settings_OkButton"));Until(()=>window.ModalWindows.All(w=>!Shown(w)),"manager closure");Park();}
        private void AddSma()
        {
            var d=Manager();Invoke(Id(d,"Tab_Active"));Require(Rows(d).Length==0,"nonempty initial row set");AssertNoSubWindowRows(d);
            Record("active-before",new{count=0});Invoke(Id(d,"Tab_Library"));
            Id(d,"Library_SearchBox").AsTextBox().Text=Name;
            var catalog=Id(d,"Library_CatalogList");
            var r=Single(catalog,e=>e.ControlType==ControlType.ListItem&&(e.Name==Name||e.FindAllDescendants().Any(t=>Shown(t)&&t.ControlType==ControlType.Text&&t.Name==Name)),"unique catalog SMA");
            r.Patterns.SelectionItem.Pattern.Select();Require(r.Patterns.SelectionItem.Pattern.IsSelected.Value,"catalog selection");
            var period=Single(d,e=>e.ControlType==ControlType.Spinner&&e.Patterns.RangeValue.PatternOrDefault?.Value.ValueOrDefault==5,"restored period 5");
            Require(Shown(period)&&Single(d,e=>e.ControlType==ControlType.Text&&e.Name==Row,"long SMA preview").Name==Row&&Single(d,e=>e.ControlType==ControlType.CheckBox&&e.Name=="Use Short Name","short-name setting").AsCheckBox().IsChecked==false,"library SMA preview");Record("library-preset",ReadSmaControls(d,true));Invoke(Id(d,"Library_AddActiveButton"));Invoke(Id(d,"Tab_Active_Lib"));VerifyRow(d);CloseManager(d);
        }

        [DllImport("user32")]private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32")]private static extern int ReleaseDC(IntPtr h,IntPtr dc);
        [DllImport("user32")]private static extern bool ScreenToClient(IntPtr h,ref Point pt);
        [DllImport("gdi32")]private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32")]private static extern IntPtr CreateCompatibleBitmap(IntPtr dc,int w,int h);
        [DllImport("gdi32")]private static extern IntPtr SelectObject(IntPtr dc,IntPtr bitmap);
        [DllImport("gdi32")]private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32")]private static extern bool DeleteObject(IntPtr h);
        [DllImport("gdi32")]private static extern bool BitBlt(IntPtr to,int x,int y,int w,int h,IntPtr from,int sx,int sy,uint op);
        [DllImport("gdi32")]private static extern int GetDIBits(IntPtr dc,IntPtr bmp,uint start,uint n,IntPtr pixels,ref Header info,uint mode);
        [StructLayout(LayoutKind.Sequential)]private struct Header{public uint Size;public int W,H;public ushort Planes,Bpp;public uint Compression,ImageSize;public int Xppm,Yppm;public uint Used,Important;}
        private AutomationElement? canvas;
        private SKBitmap Capture()
        {
            var control=canvas??=Id(window,"ChartCanvas");var full=control.BoundingRectangle;var h=app!.MainWindowHandle;
            Require(Shown(control)&&GetForegroundWindow()==h&&GetDpiForWindow(h)==96,"chart not foreground/96 DPI");
            canvasBounds??=full;Require(full==canvasBounds&&full.Height>120&&full.Width>230,"chart geometry changed");
            // Margins are the persisted product-default margins; do not move the ROI in response to image colours.
            var roi=Rectangle.FromLTRB(full.Left+(int)StockAnalyzer.Core.ChartConstants.MarginLeft+1,full.Top+(int)StockAnalyzer.Core.ChartConstants.MarginTop+2,
                full.Right-(int)StockAnalyzer.Core.ChartConstants.MarginRight-1,full.Bottom-(int)StockAnalyzer.Core.ChartConstants.MarginBottom-1);
            void Uncovered(){Require(GetForegroundWindow()==h,"foreground changed");for(var z=GetWindow(h,3);z!=IntPtr.Zero;z=GetWindow(z,3))
                if(IsWindowVisible(z)&&GetWindowRect(z,out var r))Require(!r.Rect.IntersectsWith(roi),"chart covered by another window");}
            Uncovered();
            var ancestors=new List<AutomationElement>();for(var parent=control;parent!=null;parent=parent.Parent)ancestors.Add(parent);
            var covered=window.FindAllDescendants().Where(e=>Shown(e)&&e.BoundingRectangle.IntersectsWith(roi)&&!ancestors.Any(a=>a.Equals(e))).ToArray();
            Require(covered.Length==0,"unexpected visible UIA overlay intersects plot");
            Point origin=roi.Location;Require(ScreenToClient(h,ref origin),"cannot locate plot");
            var src=GetDC(h);Require(src!=IntPtr.Zero,"no application surface");var dest=CreateCompatibleDC(src);var bmp=CreateCompatibleBitmap(src,roi.Width,roi.Height);
            try
            {
                Require(dest!=IntPtr.Zero&&bmp!=IntPtr.Zero,"no plot surface");
                var old=SelectObject(dest,bmp);Require(old!=IntPtr.Zero&&old!=(IntPtr)(-1),"invalid surface");
                try{Require(BitBlt(dest,0,0,roi.Width,roi.Height,src,origin.X,origin.Y,0x00CC0020),"copy application chart");}
                finally{SelectObject(dest,old);}
                var frame=new SKBitmap(roi.Width,roi.Height,SKColorType.Bgra8888,SKAlphaType.Opaque);
                try{var info=new Header{Size=40,W=roi.Width,H=-roi.Height,Planes=1,Bpp=32};
                    Require(GetDIBits(src,bmp,0,(uint)roi.Height,frame.GetPixels(),ref info,0)==roi.Height,"incomplete plot");
                    Uncovered();return frame;}
                catch{frame.Dispose();throw;}
            }
            finally{if(bmp!=IntPtr.Zero)DeleteObject(bmp);if(dest!=IntPtr.Zero)DeleteDC(dest);ReleaseDC(h,src);}
        }
        private static void Png(SKBitmap b,string path){using var img=SKImage.FromBitmap(b);using var bytes=img.Encode(SKEncodedImageFormat.Png,100);
            using var dst=new FileStream(path,FileMode.CreateNew);bytes.SaveTo(dst);}
        private void Frame<T>(string state,Func<SKBitmap,T> test)
        {
            var timer=Stopwatch.StartNew();string? previous=null,error=null;long at=0;
            byte[]? lastSafePlot=null;
            while(timer.ElapsedMilliseconds<WaitMs)
            {
                using var b=Capture();
                try
                {
                    var dark=StockAnalyzer.Core.Theme.ThemeColors.Dark.ChartBackground;
                    int darkSamples=0;
                    for(int i=1;i<=5;i++)for(int j=1;j<=5;j++)
                    {
                        var c=b.GetPixel(i*b.Width/6,j*b.Height/6);
                        if(c.Red==dark.R&&c.Green==dark.G&&c.Blue==dark.B)darkSamples++;
                    }
                    Require(darkSamples>0,"no fixed Dark chart background");
                    var observed=test(b);
                    string hash=Convert.ToHexString(SHA256.HashData(b.GetPixelSpan()));
                    if(previous==hash&&timer.ElapsedMilliseconds-at>=Interval&&timer.ElapsedMilliseconds<=WaitMs)
                    {
                        Png(b,Path.Combine(evidence,state+".png"));
                        using var mask=new SKBitmap(b.Width,b.Height);
                        for(int y=0;y<b.Height;y++)for(int x=0;x<b.Width;x++){var c=b.GetPixel(x,y);mask.SetPixel(x,y,
                            ImageOracle.Near(c,ImageOracle.Pink)?ImageOracle.Pink:ImageOracle.Near(c,ImageOracle.Green)?ImageOracle.Green:
                            ImageOracle.Near(c,ImageOracle.Blue)?ImageOracle.Blue:SKColors.Black);}
                        Png(mask,Path.Combine(evidence,state+"-mask.png"));var f=canvasBounds!.Value;
                        Record(state,new{canvas=new[]{f.Left,f.Top,f.Width,f.Height},plot=new[]{f.Left+(int)StockAnalyzer.Core.ChartConstants.MarginLeft+1,f.Top+2,b.Width,b.Height},
                            excludedMargins=new[]{(int)StockAnalyzer.Core.ChartConstants.MarginLeft+1,2,(int)StockAnalyzer.Core.ChartConstants.MarginRight+1,(int)StockAnalyzer.Core.ChartConstants.MarginBottom+1},
                            excludedUiOverlayCount=0,hash,observed});return;
                    }
                    previous=hash;at=timer.ElapsedMilliseconds;
                }
                catch(InvalidOperationException e)
                {
                    previous=null;error=e.Message;
                    using var image=SKImage.FromBitmap(b);using var encoded=image.Encode(SKEncodedImageFormat.Png,100);
                    lastSafePlot=encoded.ToArray();
                }
                int remaining=WaitMs-(int)timer.ElapsedMilliseconds;if(remaining>0)Thread.Sleep(Math.Min(Interval,remaining));
            }
            if(lastSafePlot!=null)
            {
                using var file=new FileStream(Path.Combine(evidence,state+"-failed.png"),FileMode.CreateNew);
                file.Write(lastSafePlot);
            }
            Record(state+"-failure",new{deadlineMs=WaitMs,error});
            throw new TimeoutException(state+": "+error);
        }
        internal void Run()
        {
            Start();SelectSymbol();ObserveMarket(false);
            var initialManager=Manager();Invoke(Id(initialManager,"Tab_Active"));Require(Rows(initialManager).Length==0,"initial base overlays");AssertNoSubWindowRows(initialManager);CloseManager(initialManager);
            Anchors? anchors=null;
            Frame("A",b=>{anchors=ImageOracle.Calibrate(b);var samples=ImageOracle.SmaSamples(b,anchors);Require(samples.All(n=>n==0)&&ImageOracle.Bodies(b,c=>ImageOracle.Near(c,ImageOracle.Green)).Count==0,"initial lines/bricks");return new{anchors,samples,points=ImageOracle.SmaProbes(b,anchors)};});
            if(which==RenkoCase)
            {
                var combo=Id(window,"ChartTypeComboBox").AsComboBox();combo.Select("Renko");Until(()=>combo.SelectedItem?.Name=="Renko","Renko selected");Park();
                Frame("B",b=>{var boxes=ImageOracle.Bricks(b);double dy=(boxes[0].Y-boxes[^1].Y)/28d;
                    return boxes.Select(q=>new{bbox=q,center=new[]{q.X,q.Y},
                        interior=new[]{new[]{q.X-q.W*.25,q.Y-q.H*.25},new[]{q.X+q.W*.25,q.Y-q.H*.25},new[]{q.X-q.W*.25,q.Y+q.H*.25},new[]{q.X+q.W*.25,q.Y+q.H*.25}},
                        controls=new[]{new[]{q.X,q.Y-dy},new[]{q.X,q.Y+dy}}}).ToArray();});ObserveMarket(true);
                combo.Select("Candlestick");Until(()=>combo.SelectedItem?.Name=="Candlestick","return candlesticks");Park();ObserveMarket(false);
                Frame("A-return",b=>{var a=ImageOracle.Calibrate(b);Require(a.X.SequenceEqual(anchors!.X)&&a.Top.SequenceEqual(anchors.Top)&&
                    ImageOracle.Bodies(b,c=>ImageOracle.Near(c,ImageOracle.Green)).Count==0,"candlestick state not restored");return a;});return;
            }
            AddSma();
            if(which==AddCase){var manager=Manager();Invoke(Id(manager,"Tab_Active"));VerifyRow(manager);CloseManager(manager);return;}
            Frame("B",b=>{var a=anchors!;var samples=ImageOracle.SmaSamples(b,a);Require(samples.All(n=>n==3),"SMA5 failed at a predicted interval");
                for(int i=0;i<64;i++)
                {
                    int x=(int)Math.Round(a.X[i]),y=(int)Math.Round(a.Top[i]);var c=b.GetPixel(x,y);
                    // On B only: the magenta line can obscure the candle. Use the baseline transform; never refit to B.
                    Require(Enumerable.Range(Math.Max(0,y-1),Math.Min(5,b.Height-Math.Max(0,y-1))).Any(k=>ImageOracle.Near(b.GetPixel(x,k),ImageOracle.Pink)
                        ||ImageOracle.Near(b.GetPixel(x,k),ImageOracle.Blue)|| (i>=62&&Math.Abs(b.GetPixel(x,k).Blue-c.Blue)<=1&&c.Blue>c.Red+24&&c.Blue>c.Green+10)),"missing positioned candle "+i);
                }
                return new{samples,points=ImageOracle.SmaProbes(b,a)};});
            var d=Manager();Invoke(Id(d,"Tab_Active"));VerifyRow(d);
            var checkbox=Single(Rows(d).Single(),e=>e.ControlType==ControlType.CheckBox,"active SMA").AsCheckBox();checkbox.IsChecked=false;
            Require(checkbox.IsChecked==false,"disable SMA");CloseManager(d);
            Frame("A-return",b=>{var a=ImageOracle.Calibrate(b);Require(a.X.SequenceEqual(anchors!.X)&&a.Top.SequenceEqual(anchors.Top),"candle positions changed");
                var samples=ImageOracle.SmaSamples(b,anchors);Require(samples.All(n=>n==0),"disabled SMA remains");return new{samples,points=ImageOracle.SmaProbes(b,anchors)};});
        }
    }

}
