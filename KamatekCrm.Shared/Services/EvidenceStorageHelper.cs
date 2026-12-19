using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KamatekCrm.Shared.Services
{
    public static class EvidenceStorageHelper
    {
        public static string GetPortableRoot()
        {
            var baseDir = AppContext.BaseDirectory;
            try
            {
                var probeDir = Path.Combine(baseDir, "Storage");
                Directory.CreateDirectory(probeDir);
                return baseDir;
            }
            catch
            {
                var fallback = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "KamatekCRM");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }

        public static string ResolveFullPath(string? pathOrRelative)
        {
            if (string.IsNullOrWhiteSpace(pathOrRelative))
                return string.Empty;

            if (Path.IsPathRooted(pathOrRelative))
                return pathOrRelative;

            var normalized = pathOrRelative.Replace('/', Path.DirectorySeparatorChar);
            var primary = Path.Combine(AppContext.BaseDirectory, normalized);
            if (File.Exists(primary))
                return primary;

            var fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KamatekCRM",
                normalized);
            if (File.Exists(fallback))
                return fallback;

            return primary;
        }

        public static string ComputeSha256Hex(byte[] bytes)
        {
            var hash = SHA256.HashData(bytes);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        public static string SaveJobEvidenceBytes(int jobId, byte[] bytes, string? originalFileName)
        {
            var ext = Path.GetExtension(originalFileName ?? ".png");
            if (string.IsNullOrWhiteSpace(ext) || ext.Length > 10)
                ext = ".png";
            ext = ext.ToLowerInvariant();

            var rawStem = Path.GetFileNameWithoutExtension(originalFileName ?? "kanit");
            var slugBuilder = new StringBuilder(32);
            foreach (var ch in rawStem)
            {
                if (char.IsLetterOrDigit(ch) && ch < 128)
                    slugBuilder.Append(char.ToLowerInvariant(ch));
                else if (ch is '-' or '_' or ' ')
                    slugBuilder.Append('_');
                if (slugBuilder.Length >= 24)
                    break;
            }
            var slug = slugBuilder.ToString().Trim('_');
            if (string.IsNullOrEmpty(slug))
                slug = "kanit";

            var datePrefix = DateTime.UtcNow.ToString("yyyyMMdd");
            var shortGuid = Guid.NewGuid().ToString("N")[..12];
            var fileName = $"{datePrefix}_{shortGuid}_{slug}{ext}";
            var relativePath = $"Storage/Evidence/Jobs/{jobId}/{fileName}";

            var root = GetPortableRoot();
            var fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllBytes(fullPath, bytes);
            return relativePath;
        }
    }
}
