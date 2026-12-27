using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Models.Parameters;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests;

/// <summary>
/// The per-type default parameter prototype of ScreenerValueExtractor must not change any value. The fingerprint of the values of EVERY
/// indicator type under four parameter variants was taken from the implementation that created a fresh instance and called
/// GetDefaultSettings for every condition (before the prototype cache), and is pinned here.
/// </summary>
public class ScreenerDefaultParameterCacheParityTests
{
    private readonly ITestOutputHelper _output;
    public ScreenerDefaultParameterCacheParityTests(ITestOutputHelper output) => _output = output;

    // SHA-256 (hex) of the text produced by BuildReport(), taken from the implementation before the prototype cache.
    // Re-pinned 2026-11-13 with owner approval (WebAiExpansion plan 01 T1): the fingerprint above was A13FB424...F88B. Compared with the commit before
    // the change, ONLY BandWidth, BollingerBandsRatio and VaR differ, and only in the variants that pass a Period (period7, period7+unknown, json9):
    // their default parameter object used to be a Period-only CoreSmaParameter that their Configure ignored, so the Period never reached them; now it does.
    // The variants without a Period are unchanged. ExplicitPeriod_ReachesBandWidthBollingerBandsRatioAndVaR_LikeAStandaloneCalculation pins the new values
    // against a standalone calculation with Period = 7 and 9.
    // SECOND re-pin, 2026-11-13 with owner approval (WebAiExpansion plan 02 T6): the fingerprint above was 743C2C1C...182E. ONLY GarmanKlassVolatility differs, and only in the
    // variants that pass a Period (period7, period7+unknown, json9): it used to ignore the Period and give the one-bar value (0.0179... / 0.0184... are the new 7- and 9-bar
    // values, the one-bar value 0.01725... stays in the variants without a Period). The new CoreGarmanKlassVolatilityParameter carries Period, so the screener Period now
    // reaches it. ExplicitPeriod_ReachesGarmanKlass_LikeAStandaloneCalculation pins the new values against a standalone calculation.
    // THIRD re-pin, 2026-11-14 (WebAiExpansion plan 03 T9; additive, OWNER-APPROVED 2026-11-14, answer M-3 = A): seven new indicator types (ChandelierExit, T3, McGinleyDynamic,
    // TSI, StochRSI, KVO, VolumeProfileLevels) add their 35 lines (5 variants each) to the report, so the hash over EVERY type changes: A5D5430A...C7FE -> A866361B...5718. NO existing line changed:
    // the report without the lines of the seven types still hashes to the previous pin A5D5430A...C7FE, which ValuesOfTheTypesBeforePlanThreeAreUnchanged keeps pinned.
    //
    // STANDING RULE for a re-pin that only ADDS indicator types (owner decision 2026-11-14; also in docs/ja/memo/lessons.md, lessons_webai_expansion_20261114_0001). No individual approval is needed when ALL hold:
    //   1. The report without the lines of every type that existed just before the addition (this plan's seven types included) hashes to the whole-report pin of that moment.
    //   2. The only added lines are those of the newly added types, and each value equals a standalone calculation (recorded in the step log).
    //   3. This header records the date, the added types and the old -> new hash.
    // A re-pin that changes any line of an existing type (the two earlier re-pins above) still needs the owner's approval one by one.
    // Backlog: a per-type hash structure that needs no re-pin at all is registered in docs/ja/Future_Improvements.md (2026-11-14, ScreenerDefaultParameterCacheParityTests per-type fingerprint).
    // FOURTH re-pin, 2026-11-14 (WebAiExpansion plan 04, Run 4; NOT purely additive, OWNER-APPROVED one by one 2026-11-14, answer Q2' = A): A866361B...5718 -> 26491E7E...8511.
    //   Added types: ParkinsonVolatility and RogersSatchellVolatility (10 lines, 5 variants each).
    //   Changed lines of EXISTING types: the 15 lines of Garch11, HurstExponent and Entropy (3 types x 5 variants). They were enum members since before plan 03, with a placeholder class that
    //   returned only nulls, so their lines were part of every earlier pin as "<type>|<variant>|null"; plan 04 implemented them and the lines now carry the values. NO other line changed.
    //   This is why the standing rule's condition 1 cannot be met by REMOVING those types: a type that already exists as an enum member is not "added" (docs/ja/memo/lessons.md,
    //   lessons_webai_expansion_20261114_0005). The proof is kept permanently instead: with the two new types removed and the lines of the three former placeholders put back to
    //   their old "null", the report hashes to the plan-03 pin A866361B...5718 (ValuesOfTheTypesBeforePlanFourAreUnchanged) and, with the seven plan-03 types removed as well, to the pin
    //   before plan 03, A5D5430A...C7FE (ValuesOfTheTypesBeforePlanThreeAreUnchanged); so every type that existed before plan 04, the seven plan-03 types included, still gives its old values.
    //   Every value of the five plan-04 types equals a standalone calculation (ThePlanFourTypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod).
    // SIXTH re-pin, 2026-11-15 (WebAiExpansion plan 10 T2+T3; purely additive under the standing rule of lessons_webai_expansion_20261114_0001):
    //   Added type: MarketBreadth (5 lines, 5 variants, all "null" without injected universe breadth data); existing McClellanOscillator remains "null" without injected universe breadth data (1015 -> 1020 lines).
    //   Old -> new hash: 7EB7D9F2C29CF6F8ED0B9418FD400E0EF9EE0511553CE42E18FD0853B8F20D93 -> C8104FB99BFE0D1A68A9E507D2DD3CE6482A13DA5E26BA1D98A8BDA20C04AD4A.
    //   No existing line changed: removing MarketBreadth returns the plan-09 completion pin (ValuesOfTheTypesBeforePlanTenAreUnchanged).
    // SEVENTH re-pin, 2026-11-16 (TimeSeries Plan 02 Task 2B; purely additive under the standing rule of lessons_webai_expansion_20261114_0001):
    //   Added type: HarRv (5 lines, 5 variants; 1020 -> 1025 lines).
    //   Old -> new hash: C8104FB99BFE0D1A68A9E507D2DD3CE6482A13DA5E26BA1D98A8BDA20C04AD4A -> 8FE6FA0D108FC47C6E661BF2E202687B11ECD97AA7AF0C81CC971BCD2888AB94.
    //   No existing line changed: removing HarRv returns the prior pin (ValuesOfTheTypesBeforeTimeSeriesPlanTwoAreUnchanged).
    // EIGHTH re-pin, 2026-11-16 (TimeSeries Plan 04 Task 4B; purely additive under the standing rule of lessons_webai_expansion_20261114_0001):
    //   Added type: Bocpd (5 lines, 5 variants; 1025 -> 1030 lines).
    //   Old -> new hash: 8FE6FA0D108FC47C6E661BF2E202687B11ECD97AA7AF0C81CC971BCD2888AB94 -> A0E4AD1FA3011A952DF2E2840B0A1B91D431F14B4E8E5ED0407CF040866CFBB8.
    //   No existing line changed: removing Bocpd returns the prior pin (ValuesOfTheTypesBeforeTimeSeriesPlanFourAreUnchanged).
    // NINTH re-pin, 2026-11-16 (TimeSeries Plan 05 Task 5A; purely additive under the standing rule of lessons_webai_expansion_20261114_0001):
    //   Added types: GrangerCausality, JohansenCointegration (10 lines, 5 variants each; 1030 -> 1040 lines).
    //   Old -> new hash: A0E4AD1FA3011A952DF2E2840B0A1B91D431F14B4E8E5ED0407CF040866CFBB8 -> 87630CE879B033AAA36432A6938231A4AAABB436F94832149DA13564DF9A5F88.
    //   No existing line changed: removing both returns the prior pin (ValuesOfTheTypesBeforeTimeSeriesPlanFiveAreUnchanged).
    // TENTH re-pin, 2026-11-16 (WebAi Audit Plan 01 Task 1.2; NOT purely additive, OWNER-APPROVED 2026-11-16):
    //   Changed type: HarRv (values updated by window mean-variance normalization before Ridge OLS in HarRvMath.cs; line count stays 1040).
    //   Old -> new hash: 87630CE879B033AAA36432A6938231A4AAABB436F94832149DA13564DF9A5F88 -> 9D0DE11C214D6F1B20113DE372E0F6DB48845B487FA0966D85A9F6E3CBBD7A84.
    //   Prior-type invariant preserved: ValuesOfTheTypesBeforeTimeSeriesPlanTwoAreUnchanged remains C8104FB99BFE0D1A68A9E507D2DD3CE6482A13DA5E26BA1D98A8BDA20C04AD4A.
    // ELEVENTH re-pin, 2026-11-17 (SSA auto-rank fix M4; NOT purely additive, OWNER-APPROVED 2026-11-17, decision R-1 = A, lessons_webai_expansion_20261114_0001):
    //   Changed type: SSAAnomaly (5 lines, one per variant; the line count stays 1040). CoreSSAAnomalyIndicator selects the rank with autoRank on (default true) and used to
    //   estimate it from the RAW Jacobi eigenvalue order; SsaRankSelector.EstimateSignalRank requires descending values, the indicator now reads them in descending order.
    //   Old -> new value of every SSAAnomaly line: -1.43361075590879 -> -0.523394926009718.
    //   Old -> new hash: 9D0DE11C214D6F1B20113DE372E0F6DB48845B487FA0966D85A9F6E3CBBD7A84 -> 759BAFA814FD8FCEAE5D9BF792EEE76864C6D6A7C144FEC25C2FDB4C3C43F331.
    //   Reconstruction proof: with the three-file fix reverted the report hashed exactly to the old pin (9D0DE11C...), and the diff between the two reports is those five lines only.
    //   Every earlier pin stays reproducible: the permanent proofs put the SSAAnomaly lines back to the old value (ChangedLineOldValues) before hashing.
    // TWELFTH re-pin, 2026-11-17 (Statistical functions plan, Run R3; purely additive under the standing rule of lessons_webai_expansion_20261114_0001):
    //   Added types: SkewnessKurtosis, JarqueBera, LjungBoxQ (15 lines, 5 variants each; 1040 -> 1055 lines).
    //   Old -> new hash: 759BAFA814FD8FCEAE5D9BF792EEE76864C6D6A7C144FEC25C2FDB4C3C43F331 -> 0DFE495B8C33EE730F0D1F4CE0112002AEE589558A7787D4BB8D0779F3F59E72.
    //   No existing line changed: removing the three types returns the prior pin (ValuesOfTheTypesBeforeStatisticalPlanAreUnchanged). Every value of the three types equals a
    //   standalone calculation (TheStatisticalPlanTypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod).
    // THIRTEENTH re-pin, 2026-11-17 (Statistical functions plan, Run R4; purely additive under the standing rule of lessons_webai_expansion_20261114_0001):
    //   Added types: DownsideDeviation, BipowerVariation (10 lines, 5 variants each; 1055 -> 1065 lines).
    //   Old -> new hash: 0DFE495B8C33EE730F0D1F4CE0112002AEE589558A7787D4BB8D0779F3F59E72 -> 1CCEBB29BF8A6BAC8FB13A00B6345E9E976CF644A1BC10DFD6EEF72853FBA770.
    //   No existing line changed: removing the two types returns the prior pin (ValuesOfTheTypesBeforeStatisticalPlanR4AreUnchanged). Every value of the two types equals a
    //   standalone calculation (TheStatisticalPlanR4TypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod).
    // FOURTEENTH re-pin, 2026-11-17 (Statistical functions plan, Run R5; purely additive under the standing rule of lessons_webai_expansion_20261114_0001):
    //   Added type: ADFStationarity (5 lines, 5 variants; 1065 -> 1070 lines).
    //   Old -> new hash: 1CCEBB29BF8A6BAC8FB13A00B6345E9E976CF644A1BC10DFD6EEF72853FBA770 -> 1BC8A3D13E73F7AF697134C792DC98659F127FE6BEB5A8F3AE1339B5AFD852C5.
    //   No existing line changed: removing the type returns the prior pin (ValuesOfTheTypesBeforeStatisticalPlanR5AreUnchanged). Every value of the type equals a
    //   standalone calculation (TheStatisticalPlanR5TypeGivesTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod).
    // FIFTEENTH re-pin, 2026-11-17 (Statistical functions plan, Run R6; purely additive under the standing rule of lessons_webai_expansion_20261114_0001):
    //   Added type: VarianceRatio (5 lines, 5 variants; 1070 -> 1075 lines).
    //   Old -> new hash: 1BC8A3D13E73F7AF697134C792DC98659F127FE6BEB5A8F3AE1339B5AFD852C5 -> B5E52100F8E585F97D06009A6348E5BB07809ACAA9CB4E2EC5D3AA928D0824A8.
    //   No existing line changed: removing the type returns the prior pin (ValuesOfTheTypesBeforeStatisticalPlanR6AreUnchanged). Every value of the type equals a
    //   standalone calculation (TheStatisticalPlanR6TypeGivesTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod).
    // SIXTEENTH re-pin, 2026-11-17 (Statistical functions plan, Run R7; purely additive under the standing rule of lessons_webai_expansion_20261114_0001):
    //   Added types: QuantileBands, TheilSenRegression, CornishFisherVaR (15 lines, 5 variants each; 1075 -> 1090 lines).
    //   Old -> new hash: B5E52100F8E585F97D06009A6348E5BB07809ACAA9CB4E2EC5D3AA928D0824A8 -> 0E0E03D9A015FB58CB712F1A321700920D482DCBDBE445EDBE9256987CF61BF4.
    //   No existing line changed: removing the three types returns the prior pin (ValuesOfTheTypesBeforeStatisticalPlanR7AreUnchanged). Every value of the three types equals a
    //   standalone calculation (TheStatisticalPlanR7TypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod).
    // SEVENTEENTH re-pin, 2026-11-20 (block chart overlays plan T5; NOT purely additive, OWNER-APPROVED 2026-11-20, decision D-3 = A, lessons_webai_expansion_20261114_0001 second part):
    //   Changed types: Renko, PointAndFigure, Kagi, ThreeLineBreak (20 lines, 5 variants each; the line count stays 1090). They were enum members since before plan 03 with NO registered class, so every earlier pin has
    //   their lines as "<type>|<variant>|null"; the block chart overlays registered them and the lines now carry the last value of the default overlay on the 300 test candles
    //   (Renko and PointAndFigure 111.41697076761336714285714286, Kagi and ThreeLineBreak 111.614824415321480, the same for all five variants: the overlays have no Period setting).
    //   Old -> new hash: 0E0E03D9A015FB58CB712F1A321700920D482DCBDBE445EDBE9256987CF61BF4 -> 6C58ECD5DC1E8B6A5B597420303579E2A46575E00B6AEA0F9DD0E2AE27018DC6.
    //   PRECONDITION shown BEFORE the pin was changed (OnlyTheLinesOfTheFourBlockChartTypesMovedSinceTheSixteenthPin, permanent): the line-by-line comparison of the report with the four types put back to "null" finds exactly those
    //   20 differences and none in any other type, and that reconstruction hashes to the sixteenth pin. Every earlier pin stays reproducible (the permanent proofs put the four types back to "null" via ChangedLineOldValues
    //   or BuildReportBeforeBlockChartOverlays). Every value equals a standalone calculation (TheBlockChartTypesGiveTheValueOfAStandaloneCalculation_WithAndWithoutAPeriod).
    // EIGHTEENTH re-pin, 2026-11-20 (ThreeLineBreakSignal de-registration, OWNER-APPROVED Option A):
    //   Changed type: ThreeLineBreakSignal (5 lines, 5 variants each; the line count stays 1090). Marked [Obsolete] and de-registered from IndicatorFactory, so its lines changed from "0" to "null".
    //   Old -> new hash: 6C58ECD5DC1E8B6A5B597420303579E2A46575E00B6AEA0F9DD0E2AE27018DC6 -> 3657C9EBEC9F6B81AFA500F155B639C95DB4FC298C05986B1D94904AFBA403C8.
    //   Every earlier pin stays reproducible (OnlyTheLinesOfThreeLineBreakSignalMovedSinceTheSeventeenthPin puts ThreeLineBreakSignal back to "0" via ChangedLineOldValues and hashes to the seventeenth pin).
    // NINETEENTH re-pin, 2026-11-25 (chart patterns plan ChartPatterns56; purely additive under the standing rule of lessons_webai_expansion_20261114_0001). Runs 2 and 3 of the plan were
    // never committed, so their two intermediate pins were collapsed (plan run V2-2) into this one: the baseline is the eighteenth pin.
    //   Added types: the 56 chart pattern flag types of the catalog (43 candlesticks, 3 formations, 3 market structure, 3 harmonics, + 4 wave/rule types ElliottWaveImpulse/ElliottWaveCorrective/GranvilleBuySignal/GranvilleSellSignal in V2-7;
    //   280 lines, 5 variants each; 1090 -> 1370 lines; prior V2-5 pin over 49 types was 2B97E15BB77E319F792E69FCE132C5F9A57C4DBBF2477ACF0C7DAAAB71AC1588, V2-6 pin over 52 types was 473AFE8CE1D8595F68071BD00998F6E83C5C3DF6858F463407E1B1B2E9BD60BB). Later runs of the plan add more types to
    //   ChartPatternFlagTypes and re-pin the same way.
    //   Old -> new hash: 3657C9EBEC9F6B81AFA500F155B639C95DB4FC298C05986B1D94904AFBA403C8 -> F56C4015BEA47988CC82B9F1751135082C98D98AC142D5C451F4D103F08365EC (the values of Main are those of the first implementation;
    //   the v2 engines change them run by run and re-pin).
    //   No existing line changed: removing the flag types returns the eighteenth pin (ValuesOfTheTypesBeforeTheChartPatternFlagsAreUnchanged, OnlyTheLinesOfTheChartPatternFlagsAreNewSinceTheEighteenthPin). Every value of
    //   the flag types equals a standalone calculation (TheChartPatternFlagTypesGiveTheValueOfAStandaloneCalculation_WithAndWithoutAPeriod). Every earlier proof starts from BuildReportBeforeChartPatterns().
    // TWENTIETH re-pin, 2026-11-26 (U-W10: MarketStructureLlLh appended; purely additive, 5 lines added, 1370 -> 1375):
    //   Old -> new hash: F56C4015BEA47988CC82B9F1751135082C98D98AC142D5C451F4D103F08365EC -> AFAFC7693ED96023C4FE5F145E10015861A4E9A1BE6DEA4E2126F66F63C3A2E0.
    // TWENTY-FIRST re-pin, 2026-11-26 (SA-SPEC-SKEW-KURT-DIST-001: Skewness and Kurtosis appended; purely additive under lessons_webai_expansion_20261114_0001, 10 lines added, 1375 -> 1385):
    //   Old -> new hash: AFAFC7693ED96023C4FE5F145E10015861A4E9A1BE6DEA4E2126F66F63C3A2E0 -> 1A60C19210E78AB323A0F627F73634DB1945AE26E79D9143BA9643BF498C17CC.
    //   No existing line changed: removing Skewness and Kurtosis returns the twentieth pin identically (ValuesOfTheTypesBeforeSplitMomentsAreUnchanged).
    // TWENTY-SECOND re-pin, 2026-11-27 (DSL indicator and drawing tool expansion, runs I-1 and I-2 of one batch: KpssStationarity, RollingSharpe, RollingMaxDrawdown, TreynorRatio,
    //   InformationRatio, TrackingError and RollingCovariance appended; purely additive under lessons_webai_expansion_20261114_0001, 100 lines added, 1385 -> 1485 over batches A, B and C; the pin after run I-1 alone
    //   over 15 added lines was B9D68F78A9078C7C4DC7B4C57BD43D955098F8D88AB8C0DF75FC8A1CDB4B141E, after run I-2 3105A01F00F7CD050E2E39D515BB32213BF1D308E1C403E4AE9ECD1D66905B30).
    //   Runs I-3 and I-4 (batch B) appended TrimmedMA, WinsorizedMA, HuberMA, BiweightMA, GeometricMA, HarmonicMA, PolynomialRegression and NonlinearRegression (40 lines, 1420 -> 1460) and run I-5 (batch C) OneSampleTTest, TwoSampleTTest, KsTwoSampleTest, MannWhitneyUTest and KlDivergence (25 lines, 1460 -> 1485; the pin after batch B was
    //   BB69E8806E5A95307E8FAEB88942AE0D32201558D9ADDB4B56B6166EAB530481), so the
    //   pin below covers the 20 types of batches A, B and C, and the old -> new line states the twenty-first pin to it (the types are in DslExpansionTypes):
    //   Old -> new hash: 1A60C19210E78AB323A0F627F73634DB1945AE26E79D9143BA9643BF498C17CC -> 71164AAB93992241F8B4E0ABA6BF432B8D3B681E0853FC7B46D077FAEE2388BC.
    //   No existing line changed: removing the new types returns the twenty-first pin identically (ValuesOfTheTypesBeforeDslExpansionAreUnchanged). Every value of the new types equals a
    //   standalone calculation (TheDslExpansionTypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod). Later runs of the plan append their types to DslExpansionTypes and re-pin.
    // TWENTY-THIRD re-pin, 2026-11-28 (Axis B MP-1 / MP-8, CoreChoppinessIndexIndicator single-narrowing compliance; NOT purely additive, OWNER-APPROVED 2026-11-28 Option A):
    //   Changed type: ChoppinessIndex (5 lines, 5 variants; the line count stays 1485). CoreChoppinessIndexIndicator now computes the Log10 ratio in double and narrows once via
    //   IndicatorCalculationHelper.ToDecimalOrNull instead of performing two raw (decimal)Log10 casts followed by decimal division, changing only the 16th+ digit on the 300 test candles:
    //     period7 / period7+unknown: 29.066478423258914690086842058 -> 29.0664784232589
    //     none / none-again:         25.564562602167646183356657577 -> 25.5645626021677
    //     json9:                     20.797791086337896974776883904 -> 20.7977910863379
    //   Old -> new hash: 71164AAB93992241F8B4E0ABA6BF432B8D3B681E0853FC7B46D077FAEE2388BC -> 171A6A6382BAD0C81FA89991651304AA53AE07AFBE03D25DB0ECDE54E436B61E.
    //   No other line (including AmihudIlliquidity or any other Axis B MP-1..MP-8 change) changed: BuildReportAtTwentySecondPin puts the 5 ChoppinessIndex lines back to their prior values
    //   and hashes identically to the twenty-second pin (OnlyTheLinesOfChoppinessIndexMovedSinceTheTwentySecondPin).
    // TWENTY-FOURTH re-pin, 2026-11-29 (SMC suite, Master Prompt 3; purely additive under the standing rule of lessons_webai_expansion_20261114_0001; canonical specification: ../../docs/Github/ChartPatterns/02_Market_Structure/SMC_SPEC_VERSION.md):
    //   Added types: SmcMarketStructureShift, SmcLiquiditySweep, SmcOrderBlock, SmcBreakerBlock, SmcFairValueGap, SmcInversionFvg (30 lines, 5 variants each; 1485 -> 1515 lines).
    //   Old -> new hash: 171A6A6382BAD0C81FA89991651304AA53AE07AFBE03D25DB0ECDE54E436B61E -> C9925688E2C8B1CEC1F6615266B184143E866DEE5AAD740A1A035EFAE55AB5CF.
    //   No existing line changed: BuildReportAtTwentyThirdPin removes SmcFlagTypes and hashes identically to FingerprintBeforeSmc (171A6A63...B61E).
    // TWENTY-FIFTH re-pin, 2026-12-02 (indicator default period review, Run 1; NOT purely additive, OWNER-APPROVED 2026-12-02: U-5 = (a) and U-11 conditional approval limited to the YangZhangVolatility block):
    //   Changed type: YangZhangVolatility (2 lines of the 5; the line count stays 1515). CoreYangZhangVolatilityIndicator.Period no longer carries the literal 10 but
    //   IndicatorDefaultConstants.RangeVolatilityDefaultPeriod (20), the default of its siblings ParkinsonVolatility and RogersSatchellVolatility. Only the variants WITHOUT a Period move
    //   (a Period passed by the screener reaches the indicator and is unchanged):
    //     none / none-again: 1.97866973075036 -> 2.90959456402816
    //     period7 / period7+unknown / json9: unchanged (1.98474510730114 / 1.98474510730114 / 1.98392553189348)
    //   Old -> new hash: C9925688E2C8B1CEC1F6615266B184143E866DEE5AAD740A1A035EFAE55AB5CF -> 2CF803A36D7BE353121D89C4E29EAD6C25F160DF801A7A7BAF5AE892F4A55F58.
    //   PRECONDITION shown BEFORE the pin was changed: the report of the working tree with and without the one-line change differs in exactly those 2 lines (4 lines of a line diff) and in no other type, and
    //   the working tree without the change passed all 70 tests selected by the names of this class, ReferenceManualJsonParityTests and ReferenceManualIndicatorCatalog. Permanent proof:
    //   OnlyTheLinesOfYangZhangVolatilityMovedSinceTheTwentyFourthPin; every earlier proof now starts from BuildReportAtTwentyFourthPin(), which puts the 2 lines back.
    // TWENTY-SIXTH re-pin, 2026-12-02 (indicator default period review, Run 2; NOT purely additive, OWNER-APPROVED 2026-12-02: U-4 = (a) and U-11 conditional approval limited to the StandardDeviation block):
    //   Changed type: StandardDeviation (all 5 lines; the line count stays 1515). The default of CoreStandardDeviationParameter / CoreStandardDeviationIndicator IsPopulation is now true
    //   (divisor N, the definition of Bollinger Bands and of the Z-Score, decision B1 2026-10-28) instead of false (divisor N-1); every variant goes through the default, so all 5 lines move by sqrt((N-1)/N):
    //     period7 / period7+unknown: 4.14691324838208 -> 3.83929563736521
    //     none / none-again:         7.10035772380414 -> 6.92057265084949
    //     json9:                     5.95166091074042 -> 5.6112797190766
    //   RviVolatility does NOT move: it pins IsPopulation = false itself (CoreRviVolatilityIndicator), and its default output is also pinned by value in CoreRviVolatilityIndicatorTests.
    //   Old -> new hash: 2CF803A36D7BE353121D89C4E29EAD6C25F160DF801A7A7BAF5AE892F4A55F58 -> 70D0B9E423A43D6F281BE5738AFB84A7494E92914D461CE465530422F7E0BE26.
    //   PRECONDITION shown BEFORE the pin was changed: the report of the working tree before and after the change differs in exactly those 5 StandardDeviation lines (10 lines of a line diff) and in no other
    //   type. Permanent proof: OnlyTheLinesOfStandardDeviationMovedSinceTheTwentyFifthPin; every earlier proof now starts from BuildReportAtTwentyFifthPin(), which puts the 5 lines back.
    // TWENTY-SEVENTH re-pin, 2026-12-08 (MesaMath Burg backward-recursion loop order fix):
    //   Changed type: MESA (all 5 lines; the line count stays 1515; CoreMesaIndicator has no Period parameter so every variant carries the same final MAMA value).
    //   MesaMath.ComputeAlpha previously overwrote backward[j - 1] in a forward j loop inside the Burg recursion; iterating downward and writing backward[j] matches standard Burg AR(p):
    //     all 5 variants: 102.301633333456 -> 102.78403858853
    //   Old -> new hash: 70D0B9E423A43D6F281BE5738AFB84A7494E92914D461CE465530422F7E0BE26 -> B49C01C579A20BC38E0823BDF476BA349706BF655AE4D8FACB0968D07A4B11F1.
    //   Permanent proof: OnlyTheLinesOfMesaMovedSinceTheTwentySixthPin; every earlier proof now starts from BuildReportAtTwentySixthPin(), which puts the 5 lines back.
    // P15, 2026-12-24 (OHLCV B/C Part 1, additive): ReturnHistogram adds 5 lines (1545 -> 1550).
    //   Old -> new full report: 2A2EB00F18C6D7226316E50B3987A0AD1D93AFA788F950FF57D561BAFDDACE95 -> A19BDDE0FC3102054A9A7E433809213F3C3102D661F7AE4889B8C6713011B18C.
    //   BeforeReturnHistogram preserves the prior full pin; every added row matches the standalone Count=18. The original historical pin below remains unchanged.
    // OHLCV B/C Part 2, 2026-12-25 (P16-P25, additive): CausalHaar, CalendarReturns, SwingChannel, FibonacciMap, GannMap, RangeImpulse, SpreadVolume, TripleReversal, BoundaryBreakout, LiquidityMap add 50 lines (1560 -> 1610).
    //   Old -> new full report: 241CD2DD467608C638637584EFABDD9431348F7898A851172E08DDB37D66D03E -> 6EB3AB67E01675FD243F13C46F08CBBCC04174D9070BDB2E0E24CE8920D4F0C3.
    //   BeforeCausalHaar preserves the prior pin; ValuesOfEveryIndicatorTypeAreUnchanged verifies the additive chain and the added values. The original historical pin below remains unchanged.
    private const string PinnedFingerprint = "B49C01C579A20BC38E0823BDF476BA349706BF655AE4D8FACB0968D07A4B11F1";
    /// <summary>The twenty-sixth pin before MesaMath fixed the Burg backward-recursion loop order.</summary>
    private const string FingerprintBeforeMesaBurgRecursionFix = "70D0B9E423A43D6F281BE5738AFB84A7494E92914D461CE465530422F7E0BE26";
    /// <summary>The twenty-fifth pin before the StandardDeviation default changed from the sample form (N-1) to the population form (N).</summary>
    private const string FingerprintBeforeStandardDeviationDefault = "2CF803A36D7BE353121D89C4E29EAD6C25F160DF801A7A7BAF5AE892F4A55F58";
    /// <summary>The twenty-fourth pin before the YangZhangVolatility default Period changed from 10 to the range volatility default (20).</summary>
    private const string FingerprintBeforeYangZhangDefaultPeriod = "C9925688E2C8B1CEC1F6615266B184143E866DEE5AAD740A1A035EFAE55AB5CF";
    /// <summary>The twenty-third pin before the 6 SMC flag indicators were appended.</summary>
    private const string FingerprintBeforeSmc = "171A6A6382BAD0C81FA89991651304AA53AE07AFBE03D25DB0ECDE54E436B61E";
    /// <summary>The twenty-second pin before CoreChoppinessIndexIndicator single-narrowing changed the 5 ChoppinessIndex lines at the 16th+ digit.</summary>
    private const string FingerprintBeforeChoppinessNarrowing = "71164AAB93992241F8B4E0ABA6BF432B8D3B681E0853FC7B46D077FAEE2388BC";
    /// <summary>The twenty-first pin before the DSL expansion types were appended.</summary>
    private const string FingerprintBeforeDslExpansion = "1A60C19210E78AB323A0F627F73634DB1945AE26E79D9143BA9643BF498C17CC";
    /// <summary>The twentieth pin before Skewness and Kurtosis were appended.</summary>
    private const string FingerprintBeforeSplitMoments = "AFAFC7693ED96023C4FE5F145E10015861A4E9A1BE6DEA4E2126F66F63C3A2E0";
    /// <summary>The pin before the chart pattern flag types were added (the eighteenth re-pin).</summary>
    private const string FingerprintBeforeChartPatternFlags = "3657C9EBEC9F6B81AFA500F155B639C95DB4FC298C05986B1D94904AFBA403C8";
    /// <summary>The pin before ThreeLineBreakSignal was de-registered from IndicatorFactory (the seventeenth re-pin).</summary>
    private const string FingerprintBeforeThreeLineBreakSignalDeregistration = "6C58ECD5DC1E8B6A5B597420303579E2A46575E00B6AEA0F9DD0E2AE27018DC6";
    /// <summary>The pin before the block chart overlays registered Renko, PointAndFigure, Kagi and ThreeLineBreak (the sixteenth re-pin); reproduced by <see cref="BuildReportBeforeBlockChartOverlays"/>.</summary>
    private const string FingerprintBeforeBlockChartOverlays = "0E0E03D9A015FB58CB712F1A321700920D482DCBDBE445EDBE9256987CF61BF4";
    private const string FingerprintBeforeStatisticalPlanR7 = "B5E52100F8E585F97D06009A6348E5BB07809ACAA9CB4E2EC5D3AA928D0824A8";
    private const string FingerprintBeforeStatisticalPlanR6 = "1BC8A3D13E73F7AF697134C792DC98659F127FE6BEB5A8F3AE1339B5AFD852C5";
    private const string FingerprintBeforeStatisticalPlanR5 = "1CCEBB29BF8A6BAC8FB13A00B6345E9E976CF644A1BC10DFD6EEF72853FBA770";
    private const string FingerprintBeforeStatisticalPlanR4 = "0DFE495B8C33EE730F0D1F4CE0112002AEE589558A7787D4BB8D0779F3F59E72";
    private const string FingerprintBeforeStatisticalPlan = "759BAFA814FD8FCEAE5D9BF792EEE76864C6D6A7C144FEC25C2FDB4C3C43F331";
    private const string FingerprintBeforeTimeSeriesPlanFive = "E5061217FAE4139B5786254FC783E046C360C30EAB9F3BE307E9E3DE2B3F769D";
    private const string FingerprintBeforeTimeSeriesPlanFour = "CD0FC956A95EB10B0470809C6C892B817CED627856044EEE84045FF6745380C0";
    private const string FingerprintBeforeTimeSeriesPlanTwo = "C8104FB99BFE0D1A68A9E507D2DD3CE6482A13DA5E26BA1D98A8BDA20C04AD4A";
    private const string FingerprintBeforePlanTen = "7EB7D9F2C29CF6F8ED0B9418FD400E0EF9EE0511553CE42E18FD0853B8F20D93";

