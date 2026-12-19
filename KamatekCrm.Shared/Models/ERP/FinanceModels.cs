using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KamatekCrm.Shared.Models
{
    // @anchor: finance-treasury-entities
    public class FinancialAccount
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(120)]
        public string Name { get; set; } = string.Empty;

        /// <summary>Cash, Bank, Pos</summary>
        [Required]
        [MaxLength(32)]
        public string AccountType { get; set; } = "Cash";

        [Required]
        [MaxLength(8)]
        public string Currency { get; set; } = "TRY";

        public decimal OpeningBalance { get; set; }
        public bool IsDefault { get; set; }
        public bool IsActive { get; set; } = true;
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public class CashDayClosing
    {
        public int Id { get; set; }
        public DateOnly ClosingDateLocal { get; set; }
        public int? AccountId { get; set; }
        public decimal OpeningBalance { get; set; }
        public decimal ExpectedCash { get; set; }
        public decimal CountedCash { get; set; }
        public decimal Variance { get; set; }
        public decimal CardTotal { get; set; }
        public decimal BankTotal { get; set; }
        public decimal ExpenseTotal { get; set; }

        [MaxLength(500)]
        public string? Notes { get; set; }

        public bool IsLocked { get; set; } = true;

        [Required]
        [MaxLength(128)]
        public string ClosedBy { get; set; } = "Sistem";

        public DateTime ClosedAtUtc { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(AccountId))]
        public virtual FinancialAccount? Account { get; set; }
    }

    public class RecurringExpense
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(160)]
        public string Title { get; set; } = string.Empty;

        [Required]
        [MaxLength(80)]
        public string Category { get; set; } = "Genel";

        public decimal Amount { get; set; }
        public int? AccountId { get; set; }
        public int DayOfMonth { get; set; } = 1;
        public DateTime? LastPostedDateUtc { get; set; }
        public bool IsActive { get; set; } = true;

        [Required]
        [MaxLength(128)]
        public string CreatedBy { get; set; } = "Sistem";

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

        [ForeignKey(nameof(AccountId))]
        public virtual FinancialAccount? Account { get; set; }
    }
}
