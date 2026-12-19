using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Interfaces;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// %LocalAppData%\KamatekCRM\Drafts\interaction_{userId}.json tabanlı güvenli taslak deposu.
/// </summary>
public sealed class LocalFileInteractionDraftStore : IInteractionDraftStore
{
    private readonly string _draftsDir;

    public LocalFileInteractionDraftStore()
    {
        _draftsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KamatekCRM",
            "Drafts");
    }

    public async Task SaveDraftAsync(int? userId, string draftJson, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_draftsDir);
        var path = GetPath(userId);
        await File.WriteAllTextAsync(path, draftJson ?? string.Empty, Encoding.UTF8, ct);
    }

    public async Task<string> GetDraftAsync(int? userId, CancellationToken ct = default)
    {
        var path = GetPath(userId);
        if (!File.Exists(path))
            return string.Empty;

        return await File.ReadAllTextAsync(path, Encoding.UTF8, ct);
    }

    public Task ClearDraftAsync(int? userId, CancellationToken ct = default)
    {
        var path = GetPath(userId);
        if (File.Exists(path))
        {
            try
            {
                File.Delete(path);
            }
            catch
            {
                // Dosya başka bir işlemde kilitliyse sessiz geçilir.
            }
        }
        return Task.CompletedTask;
    }

    private string GetPath(int? userId)
    {
        var safeId = userId.HasValue && userId.Value > 0 ? userId.Value.ToString() : "anonymous";
        return Path.Combine(_draftsDir, $"interaction_{safeId}.json");
    }
}