    /// <summary>The fingerprint of the report before plan 09 (the pin at plan 04 completion), reproduced by <see cref="HashWithoutRemovedTypes"/>.</summary>
    private const string FingerprintBeforePlanNine = "26491E7E99D7935E28E356601D3ECC3D34533A75F3299C0ECC66C18F00028511";

    /// <summary>The fingerprint of the report before plan 04 (the pin at plan 03 completion), reproduced by <see cref="HashWithoutNewTypes"/>.</summary>
    private const string FingerprintBeforePlanFour = "A866361BC174797D09B617299A3FCC9E02AEAF1E2BAFC15AE64E13F4BB635718";

    /// <summary>The fingerprint of the report without the lines of the types added by plan 03 (the pin before them).</summary>
    private const string FingerprintBeforePlanThree = "A5D5430A03AB40446FE8EB92DAA52262574C3F8A5D49B73F14B3BA4DCA14C7FE";

    /// <summary>
    /// The chart pattern flag types of the catalog (plan ChartPatterns56): the single list of the flag types in this test. Their lines did not exist before the nineteenth re-pin. A run of the plan that adds
    /// flag types appends their names here and re-pins; nothing else in this file names a flag type.
    /// </summary>
    private static readonly string[] ChartPatternFlagTypes =
    {
        "CandleBullishMarubozu", "CandleBearishMarubozu", "CandleHammer", "CandleInvertedHammer", "CandleHangingMan", "CandleShootingStar", "CandleCrossDoji", "CandleDragonflyDoji", "CandleGravestoneDoji", "CandleBullishEngulfing", "CandleBearishEngulfing", "CandleBullishHarami", "CandleBearishHarami", "CandlePiercingLine", "CandleDarkCloudCover", "CandleHomingPigeon", "CandleBullishKicking", "CandleBearishKicking", "CandleMorningStar", "CandleEveningStar", "CandleThreeWhiteSoldiers", "CandleThreeBlackCrows", "CandleBullishSideBySideWhiteLines", "CandleBearishSideBySideWhiteLines", "CandleBullishAbandonedBaby", "CandleBearishAbandonedBaby", "CandleAdvanceBlock", "CandleDeliberation", "CandleStickSandwich", "CandleBullishTasukiGap", "CandleBearishTasukiGap", "CandleBullishGapThreeMethods", "CandleBearishGapThreeMethods", "CandleIdenticalThreeCrows", "CandleBullishThreeLineStrike", "CandleBearishThreeLineStrike", "CandleConcealingBabySwallow", "CandleRisingThreeMethods", "CandleFallingThreeMethods", "CandleMatHold", "CandleLadderBottom", "CandleBullishBreakaway", "CandleBearishBreakaway",
        "PatternHeadAndShoulders", "PatternDoubleTopBottom", "PatternFlag", "MarketStructureBos", "MarketStructureChoch", "MarketStructureHhHl", "MarketStructureLlLh",
        "HarmonicGartley", "HarmonicButterfly", "HarmonicBat",
        "GranvilleBuySignal", "GranvilleSellSignal", "ElliottWaveImpulse", "ElliottWaveCorrective"
    };

