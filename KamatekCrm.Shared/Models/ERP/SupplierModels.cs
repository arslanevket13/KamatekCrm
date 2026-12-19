using System;
using System.ComponentModel.DataAnnotations.Schema;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.Shared.Models
{
    public class Supplier : KamatekCrm.Shared.Models.Common.BaseEntity
    {
        public string Name { get; set; } = string.Empty;
        public string CompanyName { get; set; } = string.Empty;
        public string ContactPerson { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string TaxNumber { get; set; } = string.Empty;
        public decimal Balance { get; set; }
        public int PaymentTermDays { get; set; }
        public decimal CreditLimit { get; set; }
        public string? Iban { get; set; }
        public string? LogoPath { get; set; }
        public string? LogoSha256 { get; set; }
        public string? SpecialtyCategoriesJson { get; set; }
        public bool IsActive { get; set; } = true;
        public virtual System.Collections.Generic.ICollection<Product> Products { get; set; } = new System.Collections.Generic.List<Product>();
        public virtual System.Collections.Generic.ICollection<PurchaseOrder> PurchaseOrders { get; set; } = new System.Collections.Generic.List<PurchaseOrder>();
    }

    public class PurchaseOrder : KamatekCrm.Shared.Models.Common.BaseEntity
    {
        public int SupplierId { get; set; }
        public PurchaseStatus Status { get; set; }
        public DateTime Date { get; set; } = DateTime.UtcNow;
        public DateTime OrderDate { get; set; } = DateTime.UtcNow;
        public string InvoiceNumber { get; set; } = string.Empty;
        public decimal TotalAmount { get; set; }
        public int? WarehouseId { get; set; }
        public DateTime? PaymentDueDateUtc { get; set; }
        public string? WaybillNumber { get; set; }
        public string? IdempotencyKey { get; set; }
        public string? ReceiptIdempotencyKey { get; set; }
        public string Notes { get; set; } = string.Empty;
        [ForeignKey(nameof(SupplierId))]
        public virtual Supplier Supplier { get; set; } = null!;
        public int? ServiceJobId { get; set; }
        public virtual ServiceJob? ServiceJob { get; set; }
        public virtual Warehouse? Warehouse { get; set; }
        public virtual System.Collections.Generic.ICollection<PurchaseOrderItem> Items { get; set; } = new System.Collections.Generic.List<PurchaseOrderItem>();
        public virtual System.Collections.Generic.ICollection<PurchaseOrderPayment> Payments { get; set; } = new System.Collections.Generic.List<PurchaseOrderPayment>();
        public virtual System.Collections.Generic.ICollection<PurchaseOrderReceipt> Receipts { get; set; } = new System.Collections.Generic.List<PurchaseOrderReceipt>();
        public virtual System.Collections.Generic.ICollection<PurchaseOrderDocument> Documents { get; set; } = new System.Collections.Generic.List<PurchaseOrderDocument>();
    }

    public class PurchaseOrderPayment
    {
        public int Id { get; set; }
        public int PurchaseOrderId { get; set; }
        public PaymentMethod PaymentMethod { get; set; }
        public decimal Amount { get; set; }
        public string Reference { get; set; } = string.Empty;
        [ForeignKey(nameof(PurchaseOrderId))]
        public virtual PurchaseOrder PurchaseOrder { get; set; } = null!;
    }

    public class PurchaseOrderItem
    {
        public int Id { get; set; }
        public int? PurchaseOrderId { get; set; }
        public int? ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public int ReceivedQuantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
        public decimal DiscountAmount { get; set; }
        public decimal TaxAmount { get; set; }
        public decimal TaxRate { get; set; }
        public decimal SubTotal { get; set; }
        [ForeignKey(nameof(PurchaseOrderId))]
        public virtual PurchaseOrder? PurchaseOrder { get; set; }
    }

    public class PurchaseOrderReceipt
    {
        public int Id { get; set; }
        public int PurchaseOrderId { get; set; }
        public int WarehouseId { get; set; }
        public DateTime ReceiptDateUtc { get; set; } = DateTime.UtcNow;
        public string? WaybillNumber { get; set; }
        public string? InvoiceNumber { get; set; }
        public string IdempotencyKey { get; set; } = string.Empty;
        public string ReceivedBy { get; set; } = string.Empty;
        public string? Notes { get; set; }
        public decimal TotalReceiptAmount { get; set; }
        [ForeignKey(nameof(PurchaseOrderId))]
        public virtual PurchaseOrder PurchaseOrder { get; set; } = null!;
        [ForeignKey(nameof(WarehouseId))]
        public virtual Warehouse Warehouse { get; set; } = null!;
        public virtual System.Collections.Generic.ICollection<PurchaseOrderReceiptItem> Items { get; set; } = new System.Collections.Generic.List<PurchaseOrderReceiptItem>();
    }

    public class PurchaseOrderReceiptItem
    {
        public int Id { get; set; }
        public int PurchaseOrderReceiptId { get; set; }
        public int PurchaseOrderItemId { get; set; }
        public int ProductId { get; set; }
        public int QuantityReceived { get; set; }
        public decimal UnitCost { get; set; }
        public decimal VatRate { get; set; }
        public decimal PreviousAverageCost { get; set; }
        public decimal NewAverageCost { get; set; }
        public decimal PriceSpikePercent { get; set; }
        [ForeignKey(nameof(PurchaseOrderReceiptId))]
        public virtual PurchaseOrderReceipt PurchaseOrderReceipt { get; set; } = null!;
        [ForeignKey(nameof(PurchaseOrderItemId))]
        public virtual PurchaseOrderItem PurchaseOrderItem { get; set; } = null!;
        [ForeignKey(nameof(ProductId))]
        public virtual Product Product { get; set; } = null!;
    }

    public class PurchaseOrderDocument
    {
        public long Id { get; set; }
        public int PurchaseOrderId { get; set; }
        public int? PurchaseOrderReceiptId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty;
        public string MimeType { get; set; } = "application/octet-stream";
        public long SizeBytes { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public DateTime UploadedAtUtc { get; set; } = DateTime.UtcNow;
        public string UploadedBy { get; set; } = string.Empty;
        public bool IsDeleted { get; set; }
        [ForeignKey(nameof(PurchaseOrderId))]
        public virtual PurchaseOrder PurchaseOrder { get; set; } = null!;
        [ForeignKey(nameof(PurchaseOrderReceiptId))]
        public virtual PurchaseOrderReceipt? PurchaseOrderReceipt { get; set; }
    }

    public class SupplierTransaction
    {
        public long Id { get; set; }
        public int SupplierId { get; set; }
        public int? PurchaseOrderId { get; set; }
        public int? PurchaseOrderReceiptId { get; set; }
        public SupplierTransactionType Type { get; set; }
        public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.OnAccount;
        public decimal Amount { get; set; }
        public DateTime? DueDateUtc { get; set; }
        public string ReferenceNo { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public int? CashTransactionId { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public string CreatedBy { get; set; } = string.Empty;
        public bool IsReversed { get; set; }
        public long? ReversedTransactionId { get; set; }
        public long? DocumentId { get; set; }
        public string? ReversalReason { get; set; }
        public DateTime? ReversedAtUtc { get; set; }
        public string? ReversedBy { get; set; }
        [ForeignKey(nameof(SupplierId))]
        public virtual Supplier Supplier { get; set; } = null!;
        [ForeignKey(nameof(PurchaseOrderId))]
        public virtual PurchaseOrder? PurchaseOrder { get; set; }
        [ForeignKey(nameof(PurchaseOrderReceiptId))]
        public virtual PurchaseOrderReceipt? PurchaseOrderReceipt { get; set; }
    }

    public class SupplierContact
    {
        public int Id { get; set; }
        public int SupplierId { get; set; }
        public string FullName { get; set; } = string.Empty;
        public string RoleTitle { get; set; } = "Satış";
        public string Phone { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public bool IsPrimary { get; set; }
        public string? Notes { get; set; }
        public bool IsDeleted { get; set; }
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        [ForeignKey(nameof(SupplierId))]
        public virtual Supplier Supplier { get; set; } = null!;
    }

    public class SupplierProduct
    {
        public int Id { get; set; }
        public int SupplierId { get; set; }
        public int ProductId { get; set; }
        public string SupplierSku { get; set; } = string.Empty;
        public decimal LastUnitCost { get; set; }
        public string Currency { get; set; } = "TRY";
        public int LeadTimeDays { get; set; } = 3;
        public int MinOrderQty { get; set; } = 1;
        public DateTime? LastPurchasedAtUtc { get; set; }
        public bool IsPreferred { get; set; }
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        [ForeignKey(nameof(SupplierId))]
        public virtual Supplier Supplier { get; set; } = null!;
        [ForeignKey(nameof(ProductId))]
        public virtual Product Product { get; set; } = null!;
    }

    public class SupplierDocument
    {
        public long Id { get; set; }
        public int SupplierId { get; set; }
        public long? SupplierTransactionId { get; set; }
        public string Category { get; set; } = "General";
        public string FileName { get; set; } = string.Empty;
        public string RelativePath { get; set; } = string.Empty;
        public string MimeType { get; set; } = "application/octet-stream";
        public long SizeBytes { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public DateTime UploadedAtUtc { get; set; } = DateTime.UtcNow;
        public string UploadedBy { get; set; } = string.Empty;
        public string? RelatedEntityType { get; set; }
        public int? RelatedEntityId { get; set; }
        public DateTime? DocumentDateUtc { get; set; }
        public string? DocumentNumber { get; set; }
        public bool IsDeleted { get; set; }
        [ForeignKey(nameof(SupplierId))]
        public virtual Supplier Supplier { get; set; } = null!;
        [ForeignKey(nameof(SupplierTransactionId))]
        public virtual SupplierTransaction? SupplierTransaction { get; set; }
    }

    public class SupplierRma
    {
        public int Id { get; set; }
        public string RmaNumber { get; set; } = string.Empty;
        public int SupplierId { get; set; }
        public int ProductId { get; set; }
        public int? PurchaseOrderId { get; set; }
        public int? ServiceJobId { get; set; }
        public string? SerialNumber { get; set; }
        public int? WarehouseId { get; set; }
        public bool StockDeductedOnSend { get; set; }
        public int Quantity { get; set; } = 1;
        public decimal UnitCost { get; set; }
        public SupplierRmaStatus Status { get; set; } = SupplierRmaStatus.Sent;
        public string Reason { get; set; } = string.Empty;
        public string? ResolutionNote { get; set; }
        public decimal CreditNoteAmount { get; set; }
        public long? SupplierTransactionId { get; set; }
        public DateTime SentAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime? ResolvedAtUtc { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        [ForeignKey(nameof(SupplierId))]
        public virtual Supplier Supplier { get; set; } = null!;
        [ForeignKey(nameof(ProductId))]
        public virtual Product Product { get; set; } = null!;
        [ForeignKey(nameof(PurchaseOrderId))]
        public virtual PurchaseOrder? PurchaseOrder { get; set; }
        [ForeignKey(nameof(ServiceJobId))]
        public virtual ServiceJob? ServiceJob { get; set; }
        [ForeignKey(nameof(SupplierTransactionId))]
        public virtual SupplierTransaction? SupplierTransaction { get; set; }
    }

    public class PurchaseInvoice : KamatekCrm.Shared.Models.Common.BaseEntity
    {
        public DateTime Date { get; set; } = DateTime.UtcNow;
        public string InvoiceNumber { get; set; } = string.Empty;
        public int SupplierId { get; set; }
        public decimal SubTotal { get; set; }
        public decimal VatTotal { get; set; }
        public decimal GrandTotal { get; set; }
        public PurchaseStatus Status { get; set; }
        public PurchaseInvoicePaymentStatus PaymentStatus { get; set; } = PurchaseInvoicePaymentStatus.Unpaid;
        public decimal PaidAmount { get; set; }
        public decimal RemainingAmount { get; set; }
        public string? OcrRawText { get; set; }
        public string? Notes { get; set; }
        [ForeignKey(nameof(SupplierId))]
        public virtual Supplier Supplier { get; set; } = null!;
        public virtual System.Collections.Generic.ICollection<PurchaseInvoiceLine> Lines { get; set; } = new System.Collections.Generic.List<PurchaseInvoiceLine>();
    }

    public class PurchaseInvoiceLine
    {
        public int Id { get; set; }
        public int? PurchaseInvoiceId { get; set; }
        public int? ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public int ReceivedQuantity { get; set; }
        public decimal UnitPrice { get; set; }
        public int VatRate { get; set; }
        public decimal VatAmount { get; set; }
        public decimal LineTotal { get; set; }
        public decimal OldAverageCost { get; set; }
        public decimal NewAverageCost { get; set; }
        [ForeignKey(nameof(PurchaseInvoiceId))]
        public virtual PurchaseInvoice PurchaseInvoice { get; set; } = null!;
        [ForeignKey(nameof(ProductId))]
        public virtual Product? Product { get; set; }
    }
}
