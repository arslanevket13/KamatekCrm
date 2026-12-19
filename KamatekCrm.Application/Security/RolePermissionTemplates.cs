using System;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.Security;

public sealed record PermissionDescriptor(
    ApplicationPermission Permission,
    string GroupName,
    string DisplayName,
    string Description);

/// <summary>
/// 7 standart rol şablonu ve tüm ApplicationPermission değerlerinin modül grupları.
/// WPF ve Web API tarafından ortak tek kaynak olarak kullanılır.
/// </summary>
public static class RolePermissionTemplates
{
    public static readonly IReadOnlyList<PermissionDescriptor> AllPermissions = new[]
    {
        new PermissionDescriptor(ApplicationPermission.ViewFinance, "Finans & Kasa", "Finans & Kasa Erişimi", "Kasa, banka, tahsilat ve gelir-gider hareketlerini görüntüler."),
        new PermissionDescriptor(ApplicationPermission.ViewCosts, "Finans & Kasa", "Maliyet & Kâr Marjı", "Alış fiyatları, ortalama maliyet ve kâr marjını görür."),

        new PermissionDescriptor(ApplicationPermission.ExecuteSales, "Satış & POS", "Satış Tamamlama (POS)", "Perakende satış, hızlı kasa ve tahsilat işlemi yapar."),
        new PermissionDescriptor(ApplicationPermission.ProcessReturns, "Satış & POS", "İade İşlemleri", "Satış ve satın alma iade kayıtları oluşturur."),
        new PermissionDescriptor(ApplicationPermission.ManageQuotes, "Satış & POS", "Teklif Yönetimi", "Standart ve proje teklifi hazırlar, revize eder."),

        new PermissionDescriptor(ApplicationPermission.AdjustInventory, "Stok & Depo", "Stok & Sayım Düzeltme", "Depo giriş/çıkış, transfer ve stok sayım farkı işler."),
        new PermissionDescriptor(ApplicationPermission.ApprovePurchase, "Stok & Depo", "Satın Alma Onayı", "Satın alma siparişi (PO) ve mal kabul onaylar."),

        new PermissionDescriptor(ApplicationPermission.ManageServiceJobs, "Servis & Tamir", "Servis & İş Emri Yönetimi", "Arıza, keşif, montaj ve tamir iş emirlerini yönetir."),

        new PermissionDescriptor(ApplicationPermission.ViewCustomerContactData, "Müşteri & Tedarikçi", "İletişim Bilgileri", "Müşteri ve tedarikçi telefon, e-posta, adres bilgilerini görür."),
        new PermissionDescriptor(ApplicationPermission.ViewCustomerIdentityData, "Müşteri & Tedarikçi", "Kimlik & Vergi Bilgileri", "TCKN, vergi no ve hassas cari kimlik verilerini görür."),

        new PermissionDescriptor(ApplicationPermission.ManageUsers, "Sistem & Güvenlik", "Kullanıcı & Yetki Yönetimi", "Kullanıcı oluşturur, rol/limit atar ve kilit açar."),
        new PermissionDescriptor(ApplicationPermission.AccessSettings, "Sistem & Güvenlik", "Sistem Ayarları", "Firma, veritabanı, yedekleme ve entegrasyon ayarlarına erişir."),
        new PermissionDescriptor(ApplicationPermission.DeleteRecords, "Sistem & Güvenlik", "Kayıt Silme / Pasife Alma", "Kritik kayıtları iptal eder veya pasife alır."),
        new PermissionDescriptor(ApplicationPermission.AccessDiagnostics, "Sistem & Güvenlik", "Geliştirici Tanılama", "Geliştirici tanılama merkezine erişim (yalnızca yetkili geliştiriciler).")
    };

    private static readonly IReadOnlyDictionary<string, HashSet<ApplicationPermission>> Templates =
        new Dictionary<string, HashSet<ApplicationPermission>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Admin"] = new()
            {
                ApplicationPermission.ManageServiceJobs,
                ApplicationPermission.ExecuteSales,
                ApplicationPermission.AdjustInventory,
                ApplicationPermission.ApprovePurchase,
                ApplicationPermission.ViewFinance,
                ApplicationPermission.DeleteRecords,
                ApplicationPermission.AccessSettings,
                ApplicationPermission.ManageUsers,
                ApplicationPermission.ViewCustomerContactData,
                ApplicationPermission.ViewCustomerIdentityData,
                ApplicationPermission.ProcessReturns,
                ApplicationPermission.ManageQuotes,
                ApplicationPermission.ViewCosts
            },
            ["Accounting"] = new()
            {
                ApplicationPermission.ViewFinance,
                ApplicationPermission.ViewCosts,
                ApplicationPermission.ViewCustomerContactData,
                ApplicationPermission.ViewCustomerIdentityData,
                ApplicationPermission.ApprovePurchase,
                ApplicationPermission.ProcessReturns
            },
            ["Cashier"] = new()
            {
                ApplicationPermission.ExecuteSales,
                ApplicationPermission.ViewCustomerContactData,
                ApplicationPermission.ProcessReturns
            },
            ["Technician"] = new()
            {
                ApplicationPermission.ManageServiceJobs,
                ApplicationPermission.ExecuteSales,
                ApplicationPermission.ManageQuotes,
                ApplicationPermission.ViewCustomerContactData
            },
            ["Warehouse"] = new()
            {
                ApplicationPermission.AdjustInventory,
                ApplicationPermission.ApprovePurchase,
                ApplicationPermission.ViewCosts,
                ApplicationPermission.ProcessReturns
            },
            ["Sales"] = new()
            {
                ApplicationPermission.ExecuteSales,
                ApplicationPermission.ManageQuotes,
                ApplicationPermission.ViewCustomerContactData,
                ApplicationPermission.ViewCustomerIdentityData
            },
            ["Viewer"] = new()
        };

    /// <summary>
    /// Eski/yerel rol adlarını (Patron, Manager, Personel, Muhasebe vb.) standart rol anahtarına dönüştürür.
    /// </summary>
    public static string NormalizeRole(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
            return "Viewer";

        return role.Trim().ToLowerInvariant() switch
        {
            "admin" or "patron" or "yönetici" or "yonetici" or "manager" => "Admin",
            "accounting" or "muhasebe" => "Accounting",
            "cashier" or "kasiyer" or "pos" => "Cashier",
            "technician" or "teknisyen" or "personel" => "Technician",
            "warehouse" or "depo" => "Warehouse",
            "sales" or "satış" or "satis" => "Sales",
            "viewer" or "izleyici" => "Viewer",
            _ => role.Trim()
        };
    }

    public static bool IsAdminRole(string? role) =>
        string.Equals(NormalizeRole(role), "Admin", StringComparison.OrdinalIgnoreCase);

    public static bool HasRoleDefault(string? role, ApplicationPermission permission)
    {
        if (permission == ApplicationPermission.AccessDiagnostics)
            return false;

        var normalized = NormalizeRole(role);
        return Templates.TryGetValue(normalized, out var set) && set.Contains(permission);
    }

    public static IReadOnlyCollection<ApplicationPermission> GetRoleDefaultPermissions(string? role)
    {
        var normalized = NormalizeRole(role);
        return Templates.TryGetValue(normalized, out var set)
            ? set
            : Array.Empty<ApplicationPermission>();
    }
}
