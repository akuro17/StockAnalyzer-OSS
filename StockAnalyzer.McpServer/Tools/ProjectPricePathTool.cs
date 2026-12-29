using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.MathUtils;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_project_price_path: generates multi-step mathematical price projection trajectories
/// (ARIMA, FFT, SSA, HMM, Kalman) with lower/upper bands, causal as of endDate.
/// </summary>
internal sealed class ProjectPricePathTool : IMcpTool, IDynamicExecutionProfileTool
{
    private const string SymbolArgument = "symbol";
    private const string TimeFrameArgument = "timeFrame";
    private const string EndDateArgument = "endDate";
    private const string LookbackArgument = "lookbackBars";
    private const string MethodArgument = "method";
    private const string HorizonBarsArgument = "horizonBars";
    private const string ConfidenceMultiplierArgument = "confidenceMultiplier";
    private const string ArimaPArgument = "arimaP";
    private const string ArimaDArgument = "arimaD";
    private const string ArimaQArgument = "arimaQ";
    private const string FftHarmonicsArgument = "fftHarmonics";
    private const string SsaEmbeddingDimensionArgument = "ssaEmbeddingDimension";
    private const string SsaNumComponentsArgument = "ssaNumComponents";
    private const string HmmStatesArgument = "hmmStates";
    private const string SsaDetrendModeArgument = "ssaDetrendMode";
    private const string SsaForecastModeArgument = "ssaForecastMode";
    private const string KalmanProcessNoiseArgument = "kalmanProcessNoise";
    private const string KalmanMeasurementNoiseArgument = "kalmanMeasurementNoise";
    private const int LegacySsaMaxEmbedding = 100;

    private const int DefaultHorizonBars = 20;
    private const decimal DefaultConfidenceMultiplier = 2.0m;

    private static readonly string[] AllowedMethods = { "Arima", "Fft", "Ssa", "Hmm", "Kalman" };

    private readonly IReadOnlyStockAnalyzerGateway _gateway;
    private readonly SymbolResolver _symbols;
    private readonly CandleWindowLoader _loader;
    private readonly McpLimits _limits;
    private readonly bool _compactDefaults;