    private static readonly string[] SmcFlagTypes =
    {
        "SmcMarketStructureShift", "SmcLiquiditySweep", "SmcOrderBlock", "SmcBreakerBlock", "SmcFairValueGap", "SmcInversionFvg"
    };

    private static readonly string[] SplitStatisticalMomentTypes = { "Skewness", "Kurtosis" };

    /// <summary>
    /// The types of the DSL indicator and drawing tool expansion plan (their lines did not exist before the twenty-second re-pin): the single list of these types in this test. A run of the plan that adds
    /// indicator types appends their names here and re-pins; every earlier proof starts from a report without them.
    /// </summary>
    private static readonly string[] DslExpansionSingleSymbolTypes =
    {
        "KpssStationarity", "RollingSharpe", "RollingMaxDrawdown",
        "TrimmedMA", "WinsorizedMA", "HuberMA", "BiweightMA", "GeometricMA", "HarmonicMA",
        "PolynomialRegression", "NonlinearRegression",
        "OneSampleTTest", "TwoSampleTTest", "KsTwoSampleTest", "MannWhitneyUTest", "KlDivergence",
    };

    /// <summary>The two-symbol types of the plan (run I-2): without a comparison symbol the screener and a standalone calculation both give no value.</summary>
    private static readonly string[] DslExpansionTwoSymbolTypes = { "TreynorRatio", "InformationRatio", "TrackingError", "RollingCovariance" };

    private static readonly string[] DslExpansionTypes = DslExpansionSingleSymbolTypes.Concat(DslExpansionTwoSymbolTypes).ToArray();

    private static readonly Dictionary<string, string> TwentySecondPinChoppinessOldValues = new(StringComparer.Ordinal)
    {
        ["period7"] = "29.066478423258914690086842058",
        ["none"] = "25.564562602167646183356657577",
        ["period7+unknown"] = "29.066478423258914690086842058",
        ["json9"] = "20.797791086337896974776883904",
        ["none-again"] = "25.564562602167646183356657577",
    };

    /// <summary>The 2 YangZhangVolatility lines (variants without a Period) as they were before the twenty-fifth re-pin (default Period 10); the other 3 variants did not move.</summary>
    private static readonly Dictionary<string, string> TwentyFourthPinYangZhangOldValues = new(StringComparer.Ordinal)
    {
        ["none"] = "1.97866973075036",
        ["none-again"] = "1.97866973075036",
    };

    /// <summary>The 5 StandardDeviation lines as they were before the twenty-sixth re-pin (sample form, divisor N-1).</summary>
    private static readonly Dictionary<string, string> TwentyFifthPinStandardDeviationOldValues = new(StringComparer.Ordinal)
    {
        ["period7"] = "4.14691324838208",
        ["none"] = "7.10035772380414",
        ["period7+unknown"] = "4.14691324838208",
        ["json9"] = "5.95166091074042",
        ["none-again"] = "7.10035772380414",
    };

    /// <summary>The 5 MESA lines as they were before the twenty-seventh re-pin (before the MesaMath Burg backward-recursion fix).</summary>
    private static readonly Dictionary<string, string> TwentySixthPinMesaOldValues = new(StringComparer.Ordinal)
    {
        ["period7"] = "102.301633333456",
        ["none"] = "102.301633333456",
        ["period7+unknown"] = "102.301633333456",
        ["json9"] = "102.301633333456",
        ["none-again"] = "102.301633333456",
    };

