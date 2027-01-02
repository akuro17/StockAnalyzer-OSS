using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;

namespace StockAnalyzer.Core.LiveChartIpc;

/// <summary>
/// Supported remote operations for the Live Chart IPC Bridge.
/// </summary>
public enum LiveChartOperation
{
    GetLiveState = 0,
    ListChartTargets = 1,
    SetChartContext = 2,
    ApplyIndicators = 3,
    ApplyChartSpec = 4,
    SyncAiDrawingsOverlay = 5,
}

/// <summary>
/// Kind of live chart surface hosted inside the Avalonia GUI.
/// </summary>
public enum LiveChartTargetKind
{
    MainChart = 0,
    ChartTab = 1,
}

/// <summary>
/// Update mode for <see cref="LiveChartOperation.ApplyIndicators"/>.
/// </summary>
public enum LiveChartApplyIndicatorsMode
{
    Replace = 0,
    Upsert = 1,
    Remove = 2,
    Toggle = 3,
}

/// <summary>
/// Canonical error codes returned across the Live Chart IPC Bridge.
/// </summary>
public static class LiveChartIpcErrorCodes
{
    public const string AppNotRunning = "APP_NOT_RUNNING";
    public const string AppAmbiguousInstance = "APP_AMBIGUOUS_INSTANCE";
    public const string LiveControlDisabled = "LIVE_CONTROL_DISABLED";
    public const string InvalidArgument = "INVALID_ARGUMENT";
    public const string UnsupportedOperation = "UNSUPPORTED_OPERATION";
    public const string UnsupportedForChartType = "UNSUPPORTED_FOR_CHART_TYPE";
    public const string TargetNotFound = "TARGET_NOT_FOUND";
    public const string SyncLockedTab = "SYNC_LOCKED_TAB";
    public const string AdoptionInProgress = "ADOPTION_IN_PROGRESS";
    public const string ConflictUnsavedChanges = "CONFLICT_UNSAVED_CHANGES";
    public const string EditInProgress = "EDIT_IN_PROGRESS";
    public const string LimitExceeded = "LIMIT_EXCEEDED";
    public const string Timeout = "TIMEOUT";
    public const string WireVersionMismatch = "WIRE_VERSION_MISMATCH";
    public const string WireError = "WIRE_ERROR";
    public const string InternalError = "INTERNAL_ERROR";

    public const string AppNotRunningHint =
        "Start StockAnalyzer.Avalonia and enable Settings > McpServer > Enable Live Chart Control (McpServer.EnableLiveChartControl).";
}

/// <summary>
/// Standard warning codes emitted inside <see cref="LiveChartSnapshot.Warnings"/>.
/// </summary>
public static class LiveChartIpcWarnings
{
    public const string AutoSaveLocked =
        "AUTO_SAVE_LOCKED: Workspace auto-save is locked; live changes will not persist across restarts.";

    public const string TargetListTruncated = "TARGET_LIST_TRUNCATED";
    public const string AiOverlayObjectLimitExceeded = "AI_OVERLAY_OBJECT_LIMIT_EXCEEDED";
}

/// <summary>
/// Request envelope sent from an MCP client to the Avalonia GUI live chart pipe host.
/// </summary>
/// <param name="Wire">Protocol wire version; must equal <see cref="LiveChartIpcLimits.WireVersion"/>.</param>
/// <param name="RequestId">1..64 ASCII characters matching <c>[A-Za-z0-9._:-]</c>.</param>
/// <param name="Caller">1..128 characters containing no control characters below U+0020.</param>
/// <param name="Operation">Target live chart operation.</param>
/// <param name="TargetInstanceId">
/// Optional session-volatile target chart instance identifier. Null targets the Main Chart.
/// Re-query <see cref="LiveChartOperation.ListChartTargets"/> after app restart or tab recreation.
/// </param>
/// <param name="PayloadJson">Optional JSON object payload specific to <paramref name="Operation"/>.</param>
public sealed record LiveChartCommandRequest(
    int Wire,
    string RequestId,
    string Caller,
    LiveChartOperation Operation,
    Guid? TargetInstanceId = null,
    string? PayloadJson = null);

/// <summary>
/// Structured error returned by the Live Chart IPC Bridge.
/// </summary>
public sealed record LiveChartError(
    string Code,
    string Message,
    string? Parameter = null,
    string? Hint = null,
    IReadOnlyList<string>? Details = null);

/// <summary>
/// Response envelope returned from the Avalonia GUI live chart pipe host.
/// </summary>
public sealed record LiveChartCommandResponse(
    int Wire,
    string RequestId,
    bool Ok,
    LiveChartSnapshot? Snapshot = null,
    IReadOnlyList<LiveChartTargetInfo>? Targets = null,
    LiveChartError? Error = null)
{
    public static LiveChartCommandResponse Success(
        string requestId,
        LiveChartSnapshot? snapshot = null,
        IReadOnlyList<LiveChartTargetInfo>? targets = null)
        => new(LiveChartIpcLimits.WireVersion, requestId, true, snapshot, targets, null);

    public static LiveChartCommandResponse Failure(string requestId, LiveChartError error)
        => new(LiveChartIpcLimits.WireVersion, requestId, false, null, null, error);
}

