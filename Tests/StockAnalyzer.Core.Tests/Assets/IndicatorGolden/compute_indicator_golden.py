"""Independent golden-value generator for the DSL indicator bridge (ind_*), plan Batch R1 / R1-4.

Every indicator is written from the textbook definition and the formulas of docs/indicators_formulas.md (and its reference entries in
docs/SKILL/formula_code_reference_policy.md) ONLY. It reads no StockAnalyzer source and shares no code with it. Standard library only.
Arithmetic is decimal.Decimal with 60 significant digits (the C# engines use System.Decimal, so a bit-for-bit match is not claimed:
the C# test compares with named tolerances).

Output
  indicator_golden_cases.json   committed; read by CalculatorIndicatorGoldenTests (C#)
  a convention report (markdown, path from --report) with the recorded differences between the documented StockAnalyzer conventions
  (the PRIMARY ones, which the C# result must match) and the reference convention RC-1 (recorded only, never a pass/fail input).

Run:  python compute_indicator_golden.py [--report PATH]      (deterministic: the random draws are seeded; the report is written only with --report)
Windows: use `python` (python3 is the Store stub).

PRIMARY conventions (documented in docs/indicators_formulas.md unless marked "textbook"):
  SMA   window mean, first value at index P-1.
  EMA   k = 2/(P+1); EMA[P-1] = SMA(P) (documented seed); then EMA[i] = EMA[i-1] + k (x[i] - EMA[i-1]).
  RSI   change[i] = c[i]-c[i-1]; AvgGain/AvgLoss seeded by the simple mean of the first P changes (indices 1..P), then Wilder smoothing
        ((prev*(P-1)+x)/P); RSI = 100*AG/(AG+AL) (single-division SSoT); AG+AL = 0 -> 50 (textbook neutral value). First value at index P.
  MACD  MACD = EMA(F) - EMA(S) from index S-1 (both EMAs defined); Signal = EMA(MACD, Sg) seeded by the mean of the first Sg MACD values;
        Histogram = MACD - Signal.
  BB    Middle = SMA(P); population sigma (denominator N); Upper/Lower = Middle +- k*sigma. First value at index P-1.
  ATR   TR[i] = max(H-L, |H-Cprev|, |L-Cprev|) for i >= 1 (TR[0] has no previous close and is not used); ATR seeded at index P by the
        simple mean of TR[1..P], then Wilder ((prev*(P-1)+TR)/P). docs/indicators_formulas.md says only "initial value = simple average" and
        does not name the seed index: this is the textbook (Wilder) definition, and the C# result equals it. The alternative that mirrors the
        ADX document (TR[0] = H0-L0 included, seed at index P-1) is recorded as RC-1.
  ADX   documented: TR[0] = H0-L0 included; +DM/-DM per the documented rules with DM[0] = 0; smoothed TR/DM seeded by the simple mean of
        indices 0..P-1 (DI first at index P-1) then (prev*(P-1)+x)/P; DX = 100*|+DI - -DI|/(+DI + -DI) (0 when the sum is 0);
        ADX seeded at index 2P-2 by the mean of DX[P-1..2P-2], then (prev*(P-1)+DX)/P. Outputs: ADX, +DI, -DI.
  Stoch rawK = 100*(C-LL)/(HH-LL) over K bars (HH==LL -> 50, textbook neutral); Slow %K = SMA(rawK, Smooth); Slow %D = SMA(Slow %K, D).
  OBV   OBV[0] = 0; +volume when Close rises, -volume when it falls, unchanged when equal.

RC-1 (recorded only): ATR with TR[0] = H0-L0 included and the seed at index P-1; ADX with TR from t=1 (TR[0] excluded), Wilder sums seeded over indices 1..P (DI first at index P), ADX seeded at
index 2P-1 by the mean of DX[P..2P-1]; OBV with OBV[0] = volume[0] (a constant offset V0 against the primary).
"""
import argparse
import json
import random
from decimal import Decimal, getcontext
from pathlib import Path

getcontext().prec = 60

