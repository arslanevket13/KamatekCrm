using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace KamatekCrm.Services
{
    public sealed record RepairComparePair(
        int ServiceJobId,
        string? BeforePhotoPath,
        string? AfterPhotoPath,
        DateTime? BeforeCapturedAtLocal,
        DateTime? AfterCapturedAtLocal,
        string StatusMessage)
    {
        public bool HasBefore => !string.IsNullOrWhiteSpace(BeforePhotoPath);
        public bool HasAfter => !string.IsNullOrWhiteSpace(AfterPhotoPath);
        public bool CanCompare => HasBefore && HasAfter;
    }

    public interface IRepairCompareService
    {
        Task<RepairComparePair> ResolveLatestPairAsync(int serviceJobId, CancellationToken ct = default);
        string? CreateSideBySideCompositePng(string beforePath, string afterPath, string outputPath);
    }

    /// <summary>
    /// Onarım öncesi / sonrası (IntakePhoto vs RepairProof/DeliveryPhoto) kanıt çözümleyicisi.
    /// Tüm yollar EvidenceStorageHelper.GetPortableRoot() altında path-traversal, uzantı ve 15 MB boyut kontrolünden geçirilir.
    /// </summary>
    // @anchor: repair-compare-service-h1a
    public sealed class RepairCompareService : IRepairCompareService
    {
        public const long MaxImageBytes = 15L * 1024L * 1024L; // 15 MB

        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".webp"
        };

        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

        public RepairCompareService(IDbContextFactory<AppDbContext> dbContextFactory)
        {
            _dbContextFactory = dbContextFactory;
        }

        public async Task<RepairComparePair> ResolveLatestPairAsync(int serviceJobId, CancellationToken ct = default)
        {
            if (serviceJobId <= 0)
            {
                return new RepairComparePair(serviceJobId, null, null, null, null, "Geçerli bir servis işi seçilmedi.");
            }

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var evidenceList = await context.ServiceJobEvidence
                .AsNoTracking()
                .Where(e => e.ServiceJobId == serviceJobId && !e.IsDeleted)
                .OrderByDescending(e => e.CapturedAtUtc)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var root = Path.GetFullPath(EvidenceStorageHelper.GetPortableRoot());

            var before = evidenceList.FirstOrDefault(e =>
                string.Equals(e.Kind, ServiceJobEvidenceKind.IntakePhoto, StringComparison.OrdinalIgnoreCase) &&
                ValidatePhotoPath(root, e.RelativePath) != null);

            var after = evidenceList.FirstOrDefault(e =>
                (string.Equals(e.Kind, ServiceJobEvidenceKind.RepairProof, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(e.Kind, ServiceJobEvidenceKind.DeliveryPhoto, StringComparison.OrdinalIgnoreCase)) &&
                ValidatePhotoPath(root, e.RelativePath) != null);

            var beforeFull = before != null ? ValidatePhotoPath(root, before.RelativePath) : null;
            var afterFull = after != null ? ValidatePhotoPath(root, after.RelativePath) : null;

            string status;
            if (beforeFull != null && afterFull != null)
                status = "Önce ve sonra kanıt fotoğrafları karşılaştırmaya hazır.";
            else if (beforeFull != null)
                status = "Giriş fotoğrafı mevcut; onarım sonrası (RepairProof) fotoğrafı henüz eklenmemiş.";
            else if (afterFull != null)
                status = "Onarım sonrası fotoğrafı mevcut; giriş (IntakePhoto) fotoğrafı henüz eklenmemiş.";
            else
                status = "Bu iş emri için geçerli giriş veya onarım sonrası fotoğrafı bulunamadı.";

            return new RepairComparePair(
                serviceJobId,
                beforeFull,
                afterFull,
                before?.CapturedAtUtc.ToLocalTime(),
                after?.CapturedAtUtc.ToLocalTime(),
                status);
        }

        public string? CreateSideBySideCompositePng(string beforePath, string afterPath, string outputPath)
        {
            if (string.IsNullOrWhiteSpace(beforePath) || string.IsNullOrWhiteSpace(afterPath) || string.IsNullOrWhiteSpace(outputPath))
                return null;

            var root = Path.GetFullPath(EvidenceStorageHelper.GetPortableRoot());
            if (!IsAllowedImageFile(beforePath) || !IsAllowedImageFile(afterPath))
                return null;

            // Dış yollar değilse root sınırı doğrulaması korunur
            if (Path.GetFullPath(beforePath).StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
                !File.Exists(beforePath))
                return null;

            try
            {
                using var leftBmp = SKBitmap.Decode(beforePath);
                using var rightBmp = SKBitmap.Decode(afterPath);
                if (leftBmp == null || rightBmp == null) return null;

                const int paneW = 600;
                const int paneH = 450;
                const int gap = 12;
                const int labelBar = 32;
                int totalW = paneW * 2 + gap;
                int totalH = paneH + labelBar;

                using var surface = SKSurface.Create(new SKImageInfo(totalW, totalH));
                var canvas = surface.Canvas;
                canvas.Clear(new SKColor(15, 23, 42));

                DrawContained(canvas, leftBmp, new SKRect(0, 0, paneW, paneH));
                DrawContained(canvas, rightBmp, new SKRect(paneW + gap, 0, totalW, paneH));

                using var textPaint = new SKPaint
                {
                    Color = SKColors.White,
                    IsAntialias = true,
                    TextSize = 16
                };
                canvas.DrawText("Giriş / Önce", 12, paneH + 22, textPaint);
                canvas.DrawText("Teslim / Sonra", paneW + gap + 12, paneH + 22, textPaint);

                var dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                using var img = surface.Snapshot();
                using var data = img.Encode(SKEncodedImageFormat.Png, 90);
                using var fs = File.Open(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
                data.SaveTo(fs);
                return outputPath;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[RepairCompareService] Composite PNG hatası: {ex.Message}");
                return null;
            }
        }

        private static string? ValidatePhotoPath(string portableRoot, string? relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return null;
            if (relativePath.Contains("..", StringComparison.Ordinal)) return null;

            try
            {
                var combined = Path.Combine(portableRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
                var full = Path.GetFullPath(combined);

                var normalizedRoot = portableRoot.EndsWith(Path.DirectorySeparatorChar)
                    ? portableRoot
                    : portableRoot + Path.DirectorySeparatorChar;

                if (!full.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                    return null;

                return IsAllowedImageFile(full) ? full : null;
            }
            catch
            {
                return null;
            }
        }

        private static bool IsAllowedImageFile(string fullPath)
        {
            if (!File.Exists(fullPath)) return false;
            var ext = Path.GetExtension(fullPath);
            if (!AllowedExtensions.Contains(ext)) return false;

            var info = new FileInfo(fullPath);
            return info.Length > 0 && info.Length <= MaxImageBytes;
        }

        private static void DrawContained(SKCanvas canvas, SKBitmap bitmap, SKRect target)
        {
            if (bitmap.Width <= 0 || bitmap.Height <= 0) return;

            float scale = Math.Min(target.Width / bitmap.Width, target.Height / bitmap.Height);
            float drawW = bitmap.Width * scale;
            float drawH = bitmap.Height * scale;
            float left = target.Left + (target.Width - drawW) / 2f;
            float top = target.Top + (target.Height - drawH) / 2f;

            canvas.DrawBitmap(bitmap, new SKRect(left, top, left + drawW, top + drawH));
        }
    }
}
