using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Constants;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Services;

/// <summary>Patch only the selected array. The general workspace save path can fall back to overwrite.</summary>
internal sealed class WatchlistWorkspaceStore(string path, ILogger<WatchlistWorkspaceStore> logger)
{
    internal string PathName { get; } = Path.GetFullPath(path);
    internal sealed record Snapshot(byte[] Bytes, WorkspaceSettings Settings, TickerGroupTree Tree);
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private string Backup => PathName + LayoutConstants.BackupWorkspaceExtension;

    internal void CheckPaths()
    {
        var file = new FileInfo(PathName);
        var directory = file.Directory!;
        // Mounted shares may be below the volume root on Unix.
        var drive = OperatingSystem.IsWindows() ? new DriveInfo(directory.Root.FullName) :
            DriveInfo.GetDrives().Where(d => d.Name == "/" ||
                PathName.StartsWith(Path.TrimEndingDirectorySeparator(d.Name) + "/", StringComparison.Ordinal))
                .MaxBy(d => d.Name.Length);
        if (PathName.StartsWith(@"\\", StringComparison.Ordinal) ||
            drive?.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram))
            throw new InvalidDataException();
        WorkspaceWriteLease.RejectLink(directory);
        WorkspaceWriteLease.RejectLink(file);
        WorkspaceWriteLease.RejectLink(new FileInfo(Backup));
    }

    private byte[] Read()
    {
        using var stream = AtomicJsonFile.OpenForRead(PathName);
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new WatchlistFailureException(WatchlistFailure.Busy);
        return bytes;
    }

    internal void EnsureUnchanged(byte[] original)
    {
        CheckPaths();
        try
        {
            if (Read().AsSpan().SequenceEqual(original)) return;
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        throw new WatchlistFailureException(WatchlistFailure.Busy);
    }

    internal async Task<Snapshot> LoadAsync(CancellationToken token)
    {
        var bytes = Read();
        var read = await new WorkspaceTolerantReader().ReadAsync(PathName, token).ConfigureAwait(false);
        EnsureUnchanged(bytes);
        if (read.Status != WorkspaceReadStatus.Ok || read.Settings == null || read.RequiresAutoSaveLock ||
            WorkspaceSettingsNormalizer.Normalize(read.Settings).Any(w => w.Severity == WorkspaceWarningSeverity.Lossy))
            throw new InvalidDataException();
        return Parse(bytes);
    }

    private static int Bom(byte[] bytes) => bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;

    private static Snapshot Parse(byte[] bytes)
    {
        int offset = Bom(bytes);
        using var json = JsonDocument.Parse(bytes.AsMemory(offset));
        CheckUniqueKeys(json.RootElement);
        var profiles = Property(json.RootElement, nameof(WorkspaceSettings.WatchlistProfiles));
        foreach (var profile in profiles.EnumerateArray())
        {
            _ = Property(profile, nameof(WatchlistProfile.Id)).GetGuid();
            _ = Property(profile, nameof(WatchlistProfile.Name)).GetString();
            var color = Property(profile, nameof(WatchlistProfile.Color)).GetString();
            if (!ValidColor(color, true)) throw new InvalidDataException();
            foreach (var item in Property(profile, nameof(WatchlistProfile.Items)).EnumerateArray())
            {
                var timestamp = Property(item, nameof(WatchlistItem.AddedAtUtc));
                string raw = timestamp.GetString() ?? throw new InvalidDataException();
                if (!(raw.EndsWith('Z') || raw.EndsWith("+00:00", StringComparison.Ordinal))
                    || timestamp.GetDateTimeOffset().Offset != TimeSpan.Zero) throw new InvalidDataException();
                _ = Property(item, nameof(WatchlistItem.Ticker)).GetString();
            }
        }
        using var serializer = new WorkspaceSerializationService();
        var settings = serializer.Deserialize(bytes.AsSpan(offset)) ?? throw new InvalidDataException();
        var ids = TickerGroupTree.Build(null, []).Nodes.Select(n => n.Id).ToHashSet();
        ids.Add(TickerGroupIds.UserSeries);
        foreach (var profile in settings.WatchlistProfiles)
            if (!ids.Add(profile.Id)) throw new InvalidDataException();
        foreach (var category in settings.CustomTickerCategories ?? [])
        {
            if (category == null || category.Id == Guid.Empty || !ids.Add(category.Id)) throw new InvalidDataException();
            foreach (var folder in category.Folders ?? [])
                if (folder == null || folder.Id == Guid.Empty || !ids.Add(folder.Id)) throw new InvalidDataException();
        }
        var filters = new Stack<FilterSettings>(settings.TagFilters ?? []);
        while (filters.TryPop(out var filter))
        {
            if (filter == null || filter.Id == Guid.Empty || !ids.Add(filter.Id)) throw new InvalidDataException();
            foreach (var child in filter.Children ?? []) filters.Push(child);
        }
        var tree = TickerGroupTree.Build(settings, []);
        return new(bytes, settings, tree);
    }

    internal static bool ValidColor(string? text, bool stored) =>
        text != null && (text.Length == 9 || (stored && text.Length == 7)) && text[0] == '#'
        && text.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    private static JsonElement Property(JsonElement obj, string key)
    {
        foreach (var property in obj.EnumerateObject())
            if (IgnoreCase.Equals(property.Name, key)) return property.Value;
        throw new InvalidDataException();
    }

    private static void CheckUniqueKeys(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(IgnoreCase);
            foreach (var p in value.EnumerateObject())
            {
                if (!keys.Add(p.Name)) throw new InvalidDataException();
                CheckUniqueKeys(p.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var element in value.EnumerateArray()) CheckUniqueKeys(element);
    }

    private static void SeekArray(ref Utf8JsonReader reader, string key)
    {
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            bool match = IgnoreCase.Equals(reader.GetString(), key);
            reader.Read();
            if (match && reader.TokenType == JsonTokenType.StartArray) return;
            reader.Skip();
        }
        throw new InvalidDataException();
    }

    internal static byte[] Stage(Snapshot original, WatchlistProfile target, bool create)
    {
        var old = original.Settings.WatchlistProfiles;
        var bytes = original.Bytes;
        int offset = Bom(bytes);
        var reader = new Utf8JsonReader(bytes.AsSpan(offset));
        reader.Read();
        SeekArray(ref reader, nameof(WorkspaceSettings.WatchlistProfiles));
        int start, end;
        using var patch = new MemoryStream();
        using (var writer = new Utf8JsonWriter(patch))
        {
            if (create)
            {
                reader.Skip();
                start = end = checked(offset + (int)reader.TokenStartIndex);
                if (old.Count > 0) patch.WriteByte((byte)',');
                writer.WriteStartObject();
                writer.WriteString(nameof(target.Id), target.Id);
                writer.WriteString(nameof(target.Name), target.Name);
                writer.WritePropertyName(nameof(target.Color));
                JsonSerializer.Serialize(writer, target.Color, WorkspaceSerializationService.SharedJsonOptions);
                writer.WriteBoolean(nameof(target.IsPortfolio), false);
                writer.WriteBoolean(nameof(target.IsUserSeriesList), false);
                writer.WritePropertyName(nameof(target.Items));
                writer.WriteStartArray();
                foreach (var item in target.Items) WriteItem(writer, item);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
            else
            {
                int index = old.FindIndex(p => p.Id == target.Id);
                if (index < 0) throw new InvalidDataException();
                for (int i = 0; i < index; i++) { reader.Read(); reader.Skip(); }
                reader.Read();
                SeekArray(ref reader, nameof(target.Items));
                start = checked(offset + (int)reader.TokenStartIndex);
                writer.WriteStartArray();
                int retained = 0;
                foreach (var item in old[index].Items)
                {
                    reader.Read();
                    int from = checked(offset + (int)reader.TokenStartIndex);
                    reader.Skip();
                    if (retained < target.Items.Count && ReferenceEquals(item, target.Items[retained]))
                    {
                        writer.WriteRawValue(bytes.AsSpan(from, checked(offset + (int)reader.BytesConsumed - from)), true);
                        retained++;
                    }
                }
                reader.Read();
                end = checked(offset + (int)reader.BytesConsumed);
                for (; retained < target.Items.Count; retained++) WriteItem(writer, target.Items[retained]);
                writer.WriteEndArray();
            }
        }
        var staged = new byte[checked(bytes.Length - (end - start) + (int)patch.Length)];
        bytes.AsSpan(0, start).CopyTo(staged);
        patch.GetBuffer().AsSpan(0, (int)patch.Length).CopyTo(staged.AsSpan(start));
        bytes.AsSpan(end).CopyTo(staged.AsSpan(start + (int)patch.Length));
        var after = Parse(staged);
        var actual = after.Settings.WatchlistProfiles.Single(p => p.Id == target.Id);
        if (!actual.IsWatchlist || actual.Name != target.Name || actual.Color != target.Color ||
            !actual.Items.SequenceEqual(target.Items) ||
            !original.Tree.Nodes.Select(n => (n.Id,n.Kind)).ToHashSet().IsSubsetOf(after.Tree.Nodes.Select(n => (n.Id,n.Kind))))
            throw new InvalidDataException();
        CheckMembership(after, actual);
        return staged;
    }

    internal static void CheckMembership(Snapshot snapshot, WatchlistProfile target)
    {
        var node = snapshot.Tree.Nodes.Single(n => n.Id == target.Id && n.Kind == TickerGroupKind.Watchlist);
        var keys = target.Items.Select(i => TickerSymbol.Canonicalize(i.Ticker)).ToHashSet(IgnoreCase);
        if (keys.Count != target.Items.Count || !keys.SetEquals(node.Members ?? [])) throw new InvalidDataException();
    }

    private static void WriteItem(Utf8JsonWriter writer, WatchlistItem item)
    {
        writer.WriteStartObject();
        writer.WriteString(nameof(item.Ticker), item.Ticker);
        writer.WriteString(nameof(item.AddedAtUtc), item.AddedAtUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        writer.WriteEndObject();
    }

    internal void Publish(byte[] original, byte[] staged, CancellationToken token)
    {
        string temp = PathName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool owned = false;
        try
        {
            token.ThrowIfCancellationRequested();
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                output.Write(staged);
                output.Flush(true);
            }
            EnsureUnchanged(original);
            token.ThrowIfCancellationRequested();
            try
            {
                File.Replace(temp, PathName, Backup);
                owned = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try
                {
                    byte[] current = Read();
                    if (current.AsSpan().SequenceEqual(original)) throw new WatchlistFailureException(WatchlistFailure.Unavailable);
                    if (current.AsSpan().SequenceEqual(staged) && File.ReadAllBytes(Backup).AsSpan().SequenceEqual(original)) return;
                }
                catch (Exception check) when (check is IOException or UnauthorizedAccessException) { }
                throw new WatchlistFailureException(WatchlistFailure.UnknownOutcome);
            }
        }
        finally
        {
            if (owned)
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { logger.LogWarning("Workspace staging file could not be removed."); }
            }
        }
    }
}
