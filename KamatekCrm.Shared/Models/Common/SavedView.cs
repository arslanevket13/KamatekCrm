using System;
using System.ComponentModel.DataAnnotations;

namespace KamatekCrm.Shared.Models.Common
{
    /// <summary>
    /// Kullanıcının bir modüldeki filtre, sıralama ve kolon kombinasyonunu
    /// veritabanında saklayıp tek tıkla geri çağırabildiği kayıtlı görünüm.
    /// </summary>
    public class SavedView
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(80)]
        public string ModuleKey { get; set; } = string.Empty;

        [Required]
        [MaxLength(120)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(100)]
        public string OwnerUser { get; set; } = string.Empty;

        public string FilterJson { get; set; } = "{}";

        [MaxLength(80)]
        public string? SortColumn { get; set; }

        public bool SortDescending { get; set; } = true;

        public string ColumnsJson { get; set; } = "[]";

        public bool IsDefault { get; set; }

        public bool IsShared { get; set; } = true;

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    }
}
