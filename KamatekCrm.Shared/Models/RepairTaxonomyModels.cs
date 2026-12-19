using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Text.Json;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.Shared.Models
{
    /// <summary>
    /// Evrensel Tamir İstasyonu dinamik cihaz kategorisi (sektör paketleri + kullanıcı tanımlı).
    /// </summary>
    [Table("RepairDeviceCategories")]
    public class RepairDeviceCategory
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [MaxLength(120)]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Sektör paketi anahtarı: Guvenlik, TvSes, Bilgisayar, Telefon, KombiIklim, BeyazEsya, ElektronikKart, Ozel.
        /// </summary>
        [Required]
        [MaxLength(60)]
        public string SectorPack { get; set; } = "Ozel";

        [MaxLength(60)]
        public string IconKey { get; set; } = "Wrench24";

        public int SortOrder { get; set; }

        public bool IsActive { get; set; } = true;

        public bool IsSystem { get; set; }

        /// <summary>
        /// JSON array of <see cref="RepairCustomFieldSchema"/>.
        /// </summary>
        public string CustomFieldsJson { get; set; } = "[]";

        /// <summary>
        /// JSON string[] of common fault chips.
        /// </summary>
        public string CommonFaultsJson { get; set; } = "[]";

        /// <summary>
        /// JSON string[] of default accessories received with this category.
        /// </summary>
        public string DefaultAccessoriesJson { get; set; } = "[]";

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

        public ICollection<RepairDeviceType> DeviceTypes { get; set; } = new List<RepairDeviceType>();
    }

    /// <summary>
    /// Kategori altındaki dinamik cihaz tipi (örn. IP Kamera, Doğalgaz Kombi, Akıllı Telefon).
    /// </summary>
    [Table("RepairDeviceTypes")]
    public class RepairDeviceType
    {
        [Key]
        public int Id { get; set; }

        public int CategoryId { get; set; }

        [ForeignKey(nameof(CategoryId))]
        public RepairDeviceCategory? Category { get; set; }

        [Required]
        [MaxLength(120)]
        public string Name { get; set; } = string.Empty;

        public int SortOrder { get; set; }

        public bool IsActive { get; set; } = true;

        public bool IsSystem { get; set; }

        /// <summary>
        /// Cihaz tipine özel ek alan şeması (JSON array of <see cref="RepairCustomFieldSchema"/>).
        /// </summary>
        public string ExtraFieldsJson { get; set; } = "[]";

        /// <summary>
        /// Cihaz tipine özel sık arıza çipleri (JSON string[]).
        /// </summary>
        public string CommonFaultsJson { get; set; } = "[]";

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Kategori/cihaz tipine özel dinamik alan tanımı (Text | Choice | Bool).
    /// </summary>
    public sealed record RepairCustomFieldSchema(
        string Key,
        string Label,
        string FieldType = "Text",
        string[]? Options = null,
        string? Placeholder = null,
        bool IsRequired = false);

    /// <summary>
    /// Geriye dönük uyumlu kategori/cihaz tipi/dinamik özellik/aksesuar çözümleme yardımcısı.
    /// </summary>
    public static class RepairTaxonomyHelper
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public static string ResolveCategoryLabel(string? customCategoryName, JobCategory legacyCategory)
        {
            if (!string.IsNullOrWhiteSpace(customCategoryName))
            {
                return customCategoryName.Trim();
            }

            return legacyCategory switch
            {
                JobCategory.CCTV => "Kamera & CCTV",
                JobCategory.VideoIntercom => "Görüntülü Diafon",
                JobCategory.FireAlarm => "Yangın Alarm",
                JobCategory.BurglarAlarm => "Hırsız Alarm",
                JobCategory.SmartHome => "Akıllı Ev",
                JobCategory.AccessControl => "Geçiş Kontrol",
                JobCategory.SatelliteSystem => "Uydu / TV",
                JobCategory.FiberOptic => "Fiber / Ağ",
                _ => "Genel Tamir"
            };
        }

        public static string ResolveCategoryLabel(ServiceJob job)
        {
            ArgumentNullException.ThrowIfNull(job);
            return ResolveCategoryLabel(job.CustomCategoryName, job.JobCategory);
        }

        public static string? ResolveDeviceTypeLabel(ServiceJob job)
        {
            ArgumentNullException.ThrowIfNull(job);
            return string.IsNullOrWhiteSpace(job.CustomDeviceTypeName)
                ? null
                : job.CustomDeviceTypeName.Trim();
        }

        public static IReadOnlyList<KeyValuePair<string, string>> ParseDynamicSpecs(string? dynamicSpecsJson)
        {
            if (string.IsNullOrWhiteSpace(dynamicSpecsJson))
            {
                return Array.Empty<KeyValuePair<string, string>>();
            }

            try
            {
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(dynamicSpecsJson, JsonOptions);
                if (dict is null || dict.Count == 0)
                {
                    return Array.Empty<KeyValuePair<string, string>>();
                }

                return dict
                    .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    .Select(kv => new KeyValuePair<string, string>(kv.Key.Trim(), kv.Value.Trim()))
                    .ToList();
            }
            catch (JsonException)
            {
                return Array.Empty<KeyValuePair<string, string>>();
            }
        }

        public static IReadOnlyList<string> ParseReceivedAccessories(string? receivedAccessoriesJson, string? legacyAccessories)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(receivedAccessoriesJson))
            {
                try
                {
                    var list = JsonSerializer.Deserialize<List<string>>(receivedAccessoriesJson, JsonOptions);
                    if (list is not null)
                    {
                        foreach (var item in list)
                        {
                            var clean = item?.Trim();
                            if (!string.IsNullOrEmpty(clean) && seen.Add(clean))
                            {
                                result.Add(clean);
                            }
                        }
                    }
                }
                catch (JsonException)
                {
                    // Eski metin yedeğine düş
                }
            }

            if (result.Count == 0 && !string.IsNullOrWhiteSpace(legacyAccessories))
            {
                foreach (var part in legacyAccessories.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var clean = part.Trim();
                    if (!string.IsNullOrEmpty(clean) && seen.Add(clean))
                    {
                        result.Add(clean);
                    }
                }
            }

            return result;
        }
    }
}
