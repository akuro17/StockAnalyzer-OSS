using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.Models.Search;

namespace StockAnalyzer.Core.Services.Search.Indexing;

public sealed partial class KnowledgeImportService
{
    private static readonly string[] RequiredInputFields =
        { "from_entity_id", "to_entity_id", "relation_type", "value_unit", "as_of", "source" };
    private const int StoredScale = 6;
    private const decimal ExclusiveRelationMagnitude = 10000000000000000000000m; // DECIMAL(28,6)
    private const int MaxInputColumns = 14; // base schema plus the three override columns

    private static List<RelationEdge> ReadValidatedRelations(
        TextReader reader, bool csv, bool isOverride, long maxRows, CancellationToken cancellationToken)
    {
        var rows = new List<RelationEdge>();
        var keys = new HashSet<(string From, string To, string Type, DateOnly AsOf, string? Source)>();
        string[]? columns = csv ? ReadCsvRecord(reader, 1, cancellationToken) : null;
        if (csv)
        {
            if (columns is null)
            {
                throw Invalid(1, "CSV requires a header.");
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string field in columns)
            {
                if (!IsAllowedField(field, isOverride) || !names.Add(field))
                {
                    throw Invalid(1, $"Unknown, incompatible or repeated field '{field}'.");
                }
            }

            foreach (string field in RequiredInputFields)
            {
                if (!names.Contains(field)) throw Invalid(1, $"Missing required field '{field}'.");
            }
        }

        for (int number = csv ? 2 : 1; ; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var input = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (csv)
            {
                string[]? cells = ReadCsvRecord(reader, number, cancellationToken);
                if (cells is null) break;
                if (cells.Length != columns!.Length) throw Invalid(number, "Wrong number of CSV fields.");
                for (int i = 0; i < cells.Length; i++)
                {
                    input.Add(columns[i], cells[i].Length == 0 ? null : cells[i]);
                }
            }
            else
            {
                string? line = reader.ReadLine();
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue; // original JSONL blank-line contract
                using JsonDocument doc = JsonDocument.Parse(line);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Invalid(number, "Expected a JSON object.");
                foreach (JsonProperty property in doc.RootElement.EnumerateObject())
                {
                    if (!IsAllowedField(property.Name, isOverride))
                    {
                        throw Invalid(number, $"Unknown or incompatible field '{property.Name}'.");
                    }

                    if (!input.TryAdd(property.Name, ReadJsonField(property, number)))
                    {
                        throw Invalid(number, $"Repeated field '{property.Name}'.");
                    }
                }
            }

            if (rows.Count >= maxRows)
            {
                throw Invalid(number, "Relation input exceeds the search import row budget.");
            }

            RelationEdge row = ParseInputRow(input, number);
            if (!keys.Add((row.FromEntityId, row.ToEntityId, row.RelationType, row.AsOf, isOverride ? null : row.Source)))
            {
                throw Invalid(number, "Duplicate logical relation key.");
            }

            rows.Add(row);
        }

        return rows;
    }

    private static bool IsAllowedField(string field, bool isOverride) =>
        field is "schema_version" or "from_entity_id" or "to_entity_id" or "relation_type"
            or "value" or "value_unit" or "as_of" or "source" or "confidence" or "evidence_snippet" or "updated_at_utc"
        || (isOverride && field is "is_deleted" or "tombstone_as_of_max" or "note");

    private static string? ReadJsonField(JsonProperty property, int number)
    {
        JsonValueKind kind = property.Value.ValueKind;
        if (kind == JsonValueKind.Null)
        {
            if (property.Name is "value" or "evidence_snippet" or "tombstone_as_of_max" or "note") return null;
            throw Invalid(number, $"'{property.Name}' must not be null.");
        }

        return property.Name switch
        {
            "value" or "confidence" or "schema_version" when kind == JsonValueKind.Number => property.Value.GetRawText(),
            "is_deleted" when kind is JsonValueKind.True or JsonValueKind.False => property.Value.GetRawText(),
            "value" or "confidence" or "schema_version" or "is_deleted" => throw Invalid(number, $"Invalid type of '{property.Name}'."),
            _ when kind == JsonValueKind.String => property.Value.GetString(),
            _ => throw Invalid(number, $"'{property.Name}' must be text."),
        };
    }

