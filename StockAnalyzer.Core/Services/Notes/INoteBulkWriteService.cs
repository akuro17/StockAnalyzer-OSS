using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>Bulk upsert path for external note writers (<c>sa_upsert_notes_bulk</c>).</summary>
public interface INoteBulkWriteService
{
    Task<NoteBulkResult> UpsertAsync(NoteBulkRequest request, string? clientName, CancellationToken ct = default);
}
