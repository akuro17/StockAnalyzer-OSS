using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.UserSeries;

namespace StockAnalyzer.Core.Interfaces;

/// <summary>
/// Joins the bars of an incoming file into an existing daily series at a date or a position. Pure: no file, no clock, no state.
/// <see cref="Preview"/> and <see cref="Merge"/> run the same plan, so they always agree.
/// </summary>
public interface IUserSeriesMergeEngine
{
    /// <summary>
    /// What <see cref="Merge"/> would do with the same arguments. <paramref name="existing"/> must be in strictly ascending date order (an empty list is a new series);
    /// an existing series that is not is refused as <see cref="UserSeriesErrorCode.ExistingSeriesReadFailed"/>, never merged.
    /// </summary>
    UserSeriesMergePreview Preview(IReadOnlyList<CandleData> existing, IReadOnlyList<CandleData> incoming, UserSeriesInsertOptions options);

    /// <summary>The merge itself: the preview and, when it can be applied, the resulting bars in strictly ascending date order.</summary>
    UserSeriesMergeResult Merge(IReadOnlyList<CandleData> existing, IReadOnlyList<CandleData> incoming, UserSeriesInsertOptions options);
}