    private static RelationEdge ParseInputRow(Dictionary<string, string?> input, int number)
    {
        string Required(string key) => input.TryGetValue(key, out string? v) && !string.IsNullOrWhiteSpace(v)
            ? v.Trim() : throw Invalid(number, $"Missing required field '{key}'.");

        string? Optional(string key) => input.TryGetValue(key, out string? v) ? v : null;
        string from = Required("from_entity_id");
        string to = Required("to_entity_id");
        if (string.Equals(from, to, StringComparison.Ordinal)) throw Invalid(number, "Self-loop is forbidden.");
        string type = Required("relation_type");
        string source = Required("source");
        DateOnly asOf = ReadDate(Required("as_of"), number, "as_of");

        if (Optional("schema_version") is { } version &&
            (!int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n != RelationEdge.CurrentSchemaVersion))
        {
            throw Invalid(number, "Unsupported schema_version.");
        }

        string unitName = Required("value_unit");
        decimal? value = Optional("value") is { } raw ? ReadDecimal(raw, number, "value", unitName == "percent" ? 28 : StoredScale) : null;
        RelationValueUnit unit = unitName switch
        {
            "none" => RelationValueUnit.None,
            "ratio" or "percent" => RelationValueUnit.Ratio,
            "jpy" => RelationValueUnit.Jpy,
            "usd" => RelationValueUnit.Usd,
            "count" => RelationValueUnit.Count,
            _ => throw Invalid(number, "Invalid value_unit."),
        };
        if (unitName == "percent")
        {
            if (value is null or < 0m or > 100m) throw Invalid(number, "Percent requires a decimal in [0, 100].");
            value = RelationEdge.PercentToRatio(value.Value);
        }

        bool deleted = Optional("is_deleted") switch
        {
            null or "false" => false,
            "true" => true,
            _ => throw Invalid(number, "is_deleted must be true or false."),
        };
        if (!RelationEdge.IsValidValueAndUnit(value, unit, deleted) || value <= -ExclusiveRelationMagnitude || value >= ExclusiveRelationMagnitude)
        {
            throw Invalid(number, "Relation value is outside its exact storage or unit domain.");
        }

        decimal confidence = Optional("confidence") is { } conf ? ReadDecimal(conf, number, "confidence", StoredScale) : 1m;
        if (confidence is < 0m or > 1m) throw Invalid(number, "Confidence must be in [0, 1].");
        DateOnly? tombstone = Optional("tombstone_as_of_max") is { } rawDate ? ReadDate(rawDate, number, "tombstone_as_of_max") : null;
        if (tombstone.HasValue && !deleted) throw Invalid(number, "Only deleted overrides may set tombstone_as_of_max.");

        DateTime time = DateTime.UtcNow;
        if (Optional("updated_at_utc") is { } timestamp)
        {
            string[] formats = { "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'" };
            if (!DateTime.TryParseExact(timestamp, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out time))
            {
                throw Invalid(number, "updated_at_utc must be an exact UTC timestamp with at most six fractional digits.");
            }
        }

        const int ticksPerMicrosecond = (int)TimeSpan.TicksPerMicrosecond;
        time = new DateTime(time.Ticks - time.Ticks % ticksPerMicrosecond, DateTimeKind.Utc);
        return new(RelationEdge.CurrentSchemaVersion, from, to, type, value, unit, asOf, source, confidence,
            Optional("evidence_snippet"), time, deleted, tombstone, Optional("note"));
    }

    private static DateOnly ReadDate(string value, int number, string field) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            ? date : throw Invalid(number, $"'{field}' must be YYYY-MM-DD.");

    private static decimal ReadDecimal(string raw, int number, string field, int maxScale)
    {
        ReadOnlySpan<char> value = raw.AsSpan().Trim();
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
        if (!decimal.TryParse(value, style, CultureInfo.InvariantCulture, out decimal parsed))
        {
            throw Invalid(number, $"'{field}' is not a finite in-range decimal.");
        }

        int e = value.IndexOfAny('e', 'E');
        int exp = 0;
        ReadOnlySpan<char> coefficient = e < 0 ? value : value[..e];
        if (e >= 0 && !int.TryParse(value[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exp))
        {
            throw Invalid(number, $"'{field}' exponent is out of range.");
        }

        int firstSignificant = -1;
        int lastSignificant = -1;
        int digits = 0;
        int fractionalDigits = 0;
        bool fraction = false;
        foreach (char ch in coefficient)
        {
            if (ch == '.') { fraction = true; continue; }
            if (ch is not (>= '0' and <= '9')) continue;
            if (fraction) fractionalDigits++;
            if (ch != '0')
            {
                if (firstSignificant < 0) firstSignificant = digits;
                lastSignificant = digits;
            }

            digits++;
        }

        if (firstSignificant >= 0)
        {
            long significantScale = (long)fractionalDigits - (digits - 1 - lastSignificant) - exp;
            if (significantScale > maxScale || lastSignificant - firstSignificant + 1 > 28 || parsed == 0m)
            {
                throw Invalid(number, $"'{field}' would lose precision.");
            }
        }

        return parsed;
    }

    // Reads one complete UTF-8-decoded CSV record, including embedded quoted line breaks.
    // In particular, a closing quote may only be followed by delimiter, record break or EOF.
    private static string[]? ReadCsvRecord(TextReader reader, int number, CancellationToken cancellationToken)
    {
        if (reader.Peek() < 0) return null;
        var fields = new List<string>(MaxInputColumns);
        var value = new StringBuilder();
        bool quoted = false;
        bool closedQuote = false;
        int read = 0;
        while (true)
        {
            if ((read++ & 4095) == 0) cancellationToken.ThrowIfCancellationRequested();
            int ch = reader.Read();
            if (quoted)
            {
                if (ch < 0) throw Invalid(number, "Unterminated quoted CSV field.");
                if (ch == '"')
                {
                    if (reader.Peek() == '"') { reader.Read(); value.Append('"'); }
                    else { quoted = false; closedQuote = true; }
                }
                else
                {
                    value.Append((char)ch);
                }

                continue;
            }

            if (ch < 0 || ch is ',' or '\r' or '\n')
            {
                if (fields.Count == MaxInputColumns) throw Invalid(number, "Too many CSV fields.");
                fields.Add(value.ToString());
                if (ch == '\r' && reader.Read() != '\n') throw Invalid(number, "A carriage return must be followed by LF.");
                if (ch != ',') return fields.ToArray();
                value.Clear();
                closedQuote = false;
                continue;
            }

            if (closedQuote) throw Invalid(number, "Unexpected character after closing CSV quote.");
            if (ch == '"')
            {
                if (value.Length != 0) throw Invalid(number, "Quote in an unquoted CSV field.");
                quoted = true;
            }
            else
            {
                value.Append((char)ch);
            }
        }
    }

    private static InvalidDataException Invalid(int number, string message) => new($"Record {number}: {message}");
}
