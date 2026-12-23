using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Core.Drawing;

/// <summary>Per-key, cooperating-process drawing snapshot guard. Only a user-authorized group adoption owns the three-file exchange.</summary>
internal sealed class GroupAdoptionFileTransaction
{
    private const int Limit = 1024 * 1024;
    private const string Suffix = ".group-adopt.";
    private readonly string[] _paths;
    private readonly string _key;
    private readonly string _mutexName;
    private string M => _paths[0] + Suffix + "swap";
    private string C => _paths[0] + Suffix + "committed";
    private string T => M + ".tmp";
    private string Tmp(int i) => _paths[i] + Suffix + "tmp";
    private string Bak(int i) => _paths[i] + Suffix + "bak";
    private string OldMarker => _paths[1] + ".swap";
    internal Action<string>? Boundary { get; set; }

    private GroupAdoptionFileTransaction(string u, string d, string l)
    {
        _paths = [Path.GetFullPath(u), Path.GetFullPath(d), Path.GetFullPath(l)];
        _key = Path.GetFileNameWithoutExtension(_paths[0]);
        string identity = OperatingSystem.IsWindows() ? _paths[0].ToUpperInvariant() : _paths[0];
        _mutexName = (OperatingSystem.IsWindows() ? @"Global\" : "") + "StockAnalyzer.Drawings." +
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    // Only filesystem paths already resolved and validated by the existing drawing filename resolver are supplied.
    internal static GroupAdoptionFileTransaction FromUserPath(string u)
    {
        string root = Path.GetDirectoryName(Path.GetFullPath(u))!;
        string key = Path.GetFileNameWithoutExtension(u);
        return new(u, Path.Combine(root, "AI", key + ".ai.json"), Path.Combine(root, "AI", "audit", key + ".audit.jsonl"));
    }

    internal static GroupAdoptionFileTransaction FromAiPath(string d, string l)
    {
        string root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(d))!)!;
        string name = Path.GetFileName(d);
        if (!name.EndsWith(".ai.json", StringComparison.Ordinal)) throw new IOException("Invalid resolved drawing path.");
        return new(Path.Combine(root, name[..^8] + ".json"), d, l);
    }

