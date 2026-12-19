using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using KamatekCrm.Shared.Helpers;

namespace KamatekCrm.Shared.Models
{
    /// <summary>
    /// Akıllı Müşteri Not &amp; Takip Sistemi not kategorileri.
    /// </summary>
    public enum CustomerNoteCategory
    {
        General = 0,
        Call = 1,
        Technical = 2,
        Finance = 3,
        Warning = 4
    }

    public static class CustomerNoteCategoryHelper
    {
        public static readonly IReadOnlyList<CustomerNoteCategory> AllCategories = new[]
        {
            CustomerNoteCategory.General,
            CustomerNoteCategory.Call,
            CustomerNoteCategory.Technical,
            CustomerNoteCategory.Finance,
            CustomerNoteCategory.Warning
        };

        public static string GetDisplayName(CustomerNoteCategory category) => category switch
        {
            CustomerNoteCategory.Call => "Görüşme",
            CustomerNoteCategory.Technical => "Teknik",
            CustomerNoteCategory.Finance => "Finans",
            CustomerNoteCategory.Warning => "Uyarı",
            _ => "Genel"
        };

        public static CustomerNoteCategory Parse(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return CustomerNoteCategory.General;

            return Enum.TryParse<CustomerNoteCategory>(value.Trim(), ignoreCase: true, out var parsed)
                ? parsed
                : CustomerNoteCategory.General;
        }
    }

    /// <summary>
    /// Zengin müşteri notu, sabitleme, takip hatırlatması ve DMS belge bağlantısı.
    /// </summary>
    public class CustomerNote
    {
        [Key]
        public long Id { get; set; }

        [Required]
        public int CustomerId { get; set; }

        [ForeignKey(nameof(CustomerId))]
        public virtual Customer? Customer { get; set; }

        [Required]
        public CustomerNoteCategory Category { get; set; } = CustomerNoteCategory.General;

        [MaxLength(160)]
        public string? Title { get; set; }

        [Required]
        [MaxLength(4000)]
        public string Content { get; set; } = string.Empty;

        [MaxLength(400)]
        public string Tags { get; set; } = string.Empty;

        public string SearchText { get; set; } = string.Empty;

        public bool IsPinned { get; set; }

        public bool IsPrivate { get; set; }

        public DateTime? FollowUpAtUtc { get; set; }

        public bool IsFollowUpCompleted { get; set; }

        public DateTime? FollowUpCompletedAtUtc { get; set; }

        public int? LinkedServiceJobId { get; set; }

        public int? LinkedQuoteId { get; set; }

        public string? AttachedDocumentIdsJson { get; set; }

        /// <summary>
        /// Eski CustomerActivities (Type=NoteAdded) kaydından aktarıldıysa kaynak ID (idempotent göç kilidi).
        /// </summary>
        public int? LegacyActivityId { get; set; }

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

        [Required]
        [MaxLength(100)]
        public string CreatedBy { get; set; } = string.Empty;

        public DateTime? UpdatedAtUtc { get; set; }

        [MaxLength(100)]
        public string? UpdatedBy { get; set; }

        public bool IsDeleted { get; set; }

        public DateTime? DeletedAtUtc { get; set; }

        [MaxLength(100)]
        public string? DeletedBy { get; set; }

        public static string BuildSearchText(
            string? title,
            string? content,
            string? tags,
            CustomerNoteCategory category)
        {
            var combined = string.Join(
                " ",
                title ?? string.Empty,
                content ?? string.Empty,
                tags ?? string.Empty,
                CustomerNoteCategoryHelper.GetDisplayName(category),
                category.ToString());

            return CustomerValidationHelper.FoldForSearch(combined);
        }
    }
}
