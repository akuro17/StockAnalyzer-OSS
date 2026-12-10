using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Interfaces;

/// <summary>
/// Reads the time-series file and the metadata file of a user series. It validates every cell and never repairs, sorts or completes anything:
/// a value it cannot accept is an error with a stable code. Pure of the application state; the only side effect is reading the file.
/// </summary>
public interface IUserSeriesImportParser
{
    /// <summary>The layout the extension of <paramref name="fileName"/> stands for (.csv, .tsv and .txt, .json); null for any other extension.</summary>
    UserSeriesFileFormat? DetectFormat(string fileName);

    /// <summary>Reads the bytes of a time-series file. A file over <see cref="UserSeriesImportLimits.MaxTimeSeriesFileBytes"/> is refused before it is decoded.</summary>
    UserSeriesParseResult Parse(ReadOnlyMemory<byte> content, UserSeriesParseOptions options);

    /// <summary>
    /// Reads a time-series file. The layout comes from <see cref="UserSeriesParseOptions.Format"/> or the extension. A file over
    /// <see cref="UserSeriesImportLimits.MaxTimeSeriesFileBytes"/> is refused without being read. An unreadable file throws the file system exception.
    /// </summary>
    Task<UserSeriesParseResult> ParseFileAsync(string path, UserSeriesParseOptions options, CancellationToken cancellationToken = default);

    /// <summary>Reads the bytes of a metadata file: a JSON object, or CSV/TSV rows of <c>field,value</c>.</summary>
    UserSeriesMetadataParseResult ParseMetadata(ReadOnlyMemory<byte> content, UserSeriesFileFormat format);

    /// <summary>Reads a metadata file; the layout comes from <paramref name="format"/> or the extension.</summary>
    Task<UserSeriesMetadataParseResult> ParseMetadataFileAsync(string path, UserSeriesFileFormat? format, CancellationToken cancellationToken = default);

    /// <summary>Checks the lengths of the fields of a form the user filled in, with the same rules as a metadata file.</summary>
    IReadOnlyList<UserSeriesFieldError> ValidateMetadata(UserSeriesMetadataInput metadata);
}