    private static bool Exists(string p)
    {
        try
        {
            var attr = File.GetAttributes(p);
            if ((attr & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) throw new IOException("Expected ordinary drawing file.");
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public readonly record struct Image(long Length, string? Digest)
    {
        public static Image Missing => new(-1, null);
        public static Image For(byte[]? data) => data == null ? Missing : new(data.LongLength, Convert.ToHexString(SHA256.HashData(data)));
        internal bool Valid(bool allowAbsent) => (allowAbsent && this == Missing) || (Length is >= 0 and <= Limit &&
            Digest is { Length: 64 } && Digest.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F'));
        internal string Encode() => this == Missing ? "-" : FormattableString.Invariant($"{Length}:{Digest}");
        internal static Image Parse(string s)
        {
            if (s == "-") return Missing;
            int split = s.IndexOf(':');
            if (split < 1 || !long.TryParse(s.AsSpan(0, split), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out long length)) throw new IOException("Invalid group marker length.");
            return new(length, s[(split+1)..]);
        }
    }

    internal bool MatchesAi(string d,string l)
    {
        var cmp=OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal;
        return string.Equals(_paths[1],Path.GetFullPath(d),cmp) && string.Equals(_paths[2],Path.GetFullPath(l),cmp);
    }
    internal static Image Observe(string path)
    {
        if(!Exists(path)) return Image.Missing;
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        return new(stream.Length,Convert.ToHexString(SHA256.HashData(stream)));
    }
    internal bool HasRecoveryMarker => Exists(M) || Exists(C) || Exists(T);
    internal Image CurrentUser => Identify(_paths[0]);
    private static Image Identify(string path)
    {
        if (!Exists(path)) return Image.Missing;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long n = fs.Length;
        if (n > Limit) throw new IOException("Drawing exceeds its snapshot limit.");
        return new(n, Convert.ToHexString(SHA256.HashData(fs)));
    }

    private static void SafeAncestors(string path)
    {
        string? d = Path.GetDirectoryName(path);
        while (d != null)
        {
            try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) throw new IOException("Indirect drawing root is not supported."); }
            catch (DirectoryNotFoundException) { }
            catch (FileNotFoundException) { }
            d = Path.GetDirectoryName(d);
        }
    }
    private bool HasStage() => Enumerable.Range(0,3).Any(i => Exists(Tmp(i)) || Exists(Bak(i)));
    internal void EnsureOrdinary(bool requireStablePair = false)
    {
        foreach (string path in _paths) SafeAncestors(path);
        if (Exists(M) || Exists(C) || Exists(T) || HasStage() || (requireStablePair && Exists(OldMarker)))
            throw new IOException("Drawing adoption is not available until an authorized writer resolves its transaction.");
    }

    // Named Mutex is thread-affine. All acquisition/release takes place in this one synchronous frame.
    internal R Guard<R>(Func<R> action, CancellationToken ct = default)
    {
        using var mutex = new Mutex(false, _mutexName);
        var sw = Stopwatch.StartNew();
        bool held = false;
        try
        {
            while (!held)
            {
                ct.ThrowIfCancellationRequested();
                try { held = mutex.WaitOne(50); } catch (AbandonedMutexException) { held = true; }
                if (!held && sw.ElapsedMilliseconds >= 5000) throw new IOException("Drawing transaction guard is busy.");
            }
            return action();
        }
        finally { if (held) mutex.ReleaseMutex(); }
    }

    internal Task<R> GuardAsync<R>(Func<Task<R>> action, CancellationToken ct = default)
        => Task.Run(() => Guard(() => action().GetAwaiter().GetResult(), ct), ct);

    internal sealed record Candidate(Image UserBase, byte[] User, Image DocumentBase, byte[] Document, Image AuditBase, byte[] Audit);
    private sealed record Evidence(Image[] Old, Image[] New);
    private void CheckTransactionRoot()
    {
        // Physical rename/replace semantics verified on local Windows NTFS. Do not claim equivalent cross-host/mount semantics.
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Group adoption needs a verified local filesystem.");
        foreach (var p in _paths)
        {
            SafeAncestors(p);
            if (p.StartsWith(@"\\", StringComparison.Ordinal) || !Directory.Exists(Path.GetDirectoryName(p))) throw new IOException("Drawing roots must exist locally.");
        }
        var drive = new DriveInfo(Path.GetPathRoot(_paths[0])!);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Ram) || !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Group adoption needs verified local NTFS semantics.");
        var expected = FromUserPath(_paths[0]);
        if (!expected._paths.SequenceEqual(_paths, StringComparer.OrdinalIgnoreCase)) throw new IOException("Drawing roots do not agree.");
    }

    // Call only inside the authorized GUI coordinator, after G, the AI service gate and the D.lock are acquired.
    internal void CommitUnderGuard(Candidate set, CancellationToken token = default)
    {
        CheckTransactionRoot();
        EnsureOrdinary(true);
        var old = new[] { set.UserBase, set.DocumentBase, set.AuditBase };
        byte[][] next = [set.User, set.Document, set.Audit];
        if (next.Any(v => v.Length > Limit)) throw new IOException("Group candidate exceeds its file limit.");
        var e = new Evidence(old, next.Select(Image.For).ToArray());
        for (int i=0; i<3; i++) if (!old[i].Valid(true) || Identify(_paths[i]) != old[i]) throw new IOException("Drawing base changed. Reload before adoption.");
        token.ThrowIfCancellationRequested();
        WriteNew(T, Encode(e)); Boundary?.Invoke("T");
        File.Move(T,M); Boundary?.Invoke("M");
        for (int i=0; i<3; i++)
        {
            token.ThrowIfCancellationRequested();
            Boundary?.Invoke("before-backup-" + i);
            if (old[i] != Image.Missing) CopyNew(_paths[i], Bak(i));
            Boundary?.Invoke("backup-" + i);
            WriteNew(Tmp(i), next[i]);
            if (Identify(Bak(i)) != old[i] || Identify(Tmp(i)) != e.New[i]) throw new IOException("Staging evidence mismatch.");
            Boundary?.Invoke("stage-" + i);
        }
        for (int i=0; i<3; i++)
        {
            token.ThrowIfCancellationRequested();
            Boundary?.Invoke("before-install-" + i);
            File.Move(Tmp(i), _paths[i], overwrite:old[i] != Image.Missing);
            Boundary?.Invoke("install-" + i);
        }
        CheckAll(e.New);
        token.ThrowIfCancellationRequested();
        File.Move(M,C);
        try { Boundary?.Invoke("C"); Clean(C); }
        catch(Exception error){throw new CommittedException(error);}
    }

    internal sealed class CommittedException(Exception inner):IOException("Group adoption committed; presentation or cleanup is unconfirmed.",inner);
    private byte[] Encode(Evidence e)
    {
        string[] role = ["U","D","L"];
        return Encoding.UTF8.GetBytes("1\n" + _key + "\n" + string.Join("\n",
            role.Select((r,i) => r + "|" + e.Old[i].Encode() + "|" + e.New[i].Encode())) + "\n");
    }
    private Evidence Decode(string marker)
    {
        using var f = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (f.Length is < 1 or > 2048) throw new IOException("Invalid group marker size.");
        byte[] bytes = new byte[(int)f.Length]; f.ReadExactly(bytes);
        var lines = Encoding.UTF8.GetString(bytes).Split('\n');
        string[] roles = ["U","D","L"];
        if (lines.Length != 6 || lines[0] != "1" || lines[1] != _key || lines[5] != "") throw new IOException("Invalid group marker.");
        var result = new Evidence(new Image[3], new Image[3]);
        for(int i=0;i<3;i++)
        {
            var parts=lines[i+2].Split('|');
            if(parts.Length!=3 || parts[0]!=roles[i]) throw new IOException("Invalid group role.");
            result.Old[i]=Image.Parse(parts[1]); result.New[i]=Image.Parse(parts[2]);
            if(!result.Old[i].Valid(true) || !result.New[i].Valid(false)) throw new IOException("Invalid group fingerprint.");
        }
        if (!bytes.AsSpan().SequenceEqual(Encode(result))) throw new IOException("Noncanonical group marker.");
        return result;
    }

    internal void RecoverUnderGuard()
    {
        CheckTransactionRoot();
        bool m=Exists(M), c=Exists(C), t=Exists(T);
        if (!m && !c)
        {
            if (HasStage()) throw new IOException("Orphan group staging files; original evidence retained.");
            if (t) { File.Delete(T); Boundary?.Invoke("clean-T"); }
            return;
        }
        if (m && c || t || Exists(OldMarker)) throw new IOException("Conflicting drawing transaction markers.");
        var e=Decode(m ? M : C);
        if(c) { CheckAll(e.New); Clean(C); return; }
        // No restoration before all live images and all required backups have been validated.
        var live = _paths.Select(Identify).ToArray();
        for(int i=0;i<3;i++)
        {
            if (live[i]!=e.Old[i] && (live[i]!=e.New[i] || Identify(Bak(i))!=e.Old[i]))
                throw new IOException("Unable to prove complete old drawing state; originals retained.");
        }
        for(int i=0;i<3;i++)
        {
            if(live[i]==e.Old[i]) continue;
            if(e.Old[i]==Image.Missing) File.Delete(_paths[i]);
            else
            {
                if(Exists(Tmp(i))) File.Delete(Tmp(i));
                CopyNew(Bak(i),Tmp(i));
                if(Identify(Tmp(i))!=e.Old[i]) throw new IOException("Drawing restoration evidence differs.");
                File.Move(Tmp(i),_paths[i],true);
            }
            Boundary?.Invoke("restore-" + i);
        }
        CheckAll(e.Old); Clean(M);
    }
    private void CheckAll(Image[] images)
    {
        for(int i=0;i<3;i++) if (Identify(_paths[i])!=images[i]) throw new IOException("Drawing generation could not be verified.");
    }
    private void Clean(string marker)
    {
        for(int i=0;i<3;i++)
        {
            if(Exists(Tmp(i))) File.Delete(Tmp(i));
            if(Exists(Bak(i))) File.Delete(Bak(i));
            Boundary?.Invoke("cleanup-" + i);
        }
        File.Delete(marker); Boundary?.Invoke("clean-marker");
    }
    private static void WriteNew(string path, byte[] bytes)
    {
        using var fs = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        fs.Write(bytes); fs.Flush(true);
    }
    private static void CopyNew(string source,string destination)
    {
        using var a = new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete);
        using var b = new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        a.CopyTo(b); b.Flush(true);
    }
}
