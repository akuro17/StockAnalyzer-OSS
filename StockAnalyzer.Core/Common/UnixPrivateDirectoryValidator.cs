using System;
using System.IO;
using System.Runtime.InteropServices;

namespace StockAnalyzer.Core.Common;

internal readonly record struct UnixDirEntry(bool Exists, bool IsDirectory, bool IsSymlink, uint OwnerUid, UnixFileMode Mode);

/// <summary>
/// Single source of truth for Unix ESC-04 B private directory validation across execution sandboxes and Python IPC endpoints.
/// When <c>XDG_RUNTIME_DIR</c> is present, invalid, malformed, or unverifiable states fail closed without OS-temp fallback;
/// only absence permits fallback under the OS temporary root, requiring matching UID, mode 0700, directory type, and no symlinks.
/// </summary>
internal static class UnixPrivateDirectoryValidator
{
    public const UnixFileMode RequiredUnixMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    public static bool IsValidUnixAbsolutePath(string? path)
        => !string.IsNullOrWhiteSpace(path)
           && !path.Contains('\0')
           && !path.Contains('\\')
           && string.Equals(path, path.Trim(), StringComparison.Ordinal)
           && path.StartsWith('/');

    public static string NormalizeUnixPath(string path)
    {
        string trimmed = path.TrimEnd('/');
        return trimmed.Length == 0 ? "/" : trimmed;
    }

    public static string JoinUnixPath(string parent, string child)
        => parent == "/" ? "/" + child : parent + "/" + child;

    public static string ResolveEsc04BBaseRoot(
        string? xdgRuntimeDir,
        string osTempRoot,
        uint currentUid,
        Func<string, UnixDirEntry> inspect,
        Func<string, IOException> createError)
    {
        if (currentUid == uint.MaxValue)
        {
            throw createError("POSIX effective UID is unavailable.");
        }

        if (xdgRuntimeDir is not null)
        {
            if (!IsValidUnixAbsolutePath(xdgRuntimeDir))
            {
                throw createError("XDG_RUNTIME_DIR is present but empty or malformed.");
            }

            string fullXdg = NormalizeUnixPath(xdgRuntimeDir);
            UnixDirEntry xdgMeta = inspect(fullXdg);
            if (!xdgMeta.Exists || !xdgMeta.IsDirectory || xdgMeta.IsSymlink || xdgMeta.OwnerUid != currentUid || xdgMeta.Mode != RequiredUnixMode)
            {
                throw createError("XDG_RUNTIME_DIR failed UID, mode 0700, directory, or symlink verification.");
            }

            return fullXdg;
        }

        if (!IsValidUnixAbsolutePath(osTempRoot))
        {
            throw createError("OS temporary root is unavailable for fallback private directory.");
        }

        string normalizedTemp = NormalizeUnixPath(osTempRoot);
        UnixDirEntry tempMeta = inspect(normalizedTemp);
        if (!tempMeta.Exists || !tempMeta.IsDirectory || tempMeta.IsSymlink)
        {
            throw createError("OS temporary root failed directory or symlink verification.");
        }

        return normalizedTemp;
    }

    public static void EnsureExclusiveUnixDirectory(
        string directoryPath,
        uint currentUid,
        Func<string, UnixDirEntry> inspect,
        Action<string> createPrivateDir,
        Func<string, IOException> createError)
    {
        UnixDirEntry meta = inspect(directoryPath);
        if (!meta.Exists)
        {
            createPrivateDir(directoryPath);
            meta = inspect(directoryPath);
        }

        if (!meta.Exists || !meta.IsDirectory || meta.IsSymlink || meta.OwnerUid != currentUid || meta.Mode != RequiredUnixMode)
        {
            throw createError("Private Unix directory failed UID, mode 0700, directory, or symlink verification.");
        }
    }

    public static UnixDirEntry InspectEntry(string path)
    {
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            bool isSymlink = info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0;
            UnixFileMode mode = OperatingSystem.IsWindows() ? UnixFileMode.None : File.GetUnixFileMode(path);
            uint uid = GetFileOwnerUid(path);
            return new UnixDirEntry(true, IsDirectory: false, isSymlink, uid, mode);
        }

        if (Directory.Exists(path))
        {
            var info = new DirectoryInfo(path);
            bool isSymlink = info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0;
            UnixFileMode mode = OperatingSystem.IsWindows() ? UnixFileMode.None : File.GetUnixFileMode(path);
            uint uid = GetFileOwnerUid(path);
            return new UnixDirEntry(true, IsDirectory: true, isSymlink, uid, mode);
        }

        // Handle non-regular files such as AF_UNIX sockets or dangling symlinks via lstat on supported POSIX targets.
        if (!OperatingSystem.IsWindows() && TryLstatFallback(path, out UnixDirEntry lstatEntry))
        {
            return lstatEntry;
        }

        if (!OperatingSystem.IsWindows() && Path.Exists(path))
        {
            var info = new FileInfo(path);
            bool isSymlink = info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0;
            UnixFileMode mode = File.GetUnixFileMode(path);
            return new UnixDirEntry(true, IsDirectory: false, isSymlink, uint.MaxValue, mode);
        }

