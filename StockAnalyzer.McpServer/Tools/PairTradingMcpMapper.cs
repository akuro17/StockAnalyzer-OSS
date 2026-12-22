using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// Shared argument parsing, validation, domain-exception mapping, and JSON serialization helpers
/// for pair-trading MCP tools. Accounting decimals are always written as JSON numbers without passing through double.
/// </summary>
internal static partial class PairTradingMcpMapper
{
    public const int MinLotSizeOverride = 1;
    public const int MaxLotSizeOverride = 100000;
    public const string StrictPriceBasisDescription = "Require verified signal/accounting price bases without fallback. Default false.";
    public const string MarketProfileDescription = "Market profile override (e.g. JPX_TSE, US_EQUITIES).";

    [GeneratedRegex(
        @"(?:[A-Za-z]:[\\/]|\\\\|/(?:Users|home|var|tmp|etc|opt|working_dir|mnt|srv|root|data|app|Volumes|private)/)(?:[^\s'""<>|\\/:]+(?: [^\s'""<>|\\/:]+){0,3}[\\/])*[^\s'""<>|\\/:]+(?: [^\s'""<>|\\/:]+\.[A-Za-z0-9]{1,10})?",
        RegexOptions.CultureInvariant)]
    private static partial Regex AbsolutePathRegex();

