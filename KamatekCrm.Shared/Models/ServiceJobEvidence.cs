using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;

namespace KamatekCrm.Shared.Models
{
    public static class ServiceJobEvidenceKind
    {
        public const string IntakePhoto = "IntakePhoto";
        public const string BenchDiagnostic = "BenchDiagnostic";
        public const string RepairProof = "RepairProof";
        public const string DeliveryPhoto = "DeliveryPhoto";
        public const string ArchivedPdf = "ArchivedPdf";
        public const string CustomerApproval = "CustomerApproval";

        public static string GetDisplayName(string? kind) => kind switch
        {
            IntakePhoto => "Giriş Kanıtı",
            BenchDiagnostic => "Tezgâh / Arıza",
            RepairProof => "Onarım Sonrası",
            DeliveryPhoto => "Teslim Kanıtı",
            ArchivedPdf => "Arşiv PDF",
            CustomerApproval => "Müşteri Onayı",
            _ => "Kanıt"
        };
    }

    public class ServiceJobEvidence
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int ServiceJobId { get; set; }

        [ForeignKey(nameof(ServiceJobId))]
        public virtual ServiceJob? ServiceJob { get; set; }

        [Required]
        [MaxLength(32)]
        public string Kind { get; set; } = ServiceJobEvidenceKind.IntakePhoto;

        [Required]
        [MaxLength(500)]
        public string RelativePath { get; set; } = string.Empty;

        [Required]
        [MaxLength(64)]
        public string Sha256 { get; set; } = string.Empty;

        public DateTime CapturedAtUtc { get; set; } = DateTime.UtcNow;

        [MaxLength(100)]
        public string CapturedBy { get; set; } = string.Empty;

        public int? Width { get; set; }

        public int? Height { get; set; }

        [MaxLength(500)]
        public string? Notes { get; set; }

        public bool IsDeleted { get; set; }
    }

    /// <summary>
    /// Çok sektörlü teknik cihaz profili (ServiceJob.DeviceProfileJson).
    /// </summary>
    public sealed class DeviceProfileData
    {
        public string Sector { get; set; } = "Genel Cihaz";
        public Dictionary<string, string> Fields { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public static readonly string[] SupportedSectors =
        {
            "TV / Monitör",
            "Elektronik Kart / PCB",
            "Güvenlik Kamerası / NVR",
            "Telefon / Tablet",
            "Genel Cihaz"
        };

        public static IReadOnlyList<string> GetFieldKeysForSector(string? sector) => sector switch
        {
            "TV / Monitör" => new[] { "Panel / Ekran Boyutu", "LED Bar / Besleme Durumu", "Kumanda / Ayak / Kablo", "Görüntü / Ses Belirtisi" },
            "Elektronik Kart / PCB" => new[] { "Kart Kodu / Revizyon", "Besleme Voltajı", "Yanık / Oksit / Müdahale", "Test Aparatı / Şema Notu" },
            "Güvenlik Kamerası / NVR" => new[] { "Kanal Sayısı / Çözünürlük", "HDD Kapasite / Sağlık", "Adaptör / PoE Durumu", "Yönetici Şifresi / IP Notu" },
            "Telefon / Tablet" => new[] { "IMEI", "Ekran Kilidi / PIN", "SIM / Hafıza Kartı", "Sıvı Teması / Kasa Durumu" },
            _ => new[] { "Teknik Özellik", "Güç / Adaptör", "Arıza Belirtisi", "Ek Not" }
        };

        public static DeviceProfileData Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
                return new DeviceProfileData();
            try
            {
                var parsed = JsonSerializer.Deserialize<DeviceProfileData>(json);
                if (parsed != null)
                {
                    parsed.Fields ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (string.IsNullOrWhiteSpace(parsed.Sector))
                        parsed.Sector = "Genel Cihaz";
                    return parsed;
                }
            }
            catch
            {
                // Bozuk JSON varsayılan profile düşer.
            }
            return new DeviceProfileData();
        }

        public string ToJson()
        {
            return JsonSerializer.Serialize(this);
        }
    }
}
