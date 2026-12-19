using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KamatekCrm.Shared.Models
{
    /// <summary>
    /// İletişim / Talep kaydına eklenen dosya ve görseller (SHA-256 doğrulamalı, soft-delete).
    /// </summary>
    public class CustomerInteractionAttachment
    {
        public long Id { get; set; }
        public int InteractionId { get; set; }

        [Required]
        [MaxLength(260)]
        public string FileName { get; set; } = string.Empty;

        [Required]
        [MaxLength(500)]
        public string RelativePath { get; set; } = string.Empty;

        [MaxLength(100)]
        public string MimeType { get; set; } = "application/octet-stream";

        public long SizeBytes { get; set; }

        [MaxLength(64)]
        public string Sha256 { get; set; } = string.Empty;

        [MaxLength(128)]
        public string UploadedBy { get; set; } = string.Empty;

        public DateTime UploadedAtUtc { get; set; } = DateTime.UtcNow;
        public bool IsDeleted { get; set; }

        [ForeignKey(nameof(InteractionId))]
        public virtual CustomerInteraction Interaction { get; set; } = null!;
    }
}
