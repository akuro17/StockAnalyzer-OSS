using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Avalonia.Services.Drawing;

/// <summary>
/// Service managing icon discovery from Data\Drawings\Icon, group categorization (root + 1st level subfolders),
/// and thread-safe decoding and caching for .ico, .icns, .png, .svg.
/// </summary>
public class IconDrawingService : IIconDrawingService
{
    public const string AllGroupKey = "ALL";

    public static readonly string[] SupportedExtensions = [".ico", ".icns", ".png", ".svg"];

    private readonly ILogger<IconDrawingService> _logger;
    private readonly string? _customRootDir;
    private readonly ConcurrentDictionary<string, (SKBitmap? Skia, global::Avalonia.Media.Imaging.Bitmap? Avalonia)> _imageCache = new(StringComparer.OrdinalIgnoreCase);

    // DrawBitmap creates a transient SKImage wrapper. A prepared development
    // bitmap instead has a service-owned image for the lifetime of that bitmap.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SKBitmap, SKImage> _preparedImages = new();

    private readonly object _lock = new();
    private List<IconGroupInfo> _groups = new();
    private List<IconItemInfo> _allIcons = new();
    private bool _isInitialized;

    public IconItemInfo? ActiveIcon { get; set; }

    // Acquisition diagnostics; count only actual branch entries, not simulated filesystem operations.
    private int _rootResolutions, _checkoutChecks, _scans, _primarySnapshots, _sourceChecks, _outputChecks, _decodes;
    internal (int Roots, int Checkouts, int Scans, int Primary, int Source, int Output, int Decodes) AcquisitionCounts =>
        (_rootResolutions, _checkoutChecks, _scans, _primarySnapshots, _sourceChecks, _outputChecks, _decodes);

    public IconDrawingService(ILogger<IconDrawingService>? logger = null, string? rootDirectory = null)
    {
        _logger = logger ?? NullLogger<IconDrawingService>.Instance;
        _customRootDir = rootDirectory;
    }

    private void EnsureInitialized(RootResolution? knownRoot = null)
    {
        if (_isInitialized) return;
        lock (_lock)
        {
            if (_isInitialized) return;
            ScanIcons(knownRoot);
            _isInitialized = true;
        }
    }

    public void Refresh()
    {
        lock (_lock)
        {
            _imageCache.Clear();
            ScanIcons();
            _isInitialized = true;
        }
    }

    public IReadOnlyList<IconGroupInfo> GetGroups()
    {
        EnsureInitialized();
        return _groups;
    }

