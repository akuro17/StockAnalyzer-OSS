"""Ticker symbol validator matching StockAnalyzer.Core.Models.TickerSymbol SSoT.

The rules are read from ``symbol_contract.json`` (next to this file), the shared machine-readable definition. The C# side holds ``TickerSymbol`` to the
same file with parity tests, so a rule changed on one side only fails there. Run ``python symbol_validator.py --selfcheck`` to evaluate the probes of the file.
"""

from __future__ import annotations

import json
import os
import re
import sys
import unicodedata
from pathlib import Path

CONTRACT_FILE: Path = Path(__file__).resolve().with_name("symbol_contract.json")

# ASCII-strict 4-character Japanese stock code pattern (e.g. 7203, 285A), matching C# TickerHelper.IsFourDigitJapaneseCode.
JAPANESE_CODE_PATTERN = re.compile(r"^[0-9][0-9A-Z]{3}$", re.ASCII)

# Plain file-stem rules matching C# AttestedFileNames.IsPlain.
_PLAIN_RESERVED_CHARS = frozenset('<>:"/\\|?*')
_WINDOWS_DEVICE_NAMES = frozenset(
    {"CON", "PRN", "AUX", "NUL"}
    | {f"COM{i}" for i in range(1, 10)}
    | {f"LPT{i}" for i in range(1, 10)}
)


def _load_contract() -> dict:
    # A missing or unreadable contract must fail loudly at import: a validator with silently different rules would be worse than none.
    with CONTRACT_FILE.open(encoding="utf-8") as handle:
        return json.load(handle)


_CONTRACT = _load_contract()

MAX_TICKER_LENGTH: int = int(_CONTRACT["max_file_safety_length"])
_PARENT_SEGMENT: str = str(_CONTRACT["parent_segment"])
_INVALID_CHARS = frozenset(_CONTRACT["invalid_characters"])
_CONTROL_RANGES = tuple((int(r["first"]), int(r["last"])) for r in _CONTRACT["control_code_points"])
# White space that Python would trim but C# Trim() keeps (U+001C to U+001F): it is NOT trimmed here either, so the control-character rule refuses it at the edges.
_NOT_TRIMMED_RANGES = tuple((int(r["first"]), int(r["last"])) for r in _CONTRACT["not_trimmed_code_points"])


def _is_control(code_point: int) -> bool:
    return any(first <= code_point <= last for first, last in _CONTROL_RANGES)


def _is_trimmed(ch: str) -> bool:
    code_point = ord(ch)
    return ch.isspace() and not any(first <= code_point <= last for first, last in _NOT_TRIMMED_RANGES)


def _trim(text: str) -> str:
    """The trim step of C# Trim(): white space at both ends, except the not_trimmed_code_points of the contract."""
    start, end = 0, len(text)
    while start < end and _is_trimmed(text[start]):
        start += 1
    while end > start and _is_trimmed(text[end - 1]):
        end -= 1
    return text[start:end]


def is_well_formed_ticker(symbol: object) -> bool:
    """True when symbol is safe to map to a file name without path traversal.

    Matches C# TickerSymbol.IsWellFormed (the rules come from symbol_contract.json):
    - Non-empty after trimming (the trim step equals C# Trim(), see not_trimmed_code_points)
    - Length <= max_file_safety_length
    - No parent segments ('..')
    - No path separators ('/', '\\') or drive separators (':')
    - No control characters (the code point ranges of control_code_points: C0, DEL and C1)
    """
    if not isinstance(symbol, str):
        return False
    trimmed = _trim(symbol)
    if not trimmed or len(trimmed) > MAX_TICKER_LENGTH:
        return False
    if _PARENT_SEGMENT in trimmed:
        return False
    for ch in trimmed:
        if ch in _INVALID_CHARS or _is_control(ord(ch)):
            return False
    return True


def is_plain_file_stem(name: object) -> bool:
    """True when ``name`` is safe as a cross-platform plain file stem (matches C# AttestedFileNames.IsPlain)."""
    if not isinstance(name, str) or not name or not name.strip():
        return False
    if any(ch in _PLAIN_RESERVED_CHARS or ord(ch) < 0x20 for ch in name):
        return False
    if name.endswith(" ") or name.endswith("."):
        return False
    if name in (".", ".."):
        return False
    if not unicodedata.is_normalized("NFC", name):
        return False
    if name.split(".")[0].upper() in _WINDOWS_DEVICE_NAMES:
        return False
    return True


