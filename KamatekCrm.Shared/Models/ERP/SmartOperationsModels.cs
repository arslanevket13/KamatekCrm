using System;
using System.ComponentModel.DataAnnotations;

namespace KamatekCrm.Shared.Models
{
    /// <summary>
    /// SU3A U07: Banka / EFT CSV ekstresi içe aktarma başlık kaydı.
    /// </summary>
    // @anchor: su3a-u07-bank-statement-import-model
    public class BankStatementImport
    {
        public int Id { get; set; }
        [Required] [MaxLength(260)] public string FileName { get; set; } = string.Empty;
        [Required] [MaxLength(64)] public string FileHashSha256 { get; set; } = string.Empty;
        public int BankAccountId { get; set; }
        public DateTime ImportedAtUtc { get; set; } = DateTime.UtcNow;
        [MaxLength(100)] public string ImportedBy { get; set; } = string.Empty;
        public int TotalRows { get; set; }
        public int MatchedRows { get; set; }
        public int AppliedRows { get; set; }
    }

    /// <summary>
    /// SU3A U07: Uygulanan banka satır hash kaydı (tekrar içe aktarmada mükerrer işlem engeli).
    /// </summary>
    public class BankStatementImportLine
    {
        public long Id { get; set; }
        public int BankStatementImportId { get; set; }
        [Required] [MaxLength(64)] public string RowHashSha256 { get; set; } = string.Empty;
        public DateTime TransactionDateUtc { get; set; }
        public decimal Amount { get; set; }
        [MaxLength(300)] public string Description { get; set; } = string.Empty;
        [MaxLength(32)] public string MatchType { get; set; } = "Unmatched";
        public int? MatchedEntityId { get; set; }
        public DateTime AppliedAtUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// SU3A U03: Tek seviyeli ürün kiti / reçete (Bundle) bileşeni.
    /// </summary>
    // @anchor: su3a-u03-product-bundle-item-model
    public class ProductBundleItem
    {
        public int Id { get; set; }
        public int ParentProductId { get; set; }
        public int ChildProductId { get; set; }
        public decimal Quantity { get; set; } = 1m;
        public bool IsActive { get; set; } = true;
    }

    /// <summary>
    /// SU4A U10: Standart teknisyen araç deposu min-stok çanta şablonu.
    /// </summary>
    // @anchor: su4a-u10-vehicle-kit-template-model
    public class VehicleKitTemplate
    {
        public int Id { get; set; }
        [Required] [MaxLength(120)] public string Name { get; set; } = "Standart Çanta";
        public int ProductId { get; set; }
        public int MinQuantity { get; set; } = 1;
        public bool IsActive { get; set; } = true;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    }
}
