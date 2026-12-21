using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KamatekCrm.Services.SitePlan
{
    public interface ISitePlanStorageService
    {
        string BaseDirectory { get; }
        string GetPlanFilePath(string key);
        string GetExportPngFilePath(string key);
        Task<string> SavePlanAsync(string key, SitePlanDocument document, CancellationToken cancellationToken = default);
        Task<SitePlanDocument?> LoadPlanAsync(string key, CancellationToken cancellationToken = default);
        Task<string> SaveExportPngAsync(string key, byte[] pngBytes, CancellationToken cancellationToken = default);
    }

    // @anchor: sp1a-siteplan-storage
    public sealed class SitePlanStorageService : ISitePlanStorageService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public string BaseDirectory { get; }

        public SitePlanStorageService()
            : this(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KamatekCRM",
                "SitePlans"))
        {
        }

        public SitePlanStorageService(string baseDirectory)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory))
                throw new ArgumentException("Klasör yolu boş olamaz.", nameof(baseDirectory));

            BaseDirectory = Path.GetFullPath(baseDirectory);
        }

        public static string SanitizeKey(string? key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return "draft-default";

            var invalid = Path.GetInvalidFileNameChars();
            var builder = new StringBuilder(key.Length);
            foreach (var ch in key.Trim())
            {
                if (invalid.Contains(ch) || ch == '/' || ch == '\\' || ch == ':' || ch == '.')
                    builder.Append('-');
                else if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_')
                    builder.Append(ch);
                else
                    builder.Append('-');
            }

            var cleaned = builder.ToString().Trim('-', '_');
            if (string.IsNullOrWhiteSpace(cleaned))
                return "draft-default";

            return cleaned.Length > 80 ? cleaned[..80] : cleaned;
        }

        public string GetPlanFilePath(string key) =>
            EnsureInsideBaseDirectory($"{SanitizeKey(key)}.siteplan.json");

        public string GetExportPngFilePath(string key) =>
            EnsureInsideBaseDirectory($"{SanitizeKey(key)}.siteplan.png");

        public async Task<string> SavePlanAsync(string key, SitePlanDocument document, CancellationToken cancellationToken = default)
        {
            if (document is null)
                throw new ArgumentNullException(nameof(document));

            Directory.CreateDirectory(BaseDirectory);
            document.UpdatedAtUtc = DateTime.UtcNow;

            var targetPath = GetPlanFilePath(key);
            var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

            var json = JsonSerializer.Serialize(document, JsonOptions);
            await File.WriteAllTextAsync(tempPath, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);

            return targetPath;
        }

        public async Task<SitePlanDocument?> LoadPlanAsync(string key, CancellationToken cancellationToken = default)
        {
            var targetPath = GetPlanFilePath(key);
            if (!File.Exists(targetPath))
                return null;

            var json = await File.ReadAllTextAsync(targetPath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<SitePlanDocument>(json, JsonOptions);
        }

        public async Task<string> SaveExportPngAsync(string key, byte[] pngBytes, CancellationToken cancellationToken = default)
        {
            if (pngBytes is null || pngBytes.Length == 0)
                throw new ArgumentException("PNG verisi boş olamaz.", nameof(pngBytes));

            Directory.CreateDirectory(BaseDirectory);
            var targetPath = GetExportPngFilePath(key);
            var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

            await File.WriteAllBytesAsync(tempPath, pngBytes, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);

            return targetPath;
        }

        private string EnsureInsideBaseDirectory(string fileName)
        {
            var combined = Path.GetFullPath(Path.Combine(BaseDirectory, fileName));
            var baseWithSep = BaseDirectory.EndsWith(Path.DirectorySeparatorChar)
                ? BaseDirectory
                : BaseDirectory + Path.DirectorySeparatorChar;

            if (!combined.StartsWith(baseWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Geçersiz dosya yolu tespit edildi.");

            return combined;
        }
    }
}
