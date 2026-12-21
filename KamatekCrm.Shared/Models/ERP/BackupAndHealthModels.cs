using System;
using System.ComponentModel.DataAnnotations;

namespace KamatekCrm.Shared.Models
{
    /// <summary>
    /// Doğrulanmış yedekleme/geri yükleme geçmişi kaydı (AY1A).
    /// </summary>
    public class BackupHistoryRecord
    {
        public long Id { get; set; }
        public string FilePath { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
        public long SizeBytes { get; set; }

        /// <summary>Manual | Scheduled | PreRestore</summary>
        public string BackupType { get; set; } = "Manual";

        public string? MirrorPath { get; set; }
        public bool IntegrityVerified { get; set; }

        /// <summary>Verified | Restored | Failed</summary>
        public string Status { get; set; } = "Verified";

        public string? ErrorMessage { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Esnek anahtar-değer sistem otomasyon ayar tablosu (AY1A).
    /// DPAPI yerel bağlantı dosyasına dokunmaz.
    /// </summary>
    public class SystemAutomationSetting
    {
        [Key]
        public string Key { get; set; } = string.Empty;
        public string ValueJson { get; set; } = "{}";
        public string UpdatedBy { get; set; } = string.Empty;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    }
}
