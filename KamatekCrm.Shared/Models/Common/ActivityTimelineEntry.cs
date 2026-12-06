using System;
using System.ComponentModel.DataAnnotations;

namespace KamatekCrm.Shared.Models.Common
{
    /// <summary>
    /// Değiştirilemez (append-only) evrensel zaman çizelgesi kaydı.
    /// Tüm varlıklara (ServiceJob, Customer, Quote, Interaction, PurchaseOrder vb.) bağlanır.
    /// </summary>
    public class ActivityTimelineEntry
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(64)]
        public string EntityType { get; set; } = string.Empty;

        public int EntityId { get; set; }

        public DateTime OccurredAtUtc { get; set; } = DateTime.UtcNow;

        public int? ActorUserId { get; set; }

        [Required]
        [MaxLength(100)]
        public string ActorUsername { get; set; } = "Sistem";

        [Required]
        [MaxLength(64)]
        public string ActionType { get; set; } = "Note";

        [Required]
        [MaxLength(1000)]
        public string Summary { get; set; } = string.Empty;

        [MaxLength(1000)]
        public string? Reason { get; set; }

        public string? RevisionDiffJson { get; set; }

        [MaxLength(500)]
        public string? AttachmentPath { get; set; }

        [MaxLength(64)]
        public string? CorrelationId { get; set; }
    }
}
