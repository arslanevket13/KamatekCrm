using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace KamatekCrm.Shared.Models.WorkOrders
{
    /// <summary>
    /// Herhangi bir sektör için özelleştirilebilen global iş kategorisi.
    /// </summary>
    public class WorkCategory
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(100)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(16)]
        public string ColorHex { get; set; } = "#2563EB";

        public string DefaultChecklistJson { get; set; } = "[]";

        public bool IsActive { get; set; } = true;

        public int DisplayOrder { get; set; }

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Kullanıcının stoktaki gerçek ürünlerden oluşturduğu malzeme paketi / reçete.
    /// </summary>
    public class MaterialKit
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(160)]
        public string Name { get; set; } = string.Empty;

        [MaxLength(500)]
        public string Description { get; set; } = string.Empty;

        public int? CategoryId { get; set; }

        [ForeignKey(nameof(CategoryId))]
        public virtual WorkCategory? Category { get; set; }

        public bool IsActive { get; set; } = true;

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

        public virtual ICollection<MaterialKitItem> Items { get; set; } = new List<MaterialKitItem>();
    }

    /// <summary>
    /// Malzeme paketi (reçete) içindeki gerçek stok ürünü ve miktarı.
    /// </summary>
    public class MaterialKitItem
    {
        public int Id { get; set; }

        public int MaterialKitId { get; set; }

        [ForeignKey(nameof(MaterialKitId))]
        public virtual MaterialKit MaterialKit { get; set; } = null!;

        public int ProductId { get; set; }

        [ForeignKey(nameof(ProductId))]
        public virtual Product Product { get; set; } = null!;

        public int Quantity { get; set; } = 1;

        public int SortOrder { get; set; }
    }
}
