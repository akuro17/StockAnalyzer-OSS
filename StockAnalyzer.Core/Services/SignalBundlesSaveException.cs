using System;
using System.IO;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services;

/// <summary>Why <see cref="UserStrategyMetadataRepository.SaveSignalBundlesAsync"/> did not reach the disk.</summary>
public enum SignalBundlesSaveFailure
{
    /// <summary>The stored file is damaged (empty, white space, null or truncated); it was left untouched and a copy was preserved.</summary>
    StoredFileUnreadable,
    /// <summary>The file stayed locked by another process until the retries ran out.</summary>
    Locked,
    /// <summary>Whether the file was published could not be established; nothing was replayed.</summary>
    Ambiguous,
    /// <summary>Any other failure to write the file.</summary>
    Io,
}

/// <summary>
/// The edit is in memory (cache) but not on disk. Fixed message text only: no path, content or inner message.
/// </summary>
public sealed class SignalBundlesSaveException : IOException
{
    public SignalBundlesSaveFailure Failure { get; }

    /// <summary>Revision of the edit that was requested; the failure leaves it dirty.</summary>
    public long Revision { get; }

    public int Attempts { get; }

    public SignalBundlesSaveException(SignalBundlesSaveFailure failure, long revision, int attempts, Exception? inner = null)
        : base($"Signal bundles were not saved: {failure}.", inner)
    {
        Failure = failure;
        Revision = revision;
        Attempts = attempts;
    }

    internal static SignalBundlesSaveFailure Map(StrictWriteFailure failure) => failure switch
    {
        StrictWriteFailure.TargetUnreadable => SignalBundlesSaveFailure.StoredFileUnreadable,
        StrictWriteFailure.LockedAfterRetries => SignalBundlesSaveFailure.Locked,
        StrictWriteFailure.AmbiguousCommit => SignalBundlesSaveFailure.Ambiguous,
        _ => SignalBundlesSaveFailure.Io,
    };
}
