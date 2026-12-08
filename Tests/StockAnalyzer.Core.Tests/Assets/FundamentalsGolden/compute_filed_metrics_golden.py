"""Independent golden-value generator for point-in-time derived fundamental metrics (FiledMetricsCalculator).

Computes expected values strictly from the mathematical specifications (Spec Sections 6 & 7: U-4 Financial Services
exclusions, U-11=B shareholder yield, U-24 zero substitution, split-adjusted share/per-share figures, Piotroski F-Score,
1968 Altman Z-Score, Beneish M-Score, ROCE) using only the Python standard library with 28-digit Decimal arithmetic.
Shares zero code with StockAnalyzer.

Run: py Tests/StockAnalyzer.Core.Tests/Assets/FundamentalsGolden/compute_filed_metrics_golden.py
Output: filed_metrics_golden_cases.json (consumed by FiledMetricsGoldenTests.cs).
"""
from __future__ import annotations

import json
from datetime import date
from decimal import Decimal, getcontext
from pathlib import Path

getcontext().prec = 28

D = Decimal

FINANCIAL_SERVICES_ALLOWED = {
    "FiledMarketCap",
    "FiledPriceToBook",
    "FiledPe3yAvg",
    "FiledEpsGrowth10y",
    "FiledConsecutiveProfitYears",
    "FiledConsecutiveDividendYears",
}


def split_factor_after(splits: list[dict], basis_date: str) -> Decimal:
    b = date.fromisoformat(basis_date)
    factor = D("1")
    for row in splits:
        if date.fromisoformat(row["date"]) > b:
            s = D(row["split"])
            if s > 0:
                factor *= s
    return factor


def resolve_zero_sub(year_facts: dict[str, str], item: str, anchor: str) -> tuple[Decimal, bool]:
    if item in year_facts:
        return D(year_facts[item]), False
    if anchor in year_facts:
        return D("0"), True
    raise KeyError(f"Missing {item} and anchor {anchor}")


def compute_shares_outstanding(year_facts: dict[str, str], period_end: str, splits: list[dict]) -> tuple[Decimal, bool]:
    issued = D(year_facts["SharesIssued"]) * split_factor_after(splits, period_end)
    if "TreasuryShares" not in year_facts:
        return issued, True
    treasury = D(year_facts["TreasuryShares"]) * split_factor_after(splits, period_end)
    return issued - treasury, False


def compute_long_term_debt(year_facts: dict[str, str]) -> tuple[Decimal, bool]:
    ltd, z1 = resolve_zero_sub(year_facts, "LongTermDebt", "TotalLiabilities")
    bonds, z2 = resolve_zero_sub(year_facts, "BondsPayable", "TotalLiabilities")
    return ltd + bonds, (z1 or z2)


def compute_total_debt(year_facts: dict[str, str]) -> tuple[Decimal, bool]:
    std, z1 = resolve_zero_sub(year_facts, "ShortTermDebt", "TotalLiabilities")
    cpltd, z2 = resolve_zero_sub(year_facts, "CurrentPortionLongTermDebt", "TotalLiabilities")
    lt_debt, z3 = compute_long_term_debt(year_facts)
    return std + cpltd + lt_debt, (z1 or z2 or z3)