    public ProjectPricePathTool(IReadOnlyStockAnalyzerGateway gateway, SymbolResolver symbols, McpLimits limits, bool compactDefaults = false)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _symbols = symbols ?? throw new ArgumentNullException(nameof(symbols));
        _loader = new CandleWindowLoader(gateway);
        _limits = limits ?? throw new ArgumentNullException(nameof(limits));
        _compactDefaults = compactDefaults;
    }

    public string Name => "sa_project_price_path";

    /// <summary>
    /// Said in <c>notes</c> (and in the description) for W1 and MN1: the future dates are calendar period starts, the same label the last stored bar carries.
    /// </summary>
    internal const string PeriodStartDateNote =
        "With timeFrame W1 or MN1 the dates of the projected points are calendar period starts (the Monday of the ISO week, the 1st of the month), " +
        "so that holidays of future periods do not change them. asOfDate is the label of the last stored bar, which is dated by the start of its period as well, " +
        "so consecutive dates are exactly 7 days (W1) or one calendar month (MN1) apart.";

    public string Description =>
        $"Generates causal multi-step mathematical price projections (Arima, Fft, Ssa, Hmm, Kalman) with model bands (+/- confidenceMultiplier std devs) and {SeriesOutputOptions.DecimalPlacesArgument}. {McpDisclaimerConstants.ResearchNotAdvice} " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForEndDate;

    public string? CompactUsageHint => "Pass decimalPlaces: 4 or a smaller horizonBars.";

    public string? ExampleArgumentsJson =>
        "{\"symbol\":\"7203-T\",\"timeFrame\":\"D1\",\"method\":\"Arima\",\"horizonBars\":20}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(SymbolArgument, SymbolResolver.TickerDescription, required: true)
        .String(TimeFrameArgument, $"Bar timeframe ({ToolArgs.SupportedTimeFrameNames}).", required: true, allowedValues: Enum.GetNames<TimeFrame>())
        .String(EndDateArgument, $"Inclusive end date ({ToolJson.DateFormat}).")
        .Integer(LookbackArgument, $"Default/max {_limits.MaxCandlesPerRequest}; bounded SSA default/max {McpLimitsContract.EffectiveMaxSsaRequestBars(_limits)} when either mode is supplied (even default) or requested L>{LegacySsaMaxEmbedding}.", minimum: 1, maximum: _limits.MaxCandlesPerRequest)
        .String(MethodArgument, "Extrapolation method.", required: true, allowedValues: AllowedMethods)
        .Integer(HorizonBarsArgument, $"Forward bars to project.", defaultValue: DefaultHorizonBars, minimum: 1, maximum: _limits.MaxProjectionBars)
        .Number(ConfidenceMultiplierArgument, $"Band width in model std devs (0.0..5.0). Default {DefaultConfidenceMultiplier}.")
        .Integer(ArimaPArgument, "ARIMA p order.", defaultValue: 1, minimum: 0, maximum: 5)
        .Integer(ArimaDArgument, "ARIMA d differencing.", defaultValue: 1, minimum: 0, maximum: 2)
        .Integer(ArimaQArgument, "ARIMA q order.", defaultValue: 1, minimum: 0, maximum: 5)
        .Integer(FftHarmonicsArgument, "FFT dominant harmonics.", defaultValue: 3, minimum: 1, maximum: 10)
        .Integer(SsaEmbeddingDimensionArgument, $"SSA L; >{LegacySsaMaxEmbedding} or either explicit mode selects bounded SSA.", defaultValue: IndicatorDefaultConstants.SsaDefaultEmbeddingDimension, minimum: SsaDecompositionEngine.MinEmbeddingDimension, maximum: MathBufferLimits.SsaMaxRequestEmbedding)
        .String(SsaDetrendModeArgument, "Default LeastSquaresLinear; presence selects bounded SSA.", allowedValues: Enum.GetNames<SsaDetrendMode>())
        .String(SsaForecastModeArgument, "Default Recurrent; presence selects bounded SSA.", allowedValues: Enum.GetNames<SsaForecastMode>())
        .Number(KalmanProcessNoiseArgument, FormattableString.Invariant($"Kalman Q; default {KalmanProjectionAnalysis.DefaultProcessNoise}."), minimum: KalmanProjectionAnalysis.MinNoise)
        .Number(KalmanMeasurementNoiseArgument, FormattableString.Invariant($"Kalman R; default {KalmanProjectionAnalysis.DefaultMeasurementNoise}."), minimum: KalmanProjectionAnalysis.MinNoise)
        .Integer(SsaNumComponentsArgument, $"SSA reconstructed components.", defaultValue: IndicatorDefaultConstants.SsaDefaultNumComponents, minimum: 1, maximum: 20)
        .Integer(HmmStatesArgument, $"HMM state count.", defaultValue: IndicatorDefaultConstants.HmmStates, minimum: 2, maximum: 3)
        .Boolean(SymbolResolver.AllowUnregisteredArgument, "Allow unregistered symbol with stored bars. Default false.")
        .Integer(SeriesOutputOptions.DecimalPlacesArgument, SeriesOutputOptions.DecimalPlacesDescription("value/lower/upper", _compactDefaults), defaultValue: _compactDefaults ? SeriesOutputOptions.DefaultCompactDecimalPlaces : null, minimum: 0, maximum: SeriesOutputOptions.MaxDecimalPlaces)
        .Build();

    public string OutputSchemaJson => """
{"type":"object","properties":{"symbol":{"type":"string"},"timeFrame":{"type":"string"},"asOfDate":{"type":"string"},"method":{"type":"string"},"horizonBars":{"type":"integer"},"disclaimer":{"type":"string"},"isEmpty":{"type":"boolean"},"reasonCode":{"type":"string"},"reason":{"type":"string"},"projectedPath":{"type":"array","items":{"type":"object","properties":{"barOffset":{"type":"integer"},"date":{"type":"string"},"value":{"type":"number"},"lower":{"type":"number"},"upper":{"type":"number"}},"required":["barOffset","date","value"],"additionalProperties":false}},"diagnostics":{"type":"object","properties":{"isCausal":{"type":"boolean"},"isWarmup":{"type":"boolean"},"isDegenerate":{"type":"boolean"},"isValid":{"type":"boolean"},"isConverged":{"type":"boolean"},"fallbackUsed":{"type":"boolean"},"truncated":{"type":"boolean"},"sampleCount":{"type":"integer"},"effectiveRank":{"type":"integer"},"isStable":{"type":"boolean"},"terminalPosition":{"type":["number","null"]},"terminalVelocity":{"type":["number","null"]},"terminalGainPosition":{"type":["number","null"]},"terminalGainVelocity":{"type":["number","null"]},"innovationScale":{"type":["number","null"]},"positionVariance":{"type":["number","null"]},"velocityVariance":{"type":["number","null"]},"nuSquared":{"type":["number","null"]},"cumulativeVarianceRatio":{"type":["number","null"]},"residualStdDev":{"type":["number","null"]},"slope":{"type":["number","null"]},"intercept":{"type":["number","null"]}},"required":["isCausal","isWarmup","isDegenerate","isValid","isConverged","fallbackUsed","truncated"],"additionalProperties":false},"notes":{"type":"array","items":{"type":"string"}},"warnings":{"type":"array","items":{"type":"string"}}},"required":["symbol","timeFrame","asOfDate","method","horizonBars","disclaimer","isEmpty","projectedPath","diagnostics"],"additionalProperties":false}
""";

    private readonly record struct Selector(string? RawMethod, string? CanonicalMethod, long? RequestedL,
        bool InvalidL, bool HasDetrend, bool HasForecast, bool Bounded);

    private static Selector InspectSelector(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object) return default;
        string? method = arguments.TryGetProperty(MethodArgument, out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        string? canonical = AllowedMethods.FirstOrDefault(x => string.Equals(x, method, StringComparison.OrdinalIgnoreCase));
        long? requestedL = null;
        bool invalidL = false;
        if (arguments.TryGetProperty(SsaEmbeddingDimensionArgument, out var l) && l.ValueKind != JsonValueKind.Null)
        {
            if (l.ValueKind == JsonValueKind.Number && l.TryGetInt64(out long value)) requestedL = value;
            else invalidL = true;
        }
        bool hasDetrend = arguments.TryGetProperty(SsaDetrendModeArgument, out _);
        bool hasForecast = arguments.TryGetProperty(SsaForecastModeArgument, out _);
        bool bounded = canonical == "Ssa" && (hasDetrend || hasForecast || requestedL > LegacySsaMaxEmbedding);
        return new Selector(method, canonical, requestedL, invalidL, hasDetrend, hasForecast, bounded);
    }

    private sealed record ProjectionRequest(TimeFrame TimeFrame, DateOnly? EndDate, int Lookback, int Horizon, int? DecimalPlaces,
        string Method, decimal Multiplier, int ArimaP, int ArimaD, int ArimaQ, int FftHarmonics, int SsaDim, int SsaComp, int HmmStates,
        SsaDetrendMode DetrendMode, SsaForecastMode ForecastMode, decimal ProcessNoise, decimal MeasurementNoise, bool Bounded, bool Probe);

    public bool ResolveEffectiveIsHeavy(JsonElement arguments)
    {
        Selector selector = InspectSelector(arguments);
        if (!selector.Bounded) return false;
        try
        {
            using var schema = JsonDocument.Parse(InputSchemaJson);
            if (selector.RawMethod == selector.CanonicalMethod)
                ToolArgumentValidator.Validate(schema.RootElement, arguments);
            else
            {
                var canonicalized = System.Text.Json.Nodes.JsonNode.Parse(arguments.GetRawText())!.AsObject();
                canonicalized[MethodArgument] = selector.CanonicalMethod;
                using var normalized = JsonDocument.Parse(canonicalized.ToJsonString());
                ToolArgumentValidator.Validate(schema.RootElement, normalized.RootElement);
            }
            SymbolResolver.ValidateShapePreservingAmbiguous(ToolArgs.String(arguments, SymbolArgument)!, SymbolArgument);
            var request = ParseRequest(arguments, selector);
            return McpLimitsContract.IsHeavySsaRequest(request.SsaDim, request.Lookback);
        }
        catch (ToolException) { return false; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (FormatException) { return false; }
    }

    private ProjectionRequest ParseRequest(JsonElement arguments, Selector selector)
    {
        TimeFrame timeFrame = ToolArgs.SupportedTimeFrame(arguments, TimeFrameArgument);
        DateOnly? endDate = ToolArgs.Date(arguments, EndDateArgument);
        int maxLookback = selector.Bounded ? McpLimitsContract.EffectiveMaxSsaRequestBars(_limits) : _limits.MaxCandlesPerRequest;
        int lookback = ToolArgs.PositiveWithin(arguments, LookbackArgument, maxLookback, maxLookback);
        bool probe = selector.Bounded && !ToolArgs.HasNonNullProperty(arguments, LookbackArgument, out _)
            && _limits.MaxCandlesPerRequest > MathBufferLimits.SsaMaxRequestBars;
        int horizon = ToolArgs.PositiveWithin(arguments, HorizonBarsArgument, DefaultHorizonBars, _limits.MaxProjectionBars);
        int? decimalPlaces = SeriesOutputOptions.ReadDecimalPlaces(arguments, _compactDefaults ? SeriesOutputOptions.DefaultCompactDecimalPlaces : null);

        string rawMethod = selector.RawMethod
            ?? throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{MethodArgument}' is required.", MethodArgument);
        string canonicalMethod = selector.CanonicalMethod
            ?? throw new ToolException(ToolErrorCodes.InvalidArgument, $"Unknown method '{rawMethod}'. Allowed methods are: {string.Join(", ", AllowedMethods)}.", MethodArgument);

        double? rawMult = ToolArgs.Number(arguments, ConfidenceMultiplierArgument);
        if (rawMult.HasValue && (rawMult.Value < 0.0 || rawMult.Value > 5.0 || double.IsNaN(rawMult.Value) || double.IsInfinity(rawMult.Value)))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{ConfidenceMultiplierArgument} must be between 0.0 and 5.0.", ConfidenceMultiplierArgument);
        }
        decimal confidenceMultiplier = rawMult.HasValue ? (decimal)rawMult.Value : DefaultConfidenceMultiplier;

        int arimaP = ParseIntWithinRange(arguments, ArimaPArgument, 1, 0, 5);
        int arimaD = ParseIntWithinRange(arguments, ArimaDArgument, 1, 0, 2);
        int arimaQ = ParseIntWithinRange(arguments, ArimaQArgument, 1, 0, 5);
        int fftHarmonics = ParseIntWithinRange(arguments, FftHarmonicsArgument, 3, 1, 10);
        long requestedL = selector.RequestedL ?? IndicatorDefaultConstants.SsaDefaultEmbeddingDimension;
        if (selector.InvalidL || requestedL < SsaDecompositionEngine.MinEmbeddingDimension ||
            (!selector.Bounded && requestedL > LegacySsaMaxEmbedding))
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{SsaEmbeddingDimensionArgument} must be between 2 and { (selector.Bounded ? MathBufferLimits.SsaMaxRequestEmbedding : LegacySsaMaxEmbedding) }.", SsaEmbeddingDimensionArgument);
        if (selector.Bounded && requestedL > MathBufferLimits.SsaMaxRequestEmbedding)
            throw new ToolException(ToolErrorCodes.LimitExceeded, $"Argument '{SsaEmbeddingDimensionArgument}' is larger than the limit {MathBufferLimits.SsaMaxRequestEmbedding}.", SsaEmbeddingDimensionArgument, $"Use {MathBufferLimits.SsaMaxRequestEmbedding} or less.");
        int ssaDim = (int)requestedL;
        int ssaComp = ParseIntWithinRange(arguments, SsaNumComponentsArgument, IndicatorDefaultConstants.SsaDefaultNumComponents, 1, 20);
        int hmmStates = ParseIntWithinRange(arguments, HmmStatesArgument, IndicatorDefaultConstants.HmmStates, 2, 3);
        SsaDetrendMode detrend = ReadMode(arguments, SsaDetrendModeArgument, selector.HasDetrend, SsaDetrendMode.LeastSquaresLinear);
        SsaForecastMode forecast = ReadMode(arguments, SsaForecastModeArgument, selector.HasForecast, SsaForecastMode.Recurrent);
        decimal q = ReadNoise(arguments, KalmanProcessNoiseArgument, KalmanProjectionAnalysis.DefaultProcessNoise);
        decimal r = ReadNoise(arguments, KalmanMeasurementNoiseArgument, KalmanProjectionAnalysis.DefaultMeasurementNoise);
        return new(timeFrame, endDate, lookback, horizon, decimalPlaces, canonicalMethod, confidenceMultiplier, arimaP, arimaD, arimaQ,
            fftHarmonics, ssaDim, ssaComp, hmmStates, detrend, forecast, q, r, selector.Bounded, probe);
    }

    private static T ReadMode<T>(JsonElement args, string name, bool supplied, T defaultValue) where T : struct, Enum
    {
        if (!supplied) return defaultValue;
        JsonElement value = args.GetProperty(name);
        if (value.ValueKind == JsonValueKind.String && Enum.GetNames<T>().Contains(value.GetString(), StringComparer.Ordinal))
            return Enum.Parse<T>(value.GetString()!);
        throw new ToolException(ToolErrorCodes.InvalidArgument, $"Invalid {name}.", name);
    }

    private static decimal ReadNoise(JsonElement args, string name, decimal defaultValue)
    {
        decimal value = ToolArgs.Decimal(args, name) ?? defaultValue;
        if (value < KalmanProjectionAnalysis.MinNoise)
            throw new ToolException(ToolErrorCodes.InvalidArgument, FormattableString.Invariant($"{name} must be at least {KalmanProjectionAnalysis.MinNoise}."), name);
        return value;
    }

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        bool allowUnregistered = ToolArgs.Boolean(arguments, SymbolResolver.AllowUnregisteredArgument) ?? false;
        Selector selector = InspectSelector(arguments);
        string rawSymbol = ToolArgs.String(arguments, SymbolArgument)!;
        ProjectionRequest? preflight = null;
        if (selector.Bounded)
        {
            SymbolResolver.ValidateShapePreservingAmbiguous(rawSymbol, SymbolArgument);
            preflight = ParseRequest(arguments, selector);
        }
        ResolvedSymbol resolved = await _symbols.ResolveAsync(rawSymbol, SymbolArgument, allowUnregistered, cancellationToken).ConfigureAwait(false);
        string symbol = resolved.Symbol;
        IReadOnlyList<string> symbolWarnings = !resolved.IsRegistered
            ? new[] { SymbolResolver.OffListWarning(new[] { resolved.Symbol }) }
            : Array.Empty<string>();
        ProjectionRequest req = preflight ?? ParseRequest(arguments, selector);
        var (timeFrame, endDate, lookback, horizon, decimalPlaces, canonicalMethod, confidenceMultiplier, arimaP, arimaD, arimaQ,
            fftHarmonics, ssaDim, ssaComp, hmmStates, detrendMode, forecastMode, processNoise, measurementNoise, bounded, probe) = req;
        int loadCount = probe ? MathBufferLimits.SsaMaxRequestBars + 1 : lookback;
        List<CandleData> loaded;
        if (endDate is not null)
        {
            loaded = bounded
                ? await LoadBoundedAsync(symbol, timeFrame, endDate, loadCount, cancellationToken).ConfigureAwait(false)
                : await _loader.LoadUpToAsync(symbol, timeFrame, endDate.Value, lookback, cancellationToken).ConfigureAwait(false);
            if (loaded.Count == 0)
            {
                var check = await _gateway.GetCandlesAsync(symbol, timeFrame, 1, cancellationToken).ConfigureAwait(false);
                if (check.Count == 0)
                {
                    throw new ToolException(ToolErrorCodes.SymbolNotFound, $"No stored market data exists for {symbol}.", SymbolArgument);
                }

                throw new ToolException(ToolErrorCodes.InsufficientMarketData, $"No stored {timeFrame} bars exist on or before {endDate.Value.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture)} for {symbol}.", EndDateArgument);
            }
        }
        else
        {
            if (bounded) loaded = await LoadBoundedAsync(symbol, timeFrame, null, loadCount, cancellationToken).ConfigureAwait(false);
            else (loaded, _) = await _loader.LoadAsync(symbol, timeFrame, lookback, cancellationToken).ConfigureAwait(false);
            if (loaded.Count == 0)
            {
                throw new ToolException(ToolErrorCodes.InsufficientMarketData, $"No stored {timeFrame} bars exist for {symbol}.", SymbolArgument);
            }
        }

        bool truncated = probe && loaded.Count > MathBufferLimits.SsaMaxRequestBars;
        if (truncated) loaded.RemoveRange(0, loaded.Count - MathBufferLimits.SsaMaxRequestBars);
        cancellationToken.ThrowIfCancellationRequested();
        decimal[] closes = loaded.Select(c => c.Close).ToArray();
        var coreCandles = canonicalMethod == "Kalman" ? null
            : loaded.Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToList();
        TimeSpan timeframeSpan = timeFrame switch
        {
            TimeFrame.D1 => TimeSpan.FromDays(1),
            TimeFrame.W1 => TimeSpan.FromDays(7),
            TimeFrame.MN1 => TimeSpan.FromDays(30),
            _ => TimeSpan.FromDays(1)
        };

        IReadOnlyList<Point> projectedPoints = Array.Empty<Point>();
        bool solved = false, fallbackUsed = false;
        SsaProjectionResult? ssaResult = null;
        KalmanProjectionResult? kalmanResult = null;
        IReadOnlyList<Point> upperBandPoints = Array.Empty<Point>();
        IReadOnlyList<Point> lowerBandPoints = Array.Empty<Point>();

        int startIndex = 0;
        int endIndex = loaded.Count - 1;

        double[] samples = canonicalMethod == "Kalman" ? Array.Empty<double>() : loaded.Select(c => (double)c.Close).ToArray();
        DateTime[] timestamps = canonicalMethod == "Kalman" ? Array.Empty<DateTime>() : loaded.Select(c => c.Timestamp).ToArray();

        switch (canonicalMethod)
        {
            case "Arima":
                ArimaProjectionResult arimaRes = ArimaProjectionAnalysis.CalculateProjection(
                    coreCandles!, startIndex, endIndex,
                    p: arimaP, d: arimaD, q: arimaQ,
                    futureSteps: horizon,
                    priceSource: PriceType.Close,
                    timeframeSpan: timeframeSpan,
                    showConfidenceBand: true,
                    confidenceMultiplier: confidenceMultiplier);
                projectedPoints = arimaRes.ProjectedPoints;
                upperBandPoints = arimaRes.UpperBandPoints;
                lowerBandPoints = arimaRes.LowerBandPoints;
                solved = arimaRes.IsConverged;
                fallbackUsed = arimaRes.FallbackUsed;
                break;

            case "Fft":
                FftProjectionResult fftRes = FftProjectionAnalysis.CalculateProjection(
                    samples,
                    timestamps,
                    futureSteps: horizon,
                    timeframeSpan: timeframeSpan,
                    harmonicCount: fftHarmonics,
                    showConfidenceBand: true,
                    confidenceMultiplier: confidenceMultiplier);
                projectedPoints = fftRes.ProjectedPoints;
                upperBandPoints = fftRes.UpperBandPoints;
                lowerBandPoints = fftRes.LowerBandPoints;
                solved = true;
                break;

            case "Ssa":
                SsaProjectionResult ssaRes = bounded
                    ? SsaProjectionAnalysis.CalculateProjection(samples, timestamps, horizon, timeframeSpan, ssaDim, ssaComp,
                        detrendMode, true, confidenceMultiplier, forecastMode, false, SsaRankSelectionMethod.CumulativeEnergy, cancellationToken)
                    : SsaProjectionAnalysis.CalculateProjection(samples, timestamps, horizon, timeframeSpan, ssaDim, ssaComp,
                        SsaDetrendMode.LeastSquaresLinear, true, confidenceMultiplier, SsaForecastMode.Recurrent);
                ssaResult = ssaRes;
                solved = ssaRes.IsConverged;
                fallbackUsed = ssaRes.FallbackUsed;
                projectedPoints = ssaRes.ProjectedPoints;
                upperBandPoints = ssaRes.UpperBandPoints;
                lowerBandPoints = ssaRes.LowerBandPoints;
                break;

            case "Hmm":
                HmmProjectionResult hmmRes = HmmProjectionAnalysis.CalculateProjection(
                    samples,
                    timestamps,
                    futureSteps: horizon,
                    timeframeSpan: timeframeSpan,
                    states: hmmStates,
                    showConfidenceBand: true,
                    confidenceMultiplier: confidenceMultiplier);
                projectedPoints = hmmRes.ProjectedPoints;
                upperBandPoints = hmmRes.UpperBandPoints;
                lowerBandPoints = hmmRes.LowerBandPoints;
                solved = hmmRes.IsConverged;
                fallbackUsed = hmmRes.FallbackUsed;
                break;

            case "Kalman":
                solved = true;
                if (closes.Length >= 2)
                {
                    try
                    {
                        kalmanResult = KalmanProjectionAnalysis.CalculateProjection(closes, horizon, processNoise, measurementNoise, confidenceMultiplier);
                    }
                    catch (OverflowException) { kalmanResult = KalmanProjectionResult.Empty; }
                }
                break;

            default:
                projectedPoints = Array.Empty<Point>();
                upperBandPoints = Array.Empty<Point>();
                lowerBandPoints = Array.Empty<Point>();
                break;
        }

        bool isEmpty = canonicalMethod == "Kalman" ? kalmanResult?.Steps.Count is null or 0 : projectedPoints.Count <= 1;
        int n = loaded.Count;
        bool warmup = canonicalMethod switch
        {
            "Arima" => n <= arimaD,
            "Fft" => n < FftProjectionAnalysis.MinSampleCount,
            "Ssa" => n < 2 * ssaDim,
            "Hmm" => n < HmmProjectionAnalysis.MinSampleCount,
            "Kalman" => n < 2,
            _ => false
        };
        bool degenerate = isEmpty || (canonicalMethod is "Arima" or "Fft" && ArimaMath.IsFlatProjectionWindow(closes))
            || (canonicalMethod == "Ssa" && ssaResult!.IsDegenerate);
        bool valid = !warmup && !degenerate;
        cancellationToken.ThrowIfCancellationRequested();

        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("symbol", symbol);
            writer.WriteString("timeFrame", timeFrame.ToString());
            writer.WriteString("asOfDate", ToolJson.FormatDate(loaded[^1].Timestamp));
            writer.WriteString("method", canonicalMethod);
            writer.WriteNumber("horizonBars", horizon);
            writer.WriteString("disclaimer", McpDisclaimerConstants.ResearchNotAdvice);
            writer.WriteBoolean("isEmpty", isEmpty);
            ProjectionEmptyReason.WriteIfEmpty(writer, isEmpty, canonicalMethod, loaded.Count, arimaD);

            writer.WriteStartArray("projectedPath");
            if (kalmanResult is { IsEmpty: false })
            {
                foreach (var step in kalmanResult.Steps)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("barOffset", step.StepOffset);
                    DateTime date = TimeFrameAggregator.IsPeriodFrame(timeFrame)
                        ? TimeFrameAggregator.FuturePeriodStart(loaded[^1].Timestamp, timeFrame, step.StepOffset)
                        : loaded[^1].Timestamp.AddDays(step.StepOffset);
                    writer.WriteString("date", ToolJson.FormatDate(date));
                    writer.WriteNumber("value", SeriesOutputOptions.RoundIfRequested(step.ProjectedPrice, decimalPlaces));
                    writer.WriteNumber("lower", SeriesOutputOptions.RoundIfRequested(step.LowerBand, decimalPlaces));
                    writer.WriteNumber("upper", SeriesOutputOptions.RoundIfRequested(step.UpperBand, decimalPlaces));
                    writer.WriteEndObject();
                }
            }
            else if (!isEmpty)
            {
                // Index 0 is the anchor candle (h=0); indices 1..N are future projected steps (h=1..N)
                for (int k = 1; k < projectedPoints.Count; k++)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("barOffset", k);
                    writer.WriteString("date", ToolJson.FormatDate(FutureDate(loaded[^1].Timestamp, timeFrame, k, projectedPoints[k])));
                    writer.WriteNumber("value", SeriesOutputOptions.RoundIfRequested(projectedPoints[k].Y, decimalPlaces));

                    if (k < lowerBandPoints.Count)
                    {
                        writer.WriteNumber("lower", SeriesOutputOptions.RoundIfRequested(lowerBandPoints[k].Y, decimalPlaces));
                    }
                    if (k < upperBandPoints.Count)
                    {
                        writer.WriteNumber("upper", SeriesOutputOptions.RoundIfRequested(upperBandPoints[k].Y, decimalPlaces));
                    }

                    writer.WriteEndObject();
                }
            }
            writer.WriteEndArray();
            writer.WriteStartObject("diagnostics");
            writer.WriteBoolean("isCausal", true);
            writer.WriteBoolean("isWarmup", warmup);
            writer.WriteBoolean("isDegenerate", degenerate);
            writer.WriteBoolean("isValid", valid);
            writer.WriteBoolean("isConverged", valid && solved);
            writer.WriteBoolean("fallbackUsed", fallbackUsed);
            writer.WriteBoolean("truncated", truncated);
            if (canonicalMethod == "Kalman")
            {
                writer.WriteNumber("sampleCount", n);
                var k = kalmanResult is { IsEmpty: false } ? kalmanResult : null;
                ToolJson.WriteNullableNumber(writer, "terminalPosition", k?.TerminalPosition);
                ToolJson.WriteNullableNumber(writer, "terminalVelocity", k?.TerminalVelocity);
                ToolJson.WriteNullableNumber(writer, "terminalGainPosition", k?.TerminalGainPosition);
                ToolJson.WriteNullableNumber(writer, "terminalGainVelocity", k?.TerminalGainVelocity);
                ToolJson.WriteNullableNumber(writer, "innovationScale", k?.InnovationScale);
                ToolJson.WriteNullableNumber(writer, "positionVariance", k?.PositionVariance);
                ToolJson.WriteNullableNumber(writer, "velocityVariance", k?.VelocityVariance);
            }
            else if (canonicalMethod == "Ssa")
            {
                var s = ssaResult is { SampleCount: > 0 } ? ssaResult : null;
                writer.WriteNumber("effectiveRank", s?.NumComponents ?? 0);
                writer.WriteBoolean("isStable", s?.IsStable ?? false);
                WriteDerived(writer, "nuSquared", s?.NuSquared);
                WriteDerived(writer, "cumulativeVarianceRatio", s is null ? null : Math.Clamp(s.CumulativeVarianceRatio, 0.0, 1.0));
                WriteDerived(writer, "residualStdDev", s?.ResidualStdDev);
                WriteDerived(writer, "slope", s?.Slope);
                WriteDerived(writer, "intercept", s?.Intercept);
            }
            writer.WriteEndObject();

            if (TimeFrameAggregator.IsPeriodFrame(timeFrame))
            {
                writer.WriteStartArray("notes");
                writer.WriteStringValue(PeriodStartDateNote);
                writer.WriteEndArray();
            }

            if (symbolWarnings.Count > 0)
            {
                writer.WriteStartArray("warnings");
                foreach (string w in symbolWarnings)
                {
                    writer.WriteStringValue(w);
                }
                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        });
    }

    /// <summary>
    /// The date of the projected point at <paramref name="barOffset"/>: the engines step the last bar's date by a fixed span (7 or 30 days), which
    /// drifts off the calendar for W1 and MN1, so those frames use the calendar period start instead (the value of the point is unaffected).
    /// </summary>
    private static DateTime FutureDate(DateTime lastBarTimestamp, TimeFrame timeFrame, int barOffset, Point projectedPoint)
        => TimeFrameAggregator.IsPeriodFrame(timeFrame)
            ? TimeFrameAggregator.FuturePeriodStart(lastBarTimestamp, timeFrame, barOffset)
            : new DateTime((long)projectedPoint.X);

    private async Task<List<CandleData>> LoadBoundedAsync(string symbol, TimeFrame frame, DateOnly? endDate,
        int count, CancellationToken cancellationToken)
    {
        await _loader.EnsureNotQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);
        return (endDate is DateOnly date
            ? await _gateway.GetCandlesUpToAsync(symbol, frame, date, count, cancellationToken).ConfigureAwait(false)
            : await _gateway.GetCandlesAsync(symbol, frame, count, cancellationToken).ConfigureAwait(false)).ToList();
    }

    private static void WriteDerived(Utf8JsonWriter writer, string name, double? value)
        => ToolJson.WriteNullableNumber(writer, name, value is double d ? IndicatorCalculationHelper.ToDecimalOrNull(d) : null);

    private static int ParseIntWithinRange(JsonElement arguments, string name, int defaultValue, int min, int max)
    {
        long? raw = ToolArgs.Integer(arguments, name);
        if (!raw.HasValue)
        {
            return defaultValue;
        }

        if (raw.Value < min || raw.Value > max)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{name} must be between {min} and {max}.", name);
        }

        return (int)raw.Value;
    }
}
