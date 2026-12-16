using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.Search;

/// <summary>
/// Initial built-in structured tag vocabulary (30 terms across 3 axes).
/// External imports may extend or replace these terms at runtime.
/// </summary>
public static class StructuredTagVocabulary
{
    public static readonly ImmutableArray<string> ThemeTags = ImmutableArray.Create(
        "ai_datacenter",
        "semiconductor",
        "power_grid",
        "renewable_energy",
        "ev_battery",
        "defense",
        "robotics",
        "inbound_tourism",
        "dx_cloud",
        "cybersecurity",
        "biotech_pharma",
        "aging_society",
        "aluminum",
        "copper_resources",
        "real_estate_reit",
        "shareholder_return");

    public static readonly ImmutableArray<string> ValueChainTags = ImmutableArray.Create(
        "upstream",
        "midstream",
        "downstream",
        "infrastructure_enabler");

    public static readonly ImmutableArray<string> SensitivityTags = ImmutableArray.Create(
        "fx_usdjpy",
        "fx_eurjpy",
        "interest_rate_jpy",
        "interest_rate_usd",
        "crude_oil",
        "aluminum_price",
        "copper_price",
        "lng_power_cost",
        "cpi_inflation",
        "inbound_demand");
}