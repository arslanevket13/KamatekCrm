using System.Threading;
using System.Threading.Tasks;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// İletişim & Talepler form taslağı yerel deposu (append-only ActivityLogs tablosunu kirletmez).
/// </summary>
public interface IInteractionDraftStore
{
    Task SaveDraftAsync(int? userId, string draftJson, CancellationToken ct = default);
    Task<string> GetDraftAsync(int? userId, CancellationToken ct = default);
    Task ClearDraftAsync(int? userId, CancellationToken ct = default);
}
