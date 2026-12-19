using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using KamatekCrm.ApplicationCore.DTOs.Finance;

namespace KamatekCrm.ApplicationCore.Services;

// @anchor: finance-csv-exporter-accountant
/// <summary>
/// Mali Müşavir uyumlu saf CSV dışa aktarıcı:
/// UTF-8 BOM, ';' ayırıcı, tr-TR ondalık, RFC-4180 tırnaklama ve Excel formül enjeksiyonu koruması.
/// </summary>
public static class FinanceCsvExporter
{
    private static readonly CultureInfo TrCulture = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly Encoding Utf8WithBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public static string BuildCsvContent(IReadOnlyList<CashTransactionItemDto> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var sb = new StringBuilder(Math.Max(256, rows.Count * 120));
        sb.AppendLine("Id;Tarih;Hesap;Tip;OdemeYontemi;Kategori;Kaynak;ReferansNo;Musteri;Aciklama;GirisTutar;CikisTutar;Durum");

        foreach (var row in rows)
        {
            var dateStr = row.DateLocal.ToString("dd.MM.yyyy HH:mm", TrCulture);
            var tipStr = row.IsTransfer
                ? (row.IsIncome ? "Virman Giris" : "Virman Cikis")
                : (row.IsIncome ? "Gelir" : "Gider");

            var inflow = row.IsIncome ? row.Amount.ToString("N2", TrCulture) : "0,00";
            var outflow = !row.IsIncome ? row.Amount.ToString("N2", TrCulture) : "0,00";
            var status = row.IsReversed ? "Storno Edildi" : (row.ReversalOfId.HasValue ? "Storno Kaydi" : "Aktif");

            sb.Append(row.Id.ToString(CultureInfo.InvariantCulture)).Append(';')
              .Append(EscapeCsvField(dateStr)).Append(';')
              .Append(EscapeCsvField(row.AccountName)).Append(';')
              .Append(EscapeCsvField(tipStr)).Append(';')
              .Append(EscapeCsvField(row.PaymentMethod.ToString())).Append(';')
              .Append(EscapeCsvField(row.Category)).Append(';')
              .Append(EscapeCsvField(row.SourceModule)).Append(';')
              .Append(EscapeCsvField(row.ReferenceNumber)).Append(';')
              .Append(EscapeCsvField(row.CustomerName)).Append(';')
              .Append(EscapeCsvField(row.Description)).Append(';')
              .Append(EscapeCsvField(inflow)).Append(';')
              .Append(EscapeCsvField(outflow)).Append(';')
              .Append(EscapeCsvField(status))
              .AppendLine();
        }

        return sb.ToString();
    }

    public static void WriteToFile(IReadOnlyList<CashTransactionItemDto> rows, string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("Dosya yolu boş olamaz.", nameof(filePath));

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var content = BuildCsvContent(rows);
        File.WriteAllText(filePath, content, Utf8WithBom);
    }

    /// <summary>
    /// RFC-4180 tırnaklama + Excel/Calc formül enjeksiyon koruması (=, +, -, @, \t, \r).
    /// </summary>
    public static string EscapeCsvField(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var sanitized = value;
        var firstChar = sanitized[0];
        if (firstChar is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            sanitized = "'" + sanitized;
        }

        if (sanitized.IndexOfAny(new[] { ';', '"', '\r', '\n' }) >= 0)
        {
            return "\"" + sanitized.Replace("\"", "\"\"") + "\"";
        }

        return sanitized;
    }
}
