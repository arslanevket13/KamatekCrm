using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.Shared.Models
{
    public enum QuoteFulfillmentStatus
    {
        None = 0,
        Reserved = 1,
        SoldPendingPickup = 2,
        PartiallyDelivered = 3,
        Delivered = 4,
        Cancelled = 5
    }

    public class Quote
    {
        public int Id { get; set; }
        public string QuoteNumber { get; set; } = string.Empty;
        
        public int? CustomerId { get; set; }
        [ForeignKey(nameof(CustomerId))]
        public virtual Customer? Customer { get; set; }
        
        public DateTime Date { get; set; } = DateTime.UtcNow;
        public DateTime ValidUntil { get; set; } = DateTime.UtcNow.AddDays(15);
        
        public QuoteStatus Status { get; set; } = QuoteStatus.Draft;
        
        public string QuoteTitle { get; set; } = string.Empty;
        public string Currency { get; set; } = "TRY";
        public decimal ExchangeRate { get; set; } = 1m;
        public DateTime? ExchangeRateDateUtc { get; set; }
        public decimal GlobalDiscountPercent { get; set; }
        public decimal SubTotal { get; set; }
        public decimal TotalDiscount { get; set; }
        public decimal TotalTax { get; set; }
        public decimal GrandTotal { get; set; }
        
        public string TermsAndConditions { get; set; } = string.Empty;

        public int RevisionNumber { get; set; } = 1;
        public int? ParentQuoteId { get; set; }

        public int? WarehouseId { get; set; }
        [ForeignKey(nameof(WarehouseId))]
        public virtual Warehouse? Warehouse { get; set; }

        public QuoteFulfillmentStatus FulfillmentStatus { get; set; } = QuoteFulfillmentStatus.None;
        public DateTime? ReservationExpiresAtUtc { get; set; }

        public int? ConvertedSalesOrderId { get; set; }
        [ForeignKey(nameof(ConvertedSalesOrderId))]
        public virtual SalesOrder? ConvertedSalesOrder { get; set; }
        public DateTime? ConvertedAtUtc { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
        public bool IsDeleted { get; set; }
        
        public virtual ICollection<QuoteLine> Lines { get; set; } = new List<QuoteLine>();
        public virtual ICollection<QuoteDelivery> Deliveries { get; set; } = new List<QuoteDelivery>();
    }

    public class QuoteLine
    {
        public int Id { get; set; }
        
        public int QuoteId { get; set; }
        [ForeignKey(nameof(QuoteId))]
        public virtual Quote Quote { get; set; } = null!;
        
        public int ProductId { get; set; }
        [ForeignKey(nameof(ProductId))]
        public virtual Product Product { get; set; } = null!;
        
        public string ProductName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        
        public int Quantity { get; set; }
        public int DeliveredQuantity { get; set; }
        public string Unit { get; set; } = string.Empty;
        
        public decimal PurchasePrice { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal? LastCustomerSalePrice { get; set; }
        public decimal DiscountPercent { get; set; }
        public decimal TaxPercent { get; set; }
        
        public decimal LineTotal { get; set; }
        
        [NotMapped]
        public int CurrentStockQuantity { get; set; }

        [NotMapped]
        public int RemainingQuantity => Math.Max(0, Quantity - DeliveredQuantity);

        [NotMapped]
        public decimal LineCost => Quantity * PurchasePrice;

        [NotMapped]
        public decimal LineProfit => LineTotal - LineCost;
    }

    public class QuoteDelivery
    {
        public int Id { get; set; }

        public int QuoteId { get; set; }
        [ForeignKey(nameof(QuoteId))]
        public virtual Quote Quote { get; set; } = null!;

        public int QuoteLineId { get; set; }
        [ForeignKey(nameof(QuoteLineId))]
        public virtual QuoteLine QuoteLine { get; set; } = null!;

        public int ProductId { get; set; }
        [ForeignKey(nameof(ProductId))]
        public virtual Product Product { get; set; } = null!;

        public int WarehouseId { get; set; }
        [ForeignKey(nameof(WarehouseId))]
        public virtual Warehouse Warehouse { get; set; } = null!;

        public int QuantityDelivered { get; set; }
        public string DeliveredBy { get; set; } = "Sistem";
        public string? ReceiverName { get; set; }
        public string? Notes { get; set; }
        public DateTime DeliveredAtUtc { get; set; } = DateTime.UtcNow;
    }
}