    /// <summary>Parses and canonicalizes a required non-synthetic ticker symbol argument.</summary>
    public static string ParseRequiredSymbol(JsonElement arguments, string argName)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out JsonElement prop))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' is required and must be a non-empty ticker symbol.",
                argName);
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be a string.",
                argName);
        }

        string? raw = prop.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' is required and must be a non-empty ticker symbol.",
                argName);
        }

        return SymbolResolver.Canonical(raw, argName, allowSynthetic: false);
    }

    /// <summary>Parses and canonicalizes an optional non-synthetic ticker symbol argument.</summary>
    public static string? ParseOptionalSymbol(JsonElement arguments, string argName)
    {
        string? raw = ParseOptionalNonEmptyString(arguments, argName);
        return raw is null ? null : SymbolResolver.Canonical(raw, argName, allowSynthetic: false);
    }

    /// <summary>Ensures two pair leg symbols are distinct (case-insensitive).</summary>
    public static void EnsureDistinctPairSymbols(string symbolY, string symbolX, string argNameX)
    {
        if (string.Equals(symbolY, symbolX, StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Pair symbols must be distinct (received '{symbolY}' for both legs).",
                argNameX);
        }
    }

    /// <summary>
    /// Reads an optional date argument in <c>yyyy-MM-dd</c> format, rejecting non-string JSON values as INVALID_ARGUMENT.
    /// </summary>
    public static DateOnly? ParseOptionalDate(JsonElement arguments, string argName)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out JsonElement prop))
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be a date string in the form {ToolJson.DateFormat}.",
                argName);
        }

        return ToolArgs.Date(arguments, argName);
    }

    /// <summary>
    /// Reads an optional boolean argument, rejecting non-boolean JSON values as INVALID_ARGUMENT.
    /// </summary>
    public static bool ParseOptionalBoolean(JsonElement arguments, string argName, bool defaultValue)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out JsonElement prop))
        {
            return defaultValue;
        }

        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be a boolean.",
                argName);
        }

        return prop.GetBoolean();
    }

    /// <summary>
    /// Reads the optional <c>decimalPlaces</c> integer argument, rejecting non-integer JSON values as INVALID_ARGUMENT
    /// before delegating range validation to <see cref="SeriesOutputOptions.ReadDecimalPlaces"/>.
    /// </summary>
    public static int? ParseDecimalPlaces(JsonElement arguments, int? defaultValue = null)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, SeriesOutputOptions.DecimalPlacesArgument, out JsonElement prop))
        {
            return defaultValue;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt64(out _))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{SeriesOutputOptions.DecimalPlacesArgument}' must be an integer.",
                SeriesOutputOptions.DecimalPlacesArgument);
        }

        return SeriesOutputOptions.ReadDecimalPlaces(arguments, defaultValue);
    }

    /// <summary>
    /// Reads an integer argument within [<paramref name="min"/>, <paramref name="max"/>],
    /// returning <paramref name="defaultValue"/> when omitted. Below <paramref name="min"/> is INVALID_ARGUMENT;
    /// above <paramref name="max"/> is LIMIT_EXCEEDED.
    /// </summary>
    public static int ParseIntWithinRange(JsonElement arguments, string argName, int defaultValue, int min, int max)
    {
        int? parsed = ParseOptionalIntWithinRange(arguments, argName, min, max);
        return parsed ?? defaultValue;
    }

    /// <summary>
    /// Reads an optional integer argument within [<paramref name="min"/>, <paramref name="max"/>].
    /// Below <paramref name="min"/> is INVALID_ARGUMENT; above <paramref name="max"/> is LIMIT_EXCEEDED.
    /// </summary>
    public static int? ParseOptionalIntWithinRange(JsonElement arguments, string argName, int min, int max)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out JsonElement prop))
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt64(out long value))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be an integer.",
                argName);
        }

        if (value < min)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                string.Create(CultureInfo.InvariantCulture, $"Argument '{argName}' must be at least {min}."),
                argName);
        }

        if (value > max)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Argument '{argName}' exceeds the maximum of {max}."),
                argName);
        }

        return (int)value;
    }

    /// <summary>Reads a finite double argument, returning <paramref name="defaultValue"/> when omitted.</summary>
    public static double ParseFiniteDouble(JsonElement arguments, string argName, double defaultValue)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out JsonElement prop))
        {
            return defaultValue;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetDouble(out double value) || !double.IsFinite(value))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be a finite number.",
                argName);
        }

        return value == 0.0 ? 0.0 : value;
    }

    /// <summary>Reads a strictly positive decimal argument, returning <paramref name="defaultValue"/> when omitted.</summary>
    public static decimal ParsePositiveDecimal(JsonElement arguments, string argName, decimal defaultValue)
    {
        decimal? value = ToolArgs.Decimal(arguments, argName);
        if (value is null)
        {
            return defaultValue;
        }

        if (value.Value <= 0m)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be greater than zero.",
                argName);
        }

        return value.Value;
    }

    /// <summary>Reads an optional string argument and rejects whitespace-only values or control characters.</summary>
    public static string? ParseOptionalNonEmptyString(JsonElement arguments, string argName)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out JsonElement prop))
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.String)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be a string.",
                argName);
        }

        string? raw = prop.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must not be empty or whitespace.",
                argName);
        }

        for (int i = 0; i < raw.Length; i++)
        {
            if (char.IsControl(raw[i]))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Argument '{argName}' must not contain control characters.",
                    argName);
            }
        }

        return raw.Trim();
    }

    /// <summary>Validates pair Z-score threshold ordering and maps domain violations to INVALID_ARGUMENT.</summary>
    public static void ValidateZThresholds(double entryZ, double exitZ, double stopZ, double biasZ)
    {
        try
        {
            PairTradingDefaults.ValidateZThresholds(entryZ, exitZ, stopZ, biasZ);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                SanitizeMessage(ex.Message),
                ex.ParamName ?? "entryZ");
        }
    }

    private static readonly string[] OptimalThresholdMethodNames = Enum.GetNames<OptimalThresholdMethod>();

    /// <summary>Builds the compact input schema for the optional Bertram (2010) optimalThreshold object.</summary>
    internal static ToolSchema BuildOptimalThresholdSchema(bool includeApplyFlag = false)
    {
        ToolSchema schema = ToolSchema.Object()
            .String("method", "Bertram objective.", allowedValues: OptimalThresholdMethodNames);
        if (includeApplyFlag)
        {
            schema.Boolean("applyCausallyToBacktest", "Apply causally. Default false.");
        }

        return schema
            .Number("oneWayCostBpsOverride", "Positive cost bps override.")
            .Number("riskFreeRateAnnualPercentOverride", "Annual rf percent override.");
    }

    /// <summary>Parses the optional Bertram (2010) optimalThreshold configuration object.</summary>
    public static OptimalThresholdOptions? ParseOptionalOptimalThreshold(JsonElement arguments, bool allowApplyCausally)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, "optimalThreshold", out JsonElement obj))
        {
            return null;
        }

        if (obj.ValueKind != JsonValueKind.Object)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "Argument 'optimalThreshold' must be a JSON object.",
                "optimalThreshold");
        }

        OptimalThresholdMethod method = OptimalThresholdMethod.None;
        if (ToolArgs.HasNonNullProperty(obj, "method", out JsonElement methodNode))
        {
            if (methodNode.ValueKind != JsonValueKind.String
                || !Enum.TryParse(methodNode.GetString(), ignoreCase: false, out method)
                || !Enum.IsDefined(method))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Argument 'optimalThreshold.method' must be one of: {string.Join(", ", OptimalThresholdMethodNames)}.",
                    "optimalThreshold.method");
            }
        }

        bool applyCausally = allowApplyCausally
            && ParseOptionalBoolean(obj, "applyCausallyToBacktest", defaultValue: false);
        double? costOverride = ParseOptionalNonNegativeDouble(obj, "oneWayCostBpsOverride");
        if (costOverride.HasValue && costOverride.Value <= 0.0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "Argument 'optimalThreshold.oneWayCostBpsOverride' must be strictly positive.",
                "optimalThreshold.oneWayCostBpsOverride");
        }

        double? rfOverride = null;
        if (ToolArgs.HasNonNullProperty(obj, "riskFreeRateAnnualPercentOverride", out _))
        {
            rfOverride = ParseFiniteDouble(obj, "riskFreeRateAnnualPercentOverride", 0.0);
        }

        return new OptimalThresholdOptions
        {
            Method = method,
            ApplyCausallyToBacktest = applyCausally,
            OneWayCostBpsOverride = costOverride,
            RiskFreeRateAnnualPercentOverride = rfOverride,
        };
    }

    private static void WriteOptimalThreshold(
        Utf8JsonWriter writer,
        string propertyName,
        BertramThresholdResult result,
        int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteString("method", result.Method.ToString());
        WriteHonestDouble(writer, "optimalEntryZ", result.OptimalEntryZ, decimalPlaces);
        WriteHonestDouble(writer, "optimalExitZ", result.OptimalExitZ, decimalPlaces);
        WriteHonestDouble(writer, "expectedTradeDurationDays", result.ExpectedTradeDurationDays, decimalPlaces);
        WriteHonestDouble(writer, "expectedObjectiveValue", result.ExpectedObjectiveValue, decimalPlaces);
        WriteHonestDouble(writer, "dimensionlessCost", result.DimensionlessCost, decimalPlaces);
        WriteWarnings(writer, result.Warnings, int.MaxValue);
        writer.WriteEndObject();
    }

    /// <summary>
    /// Parses a required array of non-synthetic ticker symbols, canonicalizes and deduplicates them case-insensitively,
    /// and enforces [<paramref name="minCount"/>, <paramref name="maxCount"/>].
    /// </summary>
    public static ImmutableArray<string> ParseRequiredSymbolsArray(
        JsonElement arguments,
        string argName,
        int minCount,
        int maxCount)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out JsonElement prop))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' is required and must be an array of ticker symbols.",
                argName);
        }

        if (prop.ValueKind != JsonValueKind.Array)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be an array of strings.",
                argName);
        }

        int rawLength = prop.GetArrayLength();
        int maxRawLength = Math.Max(maxCount * 4, 200);
        if (rawLength > maxRawLength)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Argument '{argName}' exceeds the maximum raw array length of {maxRawLength} elements."),
                argName);
        }

        int initialCapacity = Math.Min(rawLength, maxCount);
        var unique = ImmutableArray.CreateBuilder<string>(initialCapacity);
        var seen = new HashSet<string>(initialCapacity, StringComparer.Ordinal);

        foreach (JsonElement item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Every element of '{argName}' must be a non-empty ticker symbol string.",
                    argName);
            }

            string? raw = item.GetString();
            if (string.IsNullOrWhiteSpace(raw))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Every element of '{argName}' must be a non-empty ticker symbol string.",
                    argName);
            }

            for (int i = 0; i < raw.Length; i++)
            {
                if (char.IsControl(raw[i]))
                {
                    throw new ToolException(
                        ToolErrorCodes.InvalidArgument,
                        $"Argument '{argName}' must not contain control characters.",
                        argName);
                }
            }

            string canonical = SymbolResolver.Canonical(raw, argName, allowSynthetic: false);
            if (seen.Add(canonical))
            {
                if (unique.Count >= maxCount)
                {
                    throw new ToolException(
                        ToolErrorCodes.LimitExceeded,
                        string.Create(CultureInfo.InvariantCulture, $"Argument '{argName}' exceeds the maximum of {maxCount} distinct symbols."),
                        argName);
                }

                unique.Add(canonical);
            }
        }

        if (unique.Count < minCount)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                string.Create(CultureInfo.InvariantCulture, $"Argument '{argName}' must contain at least {minCount} distinct symbols."),
                argName);
        }

        return unique.ToImmutable();
    }

    /// <summary>Reads an optional non-negative finite double argument bounded above by <paramref name="maxValue"/>.</summary>
    public static double? ParseOptionalNonNegativeDouble(
        JsonElement arguments,
        string argName,
        double maxValue = 1_000_000.0)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out JsonElement prop))
        {
            return null;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetDouble(out double value) || !double.IsFinite(value))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be a finite number.",
                argName);
        }

        if (value < 0.0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be non-negative.",
                argName);
        }

        if (value > maxValue)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                string.Create(CultureInfo.InvariantCulture, $"Argument '{argName}' must not exceed {maxValue}."),
                argName);
        }

        return value == 0.0 ? 0.0 : value;
    }

    /// <summary>Reads and validates a BH-FDR alpha threshold strictly in (0, 1).</summary>
    public static double ParseBhFdrAlpha(JsonElement arguments, string argName, double defaultValue)
    {
        double alpha = ParseFiniteDouble(arguments, argName, defaultValue);
        try
        {
            PairTradingDefaults.ValidateBhFdrAlpha(alpha);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                SanitizeMessage(ex.Message),
                argName);
        }

        return alpha;
    }

    /// <summary>Reads an optional <see cref="PairCapitalBaseMode"/> enum argument.</summary>
    public static PairCapitalBaseMode ParseCapitalBaseMode(
        JsonElement arguments,
        string argName,
        PairCapitalBaseMode defaultValue)
    {
        string? raw = ParseOptionalNonEmptyString(arguments, argName);
        if (raw is null)
        {
            return defaultValue;
        }

        return raw switch
        {
            nameof(PairCapitalBaseMode.GrossNotional) => PairCapitalBaseMode.GrossNotional,
            nameof(PairCapitalBaseMode.SingleLeg) => PairCapitalBaseMode.SingleLeg,
            nameof(PairCapitalBaseMode.Margin30Percent) => PairCapitalBaseMode.Margin30Percent,
            _ => throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be one of: GrossNotional, SingleLeg, Margin30Percent.",
                argName),
        };
    }

    /// <summary>Ensures <paramref name="startDate"/> is on or before <paramref name="endDate"/> when both are supplied.</summary>
    public static void ValidateDateRange(
        DateOnly? startDate,
        DateOnly? endDate,
        string startArgName = "startDate",
        string endArgName = "endDate")
    {
        if (startDate.HasValue && endDate.HasValue && startDate.Value > endDate.Value)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{startArgName}' must be on or before '{endArgName}'.",
                startArgName);
        }
    }

    /// <summary>
    /// Maps domain exceptions thrown by the pair-trading service into structured <see cref="ToolException"/> instances,
    /// rethrowing <see cref="OperationCanceledException"/> unchanged and scrubbing any absolute filesystem paths.
    /// </summary>
    public static ToolException MapDomainException(Exception ex, string? defaultParam = null)
    {
        if (ex is ToolException toolEx)
        {
            return toolEx;
        }

        if (ex is OperationCanceledException)
        {
            ExceptionDispatchInfo.Capture(ex).Throw();
        }

        string message = SanitizeMessage(ex.Message);
        return ex switch
        {
            ArgumentException argEx => new ToolException(
                ToolErrorCodes.InvalidArgument,
                message,
                string.IsNullOrWhiteSpace(argEx.ParamName) ? defaultParam : argEx.ParamName),
            OverflowException => new ToolException(
                ToolErrorCodes.InvalidArgument,
                message,
                defaultParam),
            KeyNotFoundException => new ToolException(
                ToolErrorCodes.SymbolNotFound,
                message,
                defaultParam),
            _ => new ToolException(
                ToolErrorCodes.DataUnavailable,
                message,
                defaultParam),
        };
    }

    /// <summary>Writes an <see cref="HonestValue{T}"/> carrying a nullable double with optional output rounding.</summary>
    public static void WriteHonestDouble(Utf8JsonWriter writer, string propertyName, HonestValue<double?> honest, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        if (honest.HasValue && honest.Value is { } v && double.IsFinite(v))
        {
            double rounded = SeriesOutputOptions.RoundIfRequested(v, decimalPlaces);
            writer.WriteNumber("value", rounded == 0.0 ? 0.0 : rounded);
        }
        else
        {
            writer.WriteNull("value");
        }

        writer.WriteString("status", honest.Status.ToString());
        if (!string.IsNullOrWhiteSpace(honest.Reason))
        {
            writer.WriteString("reason", honest.Reason);
        }

        writer.WriteEndObject();
    }

    /// <summary>Writes an <see cref="HonestValue{T}"/> carrying a nullable decimal directly as a JSON number.</summary>
    public static void WriteHonestDecimal(Utf8JsonWriter writer, string propertyName, HonestValue<decimal?> honest, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        if (honest.HasValue && honest.Value is { } v)
        {
            decimal rounded = SeriesOutputOptions.RoundIfRequested(v, decimalPlaces);
            writer.WriteNumber("value", rounded == 0m ? 0m : rounded);
        }
        else
        {
            writer.WriteNull("value");
        }

        writer.WriteString("status", honest.Status.ToString());
        if (!string.IsNullOrWhiteSpace(honest.Reason))
        {
            writer.WriteString("reason", honest.Reason);
        }

        writer.WriteEndObject();
    }

    /// <summary>Writes an <see cref="HonestValue{T}"/> carrying a nullable string.</summary>
    public static void WriteHonestString(Utf8JsonWriter writer, string propertyName, HonestValue<string?> honest)
    {
        writer.WriteStartObject(propertyName);
        if (honest.HasValue && honest.Value is { } v)
        {
            writer.WriteString("value", v);
        }
        else
        {
            writer.WriteNull("value");
        }

        writer.WriteString("status", honest.Status.ToString());
        if (!string.IsNullOrWhiteSpace(honest.Reason))
        {
            writer.WriteString("reason", honest.Reason);
        }

        writer.WriteEndObject();
    }

    /// <summary>Writes a <see cref="LotSizingResult"/> object with exact decimal JSON numbers.</summary>
    public static void WriteLotSizing(Utf8JsonWriter writer, string propertyName, LotSizingResult sizing, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteNumber("lotSizeY", sizing.LotSizeY);
        writer.WriteNumber("lotSizeX", sizing.LotSizeX);
        writer.WriteNumber("sharesY", sizing.SharesY);
        writer.WriteNumber("sharesX", sizing.SharesX);
        decimal allocated = SeriesOutputOptions.RoundIfRequested(sizing.AllocatedGrossCapital, decimalPlaces);
        writer.WriteNumber("allocatedGrossCapital", allocated == 0m ? 0m : allocated);
        WriteHonestDecimal(writer, "notionalY", sizing.NotionalY, decimalPlaces);
        WriteHonestDecimal(writer, "notionalX", sizing.NotionalX, decimalPlaces);
        WriteHonestDecimal(writer, "netNotional", sizing.NetNotional, decimalPlaces);
        WriteHonestDouble(writer, "roundingTrackingErrorRatio", sizing.RoundingTrackingErrorRatio, decimalPlaces);
        writer.WriteNumber("stepDownCount", sizing.StepDownCount);
        writer.WriteBoolean("passedRoundingCheck", sizing.PassedRoundingCheck);
        writer.WriteEndObject();
    }

    /// <summary>
    /// Writes a warnings array capped at <paramref name="maxWarnings"/>, emitting truncation metadata
    /// (<c>warningsTruncated</c> and <c>totalWarningCount</c>) whenever warnings are clipped.
    /// </summary>
    public static void WriteWarnings(Utf8JsonWriter writer, ImmutableArray<string> warnings, int maxWarnings)
    {
        int total = warnings.IsDefault ? 0 : warnings.Length;
        int cap = Math.Max(0, maxWarnings);
        int emitCount = Math.Min(total, cap);

        writer.WriteStartArray("warnings");
        for (int i = 0; i < emitCount; i++)
        {
            writer.WriteStringValue(warnings[i]);
        }

        writer.WriteEndArray();

        if (total > cap)
        {
            writer.WriteBoolean("warningsTruncated", true);
            writer.WriteNumber("totalWarningCount", total);
        }
    }

    /// <summary>Writes the standard research-not-advice disclaimer field.</summary>
    public static void WriteDisclaimer(Utf8JsonWriter writer)
    {
        writer.WriteString("disclaimer", McpDisclaimerConstants.ResearchNotAdvice);
    }

    /// <summary>Serializes a <see cref="PairSpreadAnalysisResponse"/> to JSON.</summary>
    public static void WritePairSpreadAnalysisResponse(
        Utf8JsonWriter writer,
        PairSpreadAnalysisResponse response,
        int maxWarnings,
        int? decimalPlaces)
    {
        writer.WriteStartObject();
        writer.WriteString("pairId", response.Pair.PairId);
        writer.WriteString("symbolY", response.SymbolY);
        writer.WriteString("symbolX", response.SymbolX);
        writer.WriteString("asOfDate", ToolJson.FormatDate(response.AsOfDate));
        WriteHonestString(writer, "currency", response.Currency);
        WriteHonestString(writer, "signalPriceBasis", response.SignalPriceBasis);
        WriteHonestString(writer, "accountingPriceBasis", response.AccountingPriceBasis);
        writer.WriteString("gateClassification", response.GateClassification.ToString());
        WriteUnitRootPrecheck(writer, "precheckY", response.PrecheckY, decimalPlaces);
        WriteUnitRootPrecheck(writer, "precheckX", response.PrecheckX, decimalPlaces);
        WriteEngleGranger(writer, "engleGranger", response.EngleGranger, decimalPlaces);
        WriteKpss(writer, "kpss", response.Kpss, decimalPlaces);
        WriteTls(writer, "tls", response.Tls, decimalPlaces);
        WriteJohansen(writer, "johansen", response.Johansen, decimalPlaces);
        WriteOuHalfLife(writer, "ouHalfLife", response.OuHalfLife, decimalPlaces);
        WriteLaggedZScore(writer, "latestZScore", response.LatestZScore, decimalPlaces);
        WriteCusum(writer, "cusum", response.Cusum, decimalPlaces);
        WriteLotSizing(writer, "positionSizing", response.PositionSizing, decimalPlaces);
        WriteFsmTransition(writer, "fsmTransition", response.FsmTransition, decimalPlaces);
        if (response.OptimalThreshold is not null)
        {
            WriteOptimalThreshold(writer, "optimalThreshold", response.OptimalThreshold, decimalPlaces);
        }

        WriteWarnings(writer, response.Warnings, maxWarnings);
        WriteDisclaimer(writer);
        writer.WriteEndObject();
    }

    /// <summary>Serializes a <see cref="PairRiskEvaluationResponse"/> to JSON.</summary>
    public static void WritePairRiskEvaluationResponse(
        Utf8JsonWriter writer,
        PairRiskEvaluationResponse response,
        int maxWarnings,
        int? decimalPlaces)
    {
        writer.WriteStartObject();
        writer.WriteString("pairId", response.Pair.PairId);
        writer.WriteString("symbolY", response.SymbolY);
        writer.WriteString("symbolX", response.SymbolX);
        writer.WriteString("asOfDate", ToolJson.FormatDate(response.AsOfDate));
        WriteHonestString(writer, "benchmarkSymbol", response.BenchmarkSymbol);
        WriteHonestDouble(writer, "betaY", response.BetaY, decimalPlaces);
        WriteHonestDouble(writer, "betaX", response.BetaX, decimalPlaces);
        WriteHonestDouble(writer, "netMarketBetaExposure", response.NetMarketBetaExposure, decimalPlaces);
        WriteLotSizing(writer, "lotSizing", response.LotSizing, decimalPlaces);
        WriteHonestDecimal(writer, "shortBorrowFeeEstimate", response.ShortBorrowFeeEstimate, decimalPlaces);
        WriteHonestString(writer, "earningsCalendarRisk", response.EarningsCalendarRisk);
        WriteHonestString(writer, "shortSaleRestrictionRisk", response.ShortSaleRestrictionRisk);
        WriteHonestString(writer, "orderBookLiquidityRisk", response.OrderBookLiquidityRisk);
        WriteWarnings(writer, response.Warnings, maxWarnings);
        WriteDisclaimer(writer);
        writer.WriteEndObject();
    }

    /// <summary>Serializes a <see cref="PairScreenResponse"/> to JSON.</summary>
    public static void WritePairScreenResponse(
        Utf8JsonWriter writer,
        PairScreenResponse response,
        int maxWarnings,
        int? decimalPlaces)
    {
        writer.WriteStartObject();
        WritePairScreenSummary(writer, response);
        writer.WriteBoolean("isTruncated", response.IsTruncated);
        if (!string.IsNullOrWhiteSpace(response.ResultHandleId))
        {
            writer.WriteString("resultHandleId", response.ResultHandleId);
        }
        else
        {
            writer.WriteNull("resultHandleId");
        }

        writer.WriteStartArray("candidates");
        if (!response.Candidates.IsDefault)
        {
            foreach (PairScreenCandidate candidate in response.Candidates)
            {
                WritePairScreenCandidate(writer, candidate, decimalPlaces);
            }
        }

        writer.WriteEndArray();

        WritePairReasonCounts(writer, "excludedReasonCounts", response.ExcludedReasonCounts);
        if (response.FrozenBy is { } diagnostics)
        {
            WriteFrozenBy(writer, diagnostics);
        }

        WriteWarnings(writer, response.Warnings, maxWarnings);
        WriteDisclaimer(writer);
        writer.WriteEndObject();
    }

    private static void WritePairScreenSummary(Utf8JsonWriter writer, PairScreenResponse response)
    {
        writer.WriteString("asOfDate", ToolJson.FormatDate(response.AsOfDate));
        writer.WriteNumber("evaluatedSymbolCount", response.EvaluatedSymbolCount);
        writer.WriteNumber("preFilterPairCount", response.PreFilterPairCount);
        writer.WriteNumber("evaluatedPairCount", response.EvaluatedPairCount);
        writer.WriteNumber("significantPairCount", response.SignificantPairCount);
    }

    internal static void WritePairScreenPage(Utf8JsonWriter writer, PairScreenResponse response, string handle,
        int offset, int limit, int retained, int returned, int maxWarnings)
    {
        writer.WriteStartObject();
        writer.WriteString("handleId", handle);
        WritePairScreenSummary(writer, response);
        writer.WriteNumber("retainedCount", retained);
        writer.WriteNumber("returnedCount", returned);
        writer.WriteBoolean("originalIsTruncated", response.IsTruncated);
        writer.WriteNumber("offset", offset);
        writer.WriteNumber("limit", limit);
        int end = offset + returned;
        writer.WriteBoolean("hasMoreRetained", end < retained);
        writer.WriteStartArray("candidates");
        for (int i = offset; i < end; i++)
        {
            WritePairScreenCandidate(writer, response.Candidates[i], decimalPlaces: null);
        }

        writer.WriteEndArray();
        WriteWarnings(writer, response.Warnings, maxWarnings);
        WriteDisclaimer(writer);
        writer.WriteEndObject();
    }

    private static void WritePairReasonCounts(Utf8JsonWriter writer, string name,
        ImmutableDictionary<string, int> counts)
    {
        writer.WriteStartObject(name);
        if (counts is { Count: > 0 })
        {
            var entries = new KeyValuePair<string, int>[counts.Count];
            int idx = 0;
            foreach (KeyValuePair<string, int> kv in counts)
            {
                entries[idx++] = kv;
            }

            Array.Sort(entries, static (a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));
            for (int i = 0; i < entries.Length; i++)
            {
                writer.WriteNumber(entries[i].Key, entries[i].Value);
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteFrozenBy(Utf8JsonWriter writer, FrozenByScreenReport report)
    {
        writer.WriteStartObject("frozenBy");
        writer.WriteString("familyPolicy", report.FamilyPolicy);
        writer.WriteString("familySha256", report.FamilySha256);
        writer.WriteNumber("familySize", report.FamilySize);
        writer.WriteNumber("attemptedCount", report.AttemptedCount);
        writer.WriteNumber("validCount", report.ValidCount);
        writer.WriteNumber("unassessedCount", report.UnassessedCount);
        writer.WriteNumber("numericalThresholdPassCount", report.NumericalThresholdPassCount);
        writer.WriteNumber("exploratoryBhPassCount", report.ExploratoryBhPassCount);
        WriteFiniteDouble(writer, "alpha", report.Alpha, decimalPlaces: null);
        WriteFiniteDouble(writer, "harmonicFactor", report.HarmonicFactor, decimalPlaces: null);
        writer.WriteString("numericalStatus", report.NumericalStatus);
        writer.WriteString("guaranteeStatus", report.GuaranteeStatus);
        writer.WriteNumber("returnedRows", report.Rows.Length);
        writer.WriteBoolean("areRowsCapped", report.AreRowsCapped);
        WritePairReasonCounts(writer, "preFamilyExclusions", report.PreFamilyExclusions);
        WritePairReasonCounts(writer, "unassessedReasonCounts", report.UnassessedReasonCounts);
        writer.WriteStartArray("rows");
        foreach (FrozenByScreenRow row in report.Rows)
        {
            writer.WriteStartObject();
            writer.WriteString("pairId", row.Pair.PairId);
            writer.WriteString("symbolA", row.Pair.SymbolA);
            writer.WriteString("symbolB", row.Pair.SymbolB);
            writer.WriteBoolean("attempted", row.Attempted);
            writer.WriteString("unassessedReason", row.UnassessedReason);
            if (row.Rank is { } rank) writer.WriteNumber("rank", rank);
            else writer.WriteNull("rank");
            if (row.RawPValue is { } raw) WriteFiniteDouble(writer, "rawPValue", raw, decimalPlaces: null);
            else writer.WriteNull("rawPValue");
            if (row.AdjustedQValue is { } q) WriteFiniteDouble(writer, "adjustedQValue", q, decimalPlaces: null);
            else writer.WriteNull("adjustedQValue");
            if (row.MeetsNumericalByThreshold is { } passes) writer.WriteBoolean("meetsNumericalByThreshold", passes);
            else writer.WriteNull("meetsNumericalByThreshold");
            writer.WriteString("selectedTestDirection", row.SelectedTestDirection?.ToString());
            writer.WriteString("diagnosticResidualDirection", row.DiagnosticResidualDirection?.ToString());
            if (row.EgKpssEvidenceConflict is { } conflict) writer.WriteBoolean("egKpssEvidenceConflict", conflict);
            else writer.WriteNull("egKpssEvidenceConflict");
            if (row.EgLagYOnX is { } yLag) writer.WriteNumber("egLagYOnX", yLag);
            if (row.EgLagXOnY is { } xLag) writer.WriteNumber("egLagXOnY", xLag);
            if (row.PrecheckA is { } preA) WriteUnitRootPrecheck(writer, "precheckA", preA, decimalPlaces: null);
            if (row.PrecheckB is { } preB) WriteUnitRootPrecheck(writer, "precheckB", preB, decimalPlaces: null);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>Serializes a <see cref="PairBacktestResponse"/> to JSON with trade truncation and exact decimal numbers.</summary>
    public static void WritePairBacktestResponse(
        Utf8JsonWriter writer,
        PairBacktestResponse response,
        int maxReturnedTrades,
        int maxWarnings,
        int? decimalPlaces)
    {
        writer.WriteStartObject();
        writer.WriteString("pairId", response.Pair.PairId);
        writer.WriteString("symbolY", response.SymbolY);
        writer.WriteString("symbolX", response.SymbolX);
        writer.WriteString("formationStartDate", ToolJson.FormatDate(response.FormationStartDate));
        writer.WriteString("formationEndDate", ToolJson.FormatDate(response.FormationEndDate));
        writer.WriteString("tradingStartDate", ToolJson.FormatDate(response.TradingStartDate));
        writer.WriteString("tradingEndDate", ToolJson.FormatDate(response.TradingEndDate));
        WriteRoundedDecimal(writer, "allocatedGrossCapital", response.AllocatedGrossCapital, decimalPlaces);
        writer.WriteString("capitalBaseMode", response.CapitalBaseMode.ToString());
        writer.WriteNumber("totalTrades", response.TotalTrades);
        WriteHonestDouble(writer, "winRate", response.WinRate, decimalPlaces);
        WriteHonestDecimal(writer, "grossTotalPnl", response.GrossTotalPnl, decimalPlaces);
        WriteHonestDecimal(writer, "netTotalPnl", response.NetTotalPnl, decimalPlaces);
        WriteHonestDouble(writer, "grossReturnRatio", response.GrossReturnRatio, decimalPlaces);
        WriteHonestDouble(writer, "netReturnRatio", response.NetReturnRatio, decimalPlaces);
        WriteHonestDouble(writer, "grossSharpeRatio", response.GrossSharpeRatio, decimalPlaces);
        WriteHonestDouble(writer, "netSharpeRatio", response.NetSharpeRatio, decimalPlaces);
        WriteHonestDouble(writer, "grossSortinoRatio", response.GrossSortinoRatio, decimalPlaces);
        WriteHonestDouble(writer, "netSortinoRatio", response.NetSortinoRatio, decimalPlaces);
        WriteHonestDouble(writer, "maxDrawdownRatio", response.MaxDrawdownRatio, decimalPlaces);
        WriteHonestDouble(writer, "profitFactor", response.ProfitFactor, decimalPlaces);
        WriteHonestDouble(writer, "annualizedTurnover", response.AnnualizedTurnover, decimalPlaces);
        WriteHonestDouble(writer, "delayedCloseNetReturnRatio", response.DelayedCloseNetReturnRatio, decimalPlaces);

        int availableTrades = response.Trades.IsDefault ? 0 : response.Trades.Length;
        int tradeCap = Math.Max(0, maxReturnedTrades);
        int returnedTrades = Math.Min(availableTrades, tradeCap);
        writer.WriteNumber("returnedTradeCount", returnedTrades);
        writer.WriteBoolean("tradesTruncated", availableTrades > returnedTrades);

        writer.WriteStartArray("trades");
        for (int i = 0; i < returnedTrades; i++)
        {
            WritePairTradeRecord(writer, response.Trades[i], decimalPlaces);
        }

        writer.WriteEndArray();

        writer.WriteStartArray("costSensitivityGrid");
        if (!response.CostSensitivityGrid.IsDefault)
        {
            foreach (PairCostSensitivityCell cell in response.CostSensitivityGrid)
            {
                WriteCostSensitivityCell(writer, cell, decimalPlaces);
            }
        }

        writer.WriteEndArray();

        if (response.BreakEvenOneWayCostBps is not null)
        {
            WriteHonestDecimal(writer, "breakEvenOneWayCostBps", response.BreakEvenOneWayCostBps, decimalPlaces);
        }

        if (response.OptimalThreshold is not null)
        {
            WriteOptimalThreshold(writer, "optimalThreshold", response.OptimalThreshold, decimalPlaces);
        }

        WriteWarnings(writer, response.Warnings, maxWarnings);
        WriteDisclaimer(writer);
        writer.WriteEndObject();
    }

    private static void WritePairScreenCandidate(Utf8JsonWriter writer, PairScreenCandidate candidate, int? decimalPlaces)
    {
        writer.WriteStartObject();
        writer.WriteString("pairId", candidate.Pair.PairId);
        writer.WriteString("symbolA", candidate.Pair.SymbolA);
        writer.WriteString("symbolB", candidate.Pair.SymbolB);
        writer.WriteString("gateClassification", candidate.GateClassification.ToString());
        WriteHonestDouble(writer, "rawPValue", candidate.RawPValue, decimalPlaces);
        WriteHonestDouble(writer, "adjustedQValue", candidate.AdjustedQValue, decimalPlaces);
        WriteHonestDouble(writer, "hedgeRatioOls", candidate.HedgeRatioOls, decimalPlaces);
        WriteHonestDouble(writer, "hedgeRatioTls", candidate.HedgeRatioTls, decimalPlaces);
        WriteHonestDouble(writer, "ouHalfLifeDays", candidate.OuHalfLifeDays, decimalPlaces);
        WriteHonestDouble(writer, "latestZScore", candidate.LatestZScore, decimalPlaces);
        WriteHonestString(writer, "priceBasisStatus", candidate.PriceBasisStatus);
        writer.WriteEndObject();
    }

    private static void WritePairTradeRecord(Utf8JsonWriter writer, PairTradeRecord trade, int? decimalPlaces)
    {
        writer.WriteStartObject();
        writer.WriteNumber("tradeNumber", trade.TradeNumber);
        writer.WriteString("side", trade.Side.ToString());
        writer.WriteString("entryDate", ToolJson.FormatDate(trade.EntryDate));
        writer.WriteString("exitDate", ToolJson.FormatDate(trade.ExitDate));
        writer.WriteNumber("holdingTradingDays", trade.HoldingTradingDays);
        writer.WriteNumber("sharesY", trade.SharesY);
        writer.WriteNumber("sharesX", trade.SharesX);
        WriteRoundedDecimal(writer, "entryPriceY", trade.EntryPriceY, decimalPlaces);
        WriteRoundedDecimal(writer, "entryPriceX", trade.EntryPriceX, decimalPlaces);
        WriteRoundedDecimal(writer, "exitPriceY", trade.ExitPriceY, decimalPlaces);
        WriteRoundedDecimal(writer, "exitPriceX", trade.ExitPriceX, decimalPlaces);
        WriteRoundedDecimal(writer, "grossPnl", trade.GrossPnl, decimalPlaces);
        WriteRoundedDecimal(writer, "transactionCosts", trade.TransactionCosts, decimalPlaces);
        WriteRoundedDecimal(writer, "borrowCosts", trade.BorrowCosts, decimalPlaces);
        WriteRoundedDecimal(writer, "netDividends", trade.NetDividends, decimalPlaces);
        WriteRoundedDecimal(writer, "netPnl", trade.NetPnl, decimalPlaces);
        writer.WriteString("exitReason", trade.ExitReason);
        writer.WriteEndObject();
    }

    private static void WriteCostSensitivityCell(Utf8JsonWriter writer, PairCostSensitivityCell cell, int? decimalPlaces)
    {
        writer.WriteStartObject();
        WriteFiniteDouble(writer, "oneWayCostBps", cell.OneWayCostBps, decimalPlaces);
        WriteFiniteDouble(writer, "annualBorrowRatePercent", cell.AnnualBorrowRatePercent, decimalPlaces);
        WriteHonestDecimal(writer, "netTotalPnl", cell.NetTotalPnl, decimalPlaces);
        WriteHonestDouble(writer, "netReturnRatio", cell.NetReturnRatio, decimalPlaces);
        WriteHonestDouble(writer, "netSharpeRatio", cell.NetSharpeRatio, decimalPlaces);
        writer.WriteEndObject();
    }

    private static void WriteRoundedDecimal(Utf8JsonWriter writer, string propertyName, decimal value, int? decimalPlaces)
    {
        decimal rounded = SeriesOutputOptions.RoundIfRequested(value, decimalPlaces);
        writer.WriteNumber(propertyName, rounded == 0m ? 0m : rounded);
    }

    private static void WriteUnitRootPrecheck(Utf8JsonWriter writer, string propertyName, UnitRootPrecheckResult result, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteString("symbol", result.Symbol);
        writer.WriteBoolean("isIntegratedOrderOne", result.IsIntegratedOrderOne);
        WriteHonestDouble(writer, "levelAdfStatistic", result.LevelAdfStatistic, decimalPlaces);
        WriteHonestDouble(writer, "levelAdfPValue", result.LevelAdfPValue, decimalPlaces);
        WriteHonestDouble(writer, "diffAdfStatistic", result.DiffAdfStatistic, decimalPlaces);
        WriteHonestDouble(writer, "diffAdfPValue", result.DiffAdfPValue, decimalPlaces);
        writer.WriteNumber("selectedLagLevel", result.SelectedLagLevel);
        writer.WriteNumber("selectedLagDiff", result.SelectedLagDiff);
        writer.WriteNumber("sampleSize", result.SampleSize);
        writer.WriteEndObject();
    }

    private static void WriteEngleGranger(Utf8JsonWriter writer, string propertyName, EngleGrangerResult result, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteString("selectedDirection", result.SelectedDirection.ToString());
        WriteEngleGrangerDirection(writer, "yOnX", result.YOnX, decimalPlaces);
        WriteEngleGrangerDirection(writer, "xOnY", result.XOnY, decimalPlaces);
        WriteHonestDouble(writer, "bonferroniPValue", result.BonferroniPValue, decimalPlaces);
        writer.WriteBoolean("passesAtAlpha5Percent", result.PassesAtAlpha5Percent);
        writer.WriteEndObject();
    }

    private static void WriteEngleGrangerDirection(Utf8JsonWriter writer, string propertyName, EngleGrangerDirectionResult result, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteString("direction", result.Direction.ToString());
        WriteHonestDouble(writer, "intercept", result.Intercept, decimalPlaces);
        WriteHonestDouble(writer, "hedgeRatio", result.HedgeRatio, decimalPlaces);
        WriteHonestDouble(writer, "adfStatistic", result.AdfStatistic, decimalPlaces);
        WriteHonestDouble(writer, "rawPValue", result.RawPValue, decimalPlaces);
        WriteHonestDouble(writer, "criticalValue5Percent", result.CriticalValue5Percent, decimalPlaces);
        writer.WriteNumber("selectedLag", result.SelectedLag);
        writer.WriteNumber("sampleSize", result.SampleSize);
        writer.WriteEndObject();
    }

    private static void WriteKpss(Utf8JsonWriter writer, string propertyName, KpssResult result, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        WriteHonestDouble(writer, "statistic", result.Statistic, decimalPlaces);
        WriteHonestDouble(writer, "pValue", result.PValue, decimalPlaces);
        writer.WriteBoolean("isPValueTruncated", result.IsPValueTruncated);
        writer.WriteNumber("bandwidth", result.Bandwidth);
        writer.WriteBoolean("rejectsStationarityAt5Percent", result.RejectsStationarityAt5Percent);
        writer.WriteEndObject();
    }

    private static void WriteTls(Utf8JsonWriter writer, string propertyName, TlsRegressionResult result, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        WriteHonestDouble(writer, "hedgeRatio", result.HedgeRatio, decimalPlaces);
        WriteHonestDouble(writer, "intercept", result.Intercept, decimalPlaces);
        WriteHonestDouble(writer, "residualVariance", result.ResidualVariance, decimalPlaces);
        writer.WriteNumber("sampleSize", result.SampleSize);
        writer.WriteEndObject();
    }

    private static void WriteJohansen(Utf8JsonWriter writer, string propertyName, JohansenResult result, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteNumber("arDiffLags", result.ArDiffLags);
        writer.WriteNumber("deterministicOrder", result.DeterministicOrder);
        writer.WriteNumber("cointegrationRank95", result.CointegrationRank95);
        WriteHonestDouble(writer, "traceStatRank0", result.TraceStatRank0, decimalPlaces);
        WriteHonestDouble(writer, "traceCritical95Rank0", result.TraceCritical95Rank0, decimalPlaces);
        WriteHonestDouble(writer, "maxEigenStatRank0", result.MaxEigenStatRank0, decimalPlaces);
        WriteHonestDouble(writer, "maxEigenCritical95Rank0", result.MaxEigenCritical95Rank0, decimalPlaces);
        WriteHonestDouble(writer, "rank1TraceStatistic", result.Rank1TraceStatistic, decimalPlaces);
        WriteHonestDouble(writer, "rank1MaxEigenStatistic", result.Rank1MaxEigenStatistic, decimalPlaces);
        WriteFiniteDouble(writer, "rank1TraceCritical95", result.Rank1TraceCritical95, decimalPlaces);
        WriteFiniteDouble(writer, "rank1MaxEigenCritical95", result.Rank1MaxEigenCritical95, decimalPlaces);
        WriteHonestDouble(writer, "normalizedHedgeRatio", result.NormalizedHedgeRatio, decimalPlaces);
        writer.WriteNumber("sampleSize", result.SampleSize);
        writer.WriteEndObject();
    }

    private static void WriteOuHalfLife(Utf8JsonWriter writer, string propertyName, OuHalfLifeResult result, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        WriteHonestDouble(writer, "phi", result.Phi, decimalPlaces);
        WriteHonestDouble(writer, "halfLifeTradingDays", result.HalfLifeTradingDays, decimalPlaces);
        writer.WriteBoolean("isMeanReverting", result.IsMeanReverting);
        writer.WriteNumber("sampleSize", result.SampleSize);
        writer.WriteEndObject();
    }

    private static void WriteLaggedZScore(Utf8JsonWriter writer, string propertyName, LaggedZScoreSnapshot snapshot, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteString("tradingDate", ToolJson.FormatDate(snapshot.TradingDate));
        writer.WriteNumber("window", snapshot.Window);
        WriteHonestDouble(writer, "spreadValue", snapshot.SpreadValue, decimalPlaces);
        WriteHonestDouble(writer, "laggedMean", snapshot.LaggedMean, decimalPlaces);
        WriteHonestDouble(writer, "laggedStdDev", snapshot.LaggedStdDev, decimalPlaces);
        WriteHonestDouble(writer, "zScore", snapshot.ZScore, decimalPlaces);
        writer.WriteEndObject();
    }

    private static void WriteCusum(Utf8JsonWriter writer, string propertyName, OlsCusumResult result, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        WriteHonestDouble(writer, "maxStatistic", result.MaxStatistic, decimalPlaces);
        WriteHonestDouble(writer, "criticalValue5Percent", result.CriticalValue5Percent, decimalPlaces);
        WriteHonestDouble(writer, "pValue", result.PValue, decimalPlaces);
        writer.WriteBoolean("isRegimeBroken", result.IsRegimeBroken);
        writer.WriteNumber("sampleSize", result.SampleSize);
        writer.WriteEndObject();
    }

    private static void WriteFsmTransition(Utf8JsonWriter writer, string propertyName, PairFsmTransition transition, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteString("state", transition.State.ToString());
        writer.WriteString("action", transition.Action.ToString());
        writer.WriteString("effectiveExitPriority", transition.EffectiveExitPriority.ToString());
        WriteOrthogonalState(writer, "nextState", transition.NextState, decimalPlaces);
        writer.WriteStartArray("reasonCodes");
        if (!transition.ReasonCodes.IsDefault)
        {
            foreach (string code in transition.ReasonCodes)
            {
                writer.WriteStringValue(code);
            }
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteOrthogonalState(Utf8JsonWriter writer, string propertyName, PairRuntimeOrthogonalState state, int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteString("positionSide", state.PositionSide.ToString());
        if (state.EntryDate is { } entryDate)
        {
            writer.WriteString("entryDate", ToolJson.FormatDate(entryDate));
        }
        else
        {
            writer.WriteNull("entryDate");
        }

        writer.WriteNumber("holdingTradingDays", state.HoldingTradingDays);
        writer.WriteNumber("cooldownRemainingDays", state.CooldownRemainingDays);
        writer.WriteString("pendingExitPriority", state.PendingExitPriority.ToString());
        WriteFiniteDouble(writer, "entryHedgeRatio", state.EntryHedgeRatio, decimalPlaces);
        writer.WriteNumber("sharesY", state.SharesY);
        writer.WriteNumber("sharesX", state.SharesX);
        decimal borrow = SeriesOutputOptions.RoundIfRequested(state.CumulativeBorrowCost, decimalPlaces);
        decimal dividends = SeriesOutputOptions.RoundIfRequested(state.CumulativeNetDividends, decimalPlaces);
        writer.WriteNumber("cumulativeBorrowCost", borrow == 0m ? 0m : borrow);
        writer.WriteNumber("cumulativeNetDividends", dividends == 0m ? 0m : dividends);
        writer.WriteEndObject();
    }

    private static void WriteFiniteDouble(Utf8JsonWriter writer, string propertyName, double value, int? decimalPlaces)
    {
        if (double.IsFinite(value))
        {
            double rounded = SeriesOutputOptions.RoundIfRequested(value, decimalPlaces);
            writer.WriteNumber(propertyName, rounded == 0.0 ? 0.0 : rounded);
        }
        else
        {
            writer.WriteNull(propertyName);
        }
    }

    private static string SanitizeMessage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "Pair-trading operation failed.";
        }

        return AbsolutePathRegex().Replace(raw, "[redacted-path]");
    }
}
