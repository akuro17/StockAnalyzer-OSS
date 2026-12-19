using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>Optional checked persistence; the legacy manager's SaveAsync still logs and swallows errors.</summary>
public interface IPythonSettingsPersistence
{
    Task SaveCheckedAsync(CancellationToken ct = default);
}
