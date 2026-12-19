using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KamatekCrm.Shared.Models
{
    /// <summary>
    /// Tahsilat (Payment) hareketinin hangi Borç (Debt) hareketlerini ne kadar kapattığını izleyen mahsup satırı.
    /// Append-only: storno durumunda silinmez, IsReversed = true işaretlenir.
    /// </summary>
    public class TransactionAllocation
    {
        [Key]
        public long Id { get; set; }

        [Required]
        public int CustomerId { get; set; }

        [Required]
        public int PaymentTransactionId { get; set; }

        [Required]
        public int DebtTransactionId { get; set; }

        [Column(TypeName = "numeric(18,2)")]
        public decimal AllocatedAmount { get; set; }

        [Column(TypeName = "numeric(18,2)")]
        public decimal DiscountApplied { get; set; }

        public DateTime AllocatedAtUtc { get; set; } = DateTime.UtcNow;

        public bool IsReversed { get; set; }
    }
}