/// <summary>
/// Descriptor for a hosted Main Chart or Chart tab surface.
/// </summary>
/// <param name="InstanceId">
/// Session-volatile unique chart instance identifier. Re-query <see cref="LiveChartOperation.ListChartTargets"/>
/// after app restart or tab recreation.
/// </param>
public sealed record LiveChartTargetInfo(
    Guid InstanceId,
    LiveChartTargetKind Kind,
    string Title,
    string? ContainerId,
    bool IsDetached,
    bool IsSyncEnabled,
    string Symbol,
    TimeFrame TimeFrame,
    ChartType ChartType,
    bool HasDrawingToolbar,
    bool IsBlocked,
    string? BlockedReasonCode);

/// <summary>
/// Point-in-time state snapshot for a targeted live chart surface.
/// </summary>
public sealed record LiveChartSnapshot(
    DateTime CapturedAtUtc,
    LiveChartTargetInfo Target,
    ChartSpecV1 Spec,
    bool IsAdoptionInProgress,
    bool IsDrawingsStale,
    bool IsDrawingEditInProgress,
    long DrawingObjectRevision,
    long DrawingBaseRevision,
    int AiOverlayObjectCount,
    long AiOverlayRevision,
    bool IsAiOverlaySupported,
    bool AutoSaveEnabled,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Payload for <see cref="LiveChartOperation.SetChartContext"/>.
/// At least one property must be non-null.
/// </summary>
public sealed record SetChartContextPayload(
    string? Symbol = null,
    TimeFrame? TimeFrame = null,
    ChartType? ChartType = null,
    PriceScaleType? PriceScale = null);

/// <summary>
/// Payload for <see cref="LiveChartOperation.ApplyIndicators"/>.
/// </summary>
public sealed record ApplyIndicatorsPayload(
    LiveChartApplyIndicatorsMode Mode,
    IReadOnlyList<ChartSpecIndicatorEntry> Indicators);

/// <summary>
/// Payload for <see cref="LiveChartOperation.ApplyChartSpec"/>.
/// </summary>
public sealed record ApplyChartSpecPayload(ChartSpecV1 Spec);

/// <summary>
/// Payload for <see cref="LiveChartOperation.SyncAiDrawingsOverlay"/>.
/// </summary>
public sealed record SyncAiDrawingsOverlayPayload(bool AllTabs = false);

/// <summary>
/// Shared envelope validation rules enforced by both client and host.
/// </summary>
public static class LiveChartIpcRequestValidator
{
    public static LiveChartError? ValidateEnvelope(LiveChartCommandRequest? request)
    {
        if (request is null)
        {
            return new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, "Request must not be null.");
        }

        if (request.Wire != LiveChartIpcLimits.WireVersion)
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.WireVersionMismatch,
                $"Wire version {request.Wire} is unsupported; expected {LiveChartIpcLimits.WireVersion}.",
                nameof(request.Wire));
        }

        if (!IsValidRequestId(request.RequestId))
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.InvalidArgument,
                $"RequestId must be 1..{LiveChartIpcLimits.MaxRequestIdLength} ASCII characters matching [A-Za-z0-9._:-].",
                nameof(request.RequestId));
        }

        if (!IsValidCaller(request.Caller))
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.InvalidArgument,
                $"Caller must be 1..{LiveChartIpcLimits.MaxCallerLength} characters with no control characters below U+0020.",
                nameof(request.Caller));
        }

        if (!Enum.IsDefined(request.Operation))
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.UnsupportedOperation,
                $"Operation '{request.Operation}' is not supported.",
                nameof(request.Operation));
        }

        if (request.TargetInstanceId.HasValue && request.TargetInstanceId.Value == Guid.Empty)
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.InvalidArgument,
                "TargetInstanceId must not be Guid.Empty. Pass null to target the Main Chart.",
                nameof(request.TargetInstanceId));
        }

        return null;
    }

    public static bool IsValidRequestId(string? requestId)
    {
        if (string.IsNullOrEmpty(requestId) || requestId.Length > LiveChartIpcLimits.MaxRequestIdLength)
        {
            return false;
        }

        foreach (char c in requestId)
        {
            bool isAsciiLetter = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
            bool isAsciiDigit = c >= '0' && c <= '9';
            bool isAllowedPunct = c is '.' or '_' or ':' or '-';
            if (!isAsciiLetter && !isAsciiDigit && !isAllowedPunct)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsValidCaller(string? caller)
    {
        if (string.IsNullOrEmpty(caller) || caller.Length > LiveChartIpcLimits.MaxCallerLength)
        {
            return false;
        }

        foreach (char c in caller)
        {
            if (c < 0x20)
            {
                return false;
            }
        }

        return true;
    }
}