    public IReadOnlyList<IconItemInfo> GetIcons(string? groupKey = null)
    {
        EnsureInitialized();

        if (string.IsNullOrEmpty(groupKey) || groupKey == AllGroupKey)
        {
            return _allIcons;
        }

        return _allIcons.Where(i => string.Equals(i.GroupKey, groupKey, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public SKBitmap? GetSkiaBitmap(string relativeOrFullPath)
    {
        return GetResolvedSkiaBitmap(ResolveFullPath(relativeOrFullPath));
    }

    internal SKBitmap? GetSkiaBitmap(string path, RootResolution? knownRoot)
        => GetResolvedSkiaBitmap(ResolveFullPath(path, knownRoot));

    private SKBitmap? GetResolvedSkiaBitmap(string? fullPath)
    {
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return null;
        return _imageCache.GetOrAdd(fullPath, LoadImagePair).Skia;
    }

    public global::Avalonia.Media.Imaging.Bitmap? GetAvaloniaBitmap(string relativeOrFullPath)
    {
        var fullPath = ResolveFullPath(relativeOrFullPath);
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return null;

        var cached = _imageCache.GetOrAdd(fullPath, LoadImagePair);
        return cached.Avalonia;
    }

    private const string ArrowGroup = "Arrow";
    private volatile Dictionary<string, (IconItemInfo Item, string Source)> _fallback = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _developmentArrows;

    private sealed record PrimarySvgSnapshot(
        string GroupKey, bool CanProveAbsence, HashSet<string> PresentIds, Dictionary<string, IconItemInfo> UniqueItems);

    private static bool IsSvgPath(string path) =>
        string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase);

    private static bool IsDeveloperArrowSvgId(string id) =>
        IsSvgPath(id) && string.Equals(Path.GetDirectoryName(id), ArrowGroup, StringComparison.OrdinalIgnoreCase);

    private string? GetDeveloperCheckout(string? checkout)
    {
        if (checkout == null) return null;
        System.Threading.Interlocked.Increment(ref _checkoutChecks);
        try
        {
            if (!File.Exists(Path.Combine(checkout, "StockAnalyzer.sln")) ||
                PathDiscovery.HasReparsePointOrSymlinkInChain(Path.Combine(checkout, "StockAnalyzer.sln"))) return null;
            return checkout;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    // The ordinary scanner remains authoritative outside the developer Arrow SVG path.
    // Inside it, publishing and resolving both use the same primary entry snapshot and rule.
    private void AddMissingArrows(string root, string? checkout, List<IconGroupInfo> groups, List<IconItemInfo> icons)
    {
        var fallback = new Dictionary<string, (IconItemInfo Item, string Source)>(StringComparer.OrdinalIgnoreCase);
        _fallback = new(StringComparer.OrdinalIgnoreCase);
        _developmentArrows = checkout != null;
        if (checkout == null) return;

        var primary = ReadPrimarySvgSnapshot(root);
        var developerItems = new List<IconItemInfo>();
        // The old first-level scan can stop at an unrelated inaccessible directory.
        // Reconstruct only these eligible SVG items directly from the shared snapshot.
        icons.RemoveAll(i => IsDeveloperArrowSvgId(i.RelativePath));
        if (primary != null)
        {
            foreach (var id in primary.UniqueItems.Keys)
                if (TryResolvePrimarySvg(primary, id, out var current) && current != null)
                    developerItems.Add(current);
        }

        if (primary?.CanProveAbsence == true)
        {
            try
            {
                string source = StandardSourceDirectory(checkout);
                string output = StandardOutputDirectory(AppContext.BaseDirectory);
                if (!PathDiscovery.HasReparsePointOrSymlinkInChain(source) && !PathDiscovery.HasReparsePointOrSymlinkInChain(output))
                {
                    System.Threading.Interlocked.Increment(ref _sourceChecks);
                    var allowed = UniqueSvgFiles(source);
                    System.Threading.Interlocked.Increment(ref _outputChecks);
                    foreach (var (name, path) in UniqueSvgFiles(output))
                    {
                        string id = Path.Combine(primary.GroupKey, name);
                        if (!allowed.TryGetValue(name, out var sourcePath) ||
                            !TryResolvePrimarySvg(primary, id, out var current) || current != null) continue;
                        var item = new IconItemInfo(id, path, Path.GetFileNameWithoutExtension(name), primary.GroupKey);
                        fallback.Add(id, (item, sourcePath));
                        developerItems.Add(item);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // Access denied is not an empty source or output directory.
                _logger.LogDebug(ex, "Skipping unavailable standard drawing icons");
            }
        }

        groups.RemoveAll(g => string.Equals(g.Key, ArrowGroup, StringComparison.OrdinalIgnoreCase) &&
            !icons.Any(i => string.Equals(i.GroupKey, g.Key, StringComparison.Ordinal)) &&
            !developerItems.Any(i => string.Equals(i.GroupKey, g.Key, StringComparison.Ordinal)));
        MergeDeveloperItems(groups, icons, developerItems);
        _fallback = fallback;
    }

    private static int CompareIconId(IconItemInfo a, IconItemInfo b)
    {
        int group = StringComparer.OrdinalIgnoreCase.Compare(Path.GetDirectoryName(a.RelativePath), Path.GetDirectoryName(b.RelativePath));
        return group != 0 ? group : StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath);
    }

    private static void MergeDeveloperItems(List<IconGroupInfo> groups, List<IconItemInfo> icons, List<IconItemInfo> added)
    {
        if (added.Count == 0) return;
        foreach (var group in added.Select(i => i.GroupKey).Distinct(StringComparer.Ordinal)
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase))
        {
            if (groups.Any(g => string.Equals(g.Key, group, StringComparison.Ordinal))) continue;
            int pos = groups.FindIndex(g => !g.IsAll && StringComparer.OrdinalIgnoreCase.Compare(g.Key, group) > 0);
            groups.Insert(pos < 0 ? groups.Count : pos, new IconGroupInfo(group, group, false));
        }
        added.Sort(CompareIconId);
        var merged = new List<IconItemInfo>(icons.Count + added.Count);
        int next = 0;
        foreach (var old in icons)
        {
            while (next < added.Count && CompareIconId(added[next], old) < 0)
                merged.Add(added[next++]);
            merged.Add(old);
        }
        while (next < added.Count) merged.Add(added[next++]);
        // Preserve the original relative order of all legacy non-target items.
        icons.Clear();
        icons.AddRange(merged);
    }

    private static IEnumerable<IGrouping<string, T>> GroupSvgEntries<T>(IEnumerable<T> entries, Func<T, string> id) =>
        entries.Where(e => IsSvgPath(id(e))).GroupBy(id, StringComparer.OrdinalIgnoreCase);

    // This reducer receives ALL physical entry kinds for developer Arrow SVG IDs,
    // including directories and links. Non-SVG icons keep the old scanner contract.
    internal static HashSet<string> ExcludeAmbiguousArrowIds(List<IconItemInfo> icons)
    {
        var ambiguous = GroupSvgEntries(icons.Where(i => IsDeveloperArrowSvgId(i.RelativePath)), i => i.RelativePath)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ambiguous.Count > 0)
            icons.RemoveAll(i => ambiguous.Contains(i.RelativePath));
        return ambiguous;
    }

    private PrimarySvgSnapshot? ReadPrimarySvgSnapshot(string root)
    {
        System.Threading.Interlocked.Increment(ref _primarySnapshots);
        try
        {
            if (PathDiscovery.HasReparsePointOrSymlinkInChain(root)) return null;
            var dirs = Directory.GetFileSystemEntries(root)
                .Where(p => string.Equals(Path.GetFileName(p), ArrowGroup, StringComparison.OrdinalIgnoreCase)).ToArray();
            var entries = new List<IconItemInfo>();
            foreach (var dir in dirs)
            {
                if (!Directory.Exists(dir) || PathDiscovery.HasReparsePointOrSymlinkInChain(dir)) return null;
                string group = Path.GetFileName(dir);
                foreach (var path in Directory.GetFileSystemEntries(dir))
                {
                    if (!IsSvgPath(path)) continue;
                    string id = Path.Combine(group, Path.GetFileName(path));
                    entries.Add(new IconItemInfo(id, path, Path.GetFileNameWithoutExtension(path), group));
                }
            }
            // Preserve every present name before rejecting ambiguous/non-regular/unreadable candidates.
            var present = entries.Select(i => i.RelativePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ExcludeAmbiguousArrowIds(entries);
            return new(dirs.Length == 1 ? Path.GetFileName(dirs[0]) : ArrowGroup, dirs.Length <= 1,
                present, entries.ToDictionary(i => i.RelativePath, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    // True with a non-null item = unique readable primary. True with null = proven
    // absence. False = ambiguous, inaccessible or unsuitable; never substitute it.
    private static bool TryResolvePrimarySvg(PrimarySvgSnapshot? snapshot, string id, out IconItemInfo? primary)
    {
        primary = null;
        if (snapshot == null) return false;
        if (snapshot.UniqueItems.TryGetValue(id, out var candidate))
        {
            if (!CanUseStandardSvgFile(candidate.FullPath)) return false;
            primary = candidate;
            return true;
        }
        return snapshot.CanProveAbsence && !snapshot.PresentIds.Contains(id);
    }

    private static bool IsOrdinarySvgFile(string path)
    {
        var attributes = File.GetAttributes(path);
        return (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
            (OperatingSystem.IsWindows() || UnixPrivateDirectoryValidator.IsRegularFile(path));
    }

    private static bool CanUseStandardSvgFile(string path)
    {
        try
        {
            if (PathDiscovery.HasReparsePointOrSymlinkInChain(path) || !IsOrdinarySvgFile(path)) return false;
            // Check read access without decoding: a readable but malformed SVG remains an item.
            using var input = File.OpenRead(path);
            _ = input.ReadByte();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static Dictionary<string, string> UniqueSvgFiles(string directory) =>
        GroupSvgEntries(Directory.GetFileSystemEntries(directory), p => Path.GetFileName(p))
            .Where(g => g.Count() == 1 && CanUseStandardSvgFile(g.First()))
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    private static string? CurrentUniqueSvgFile(string directory, string name)
    {
        try
        {
            if (PathDiscovery.HasReparsePointOrSymlinkInChain(directory)) return null;
            var candidates = GroupSvgEntries(Directory.GetFileSystemEntries(directory)
                .Where(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase)), p => Path.GetFileName(p))
                .SingleOrDefault();
            return candidates != null && candidates.Count() == 1 && CanUseStandardSvgFile(candidates.First())
                ? candidates.First() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static string StandardSourceDirectory(string checkout) =>
        Path.Combine(checkout, "StockAnalyzer.Avalonia", "Assets", "Icons", "Drawings", PathDiscovery.DrawingIconFolderName, ArrowGroup);

    private static string StandardOutputDirectory(string baseDirectory) =>
        Path.GetFullPath(Path.Combine(baseDirectory, StockAnalyzer.Core.Drawing.DrawingFileNames.FolderName, PathDiscovery.DrawingIconFolderName, ArrowGroup));

    private const string IconRoot = StockAnalyzer.Core.Drawing.DrawingFileNames.FolderName + "/" + PathDiscovery.DrawingIconFolderName;

    // Retained only by the owning object's deferred acquisition. Never shared across environments.
    internal readonly record struct RootResolution(string Directory, string? Checkout, string BaseDirectory, bool Isolated, bool DeferredCreate, bool CheckoutChecked = false);

    private RootResolution GetRootDirectory(bool readOnly = false)
    {
        System.Threading.Interlocked.Increment(ref _rootResolutions);
        string baseDirectory = AppContext.BaseDirectory;
        bool isolated = Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable) == "1";
        if (_customRootDir != null) return new(_customRootDir, null, baseDirectory, isolated, false);
        string? checkout;
        string directory = readOnly
            ? PathDiscovery.ResolveDataPathWithoutCreating(null, IconRoot, null, null, out checkout)
            : PathDiscovery.ResolveDataPath(null, IconRoot, null, out checkout);
        return new(directory, checkout, baseDirectory, isolated, readOnly);
    }

    private RootResolution ValidateCheckout(RootResolution root)
        => root.CheckoutChecked ? root : root with { Checkout = GetDeveloperCheckout(root.Checkout), CheckoutChecked = true };

    private RootResolution ConsumeRoot(RootResolution? prepared)
    {
        if (prepared is not { } root || root.BaseDirectory != AppContext.BaseDirectory ||
            root.Isolated != (Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable) == "1"))
            return GetRootDirectory();
        if (root.DeferredCreate)
        {
            PathDiscovery.CreateResolvedDataPath(root.Directory);
            root = root with { DeferredCreate = false };
        }
        return root;
    }

    private readonly record struct PathRequest(string Root, string Candidate, bool InRoot, string? ArrowId);

    private static bool IsEmptyOrUnc(string? path) =>
        string.IsNullOrWhiteSpace(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
        path.StartsWith("//", StringComparison.Ordinal);

    private bool TryNormalize(string path, RootResolution root, out PathRequest request)
    {
        request = default;
        string rootDir;
        string candidate;
        try
        {
            rootDir = Path.GetFullPath(root.Directory);
            candidate = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(rootDir, path));
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }

        string prefix = rootDir.EndsWith(Path.DirectorySeparatorChar) ? rootDir : rootDir + Path.DirectorySeparatorChar;
        bool inRoot = candidate.StartsWith(prefix, PathDiscovery.PathComparison);
        bool absolute = Path.IsPathRooted(path);
        if ((absolute && inRoot) || _customRootDir != null || root.Isolated)
        {
            request = new(rootDir, candidate, inRoot, null);
            return inRoot;
        }
        if (!inRoot && (!Path.IsPathFullyQualified(path) || path.Split('/', '\\').Contains("..")))
            return false;

        string id = inRoot ? Path.GetRelativePath(rootDir, candidate) : Path.Combine(ArrowGroup, Path.GetFileName(candidate));
        string? arrowId = IsDeveloperArrowSvgId(id) ? id : null;
        request = new(rootDir, candidate, inRoot, arrowId);
        return inRoot || arrowId != null;
    }

    // Only eligible development IDs acquire an image here. A distribution retains the
    // root decision for its ordinary first image load, without creating Data or decoding yet.
    internal bool TryPrepareBitmap(string path, out SKBitmap? bitmap, out SKImage? image, out RootResolution? deferredRoot)
    {
        bitmap = null;
        image = null;
        deferredRoot = null;
        if (IsEmptyOrUnc(path) || _customRootDir != null ||
            Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable) == "1")
            return false;
        bool absolute = Path.IsPathRooted(path);
        if (absolute ? !Path.IsPathFullyQualified(path) :
            !path.Contains(Path.DirectorySeparatorChar) && !path.Contains(Path.AltDirectorySeparatorChar)) return false;

        // This is only a lexical possibility check, not path authorization or
        // filesystem discovery. Dot/parent segments can change the final extension.
        // TryNormalize below remains authoritative using the actual icon root.
        try
        {
            string normalized = Path.GetFullPath(path, AppContext.BaseDirectory);
            if (!IsSvgPath(normalized)) return false;
            string? directory = Path.GetDirectoryName(normalized);
            if (absolute ? !string.Equals(directory, StandardOutputDirectory(AppContext.BaseDirectory), PathDiscovery.PathComparison) :
                !string.Equals(Path.GetFileName(directory), ArrowGroup, StringComparison.OrdinalIgnoreCase)) return false;
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
        RootResolution root;
        try { root = GetRootDirectory(readOnly: true); }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
        if (!TryNormalize(path, root, out var request) || request.ArrowId == null || root.Checkout == null)
        {
            deferredRoot = root;
            return false;
        }
        root = ValidateCheckout(root);
        if (root.Checkout == null)
        {
            deferredRoot = root;
            return false;
        }
        root = ConsumeRoot(root);
        bitmap = GetResolvedSkiaBitmap(ResolveNormalized(request, root));
        if (bitmap != null) image = _preparedImages.GetValue(bitmap, static value => SKImage.FromBitmap(value));
        return true;
    }

    internal string? ResolveFullPath(string? relativeOrFullPath) => ResolveFullPath(relativeOrFullPath, null);

    private string? ResolveFullPath(string? path, RootResolution? knownRoot)
    {
        if (IsEmptyOrUnc(path)) return null;
        RootResolution root;
        try { root = ConsumeRoot(knownRoot); }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
        return TryNormalize(path!, root, out var request) ? ResolveNormalized(request, root) : null;
    }

    private string? ResolveNormalized(PathRequest request, RootResolution root)
    {
        if (request.ArrowId is not { } id) return request.InRoot ? request.Candidate : null;
        root = ValidateCheckout(root);
        if (root.Checkout is not { } checkout) return request.InRoot ? request.Candidate : null;
        EnsureInitialized(root);
        if (!TryResolvePrimarySvg(ReadPrimarySvgSnapshot(request.Root), id, out var primary)) return null;
        if (primary != null) return request.InRoot ? primary.FullPath : null;
        // Relative saved IDs use current eligibility, while a full output
        // filename must still be an entry the legacy list allowed, not a new
        // arbitrary absolute path. Both must pass current access/uniqueness.
        string? listedSource = null;
        if (!request.InRoot)
        {
            if (!_fallback.TryGetValue(id, out var standard) ||
                !string.Equals(standard.Item.FullPath, request.Candidate, PathDiscovery.PathComparison)) return null;
            listedSource = standard.Source;
        }

        string name = Path.GetFileName(id);
        System.Threading.Interlocked.Increment(ref _sourceChecks);
        string? source = CurrentUniqueSvgFile(StandardSourceDirectory(checkout), name);
        if (source == null || (listedSource != null && !string.Equals(source, listedSource, PathDiscovery.PathComparison))) return null;
        System.Threading.Interlocked.Increment(ref _outputChecks);
        string? output = CurrentUniqueSvgFile(StandardOutputDirectory(root.BaseDirectory), name);
        if (output == null || (!request.InRoot && !string.Equals(output, request.Candidate, PathDiscovery.PathComparison))) return null;
        return output;
    }

    private (SKBitmap? Skia, global::Avalonia.Media.Imaging.Bitmap? Avalonia) LoadImagePair(string fullPath)
    {
        System.Threading.Interlocked.Increment(ref _decodes);
        if (!File.Exists(fullPath)) return (null, null);

        var ext = Path.GetExtension(fullPath);
        if (string.IsNullOrEmpty(ext) || !SupportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
        {
            return (null, null);
        }

        try
        {
            SKBitmap? skBitmap = null;

            if (ext.Equals(".svg", StringComparison.OrdinalIgnoreCase))
            {
                skBitmap = SvgIconDecoder.RenderToSkBitmap(fullPath);
            }
            else if (ext.Equals(".icns", StringComparison.OrdinalIgnoreCase))
            {
                var pngBytes = IcnsDecoder.ExtractLargestPng(fullPath);
                if (pngBytes != null && pngBytes.Length > 0)
                {
                    using var ms = new MemoryStream(pngBytes);
                    skBitmap = SKBitmap.Decode(ms);
                }
            }
            else // .png, .ico
            {
                skBitmap = SKBitmap.Decode(fullPath);
            }

            if (skBitmap == null) return (null, null);

            // Create Avalonia Bitmap from encoded PNG of the SKBitmap
            global::Avalonia.Media.Imaging.Bitmap? avaloniaBitmap = null;
            using (var image = SKImage.FromBitmap(skBitmap))
            using (var data = image.Encode(SKEncodedImageFormat.Png, 100))
            using (var ms = new MemoryStream())
            {
                data.SaveTo(ms);
                ms.Position = 0;
                avaloniaBitmap = new global::Avalonia.Media.Imaging.Bitmap(ms);
            }

            return (skBitmap, avaloniaBitmap);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to decode icon at {FullPath}", fullPath);
            return (null, null);
        }
    }

    private void ScanIcons(RootResolution? knownRoot = null)
    {
        System.Threading.Interlocked.Increment(ref _scans);
        var root = ValidateCheckout(ConsumeRoot(knownRoot));
        var rootDir = root.Directory;
        try
        {
            if (!Directory.Exists(rootDir))
            {
                Directory.CreateDirectory(rootDir);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create or verify icon root directory at {RootDir}", rootDir);
            _fallback = new(StringComparer.OrdinalIgnoreCase);
            _developmentArrows = root.Checkout != null;
            if (_developmentArrows && ActiveIcon is { } selected && IsDeveloperArrowSvgId(selected.RelativePath))
                ActiveIcon = null;
            _groups = new List<IconGroupInfo> { new(AllGroupKey, "All Icons", true) };
            _allIcons = new List<IconItemInfo>();
            return;
        }

        var groups = new List<IconGroupInfo>();
        var icons = new List<IconItemInfo>();

        var allDisplayName = LocalizationManager.Instance["Icon_AllIcons"];
        if (string.IsNullOrWhiteSpace(allDisplayName) || allDisplayName.StartsWith("["))
        {
            allDisplayName = "すべてのアイコン";
        }
        groups.Add(new IconGroupInfo(AllGroupKey, allDisplayName, true));

        // 1. Root level files
        try
        {
            var rootFiles = Directory.EnumerateFiles(rootDir)
                .Where(f => SupportedExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);

            foreach (var file in rootFiles)
            {
                var fileName = Path.GetFileNameWithoutExtension(file);
                var relPath = Path.GetFileName(file);
                icons.Add(new IconItemInfo(relPath, file, fileName, AllGroupKey));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enumerate root icon files in {RootDir}", rootDir);
        }

        // 2. 1st-level subdirectories only (ignore deeper directories)
        try
        {
            var subDirs = Directory.EnumerateDirectories(rootDir)
                .OrderBy(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase);

            foreach (var subDir in subDirs)
            {
                var folderName = Path.GetFileName(subDir);
                if (string.IsNullOrWhiteSpace(folderName)) continue;

                var subFiles = Directory.EnumerateFiles(subDir)
                    .Where(f => SupportedExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (subFiles.Count > 0)
                {
                    groups.Add(new IconGroupInfo(folderName, folderName, false));

                    foreach (var file in subFiles)
                    {
                        var fileName = Path.GetFileNameWithoutExtension(file);
                        var relPath = Path.Combine(folderName, Path.GetFileName(file));
                        icons.Add(new IconItemInfo(relPath, file, fileName, folderName));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enumerate icon subdirectories in {RootDir}", rootDir);
        }

        AddMissingArrows(rootDir, root.Checkout, groups, icons);
        _groups = groups;
        _allIcons = icons;

        if (ActiveIcon is { } active)
        {
            if (_developmentArrows && IsDeveloperArrowSvgId(active.RelativePath))
                ActiveIcon = _allIcons.FirstOrDefault(i => string.Equals(i.RelativePath, active.RelativePath, StringComparison.OrdinalIgnoreCase));
            else if (!_allIcons.Any(i => string.Equals(i.RelativePath, active.RelativePath, StringComparison.OrdinalIgnoreCase)))
                ActiveIcon = null;
        }
    }
}