        return new UnixDirEntry(false, false, false, uint.MaxValue, UnixFileMode.None);
    }

    public static void CreatePrivateDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path, RequiredUnixMode);
            File.SetUnixFileMode(path, RequiredUnixMode);
        }
    }

    public static uint GetEffectiveUserId()
        => NativeMethods.GetEffectiveUserId();

    public static uint GetFileOwnerUid(string path)
        => NativeMethods.TryLstatUnix(path, out _, out uint uid)
            ? uid
            : uint.MaxValue;

    /// <summary>True only for an ordinary Unix file, using the existing no-follow native metadata lookup.</summary>
    internal static bool IsRegularFile(string path)
    {
        const uint fileTypeMask = 0xF000;
        const uint regularFile = 0x8000;
        if (string.IsNullOrEmpty(path) || path.Contains('\0')) return false;
        try
        {
            return NativeMethods.TryLstatUnix(path, out uint mode, out _) &&
                (mode & fileTypeMask) == regularFile;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or
            BadImageFormatException or PlatformNotSupportedException or MarshalDirectiveException)
        {
            return false;
        }
    }

    private static bool TryLstatFallback(string path, out UnixDirEntry entry)
    {
        if (NativeMethods.TryLstatUnix(path, out uint stMode, out uint stUid))
        {
            const uint S_IFMT = 0xF000;
            const uint S_IFDIR = 0x4000;
            const uint S_IFLNK = 0xA000;
            uint kind = stMode & S_IFMT;
            bool isDir = kind == S_IFDIR;
            bool isSymlink = kind == S_IFLNK;
            UnixFileMode mode = (UnixFileMode)(stMode & 0x0FFF);
            entry = new UnixDirEntry(true, isDir, isSymlink, stUid, mode);
            return true;
        }

        entry = default;
        return false;
    }

    private static class NativeMethods
    {
        [DllImport("libc", EntryPoint = "geteuid", SetLastError = true)]
        public static extern uint GetEffectiveUserId();

        [StructLayout(LayoutKind.Sequential)]
        private struct LinuxStatX64
        {
            public ulong st_dev;
            public ulong st_ino;
            public ulong st_nlink;
            public uint st_mode;
            public uint st_uid;
            public uint st_gid;
            private readonly ulong _pad0;
            public ulong st_rdev;
            public long st_size;
            public long st_blksize;
            public long st_blocks;
            public long st_atime;
            public long st_atime_nsec;
            public long st_mtime;
            public long st_mtime_nsec;
            public long st_ctime;
            public long st_ctime_nsec;
            private readonly long _reserved0;
            private readonly long _reserved1;
            private readonly long _reserved2;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LinuxStatArm64
        {
            public ulong st_dev;
            public ulong st_ino;
            public uint st_mode;
            public uint st_nlink;
            public uint st_uid;
            public uint st_gid;
            public ulong st_rdev;
            private readonly ulong _pad1;
            public long st_size;
            public int st_blksize;
            private readonly int _pad2;
            public long st_blocks;
            public long st_atime;
            public long st_atime_nsec;
            public long st_mtime;
            public long st_mtime_nsec;
            public long st_ctime;
            public long st_ctime_nsec;
            private readonly uint _unused4;
            private readonly uint _unused5;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DarwinStat64
        {
            public int st_dev;
            public ushort st_mode;
            public ushort st_nlink;
            public ulong st_ino;
            public uint st_uid;
            public uint st_gid;
            public int st_rdev;
            public long st_atime_sec;
            public long st_atime_nsec;
            public long st_mtime_sec;
            public long st_mtime_nsec;
            public long st_ctime_sec;
            public long st_ctime_nsec;
            public long st_birthtime_sec;
            public long st_birthtime_nsec;
            public long st_size;
            public long st_blocks;
            public int st_blksize;
            public uint st_flags;
            public uint st_gen;
            public int st_lspare;
            public long st_qspare0;
            public long st_qspare1;
        }

        [DllImport("libc", EntryPoint = "lstat", SetLastError = true)]
        private static extern int LinuxLstatX64(string path, out LinuxStatX64 stat);

        [DllImport("libc", EntryPoint = "lstat", SetLastError = true)]
        private static extern int LinuxLstatArm64(string path, out LinuxStatArm64 stat);

        [DllImport("libc", EntryPoint = "lstat", SetLastError = true)]
        private static extern int DarwinArm64Lstat(string path, out DarwinStat64 stat);

        [DllImport("libc", EntryPoint = "lstat$INODE64", SetLastError = true)]
        private static extern int DarwinX64Lstat(string path, out DarwinStat64 stat);

        public static bool TryLstatUnix(string path, out uint mode, out uint uid)
        {
            if (OperatingSystem.IsLinux())
            {
                if (RuntimeInformation.ProcessArchitecture == Architecture.X64 && LinuxLstatX64(path, out LinuxStatX64 x64) == 0)
                {
                    mode = x64.st_mode;
                    uid = x64.st_uid;
                    return true;
                }

                if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 && LinuxLstatArm64(path, out LinuxStatArm64 arm64) == 0)
                {
                    mode = arm64.st_mode;
                    uid = arm64.st_uid;
                    return true;
                }
            }
            else if (OperatingSystem.IsMacOS())
            {
                if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64 && DarwinArm64Lstat(path, out DarwinStat64 arm64) == 0)
                {
                    mode = arm64.st_mode;
                    uid = arm64.st_uid;
                    return true;
                }

                if (RuntimeInformation.ProcessArchitecture == Architecture.X64 && DarwinX64Lstat(path, out DarwinStat64 x64) == 0)
                {
                    mode = x64.st_mode;
                    uid = x64.st_uid;
                    return true;
                }
            }

            mode = 0;
            uid = uint.MaxValue;
            return false;
        }
    }
}
