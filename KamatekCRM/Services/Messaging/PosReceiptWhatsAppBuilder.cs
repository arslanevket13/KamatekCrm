using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;

namespace KamatekCrm.Services.Messaging;

public sealed record DigitalReceiptLineDto(string ProductName, int Quantity, decimal LineTotal);

public sealed record SalesOrderReceiptShareDto(
    string OrderNumber,
    DateTime SaleDateLocal,
    string CustomerName,
    decimal TotalAmount,
    string PaymentMethod,
    IReadOnlyList<DigitalReceiptLineDto> Lines);

public sealed record DigitalReceiptWhatsAppResult(
    string FullMessage,
    string WhatsAppUrl,
    bool UsedCompactMode,
    bool UsedClipboardFallback);

// @anchor: su2a-u01-pos-receipt-whatsapp-builder
public static class PosReceiptWhatsAppBuilder
{
    public const int MaxSafeWaUrlLength = 2000;

    public static DigitalReceiptWhatsAppResult Build(
        SalesOrderReceiptShareDto dto,
        string? phone,
        IQuickMessageTemplateService quickMessage,
        IPersonalDataProtectionService? pdp = null)
    {
        var safePhone = string.IsNullOrWhiteSpace(phone)
            ? null
            : (pdp is not null && !pdp.CanView(PersonalDataKind.Phone) ? null : phone);

        var full = Format(dto, compact: false);
        var fullUrl = quickMessage.BuildWhatsAppUrl(safePhone, full) ?? "https://wa.me/";
        if (fullUrl.Length <= MaxSafeWaUrlLength)
            return new DigitalReceiptWhatsAppResult(full, fullUrl, false, false);

        var compact = Format(dto, compact: true);
        var compactUrl = quickMessage.BuildWhatsAppUrl(safePhone, compact) ?? "https://wa.me/";
        if (compactUrl.Length <= MaxSafeWaUrlLength)
            return new DigitalReceiptWhatsAppResult(full, compactUrl, true, false);

        var normalized = quickMessage.NormalizeTrPhoneForWhatsApp(safePhone);
        var bareUrl = string.IsNullOrWhiteSpace(normalized) ? "https://wa.me/" : $"https://wa.me/{normalized}";
        return new DigitalReceiptWhatsAppResult(full, bareUrl, true, true);
    }

    private static string Format(SalesOrderReceiptShareDto dto, bool compact)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"*SATIŞ FİŞİ — {dto.OrderNumber}*");
        sb.AppendLine($"Tarih: {dto.SaleDateLocal:dd.MM.yyyy HH:mm}");
        if (!string.IsNullOrWhiteSpace(dto.CustomerName))
            sb.AppendLine($"Müşteri: {dto.CustomerName}");

        if (!compact && dto.Lines.Count > 0)
        {
            sb.AppendLine();
            foreach (var line in dto.Lines.Take(15))
                sb.AppendLine($"• {line.ProductName} x{line.Quantity} = {line.LineTotal:N2} ₺");
        }

        sb.AppendLine();
        sb.AppendLine($"*Toplam: {dto.TotalAmount:N2} ₺* ({dto.PaymentMethod})");
        sb.Append("Teşekkür ederiz.");
        return sb.ToString();
    }
}
