using System;
using System.ComponentModel.DataAnnotations.Schema;

namespace KamatekCrm.Shared.Models
{
    /// <summary>
    /// Tedarikçi iletişim geçmişi (Telefon, WhatsApp, E-posta, Toplantı, Saha vb.).
    /// </summary>
    public class SupplierInteraction
    {
        public int Id { get; set; }
        public int SupplierId { get; set; }
        public int? ContactId { get; set; }

        /// <summary>Phone | WhatsApp | Email | Meeting | Site | Other</summary>
        public string Channel { get; set; } = "Phone";

        /// <summary>Outbound | Inbound</summary>
        public string Direction { get; set; } = "Outbound";

        /// <summary>PriceQuote | PaymentTerms | DeliveryConfirm | RmaFollowUp | Dispute | Info</summary>
        public string Outcome { get; set; } = "Info";

        public string Subject { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public DateTime? PromisedDateUtc { get; set; }
        public string? RelatedEntityType { get; set; }
        public int? RelatedEntityId { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(SupplierId))]
        public virtual Supplier Supplier { get; set; } = null!;

        [ForeignKey(nameof(ContactId))]
        public virtual SupplierContact? Contact { get; set; }
    }

    /// <summary>
    /// Tedarikçi takip hatırlatıcısı (Geri Arama, Ödeme Vadesi, Teslimat Kontrolü, Fiyat Güncelleme, RMA vb.).
    /// </summary>
    public class SupplierReminder
    {
        public int Id { get; set; }
        public int SupplierId { get; set; }
        public int? ContactId { get; set; }
        public string Title { get; set; } = string.Empty;

        /// <summary>CallBack | PaymentDue | DeliveryCheck | PriceUpdate | ContractRenewal | RmaReturn | Other</summary>
        public string ReminderType { get; set; } = "CallBack";

        public DateTime DueAtUtc { get; set; }

        /// <summary>Low | Normal | High | Critical</summary>
        public string Priority { get; set; } = "Normal";

        public string? Notes { get; set; }
        public bool IsCompleted { get; set; }
        public DateTime? CompletedAtUtc { get; set; }
        public string? CompletedBy { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(SupplierId))]
        public virtual Supplier Supplier { get; set; } = null!;

        [ForeignKey(nameof(ContactId))]
        public virtual SupplierContact? Contact { get; set; }
    }
}
