using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using SkiaSharp;

namespace KamatekCrm.Services;

/// <summary>
/// SkiaSharp tabanlı logo medya servisi: .png/.jpg/.jpeg/.webp (max 10 MB) -> orantılı max 256x256 PNG,
/// SHA-256 özeti ile %ProgramData%\KamatekCRM\Media\Logos\{entityType}\ altına kaydeder.
/// </summary>
public sealed class LogoMediaService : ILogoMediaService
{
    private const int MaxDimension = 256;
    private const long MaxSourceBytes = 10L * 1024L * 1024L;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp"
    };

    private static readonly Dictionary<string, string> AllowedEntityTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Brand"] = "Brand",
        ["Product"] = "Product",
        ["Supplier"] = "Supplier"
    };

    private readonly string _mediaRoot;

    public LogoMediaService()
    {
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        _mediaRoot = Path.Combine(programData, "KamatekCRM");
    }

    // @anchor: logo-media-save-256px-png
    public async Task<Result<LogoMediaResult>> SaveLogoAsync(
        string entityType,
        int entityId,
        string sourceFilePath,
        CancellationToken ct = default)
    {
        if (entityId <= 0)
            return Result.Failure<LogoMediaResult>("Geçerli bir kayıt kimliği (entityId) gereklidir.");

        if (string.IsNullOrWhiteSpace(entityType) || !AllowedEntityTypes.TryGetValue(entityType.Trim(), out var normalizedType))
            return Result.Failure<LogoMediaResult>("Desteklenmeyen varlık türü. Yalnızca Brand, Product veya Supplier kullanılabilir.");

        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return Result.Failure<LogoMediaResult>("Kaynak logo dosyası bulunamadı.");

        var extension = Path.GetExtension(sourceFilePath);
        if (string.IsNullOrWhiteSpace(extension) || !AllowedExtensions.Contains(extension))
            return Result.Failure<LogoMediaResult>("Yalnızca .png, .jpg, .jpeg veya .webp dosyaları desteklenir.");

        var fileInfo = new FileInfo(sourceFilePath);
        if (fileInfo.Length <= 0 || fileInfo.Length > MaxSourceBytes)
            return Result.Failure<LogoMediaResult>("Logo dosyası 0 bayttan büyük ve en fazla 10 MB olmalıdır.");

        try
        {
            FileSecurityValidator.ValidateImage(sourceFilePath);
        }
        catch (Exception ex)
        {
            return Result.Failure<LogoMediaResult>($"Görsel güvenlik doğrulaması başarısız: {ex.Message}");
        }

        try
        {
            var result = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();

                using var sourceBitmap = SKBitmap.Decode(sourceFilePath);
                if (sourceBitmap is null || sourceBitmap.Width <= 0 || sourceBitmap.Height <= 0)
                    return Result.Failure<LogoMediaResult>("Görsel dosyası çözümlenemedi.");

                SKBitmap targetBitmap = sourceBitmap;
                SKBitmap? resizedBitmap = null;
                try
                {
                    if (sourceBitmap.Width > MaxDimension || sourceBitmap.Height > MaxDimension)
                    {
                        var ratio = Math.Min(
                            (double)MaxDimension / sourceBitmap.Width,
                            (double)MaxDimension / sourceBitmap.Height);
                        var newWidth = Math.Max(1, (int)Math.Round(sourceBitmap.Width * ratio));
                        var newHeight = Math.Max(1, (int)Math.Round(sourceBitmap.Height * ratio));
                        resizedBitmap = sourceBitmap.Resize(new SKImageInfo(newWidth, newHeight), SKFilterQuality.High);
                        if (resizedBitmap is not null)
                        {
                            targetBitmap = resizedBitmap;
                        }
                    }

                    using var skImage = SKImage.FromBitmap(targetBitmap);
                    using var encoded = skImage.Encode(SKEncodedImageFormat.Png, 100);
                    if (encoded is null)
                        return Result.Failure<LogoMediaResult>("Logo PNG formatına dönüştürülemedi.");

                    var pngBytes = encoded.ToArray();
                    var sha256 = Convert.ToHexString(SHA256.HashData(pngBytes)).ToLowerInvariant();
                    var targetDir = Path.Combine(_mediaRoot, "Media", "Logos", normalizedType);
                    Directory.CreateDirectory(targetDir);

                    // Aynı entityId için eski logo dosyalarını temizle (disk şişmesini önle)
                    DeleteEntityFilesSafe(targetDir, entityId);

                    var fileName = $"{entityId}_{sha256[..12]}.png";
                    var fullPath = Path.Combine(targetDir, fileName);
                    File.WriteAllBytes(fullPath, pngBytes);

                    var relativePath = $"Media/Logos/{normalizedType}/{fileName}";
                    return Result.Success(new LogoMediaResult(relativePath, sha256, pngBytes.LongLength));
                }
                finally
                {
                    resizedBitmap?.Dispose();
                }
            }, ct);

            return result;
        }
        catch (OperationCanceledException)
        {
            return Result.Failure<LogoMediaResult>("Logo kaydetme işlemi iptal edildi.");
        }
        catch (Exception ex)
        {
            return Result.Failure<LogoMediaResult>($"Logo kaydedilemedi: {ex.Message}");
        }
    }

    public Task<Result> DeleteLogoAsync(string entityType, int entityId, CancellationToken ct = default)
    {
        if (entityId <= 0 || string.IsNullOrWhiteSpace(entityType) || !AllowedEntityTypes.TryGetValue(entityType.Trim(), out var normalizedType))
            return Task.FromResult(Result.Success());

        ct.ThrowIfCancellationRequested();
        var targetDir = Path.Combine(_mediaRoot, "Media", "Logos", normalizedType);
        DeleteEntityFilesSafe(targetDir, entityId);
        return Task.FromResult(Result.Success());
    }

    public string? ResolveProductDisplayLogoPath(string? productLogoPath, string? brandLogoPath)
    {
        if (!string.IsNullOrWhiteSpace(productLogoPath))
            return productLogoPath.Trim();

        if (!string.IsNullOrWhiteSpace(brandLogoPath))
            return brandLogoPath.Trim();

        return null;
    }

    public string? ResolveAbsoluteLogoPath(string? storedPath)
    {
        if (string.IsNullOrWhiteSpace(storedPath))
            return null;

        try
        {
            string fullPath;
            if (Path.IsPathRooted(storedPath))
            {
                fullPath = Path.GetFullPath(storedPath);
            }
            else
            {
                var normalized = storedPath.Trim().Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                fullPath = Path.GetFullPath(Path.Combine(_mediaRoot, normalized));
                var rootFull = Path.GetFullPath(_mediaRoot);
                if (!fullPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                    return null;
            }

            return File.Exists(fullPath) ? fullPath : null;
        }
        catch
        {
            return null;
        }
    }

    private static void DeleteEntityFilesSafe(string targetDir, int entityId)
    {
        if (!Directory.Exists(targetDir))
            return;

        try
        {
            var pattern = $"{entityId}_*.png";
            foreach (var file in Directory.GetFiles(targetDir, pattern))
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                    // Dosya başka bir önizlemede açık olsa bile yeni dosya farklı hash ile yazılır.
                }
            }
        }
        catch
        {
            // Dizin tarama hatası kayıt akışını kesmez.
        }
    }
}
