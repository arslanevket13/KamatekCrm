using System;
using System.ComponentModel.DataAnnotations.Schema;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.Shared.Models
{
    public class SalesOrder
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
        public int? WarehouseId { get; set; }
        public string OrderNumber { get; set; } = string.Empty;
        /// <summary>
        /// İstemcinin bir satış denemesi için ürettiği benzersiz anahtar.
        /// Ağ tekrarı veya çift tıklamanın ikinci satış oluşturmasını engeller.
        /// </summary>
        public string? IdempotencyKey { get; set; }
        public DateTime Date { get; set; } = DateTime.UtcNow;
        public string PaymentMethod { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public decimal SubTotal { get; set; }
        public decimal DiscountTotal { get; set; }
        public decimal TaxTotal { get; set; }
        public decimal TotalAmount { get; set; }
        public string Notes { get; set; } = string.Empty;
        public SalesOrderStatus Status { get; set; } = SalesOrderStatus.Completed;
        
        /// <summary>
        /// Fiş tekrar yazdırıldı mı?
        /// </summary>
        public bool IsReprinted { get; set; }
        
        /// <summary>
        /// Kaç kez yazdırıldı
        /// </summary>
        public int PrintCount { get; set; }
        
        public virtual Customer? Customer { get; set; }
        public virtual Warehouse? Warehouse { get; set; }
        public virtual System.Collections.Generic.ICollection<SalesOrderItem> Items { get; set; } = new System.Collections.Generic.List<SalesOrderItem>();
        public virtual System.Collections.Generic.ICollection<SalesOrderPayment> Payments { get; set; } = new System.Collections.Generic.List<SalesOrderPayment>();
    }

    public class SalesOrderItem
    {
        public int Id { get; set; }
        public int SalesOrderId { get; set; }
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal DiscountPercent { get; set; }
        public decimal DiscountAmount { get; set; }
        public int TaxRate { get; set; }
        public decimal LineTotal { get; set; }
        public virtual SalesOrder SalesOrder { get; set; } = null!;
    }

    /// <summary>
    /// Split-payment kaydı — bir SalesOrder'a birden fazla ödeme yöntemi
    /// </summary>
    public class SalesOrderPayment
    {
        public int Id { get; set; }
        public int SalesOrderId { get; set; }
        public PaymentMethod PaymentMethod { get; set; }
        public decimal Amount { get; set; }
        public string Reference { get; set; } = string.Empty;
        [ForeignKey(nameof(SalesOrderId))]
        public virtual SalesOrder SalesOrder { get; set; } = null!;
    }

    public class Transaction
    {
        public int Id { get; set; }
        public int? CustomerId { get; set; }
        public decimal Amount { get; set; }
        public DateTime Date { get; set; }
        public TransactionType Type { get; set; }
        public string Description { get; set; } = string.Empty;
        public int? SalesOrderId { get; set; }
        public int? SalesReturnId { get; set; }
        public int? ServiceJobId { get; set; }
        [ForeignKey(nameof(ServiceJobId))]
        public virtual ServiceJob? ServiceJob { get; set; }
        public int? QuoteId { get; set; }
        public string? InvoiceNo { get; set; }
        public DateTime? DueDateUtc { get; set; }
        public PaymentMethod? PaymentMethod { get; set; }
        public decimal RemainingAmount { get; set; }
        public string? RecordedByUser { get; set; }
        public string? DetailedNote { get; set; }
        public string? ReconciliationKey { get; set; }
        [ForeignKey(nameof(CustomerId))]
        public virtual Customer? Customer { get; set; }
    }

    public class CashTransaction
    {
        public int Id { get; set; }
        public decimal Amount { get; set; }
        public DateTime Date { get; set; } = DateTime.UtcNow;
        public CashTransactionType TransactionType { get; set; }
        public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Cash;
        public string Description { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string ReferenceNumber { get; set; } = string.Empty;
        public int? SalesOrderId { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public int? CustomerId { get; set; }
        public int? SalesReturnId { get; set; }
        public int? PurchaseReturnId { get; set; }
        [ForeignKey(nameof(CustomerId))]
        public virtual Customer? Customer { get; set; }

        [NotMapped]
        public bool IsIncome => TransactionType is CashTransactionType.Income or CashTransactionType.CashIncome or CashTransactionType.CardIncome or CashTransactionType.TransferIncome;

        [NotMapped]
        public bool IsExpense => TransactionType is CashTransactionType.Expense or CashTransactionType.CashExpense or CashTransactionType.CardExpense or CashTransactionType.TransferExpense;
    }
}
