using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Avalonia.Services.Drawing;

public sealed record GroupCatalogOperationResult<T>(bool IsSuccess, T? Value, string? ErrorCode, string? ErrorMessage)
{
    public static GroupCatalogOperationResult<T> Success(T value) => new(true, value, null, null);
    public static GroupCatalogOperationResult<T> Failure(string code, string message) => new(false, default, code, message);
}

/// <summary>
/// Bounded catalog persistence for named reusable transformed groups and safe SVG icons
/// stored strictly under <c>Data/Drawings/Groups/</c> with plain-filename and reparse-point guards.
/// </summary>
public sealed class GroupCatalogService
{
    private const string FileSuffix = ".group.json";
    private static readonly Regex PlainNamePattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.CultureInvariant);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _groupsDirectory;

    public GroupCatalogService(string? customGroupsDirectory = null)
    {
        _groupsDirectory = string.IsNullOrWhiteSpace(customGroupsDirectory)
            ? PathDiscovery.ResolveDataPath(null, TransformedGroupLimits.GroupsFolderRelativePath)
            : Path.GetFullPath(customGroupsDirectory);
    }

    public GroupCatalogOperationResult<string> Save(
        ReusableGroupCatalogEntry entry,
        PriceScaleType priceScale = PriceScaleType.Linear)
    {
        if (entry is null)
        {
            return GroupCatalogOperationResult<string>.Failure(TransformedGroupValidator.InvalidNameCode, "Catalog entry must not be null.");
        }

        if (!IsValidPlainName(entry.CatalogName))
        {
            return GroupCatalogOperationResult<string>.Failure(
                TransformedGroupValidator.InvalidNameCode,
                "CatalogName must match [A-Za-z0-9_-]{1,64}.");
        }

        TransformedGroupValidationResult graphCheck = TransformedGroupValidator.ValidateGraph(entry.Groups, priceScale);
        if (!graphCheck.IsValid)
        {
            var first = graphCheck.Errors[0];
            return GroupCatalogOperationResult<string>.Failure(first.Code, first.Message);
        }

        if (!string.IsNullOrWhiteSpace(entry.OptionalSafeSvgXml))
        {
            SafeSvgValidationResult svgCheck = SafeSvgValidator.Validate(entry.OptionalSafeSvgXml);
            if (!svgCheck.IsValid)
            {
                return GroupCatalogOperationResult<string>.Failure(svgCheck.ErrorCode!, svgCheck.Message!);
            }
        }

        if (!TryResolveSafeCatalogPath(entry.CatalogName, createDirectory: true, out string fullPath, out string? pathError))
        {
            return GroupCatalogOperationResult<string>.Failure("UNSAFE_PATH", pathError!);
        }

        string json = JsonSerializer.Serialize(entry, SerializerOptions);
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        int byteCount = utf8NoBom.GetByteCount(json);
        if (byteCount > TransformedGroupLimits.MaxCatalogFileBytes)
        {
            return GroupCatalogOperationResult<string>.Failure(
                "CATALOG_SIZE_EXCEEDED",
                $"Serialized catalog size {byteCount} bytes exceeds limit {TransformedGroupLimits.MaxCatalogFileBytes}.");
        }

        string tempPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, utf8NoBom);
            if (File.Exists(fullPath))
            {
                File.Replace(tempPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, fullPath, overwrite: true);
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }

        return GroupCatalogOperationResult<string>.Success(fullPath);
    }

    public GroupCatalogOperationResult<ReusableGroupCatalogEntry> Load(
        string catalogName,
        PriceScaleType priceScale = PriceScaleType.Linear)
    {
        if (!IsValidPlainName(catalogName))
        {
            return GroupCatalogOperationResult<ReusableGroupCatalogEntry>.Failure(
                TransformedGroupValidator.InvalidNameCode,
                "CatalogName must match [A-Za-z0-9_-]{1,64}.");
        }

        if (!TryResolveSafeCatalogPath(catalogName, createDirectory: false, out string fullPath, out string? pathError))
        {
            return GroupCatalogOperationResult<ReusableGroupCatalogEntry>.Failure("UNSAFE_PATH", pathError!);
        }

        if (!File.Exists(fullPath))
        {
            return GroupCatalogOperationResult<ReusableGroupCatalogEntry>.Failure("NOT_FOUND", $"Catalog '{catalogName}' does not exist.");
        }

        var info = new FileInfo(fullPath);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return GroupCatalogOperationResult<ReusableGroupCatalogEntry>.Failure("UNSAFE_PATH", "Reparse points are prohibited.");
        }

        if (info.Length > TransformedGroupLimits.MaxCatalogFileBytes)
        {
            return GroupCatalogOperationResult<ReusableGroupCatalogEntry>.Failure(
                "CATALOG_SIZE_EXCEEDED",
                $"Catalog file size {info.Length} exceeds limit {TransformedGroupLimits.MaxCatalogFileBytes}.");
        }

        string json = File.ReadAllText(fullPath, Encoding.UTF8);
        ReusableGroupCatalogEntry? entry = JsonSerializer.Deserialize<ReusableGroupCatalogEntry>(json, SerializerOptions);
        if (entry is null)
        {
            return GroupCatalogOperationResult<ReusableGroupCatalogEntry>.Failure("INVALID_CATALOG", "Catalog JSON deserialized to null.");
        }

        TransformedGroupValidationResult graphCheck = TransformedGroupValidator.ValidateGraph(entry.Groups, priceScale);
        if (!graphCheck.IsValid)
        {
            var first = graphCheck.Errors[0];
            return GroupCatalogOperationResult<ReusableGroupCatalogEntry>.Failure(first.Code, first.Message);
        }

        if (!string.IsNullOrWhiteSpace(entry.OptionalSafeSvgXml))
        {
            SafeSvgValidationResult svgCheck = SafeSvgValidator.Validate(entry.OptionalSafeSvgXml);
            if (!svgCheck.IsValid)
            {
                return GroupCatalogOperationResult<ReusableGroupCatalogEntry>.Failure(svgCheck.ErrorCode!, svgCheck.Message!);
            }
        }

        return GroupCatalogOperationResult<ReusableGroupCatalogEntry>.Success(entry);
    }

    public static bool IsValidPlainName(string? name) =>
        PlainFileName.IsValid(name) && PlainNamePattern.IsMatch(name!);

    private bool TryResolveSafeCatalogPath(string catalogName, bool createDirectory, out string fullPath, out string? error)
    {
        fullPath = string.Empty;
        error = null;

        if (createDirectory)
        {
            Directory.CreateDirectory(_groupsDirectory);
        }

        if (Directory.Exists(_groupsDirectory) &&
            (File.GetAttributes(_groupsDirectory) & FileAttributes.ReparsePoint) != 0)
        {
            error = "Catalog root directory must not be a reparse point.";
            return false;
        }

        if (!AiDrawingFileNames.TryResolveContainedPath(_groupsDirectory, catalogName + FileSuffix, out fullPath))
        {
            error = "Resolved catalog path escaped allowed directory.";
            return false;
        }

        return true;
    }
}