def compute_case_expected(case: dict) -> dict[str, dict]:
    years = case["years"]  # ordered newest (t=0) -> oldest (t=2)
    splits = case["splits"]
    close = D(case["closeAsOf"])
    sector = case["sector"]
    is_financial = sector.strip().lower() == "financial services"

    y0 = years[0]["facts"]
    y1 = years[1]["facts"]
    y2 = years[2]["facts"]

    results: dict[str, dict] = {}

    def record(key: str, value: Decimal | None, assumed_zero: bool = False, reason: str | None = None) -> None:
        if is_financial and key not in FINANCIAL_SERVICES_ALLOWED:
            results[key] = {"value": None, "assumedZero": False, "reason": "NotApplicableSector"}
            return
        results[key] = {
            "value": str(value) if value is not None else None,
            "assumedZero": assumed_zero,
            "reason": reason,
        }

    # MarketCap
    shares0, shares0_z = compute_shares_outstanding(y0, years[0]["periodEnd"], splits)
    mcap = close * shares0
    record("FiledMarketCap", mcap, shares0_z)

    # EnterpriseValue
    debt0, debt0_z = compute_total_debt(y0)
    nci0, nci0_z = resolve_zero_sub(y0, "NoncontrollingInterests", "TotalLiabilities")
    cash0 = D(y0["CashAndEquivalents"])
    ev = mcap + debt0 + nci0 - cash0
    record("FiledEnterpriseValue", ev, shares0_z or debt0_z or nci0_z)

    # PriceToBook
    equity0 = D(y0["ShareholdersEquity"])
    if equity0 <= 0:
        record("FiledPriceToBook", None, False, "NonPositiveDenominator")
    else:
        record("FiledPriceToBook", mcap / equity0, shares0_z)

    # Pe3yAvg (EpsBasic splitBasisDate = filedDate)
    eps0 = D(y0["EpsBasic"]) / split_factor_after(splits, years[0]["filedDate"])
    eps1 = D(y1["EpsBasic"]) / split_factor_after(splits, years[1]["filedDate"])
    eps2 = D(y2["EpsBasic"]) / split_factor_after(splits, years[2]["filedDate"])
    mean_eps = (eps0 + eps1 + eps2) / D("3")
    if mean_eps <= 0:
        record("FiledPe3yAvg", None, False, "NonPositiveDenominator")
    else:
        record("FiledPe3yAvg", close / mean_eps, False)

    # ROCE = EBIT / (TotalAssets - CurrentLiabilities) * 100
    ebit0 = D(y0["OperatingIncome"])
    ta0 = D(y0["TotalAssets"])
    cl0 = D(y0["CurrentLiabilities"])
    if ta0 - cl0 <= 0:
        record("FiledRoce", None, False, "NonPositiveDenominator")
    else:
        roce = (ebit0 / (ta0 - cl0)) * D("100")
        record("FiledRoce", roce, False)

    # ShareholderYield (U-11=B) = (DividendsPaid + TreasuryStockPurchase - StockIssuanceProceeds) / MarketCap * 100
    div0, div_z = resolve_zero_sub(y0, "DividendsPaid", "OperatingCashFlow")
    buy0, buy_z = resolve_zero_sub(y0, "TreasuryStockPurchase", "OperatingCashFlow")
    iss0, iss_z = resolve_zero_sub(y0, "StockIssuanceProceeds", "OperatingCashFlow")
    sy = ((div0 + buy0 - iss0) / mcap) * D("100")
    record("FiledShareholderYield", sy, div_z or buy_z or iss_z or shares0_z)

    # Altman Z (1968 manufacturing)
    ca0 = D(y0["CurrentAssets"])
    re0 = D(y0["RetainedEarnings"])
    tl0 = D(y0["TotalLiabilities"])
    rev0 = D(y0["Revenue"])
    altman_z = (
        D("1.2") * ((ca0 - cl0) / ta0)
        + D("1.4") * (re0 / ta0)
        + D("3.3") * (ebit0 / ta0)
        + D("0.6") * (mcap / tl0)
        + D("1.0") * (rev0 / ta0)
    )
    record("FiledAltmanZ", altman_z, shares0_z)

    # Beneish M (8-variable)
    ar0, ar1 = D(y0["AccountsReceivable"]), D(y1["AccountsReceivable"])
    rev1 = D(y1["Revenue"])
    gp0, gp1 = D(y0["GrossProfit"]), D(y1["GrossProfit"])
    ca1 = D(y1["CurrentAssets"])
    ppe0, ppe1 = D(y0["PropertyPlantEquipmentNet"]), D(y1["PropertyPlantEquipmentNet"])
    ta1 = D(y1["TotalAssets"])
    dep0, dep1 = D(y0["DepreciationAmortization"]), D(y1["DepreciationAmortization"])
    sga0, sga1 = D(y0["SellingGeneralAdmin"]), D(y1["SellingGeneralAdmin"])
    ni0, ocf0 = D(y0["NetIncomeParent"]), D(y0["OperatingCashFlow"])
    lt0, lt0_z = compute_long_term_debt(y0)
    lt1, lt1_z = compute_long_term_debt(y1)
    cl1 = D(y1["CurrentLiabilities"])

    dsri = (ar0 / rev0) / (ar1 / rev1)
    gmi = (gp1 / rev1) / (gp0 / rev0)
    aqi = (D("1") - (ca0 + ppe0) / ta0) / (D("1") - (ca1 + ppe1) / ta1)
    sgi = rev0 / rev1
    depi = (dep1 / (dep1 + ppe1)) / (dep0 / (dep0 + ppe0))
    sgai = (sga0 / rev0) / (sga1 / rev1)
    tata = (ni0 - ocf0) / ta0
    lvgi = ((lt0 + cl0) / ta0) / ((lt1 + cl1) / ta1)

    beneish_m = (
        D("-4.84")
        + D("0.920") * dsri
        + D("0.528") * gmi
        + D("0.404") * aqi
        + D("0.892") * sgi
        + D("0.115") * depi
        - D("0.172") * sgai
        + D("4.679") * tata
        - D("0.327") * lvgi
    )
    record("FiledBeneishM", beneish_m, lt0_z or lt1_z)

    # Piotroski F-Score (9 signals)
    ta2 = D(y2["TotalAssets"])
    ni1 = D(y1["NetIncomeParent"])
    roa0 = ni0 / ta1
    roa1 = ni1 / ta2
    s1 = D("1") if roa0 > 0 else D("0")
    s2 = D("1") if (ocf0 / ta1) > 0 else D("0")
    s3 = D("1") if roa0 > roa1 else D("0")
    s4 = D("1") if ocf0 > ni0 else D("0")

    avg_ta0 = (ta0 + ta1) / D("2")
    avg_ta1 = (ta1 + ta2) / D("2")
    if lt0 == 0 and lt1 == 0:
        s5 = D("0")
    else:
        s5 = D("1") if (lt0 / avg_ta0) < (lt1 / avg_ta1) else D("0")

    s6 = D("1") if (ca0 / cl0) > (ca1 / cl1) else D("0")
    shares1, shares1_z = compute_shares_outstanding(y1, years[1]["periodEnd"], splits)
    s7 = D("1") if shares0 <= shares1 else D("0")
    s8 = D("1") if (gp0 / rev0) > (gp1 / rev1) else D("0")
    s9 = D("1") if (rev0 / ta1) > (rev1 / ta2) else D("0")

    f_score = s1 + s2 + s3 + s4 + s5 + s6 + s7 + s8 + s9
    f_assumed_zero = lt0_z or lt1_z or shares0_z or shares1_z
    record("FiledFScore", f_score, f_assumed_zero)
    record("FiledFScoreSignals", D("9"), f_assumed_zero)

    return results


