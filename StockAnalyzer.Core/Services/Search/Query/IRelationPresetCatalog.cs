using System.Collections.Generic;
using StockAnalyzer.Core.Models.Templates;

namespace StockAnalyzer.Core.Services.Search.Query;

public interface IRelationPresetCatalog
{
    IReadOnlyList<SearchQueryTemplate> GetPresets();

    bool TryGetByPresetId(string presetId, out SearchQueryTemplate? template);
}