def is_japanese_stock_code(symbol: object) -> bool:
    """True when ``symbol`` is a strict uppercase 4-char Japanese stock code matching ``^[0-9][0-9A-Z]{3}$`` (ASCII only)."""
    return isinstance(symbol, str) and JAPANESE_CODE_PATTERN.fullmatch(symbol) is not None


def canonicalize_ticker(symbol: str, auto_suffix_japanese_code: bool = False) -> str:
    """Return canonical ticker form (trimmed, upper-case, '.' replaced by '-'), optionally appending '-T' for Japanese codes."""
    if not isinstance(symbol, str):
        raise TypeError("symbol must be a str")
    canonical = _trim(symbol).upper().replace(".", "-")
    if auto_suffix_japanese_code and is_japanese_stock_code(canonical):
        return f"{canonical}-T"
    return canonical


def validate_and_canonicalize_ticker(raw_symbol: object, auto_suffix_japanese_code: bool = False) -> str | None:
    """Verify-before-canonicalize guard: validates raw symbol safety before '.' -> '-' conversion, then re-validates."""
    if not is_well_formed_ticker(raw_symbol):
        return None
    trimmed = _trim(raw_symbol)  # type: ignore[arg-type]
    if not is_plain_file_stem(trimmed):
        return None
    canonical = canonicalize_ticker(trimmed, auto_suffix_japanese_code=auto_suffix_japanese_code)
    if not is_well_formed_ticker(canonical) or not is_plain_file_stem(canonical):
        return None
    return canonical



def is_continuous_futures_format(symbol: str) -> bool:
    """Format-only parity with TickerSymbol.IsContinuousFuturesFormat, using the shared file-safety bound."""
    return (isinstance(symbol, str) and 3 <= len(symbol) <= MAX_TICKER_LENGTH
            and symbol[-2:].upper() == "=F"
            and all(c.isascii() and c.isalnum() for c in symbol[:-2]))


def resolve_parquet_path(directory: str, symbol: str, suffix: str) -> str | None:
    """Resolve existing Parquet path in ``directory`` checking canonical, '^'-toggled, and '.' <-> '-' alias candidates."""
    if not directory or not symbol or not is_plain_file_stem(symbol):
        return None
    candidates = [symbol, symbol[1:] if symbol.startswith("^") else "^" + symbol]
    initial_count = len(candidates)
    for i in range(initial_count):
        s = candidates[i]
        if "." in s:
            candidates.append(s.replace(".", "-"))
        if "-" in s:
            candidates.append(s.replace("-", "."))
    for candidate in candidates:
        path = os.path.join(directory, f"{candidate}{suffix}")
        if os.path.exists(path):
            return path
    return None


def remove_legacy_alias_file(legacy_path: str | None, canonical_path: str, log=None) -> bool:
    """Best-effort post-commit removal of a superseded legacy alias file distinct from ``canonical_path``."""
    if not legacy_path:
        return False
    if os.path.normcase(os.path.abspath(legacy_path)) == os.path.normcase(os.path.abspath(canonical_path)):
        return False
    if not os.path.exists(legacy_path):
        return False
    try:
        os.remove(legacy_path)
        return True
    except OSError as exc:
        if log is not None:
            log.warning(f"Could not remove legacy file {legacy_path}: {exc}")
        return False


def check_contract(contract: dict) -> list[str]:
    """Problems found when the validator rules are evaluated on the probes of ``contract`` (empty = consistent)."""
    problems: list[str] = []
    if not contract.get("probes"):
        problems.append("no probes")
    for probe in contract.get("probes", []):
        got = is_well_formed_ticker(probe["symbol"])
        if got != probe["well_formed"]:
            problems.append(f"probe {probe['symbol']!r} expected {probe['well_formed']} got {got}")
    return problems


def _run_selfcheck() -> None:
    problems = check_contract(_CONTRACT)
    assert not problems, problems
    assert not is_well_formed_ticker(None), "a non-string is never well formed"
    broken = json.loads(json.dumps(_CONTRACT))
    broken["probes"].append({"symbol": "AAPL", "well_formed": False})
    assert any("probe 'AAPL'" in p for p in check_contract(broken)), "a wrong probe must be reported"
    print(f"symbol_validator.py selfcheck: OK ({len(_CONTRACT['probes'])} probes)")


if __name__ == "__main__":
    if "--selfcheck" in sys.argv[1:]:
        _run_selfcheck()
    else:
        raise SystemExit("symbol_validator.py has no command line; use --selfcheck")
