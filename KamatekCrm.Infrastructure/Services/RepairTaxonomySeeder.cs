using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Evrensel Tamir İstasyonu için 7 sektör paketini (Güvenlik, TV & Ses, Bilgisayar,
/// Telefon & Tablet, Kombi & İklimlendirme, Beyaz Eşya, Elektronik Kart & Endüstriyel)
/// idempotent olarak tohumlar (yalnızca RepairDeviceCategories boşsa çalışır).
/// </summary>
public static class RepairTaxonomySeeder
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    public static async Task SeedIfEmptyAsync(AppDbContext dbContext, CancellationToken cancellationToken = default)
    {
        if (await dbContext.RepairDeviceCategories.AnyAsync(cancellationToken))
        {
            return;
        }

        var nowUtc = DateTime.UtcNow;
        var categories = BuildDefaultSectorPacks(nowUtc);
        await dbContext.RepairDeviceCategories.AddRangeAsync(categories, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private static List<RepairDeviceCategory> BuildDefaultSectorPacks(DateTime nowUtc)
    {
        return new List<RepairDeviceCategory>
        {
            // 1. GÜVENLİK & KAMERA SİSTEMLERİ
            CreateCategory(
                name: "Güvenlik & Kamera",
                sectorPack: "Guvenlik",
                iconKey: "Camera24",
                sortOrder: 10,
                nowUtc: nowUtc,
                fields: new[]
                {
                    new RepairCustomFieldSchema("ChannelOrResolution", "Kanal / Çözünürlük", "Choice", new[] { "2MP / 4 Kanal", "4MP / 8 Kanal", "5MP-8MP / 16 Kanal", "32+ Kanal NVR" }),
                    new RepairCustomFieldSchema("PowerSupply", "Besleme Tipi", "Choice", new[] { "12V DC Adaptör", "PoE (48V)", "24V AC", "Dahili Güç Kaynağı" }),
                    new RepairCustomFieldSchema("HasHdd", "İçinde HDD / SD Kart Var mı?", "Bool"),
                    new RepairCustomFieldSchema("DevicePin", "Yönetici Şifresi / Desen", "Text", Placeholder: "Opsiyonel cihaz şifresi")
                },
                faults: new[]
                {
                    "Görüntü gelmiyor / Siyah ekran",
                    "Gece görüş (IR) çalışmıyor",
                    "Kayıt yapmıyor / HDD görmüyor",
                    "Ağa bağlanmıyor / IP almıyor",
                    "Güç almıyor / Açılmıyor",
                    "Ses / zil iletimi yok"
                },
                accessories: new[] { "Adaptör", "Güç Kablosu", "Mouse", "HDD / Disk", "Montaj Ayağı", "Kutu" },
                deviceTypes: new[]
                {
                    "IP Kamera",
                    "AHD / Analog Kamera",
                    "NVR Kayıt Cihazı",
                    "DVR Kayıt Cihazı",
                    "Görüntülü Diafon / İnterkom",
                    "Alarm Paneli",
                    "Geçiş Kontrol / Kart Okuyucu"
                }),

            // 2. TV & SES SİSTEMLERİ
            CreateCategory(
                name: "TV & Ses Sistemleri",
                sectorPack: "TvSes",
                iconKey: "Tv24",
                sortOrder: 20,
                nowUtc: nowUtc,
                fields: new[]
                {
                    new RepairCustomFieldSchema("ScreenSize", "Ekran Boyutu (İnç)", "Choice", new[] { "32\"", "40\"-43\"", "50\"-55\"", "65\"", "75\"+" }),
                    new RepairCustomFieldSchema("BoardCode", "Anakart / Panel Kodu", "Text", Placeholder: "Örn. 17MB130S / BN94-..."),
                    new RepairCustomFieldSchema("HasStand", "Ayak / Askı Aparatı Var mı?", "Bool"),
                    new RepairCustomFieldSchema("HasPhysicalCrack", "Panelde Kırık / Çizik Var mı?", "Bool")
                },
                faults: new[]
                {
                    "Ses var görüntü yok (LED bar arızası)",
                    "Standby ışığı yanıyor ama açılmıyor",
                    "Ekranda dikey / yatay çizgiler",
                    "HDMI / Anten girişi çalışmıyor",
                    "Kendi kendine kapanıp açılıyor",
                    "Ses cızırtılı veya hiç gelmiyor"
                },
                accessories: new[] { "Kumanda", "Güç Kablosu", "Adaptör", "Ayak / Stand", "HDMI Kablo", "Askı Aparatı" },
                deviceTypes: new[]
                {
                    "LED / LCD TV",
                    "OLED / QLED TV",
                    "Soundbar",
                    "Anfi / AV Receiver",
                    "Projeksiyon Cihazı",
                    "Uydu Alıcısı"
                }),

            // 3. BİLGİSAYAR & SUNUCU
            CreateCategory(
                name: "Bilgisayar & Sunucu",
                sectorPack: "Bilgisayar",
                iconKey: "Laptop24",
                sortOrder: 30,
                nowUtc: nowUtc,
                fields: new[]
                {
                    new RepairCustomFieldSchema("HardwareSpec", "İşlemci / RAM / Disk", "Text", Placeholder: "Örn. i5-12400 / 16GB / 512GB NVMe"),
                    new RepairCustomFieldSchema("LoginPin", "Windows / BIOS Şifresi", "Text", Placeholder: "Test için gerekliyse"),
                    new RepairCustomFieldSchema("BackupRequired", "Veri Yedeği İstiyor mu?", "Bool"),
                    new RepairCustomFieldSchema("AdapterSpec", "Adaptör Volt / Amper", "Text", Placeholder: "Örn. 19V 3.42A / USB-C 65W")
                },
                faults: new[]
                {
                    "Açılmıyor / Tetik almıyor",
                    "Aşırı ısınıyor / Fan çok sesli",
                    "Mavi ekran / İşletim sistemi açılmıyor",
                    "Ekran kırık / Menteşe hasarlı",
                    "Şarj olmuyor / Batarya şişmiş",
                    "Klavye / Touchpad çalışmıyor"
                },
                accessories: new[] { "Şarj Adaptörü", "Güç Kablosu", "Çanta", "Mouse", "Harici Disk / USB" },
                deviceTypes: new[]
                {
                    "Laptop / Notebook",
                    "Masaüstü PC",
                    "All-in-One PC",
                    "Monitör",
                    "Yazıcı / Tarayıcı",
                    "Modem / Router / Switch"
                }),

            // 4. TELEFON & TABLET
            CreateCategory(
                name: "Telefon & Tablet",
                sectorPack: "Telefon",
                iconKey: "Phone24",
                sortOrder: 40,
                nowUtc: nowUtc,
                fields: new[]
                {
                    new RepairCustomFieldSchema("ImeiLast6", "IMEI / Seri (Son 6 Hane)", "Text", Placeholder: "IMEI doğrulama için"),
                    new RepairCustomFieldSchema("ScreenLockPin", "Ekran Kilidi / PIN", "Text", Placeholder: "Test izni varsa"),
                    new RepairCustomFieldSchema("LiquidDamage", "Sıvı Teması Var mı?", "Bool"),
                    new RepairCustomFieldSchema("SimRemoved", "SIM / SD Kart Müşteriye İade Edildi", "Bool")
                },
                faults: new[]
                {
                    "Ön cam / Ekran kırık",
                    "Dokunmatik çalışmıyor / Hayalet dokunma",
                    "Şarj soketi temassız / Şarj olmuyor",
                    "Batarya çabuk bitiyor / Şişmiş",
                    "Sıvı teması / Cihaz açılmıyor",
                    "Mikrofon / Ahize / Hoparlör sesi yok"
                },
                accessories: new[] { "Kılıf", "Şarj Kablosu", "Adaptör", "Kalem (Stylus)", "Kutu" },
                deviceTypes: new[]
                {
                    "Akıllı Telefon",
                    "Tablet",
                    "Akıllı Saat",
                    "Kablosuz Kulaklık"
                }),

            // 5. KOMBİ & İKLİMLENDİRME
            CreateCategory(
                name: "Kombi & İklimlendirme",
                sectorPack: "KombiIklim",
                iconKey: "Temperature24",
                sortOrder: 50,
                nowUtc: nowUtc,
                fields: new[]
                {
                    new RepairCustomFieldSchema("ErrorCode", "Ekrandaki Arıza Kodu", "Text", Placeholder: "Örn. F28, E01, E10, C6"),
                    new RepairCustomFieldSchema("PcbCode", "Elektronik Kart Kodu", "Text", Placeholder: "Örn. Honeywell / Bertelli kodu"),
                    new RepairCustomFieldSchema("IsCondensing", "Yoğuşmalı / Inverter mi?", "Bool"),
                    new RepairCustomFieldSchema("GasWaterPressure", "Su / Gaz Basıncı (Bar)", "Text", Placeholder: "Örn. 1.5 bar")
                },
                faults: new[]
                {
                    "Ateşleme yapmıyor / Alev kesiyor",
                    "Sıcak su vermiyor / Petekler ısınmıyor",
                    "Su akıtıyor / Basınç düşüyor",
                    "Elektronik kart arızası / Ekran yok",
                    "Soğutma / Isıtma performansı düşük",
                    "Fan / Sirkülasyon pompası sesli veya durmuş"
                },
                accessories: new[] { "Oda Termostatı", "Kumanda", "Elektronik Kart (Sökülü)", "Sensör / NTC Kablosu" },
                deviceTypes: new[]
                {
                    "Doğalgaz Kombi",
                    "Split Klima",
                    "VRF / Kaset Klima",
                    "Termosifon / Şofben",
                    "Kombi Elektronik Kartı"
                }),

            // 6. BEYAZ EŞYA
            CreateCategory(
                name: "Beyaz Eşya",
                sectorPack: "BeyazEsya",
                iconKey: "Home24",
                sortOrder: 60,
                nowUtc: nowUtc,
                fields: new[]
                {
                    new RepairCustomFieldSchema("ENrCode", "E-Nr / Prod No / Etiket Kodu", "Text", Placeholder: "Kapak içi teknik etiket kodu"),
                    new RepairCustomFieldSchema("DisplayErrorCode", "Ekrandaki Hata Kodu", "Text", Placeholder: "Örn. E18, F05, OE, UE"),
                    new RepairCustomFieldSchema("IsBuiltIn", "Ankastre Ürün mü?", "Bool"),
                    new RepairCustomFieldSchema("HasWarrantyDoc", "Garanti Belgesi / Fatura Var mı?", "Bool")
                },
                faults: new[]
                {
                    "Su almıyor / Su boşaltmıyor",
                    "Sıkmıyor / Kazan dönmüyor",
                    "Soğutmuyor / Alt bölüm ılık",
                    "Isıtmıyor / Rezistans arızası",
                    "Kapak kilidi açılmıyor / Kapanmıyor",
                    "Aşırı gürültü / Titreşim / Rulman sesi"
                },
                accessories: new[] { "Su Giriş Hortumu", "Güç Kablosu", "Elektronik Kart", "Sepet / Aksesuar" },
                deviceTypes: new[]
                {
                    "Çamaşır Makinesi",
                    "Bulaşık Makinesi",
                    "Buzdolabı / Derin Dondurucu",
                    "Kurutma Makinesi",
                    "Fırın / Ocak / Davlumbaz",
                    "Elektrikli Süpürge / Robot Süpürge"
                }),

            // 7. ELEKTRONİK KART & ENDÜSTRİYEL
            CreateCategory(
                name: "Elektronik Kart & Endüstriyel",
                sectorPack: "ElektronikKart",
                iconKey: "DeveloperBoard24",
                sortOrder: 70,
                nowUtc: nowUtc,
                fields: new[]
                {
                    new RepairCustomFieldSchema("BoardRevision", "Kart Revizyon / Parça Kodu", "Text", Placeholder: "PCB üzerindeki parça/revizyon kodu"),
                    new RepairCustomFieldSchema("SupplyVoltage", "Besleme Voltajı", "Choice", new[] { "12V DC", "24V DC", "48V DC", "220V AC", "380V AC (3 Faz)" }),
                    new RepairCustomFieldSchema("HasBurnDamage", "Yanık / Fiziksel Hasar Var mı?", "Bool"),
                    new RepairCustomFieldSchema("HasReferenceBoard", "Referans Sağlam Kart / Şema Var mı?", "Bool")
                },
                faults: new[]
                {
                    "Kısa devre / Sigorta attırıyor",
                    "Besleme katı yanık / Voltaj çıkmıyor",
                    "Haberleşme hatası (RS485 / Modbus / CAN)",
                    "Röle / IGBT / MOSFET çıkışı arızalı",
                    "Dokunmatik / HMI ekran tepki vermiyor",
                    "Sürücü aşırı akım / faz hatası veriyor"
                },
                accessories: new[] { "Klemens / Soket Grubu", "Besleme Kablosu", "Kontrol Paneli", "Referans Kart", "Şema / Doküman" },
                deviceTypes: new[]
                {
                    "PLC / HMI Panel",
                    "Frekans Sürücü / İnverter",
                    "Güç Kaynağı / UPS",
                    "Endüstriyel Anakart",
                    "Medikal / Laboratuvar Kartı",
                    "Asansör / Otomasyon Kartı"
                })
        };
    }

    private static RepairDeviceCategory CreateCategory(
        string name,
        string sectorPack,
        string iconKey,
        int sortOrder,
        DateTime nowUtc,
        RepairCustomFieldSchema[] fields,
        string[] faults,
        string[] accessories,
        string[] deviceTypes)
    {
        var category = new RepairDeviceCategory
        {
            Name = name,
            SectorPack = sectorPack,
            IconKey = iconKey,
            SortOrder = sortOrder,
            IsActive = true,
            IsSystem = true,
            CustomFieldsJson = JsonSerializer.Serialize(fields, JsonOptions),
            CommonFaultsJson = JsonSerializer.Serialize(faults, JsonOptions),
            DefaultAccessoriesJson = JsonSerializer.Serialize(accessories, JsonOptions),
            CreatedAtUtc = nowUtc
        };

        int typeOrder = 10;
        foreach (var typeName in deviceTypes)
        {
            category.DeviceTypes.Add(new RepairDeviceType
            {
                Name = typeName,
                SortOrder = typeOrder,
                IsActive = true,
                IsSystem = true,
                ExtraFieldsJson = "[]",
                CommonFaultsJson = "[]",
                CreatedAtUtc = nowUtc
            });
            typeOrder += 10;
        }

        return category;
    }
}
