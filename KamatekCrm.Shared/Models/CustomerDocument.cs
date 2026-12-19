using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using KamatekCrm.Shared.Helpers;

namespace KamatekCrm.Shared.Models
{
    /// <summary>
    /// Birleşik Müşteri Dosya Yönetim Sistemi (Unified Smart DMS) belge kategorileri.
    /// </summary>
    public enum CustomerDocumentCategory
    {
        DeviceProof = 0,
        ProjectSchema = 1,
        QuoteContract = 2,
        ServiceDelivery = 3,
        InvoiceReceipt = 4,
        CustomerApproval = 5,
        Other = 6
    }

    public static class CustomerDocumentCategoryHelper
    {
        public static readonly IReadOnlyList<CustomerDocumentCategory> AllCategories = new[]
        {
            CustomerDocumentCategory.DeviceProof,
            CustomerDocumentCategory.ProjectSchema,
            CustomerDocumentCategory.QuoteContract,
            CustomerDocumentCategory.ServiceDelivery,
            CustomerDocumentCategory.InvoiceReceipt,
            CustomerDocumentCategory.CustomerApproval,
            CustomerDocumentCategory.Other
        };

        public static string GetDisplayName(CustomerDocumentCategory category) => category switch
        {
            CustomerDocumentCategory.DeviceProof => "Cihaz & Tezgâh Kanıtı",
            CustomerDocumentCategory.ProjectSchema => "Proje / Şema / IP Tablosu",
            CustomerDocumentCategory.QuoteContract => "Teklif & Sözleşme",
            CustomerDocumentCategory.ServiceDelivery => "Servis & Teslim Fişi",
            CustomerDocumentCategory.InvoiceReceipt => "Fatura & Dekont",
            CustomerDocumentCategory.CustomerApproval => "Müşteri Onayı / WhatsApp",
            _ => "Diğer"
        };

        public static string GetDisplayName(string? categoryName) =>
            GetDisplayName(Parse(categoryName));

        public static CustomerDocumentCategory Parse(string? categoryName)
        {
            if (string.IsNullOrWhiteSpace(categoryName))
                return CustomerDocumentCategory.Other;

            return Enum.TryParse<CustomerDocumentCategory>(categoryName.Trim(), ignoreCase: true, out var parsed)
                ? parsed
                : CustomerDocumentCategory.Other;
        }

        public static CustomerDocumentCategory MapFromEvidenceKind(string? evidenceKind) => evidenceKind switch
        {
            ServiceJobEvidenceKind.IntakePhoto => CustomerDocumentCategory.DeviceProof,
            ServiceJobEvidenceKind.BenchDiagnostic => CustomerDocumentCategory.DeviceProof,
            ServiceJobEvidenceKind.RepairProof => CustomerDocumentCategory.DeviceProof,
            ServiceJobEvidenceKind.DeliveryPhoto => CustomerDocumentCategory.DeviceProof,
            ServiceJobEvidenceKind.ArchivedPdf => CustomerDocumentCategory.ServiceDelivery,
            ServiceJobEvidenceKind.CustomerApproval => CustomerDocumentCategory.CustomerApproval,
            _ => CustomerDocumentCategory.DeviceProof
        };
    }

    /// <summary>
    /// Müşteri bazlı tek kanonik dijital belge kaydı (SHA-256 tekilleştirmeli, göreli depolama yollu).
    /// </summary>
    public class CustomerDocument
    {
        [Key]
        public long Id { get; set; }

        [Required]
        public int CustomerId { get; set; }

        [ForeignKey(nameof(CustomerId))]
        public virtual Customer? Customer { get; set; }

        [Required]
        public CustomerDocumentCategory Category { get; set; } = CustomerDocumentCategory.Other;

        [Required]
        [MaxLength(200)]
        public string Title { get; set; } = string.Empty;

        [Required]
        [MaxLength(260)]
        public string OriginalFileName { get; set; } = string.Empty;

        [Required]
        [MaxLength(500)]
        public string RelativePath { get; set; } = string.Empty;

        [Required]
        [MaxLength(64)]
        public string Sha256 { get; set; } = string.Empty;

        [Required]
        [MaxLength(120)]
        public string MimeType { get; set; } = "application/octet-stream";

        public long ByteSize { get; set; }

        public int? PageCount { get; set; }

        [MaxLength(500)]
        public string Tags { get; set; } = string.Empty;

        public string SearchText { get; set; } = string.Empty;

        public string? OcrText { get; set; }

        public DateTime CapturedAtUtc { get; set; } = DateTime.UtcNow;

        [MaxLength(100)]
        public string CapturedBy { get; set; } = string.Empty;

        [Required]
        [MaxLength(40)]
        public string SourceModule { get; set; } = "Manual";

        [MaxLength(40)]
        public string? SourceEntityType { get; set; }

        public int? SourceEntityId { get; set; }

        public bool IsDeleted { get; set; }

        public DateTime? DeletedAt { get; set; }

        [MaxLength(100)]
        public string? DeletedBy { get; set; }

        /// <summary>
        /// Başlık, dosya adı, etiketler, OCR metni ve kategori adından Türkçe katlanmış arama metni üretir.
        /// </summary>
        public static string BuildSearchText(
            string? title,
            string? originalFileName,
            string? tags,
            string? ocrText,
            CustomerDocumentCategory category)
        {
            var raw = string.Join(' ',
                title,
                originalFileName,
                tags,
                ocrText,
                category.ToString(),
                CustomerDocumentCategoryHelper.GetDisplayName(category));

            return CustomerValidationHelper.FoldForSearch(raw);
        }
    }
}
