using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Execution;

namespace StockAnalyzer.Core.Services;

/// <summary>Lossless edit of the application-folder Python:PythonPath leaf. No interpreter is started.</summary>
public sealed class ApplicationPythonPathSettingsStore(string filePath) : IApplicationPythonPathSettingsStore
{
    private const string Target = "Python:PythonPath";
    private const string Section = "Python";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly string _filePath = Path.GetFullPath(filePath);
    private readonly Func<string, Func<Stream, CancellationToken, Task>, CancellationToken, Task> _publish = AtomicFileWriter.WriteStreamAsync;
    internal ApplicationPythonPathSettingsStore(string filePath, Func<string, Func<Stream, CancellationToken, Task>, CancellationToken, Task> publish) : this(filePath)
        => _publish = publish;

    public ApplicationPythonPathSnapshot Read() => ReadDocument().Snapshot;

    public async Task<ApplicationPythonPathSnapshot> SaveAsync(string? path, ApplicationPythonPathSnapshot expected, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ct.ThrowIfCancellationRequested();
        string? desired = string.IsNullOrWhiteSpace(path) ? null : path;
        if (desired is not null && !ConfiguredPythonExecutableResolver.IsValidConfiguredPath(desired))
            throw new PythonPathSettingsException(PythonPathSettingsFailure.InvalidPath, "Use an existing absolute interpreter path without quotes or surrounding whitespace.");
        using (await SerializedPathGate.AcquireAsync(_filePath, ct).ConfigureAwait(false))
        {
            var current = ReadDocument();
            EnsureSame(expected, current.Snapshot);
            if (!current.Snapshot.Exists && desired is null) return current.Snapshot;
            byte[] proposed = current.Edit(desired);
            if (current.Bytes.AsSpan().SequenceEqual(proposed)) return current.Snapshot;
            var validated = Document.Parse(proposed, current.Snapshot);
            var beforeValues = current.Values.Where(p => !IsTargetOrEmptySection(p)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
            var afterValues = validated.Values.Where(p => !IsTargetOrEmptySection(p)).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
            if (beforeValues.Count != afterValues.Count || beforeValues.Any(p => !afterValues.TryGetValue(p.Key, out var value) || value != p.Value))
                throw Invalid("The edit would change another configuration value.");
            ct.ThrowIfCancellationRequested();
            // Recheck after staging, immediately before the shared atomic writer's publish step.
            // This cannot provide cross-process CAS against an uncooperative external editor.
            UnixFileMode? publishedMode = null;
            await _publish(_filePath, async (stream, token) =>
            {
                if (!OperatingSystem.IsWindows())
                {
                    // The shared writer opens an empty stage. Set and verify the original mode on
                    // its handle before any configuration content is written to that stage.
                    if (stream is not FileStream file || (current.Snapshot.Exists && current.Snapshot.UnixMode is null))
                        throw new IOException("The original Unix file mode cannot be safely preserved.");
                    var handle = file.SafeFileHandle;
                    publishedMode = current.Snapshot.UnixMode ?? (File.GetUnixFileMode(handle) & (UnixFileMode.UserRead | UnixFileMode.UserWrite));
                    File.SetUnixFileMode(handle, publishedMode.Value);
                    if (File.GetUnixFileMode(handle) != publishedMode)
                        throw new IOException("The staged configuration could not retain its Unix file mode.");
                    await stream.WriteAsync(proposed, token).ConfigureAwait(false);
                    await stream.FlushAsync(token).ConfigureAwait(false);
                    if (File.GetUnixFileMode(handle) != publishedMode)
                        throw new IOException("The staged configuration did not retain its Unix file mode after writing.");
                }
                else
                {
                    await stream.WriteAsync(proposed, token).ConfigureAwait(false);
                }
                EnsureSame(current.Snapshot, ReadDocument().Snapshot);
            }, ct).ConfigureAwait(false);
            // The commit succeeded. Never let subsequent cancellation or metadata-read failure hide it.
            return Snapshot(desired, true, proposed, publishedMode, desired is null, bestEffortMetadata: true);
        }
    }

    private static bool IsTargetOrEmptySection(KeyValuePair<string, string?> p) =>
        string.Equals(p.Key, Target, StringComparison.OrdinalIgnoreCase) ||
        (string.Equals(p.Key, Section, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(p.Value));

    private Document ReadDocument()
    {
        byte[] bytes;
        UnixFileMode? mode;
        try
        {
            using var input = AtomicJsonFile.OpenForRead(_filePath);
            using var output = new MemoryStream();
            input.CopyTo(output);
            bytes = output.ToArray();
            mode = OperatingSystem.IsWindows() ? null : File.GetUnixFileMode(input.SafeFileHandle);
        }
        catch (FileNotFoundException) { return Document.Missing; }
        catch (DirectoryNotFoundException) { return Document.Missing; }
        var document = Document.Parse(bytes, Snapshot(null, true, bytes, mode));
        return document;
    }

    private ApplicationPythonPathSnapshot Snapshot(string? path, bool exists, byte[] bytes, UnixFileMode? mode, bool isExplicitNull = false, bool bestEffortMetadata = false)
    {
        DateTime? created = null, written = null;
        try
        {
            var info = new FileInfo(_filePath);
            info.Refresh();
            if (info.Exists) { created = info.CreationTimeUtc; written = info.LastWriteTimeUtc; }
        }
        catch (Exception ex) when (bestEffortMetadata && ex is IOException or UnauthorizedAccessException) { }
        return new(path, exists, Convert.ToHexString(SHA256.HashData(bytes)), created, written, mode, isExplicitNull);
    }

    private static void EnsureSame(ApplicationPythonPathSnapshot expected, ApplicationPythonPathSnapshot actual)
    {
        if (expected.Exists != actual.Exists || expected.Version != actual.Version || expected.UnixMode != actual.UnixMode ||
            (expected.CreationUtc.HasValue && expected.CreationUtc != actual.CreationUtc) ||
            (expected.LastWriteUtc.HasValue && expected.LastWriteUtc != actual.LastWriteUtc))
            throw new PythonPathSettingsException(PythonPathSettingsFailure.Conflict, "Configuration changed. Reopen Settings to reload it, then retry.");
    }

    private static PythonPathSettingsException Invalid(string message, Exception? inner = null) =>
        new(PythonPathSettingsFailure.InvalidDocument, message, inner);

    private sealed class Node
    {
        public JsonTokenType Kind;
        public int Start, End, Close;
        public string? Value;
        public readonly List<(string Name, Node Value)> Members = new();
        public readonly List<Node> Items = new();
    }

    private sealed class Document
    {
        public byte[] Bytes = Array.Empty<byte>();
        public ApplicationPythonPathSnapshot Snapshot = new(null, false, "");
        public Dictionary<string, string?> Values = new(StringComparer.OrdinalIgnoreCase);
        private byte[] _utf8 = Array.Empty<byte>();
        private Encoding _encoding = Utf8;
        private byte[] _preamble = Array.Empty<byte>();
        private Node _root = new();
        private readonly List<Node> _targets = new();
        private readonly List<Node> _sections = new();
        public static Document Missing => new();

        public static Document Parse(byte[] bytes, ApplicationPythonPathSnapshot receipt)
        {
            try
            {
                var d = new Document { Bytes = bytes, Snapshot = receipt };
                (d._encoding, int prefix) = DetectEncoding(bytes);
                d._preamble = bytes[..prefix];
                string text = d._encoding.GetString(bytes.AsSpan(prefix));
                if (!d._encoding.GetBytes(text).AsSpan().SequenceEqual(bytes.AsSpan(prefix)))
                    throw Invalid("Configuration encoding cannot be preserved.");
                d._utf8 = Utf8.GetBytes(text);
                var reader = new Utf8JsonReader(d._utf8, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw Invalid("Configuration root must be an object.");
                d._root = ParseNode(ref reader);
                if (reader.Read()) throw Invalid("Unexpected content after the root object.");
                d.Visit(d._root, null);
                if (d._targets.Count > 1) throw Invalid("Duplicate logical Python configuration paths.");
                if (d._targets.Any(n => n.Kind is JsonTokenType.StartObject or JsonTokenType.StartArray))
                    throw Invalid("PythonPath must be a scalar, not a section.");
                if (d._sections.Any(n => n.Kind is not (JsonTokenType.StartObject or JsonTokenType.Null)))
                    throw Invalid("Python section must be an object or null.");
                var target = d._targets.FirstOrDefault();
                d.Snapshot = receipt with { PythonPath = target?.Value, IsExplicitNull = target?.Kind == JsonTokenType.Null };
                return d;
            }
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException or EncoderFallbackException or ArgumentException)
            { throw Invalid("Configuration JSON or encoding is invalid; the original file was not changed.", ex); }
        }

        private static (Encoding Encoding, int Prefix) DetectEncoding(byte[] b)
        {
            if (b.AsSpan().StartsWith(new byte[] { 0xff, 0xfe, 0, 0 })) return (new UTF32Encoding(false, false, true), 4);
            if (b.AsSpan().StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) return (new UTF32Encoding(true, false, true), 4);
            if (b.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) return (Utf8, 3);
            if (b.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) return (new UnicodeEncoding(false, false, true), 2);
            if (b.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) return (new UnicodeEncoding(true, false, true), 2);
            return (Utf8, 0);
        }

        private static Node ParseNode(ref Utf8JsonReader reader)
        {
            var n = new Node { Kind = reader.TokenType, Start = checked((int)reader.TokenStartIndex) };
            if (n.Kind == JsonTokenType.StartObject)
            {
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType != JsonTokenType.PropertyName) throw Invalid("Expected a property.");
                    string name = reader.GetString()!;
                    if (!reader.Read()) throw Invalid("Missing property value.");
                    n.Members.Add((name, ParseNode(ref reader)));
                }
                if (reader.TokenType != JsonTokenType.EndObject) throw Invalid("Unclosed object.");
            }
            else if (n.Kind == JsonTokenType.StartArray)
            {
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) n.Items.Add(ParseNode(ref reader));
                if (reader.TokenType != JsonTokenType.EndArray) throw Invalid("Unclosed array.");
            }
            else
            {
                n.Value = n.Kind switch
                {
                    JsonTokenType.String => reader.GetString(),
                    JsonTokenType.Null => "", // .NET 8 JSON configuration scalar null semantics.
                    JsonTokenType.True => "True",
                    JsonTokenType.False => "False",
                    JsonTokenType.Number => Utf8.GetString(reader.ValueSpan),
                    _ => throw Invalid("Invalid configuration value.")
                };
            }
            n.Close = checked((int)reader.TokenStartIndex);
            n.End = checked((int)reader.BytesConsumed);
            return n;
        }

