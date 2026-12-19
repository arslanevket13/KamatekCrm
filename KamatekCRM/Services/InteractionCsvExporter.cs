using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;

namespace KamatekCrm.Services;

/// <summary>
/// İletişim & Talepler kuyruğu CSV dışa aktarıcısı.
/// UTF-8 BOM, ';' ayırıcı, RFC-4180 tırnaklama ve Excel formül enjeksiyonu koruması (=,+,-,@,\t,\r).
/// </summary>
public static class InteractionCsvExporter
{
    public static async Task WriteToFileAsync(
        IReadOnlyList<SmartQueueItemDto> items,
        string filePath,
        CancellationToken ct = default)
    {
        if (items is null)
            throw new ArgumentNullException(nameof(items));
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("CSV dosya yolu boş olamaz.", nameof(filePath));

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine("TalepNo;Arayan;Telefon;Musteri;Kanal;Tur;Oncelik;Durum;Sorumlu;SLA_Takip;Gecikmis;BagliKayit;OlusturmaTarihi");

        foreach (var i in items)
        {
            var createdLocal = i.CreatedDateUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
            sb.Append(Escape(i.InteractionNumber)).Append(';')
              .Append(Escape(i.CallerName)).Append(';')
              .Append(Escape(i.CallerPhone)).Append(';')
              .Append(Escape(i.CustomerName)).Append(';')
              .Append(Escape(i.Channel.ToString())).Append(';')
              .Append(Escape(i.RequestType.ToString())).Append(';')
              .Append(Escape(i.Priority.ToString())).Append(';')
              .Append(Escape(i.Status.ToString())).Append(';')
              .Append(Escape(i.OwnerLabel)).Append(';')
              .Append(Escape(i.RemainingLabel)).Append(';')
              .Append(Escape(i.IsOverdue ? "Evet" : "Hayir")).Append(';')
              .Append(Escape(i.ConversionLabel)).Append(';')
              .AppendLine(Escape(createdLocal));
        }

        await File.WriteAllTextAsync(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), ct);
    }

    private static string Escape(string? raw)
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
