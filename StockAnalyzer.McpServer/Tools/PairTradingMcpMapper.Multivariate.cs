#nullable enable

using System;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Services.PairTrading;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

internal static partial class PairTradingMcpMapper
{
    public static MarketConventionsOptions? ParseOptionalMarketConventions(
        JsonElement arguments,
        string argName = "marketConventions")
    {
        if (!TryGetOptionalObject(arguments, argName, out JsonElement obj))
        {
            return null;
        }

        AnnualizationMode annualizationMode = ParseOptionalEnumString(
            obj,
            "annualizationMode",
            AnnualizationMode.Fixed252,
            argName);
        BorrowDayCountBasis borrowDayCountBasis = ParseOptionalEnumString(
            obj,
            "borrowDayCountBasis",
            BorrowDayCountBasis.TradingDays252,
            argName);

        decimal withholdingFactor = PairTradingDefaults.DefaultDividendWithholdingFactor;
        if (ToolArgs.HasNonNullProperty(obj, "dividendWithholdingFactor", out JsonElement wfProp))
        {
            if (wfProp.ValueKind != JsonValueKind.Number || !wfProp.TryGetDecimal(out decimal wfVal))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Argument '{argName}.dividendWithholdingFactor' must be a decimal number.",
                    argName);
            }

            try
            {
                PairTradingDefaults.ValidateDividendWithholdingFactor(wfVal);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, SanitizeMessage(ex.Message), argName);
            }

            withholdingFactor = wfVal;
        }

        return new MarketConventionsOptions
        {
            AnnualizationMode = annualizationMode,
            BorrowDayCountBasis = borrowDayCountBasis,
            DividendWithholdingFactor = withholdingFactor,
        };
    }

    /// <summary>Parses an optional nested <see cref="HedgeModelOptions"/> JSON object.</summary>
    public static HedgeModelOptions? ParseOptionalHedgeModel(
        JsonElement arguments,
        string argName = "hedgeModel")
    {
        if (!TryGetOptionalObject(arguments, argName, out JsonElement obj))
        {
            return null;
        }

        HedgeEstimationMethod method = ParseOptionalEnumString(
            obj,
            "method",
            HedgeEstimationMethod.StaticFormationOls,
            argName);
        double kalmanDelta = ParseFiniteDouble(obj, "kalmanDelta", PairTradingDefaults.DefaultKalmanDelta);
        double? obsVar = ParseOptionalFiniteDouble(obj, "kalmanObservationVarianceOverride");
        double? procVar = ParseOptionalFiniteDouble(obj, "kalmanProcessVarianceOverride");
        bool useFormationMle = ParseOptionalBoolean(obj, "useFormationMle", defaultValue: false);
        int rollingWindow = ParseIntWithinRange(
            obj,
            "rollingWindow",
            PairTradingDefaults.DefaultRollingHedgeWindow,
            PairTradingDefaults.MinRollingHedgeWindow,
            PairTradingDefaults.MaxRollingHedgeWindow);
        double? deadband = ParseOptionalFiniteDouble(obj, "rebalanceDeadband");

        try
        {
            PairTradingDefaults.ValidateKalmanDelta(kalmanDelta);
            PairTradingDefaults.ValidateKalmanVarianceOverrides(obsVar, procVar);
            PairTradingDefaults.ValidateRollingHedgeWindow(rollingWindow);
            if (deadband is { } db)
            {
                PairTradingDefaults.ValidateRebalanceDeadband(db);
            }
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, SanitizeMessage(ex.Message), argName);
        }

        return new HedgeModelOptions
        {
            Method = method,
            KalmanDelta = kalmanDelta,
            KalmanObservationVarianceOverride = obsVar,
            KalmanProcessVarianceOverride = procVar,
            UseFormationMle = useFormationMle,
            RollingWindow = rollingWindow,
            RebalanceDeadband = deadband,
        };
    }

    /// <summary>Parses an optional nested <see cref="SpreadModelOptions"/> JSON object.</summary>
    public static SpreadModelOptions? ParseOptionalSpreadModel(
        JsonElement arguments,
        string argName = "spreadModel")
    {
        if (!TryGetOptionalObject(arguments, argName, out JsonElement obj))
        {
            return null;
        }

        SpreadFormulaType formula = ParseOptionalEnumString(
            obj,
            "formula",
            SpreadFormulaType.LogPriceResidual,
            argName);
        ZScoreMethodType zScoreMethod = ParseOptionalEnumString(
            obj,
            "zScoreMethod",
            ZScoreMethodType.StrictlyLagged,
            argName);
        NeutralizationMode neutralization = ParseOptionalEnumString(
            obj,
            "neutralization",
            NeutralizationMode.CointegrationRatioNeutral,
            argName);
        string? benchmarkSymbol = ParseOptionalSymbol(obj, "benchmarkSymbol");

        return new SpreadModelOptions
        {
            Formula = formula,
            ZScoreMethod = zScoreMethod,
            Neutralization = neutralization,
            BenchmarkSymbol = benchmarkSymbol,
        };
    }

    /// <summary>Validates that <see cref="SpreadModelOptions"/> and <see cref="HedgeModelOptions"/> are compatible.</summary>
    public static void ValidateSpreadAndHedgeCompatibility(
        SpreadModelOptions? spreadModel,
        HedgeModelOptions? hedgeModel)
    {
        SpreadFormulaType formula = spreadModel?.Formula ?? SpreadFormulaType.LogPriceResidual;
        HedgeEstimationMethod method = hedgeModel?.Method ?? HedgeEstimationMethod.StaticFormationOls;
        if (formula is SpreadFormulaType.PriceRatio or SpreadFormulaType.SimplePriceDifference
            && method != HedgeEstimationMethod.StaticFormationOls)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Spread formula '{formula}' does not use a regression hedge ratio and requires hedgeModel.method to be StaticFormationOls.",
                "spreadModel");
        }
    }

    /// <summary>Appends nested object property schemas to an existing JSON schema document.</summary>
    public static string AppendNestedObjectSchemas(string baseSchemaJson, Action<JsonObject> addNestedProperties)
    {
        JsonNode? rootNode = JsonNode.Parse(baseSchemaJson);
        if (rootNode is not JsonObject rootObj || rootObj["properties"] is not JsonObject propsObj)
        {
            return baseSchemaJson;
        }

        addNestedProperties(propsObj);
        return rootObj.ToJsonString();
    }

    /// <summary>Builds JSON schema for nested <c>marketConventions</c> options.</summary>
    public static JsonObject BuildMarketConventionsSchema()
    {
        return new JsonObject
        {
            ["type"] = "object",
            ["description"] = "Market conventions.",
            ["additionalProperties"] = false,
            ["properties"] = new JsonObject
            {
                ["annualizationMode"] = BuildEnumStringSchema("Annualization basis.", Enum.GetNames<AnnualizationMode>()),
                ["borrowDayCountBasis"] = BuildEnumStringSchema("Borrow day-count.", Enum.GetNames<BorrowDayCountBasis>()),
                ["dividendWithholdingFactor"] = new JsonObject
                {
                    ["type"] = "number",
                    ["description"] = "Dividend factor [0,1].",
                },
            },
        };
    }

    /// <summary>Builds JSON schema for nested <c>hedgeModel</c> options.</summary>
    public static JsonObject BuildHedgeModelSchema()
    {
        return new JsonObject
        {
            ["type"] = "object",
            ["description"] = "Hedge ratio model.",
            ["additionalProperties"] = false,
            ["properties"] = new JsonObject
            {
                ["method"] = BuildEnumStringSchema("Hedge estimator.", Enum.GetNames<HedgeEstimationMethod>()),
                ["kalmanDelta"] = new JsonObject { ["type"] = "number", ["description"] = "Kalman delta." },
                ["kalmanObservationVarianceOverride"] = new JsonObject { ["type"] = "number", ["description"] = "Kalman R (>0)." },
                ["kalmanProcessVarianceOverride"] = new JsonObject { ["type"] = "number", ["description"] = "Kalman Q (>=0)." },
                ["useFormationMle"] = new JsonObject { ["type"] = "boolean", ["description"] = "Use formation MLE." },
                ["rollingWindow"] = new JsonObject { ["type"] = "integer", ["description"] = "Rolling window (20..504)." },
                ["rebalanceDeadband"] = new JsonObject { ["type"] = "number", ["description"] = "Rebalance deadband [0,1]." },
            },
        };
    }

    /// <summary>Builds JSON schema for nested <c>spreadModel</c> options.</summary>
    public static JsonObject BuildSpreadModelSchema()
    {
        return new JsonObject
        {
            ["type"] = "object",
            ["description"] = "Spread and Z-score model.",
            ["additionalProperties"] = false,
            ["properties"] = new JsonObject
            {
                ["formula"] = BuildEnumStringSchema("Spread formula.", Enum.GetNames<SpreadFormulaType>()),
                ["zScoreMethod"] = BuildEnumStringSchema("Z-score method.", Enum.GetNames<ZScoreMethodType>()),
                ["neutralization"] = BuildEnumStringSchema("Neutralization mode.", Enum.GetNames<NeutralizationMode>()),
                ["benchmarkSymbol"] = new JsonObject { ["type"] = "string", ["description"] = "Benchmark ticker." },
            },
        };
    }

    /// <summary>Parses an optional integer bounded below (INVALID_ARGUMENT) and above (LIMIT_EXCEEDED).</summary>
    public static int ParseBoundedPositiveLimit(
        JsonElement arguments,
        string argName,
        int defaultValue,
        int min,
        int max)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out JsonElement prop))
        {
            return defaultValue;
        }

        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetInt32(out int value))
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

        return value;
    }

    /// <summary>Builds compact JSON schema for the <c>nettingPairs</c> array argument.</summary>
    public static JsonObject BuildNettingPairsSchema(int maxPairs)
    {
        return new JsonObject
        {
            ["type"] = "array",
            ["description"] = string.Create(CultureInfo.InvariantCulture, $"Pairs (1..{maxPairs})."),
            ["items"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("symbolY", "symbolX", "allocatedGrossCapital"),
                ["properties"] = new JsonObject
                {
                    ["symbolY"] = new JsonObject { ["type"] = "string" },
                    ["symbolX"] = new JsonObject { ["type"] = "string" },
                    ["allocatedGrossCapital"] = new JsonObject { ["type"] = "number" },
                },
            },
        };
    }

    /// <summary>Parses and validates a Phase 2B <see cref="MultivariateStatArbRequest"/> with 4-mode exclusivity.</summary>
    public static MultivariateStatArbRequest ParseMultivariateStatArbRequest(
        JsonElement arguments,
        McpLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);

        string? modeRaw = ParseOptionalNonEmptyString(arguments, "mode");
        if (modeRaw is null || !Enum.TryParse(modeRaw, ignoreCase: false, out MultivariateStatArbMode mode) || !Enum.IsDefined(mode))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "Argument 'mode' must be one of: Johansen, PcaEigenportfolio, FactorResidualRegression, PortfolioNetting.",
                "mode");
        }

        DateOnly? startDate = ParseOptionalDate(arguments, "startDate");
        DateOnly? endDate = ParseOptionalDate(arguments, "endDate");
        ValidateDateRange(startDate, endDate);

        bool strictPriceBasis = ParseOptionalBoolean(arguments, "strictPriceBasis", defaultValue: false);
        bool hasSymbols = ToolArgs.HasNonNullProperty(arguments, "symbols", out _);
        bool hasFactorSymbols = ToolArgs.HasNonNullProperty(arguments, "factorSymbols", out _);
        bool hasNettingPairs = ToolArgs.HasNonNullProperty(arguments, "nettingPairs", out _);
        bool hasJohansenDetOrder = ToolArgs.HasNonNullProperty(arguments, "johansenDetOrder", out _);
        bool hasJohansenArDiffLags = ToolArgs.HasNonNullProperty(arguments, "johansenArDiffLags", out _);
        bool hasPcaMode = ToolArgs.HasNonNullProperty(arguments, "pcaMode", out _);
        bool hasPcaTopComponents = ToolArgs.HasNonNullProperty(arguments, "pcaTopComponents", out _);

        int minLookback = mode == MultivariateStatArbMode.PortfolioNetting
            ? PairTradingDefaults.MinEngleGrangerSampleSize
            : 1;
        int lookbackDays = ParseIntWithinRange(
            arguments,
            "lookbackDays",
            PairTradingDefaults.DefaultFormationLookbackDays,
            minLookback,
            PairTradingDefaults.MaxEngleGrangerSampleSize);

        ImmutableArray<string> symbols = ImmutableArray<string>.Empty;
        ImmutableArray<string> factorSymbols = ImmutableArray<string>.Empty;
        ImmutableArray<NettingPairLegSpec> nettingPairs = ImmutableArray<NettingPairLegSpec>.Empty;

        int johansenDetOrder = PairTradingDefaults.JohansenDeterministicOrder;
        int johansenArDiffLags = PairTradingDefaults.DefaultJohansenArDiffLags;
        int? maxJohansenOverride = null;

        PcaMatrixMode pcaMode = PcaMatrixMode.Correlation;
        int? pcaTopComponents = null;
        int? maxPcaOverride = null;

        double marginRateRatio = 0.30;
        double? annualBorrowRatePercent = null;
        double? oneWayCostBps = null;
        string? marketProfileId = null;
        int zScoreWindow = PairTradingDefaults.DefaultZScoreWindow;
        double entryZ = PairTradingDefaults.DefaultEntryZ;
        double exitZ = PairTradingDefaults.DefaultExitZ;
        double stopZ = PairTradingDefaults.DefaultStopZ;
        double biasZ = PairTradingDefaults.DefaultBiasZ;
        int cooldownTradingDays = PairTradingDefaults.DefaultCooldownTradingDays;
        int maxHoldingTradingDays = PairTradingDefaults.DefaultMaxHoldingTradingDays;
        HedgeModelOptions? hedgeModel = null;
        SpreadModelOptions? spreadModel = null;
        MarketConventionsOptions? marketConventions = null;

        switch (mode)
        {
            case MultivariateStatArbMode.Johansen:
                RejectIfPresent(hasFactorSymbols, "factorSymbols", "Johansen");
                RejectIfPresent(hasNettingPairs, "nettingPairs", "Johansen");
                RejectIfPresent(hasPcaMode, "pcaMode", "Johansen");
                RejectIfPresent(hasPcaTopComponents, "pcaTopComponents", "Johansen");

                symbols = ParseRequiredSymbolsArray(
                    arguments,
                    "symbols",
                    MultivariateStatArbService.MinJohansenAssets,
                    limits.MaxPairMultivariateAssets);
                johansenDetOrder = ParseIntWithinRange(
                    arguments,
                    "johansenDetOrder",
                    PairTradingDefaults.JohansenDeterministicOrder,
                    -1,
                    1);
                johansenArDiffLags = ParseIntWithinRange(
                    arguments,
                    "johansenArDiffLags",
                    PairTradingDefaults.DefaultJohansenArDiffLags,
                    PairTradingDefaults.MinJohansenArDiffLags,
                    PairTradingDefaults.MaxJohansenArDiffLags);
                maxJohansenOverride = limits.MaxPairMultivariateAssets;
                break;

            case MultivariateStatArbMode.PcaEigenportfolio:
                RejectIfPresent(hasFactorSymbols, "factorSymbols", "PcaEigenportfolio");
                RejectIfPresent(hasNettingPairs, "nettingPairs", "PcaEigenportfolio");
                RejectIfPresent(hasJohansenDetOrder, "johansenDetOrder", "PcaEigenportfolio");
                RejectIfPresent(hasJohansenArDiffLags, "johansenArDiffLags", "PcaEigenportfolio");

                int effectivePcaCap = Math.Clamp(
                    limits.MaxPairScreenSymbols,
                    MultivariateStatArbService.MinPcaAssets,
                    MultivariateStatArbService.MaxSupportedPcaAssets);
                symbols = ParseRequiredSymbolsArray(
                    arguments,
                    "symbols",
                    MultivariateStatArbService.MinPcaAssets,
                    effectivePcaCap);
                pcaMode = ParseOptionalEnumString(arguments, "pcaMode", PcaMatrixMode.Correlation, "pcaMode");
                pcaTopComponents = ParseOptionalIntWithinRange(arguments, "pcaTopComponents", 1, symbols.Length);
                maxPcaOverride = effectivePcaCap;
                break;

            case MultivariateStatArbMode.FactorResidualRegression:
                RejectIfPresent(hasNettingPairs, "nettingPairs", "FactorResidualRegression");
                RejectIfPresent(hasJohansenDetOrder, "johansenDetOrder", "FactorResidualRegression");
                RejectIfPresent(hasJohansenArDiffLags, "johansenArDiffLags", "FactorResidualRegression");
                RejectIfPresent(hasPcaMode, "pcaMode", "FactorResidualRegression");
                RejectIfPresent(hasPcaTopComponents, "pcaTopComponents", "FactorResidualRegression");

                symbols = ParseRequiredSymbolsArray(
                    arguments,
                    "symbols",
                    1,
                    limits.MaxPairScreenSymbols);
                factorSymbols = ParseRequiredSymbolsArray(
                    arguments,
                    "factorSymbols",
                    MultivariateStatArbService.MinFactorCount,
                    MultivariateStatArbService.MaxFactorCount);
                break;

            case MultivariateStatArbMode.PortfolioNetting:
                RejectIfPresent(hasSymbols, "symbols", "PortfolioNetting");
                RejectIfPresent(hasFactorSymbols, "factorSymbols", "PortfolioNetting");
                RejectIfPresent(hasJohansenDetOrder, "johansenDetOrder", "PortfolioNetting");
                RejectIfPresent(hasJohansenArDiffLags, "johansenArDiffLags", "PortfolioNetting");
                RejectIfPresent(hasPcaMode, "pcaMode", "PortfolioNetting");
                RejectIfPresent(hasPcaTopComponents, "pcaTopComponents", "PortfolioNetting");

                int effectiveNettingCap = Math.Min(
                    limits.MaxPairNettingPairs,
                    MultivariateStatArbService.MaxPortfolioNettingPairs);
                nettingPairs = ParseNettingPairsArray(arguments, effectiveNettingCap);
                marginRateRatio = ParseFiniteDouble(arguments, "marginRateRatio", 0.30);
                if (marginRateRatio <= 0.0 || marginRateRatio > 1.0)
                {
                    throw new ToolException(ToolErrorCodes.InvalidArgument, "Argument 'marginRateRatio' must be in (0, 1].", "marginRateRatio");
                }

                annualBorrowRatePercent = ParseOptionalNonNegativeDouble(arguments, "annualBorrowRatePercent");
                oneWayCostBps = ParseOptionalNonNegativeDouble(arguments, "oneWayCostBps");
                marketProfileId = ParseOptionalNonEmptyString(arguments, "marketProfileId");
                zScoreWindow = ParseIntWithinRange(
                    arguments,
                    "zScoreWindow",
                    PairTradingDefaults.DefaultZScoreWindow,
                    PairTradingDefaults.MinZScoreWindow,
                    PairTradingDefaults.MaxZScoreWindow);
                entryZ = ParseFiniteDouble(arguments, "entryZ", PairTradingDefaults.DefaultEntryZ);
                exitZ = ParseFiniteDouble(arguments, "exitZ", PairTradingDefaults.DefaultExitZ);
                stopZ = ParseFiniteDouble(arguments, "stopZ", PairTradingDefaults.DefaultStopZ);
                biasZ = ParseFiniteDouble(arguments, "biasZ", PairTradingDefaults.DefaultBiasZ);
                ValidateZThresholds(entryZ, exitZ, stopZ, biasZ);
                cooldownTradingDays = ParseIntWithinRange(
                    arguments,
                    "cooldownTradingDays",
                    PairTradingDefaults.DefaultCooldownTradingDays,
                    PairTradingDefaults.MinCooldownTradingDays,
                    PairTradingDefaults.MaxCooldownTradingDays);
                maxHoldingTradingDays = ParseIntWithinRange(
                    arguments,
                    "maxHoldingTradingDays",
                    PairTradingDefaults.DefaultMaxHoldingTradingDays,
                    1,
                    2520);
                hedgeModel = ParseOptionalHedgeModel(arguments);
                spreadModel = ParseOptionalSpreadModel(arguments);
                ValidateSpreadAndHedgeCompatibility(spreadModel, hedgeModel);
                marketConventions = ParseOptionalMarketConventions(arguments);
                break;
        }

        return new MultivariateStatArbRequest
        {
            Mode = mode,
            Symbols = symbols,
            FactorSymbols = factorSymbols,
            NettingPairs = nettingPairs,
            StartDate = startDate,
            EndDate = endDate,
            LookbackDays = lookbackDays,
            JohansenDetOrder = johansenDetOrder,
            JohansenArDiffLags = johansenArDiffLags,
            PcaMode = pcaMode,
            PcaTopComponents = pcaTopComponents,
            MaxPcaAssetsOverride = maxPcaOverride,
            MaxJohansenAssetsOverride = maxJohansenOverride,
            MarginRateRatio = marginRateRatio,
            AnnualBorrowRatePercent = annualBorrowRatePercent,
            OneWayCostBps = oneWayCostBps,
            MarketProfileId = marketProfileId,
            StrictPriceBasis = strictPriceBasis,
            EntryZ = entryZ,
            ExitZ = exitZ,
            StopZ = stopZ,
            BiasZ = biasZ,
            ZScoreWindow = zScoreWindow,
            CooldownTradingDays = cooldownTradingDays,
            MaxHoldingTradingDays = maxHoldingTradingDays,
            HedgeModel = hedgeModel,
            SpreadModel = spreadModel,
            MarketConventions = marketConventions,
        };
    }

    private static ImmutableArray<NettingPairLegSpec> ParseNettingPairsArray(
        JsonElement arguments,
        int maxPairs)
    {
        const string argName = "nettingPairs";
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out JsonElement prop))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "Argument 'nettingPairs' is required in PortfolioNetting mode.",
                argName);
        }

        if (prop.ValueKind != JsonValueKind.Array)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "Argument 'nettingPairs' must be an array of pair objects.",
                argName);
        }

        int count = prop.GetArrayLength();
        if (count < 1)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                "Argument 'nettingPairs' must contain at least 1 pair.",
                argName);
        }

        if (count > maxPairs)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                string.Create(CultureInfo.InvariantCulture, $"Argument 'nettingPairs' exceeds the maximum of {maxPairs} pairs."),
                argName);
        }

        var builder = ImmutableArray.CreateBuilder<NettingPairLegSpec>(count);
        var seenPairs = new HashSet<string>(count, StringComparer.Ordinal);
        foreach (JsonElement item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    "Every element of 'nettingPairs' must be an object with symbolY, symbolX, and allocatedGrossCapital.",
                    argName);
            }

            string symbolY = ParseRequiredSymbol(item, "symbolY");
            string symbolX = ParseRequiredSymbol(item, "symbolX");
            EnsureDistinctPairSymbols(symbolY, symbolX, argName);

            PairCanonicalKey canonical = PairCanonicalKey.Create(symbolY, symbolX);
            if (!seenPairs.Add(canonical.PairId))
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"Duplicate or reversed pair '{canonical.PairId}' in 'nettingPairs'.",
                    argName);
            }

            if (!ToolArgs.HasNonNullProperty(item, "allocatedGrossCapital", out JsonElement capProp)
                || capProp.ValueKind != JsonValueKind.Number
                || !capProp.TryGetDecimal(out decimal cap)
                || cap <= 0m)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    "Every element of 'nettingPairs' must specify a strictly positive 'allocatedGrossCapital'.",
                    argName);
            }

            builder.Add(new NettingPairLegSpec(symbolY, symbolX, cap));
        }

        return builder.ToImmutable();
    }

    /// <summary>Writes an <see cref="HonestValue{T}"/> carrying a nullable 32-bit integer.</summary>
    public static void WriteHonestInt32(Utf8JsonWriter writer, string propertyName, HonestValue<int?> honest)
    {
        writer.WriteStartObject(propertyName);
        if (honest.HasValue && honest.Value is { } v)
        {
            writer.WriteNumber("value", v);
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


    /// <summary>Serializes a single <see cref="PairSpreadSeriesBar"/> element.</summary>
    public static void WritePairSpreadSeriesBar(
        Utf8JsonWriter writer,
        PairSpreadSeriesBar bar,
        int? decimalPlaces)
    {
        writer.WriteStartObject();
        writer.WriteString("tradingDate", ToolJson.FormatDate(bar.TradingDate));
        WriteHonestDouble(writer, "spreadValue", bar.SpreadValue, decimalPlaces);
        WriteHonestDouble(writer, "zScore", bar.ZScore, decimalPlaces);
        WriteHonestDouble(writer, "hedgeRatio", bar.HedgeRatio, decimalPlaces);
        writer.WriteEndObject();
    }


    /// <summary>Serializes a Phase 2B <see cref="MultivariateStatArbResponse"/>.</summary>
    public static void WriteMultivariateStatArbResponse(
        Utf8JsonWriter writer,
        MultivariateStatArbResponse response,
        double marginRateRatio,
        int maxSpreadSeriesBars,
        int maxWarnings,
        int? decimalPlaces)
    {
        writer.WriteStartObject();
        writer.WriteString("mode", response.Mode.ToString());
        if (response.AsOfDate is { } asOf)
        {
            writer.WriteString("asOfDate", ToolJson.FormatDate(asOf));
        }
        else
        {
            writer.WriteNull("asOfDate");
        }

        if (!string.IsNullOrWhiteSpace(response.Currency))
        {
            writer.WriteString("currency", response.Currency);
        }
        else
        {
            writer.WriteNull("currency");
        }

        writer.WriteNumber("commonObservationCount", response.CommonObservationCount);

        if (response.Johansen is not null)
        {
            WriteMultivariateJohansen(writer, "johansen", response.Johansen, maxWarnings, decimalPlaces);
        }

        if (response.Pca is not null)
        {
            WritePcaEigenportfolio(writer, "pca", response.Pca, maxWarnings, decimalPlaces);
        }

        if (response.FactorResidual is not null)
        {
            WriteFactorResidualRegression(writer, "factorResidual", response.FactorResidual, maxSpreadSeriesBars, maxWarnings, decimalPlaces);
        }

        if (response.PortfolioNetting is not null)
        {
            WritePortfolioNetting(writer, "portfolioNetting", response.PortfolioNetting, marginRateRatio, maxWarnings, decimalPlaces);
        }

        WriteWarnings(writer, response.Warnings, maxWarnings);
        WriteDisclaimer(writer);
        writer.WriteEndObject();
    }

    private static void WriteMultivariateJohansen(
        Utf8JsonWriter writer,
        string propertyName,
        MultivariateJohansenResult result,
        int maxWarnings,
        int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        WriteStringArray(writer, "symbols", result.Symbols);
        writer.WriteNumber("assetCount", result.AssetCount);
        writer.WriteNumber("totalObservations", result.TotalObservations);
        writer.WriteNumber("effectiveSampleSize", result.EffectiveSampleSize);
        writer.WriteNumber("detOrder", result.DetOrder);
        writer.WriteNumber("arDiffLags", result.ArDiffLags);
        writer.WriteNumber("minRequiredObservations", result.MinRequiredObservations);
        WriteHonestInt32(writer, "traceRank95", result.TraceRank95);
        WriteHonestInt32(writer, "maxEigenRank95", result.MaxEigenRank95);
        WriteHonestInt32(writer, "consensusRank95", result.ConsensusRank95);

        writer.WriteStartArray("eigenResults");
        if (!result.EigenResults.IsDefault)
        {
            for (int i = 0; i < result.EigenResults.Length; i++)
            {
                MultivariateJohansenEigenResult row = result.EigenResults[i];
                writer.WriteStartObject();
                writer.WriteNumber("rankHypothesis", row.RankHypothesis);
                WriteHonestDouble(writer, "eigenvalue", row.Eigenvalue, decimalPlaces);
                WriteHonestDouble(writer, "traceStatistic", row.TraceStatistic, decimalPlaces);
                WriteFiniteDouble(writer, "traceCriticalValue90", row.TraceCriticalValue90, decimalPlaces);
                WriteFiniteDouble(writer, "traceCriticalValue95", row.TraceCriticalValue95, decimalPlaces);
                WriteFiniteDouble(writer, "traceCriticalValue99", row.TraceCriticalValue99, decimalPlaces);
                WriteHonestDouble(writer, "maxEigenStatistic", row.MaxEigenStatistic, decimalPlaces);
                WriteFiniteDouble(writer, "maxEigenCriticalValue90", row.MaxEigenCriticalValue90, decimalPlaces);
                WriteFiniteDouble(writer, "maxEigenCriticalValue95", row.MaxEigenCriticalValue95, decimalPlaces);
                WriteFiniteDouble(writer, "maxEigenCriticalValue99", row.MaxEigenCriticalValue99, decimalPlaces);
                WriteDoubleArray(writer, "cointegratingVectorL1", row.CointegratingVectorL1, decimalPlaces);
                WriteDoubleArray(writer, "adjustmentSpeeds", row.AdjustmentSpeeds, decimalPlaces);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
        WriteWarnings(writer, result.Warnings, maxWarnings);
        writer.WriteEndObject();
    }

    private static void WritePcaEigenportfolio(
        Utf8JsonWriter writer,
        string propertyName,
        PcaEigenportfolioResult result,
        int maxWarnings,
        int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        WriteStringArray(writer, "symbols", result.Symbols);
        writer.WriteNumber("assetCount", result.AssetCount);
        writer.WriteNumber("returnObservationCount", result.ReturnObservationCount);
        writer.WriteString("mode", result.Mode.ToString());
        writer.WriteNumber("topComponents", result.TopComponents);
        WriteHonestDouble(writer, "totalVariance", result.TotalVariance, decimalPlaces);
        WriteDoubleArray(writer, "assetStdDevs", result.AssetStdDevs, decimalPlaces);
        WriteDoubleArray(writer, "allEigenvalues", result.AllEigenvalues, decimalPlaces);
        WriteDoubleArray(writer, "allExplainedVarianceRatios", result.AllExplainedVarianceRatios, decimalPlaces);

        writer.WriteStartArray("components");
        if (!result.Components.IsDefault)
        {
            for (int i = 0; i < result.Components.Length; i++)
            {
                PcaComponentResult comp = result.Components[i];
                writer.WriteStartObject();
                writer.WriteNumber("componentIndex", comp.ComponentIndex);
                WriteFiniteDouble(writer, "eigenvalue", comp.Eigenvalue, decimalPlaces);
                WriteFiniteDouble(writer, "explainedVarianceRatio", comp.ExplainedVarianceRatio, decimalPlaces);
                WriteDoubleArray(writer, "rawEigenvectorL2", comp.RawEigenvectorL2, decimalPlaces);
                WriteDoubleArray(writer, "portfolioWeightsL1", comp.PortfolioWeightsL1, decimalPlaces);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
        writer.WriteBoolean("hasNearDegenerateEigenvalue", result.HasNearDegenerateEigenvalue);
        writer.WriteStartArray("nearDegeneratePairIndices");
        if (!result.NearDegeneratePairIndices.IsDefault)
        {
            for (int i = 0; i < result.NearDegeneratePairIndices.Length; i++)
            {
                writer.WriteNumberValue(result.NearDegeneratePairIndices[i]);
            }
        }

        writer.WriteEndArray();
        WriteWarnings(writer, result.Warnings, maxWarnings);
        writer.WriteEndObject();
    }

    private static void WriteFactorResidualRegression(
        Utf8JsonWriter writer,
        string propertyName,
        FactorResidualRegressionResult result,
        int maxSpreadSeriesBars,
        int maxWarnings,
        int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        WriteStringArray(writer, "symbols", result.Symbols);
        WriteStringArray(writer, "factorSymbols", result.FactorSymbols);
        writer.WriteNumber("returnObservationCount", result.ReturnObservationCount);

        int assetCount = result.AssetResults.IsDefault ? 0 : result.AssetResults.Length;
        int effectivePerAssetBars = Math.Min(
            Math.Max(0, maxSpreadSeriesBars),
            Math.Max(1, 20_000 / Math.Max(1, assetCount)));

        writer.WriteStartArray("assetResults");
        if (!result.AssetResults.IsDefault)
        {
            for (int i = 0; i < result.AssetResults.Length; i++)
            {
                FactorResidualAssetResult asset = result.AssetResults[i];
                writer.WriteStartObject();
                writer.WriteString("symbol", asset.Symbol);
                writer.WriteNumber("returnObservationCount", asset.ReturnObservationCount);
                writer.WriteNumber("factorCount", asset.FactorCount);
                WriteHonestDouble(writer, "conditionNumber", asset.ConditionNumber, decimalPlaces);
                WriteHonestDouble(writer, "alpha", asset.Alpha, decimalPlaces);
                WriteDoubleArray(writer, "factorBetas", asset.FactorBetas, decimalPlaces);
                WriteHonestDouble(writer, "residualStdDev", asset.ResidualStdDev, decimalPlaces);
                WriteHonestDouble(writer, "lastCumulativeSpread", asset.LastCumulativeSpread, decimalPlaces);
                if (asset.OuDiagnostics is not null)
                {
                    WriteOuHalfLifePhase2(writer, "ouDiagnostics", asset.OuDiagnostics, decimalPlaces);
                }
                else
                {
                    writer.WriteNull("ouDiagnostics");
                }

                int totalBars = asset.CumulativeSpreadSeries.IsDefault ? 0 : asset.CumulativeSpreadSeries.Length;
                int returnedBars = Math.Min(totalBars, effectivePerAssetBars);
                int startIdx = totalBars - returnedBars;
                writer.WriteNumber("cumulativeSpreadSeriesTotalCount", totalBars);
                writer.WriteNumber("cumulativeSpreadSeriesReturnedCount", returnedBars);
                writer.WriteBoolean("cumulativeSpreadSeriesTruncated", returnedBars < totalBars);
                writer.WriteStartArray("cumulativeSpreadSeries");
                for (int b = startIdx; b < totalBars; b++)
                {
                    WriteRoundedDoubleValue(writer, asset.CumulativeSpreadSeries[b], decimalPlaces);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
        WriteWarnings(writer, result.Warnings, maxWarnings);
        writer.WriteEndObject();
    }

    private static void WritePortfolioNetting(
        Utf8JsonWriter writer,
        string propertyName,
        PortfolioNettingResult result,
        double marginRateRatio,
        int maxWarnings,
        int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteBoolean("isPostHocEstimateOnly", result.IsPostHocEstimateOnly);
        writer.WriteNumber("pairCount", result.PairCount);
        writer.WriteNumber("unionTradingDays", result.UnionTradingDays);
        WriteFiniteDouble(writer, "marginRateRatioUsed", marginRateRatio, decimalPlaces);
        WriteHonestDecimal(writer, "averageGrossNotional", result.AverageGrossNotional, decimalPlaces);
        WriteHonestDecimal(writer, "averageNetNotional", result.AverageNetNotional, decimalPlaces);
        WriteHonestDouble(writer, "grossToNetCompressionRatio", result.GrossToNetCompressionRatio, decimalPlaces);
        WriteHonestDouble(writer, "marginCompressionRatio", result.Margin30PercentCompressionRatio, decimalPlaces);
        if (Math.Abs(marginRateRatio - 0.30) < 1e-9)
        {
            WriteHonestDouble(writer, "margin30PercentCompressionRatio", result.Margin30PercentCompressionRatio, decimalPlaces);
        }

        WriteHonestDecimal(writer, "standaloneTotalBorrowCost", result.StandaloneTotalBorrowCost, decimalPlaces);
        WriteHonestDecimal(writer, "nettedTotalBorrowCost", result.NettedTotalBorrowCost, decimalPlaces);
        WriteHonestDecimal(writer, "estimatedBorrowCostSavings", result.EstimatedBorrowCostSavings, decimalPlaces);

        writer.WriteStartArray("pairContributions");
        if (!result.PairContributions.IsDefault)
        {
            for (int i = 0; i < result.PairContributions.Length; i++)
            {
                NettingPairContribution c = result.PairContributions[i];
                writer.WriteStartObject();
                writer.WriteString("pairId", c.Pair.PairId);
                writer.WriteString("symbolY", c.SymbolY);
                writer.WriteString("symbolX", c.SymbolX);
                writer.WriteNumber("tradeCount", c.TradeCount);
                WriteHonestDecimal(writer, "averageGrossNotional", c.AverageGrossNotional, decimalPlaces);
                WriteHonestDecimal(writer, "standaloneBorrowCost", c.StandaloneBorrowCost, decimalPlaces);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndArray();
        WriteWarnings(writer, result.Warnings, maxWarnings);
        writer.WriteEndObject();
    }

    private static void WriteStringArray(
        Utf8JsonWriter writer,
        string propertyName,
        System.Collections.Immutable.ImmutableArray<string> values)
    {
        writer.WriteStartArray(propertyName);
        if (!values.IsDefault)
        {
            for (int i = 0; i < values.Length; i++)
            {
                writer.WriteStringValue(values[i]);
            }
        }

        writer.WriteEndArray();
    }

    private static void WriteDoubleArray(
        Utf8JsonWriter writer,
        string propertyName,
        System.Collections.Immutable.ImmutableArray<double> values,
        int? decimalPlaces)
    {
        writer.WriteStartArray(propertyName);
        if (!values.IsDefault)
        {
            for (int i = 0; i < values.Length; i++)
            {
                WriteRoundedDoubleValue(writer, values[i], decimalPlaces);
            }
        }

        writer.WriteEndArray();
    }

    private static void RejectIfPresent(bool isPresent, string argName, string modeName)
    {
        if (isPresent)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' is not allowed in {modeName} mode.",
                argName);
        }
    }

    private static void WriteRoundedDoubleValue(Utf8JsonWriter writer, double value, int? decimalPlaces)
    {
        if (!double.IsFinite(value))
        {
            writer.WriteNullValue();
            return;
        }

        double rounded = SeriesOutputOptions.RoundIfRequested(value, decimalPlaces);
        writer.WriteNumberValue(rounded == 0.0 ? 0.0 : rounded);
    }

    public static double? ParseOptionalFiniteDouble(JsonElement arguments, string argName)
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

        return value == 0.0 ? 0.0 : value;
    }

    /// <summary>Reads a strictly positive decimal argument, returning <paramref name="defaultValue"/> when omitted.</summary>

    private static JsonObject BuildEnumStringSchema(string description, string[] allowedValues)
    {
        var enumArray = new JsonArray();
        for (int i = 0; i < allowedValues.Length; i++)
        {
            enumArray.Add(allowedValues[i]);
        }

        return new JsonObject
        {
            ["type"] = "string",
            ["description"] = description,
            ["enum"] = enumArray,
        };
    }

    private static bool TryGetOptionalObject(JsonElement arguments, string argName, out JsonElement obj)
    {
        if (!ToolArgs.HasNonNullProperty(arguments, argName, out obj))
        {
            return false;
        }

        if (obj.ValueKind != JsonValueKind.Object)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"Argument '{argName}' must be a JSON object.",
                argName);
        }

        return true;
    }

    private static TEnum ParseOptionalEnumString<TEnum>(
        JsonElement container,
        string propName,
        TEnum defaultValue,
        string parentArgName)
        where TEnum : struct, Enum
    {
        string? raw = ParseOptionalNonEmptyString(container, propName);
        if (raw is null)
        {
            return defaultValue;
        }

        if (Enum.TryParse<TEnum>(raw, ignoreCase: false, out TEnum parsed) && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        string allowed = string.Join(", ", Enum.GetNames<TEnum>());
        throw new ToolException(
            ToolErrorCodes.InvalidArgument,
            $"Argument '{parentArgName}.{propName}' must be one of: {allowed}.",
            parentArgName);
    }

    private static void WriteOuHalfLifePhase2(
        Utf8JsonWriter writer,
        string propertyName,
        OuHalfLifeResult result,
        int? decimalPlaces)
    {
        writer.WriteStartObject(propertyName);
        WriteHonestDouble(writer, "phi", result.Phi, decimalPlaces);
        WriteHonestDouble(writer, "halfLifeTradingDays", result.HalfLifeTradingDays, decimalPlaces);
        writer.WriteBoolean("isMeanReverting", result.IsMeanReverting);
        writer.WriteNumber("sampleSize", result.SampleSize);
        WriteNullableHonestDoubleIfPresent(writer, "theta", result.Theta, decimalPlaces);
        WriteNullableHonestDoubleIfPresent(writer, "muOu", result.MuOu, decimalPlaces);
        WriteNullableHonestDoubleIfPresent(writer, "sigmaEq", result.SigmaEq, decimalPlaces);
        WriteNullableHonestDoubleIfPresent(writer, "ouSScore", result.OuSScore, decimalPlaces);
        writer.WriteEndObject();
    }

    private static void WriteNullableHonestDoubleIfPresent(
        Utf8JsonWriter writer,
        string propertyName,
        HonestValue<double?>? honest,
        int? decimalPlaces)
    {
        if (honest is not null)
        {
            WriteHonestDouble(writer, propertyName, honest, decimalPlaces);
        }
    }
}
