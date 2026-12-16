namespace StockAnalyzer.Core.Models.Search;

public enum KnowledgeLayerScope
{
    Base,
    Override
}

public enum KnowledgeQueryLayerScope
{
    Effective,
    Base,
    Override
}

public enum RelationValueUnit
{
    None,
    Ratio,
    Jpy,
    Usd,
    Count
}

public enum RelationDirection
{
    Outbound,
    Inbound,
    Both
}

public enum ZeroMatchReason
{
    DataInsufficient,
    OutOfScope,
    Unregistered,
    NotMentioned
}

public enum StructuredTagAxis
{
    Theme,
    ValueChain,
    Sensitivity
}

public enum EntityKind
{
    Other = 0,
    GroupOrBrand = 1,
    UnlistedCompany = 2,
    ListedCompany = 3
}

public enum KnowledgeStoreStatus
{
    Ok,
    Missing,
    Corrupt,
    UnsupportedVersion
}