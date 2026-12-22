using System;
using System.IO;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Drawing;

/// <summary>
/// Path and filename policy for isolated AI-owned drawing documents and audit trails under <c>Data/Drawings/AI</c>.
/// Reuses <see cref="DrawingFileNames.TryCreate"/> so synthetic symbols, invalid characters, and Windows device names fail closed.
/// </summary>
public static class AiDrawingFileNames
{
    public const string FolderName = "Data/Drawings/AI";
    public const string AuditSubfolderName = "audit";

    public static DrawingFileNameRefusal TryCreate(
        string? ticker,
        TimeframeType timeframe,
        SymbolLookupSnapshot? snapshot,
        out string normalizedTicker,
        out string aiDocumentFileName,
        out string auditFileName)
    {
        aiDocumentFileName = string.Empty;
        auditFileName = string.Empty;

        DrawingFileNameRefusal refusal = DrawingFileNames.TryCreate(ticker, timeframe, snapshot, out normalizedTicker, out _);
        if (refusal != DrawingFileNameRefusal.None)
        {
            return refusal;
        }

        aiDocumentFileName = $"{normalizedTicker}.{timeframe}.ai.json";
        auditFileName = $"{normalizedTicker}.{timeframe}.audit.jsonl";
        return DrawingFileNameRefusal.None;
    }

    public static bool TryResolveContainedPath(string baseDirectory, string relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(baseDirectory) || string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }

        if (relativePath.StartsWith(@"\\", StringComparison.Ordinal) || relativePath.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            string rootFull = Path.GetFullPath(baseDirectory);
            string candidateFull = Path.GetFullPath(Path.Combine(rootFull, relativePath));
            string rootPrefix = rootFull.EndsWith(Path.DirectorySeparatorChar)
                ? rootFull
                : rootFull + Path.DirectorySeparatorChar;
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!candidateFull.StartsWith(rootPrefix, comparison))
            {
                return false;
            }

            fullPath = candidateFull;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
