using System;
using System.Text;
using KamatekCrm.ApplicationCore.Interfaces;

namespace KamatekCrm.Services.Messaging;

public sealed record BossDigestWhatsAppResult(
    string Message,
    string WhatsAppUrl,
    bool UsedClipboardFallback);

// @anchor: su1a-u11-boss-digest-whatsapp
public static class BossDigestWhatsAppBuilder
{
    public const int MaxSafeWaUrlLength = 2000;

    public static BossDigestWhatsAppResult Build(
        BossDigestDto dto,
        IQuickMessageTemplateService quickMessage,
        string? targetPhone = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"*PATRON AKŞAM ÖZETİ — {dto.LocalDate:dd.MM.yyyy}*");
        sb.AppendLine($"Net Ciro: {dto.NetSalesRevenue:N2} ₺ ({dto.SalesCount} satış)");
        if (dto.SalesReturnsTotal > 0m)
            sb.AppendLine($"İade: {dto.SalesReturnsTotal:N2} ₺");

        if (!dto.CostMasked && dto.GrossProfit.HasValue)
            sb.AppendLine($"Brüt Kâr: {dto.GrossProfit.Value:N2} ₺ (%{dto.GrossMarginPct ?? 0m:N1})");

        sb.AppendLine($"Kasa/Banka: {dto.LiquidBalance:N2} ₺ (+{dto.DayCashIn:N0} / -{dto.DayCashOut:N0})");
        sb.AppendLine($"İşler: {dto.CompletedJobsToday} bitti | {dto.OverdueOpenJobs} gecikmiş | {dto.WaitingForPartsJobs} parça bekliyor");
        sb.AppendLine($"Uyarılar: {dto.CriticalStockCount} kritik stok | {dto.OpenQuoteCostDriftCount} teklif sapma | {dto.DataHygieneCriticalCount} veri anomalisi");

        var msg = sb.ToString().TrimEnd();
        var url = quickMessage.BuildWhatsAppUrl(targetPhone, msg) ?? "https://wa.me/";
        if (url.Length <= MaxSafeWaUrlLength)
            return new BossDigestWhatsAppResult(msg, url, false);

        var normalized = quickMessage.NormalizeTrPhoneForWhatsApp(targetPhone);
        var bareUrl = string.IsNullOrWhiteSpace(normalized) ? "https://wa.me/" : $"https://wa.me/{normalized}";
        return new BossDigestWhatsAppResult(msg, bareUrl, true);
    }
}