    /// <summary>The current report with the 5 MESA lines put back to their pre-fix values from before the twenty-seventh re-pin: it hashes to <see cref="FingerprintBeforeMesaBurgRecursionFix"/>.</summary>
    private static string BuildReportAtTwentySixthPin()
    {
        var lines = BeforeThrustContinuity(BuildReport()).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            string[] parts = line.Split('|');
            return parts[0] == "MESA" && TwentySixthPinMesaOldValues.TryGetValue(parts[1], out string? oldValue)
                ? $"{parts[0]}|{parts[1]}|{oldValue}"
                : line;
        });
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>The report of the twenty-sixth pin with the 5 StandardDeviation lines put back to their sample-form values from before the twenty-sixth re-pin: it hashes to <see cref="FingerprintBeforeStandardDeviationDefault"/>.</summary>
    private static string BuildReportAtTwentyFifthPin()
    {
        var lines = BuildReportAtTwentySixthPin().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            string[] parts = line.Split('|');
            return parts[0] == "StandardDeviation" && TwentyFifthPinStandardDeviationOldValues.TryGetValue(parts[1], out string? oldValue)
                ? $"{parts[0]}|{parts[1]}|{oldValue}"
                : line;
        });
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>The report of the twenty-fifth pin with the 2 YangZhangVolatility lines put back to their values from before the twenty-fifth re-pin: it hashes to <see cref="FingerprintBeforeYangZhangDefaultPeriod"/>.</summary>
    private static string BuildReportAtTwentyFourthPin()
    {
        var lines = BuildReportAtTwentyFifthPin().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            string[] parts = line.Split('|');
            return parts[0] == "YangZhangVolatility" && TwentyFourthPinYangZhangOldValues.TryGetValue(parts[1], out string? oldValue)
                ? $"{parts[0]}|{parts[1]}|{oldValue}"
                : line;
        });
        return string.Join("\n", lines) + "\n";
    }

    private static string BuildReportAtTwentyThirdPin()
    {
        var smc = SmcFlagTypes.ToHashSet();
        var lines = BuildReportAtTwentyFourthPin().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !smc.Contains(line.Split('|')[0]));
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>The current report with the 6 SMC flag types dropped and the 5 ChoppinessIndex lines put back to their 28-digit decimal division values from before the twenty-third re-pin.</summary>
    private static string BuildReportAtTwentySecondPin()
    {
        var smc = SmcFlagTypes.ToHashSet();
        var lines = BuildReportAtTwentyFourthPin().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !smc.Contains(line.Split('|')[0]))
            .Select(line =>
        {
            string[] parts = line.Split('|');
            return parts[0] == "ChoppinessIndex" && TwentySecondPinChoppinessOldValues.TryGetValue(parts[1], out string? oldValue)
                ? $"{parts[0]}|{parts[1]}|{oldValue}"
                : line;
        });
        return string.Join("\n", lines) + "\n";
    }

    private static string BuildReportBeforeSplitMoments()
    {
        var removed = SplitStatisticalMomentTypes.Concat(DslExpansionTypes).ToHashSet();
        var lines = BuildReportAtTwentySecondPin().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !removed.Contains(line.Split('|')[0]));
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>The current report without the lines of the chart pattern flag types or the later split moment indicators: every earlier pin and proof starts from it, so it is the report as it was before the nineteenth re-pin.</summary>
    private static string BuildReportBeforeChartPatterns()
    {
        var removed = ChartPatternFlagTypes.Concat(SplitStatisticalMomentTypes).Concat(DslExpansionTypes).ToHashSet();
        var lines = BuildReportAtTwentySecondPin().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !removed.Contains(line.Split('|')[0]));
        return string.Join("\n", lines) + "\n";
    }

    private static readonly string[] PlanThreeTypes = { "ChandelierExit", "T3", "McGinleyDynamic", "TSI", "StochRSI", "KVO", "VolumeProfileLevels" };

    /// <summary>The types plan 04 added to the enum (their lines did not exist before).</summary>
    private static readonly string[] PlanFourNewTypes = { "ParkinsonVolatility", "RogersSatchellVolatility" };

    /// <summary>The type plan 09 T1 added to the enum.</summary>
    private static readonly string[] PlanNineTypes = { "MansfieldRS" };

    /// <summary>The type plan 10 T3 added to the enum.</summary>
    private static readonly string[] PlanTenTypes = { "MarketBreadth" };

    /// <summary>The type TimeSeries Plan 02 Task 2B added to the enum.</summary>
    private static readonly string[] TimeSeriesPlanTwoTypes = { "HarRv" };

    /// <summary>The type TimeSeries Plan 04 Task 4B added to the enum.</summary>
    private static readonly string[] TimeSeriesPlanFourTypes = { "Bocpd" };

    /// <summary>The types TimeSeries Plan 05 Task 5A added to the enum.</summary>
    private static readonly string[] TimeSeriesPlanFiveTypes = { "GrangerCausality", "JohansenCointegration" };

    /// <summary>The types Statistical functions plan Run R3 added to the enum.</summary>
    private static readonly string[] StatisticalPlanR3Types = { "SkewnessKurtosis", "JarqueBera", "LjungBoxQ" };

    /// <summary>The types Statistical functions plan Run R4 added to the enum.</summary>
    private static readonly string[] StatisticalPlanR4Types = { "DownsideDeviation", "BipowerVariation" };

    /// <summary>The type Statistical functions plan Run R5 added to the enum.</summary>
    private static readonly string[] StatisticalPlanR5Types = { "ADFStationarity" };

    /// <summary>The type Statistical functions plan Run R6 added to the enum.</summary>
    private static readonly string[] StatisticalPlanR6Types = { "VarianceRatio" };

    /// <summary>The types Statistical functions plan Run R7 added to the enum.</summary>
    private static readonly string[] StatisticalPlanR7Types = { "QuantileBands", "TheilSenRegression", "CornishFisherVaR" };

    /// <summary>The enum members that existed before plan 03 with a placeholder class (always null) and were implemented by plan 04; only their VALUES changed.</summary>
    private static readonly string[] FormerPlaceholderTypes = { "Garch11", "HurstExponent", "Entropy" };

    /// <summary>The value text of every line of a type whose VALUES changed after the earlier pins were taken (eleventh re-pin: SSAAnomaly, one value for all variants).</summary>
    private static readonly Dictionary<string, string> ChangedLineOldValues = new()
    {
        ["SSAAnomaly"] = "-1.43361075590879",
        // The four block chart types were unregistered enum members before the seventeenth re-pin: every earlier pin has their lines as "<type>|<variant>|null".
        ["Renko"] = NoValueText,
        ["PointAndFigure"] = NoValueText,
        ["Kagi"] = NoValueText,
        ["ThreeLineBreak"] = NoValueText,
        // Eighteenth re-pin: ThreeLineBreakSignal was de-registered from IndicatorFactory (its last value on the 300 test candles was "0").
        ["ThreeLineBreakSignal"] = "0",
    };

    /// <summary>The value text of a former placeholder in every pin before plan 04 (what <c>BuildReport</c> wrote for a calculation without a result).</summary>
    private const string FormerPlaceholderValue = NoValueText;

    /// <summary>What <see cref="BuildReport"/> writes for a calculation without a value (and wrote for the placeholders in every pin before plan 04).</summary>
    private const string NoValueText = "null";

    /// <summary>
    /// The report as it was before the listed types existed: the lines of <paramref name="removedTypes"/> are dropped and the lines of the former placeholders are put back to their
    /// old value. Every other line is the current one, so the hash returns to an old pin only if no line of any other type changed.
    /// </summary>
    private static string HashWithoutNewTypes(params string[][] removedTypes)
        => HashWithoutRemovedTypes(resetFormerPlaceholders: true, removedTypes);

    private static string HashWithoutRemovedTypes(bool resetFormerPlaceholders, params string[][] removedTypes)
    {
        var removed = removedTypes.SelectMany(types => types).ToHashSet();
        var lines = BuildReportBeforeChartPatterns().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !removed.Contains(line.Split('|')[0]))
            .Select(line =>
            {
                string[] parts = line.Split('|');
                if (ChangedLineOldValues.TryGetValue(parts[0], out string? oldValue)) return $"{parts[0]}|{parts[1]}|{oldValue}";
                if (!resetFormerPlaceholders) return line;
                return FormerPlaceholderTypes.Contains(parts[0]) ? $"{parts[0]}|{parts[1]}|{FormerPlaceholderValue}" : line;
            });
        return Fingerprint(string.Join("\n", lines) + "\n");
    }
    private static List<CoreCandleData> Candles(int count)
    {
        var candles = new List<CoreCandleData>();
        for (int i = 0; i < count; i++)
        {
            decimal price = 100m + 10m * (decimal)Math.Sin(i * 0.3) + (i % 7) * 0.25m;
            candles.Add(new CoreCandleData(new DateTime(2025, 1, 1).AddDays(i), price, price + 1.5m, price - 1.25m, price + 0.5m, 1000 + (i % 13) * 100));
        }
        return candles;
    }

    private static string BuildReport()
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();
        var sb = new StringBuilder();
        var nine = JsonDocument.Parse("9").RootElement;

        // Order matters on purpose: parameters, then none, then parameters again on the same extractor and thread (a condition must not inherit
        // the Period of the one before it).
        var variants = new (string name, Func<Dictionary<string, object>> make)[]
        {
            ("period7", () => new Dictionary<string, object> { ["Period"] = 7 }),
            ("none", () => new Dictionary<string, object>()),
            ("period7+unknown", () => new Dictionary<string, object> { ["Period"] = 7, ["NoSuchKey"] = 1 }),
            ("json9", () => new Dictionary<string, object> { ["Period"] = nine }),
            ("none-again", () => new Dictionary<string, object>()),
        };

        foreach (IndicatorType type in Enum.GetValues(typeof(IndicatorType)))
        {
            foreach (var (name, make) in variants)
            {
                var config = new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = make() };
                string text;
                try
                {
                    var value = extractor.ExtractValueNullable(config, candles);
                    text = value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : NoValueText;
                }
                catch (Exception ex)
                {
                    text = "ex:" + ex.GetType().Name;
                }
                sb.Append(type).Append('|').Append(name).Append('|').Append(text).Append('\n');
            }
        }

        return sb.ToString();
    }

    // 2026-12-26 BoundaryBreakout split (Rectangle..Pennant): 1610 rows -> 1645 rows (35 new rows).
    private static string BeforeBoundarySplit(string report) =>
        string.Join("\n", report.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line =>
                !line.StartsWith(nameof(IndicatorType.OrderedStructureEvidence) + "|", StringComparison.Ordinal) &&
            !line.StartsWith(nameof(IndicatorType.ReversalContext) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.SpreadVolumeEvidence) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.CalendarMarginals) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.DailyAmdRange) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.SwingRetestLevels) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.MarketPhaseTransitions) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.IchimokuProjections) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.DowConfirmation) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.MarketPhases) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.ReversalEvidence) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.StructureConfluence) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.NominalCycles) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.Rectangle) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.RisingWedge) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.FallingWedge) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.AscendingTriangle) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.DescendingTriangle) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.SymmetricTriangle) + "|", StringComparison.Ordinal) &&
                !line.StartsWith(nameof(IndicatorType.Pennant) + "|", StringComparison.Ordinal))) + "\n";

    // Historical pins predate precisely these additive types; the live report still includes them.
    private static string BeforeDailyAmd(string report) =>
        string.Join("\n", BeforeBoundarySplit(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.DailyAmd) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeFailedSwingZone(string report) =>
        string.Join("\n", BeforeDailyAmd(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.FailedSwingZone) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeCupHandle(string report) =>
        string.Join("\n", BeforeFailedSwingZone(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.CupHandle) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeLiquidityMap(string report) =>
        string.Join("\n", BeforeCupHandle(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.LiquidityMap) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeBoundaryBreakout(string report) =>
        string.Join("\n", BeforeLiquidityMap(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.BoundaryBreakout) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeTripleReversal(string report) =>
        string.Join("\n", BeforeBoundaryBreakout(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.TripleReversal) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeSpreadVolume(string report) =>
        string.Join("\n", BeforeTripleReversal(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.SpreadVolume) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeRangeImpulse(string report) =>
        string.Join("\n", BeforeSpreadVolume(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.RangeImpulse) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeGannMap(string report) =>
        string.Join("\n", BeforeRangeImpulse(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.GannMap) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeFibonacciMap(string report) =>
        string.Join("\n", BeforeGannMap(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.FibonacciMap) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeSwingChannel(string report) =>
        string.Join("\n", BeforeFibonacciMap(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.SwingChannel) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeCalendarReturns(string report) =>
        string.Join("\n", BeforeSwingChannel(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.CalendarReturns) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeCausalHaar(string report) =>
        string.Join("\n", BeforeCalendarReturns(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.CausalHaar) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeResidualChannel(string report) =>
        string.Join("\n", BeforeCausalHaar(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.ResidualChannel) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeBreakoutPersistence(string report) =>
        string.Join("\n", BeforeResidualChannel(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.BreakoutPersistence) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeReturnHistogram(string report) =>
        string.Join("\n", BeforeBreakoutPersistence(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.ReturnHistogram) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeGapRecovery(string report) =>
        string.Join("\n", BeforeReturnHistogram(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.GapRecovery) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeOscillatorConfirmation(string report) =>
        string.Join("\n", BeforeGapRecovery(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.OscillatorConfirmation) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeConfirmedLegs(string report) =>
        string.Join("\n", BeforeOscillatorConfirmation(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.ConfirmedLegs) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeRsiFailureSwing(string report) =>
        string.Join("\n", BeforeConfirmedLegs(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.RsiFailureSwing) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeWilliamsFractal(string report) =>
        string.Join("\n", BeforeRsiFailureSwing(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.WilliamsFractal) + "|", StringComparison.Ordinal))) + "\n";

    private static string BeforeThrustContinuity(string report) =>
        string.Join("\n", BeforeWilliamsFractal(report).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.ThrustContinuity) + "|", StringComparison.Ordinal))) + "\n";

    private static string Fingerprint(string report) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(report)));

    [Fact]
    public void ValuesOfEveryIndicatorTypeAreUnchanged()
    {
        string report = BuildReport();
        string fingerprint = Fingerprint(report);
        _output.WriteLine("FINGERPRINT " + fingerprint);
        _output.WriteLine("LINES " + report.Count(c => c == '\n'));

        const string orderedStructureEvidencePrefix = nameof(IndicatorType.OrderedStructureEvidence) + "|";
        var orderedRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var orderedEvidence = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.OrderedStructureEvidence)!.Calculate(Candles(300));
        Assert.True(orderedEvidence.IsSuccessful, orderedEvidence.ErrorMessage);
        string orderedVal = orderedEvidence.MainValues[^1]?.ToString(CultureInfo.InvariantCulture) ?? NoValueText;
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{orderedStructureEvidencePrefix}{key}|{orderedVal}"), orderedRows.Where(row => row.StartsWith(orderedStructureEvidencePrefix, StringComparison.Ordinal)));
        report = string.Join("\n", orderedRows.Where(row => !row.StartsWith(orderedStructureEvidencePrefix, StringComparison.Ordinal))) + "\n";

        const string reversalContextPrefix = nameof(IndicatorType.ReversalContext) + "|";
        var reversalContextRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var reversalContext = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.ReversalContext)!.Calculate(Candles(300));
        Assert.True(reversalContext.IsSuccessful, reversalContext.ErrorMessage);
        string revSetup = reversalContext.MainValues[^1]?.ToString(CultureInfo.InvariantCulture) ?? NoValueText;
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{reversalContextPrefix}{key}|{revSetup}"), reversalContextRows.Where(row => row.StartsWith(reversalContextPrefix, StringComparison.Ordinal)));
        report = string.Join("\n", reversalContextRows.Where(row => !row.StartsWith(reversalContextPrefix, StringComparison.Ordinal))) + "\n";

        const string spreadEvidencePrefix = nameof(IndicatorType.SpreadVolumeEvidence) + "|";
        var spreadEvidenceRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var spreadEvidence = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.SpreadVolumeEvidence)!.Calculate(Candles(300));
        Assert.False(spreadEvidence.IsSuccessful);
        Assert.Empty(spreadEvidence.MainValues);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{spreadEvidencePrefix}{key}|{NoValueText}"), spreadEvidenceRows.Where(row => row.StartsWith(spreadEvidencePrefix, StringComparison.Ordinal)));
        report = string.Join("\n", spreadEvidenceRows.Where(row => !row.StartsWith(spreadEvidencePrefix, StringComparison.Ordinal))) + "\n";

        const string marginalsPrefix = nameof(IndicatorType.CalendarMarginals) + "|";
        var marginalsRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var marginals = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.CalendarMarginals)!.Calculate(Candles(300));
        Assert.False(marginals.IsSuccessful);
        Assert.Empty(marginals.MainValues);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{marginalsPrefix}{key}|{NoValueText}"), marginalsRows.Where(row => row.StartsWith(marginalsPrefix, StringComparison.Ordinal)));
        report = string.Join("\n", marginalsRows.Where(row => !row.StartsWith(marginalsPrefix, StringComparison.Ordinal))) + "\n";

        const string amdRangePrefix = nameof(IndicatorType.DailyAmdRange) + "|";
        var amdRangeRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var amdRange = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.DailyAmdRange)!.Calculate(Candles(300));
        Assert.False(amdRange.IsSuccessful);
        Assert.Empty(amdRange.MainValues);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{amdRangePrefix}{key}|{NoValueText}"), amdRangeRows.Where(row => row.StartsWith(amdRangePrefix, StringComparison.Ordinal)));
        report = string.Join("\n", amdRangeRows.Where(row => !row.StartsWith(amdRangePrefix, StringComparison.Ordinal))) + "\n";

        const string retestPrefix = nameof(IndicatorType.SwingRetestLevels) + "|";
        var retestRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var swingRetest = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.SwingRetestLevels)!.Calculate(Candles(300));
        Assert.True(swingRetest.IsSuccessful, swingRetest.ErrorMessage);
        string retestMain = swingRetest.MainValues[^1]?.ToString(CultureInfo.InvariantCulture) ?? NoValueText;
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{retestPrefix}{key}|{retestMain}"), retestRows.Where(row => row.StartsWith(retestPrefix, StringComparison.Ordinal)));
        report = string.Join("\n", retestRows.Where(row => !row.StartsWith(retestPrefix, StringComparison.Ordinal))) + "\n";

        const string transitionPrefix = nameof(IndicatorType.MarketPhaseTransitions) + "|";
        var transitionRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{transitionPrefix}{key}|0"), transitionRows.Where(row => row.StartsWith(transitionPrefix, StringComparison.Ordinal)));
        report = string.Join("\n", transitionRows.Where(row => !row.StartsWith(transitionPrefix, StringComparison.Ordinal))) + "\n";
        Assert.Equal(1690, report.Count(c => c == '\n'));
        const string projectionPrefix = nameof(IndicatorType.IchimokuProjections) + "|";
        var projectionRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{projectionPrefix}{key}|{NoValueText}"), projectionRows.Where(line => line.StartsWith(projectionPrefix, StringComparison.Ordinal)));
        report = string.Join("\n", projectionRows.Where(line => !line.StartsWith(projectionPrefix, StringComparison.Ordinal))) + "\n";
        Assert.Equal(1685, report.Count(c => c == '\n'));
        const string dowPrefix = nameof(IndicatorType.DowConfirmation) + "|";
        var dowRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var candles = Candles(300).Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        var dowPivots = CausalZigZag.Extract(new PatternSeriesContext(candles, candles.Length),
            new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent, CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars));
        var highs = dowPivots.Where(p => p.IsHigh).TakeLast(2).ToArray();
        var lows = dowPivots.Where(p => !p.IsHigh).TakeLast(2).ToArray();
        Assert.True(highs[1].Price < highs[0].Price && lows[1].Price < lows[0].Price);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{dowPrefix}{key}|-1"), dowRows.Where(line => line.StartsWith(dowPrefix, StringComparison.Ordinal)));
        report = string.Join("\n", dowRows.Where(line => !line.StartsWith(dowPrefix, StringComparison.Ordinal))) + "\n";
        Assert.Equal(1680, report.Count(c => c == '\n'));
        string phasePrefix = nameof(IndicatorType.MarketPhases) + "|";
        var phaseRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        // Without a strict close breakout the phase must stay unknown, including on a narrow range.
        var fixture = Candles(300);
        for (int t = 20; t < fixture.Count; t++)
        {
            var prior = fixture.Skip(t - 20).Take(20).ToArray();
            Assert.InRange(fixture[t].Close, prior.Min(c => c.Low), prior.Max(c => c.High));
        }
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{phasePrefix}{key}|0"), phaseRows.Where(line => line.StartsWith(phasePrefix, StringComparison.Ordinal)));
        report = string.Join("\n", phaseRows.Where(line => !line.StartsWith(phasePrefix, StringComparison.Ordinal))) + "\n";
        Assert.Equal(1675, report.Count(c => c == '\n'));
        string reversalPrefix = nameof(IndicatorType.ReversalEvidence) + "|";
        var reversalRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var candle = Candles(300)[^1];
        decimal lowerWick = (Math.Min(candle.Open, candle.Close) - candle.Low) / (candle.High - candle.Low);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{reversalPrefix}{key}|{lowerWick.ToString(CultureInfo.InvariantCulture)}"),
            reversalRows.Where(line => line.StartsWith(reversalPrefix, StringComparison.Ordinal)));
        report = string.Join("\n", reversalRows.Where(line => !line.StartsWith(reversalPrefix, StringComparison.Ordinal))) + "\n";
        Assert.Equal(1670, report.Count(c => c == '\n'));
        string confluencePrefix = nameof(IndicatorType.StructureConfluence) + "|";
        var currentRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var confluence = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.StructureConfluence)!.Calculate(Candles(300));
        Assert.True(confluence.IsSuccessful, confluence.ErrorMessage);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{confluencePrefix}{key}|{confluence.MainValues[^1]?.ToString(CultureInfo.InvariantCulture) ?? NoValueText}"),
            currentRows.Where(s => s.StartsWith(confluencePrefix, StringComparison.Ordinal)));
        report = string.Join("\n", currentRows.Where(s => !s.StartsWith(confluencePrefix, StringComparison.Ordinal))) + "\n";
        Assert.Equal(1665, report.Count(c => c == '\n'));
        var rows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string prefix = nameof(IndicatorType.NominalCycles) + "|";
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(key => $"{prefix}{key}|{NoValueText}"), rows.Where(s => s.StartsWith(prefix, StringComparison.Ordinal)));
        report = string.Join("\n", rows.Where(s => !s.StartsWith(prefix, StringComparison.Ordinal))) + "\n";
        string beforeRecovery = string.Join("\n", report.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !line.StartsWith(nameof(IndicatorType.CupHandle) + "|", StringComparison.Ordinal)
                && !line.StartsWith(nameof(IndicatorType.FailedSwingZone) + "|", StringComparison.Ordinal)
                && !line.StartsWith(nameof(IndicatorType.DailyAmd) + "|", StringComparison.Ordinal))) + "\n";
        Assert.Equal(1645, beforeRecovery.Count(c => c == '\n'));
        Assert.Equal(1660, report.Count(c => c == '\n'));
        string beforeBoundarySplit = BeforeBoundarySplit(report);
        Assert.Equal(1625, beforeBoundarySplit.Count(c => c == '\n'));
        foreach (IndicatorType splitType in StockAnalyzer.Core.Models.Indicators.Ohlcv.CoreBoundaryPatternIndicatorBase.AllTypes)
        {
            var splitInd = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(splitType)!.Calculate(Candles(300));
            Assert.True(splitInd.IsSuccessful, splitInd.ErrorMessage);
            string splitVal = splitInd.MainValues[^1]?.ToString(CultureInfo.InvariantCulture) ?? NoValueText;
            Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
                .Select(v => $"{splitType}|{v}|{splitVal}"),
                report.Split('\n').Where(row => row.StartsWith(splitType + "|", StringComparison.Ordinal)));
        }
        string beforeDailyAmd = BeforeDailyAmd(report);
        Assert.Equal(1620, beforeDailyAmd.Count(c => c == '\n'));
        var amd = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.DailyAmd)!.Calculate(Candles(300));
        Assert.False(amd.IsSuccessful);
        Assert.Empty(amd.MainValues);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(v => $"{nameof(IndicatorType.DailyAmd)}|{v}|{NoValueText}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.DailyAmd) + "|", StringComparison.Ordinal)));
        string beforeFailedSwingZone = BeforeFailedSwingZone(report);
        Assert.Equal(1615, beforeFailedSwingZone.Count(c => c == '\n'));
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(v => $"{nameof(IndicatorType.FailedSwingZone)}|{v}|{NoValueText}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.FailedSwingZone) + "|", StringComparison.Ordinal)));
        string old67 = BeforeCupHandle(report);
        Assert.Equal(1610, old67.Count(c => c == '\n'));
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(v => $"{nameof(IndicatorType.CupHandle)}|{v}|{NoValueText}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.CupHandle) + "|", StringComparison.Ordinal)));
        string old = BeforeLiquidityMap(report);
        Assert.Equal(1605, old.Count(c => c == '\n'));
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(v => $"{nameof(IndicatorType.LiquidityMap)}|{v}|{NoValueText}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.LiquidityMap) + "|", StringComparison.Ordinal)));
        // Final pivots: highs 112.66 -> 112.64, lows 89 -> 89. Both rails are flat within 1%.
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(v => $"{nameof(IndicatorType.BoundaryBreakout)}|{v}|1"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.BoundaryBreakout) + "|", StringComparison.Ordinal)));
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            // Final close 111.61 stays below the confirmed bottom neckline 112.66.
            .Select(v => $"{nameof(IndicatorType.TripleReversal)}|{v}|0"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.TripleReversal) + "|", StringComparison.Ordinal)));
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(v => $"{nameof(IndicatorType.SpreadVolume)}|{v}|{NoValueText}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.SpreadVolume) + "|", StringComparison.Ordinal)));
        Assert.Equal("3EF198F42597BBB45BAFD0662E6A8F103CB81758CBA97E01667F55BE3092A6B0", Fingerprint(BeforeFibonacciMap(report)));
        Assert.Equal("9E2818C9B2E3CCBEC0BDA63C56015F98A9EA09219B64AF396D494BE007A5B5A9", Fingerprint(BeforeSwingChannel(report)));
        var swingChannel = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.SwingChannel)!.Calculate(Candles(300));
        Assert.True(swingChannel.IsSuccessful, swingChannel.ErrorMessage);
        string swingValue = swingChannel.MainValues[^1]?.ToString(CultureInfo.InvariantCulture) ?? NoValueText;
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(v => $"{nameof(IndicatorType.SwingChannel)}|{v}|{swingValue}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.SwingChannel) + "|", StringComparison.Ordinal)));

        Assert.Equal("B189C7CAE06A9E0B437C6CB0ABF05C791577F0BFF06436F4F7E71B3205EED4C1", Fingerprint(BeforeCalendarReturns(report)));
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(v => $"{nameof(IndicatorType.CalendarReturns)}|{v}|{NoValueText}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.CalendarReturns) + "|", StringComparison.Ordinal)));

        Assert.Equal("241CD2DD467608C638637584EFABDD9431348F7898A851172E08DDB37D66D03E", Fingerprint(BeforeCausalHaar(report)));
        var haarBars = Candles(300);
        decimal NewestHalf(int offset) => (haarBars[haarBars.Count - offset - 1].Close + haarBars[haarBars.Count - offset - 2].Close) / 2m;
        string haarValue = ((NewestHalf(0) + NewestHalf(2)) / 2m).ToString(CultureInfo.InvariantCulture);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(v => $"{nameof(IndicatorType.CausalHaar)}|{v}|{haarValue}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.CausalHaar) + "|", StringComparison.Ordinal)));

        // P14 (2026-12-24): old 1555 rows are byte-identical; only the fixed 20-close fit was added.
        Assert.Equal("EC031A0D3F462AB9D9FC8FC78661890A6554A4B24BD602BC5F636BD489418066", Fingerprint(BeforeResidualChannel(report)));
        var channel = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.ResidualChannel)!.Calculate(Candles(300));
        Assert.True(channel.IsSuccessful, channel.ErrorMessage);
        string fitValue = channel.MainValues[^1]!.Value.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(v => $"{nameof(IndicatorType.ResidualChannel)}|{v}|{fitValue}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.ResidualChannel) + "|", StringComparison.Ordinal)));

        // The five new proofless occurrences must not produce a value; all prior rows keep the full P15 pin.
        Assert.Equal("A19BDDE0FC3102054A9A7E433809213F3C3102D661F7AE4889B8C6713011B18C", Fingerprint(BeforeBreakoutPersistence(report)));
        var breakout = report.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(nameof(IndicatorType.BreakoutPersistence) + "|", StringComparison.Ordinal));
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.BreakoutPersistence)}|{name}|{NoValueText}"), breakout);

        // P15 adds only five rows. Every pre-existing row (including P10) keeps the exact pin.
        Assert.Equal("2A2EB00F18C6D7226316E50B3987A0AD1D93AFA788F950FF57D561BAFDDACE95", Fingerprint(BeforeReturnHistogram(report)));
        var histogram = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(IndicatorType.ReturnHistogram)!.Calculate(Candles(300));
        Assert.True(histogram.IsSuccessful, histogram.ErrorMessage);
        Assert.NotNull(histogram.MainValues[^1]);
        string histogramValue = histogram.MainValues[^1]!.Value.ToString(CultureInfo.InvariantCulture);
        var histogramRows = report.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(nameof(IndicatorType.ReturnHistogram) + "|", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.ReturnHistogram)}|{name}|{histogramValue}"), histogramRows);
        _output.WriteLine("P15 standalone Count=" + histogramValue);

        // The full text of every older row continues to match the original, unmodified SHA.
        Assert.Equal("FDC1F9EB0204FB91072D948853179D33D22AC9DAEE3D48D89C6A256B3FBF82B9", Fingerprint(BeforeGapRecovery(report)));
        var gap = report.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(nameof(IndicatorType.GapRecovery) + "|", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.GapRecovery)}|{name}|{NoValueText}"), gap); // A direct history without verified D1 cannot return a value.
        Assert.Equal("27AC162626812AE9EA6BD48276720177B16AC8466B39CA0A349779199151A29C", Fingerprint(BeforeOscillatorConfirmation(report)));
        Assert.Equal("1958BE419B02F220B0B93A6C0CE39C8315CEBE77481A11B40DB0BE6EF6C24EF8", Fingerprint(BeforeConfirmedLegs(report)));
        Assert.Equal("2171A8B885FD8C1EA45E6BB9A65B4EA22DEDE50C65201F8E59F72844E4F6D2F1", Fingerprint(BeforeRsiFailureSwing(report)));
        Assert.Equal("BC8D2FA5EEDF72B2BD9388D49C9A6EFA3A775ED63324DA307F652F43A3EAFD66", Fingerprint(BeforeWilliamsFractal(report)));
        Assert.Equal(PinnedFingerprint, Fingerprint(BeforeThrustContinuity(report)));
        var added = report.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(nameof(IndicatorType.ThrustContinuity) + "|", StringComparison.Ordinal)).ToArray();
        var bars = Candles(300);
        int run = 0;
        for (int i = bars.Count - 1; i > 0 && bars[i].Close > bars[i - 1].High; i--) run++;
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.ThrustContinuity)}|{name}|{run}"), added);

        int center = bars.Count - 3;
        bool hi = true, lo = true;
        for (int j = center - 2; j <= center + 2; j++)
        {
            if (j == center) continue;
            hi &= bars[center].High > bars[j].High;
            lo &= bars[center].Low < bars[j].Low;
        }
        var fractal = report.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(nameof(IndicatorType.WilliamsFractal) + "|", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.WilliamsFractal)}|{name}|{(hi || lo ? 1 : 0)}"), fractal);

        // At the final bar the captured RSI is rising from 31.446462 to 68.378804
        // without a qualifying top-break or bottom-break. The fixed period is not an input knob.
        var swing = report.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(nameof(IndicatorType.RsiFailureSwing) + "|", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.RsiFailureSwing)}|{name}|0"), swing);

        var source = bars.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();
        var pivots = StockAnalyzer.Core.Services.Analysis.PatternEngines.CausalZigZag.Extract(
            new StockAnalyzer.Core.Services.Analysis.PatternEngines.PatternSeriesContext(source, source.Length),
            new StockAnalyzer.Core.Services.Analysis.PatternEngines.CausalZigZagOptions(5m, 0m, 0));
        var previous = pivots.Where(p => p.ConfirmedAtIndex < source.Length - 1).TakeLast(2).ToArray();
        decimal slope = (previous[1].Price - previous[0].Price) / (previous[1].Index - previous[0].Index);
        var priorRange = source.Skip(source.Length - 21).Take(20).ToArray();
        decimal midpoint = (priorRange.Max(c => c.High) + priorRange.Min(c => c.Low)) / 2m;
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.RangeImpulse)}|{name}|{midpoint.ToString(CultureInfo.InvariantCulture)}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.RangeImpulse) + "|", StringComparison.Ordinal)));
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.GannMap)}|{name}|{NoValueText}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.GannMap) + "|", StringComparison.Ordinal)));
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.FibonacciMap)}|{name}|{NoValueText}"),
            report.Split('\n').Where(row => row.StartsWith(nameof(IndicatorType.FibonacciMap) + "|", StringComparison.Ordinal)));
        string expected = pivots[^1].ConfirmedAtIndex == source.Length - 1
            ? pivots[^1].Price.ToString(CultureInfo.InvariantCulture) : NoValueText;
        var legs = report.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(nameof(IndicatorType.ConfirmedLegs) + "|", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.ConfirmedLegs)}|{name}|{expected}"), legs);

        // The same actual owner confirms no new pivot on the final bar:
        // convergence is missing (not zero) regardless of RSI or its parameters.
        Assert.NotEqual(source.Length - 1, pivots[^1].ConfirmedAtIndex);
        var oscillator = report.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(nameof(IndicatorType.OscillatorConfirmation) + "|", StringComparison.Ordinal)).ToArray();
        Assert.Equal(new[] { "period7", "none", "period7+unknown", "json9", "none-again" }
            .Select(name => $"{nameof(IndicatorType.OscillatorConfirmation)}|{name}|{NoValueText}"), oscillator);
    }

    [Fact]
    public void ValuesOfTheTypesBeforePlanThreeAreUnchanged()
    {
        // Without the seven plan-03 types, the two plan-04 types, MansfieldRS, MarketBreadth, HarRv, Bocpd, GrangerCausality, and JohansenCointegration, and with the three former placeholders as they were: the pin before plan 03.
        Assert.Equal(FingerprintBeforePlanThree, HashWithoutNewTypes(PlanThreeTypes, PlanFourNewTypes, PlanNineTypes, PlanTenTypes, TimeSeriesPlanTwoTypes, TimeSeriesPlanFourTypes, TimeSeriesPlanFiveTypes, StatisticalPlanR3Types, StatisticalPlanR4Types, StatisticalPlanR5Types, StatisticalPlanR6Types, StatisticalPlanR7Types));
    }

    [Fact]
    public void ValuesOfTheTypesBeforePlanFourAreUnchanged_ThePlanThreeTypesIncluded()
    {
        // Without the two plan-04 types, MansfieldRS, MarketBreadth, HarRv, Bocpd, GrangerCausality, and JohansenCointegration (the seven plan-03 types stay in the check) and with the three former placeholders put back to null:
        // the pin at plan 03 completion. Anything else that moved while plan 04, plan 09, plan 10, TimeSeries Plan 02, TimeSeries Plan 04, or TimeSeries Plan 05 was built makes this fail.
        Assert.Equal(FingerprintBeforePlanFour, HashWithoutNewTypes(PlanFourNewTypes, PlanNineTypes, PlanTenTypes, TimeSeriesPlanTwoTypes, TimeSeriesPlanFourTypes, TimeSeriesPlanFiveTypes, StatisticalPlanR3Types, StatisticalPlanR4Types, StatisticalPlanR5Types, StatisticalPlanR6Types, StatisticalPlanR7Types));
    }

    [Fact]
    public void ValuesOfTheTypesBeforePlanNineAreUnchanged()
    {
        // MansfieldRS, MarketBreadth, HarRv, Bocpd, GrangerCausality, and JohansenCointegration are removed (all plan-03 and plan-04 types stay as implemented): the pin at plan 04 completion.
        Assert.Equal(FingerprintBeforePlanNine, HashWithoutRemovedTypes(resetFormerPlaceholders: false, PlanNineTypes, PlanTenTypes, TimeSeriesPlanTwoTypes, TimeSeriesPlanFourTypes, TimeSeriesPlanFiveTypes, StatisticalPlanR3Types, StatisticalPlanR4Types, StatisticalPlanR5Types, StatisticalPlanR6Types, StatisticalPlanR7Types));
    }

    [Fact]
    public void ValuesOfTheTypesBeforePlanTenAreUnchanged()
    {
        // MarketBreadth, HarRv, Bocpd, GrangerCausality, and JohansenCointegration are removed (all plan-03, plan-04, and plan-09 types stay as implemented): the pin at plan 09 completion.
        Assert.Equal(FingerprintBeforePlanTen, HashWithoutRemovedTypes(resetFormerPlaceholders: false, PlanTenTypes, TimeSeriesPlanTwoTypes, TimeSeriesPlanFourTypes, TimeSeriesPlanFiveTypes, StatisticalPlanR3Types, StatisticalPlanR4Types, StatisticalPlanR5Types, StatisticalPlanR6Types, StatisticalPlanR7Types));
    }

    [Fact]
    public void ValuesOfTheTypesBeforeTimeSeriesPlanTwoAreUnchanged()
    {
        // HarRv, Bocpd, GrangerCausality, and JohansenCointegration are removed: returns the prior whole-report pin before HarRv identically.
        Assert.Equal(FingerprintBeforeTimeSeriesPlanTwo, HashWithoutRemovedTypes(resetFormerPlaceholders: false, TimeSeriesPlanTwoTypes, TimeSeriesPlanFourTypes, TimeSeriesPlanFiveTypes, StatisticalPlanR3Types, StatisticalPlanR4Types, StatisticalPlanR5Types, StatisticalPlanR6Types, StatisticalPlanR7Types));
    }

    [Fact]
    public void ValuesOfTheTypesBeforeTimeSeriesPlanFourAreUnchanged()
    {
        // Bocpd, GrangerCausality, and JohansenCointegration are removed: returns the prior whole-report pin identically.
        string actual = HashWithoutRemovedTypes(resetFormerPlaceholders: false, TimeSeriesPlanFourTypes, TimeSeriesPlanFiveTypes, StatisticalPlanR3Types, StatisticalPlanR4Types, StatisticalPlanR5Types, StatisticalPlanR6Types, StatisticalPlanR7Types);
        _output.WriteLine("FINGERPRINT_BEFORE_TS_PLAN4 " + actual);
        Assert.Equal(FingerprintBeforeTimeSeriesPlanFour, actual);
    }

    [Fact]
    public void ValuesOfTheTypesBeforeTimeSeriesPlanFiveAreUnchanged()
    {
        // Only GrangerCausality and JohansenCointegration are removed: returns the prior whole-report pin identically.
        string actual = HashWithoutRemovedTypes(resetFormerPlaceholders: false, TimeSeriesPlanFiveTypes, StatisticalPlanR3Types, StatisticalPlanR4Types, StatisticalPlanR5Types, StatisticalPlanR6Types, StatisticalPlanR7Types);
        _output.WriteLine("FINGERPRINT_BEFORE_TS_PLAN5 " + actual);
        Assert.Equal(FingerprintBeforeTimeSeriesPlanFive, actual);
    }

    [Fact]
    public void MansfieldRSWithoutComparisonSymbol_MatchesStandaloneNullOnAllVariants()
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();
        var nine = JsonDocument.Parse("9").RootElement;
        var variants = new[]
        {
            new Dictionary<string, object> { ["Period"] = 7 },
            new Dictionary<string, object>(),
            new Dictionary<string, object> { ["Period"] = 7, ["NoSuchKey"] = 1 },
            new Dictionary<string, object> { ["Period"] = nine },
            new Dictionary<string, object>(),
        };

        foreach (var parameters in variants)
        {
            decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.MansfieldRS, Parameters = parameters }, candles);
            decimal? standalone = new StockAnalyzer.Core.Models.Indicators.Statistics.CoreMansfieldRSIndicator().Calculate(candles).MainValues[^1];
            Assert.Null(screener);
            Assert.Equal(standalone, screener);
        }
    }

    // Plan 04 re-pin condition 2: every value of a plan-04 line equals a standalone calculation of the same indicator. A Period outside the range of the indicator's parameter
    // object makes its Configure throw; the screener then keeps the defaults (ScreenerValueExtractor, "best effort parameter configuration fallback"), so the standalone
    // calculation uses the default Period in that case.
    private static int PeriodOrDefault(int? period, int min, int max, int defaultPeriod) => period.HasValue && period.Value >= min && period.Value <= max ? period.Value : defaultPeriod;

    private static decimal? StandaloneLastValue(IndicatorType type, int? period, IReadOnlyList<CoreCandleData> candles) => type switch
    {
        IndicatorType.ParkinsonVolatility => new StockAnalyzer.Core.Models.Indicators.Volatility.CoreParkinsonVolatilityIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.RangeVolatilityMinPeriod, IndicatorDefaultConstants.RangeVolatilityMaxPeriod, IndicatorDefaultConstants.RangeVolatilityDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        IndicatorType.RogersSatchellVolatility => new StockAnalyzer.Core.Models.Indicators.Volatility.CoreRogersSatchellVolatilityIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.RangeVolatilityMinPeriod, IndicatorDefaultConstants.RangeVolatilityMaxPeriod, IndicatorDefaultConstants.RangeVolatilityDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        IndicatorType.Garch11 => new StockAnalyzer.Core.Models.Indicators.Advanced.CoreGarch11Indicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.Garch11MinPeriod, IndicatorDefaultConstants.Garch11MaxPeriod, IndicatorDefaultConstants.Garch11DefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        IndicatorType.HurstExponent => new StockAnalyzer.Core.Models.Indicators.Advanced.CoreHurstExponentIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.HurstMinPeriod, IndicatorDefaultConstants.HurstMaxPeriod, IndicatorDefaultConstants.HurstDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        IndicatorType.Entropy => new StockAnalyzer.Core.Models.Indicators.Advanced.CoreEntropyIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.EntropyMinPeriod, IndicatorDefaultConstants.EntropyMaxPeriod, IndicatorDefaultConstants.EntropyDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    [Theory]
    [InlineData(IndicatorType.ParkinsonVolatility)]
    [InlineData(IndicatorType.RogersSatchellVolatility)]
    [InlineData(IndicatorType.Garch11)]
    [InlineData(IndicatorType.HurstExponent)]
    [InlineData(IndicatorType.Entropy)]
    public void ThePlanFourTypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod(IndicatorType type)
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        foreach (int? period in new int?[] { null, 7, 9 })
        {
            var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
            decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = parameters }, candles);

            decimal? standalone = StandaloneLastValue(type, period, candles);

            Assert.NotNull(standalone);
            Assert.Equal(standalone, screener);
        }
    }

    [Theory]
    [InlineData(IndicatorType.BandWidth, 7)]
    [InlineData(IndicatorType.BandWidth, 9)]
    [InlineData(IndicatorType.BollingerBandsRatio, 7)]
    [InlineData(IndicatorType.BollingerBandsRatio, 9)]
    [InlineData(IndicatorType.VaR, 7)]
    [InlineData(IndicatorType.VaR, 9)]
    public void ExplicitPeriod_ReachesBandWidthBollingerBandsRatioAndVaR_LikeAStandaloneCalculation(IndicatorType type, int period)
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();
        var config = new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = new Dictionary<string, object> { ["Period"] = period } };

        decimal? screener = extractor.ExtractValueNullable(config, candles);

        decimal? standalone = type switch
        {
            IndicatorType.BandWidth => new StockAnalyzer.Core.Models.Indicators.Oscillators.CoreBandWidthIndicator { Period = period }.Calculate(candles).MainValues[^1],
            IndicatorType.BollingerBandsRatio => new StockAnalyzer.Core.Models.Indicators.Oscillators.CoreBollingerBandsRatioIndicator { Period = period }.Calculate(candles).MainValues[^1],
            _ => new StockAnalyzer.Core.Models.Indicators.Volatility.CoreVarIndicator { Period = period }.Calculate(candles).MainValues[^1],
        };

        Assert.NotNull(standalone);
        Assert.Equal(standalone, screener);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(9)]
    public void ExplicitPeriod_ReachesGarmanKlass_LikeAStandaloneCalculation(int period)
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();
        var config = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.GarmanKlassVolatility, Parameters = new Dictionary<string, object> { ["Period"] = period } };

        decimal? screener = extractor.ExtractValueNullable(config, candles);
        decimal? standalone = new StockAnalyzer.Core.Models.Indicators.Volatility.CoreGarmanKlassVolatilityIndicator { Period = period }.Calculate(candles).MainValues[^1];
        decimal? oneBar = new StockAnalyzer.Core.Models.Indicators.Volatility.CoreGarmanKlassVolatilityIndicator().Calculate(candles).MainValues[^1];

        Assert.NotNull(standalone);
        Assert.Equal(standalone, screener);
        Assert.NotEqual(oneBar, screener);

        // Without a Period the screener still gives the one-bar value.
        Assert.Equal(oneBar, extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.GarmanKlassVolatility, Parameters = new Dictionary<string, object>() }, candles));
    }

    [Fact]
    public void ValuesOfTheTypesBeforeStatisticalPlanAreUnchanged()
    {
        // SkewnessKurtosis, JarqueBera and LjungBoxQ (and the later R4 types) are removed and NOTHING else is put back (the eleventh re-pin's SSAAnomaly values are current): returns the prior whole-report pin identically.
        var removed = StatisticalPlanR3Types.Concat(StatisticalPlanR4Types).Concat(StatisticalPlanR5Types).Concat(StatisticalPlanR6Types).Concat(StatisticalPlanR7Types).ToHashSet();
        string actual = Fingerprint(string.Join("\n", BuildReportBeforeBlockChartOverlays().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !removed.Contains(line.Split('|')[0]))) + "\n");
        _output.WriteLine("FINGERPRINT_BEFORE_STATISTICAL_PLAN " + actual);
        Assert.Equal(FingerprintBeforeStatisticalPlan, actual);
    }

    private static decimal? StatisticalPlanStandaloneLastValue(IndicatorType type, int? period, IReadOnlyList<CoreCandleData> candles) => type switch
    {
        IndicatorType.SkewnessKurtosis => new StockAnalyzer.Core.Models.Indicators.Advanced.CoreSkewnessKurtosisIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.SkewnessKurtosisMinPeriod, IndicatorDefaultConstants.SkewnessKurtosisMaxPeriod, IndicatorDefaultConstants.SkewnessKurtosisDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        IndicatorType.JarqueBera => new StockAnalyzer.Core.Models.Indicators.Advanced.CoreJarqueBeraIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.JarqueBeraMinPeriod, IndicatorDefaultConstants.JarqueBeraMaxPeriod, IndicatorDefaultConstants.JarqueBeraDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        IndicatorType.LjungBoxQ => new StockAnalyzer.Core.Models.Indicators.Advanced.CoreLjungBoxQIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.LjungBoxMinPeriod, IndicatorDefaultConstants.LjungBoxMaxPeriod, IndicatorDefaultConstants.LjungBoxDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    [Theory]
    [InlineData(IndicatorType.SkewnessKurtosis)]
    [InlineData(IndicatorType.JarqueBera)]
    [InlineData(IndicatorType.LjungBoxQ)]
    public void TheStatisticalPlanTypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod(IndicatorType type)
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        // Period 7 and 9 are below the minimum Period of all three indicators: their Configure throws, the screener keeps the defaults (see PeriodOrDefault).
        // Period 25 is inside the range of all three and must reach the indicator.
        foreach (int? period in new int?[] { null, 7, 9, 25 })
        {
            var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
            decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = parameters }, candles);

            decimal? standalone = StatisticalPlanStandaloneLastValue(type, period, candles);

            Assert.NotNull(standalone);
            Assert.Equal(standalone, screener);
        }
    }

    [Fact]
    public void ValuesOfTheTypesBeforeStatisticalPlanR4AreUnchanged()
    {
        // DownsideDeviation and BipowerVariation (and the later R5 type) are removed and NOTHING else is put back: returns the R3 whole-report pin identically.
        var removed = StatisticalPlanR4Types.Concat(StatisticalPlanR5Types).Concat(StatisticalPlanR6Types).Concat(StatisticalPlanR7Types).ToHashSet();
        string actual = Fingerprint(string.Join("\n", BuildReportBeforeBlockChartOverlays().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !removed.Contains(line.Split('|')[0]))) + "\n");
        _output.WriteLine("FINGERPRINT_BEFORE_STATISTICAL_PLAN_R4 " + actual);
        Assert.Equal(FingerprintBeforeStatisticalPlanR4, actual);
    }

    private static decimal? StatisticalPlanR4StandaloneLastValue(IndicatorType type, int? period, IReadOnlyList<CoreCandleData> candles) => type switch
    {
        IndicatorType.DownsideDeviation => new StockAnalyzer.Core.Models.Indicators.Volatility.CoreDownsideDeviationIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.DownsideDeviationMinPeriod, IndicatorDefaultConstants.DownsideDeviationMaxPeriod, IndicatorDefaultConstants.DownsideDeviationDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        IndicatorType.BipowerVariation => new StockAnalyzer.Core.Models.Indicators.Volatility.CoreBipowerVariationIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.BipowerVariationMinPeriod, IndicatorDefaultConstants.BipowerVariationMaxPeriod, IndicatorDefaultConstants.BipowerVariationDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    [Theory]
    [InlineData(IndicatorType.DownsideDeviation)]
    [InlineData(IndicatorType.BipowerVariation)]
    public void TheStatisticalPlanR4TypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod(IndicatorType type)
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        // Period 7, 9 and 25 are all inside the range 5..250 of both indicators and must reach the indicator.
        foreach (int? period in new int?[] { null, 7, 9, 25 })
        {
            var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
            decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = parameters }, candles);

            decimal? standalone = StatisticalPlanR4StandaloneLastValue(type, period, candles);

            Assert.NotNull(standalone);
            Assert.Equal(standalone, screener);
        }
    }

    [Fact]
    public void ValuesOfTheTypesBeforeStatisticalPlanR5AreUnchanged()
    {
        // ADFStationarity (and the later R6 type) is removed and NOTHING else is put back: returns the R4 whole-report pin identically.
        var removed = StatisticalPlanR5Types.Concat(StatisticalPlanR6Types).Concat(StatisticalPlanR7Types).ToHashSet();
        string actual = Fingerprint(string.Join("\n", BuildReportBeforeBlockChartOverlays().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !removed.Contains(line.Split('|')[0]))) + "\n");
        _output.WriteLine("FINGERPRINT_BEFORE_STATISTICAL_PLAN_R5 " + actual);
        Assert.Equal(FingerprintBeforeStatisticalPlanR5, actual);
    }

    [Fact]
    public void TheStatisticalPlanR5TypeGivesTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod()
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        // Period 7 and 9 are below the minimum Period 20: Configure throws and the screener keeps the defaults (see PeriodOrDefault). Period 25 is inside the range and must reach the indicator.
        foreach (int? period in new int?[] { null, 7, 9, 25 })
        {
            var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
            decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.ADFStationarity, Parameters = parameters }, candles);

            decimal? standalone = new StockAnalyzer.Core.Models.Indicators.Advanced.CoreAdfStationarityIndicator
            {
                Period = PeriodOrDefault(period, IndicatorDefaultConstants.AdfStationarityMinPeriod, IndicatorDefaultConstants.AdfStationarityMaxPeriod, IndicatorDefaultConstants.AdfStationarityDefaultPeriod)
            }.Calculate(candles).MainValues[^1];

            Assert.NotNull(standalone);
            Assert.Equal(standalone, screener);
        }
    }

    [Fact]
    public void ValuesOfTheTypesBeforeStatisticalPlanR6AreUnchanged()
    {
        // VarianceRatio (and the later R7 types) is removed and NOTHING else is put back: returns the R5 whole-report pin identically.
        var removed = StatisticalPlanR6Types.Concat(StatisticalPlanR7Types).ToHashSet();
        string actual = Fingerprint(string.Join("\n", BuildReportBeforeBlockChartOverlays().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !removed.Contains(line.Split('|')[0]))) + "\n");
        _output.WriteLine("FINGERPRINT_BEFORE_STATISTICAL_PLAN_R6 " + actual);
        Assert.Equal(FingerprintBeforeStatisticalPlanR6, actual);
    }

    [Fact]
    public void TheStatisticalPlanR6TypeGivesTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod()
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        // Period 7 and 9 are below the minimum Period 20: Configure throws and the screener keeps the defaults (see PeriodOrDefault). Period 25 is inside the range and must reach the indicator.
        foreach (int? period in new int?[] { null, 7, 9, 25 })
        {
            var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
            decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.VarianceRatio, Parameters = parameters }, candles);

            decimal? standalone = new StockAnalyzer.Core.Models.Indicators.Advanced.CoreVarianceRatioIndicator
            {
                Period = PeriodOrDefault(period, IndicatorDefaultConstants.VarianceRatioMinPeriod, IndicatorDefaultConstants.VarianceRatioMaxPeriod, IndicatorDefaultConstants.VarianceRatioDefaultPeriod)
            }.Calculate(candles).MainValues[^1];

            Assert.NotNull(standalone);
            Assert.Equal(standalone, screener);
        }
    }

    [Fact]
    public void ValuesOfTheTypesBeforeStatisticalPlanR7AreUnchanged()
    {
        // QuantileBands, TheilSenRegression and CornishFisherVaR are removed and NOTHING else is put back: returns the R6 whole-report pin identically.
        var removed = StatisticalPlanR7Types.ToHashSet();
        string actual = Fingerprint(string.Join("\n", BuildReportBeforeBlockChartOverlays().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !removed.Contains(line.Split('|')[0]))) + "\n");
        _output.WriteLine("FINGERPRINT_BEFORE_STATISTICAL_PLAN_R7 " + actual);
        Assert.Equal(FingerprintBeforeStatisticalPlanR7, actual);
    }

    private static decimal? StatisticalPlanR7StandaloneLastValue(IndicatorType type, int? period, IReadOnlyList<CoreCandleData> candles) => type switch
    {
        IndicatorType.QuantileBands => new StockAnalyzer.Core.Models.Indicators.Trend.CoreQuantileBandsIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.QuantileBandsMinPeriod, IndicatorDefaultConstants.QuantileBandsMaxPeriod, IndicatorDefaultConstants.QuantileBandsDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        IndicatorType.TheilSenRegression => new StockAnalyzer.Core.Models.Indicators.Trend.CoreTheilSenRegressionIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.TheilSenMinPeriod, IndicatorDefaultConstants.TheilSenMaxPeriod, IndicatorDefaultConstants.TheilSenDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        IndicatorType.CornishFisherVaR => new StockAnalyzer.Core.Models.Indicators.Volatility.CoreCornishFisherVarIndicator
        {
            Period = PeriodOrDefault(period, IndicatorDefaultConstants.CornishFisherVarMinPeriod, IndicatorDefaultConstants.CornishFisherVarMaxPeriod, IndicatorDefaultConstants.CornishFisherVarDefaultPeriod)
        }.Calculate(candles).MainValues[^1],
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    [Theory]
    [InlineData(IndicatorType.QuantileBands)]
    [InlineData(IndicatorType.TheilSenRegression)]
    [InlineData(IndicatorType.CornishFisherVaR)]
    public void TheStatisticalPlanR7TypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod(IndicatorType type)
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        // Period 7 and 9 are inside the range of QuantileBands and TheilSenRegression and below the minimum 10 of CornishFisherVaR (the screener keeps its defaults, see PeriodOrDefault);
        // Period 25 is inside the range of all three and must reach the indicator.
        foreach (int? period in new int?[] { null, 7, 9, 25 })
        {
            var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
            decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = parameters }, candles);

            decimal? standalone = StatisticalPlanR7StandaloneLastValue(type, period, candles);

            // The Cornish-Fisher VaR has no value where the expansion is not monotone (plan decision U-7); the other two have one at every bar after the warm-up.
            if (type != IndicatorType.CornishFisherVaR)
            {
                Assert.NotNull(standalone);
            }

            Assert.Equal(standalone, screener);
        }
    }

    /// <summary>The four enum members that block chart overlays turned from unregistered placeholders (a line of "null") into registered indicators (seventeenth re-pin).</summary>
    private static readonly string[] BlockChartOverlayTypeNames = { "Renko", "PointAndFigure", "Kagi", "ThreeLineBreak" };

    private const int VariantsPerType = 5;

    private static string BuildReportBeforeThreeLineBreakSignalDeregistration()
    {
        var lines = BuildReportBeforeChartPatterns().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            string[] parts = line.Split('|');
            return parts[0] == "ThreeLineBreakSignal" ? $"{parts[0]}|{parts[1]}|0" : line;
        });
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>The current report with the lines of the four block chart types put back to what they were before they were registered ("null"), and ThreeLineBreakSignal back to "0"; every other line is the current one.</summary>
    private static string BuildReportBeforeBlockChartOverlays()
    {
        var lines = BuildReportBeforeThreeLineBreakSignalDeregistration().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            string[] parts = line.Split('|');
            return BlockChartOverlayTypeNames.Contains(parts[0]) ? $"{parts[0]}|{parts[1]}|{NoValueText}" : line;
        });
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>
    /// Proof of the eighteenth re-pin: only the lines of ThreeLineBreakSignal moved ("0" to "null", 5 lines) and NOTHING else did.
    /// </summary>
    [Fact]
    public void OnlyTheLinesOfThreeLineBreakSignalMovedSinceTheSeventeenthPin()
    {
        string[] current = BuildReportBeforeChartPatterns().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] before = BuildReportBeforeThreeLineBreakSignalDeregistration().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(before.Length, current.Length);

        var moved = new List<string>();
        for (int i = 0; i < current.Length; i++)
        {
            if (current[i] == before[i]) continue;

            string type = current[i].Split('|')[0];
            Assert.Equal("ThreeLineBreakSignal", type);
            Assert.EndsWith("|0", before[i]);
            Assert.EndsWith($"|{NoValueText}", current[i]);
            moved.Add(current[i]);
        }

        Assert.Equal(VariantsPerType, moved.Count);
        Assert.Equal(FingerprintBeforeThreeLineBreakSignalDeregistration, Fingerprint(string.Join("\n", before) + "\n"));
    }

    /// <summary>
    /// PRECONDITION of the seventeenth re-pin (owner supplement 2, lessons_webai_expansion_20261114_0001 second part): only the lines of Renko, PointAndFigure, Kagi and ThreeLineBreak moved (20 lines,
    /// null to a value) and NOTHING else did. Proof: (1) a line-by-line comparison of the current report with the reconstruction (those four types back to "null") finds differences in no other type;
    /// (2) the reconstruction hashes to the sixteenth pin, so every other line is byte-identical to the report that pin was taken from.
    /// </summary>
    [Fact]
    public void OnlyTheLinesOfTheFourBlockChartTypesMovedSinceTheSixteenthPin()
    {
        string[] current = BuildReportBeforeThreeLineBreakSignalDeregistration().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] before = BuildReportBeforeBlockChartOverlays().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(before.Length, current.Length);

        var moved = new List<string>();
        for (int i = 0; i < current.Length; i++)
        {
            if (current[i] == before[i]) continue;

            string type = current[i].Split('|')[0];
            Assert.True(BlockChartOverlayTypeNames.Contains(type), $"a line of {type} moved: '{before[i]}' -> '{current[i]}'");
            Assert.EndsWith("|null", before[i]);
            Assert.False(current[i].EndsWith("|null", StringComparison.Ordinal), $"the line of {type} stayed null: '{current[i]}'");
            moved.Add(current[i]);
        }

        foreach (string line in moved) _output.WriteLine("MOVED " + line);
        Assert.Equal(BlockChartOverlayTypeNames.Length * VariantsPerType, moved.Count);
        Assert.Equal(FingerprintBeforeBlockChartOverlays, Fingerprint(string.Join("\n", before) + "\n"));
    }

    [Theory]
    [InlineData(IndicatorType.Renko)]
    [InlineData(IndicatorType.PointAndFigure)]
    [InlineData(IndicatorType.Kagi)]
    [InlineData(IndicatorType.ThreeLineBreak)]
    public void TheBlockChartTypesGiveTheValueOfAStandaloneCalculation_WithAndWithoutAPeriod(IndicatorType type)
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        // The overlays have no Period setting: a Period key from the screener is ignored, so every variant gives the value of the default settings (the last bar of the Main series).
        decimal? standalone = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(type, DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == type).ParameterObject)!.Calculate(candles).MainValues[^1];
        Assert.NotNull(standalone);

        foreach (int? period in new int?[] { null, 7, 9, 25 })
        {
            var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
            decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = parameters }, candles);

            Assert.Equal(standalone, screener);
        }
    }

    /// <summary>The eighteenth whole-report pin is reproduced when the lines of the chart pattern flag types are removed.</summary>
    [Fact]
    public void ValuesOfTheTypesBeforeTheChartPatternFlagsAreUnchanged()
    {
        Assert.Equal(FingerprintBeforeChartPatternFlags, Fingerprint(BuildReportBeforeChartPatterns()));
    }

    /// <summary>Proof of the nineteenth re-pin: the report before split moments has exactly the lines of the flag types (5 variants each) more than at the eighteenth pin, and no other line moved.</summary>
    [Fact]
    public void OnlyTheLinesOfTheChartPatternFlagsAreNewSinceTheEighteenthPin()
    {
        string[] current = BuildReportBeforeSplitMoments().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] before = BuildReportBeforeChartPatterns().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var added = current.Where(line => ChartPatternFlagTypes.Contains(line.Split('|')[0])).ToArray();

        Assert.Equal(ChartPatternFlagTypes.Length * VariantsPerType, added.Length);
        Assert.Equal(before.Length + added.Length, current.Length);
        Assert.Equal(before, current.Where(line => !ChartPatternFlagTypes.Contains(line.Split('|')[0])));
    }

    [Fact]
    public void OnlyTheLinesOfTheSplitMomentsAreNewSinceTheTwentiethPin()
    {
        string[] current = BuildReportAtTwentySecondPin().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !DslExpansionTypes.Contains(line.Split('|')[0])).ToArray();
        string[] before = BuildReportBeforeSplitMoments().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var added = current.Where(line => SplitStatisticalMomentTypes.Contains(line.Split('|')[0])).ToArray();

        Assert.Equal(SplitStatisticalMomentTypes.Length * VariantsPerType, added.Length);
        Assert.Equal(before.Length + added.Length, current.Length);
        Assert.Equal(before, current.Where(line => !SplitStatisticalMomentTypes.Contains(line.Split('|')[0])));
    }

    /// <summary>The list of this test is the catalog: every flag type of the catalog is in it and nothing else (a new flag type without a re-pin is caught here).</summary>
    [Fact]
    public void TheFlagTypeListOfThisTestIsTheCatalog()
    {
        Assert.Equal(
            StockAnalyzer.Core.Models.Indicators.PatternFlags.PatternFlagIndicatorCatalog.Rows.Select(r => r.Type.ToString()).OrderBy(n => n, StringComparer.Ordinal),
            ChartPatternFlagTypes.Concat(SmcFlagTypes).Append(nameof(IndicatorType.WilliamsFractal)).Append(nameof(IndicatorType.RsiFailureSwing)).Append(nameof(IndicatorType.SpreadVolume)).Append(nameof(IndicatorType.TripleReversal)).Append(nameof(IndicatorType.CupHandle)).OrderBy(n => n, StringComparer.Ordinal));
    }

    /// <summary>
    /// Re-pin condition 2: the line of every chart pattern flag type equals a standalone calculation (the default parameters). The flags have no Period setting, so a Period key from the
    /// screener is ignored and every variant gives the value of the default settings.
    /// </summary>
    [Fact]
    public void TheChartPatternFlagTypesGiveTheValueOfAStandaloneCalculation_WithAndWithoutAPeriod()
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        foreach (string name in ChartPatternFlagTypes.Concat(SmcFlagTypes))
        {
            IndicatorType type = Enum.Parse<IndicatorType>(name);
            decimal? standalone = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(type, DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == type).ParameterObject)!.Calculate(candles).MainValues[^1];
            Assert.True(standalone is 0m or 1m, $"{name}: the last bar of a flag is 0 or 1, got {standalone}");

            foreach (int? period in new int?[] { null, 7, 9, 25 })
            {
                var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
                decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = parameters }, candles);

                Assert.Equal(standalone, screener);
            }
        }
    }

    [Fact]
    public void ValuesOfTheTypesBeforeSplitMomentsAreUnchanged()
    {
        Assert.Equal(FingerprintBeforeSplitMoments, Fingerprint(BuildReportBeforeSplitMoments()));
    }

    [Fact]
    public void ValuesOfTheTypesBeforeDslExpansionAreUnchanged()
    {
        var removed = DslExpansionTypes.ToHashSet();
        var lines = BuildReportAtTwentySecondPin().Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !removed.Contains(line.Split('|')[0]));
        Assert.Equal(FingerprintBeforeDslExpansion, Fingerprint(string.Join("\n", lines) + "\n"));
    }

    /// <summary>Proof of the twenty-second re-pin: exactly the lines of the DSL expansion types (5 variants each) are new, and no other line moved.</summary>
    [Fact]
    public void OnlyTheLinesOfTheDslExpansionTypesAreNewSinceTheTwentyFirstPin()
    {
        string[] current = BuildReportAtTwentySecondPin().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var added = current.Where(line => DslExpansionTypes.Contains(line.Split('|')[0])).ToArray();
        var rest = current.Where(line => !DslExpansionTypes.Contains(line.Split('|')[0])).ToArray();

        Assert.Equal(DslExpansionTypes.Length * VariantsPerType, added.Length);
        Assert.Equal(current.Length - added.Length, rest.Length);
        Assert.Equal(Fingerprint(string.Join("\n", rest) + "\n"), FingerprintBeforeDslExpansion);
    }

    /// <summary>
    /// Proof of the twenty-third re-pin: only the 5 lines of ChoppinessIndex moved (at the 16th+ significant digit due to double-division + single ToDecimalOrNull narrowing)
    /// and NOTHING else did.
    /// </summary>
    [Fact]
    public void OnlyTheLinesOfChoppinessIndexMovedSinceTheTwentySecondPin()
    {
        string[] current = BuildReportAtTwentyThirdPin().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] before = BuildReportAtTwentySecondPin().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(before.Length, current.Length);

        var moved = new List<string>();
        for (int i = 0; i < current.Length; i++)
        {
            if (current[i] == before[i]) continue;

            string type = current[i].Split('|')[0];
            Assert.Equal("ChoppinessIndex", type);
            moved.Add(current[i]);
        }

        Assert.Equal(VariantsPerType, moved.Count);
        Assert.Equal(FingerprintBeforeChoppinessNarrowing, Fingerprint(string.Join("\n", before) + "\n"));
    }

    /// <summary>
    /// Proof of the twenty-fifth re-pin: only the 2 lines of YangZhangVolatility without a Period moved (default Period 10 -> 20) and NOTHING else did; the 3 variants with a Period are unchanged.
    /// </summary>
    [Fact]
    public void OnlyTheLinesOfYangZhangVolatilityMovedSinceTheTwentyFourthPin()
    {
        string[] current = BuildReportAtTwentyFifthPin().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] before = BuildReportAtTwentyFourthPin().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(before.Length, current.Length);

        var moved = new List<string>();
        for (int i = 0; i < current.Length; i++)
        {
            if (current[i] == before[i]) continue;

            string[] parts = current[i].Split('|');
            Assert.Equal("YangZhangVolatility", parts[0]);
            Assert.Contains(parts[1], new[] { "none", "none-again" });
            moved.Add(current[i]);
        }

        Assert.Equal(TwentyFourthPinYangZhangOldValues.Count, moved.Count);
        Assert.Equal(FingerprintBeforeYangZhangDefaultPeriod, Fingerprint(string.Join("\n", before) + "\n"));
    }

    /// <summary>
    /// Proof of the twenty-sixth re-pin: only the 5 lines of StandardDeviation moved (default divisor N-1 -> N) and NOTHING else did (RviVolatility in particular pins the sample form itself).
    /// </summary>
    [Fact]
    public void OnlyTheLinesOfStandardDeviationMovedSinceTheTwentyFifthPin()
    {
        string[] current = BuildReportAtTwentySixthPin().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] before = BuildReportAtTwentyFifthPin().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(before.Length, current.Length);

        var moved = new List<string>();
        for (int i = 0; i < current.Length; i++)
        {
            if (current[i] == before[i]) continue;

            Assert.Equal("StandardDeviation", current[i].Split('|')[0]);
            moved.Add(current[i]);
        }

        Assert.Equal(TwentyFifthPinStandardDeviationOldValues.Count, moved.Count);
        Assert.Equal(FingerprintBeforeStandardDeviationDefault, Fingerprint(string.Join("\n", before) + "\n"));
    }

    /// <summary>
    /// Proof of the twenty-seventh re-pin: only the 5 MESA lines moved (MesaMath Burg backward-recursion fix) and NOTHING else did.
    /// </summary>
    [Fact]
    public void OnlyTheLinesOfMesaMovedSinceTheTwentySixthPin()
    {
        string[] current = BeforeThrustContinuity(BuildReport()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] before = BuildReportAtTwentySixthPin().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(before.Length, current.Length);

        var moved = new List<string>();
        for (int i = 0; i < current.Length; i++)
        {
            if (current[i] == before[i]) continue;

            Assert.Equal("MESA", current[i].Split('|')[0]);
            moved.Add(current[i]);
        }

        Assert.Equal(TwentySixthPinMesaOldValues.Count, moved.Count);
        Assert.Equal(FingerprintBeforeMesaBurgRecursionFix, Fingerprint(string.Join("\n", before) + "\n"));
    }

    [Fact]
    public void OnlyTheLinesOfTheSmcFlagTypesAreNewSinceTheTwentyThirdPin()
    {
        string[] current = BuildReportAtTwentyFourthPin().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var added = current.Where(line => SmcFlagTypes.Contains(line.Split('|')[0])).ToArray();
        var rest = current.Where(line => !SmcFlagTypes.Contains(line.Split('|')[0])).ToArray();

        Assert.Equal(SmcFlagTypes.Length * VariantsPerType, added.Length);
        Assert.Equal(current.Length - added.Length, rest.Length);
        Assert.Equal(FingerprintBeforeSmc, Fingerprint(string.Join("\n", rest) + "\n"));
    }

    /// <summary>The line of every DSL expansion type equals a standalone calculation (a Period outside the range of the parameter object keeps the defaults, like the screener does).</summary>
    [Fact]
    public void TheDslExpansionTypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod()
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        foreach (string name in DslExpansionSingleSymbolTypes)
        {
            IndicatorType type = Enum.Parse<IndicatorType>(name);
            foreach (int? period in new int?[] { null, 7, 9, 25 })
            {
                var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
                decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = parameters }, candles);

                CoreIndicatorParameterBase parameter = DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == type).ParameterObject!.Clone();
                var periodProperty = parameter.GetType().GetProperty("Period")!;
                var range = (CoreParameterRangeAttribute)Attribute.GetCustomAttribute(periodProperty, typeof(CoreParameterRangeAttribute))!;
                int defaultPeriod = (int)periodProperty.GetValue(parameter)!;
                periodProperty.SetValue(parameter, PeriodOrDefault(period, (int)range.Minimum, (int)range.Maximum, defaultPeriod));

                decimal? standalone = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(type, parameter)!.Calculate(candles).MainValues[^1];

                Assert.NotNull(standalone);
                Assert.Equal(standalone, screener);
            }
        }
    }

    [Theory]
    [InlineData(IndicatorType.Skewness)]
    [InlineData(IndicatorType.Kurtosis)]
    public void TheSplitMomentTypesGiveTheValueOfAStandaloneCalculation_WithoutAndWithAPeriod(IndicatorType type)
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        foreach (int? period in new int?[] { null, 7, 9, 25 })
        {
            var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
            decimal? screener = extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = parameters }, candles);

            int effectivePeriod = PeriodOrDefault(period, IndicatorDefaultConstants.SkewnessKurtosisMinPeriod, IndicatorDefaultConstants.SkewnessKurtosisMaxPeriod, IndicatorDefaultConstants.SkewnessKurtosisDefaultPeriod);
            decimal? standalone = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(
                type,
                type == IndicatorType.Skewness
                    ? new StockAnalyzer.Core.Models.Parameters.CoreSkewnessParameter { Period = effectivePeriod }
                    : new StockAnalyzer.Core.Models.Parameters.CoreKurtosisParameter { Period = effectivePeriod })!.Calculate(candles).MainValues[^1];

            Assert.NotNull(standalone);
            Assert.Equal(standalone, screener);
        }
    }

    /// <summary>A two-symbol type has no value without a comparison symbol: the screener line and a standalone calculation agree (both null) for every variant.</summary>
    [Fact]
    public void TheDslExpansionTwoSymbolTypesHaveNoValueWithoutAComparisonSymbol_InTheScreenerAndStandalone()
    {
        var candles = Candles(300);
        var extractor = new ScreenerValueExtractor();

        foreach (string name in DslExpansionTwoSymbolTypes)
        {
            IndicatorType type = Enum.Parse<IndicatorType>(name);
            decimal? standalone = StockAnalyzer.Core.Models.Indicators.IndicatorFactory.CreateStatic(type, DefaultCoreIndicatorSettings.GetDefault().Single(s => s.TypeEnum == type).ParameterObject)!.Calculate(candles).MainValues[^1];
            Assert.Null(standalone);

            foreach (int? period in new int?[] { null, 7, 9, 25 })
            {
                var parameters = period.HasValue ? new Dictionary<string, object> { ["Period"] = period.Value } : new Dictionary<string, object>();
                Assert.Null(extractor.ExtractValueNullable(new ScreenerIndicatorSideConfig { IndicatorType = type, Parameters = parameters }, candles));
            }
        }
    }

    [Fact]
    public void TheReportIsDeterministic()
    {
        Assert.Equal(Fingerprint(BuildReport()), Fingerprint(BuildReport()));
    }
}