        // Null denotes the structural root only; an empty property name still pushes a context.
        private void Visit(Node node, string? path)
        {
            if (string.Equals(path, Target, StringComparison.OrdinalIgnoreCase)) _targets.Add(node);
            if (string.Equals(path, Section, StringComparison.OrdinalIgnoreCase)) _sections.Add(node);
            if (node.Kind == JsonTokenType.StartObject && node.Members.Count != 0)
                foreach (var (name, value) in node.Members) Visit(value, path is null ? name : path + ":" + name);
            else if (node.Kind == JsonTokenType.StartArray && node.Items.Count != 0)
                for (int i = 0; i < node.Items.Count; i++) Visit(node.Items[i], path + ":" + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            else if (path is not null && !Values.TryAdd(path, node.Kind is JsonTokenType.StartObject or JsonTokenType.StartArray ? null : node.Value))
                throw Invalid("Duplicate logical configuration leaf: " + path);
        }

        public byte[] Edit(string? desired)
        {
            string scalar = JsonSerializer.Serialize(desired);
            if (!Snapshot.Exists) return Utf8.GetBytes("{\"Python\":{\"PythonPath\":" + scalar + "}}");
            string text = Utf8.GetString(_utf8);
            byte[] changed;
            if (_targets.Count == 1)
            {
                var n = _targets[0];
                if ((desired is null && n.Kind == JsonTokenType.Null) || (desired is not null && n.Kind == JsonTokenType.String && n.Value == desired)) return Bytes;
                changed = Replace(n.Start, n.End, scalar);
            }
            else if (_sections.Count != 0)
            {
                // The provider merges disjoint object leaves. Use the first nonempty
                // object in source order so any separate empty/null section is left intact.
                var n = _sections.FirstOrDefault(section => section.Kind == JsonTokenType.StartObject && section.Members.Count != 0) ?? _sections[0];
                changed = n.Kind == JsonTokenType.Null ? Replace(n.Start, n.End, "{\"PythonPath\":" + scalar + "}") : Insert(n, "\"PythonPath\":" + scalar);
            }
            else changed = Insert(_root, "\"Python\":{\"PythonPath\":" + scalar + "}");
            byte[] encoded = _encoding.GetBytes(Utf8.GetString(changed));
            return _preamble.Concat(encoded).ToArray();
        }

        private byte[] Insert(Node obj, string member)
        {
            // Insert adjacent to the last value, leaving all existing comments/whitespace verbatim.
            // If a trailing comma already exists, it remains the trailing comma of the new member.
            int position = obj.Members.Count == 0 ? obj.Start + 1 : obj.Members[^1].Value.End;
            return Replace(position, position, (obj.Members.Count == 0 ? "" : ",") + member);
        }

        private byte[] Replace(int start, int end, string fragment) =>
            _utf8[..start].Concat(Utf8.GetBytes(fragment)).Concat(_utf8[end..]).ToArray();
    }
}
