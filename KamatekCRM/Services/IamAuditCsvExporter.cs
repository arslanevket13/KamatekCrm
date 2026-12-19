using System;
using System.IO;
using System.Text;
using KamatekCrm.ApplicationCore.DTOs.Users;

namespace KamatekCrm.Services;

/// <summary>
/// IAM 360 Güvenlik & Yetki Denetim Raporu CSV dışa aktarıcısı.
/// UTF-8 BOM, ';' ayırıcı, RFC-4180 tırnaklama ve Excel formül enjeksiyonu koruması (=,+,-,@,\t,\r).
/// </summary>
public static class IamAuditCsvExporter
{
    public static void ExportToFile(SecurityAuditExportDto model, string filePath)
    {
        if (model is null)
            throw new ArgumentNullException(nameof(model));
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("CSV dosya yolu boş olamaz.", nameof(filePath));

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine("KullaniciId;KullaniciAdi;AdSoyad;Rol;Durum;SonGiris;YetkiIstisnaSayisi;MaksIskontoYuzde;MaliyetAltiSatis;DepoKapsami;AktifOturumSayisi");

        foreach (var r in model.Rows)
        {
            var status = r.IsLockedOut ? "Kilitli" : (r.IsActive ? "Aktif" : "Pasif");
            var lastLogin = r.LastLoginDateUtc.HasValue
                ? r.LastLoginDateUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                : string.Empty;
            var discount = r.MaxDiscountPercent.HasValue ? r.MaxDiscountPercent.Value.ToString("0.##") : "Varsayilan";
            var belowCost = r.CanSellBelowCost ? "Evet" : "Hayir";
            var warehouseScope = r.AllowedWarehouseCount == 0 ? "Tumu" : $"{r.AllowedWarehouseCount} depo";

            sb.Append(EscapeCsvField(r.UserId.ToString())).Append(';')
              .Append(EscapeCsvField(r.Username)).Append(';')
              .Append(EscapeCsvField(r.FullName)).Append(';')
              .Append(EscapeCsvField(r.Role)).Append(';')
              .Append(EscapeCsvField(status)).Append(';')
              .Append(EscapeCsvField(lastLogin)).Append(';')
              .Append(EscapeCsvField(r.OverrideCount.ToString())).Append(';')
              .Append(EscapeCsvField(discount)).Append(';')
              .Append(EscapeCsvField(belowCost)).Append(';')
              .Append(EscapeCsvField(warehouseScope)).Append(';')
              .AppendLine(EscapeCsvField(r.ActiveSessionCount.ToString()));
        }

        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string EscapeCsvField(string? raw)
    {
        var value = raw ?? string.Empty;
        if (value.Length > 0 && (value[0] == '=' || value[0] == '+' || value[0] == '-' || value[0] == '@' || value[0] == '\t' || value[0] == '\r'))
        {
            value = "'" + value;
        }

        if (value.Contains(';') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        return value;
    }
}
