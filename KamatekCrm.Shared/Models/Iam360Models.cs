using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KamatekCrm.Shared.Models
{
    /// <summary>
    /// Kullanıcı bazlı RBAC izin istisnası (Explicit Allow / Explicit Deny).
    /// </summary>
    public class UserPermissionOverride
    {
        public int Id { get; set; }
        public int UserId { get; set; }

        [Required]
        [MaxLength(64)]
        public string Permission { get; set; } = string.Empty;

        public bool IsAllowed { get; set; }

        [MaxLength(128)]
        public string UpdatedBy { get; set; } = string.Empty;

        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(UserId))]
        public virtual User User { get; set; } = null!;
    }

    /// <summary>
    /// Aktif ve geçmiş kullanıcı oturumları (WPF & Web API Force Logout / Denetim).
    /// </summary>
    public class UserSession
    {
        public long Id { get; set; }
        public int UserId { get; set; }

        [Required]
        [MaxLength(64)]
        public string SessionTokenHash { get; set; } = string.Empty;

        /// <summary>WPF | API</summary>
        [Required]
        [MaxLength(16)]
        public string ClientType { get; set; } = "WPF";

        [MaxLength(128)]
        public string? DeviceName { get; set; }

        [MaxLength(64)]
        public string? IpAddress { get; set; }

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime LastSeenAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? RevokedAtUtc { get; set; }

        [MaxLength(128)]
        public string? RevokedBy { get; set; }

        [ForeignKey(nameof(UserId))]
        public virtual User User { get; set; } = null!;
    }
}