SEED = 20261129
BAR_COUNTS = (50, 200, 512)
NON_DEFAULT_BAR_COUNT = 200
TAIL_WINDOW = 100
PRICE_START_CENTS = 10_000
PRICE_STEP_CENTS = 300
PRICE_FLOOR_CENTS = 500
SHADOW_MAX_CENTS = 99
VOLUME_MIN = 1_000
VOLUME_MAX = 99_999
OUTPUT_DECIMALS = Decimal("1e-24")
GOLDEN_PATH = Path(__file__).with_name("indicator_golden_cases.json")

ZERO = Decimal(0)
ONE = Decimal(1)
HUNDRED = Decimal(100)
FIFTY = Decimal(50)
CENT = Decimal("0.01")

# row id -> (default parameter values, non-default parameter values); None = the row has no parameters.
PARAMETERS = {
    "sma": ([20], [7]),
    "ema": ([20], [7]),
    "rsi": ([14], [7]),
    "macd": ([12, 26, 9], [5, 13, 4]),
    "bb": ([20, "2.0"], [7, "1.5"]),
    "atr": ([14], [7]),
    "adx": ([14], [7]),
    "stoch": ([14, 3, 3], [9, 4, 2]),
    "obv": ([], []),
}
OUTPUT_COUNTS = {"sma": 1, "ema": 1, "rsi": 1, "macd": 3, "bb": 3, "atr": 1, "adx": 3, "stoch": 2, "obv": 1}


def dec(value):
    return Decimal(str(value))


