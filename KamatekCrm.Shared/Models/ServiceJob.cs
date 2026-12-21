using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Text.Json;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.Shared.Models
{
    public class ServiceJob : KamatekCrm.Shared.Models.Common.BaseEntity
    {
        // Id is in BaseEntity
        [Required]
        public int CustomerId { get; set; }
        public int? ServiceProjectId { get; set; }
        public int? CustomerAssetId { get; set; }

        [Required]
        [MaxLength(200)]
        public string Title { get; set; } = string.Empty;

        public int? AssignedTechnicianId { get; set; } // Alias for AssignedUserId if needed, or separate. Let's map it to AssignedUserId logic if possible, or just add it. The user asked for "AssignedTechnicianId".

        [Required]
        public WorkOrderType WorkOrderType { get; set; } = WorkOrderType.Repair;
        
        // Deprecated fields might be missing in valid code, adding to be safe
        public JobCategory JobCategory { get; set; } = JobCategory.Other;
        public string CategoriesJson { get; set; } = "[]";
        public KamatekCrm.Shared.Models.JobDetails.JobDetailBase JobDetails { get; set; } = new KamatekCrm.Shared.Models.JobDetails.GeneralJobDetail();

        [Required]
        [MaxLength(1000)]
        public string Description { get; set; } = string.Empty;
        [Required]
        public JobStatus Status { get; set; } = JobStatus.Pending;
        
        // CreatedDate is in BaseEntity (CreatedAt)
        public DateTime? CompletedDate { get; set; }
        public DateTime? ScheduledDate { get; set; }
        [MaxLength(100)]
        public string? AssignedTechnician { get; set; }
        public int? AssignedUserId { get; set; }
        [ForeignKey(nameof(AssignedUserId))]
        public virtual User? AssignedUser { get; set; }
        public JobPriority Priority { get; set; } = JobPriority.Normal;

        public ServiceJobType ServiceJobType { get; set; } = ServiceJobType.Fault;
        public WorkflowStatus WorkflowStatus { get; set; } = WorkflowStatus.Draft;
        public bool IsStockReserved { get; set; } = false;
        public bool IsStockDeducted { get; set; } = false;
        public DateTime? ProposalSentDate { get; set; }
        public DateTime? ApprovalDate { get; set; }
        public string? ProposalNotes { get; set; }

        public string? DeviceBrand { get; set; }
        public string? DeviceModel { get; set; }
        public string? SerialNumber { get; set; }
        public string? Accessories { get; set; }
        public string? PhysicalCondition { get; set; }
        public RepairStatus RepairStatus { get; set; } = RepairStatus.Registered;
        public string? PhotoPathsJson { get; set; }

        public decimal Price { get; set; } = 0;
        public decimal LaborCost { get; set; } = 0;
        public decimal DiscountAmount { get; set; } = 0;
        public decimal TaxAmount { get; set; } = 0;
        public decimal TotalAmount { get; set; } = 0;

        [ForeignKey(nameof(CustomerId))]
        public virtual Customer Customer { get; set; } = null!;

        [NotMapped]
        public string CustomerFullName
        {
            get
            {
                if (Customer != null && !string.IsNullOrWhiteSpace(Customer.FullName))
                    return Customer.FullName;
                if (Customer != null && !string.IsNullOrWhiteSpace(Customer.CompanyName))
                    return Customer.CompanyName;
                if (CustomerId > 0)
                    return $"Müşteri #{CustomerId}";
                return "Müşteri Atanmadı";
            }
        }

        [ForeignKey(nameof(ServiceProjectId))]
        public virtual ServiceProject? ServiceProject { get; set; }
        [ForeignKey(nameof(CustomerAssetId))]
        public virtual CustomerAsset? CustomerAsset { get; set; }
        
        // ========== SLA ve Takip Alanları ==========
        
        /// <summary>
        /// SLA son tarihi
        /// </summary>
        public DateTime? SlaDeadline { get; set; }
        
        /// <summary>
        /// İşe başlama zamanı
        /// </summary>
        public DateTime? StartedAt { get; set; }
        
        /// <summary>
        /// Tahmini süre (dakika)
        /// </summary>
        public int? EstimatedDuration { get; set; }
        
        /// <summary>
        /// Gerçek süre (dakika)
        /// </summary>
        public int? ActualDuration { get; set; }
        
        /// <summary>
        /// Teknisyen notları
        /// </summary>
        [MaxLength(2000)]
        public string? TechnicianNotes { get; set; }

        /// <summary>
        /// Keşif sonuç notları (Saha tespitleri)
        /// </summary>
        public string? DiscoveryTechnicalNotes { get; set; }

        /// <summary>
        /// Tahmini işçilik süresi (saat cinsinden)
        /// </summary>
        public double EstimatedLaborHours { get; set; } = 0;

        /// <summary>
        /// Keşif kaydı teklife dönüştürüldü mü?
        /// </summary>
        public bool IsConvertedToQuote { get; set; } = false;
        
        /// <summary>
        /// Müşteri imzası (base64)
        /// </summary>
        public string? CustomerSignature { get; set; }
        
        /// <summary>
        /// İş tamamlandığında müşteri onayı alındı mı?
        /// </summary>
        public bool IsCustomerApproved { get; set; }
        
        /// <summary>
        /// GPS konumu (enlem,boylam formatında)
        /// </summary>
        [MaxLength(50)]
        public string? GpsLocation { get; set; }

        public double? Latitude { get; set; }
        public double? Longitude { get; set; }

        [MaxLength(500)]
        public string? LocationUrl { get; set; }
        public DateTime? GeocodedAtUtc { get; set; }
        public bool IsRouteLocked { get; set; } = false;
        public decimal? FuelExpense { get; set; }
        
        /// <summary>
        /// Saha dışı iş mi? (müşteri lokasyonunda yapılmıyor)
        /// </summary>
        public bool IsOffSite { get; set; }
        
        /// <summary>
        /// İş oluşturulma kaynağı
        /// </summary>
        [MaxLength(50)]
        public string? Source { get; set; }

        /// <summary>
        /// İş emri alt görev kontrol listesi (JSONB: Id, Title, IsCompleted, AssignedTo, CompletedAtUtc)
        /// </summary>
        public string SubTasksJson { get; set; } = "[]";

        /// <summary>
        /// Bir sonraki akıllı takip hatırlatma zamanı (UTC)
        /// </summary>
        public DateTime? NextFollowUpUtc { get; set; }

        /// <summary>
        /// Akıllı takip hatırlatma notu
        /// </summary>
        public string? FollowUpNote { get; set; }

        /// <summary>
        /// Kategori bazlı keşif kontrol listesi (JSONB: Id, Title, IsChecked, Note)
        /// </summary>
        public string DiscoveryChecklistJson { get; set; } = "[]";
        
        public virtual System.Collections.Generic.ICollection<ServiceJobItem> ServiceJobItems { get; set; } = new System.Collections.Generic.List<ServiceJobItem>();
        
        [NotMapped]
        public virtual System.Collections.Generic.ICollection<ServiceJobItem> Items => ServiceJobItems;

        public virtual System.Collections.Generic.ICollection<PurchaseOrder> PurchaseOrders { get; set; } = new System.Collections.Generic.List<PurchaseOrder>();
        
        #region Computed Properties

        [NotMapped]
        public bool IsWaitingForParts => Status == JobStatus.WaitingForParts;

        [NotMapped]
        public bool HasPendingPurchaseOrder => PurchaseOrders?.Any(p =>
            p.Status == PurchaseStatus.Pending ||
            p.Status == PurchaseStatus.Ordered ||
            p.Status == PurchaseStatus.Shipped ||
            p.Status == PurchaseStatus.PartiallyReceived) ?? false;

        [NotMapped]
        public string StatusDisplay => Status switch
        {
            JobStatus.DiscoveryRequest => "🔍 Keşif Talebi",
            JobStatus.ConvertedToQuote => "📄 Teklife Dönüştürüldü",
            JobStatus.InstallationPlanned => "🛠️ Montaj Yapılacak",
            JobStatus.InstallationCompleted => "✅ Montaj Tamamlandı",
            JobStatus.Delivered => "🚚 Teslim Edildi",
            JobStatus.Pending => "⏳ Bekliyor",
            JobStatus.InProgress => "🔵 Devam Ediyor",
            JobStatus.WaitingForParts => "📦 Parça Bekleniyor",
            JobStatus.WaitingForApproval => "✋ Onay Bekleniyor",
            JobStatus.Completed => "✅ Tamamlandı",
            JobStatus.Cancelled => "❌ İptal Edildi",
            _ => Status.ToString()
        };

        [NotMapped]
        public string WorkOrderTypeDisplay => WorkOrderType switch
        {
            WorkOrderType.Repair => "🔧 Arıza",
            WorkOrderType.Installation => "🏗️ Kurulum",
            WorkOrderType.Maintenance => "🛠️ Bakım",
            WorkOrderType.Inspection => "🔎 İnceleme",
            WorkOrderType.Replacement => "🔄 Değiştirme",
            WorkOrderType.Discovery => "🔍 Keşif",
            _ => WorkOrderType.ToString()
        };

        [NotMapped]
        public string CustomerPhone => Customer?.PhoneNumber ?? string.Empty;

        [NotMapped]
        public string PriorityDisplay => Priority switch
        {
            JobPriority.Low => "🟢 Düşük",
            JobPriority.Normal => "🔵 Normal",
            JobPriority.Urgent => "🟠 Acil",
            JobPriority.Critical => "🔴 Kritik",
            _ => Priority.ToString()
        };

        [NotMapped]
        public bool BelongsToProject => ServiceProjectId.HasValue;

        [NotMapped]
        public System.Collections.Generic.List<string> PhotoPathsList =>
            string.IsNullOrEmpty(PhotoPathsJson)
                ? new System.Collections.Generic.List<string>()
                : System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.List<string>>(PhotoPathsJson) ?? new System.Collections.Generic.List<string>();

        [MaxLength(500)]
        public string? BlockReason { get; set; }

        [MaxLength(80)]
        public string? BlockedStateCode { get; set; }

        public int? BlockedSupplierId { get; set; }

        public int? BlockedProductId { get; set; }

        // ========== Atölye Tezgâh / Profil / Garanti / Tekrar Arıza (B1) ==========

        [MaxLength(80)]
        public string? BenchLocation { get; set; }

        [MaxLength(500)]
        public string? BenchCheckpointNote { get; set; }

        public DateTime? BenchPausedAtUtc { get; set; }

        public string? DeviceProfileJson { get; set; }

        public int? PartWarrantyMonths { get; set; }

        [MaxLength(300)]
        public string? WarrantyScopeNote { get; set; }

        public DateTime? WarrantyEndDateUtc { get; set; }

        public bool IsRepeatRepair { get; set; }

        public int? PreviousRelatedJobId { get; set; }

        // ========== Atölye V2: Teşhis, Fiyat Onayı & Burn-in Test (R2A/R2B) ==========

        [MaxLength(1000)]
        public string? DiagnosisSummary { get; set; }

        [Column(TypeName = "numeric(18,2)")]
        public decimal? QuotedPrice { get; set; }

        public DateTime? QuoteApprovedAtUtc { get; set; }

        [Column(TypeName = "numeric(18,2)")]
        public decimal? QuoteApprovedAmount { get; set; }

        [MaxLength(40)]
        public string? QuoteApprovalChannel { get; set; }

        public DateTime? BurnInStartedAtUtc { get; set; }

        public DateTime? BurnInTargetEndUtc { get; set; }

        // ========== Evrensel Tamir İstasyonu: Dinamik Taksonomi & Akıllı Alanlar (R1A) ==========

        public int? RepairDeviceCategoryId { get; set; }

        public int? RepairDeviceTypeId { get; set; }

        [MaxLength(120)]
        public string? CustomCategoryName { get; set; }

        [MaxLength(120)]
        public string? CustomDeviceTypeName { get; set; }

        public string? DynamicSpecsJson { get; set; }

        public string? ReceivedAccessoriesJson { get; set; }

        [NotMapped]
        public string DisplayCategoryLabel => RepairTaxonomyHelper.ResolveCategoryLabel(this);

        [NotMapped]
        public string? DisplayDeviceTypeLabel => RepairTaxonomyHelper.ResolveDeviceTypeLabel(this);

        [NotMapped]
        public bool HasPhotos => !string.IsNullOrEmpty(PhotoPathsJson);



        [NotMapped]
        public string SlaStatus
        {
            get
            {
                if (!SlaDeadline.HasValue) return "SLA Yok";
                if (Status is JobStatus.Completed or JobStatus.Cancelled or JobStatus.Delivered) return "Tamamlandı";
                if (Status is JobStatus.WaitingForParts or JobStatus.WaitingForApproval) return "⏸️ Duraklatıldı (Beklemede)";
                
                var remaining = SlaDeadline.Value - DateTime.UtcNow;
                if (remaining.TotalMinutes < 0) return "⚠️ SLA Aşıldı!";
                if (remaining.TotalHours < 2) return "🔴 Acil (2 saat)";
                if (remaining.TotalHours < 8) return "🟡 Yaklaşıyor (8 saat)";
                return "🟢 Normal";
            }
        }

        [NotMapped]
        public bool IsSlaBreached => SlaDeadline.HasValue && SlaDeadline.Value < DateTime.UtcNow &&
                                     Status is not (JobStatus.Completed or JobStatus.Cancelled or JobStatus.Delivered or JobStatus.WaitingForParts or JobStatus.WaitingForApproval);

        #endregion
    }
}
