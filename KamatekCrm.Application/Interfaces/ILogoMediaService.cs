using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record LogoMediaResult(
    string StoredPath,
    string Sha256,
    long SizeBytes);

/// <summary>
/// Marka, Ürün ve Tedarikçi logolarını doğrulayan, max 256x256 PNG olarak kaydeden ve çözümleyen medya servisi.
/// </summary>
public interface ILogoMediaService
{
    /// <summary>
    /// Kaynak görseli doğrular (.png/.jpg/.jpeg/.webp, max 10 MB), orantılı max 256x256 PNG'ye dönüştürür,
    /// SHA-256 hesaplar ve ortak medya dizinine kaydeder.
    /// </summary>
    Task<Result<LogoMediaResult>> SaveLogoAsync(
        string entityType,
        int entityId,
        string sourceFilePath,
        CancellationToken ct = default);

    /// <summary>
    /// İlgili varlığa ait kaydedilmiş logo dosyalarını diskten temizler.
    /// </summary>
    Task<Result> DeleteLogoAsync(
        string entityType,
        int entityId,
        CancellationToken ct = default);

    /// <summary>
    /// Ürün logosu varsa onu, yoksa Marka logosunu, ikisi de yoksa null (monogram fallback) döner.
    /// </summary>
    string? ResolveProductDisplayLogoPath(string? productLogoPath, string? brandLogoPath);

    /// <summary>
    /// Veritabanında saklanan göreli logo yolunu diskteki tam yola çevirir (dosya yoksa null döner).
    /// </summary>
    string? ResolveAbsoluteLogoPath(string? storedPath);
}