# ----------------------------------------------------------------------------------------------------------------- inputs
def make_inputs(count, rng):
    cents = PRICE_START_CENTS
    close, high, low, volume = [], [], [], []
    for _ in range(count):
        opened = cents
        cents = max(PRICE_FLOOR_CENTS, cents + rng.randint(-PRICE_STEP_CENTS, PRICE_STEP_CENTS))
        high_cents = max(opened, cents) + rng.randint(0, SHADOW_MAX_CENTS)
        low_cents = max(PRICE_FLOOR_CENTS // 2, min(opened, cents) - rng.randint(0, SHADOW_MAX_CENTS))
        close.append(Decimal(cents) * CENT)
        high.append(Decimal(high_cents) * CENT)
        low.append(Decimal(low_cents) * CENT)
        volume.append(Decimal(rng.randint(VOLUME_MIN, VOLUME_MAX)))
    return {"close": close, "high": high, "low": low, "volume": volume}


# ------------------------------------------------------------------------------------------------------------ primitives
def sma_of(values, period):
    out = [None] * len(values)
    for i in range(period - 1, len(values)):
        window = values[i - period + 1 : i + 1]
        if any(v is None for v in window):
            continue
        out[i] = sum(window, ZERO) / period
    return out


def seeded_ema(values, period):
    """EMA over a series whose valid values start at the first non-None entry; seeded by the mean of the first `period` valid values."""
    out = [None] * len(values)
    first = next((i for i, v in enumerate(values) if v is not None), None)
    if first is None or first + period > len(values):
        return out
    k = Decimal(2) / (period + 1)
    seed_index = first + period - 1
    out[seed_index] = sum(values[first : seed_index + 1], ZERO) / period
    for i in range(seed_index + 1, len(values)):
        out[i] = out[i - 1] + k * (values[i] - out[i - 1])
    return out


def wilder(values, period, first_index):
    """Wilder smoothing seeded at first_index+period-1 by the mean of values[first_index .. first_index+period-1]."""
    out = [None] * len(values)
    seed_index = first_index + period - 1
    if seed_index >= len(values):
        return out
    out[seed_index] = sum(values[first_index : seed_index + 1], ZERO) / period
    for i in range(seed_index + 1, len(values)):
        out[i] = (out[i - 1] * (period - 1) + values[i]) / period
    return out


# -------------------------------------------------------------------------------------------------------------- indicators
def ind_sma(inp, period):
    return [sma_of(inp["close"], period)]


def ind_ema(inp, period):
    return [seeded_ema(inp["close"], period)]


def ind_rsi(inp, period):
    close = inp["close"]
    n = len(close)
    out = [None] * n
    if n <= period:
        return [out]
    gains = [ZERO] * n
    losses = [ZERO] * n
    for i in range(1, n):
        change = close[i] - close[i - 1]
        gains[i] = change if change > 0 else ZERO
        losses[i] = -change if change < 0 else ZERO
    avg_gain = wilder(gains, period, 1)
    avg_loss = wilder(losses, period, 1)
    for i in range(period, n):
        total = avg_gain[i] + avg_loss[i]
        out[i] = FIFTY if total == 0 else HUNDRED * avg_gain[i] / total
    return [out]


def ind_macd(inp, fast, slow, signal):
    close = inp["close"]
    ema_fast = seeded_ema(close, fast)
    ema_slow = seeded_ema(close, slow)
    macd = [None if (a is None or b is None) else a - b for a, b in zip(ema_fast, ema_slow)]
    sig = seeded_ema(macd, signal)
    hist = [None if (m is None or s is None) else m - s for m, s in zip(macd, sig)]
    return [macd, sig, hist]


def ind_bb(inp, period, multiplier):
    close = inp["close"]
    n = len(close)
    middle = sma_of(close, period)
    upper = [None] * n
    lower = [None] * n
    for i in range(period - 1, n):
        window = close[i - period + 1 : i + 1]
        variance = sum(((v - middle[i]) ** 2 for v in window), ZERO) / period
        sigma = variance.sqrt()
        upper[i] = middle[i] + multiplier * sigma
        lower[i] = middle[i] - multiplier * sigma
    return [middle, upper, lower]


def true_range(high, low, close, include_first):
    n = len(close)
    tr = [None] * n
    if include_first:
        tr[0] = high[0] - low[0]
    for i in range(1, n):
        tr[i] = max(high[i] - low[i], abs(high[i] - close[i - 1]), abs(low[i] - close[i - 1]))
    return tr


def ind_atr(inp, period):
    tr = true_range(inp["high"], inp["low"], inp["close"], False)
    return [wilder(tr, period, 1)]


def ind_atr_rc1(inp, period):
    tr = true_range(inp["high"], inp["low"], inp["close"], True)
    return [wilder(tr, period, 0)]


def directional_movement(high, low):
    n = len(high)
    plus = [ZERO] * n
    minus = [ZERO] * n
    for i in range(1, n):
        up = high[i] - high[i - 1]
        down = low[i - 1] - low[i]
        if up > down and up > 0:
            plus[i] = up
        if down > up and down > 0:
            minus[i] = down
    return plus, minus


def adx_from(tr, plus_dm, minus_dm, period, first_index):
    """DI seeded over tr[first_index..first_index+P-1]; ADX seeded P DX values later. Returns [ADX, +DI, -DI]."""
    n = len(tr)
    di_index = first_index + period - 1
    adx_index = di_index + period - 1
    adx = [None] * n
    pdi = [None] * n
    mdi = [None] * n
    if di_index >= n:
        return [adx, pdi, mdi]
    s_tr = wilder(tr, period, first_index)
    s_p = wilder(plus_dm, period, first_index)
    s_m = wilder(minus_dm, period, first_index)
    dx = [None] * n
    for i in range(di_index, n):
        pdi[i] = HUNDRED * s_p[i] / s_tr[i] if s_tr[i] != 0 else ZERO
        mdi[i] = HUNDRED * s_m[i] / s_tr[i] if s_tr[i] != 0 else ZERO
        total = pdi[i] + mdi[i]
        dx[i] = HUNDRED * abs(pdi[i] - mdi[i]) / total if total != 0 else ZERO
    if adx_index < n:
        adx[adx_index] = sum(dx[di_index : adx_index + 1], ZERO) / period
        for i in range(adx_index + 1, n):
            adx[i] = (adx[i - 1] * (period - 1) + dx[i]) / period
    return [adx, pdi, mdi]


def ind_adx(inp, period):
    plus_dm, minus_dm = directional_movement(inp["high"], inp["low"])
    tr = true_range(inp["high"], inp["low"], inp["close"], True)
    return adx_from(tr, plus_dm, minus_dm, period, 0)


def ind_adx_rc1(inp, period):
    plus_dm, minus_dm = directional_movement(inp["high"], inp["low"])
    tr = true_range(inp["high"], inp["low"], inp["close"], False)
    return adx_from(tr, plus_dm, minus_dm, period, 1)


def ind_stoch(inp, k_period, d_period, smooth):
    high, low, close = inp["high"], inp["low"], inp["close"]
    n = len(close)
    raw = [None] * n
    for i in range(k_period - 1, n):
        highest = max(high[i - k_period + 1 : i + 1])
        lowest = min(low[i - k_period + 1 : i + 1])
        raw[i] = FIFTY if highest == lowest else HUNDRED * (close[i] - lowest) / (highest - lowest)
    slow_k = sma_of(raw, smooth)
    slow_d = sma_of(slow_k, d_period)
    return [slow_k, slow_d]


def obv_series(inp, first_value):
    close, volume = inp["close"], inp["volume"]
    out = [first_value]
    for i in range(1, len(close)):
        if close[i] > close[i - 1]:
            out.append(out[-1] + volume[i])
        elif close[i] < close[i - 1]:
            out.append(out[-1] - volume[i])
        else:
            out.append(out[-1])
    return out


def ind_obv(inp):
    return [obv_series(inp, ZERO)]


def ind_obv_rc1(inp):
    return [obv_series(inp, inp["volume"][0])]


def compute(row, inp, params):
    p = [Decimal(str(v)) for v in params]
    ints = [int(v) for v in p]
    if row == "sma":
        return ind_sma(inp, ints[0])
    if row == "ema":
        return ind_ema(inp, ints[0])
    if row == "rsi":
        return ind_rsi(inp, ints[0])
    if row == "macd":
        return ind_macd(inp, ints[0], ints[1], ints[2])
    if row == "bb":
        return ind_bb(inp, ints[0], p[1])
    if row == "atr":
        return ind_atr(inp, ints[0])
    if row == "adx":
        return ind_adx(inp, ints[0])
    if row == "stoch":
        return ind_stoch(inp, ints[0], ints[1], ints[2])
    if row == "obv":
        return ind_obv(inp)
    raise ValueError(row)


# -------------------------------------------------------------------------------------------------------- output / records
def text(value):
    if value is None:
        return None
    return format(value.quantize(OUTPUT_DECIMALS), "f")


def classify(diffs):
    """diffs: list of (index, Decimal diff) on common valid bars. Returns kind text."""
    if not diffs:
        return "no-common-bars"
    values = [d for _, d in diffs]
    if all(v == values[0] for v in values):
        return "constant-offset"
    head = max(abs(v) for v in values[: max(1, len(values) // 4)])
    tail = max(abs(v) for v in values[-max(1, len(values) // 4) :])
    return "converging" if tail < head else "persistent"


def convention_entry(row, output_name, n, primary, alternative, note):
    common = [(i, a - b) for i, (a, b) in enumerate(zip(primary, alternative)) if a is not None and b is not None]
    first_primary = next((i for i, v in enumerate(primary) if v is not None), None)
    first_alt = next((i for i, v in enumerate(alternative) if v is not None), None)
    tail_start = n - TAIL_WINDOW
    all_max = max((abs(d) for _, d in common), default=ZERO)
    tail_max = max((abs(d) for i, d in common if i >= tail_start), default=ZERO)
    return {
        "row": row,
        "output": output_name,
        "barCount": n,
        "kind": classify(common),
        "firstValidIndexPrimary": first_primary,
        "firstValidIndexReference": first_alt,
        "startOffset": None if first_primary is None or first_alt is None else first_alt - first_primary,
        "commonBars": len(common),
        "maxAbsDiffAllBars": format(all_max.quantize(OUTPUT_DECIMALS), "f"),
        "maxAbsDiffTailWindow": format(tail_max.quantize(OUTPUT_DECIMALS), "f"),
        "note": note,
    }


def build():
    rng = random.Random(SEED)
    datasets = {}
    for count in BAR_COUNTS:
        inp = make_inputs(count, rng)
        datasets[count] = inp

    cases = []
    for row, (defaults, others) in PARAMETERS.items():
        for count in BAR_COUNTS:
            cases.append(make_case(row, "default", count, defaults, datasets[count], omit=True))
        cases.append(make_case(row, "non-default", NON_DEFAULT_BAR_COUNT, others, datasets[NON_DEFAULT_BAR_COUNT], omit=False))

    records = []
    record_count = max(BAR_COUNTS)
    big = datasets[record_count]
    adx_primary = ind_adx(big, 14)
    adx_alt = ind_adx_rc1(big, 14)
    for name, a, b in zip(("Main", "PlusDI", "MinusDI"), adx_primary, adx_alt):
        records.append(
            convention_entry(
                "adx", name, record_count, a, b,
                "primary = documented (TR[0]=H0-L0 included, DI at P-1, ADX seeded at 2P-2); RC-1 = TR from t=1, DI at P, ADX seeded at 2P-1",
            )
        )
    records.append(
        convention_entry(
            "atr", "Main", record_count, ind_atr(big, 14)[0], ind_atr_rc1(big, 14)[0],
            "primary = textbook Wilder (TR from t=1, seed = mean of TR[1..P] at index P; the docs name no seed index); RC-1 = TR[0]=H0-L0 included, seed at P-1",
        )
    )
    obv_primary = ind_obv(big)[0]
    obv_alt = ind_obv_rc1(big)[0]
    records.append(
        convention_entry("obv", "Main", record_count, obv_primary, obv_alt, "primary = OBV[0]=0 (documented); RC-1 = OBV[0]=volume[0]; the difference is the constant V0")
    )
    return datasets, cases, records


def make_case(row, label, count, params, inp, omit):
    outputs = compute(row, inp, params)
    assert len(outputs) == OUTPUT_COUNTS[row], row
    return {
        "row": row,
        "label": label,
        "barCount": count,
        "parameters": [] if omit else [str(v) for v in params],
        "defaultParameters": [str(v) for v in params] if omit else None,
        "outputs": [[text(v) for v in series] for series in outputs],
    }


def write_report(path, records):
    lines = [
        "# Indicator golden reference - convention record (DSL indicator bridge, Batch R1 / R1-4)",
        "",
        "Generated by `Tests/StockAnalyzer.Core.Tests/Assets/IndicatorGolden/compute_indicator_golden.py` (seed %d). Informational only: no pass/fail input." % SEED,
        "",
        "Primary = the documented StockAnalyzer convention (the C# result must match it within the test tolerances).",
        "RC-1 = the reference convention recorded for a possible later decision D-3(B) (changing the shared engines needs a separate approval).",
        "Tail window = the last %d bars of the %d-bar case." % (TAIL_WINDOW, max(BAR_COUNTS)),
        "",
        "| row | output | kind | first valid (primary / RC-1) | start offset | common bars | max abs diff (all) | max abs diff (tail) |",
        "|---|---|---|---|---|---|---|---|",
    ]
    for r in records:
        lines.append(
            "| %s | %s | %s | %s / %s | %s | %d | %s | %s |"
            % (r["row"], r["output"], r["kind"], r["firstValidIndexPrimary"], r["firstValidIndexReference"], r["startOffset"], r["commonBars"], r["maxAbsDiffAllBars"], r["maxAbsDiffTailWindow"])
        )
    lines += ["", "Notes:"]
    for r in records:
        lines.append("- %s/%s: %s" % (r["row"], r["output"], r["note"]))
    lines += [
        "- Kinds: `start-offset` is the first-valid-index column; `converging` = the difference shrinks along the series (Wilder smoothing forgets the seed); `constant-offset` = the same difference on every common bar (never converges); `persistent` = neither.",
        "- Zero-denominator rules (RSI 50 when AG+AL = 0, Stochastic 50 when HH = LL, DX 0 when +DI + -DI = 0) are textbook neutral values: no second documented alternative exists, so none is computed.",
    ]
    Path(path).write_text("\n".join(lines) + "\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--report", default=None, help="write the convention report (markdown) to this path; no report is written without it")
    args = parser.parse_args()
    datasets, cases, records = build()
    document = {
        "generator": "compute_indicator_golden.py",
        "seed": SEED,
        "tailWindow": TAIL_WINDOW,
        "datasets": {
            str(count): {key: [format(v, "f") for v in values] for key, values in inp.items()} for count, inp in datasets.items()
        },
        "cases": cases,
        "conventionRecord": records,
    }
    GOLDEN_PATH.write_text(json.dumps(document, indent=1) + "\n", encoding="utf-8", newline="\n")
    if args.report:
        write_report(args.report, records)
    print("cases:", len(cases), "records:", len(records), "->", GOLDEN_PATH)


if __name__ == "__main__":
    main()