def build_cases() -> list[dict]:
    return [
        {
            "name": "us_growth_with_split",
            "symbol": "TESTUS",
            "currency": "USD",
            "sector": "Technology",
            "asOfDate": "2026-07-01",
            "closeAsOf": "45.50",
            "splits": [
                {"date": "2026-04-01", "split": "2"},
            ],
            "years": [
                {
                    "periodEnd": "2025-12-31",
                    "filedDate": "2026-02-20",
                    "facts": {
                        "Revenue": "2400",
                        "GrossProfit": "1260",
                        "SellingGeneralAdmin": "360",
                        "OperatingIncome": "620",
                        "InterestExpense": "25",
                        "NetIncomeParent": "480",
                        "EpsBasic": "4.80",
                        "CashAndEquivalents": "400",
                        "AccountsReceivable": "260",
                        "CurrentAssets": "1200",
                        "PropertyPlantEquipmentNet": "550",
                        "TotalAssets": "2500",
                        "ShortTermDebt": "40",
                        "CurrentPortionLongTermDebt": "30",
                        "CurrentLiabilities": "500",
                        "BondsPayable": "120",
                        "LongTermDebt": "280",
                        "TotalLiabilities": "1050",
                        "RetainedEarnings": "900",
                        "NoncontrollingInterests": "20",
                        "ShareholdersEquity": "1430",
                        "SharesIssued": "110",
                        "TreasuryShares": "10",
                        "OperatingCashFlow": "640",
                        "DepreciationAmortization": "95",
                        "CapitalExpenditure": "110",
                        "DividendsPaid": "90",
                        "TreasuryStockPurchase": "150",
                        "StockIssuanceProceeds": "30",
                    },
                },
                {
                    "periodEnd": "2024-12-31",
                    "filedDate": "2025-02-20",
                    "facts": {
                        "Revenue": "1950",
                        "GrossProfit": "975",
                        "SellingGeneralAdmin": "312",
                        "OperatingIncome": "460",
                        "InterestExpense": "28",
                        "NetIncomeParent": "340",
                        "EpsBasic": "3.20",
                        "CashAndEquivalents": "310",
                        "AccountsReceivable": "230",
                        "CurrentAssets": "980",
                        "PropertyPlantEquipmentNet": "520",
                        "TotalAssets": "2200",
                        "ShortTermDebt": "45",
                        "CurrentPortionLongTermDebt": "35",
                        "CurrentLiabilities": "460",
                        "BondsPayable": "140",
                        "LongTermDebt": "310",
                        "TotalLiabilities": "1020",
                        "RetainedEarnings": "610",
                        "NoncontrollingInterests": "20",
                        "ShareholdersEquity": "1160",
                        "SharesIssued": "115",
                        "TreasuryShares": "10",
                        "OperatingCashFlow": "420",
                        "DepreciationAmortization": "85",
                        "CapitalExpenditure": "95",
                        "DividendsPaid": "75",
                        "TreasuryStockPurchase": "80",
                        "StockIssuanceProceeds": "25",
                    },
                },
                {
                    "periodEnd": "2023-12-31",
                    "filedDate": "2024-02-20",
                    "facts": {
                        "Revenue": "1650",
                        "GrossProfit": "792",
                        "SellingGeneralAdmin": "270",
                        "OperatingIncome": "360",
                        "InterestExpense": "30",
                        "NetIncomeParent": "260",
                        "EpsBasic": "2.40",
                        "CashAndEquivalents": "260",
                        "AccountsReceivable": "200",
                        "CurrentAssets": "850",
                        "PropertyPlantEquipmentNet": "490",
                        "TotalAssets": "1950",
                        "ShortTermDebt": "50",
                        "CurrentPortionLongTermDebt": "35",
                        "CurrentLiabilities": "420",
                        "BondsPayable": "160",
                        "LongTermDebt": "330",
                        "TotalLiabilities": "990",
                        "RetainedEarnings": "440",
                        "NoncontrollingInterests": "20",
                        "ShareholdersEquity": "940",
                        "SharesIssued": "118",
                        "TreasuryShares": "10",
                        "OperatingCashFlow": "330",
                        "DepreciationAmortization": "78",
                        "CapitalExpenditure": "80",
                        "DividendsPaid": "60",
                        "TreasuryStockPurchase": "40",
                        "StockIssuanceProceeds": "20",
                    },
                },
            ],
        },
        {
            "name": "jp_hybrid_zero_debt_u24",
            "symbol": "7203-T",
            "currency": "JPY",
            "sector": "Consumer Cyclical",
            "asOfDate": "2026-07-01",
            "closeAsOf": "3120",
            "splits": [
                {"date": "2024-10-01", "split": "5"},
            ],
            "years": [
                {
                    "periodEnd": "2026-03-31",
                    "filedDate": "2026-06-20",
                    "facts": {
                        # Optional TreasuryShares, BondsPayable, TreasuryStockPurchase, StockIssuanceProceeds omitted (U-24 = 0)
                        "Revenue": "45000",
                        "GrossProfit": "9900",
                        "SellingGeneralAdmin": "4100",
                        "OperatingIncome": "4800",
                        "InterestExpense": "120",
                        "NetIncomeParent": "3500",
                        "EpsBasic": "350",
                        "CashAndEquivalents": "8500",
                        "AccountsReceivable": "4200",
                        "CurrentAssets": "22000",
                        "PropertyPlantEquipmentNet": "15000",
                        "TotalAssets": "55000",
                        "CurrentLiabilities": "12000",
                        "LongTermDebt": "6000",
                        "TotalLiabilities": "23000",
                        "RetainedEarnings": "24000",
                        "ShareholdersEquity": "32000",
                        "SharesIssued": "10",
                        "OperatingCashFlow": "5100",
                        "DepreciationAmortization": "2100",
                        "DividendsPaid": "1100",
                    },
                },
                {
                    "periodEnd": "2025-03-31",
                    "filedDate": "2025-06-20",
                    "facts": {
                        "Revenue": "42000",
                        "GrossProfit": "8820",
                        "SellingGeneralAdmin": "3900",
                        "OperatingIncome": "4100",
                        "InterestExpense": "130",
                        "NetIncomeParent": "2900",
                        "EpsBasic": "290",
                        "CashAndEquivalents": "7800",
                        "AccountsReceivable": "4000",
                        "CurrentAssets": "20500",
                        "PropertyPlantEquipmentNet": "14500",
                        "TotalAssets": "52000",
                        "CurrentLiabilities": "11500",
                        "LongTermDebt": "6500",
                        "TotalLiabilities": "22500",
                        "RetainedEarnings": "21500",
                        "ShareholdersEquity": "29500",
                        "SharesIssued": "10",
                        "OperatingCashFlow": "4400",
                        "DepreciationAmortization": "2000",
                        "DividendsPaid": "950",
                    },
                },
                {
                    "periodEnd": "2024-03-31",
                    "filedDate": "2024-06-20",  # pre-2024-10-01 split => EpsBasic divides by 5
                    "facts": {
                        "Revenue": "39000",
                        "GrossProfit": "7800",
                        "SellingGeneralAdmin": "3700",
                        "OperatingIncome": "3600",
                        "InterestExpense": "140",
                        "NetIncomeParent": "2500",
                        "EpsBasic": "1250",
                        "CashAndEquivalents": "7200",
                        "AccountsReceivable": "3800",
                        "CurrentAssets": "19000",
                        "PropertyPlantEquipmentNet": "14000",
                        "TotalAssets": "49000",
                        "CurrentLiabilities": "11000",
                        "LongTermDebt": "7000",
                        "TotalLiabilities": "22000",
                        "RetainedEarnings": "19200",
                        "ShareholdersEquity": "27000",
                        "SharesIssued": "2",  # pre-2024-10-01 split => * 5 = 10
                        "OperatingCashFlow": "3900",
                        "DepreciationAmortization": "1900",
                        "DividendsPaid": "850",
                    },
                },
            ],
        },
        {
            "name": "stressed_manufacturer_altman_beneish",
            "symbol": "STRESS",
            "currency": "USD",
            "sector": "Industrials",
            "asOfDate": "2026-07-01",
            "closeAsOf": "6.25",
            "splits": [],
            "years": [
                {
                    "periodEnd": "2025-12-31",
                    "filedDate": "2026-03-01",
                    "facts": {
                        "Revenue": "900",
                        "GrossProfit": "180",
                        "SellingGeneralAdmin": "230",
                        "OperatingIncome": "-40",
                        "InterestExpense": "65",
                        "NetIncomeParent": "-95",
                        "EpsBasic": "-0.95",
                        "CashAndEquivalents": "25",
                        "AccountsReceivable": "260",
                        "CurrentAssets": "410",
                        "PropertyPlantEquipmentNet": "420",
                        "TotalAssets": "1200",
                        "ShortTermDebt": "180",
                        "CurrentPortionLongTermDebt": "90",
                        "CurrentLiabilities": "560",
                        "BondsPayable": "200",
                        "LongTermDebt": "320",
                        "TotalLiabilities": "1090",
                        "RetainedEarnings": "-140",
                        "NoncontrollingInterests": "10",
                        "ShareholdersEquity": "100",
                        "SharesIssued": "105",
                        "TreasuryShares": "5",
                        "OperatingCashFlow": "-30",
                        "DepreciationAmortization": "45",
                        "DividendsPaid": "0",
                        "TreasuryStockPurchase": "0",
                        "StockIssuanceProceeds": "45",
                    },
                },
                {
                    "periodEnd": "2024-12-31",
                    "filedDate": "2025-03-01",
                    "facts": {
                        "Revenue": "1050",
                        "GrossProfit": "294",
                        "SellingGeneralAdmin": "210",
                        "OperatingIncome": "70",
                        "InterestExpense": "55",
                        "NetIncomeParent": "18",
                        "EpsBasic": "0.20",
                        "CashAndEquivalents": "45",
                        "AccountsReceivable": "190",
                        "CurrentAssets": "480",
                        "PropertyPlantEquipmentNet": "460",
                        "TotalAssets": "1250",
                        "ShortTermDebt": "140",
                        "CurrentPortionLongTermDebt": "80",
                        "CurrentLiabilities": "470",
                        "BondsPayable": "180",
                        "LongTermDebt": "270",
                        "TotalLiabilities": "1010",
                        "RetainedEarnings": "-45",
                        "NoncontrollingInterests": "10",
                        "ShareholdersEquity": "230",
                        "SharesIssued": "95",
                        "TreasuryShares": "5",
                        "OperatingCashFlow": "55",
                        "DepreciationAmortization": "60",
                        "DividendsPaid": "5",
                        "TreasuryStockPurchase": "0",
                        "StockIssuanceProceeds": "0",
                    },
                },
                {
                    "periodEnd": "2023-12-31",
                    "filedDate": "2024-03-01",
                    "facts": {
                        "Revenue": "1100",
                        "GrossProfit": "330",
                        "SellingGeneralAdmin": "200",
                        "OperatingIncome": "110",
                        "InterestExpense": "45",
                        "NetIncomeParent": "50",
                        "EpsBasic": "0.55",
                        "CashAndEquivalents": "60",
                        "AccountsReceivable": "170",
                        "CurrentAssets": "500",
                        "PropertyPlantEquipmentNet": "480",
                        "TotalAssets": "1300",
                        "ShortTermDebt": "110",
                        "CurrentPortionLongTermDebt": "70",
                        "CurrentLiabilities": "440",
                        "BondsPayable": "160",
                        "LongTermDebt": "240",
                        "TotalLiabilities": "960",
                        "RetainedEarnings": "-60",
                        "NoncontrollingInterests": "10",
                        "ShareholdersEquity": "330",
                        "SharesIssued": "95",
                        "TreasuryShares": "5",
                        "OperatingCashFlow": "80",
                        "DepreciationAmortization": "65",
                        "DividendsPaid": "10",
                        "TreasuryStockPurchase": "0",
                        "StockIssuanceProceeds": "0",
                    },
                },
            ],
        },
        {
            "name": "financial_services_sector_u4",
            "symbol": "BANKUS",
            "currency": "USD",
            "sector": "Financial Services",
            "asOfDate": "2026-07-01",
            "closeAsOf": "54.00",
            "splits": [],
            "years": [
                {
                    "periodEnd": "2025-12-31",
                    "filedDate": "2026-02-15",
                    "facts": {
                        "Revenue": "5000",
                        "GrossProfit": "3200",
                        "SellingGeneralAdmin": "1500",
                        "OperatingIncome": "1400",
                        "NetIncomeParent": "1050",
                        "EpsBasic": "5.25",
                        "CashAndEquivalents": "8000",
                        "AccountsReceivable": "1200",
                        "CurrentAssets": "15000",
                        "PropertyPlantEquipmentNet": "400",
                        "TotalAssets": "85000",
                        "CurrentLiabilities": "11000",
                        "LongTermDebt": "12000",
                        "TotalLiabilities": "74000",
                        "RetainedEarnings": "6500",
                        "ShareholdersEquity": "11000",
                        "SharesIssued": "210",
                        "TreasuryShares": "10",
                        "OperatingCashFlow": "1300",
                        "DepreciationAmortization": "120",
                        "DividendsPaid": "350",
                    },
                },
                {
                    "periodEnd": "2024-12-31",
                    "filedDate": "2025-02-15",
                    "facts": {
                        "Revenue": "4700",
                        "GrossProfit": "3000",
                        "SellingGeneralAdmin": "1450",
                        "OperatingIncome": "1250",
                        "NetIncomeParent": "940",
                        "EpsBasic": "4.70",
                        "CashAndEquivalents": "7500",
                        "AccountsReceivable": "1150",
                        "CurrentAssets": "14200",
                        "PropertyPlantEquipmentNet": "410",
                        "TotalAssets": "81000",
                        "CurrentLiabilities": "10500",
                        "LongTermDebt": "11500",
                        "TotalLiabilities": "70800",
                        "RetainedEarnings": "5800",
                        "ShareholdersEquity": "10200",
                        "SharesIssued": "210",
                        "TreasuryShares": "10",
                        "OperatingCashFlow": "1180",
                        "DepreciationAmortization": "115",
                        "DividendsPaid": "320",
                    },
                },
                {
                    "periodEnd": "2023-12-31",
                    "filedDate": "2024-02-15",
                    "facts": {
                        "Revenue": "4400",
                        "GrossProfit": "2800",
                        "SellingGeneralAdmin": "1400",
                        "OperatingIncome": "1150",
                        "NetIncomeParent": "860",
                        "EpsBasic": "4.30",
                        "CashAndEquivalents": "7000",
                        "AccountsReceivable": "1100",
                        "CurrentAssets": "13500",
                        "PropertyPlantEquipmentNet": "420",
                        "TotalAssets": "77000",
                        "CurrentLiabilities": "10000",
                        "LongTermDebt": "11000",
                        "TotalLiabilities": "67500",
                        "RetainedEarnings": "5180",
                        "ShareholdersEquity": "9500",
                        "SharesIssued": "210",
                        "TreasuryShares": "10",
                        "OperatingCashFlow": "1050",
                        "DepreciationAmortization": "110",
                        "DividendsPaid": "300",
                    },
                },
            ],
        },
    ]


def main() -> None:
    cases = build_cases()
    for case in cases:
        case["expected"] = compute_case_expected(case)
    out = Path(__file__).with_name("filed_metrics_golden_cases.json")
    with out.open("w", encoding="utf-8", newline="\n") as f:
        f.write(json.dumps({"cases": cases}, indent=2) + "\n")
    print(f"wrote {out} ({len(cases)} cases)")


if __name__ == "__main__":
    main()
