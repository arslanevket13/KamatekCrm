using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KamatekCrm.Shared.Models
{
    public static class PaymentInstrumentType
    {
        public const string Check = "Check";
        public const string PromissoryNote = "PromissoryNote";

        public static string GetDisplayName(string? type) => type switch
        {
            PromissoryNote => "Senet",
            _ => "Çek"
        };
    }

    public static class PaymentInstrumentStatus
    {
        public const string Portfolio = "Portfolio";
        public const string Deposited = "Deposited";
        public const string Cleared = "Cleared";
        public const string Bounced = "Bounced";
        public const string Returned = "Returned";

        public static string GetDisplayName(string? status) => status switch
        {
            Deposited => "Bankada",
            Cleared => "Tahsil Edildi",
            Bounced => "Karşılıksız",
            Returned => "İade Edildi",
            _ => "Portföyde"
        };
    }

    /// <summary>
    /// Müşteri Çek / Senet Portföyü kaydı (tahsil edilene kadar kasa geliri yazmaz; Cleared anında kasaya aktarılır).
    /// </summary>
    public class CustomerPaymentInstrument
    {
        [Key]
        public long Id { get; set; }

        [Required]
        public int CustomerId { get; set; }

        [ForeignKey(nameof(CustomerId))]
        public virtual Customer? Customer { get; set; }

        public int? LinkedTransactionId { get; set; }

        [Required]
        [MaxLength(20)]
        public string InstrumentType { get; set; } = PaymentInstrumentType.Check;

        [Required]
        [MaxLength(64)]
        public string DocumentNumber { get; set; } = string.Empty;

        [MaxLength(120)]
        public string? BankName { get; set; }

        [MaxLength(120)]
        public string? BranchName { get; set; }

        [MaxLength(160)]
        public string? DrawerName { get; set; }

        [Column(TypeName = "numeric(18,2)")]
        public decimal Amount { get; set; }

        public DateTime IssueDateUtc { get; set; } = DateTime.UtcNow;

        public DateTime DueDateUtc { get; set; } = DateTime.UtcNow;

        [Required]
        [MaxLength(24)]
        public string Status { get; set; } = PaymentInstrumentStatus.Portfolio;

        [MaxLength(300)]
        public string? StatusNote { get; set; }

        public int? ClearedCashTransactionId { get; set; }

        public long? ReceiptDocumentId { get; set; }

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

        [Required]
        [MaxLength(100)]
        public string CreatedBy { get; set; } = string.Empty;

        public DateTime? UpdatedAtUtc { get; set; }

        public bool IsDeleted { get; set; }
    }
}
