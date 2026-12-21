using System;
using System.IO;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Settings;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace KamatekCrm.Services
{
    public partial class PdfService
    {
        // @anchor: su1a-u11-boss-digest-pdf
        public void GenerateBossDigestPdf(BossDigestDto dto, string filePath)
        {
            if (dto is null) throw new ArgumentNullException(nameof(dto));
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("PDF dosya yolu boş olamaz.", nameof(filePath));

            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            var brand = AppSettings.GetBrandProfile();
            var companyName = string.IsNullOrWhiteSpace(brand.CompanyName) ? "KAMATEK CRM" : brand.CompanyName.Trim();
            var generatedLocal = dto.GeneratedAtUtc.ToLocalTime();

            Color primaryColor = Color.FromHex("#182649");
            Color darkText = Color.FromHex("#0F172A");
            Color mutedText = Color.FromHex("#475569");
            Color borderColor = Color.FromHex("#CBD5E1");
            Color cardBg = Color.FromHex("#F8FAFC");
            Color successText = Color.FromHex("#15803D");
            Color dangerText = Color.FromHex("#B91C1C");
            Color warnText = Color.FromHex("#B45309");

            Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(28);
                    page.DefaultTextStyle(x => x.FontFamily("Segoe UI").FontSize(9.5f).FontColor(darkText));

                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(c =>
                            {
                                c.Item().Text(companyName).FontSize(14).Bold().FontColor(primaryColor);
                                c.Item().Text($"Patron Akşam Özeti — {dto.LocalDate:dd.MM.yyyy}").FontSize(11).SemiBold().FontColor(darkText);
                            });
                            row.ConstantItem(150).AlignRight().Text($"Oluşturma: {generatedLocal:dd.MM.yyyy HH:mm}").FontSize(8).FontColor(mutedText);
                        });
                        col.Item().PaddingTop(6).LineHorizontal(1).LineColor(primaryColor);
                    });

                    page.Content().PaddingTop(14).Column(col =>
                    {
                        col.Spacing(12);

                        col.Item().Row(row =>
                        {
                            row.Spacing(10);
                            row.RelativeItem().Background(cardBg).Border(1).BorderColor(borderColor).Padding(10).Column(c =>
                            {
                                c.Item().Text("Net Günlük Ciro").FontSize(8).FontColor(mutedText);
                                c.Item().Text($"{dto.NetSalesRevenue:N2} ₺").FontSize(15).Bold().FontColor(primaryColor);
                                c.Item().Text($"{dto.SalesCount} satış | İade: {dto.SalesReturnsTotal:N2} ₺").FontSize(8).FontColor(mutedText);
                            });

                            row.RelativeItem().Background(cardBg).Border(1).BorderColor(borderColor).Padding(10).Column(c =>
                            {
                                c.Item().Text("Likit Kasa / Banka").FontSize(8).FontColor(mutedText);
                                c.Item().Text($"{dto.LiquidBalance:N2} ₺").FontSize(15).Bold().FontColor(successText);
                                c.Item().Text($"Giriş: {dto.DayCashIn:N2} ₺ | Çıkış: {dto.DayCashOut:N2} ₺").FontSize(8).FontColor(mutedText);
                            });
                        });

                        if (!dto.CostMasked && dto.GrossProfit.HasValue)
                        {
                            Color profitColor = dto.GrossProfit.Value >= 0m ? successText : dangerText;
                            col.Item().Background(cardBg).Border(1).BorderColor(borderColor).Padding(10).Row(row =>
                            {
                                row.RelativeItem().Text("Tahmini Brüt Kâr (Maliyet Yetkili)").SemiBold().FontColor(mutedText);
                                row.ConstantItem(180).AlignRight()
                                    .Text($"{dto.GrossProfit.Value:N2} ₺ (%{dto.GrossMarginPct ?? 0m:N1})")
                                    .Bold().FontColor(profitColor);
                            });
                        }
                        else
                        {
                            col.Item().Background(cardBg).Border(1).BorderColor(borderColor).Padding(8)
                                .Text("Bilgi: Brüt kâr ve marj bilgileri ViewCosts yetki politikası gereği gizlenmiştir.")
                                .FontSize(8).Italic().FontColor(mutedText);
                        }

                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(cols =>
                            {
                                cols.RelativeColumn(3);
                                cols.RelativeColumn(1);
                            });

                            table.Header(h =>
                            {
                                h.Cell().Background(primaryColor).Padding(6).Text("Operasyonel Gösterge").Bold().FontColor(Colors.White);
                                h.Cell().Background(primaryColor).Padding(6).AlignRight().Text("Değer").Bold().FontColor(Colors.White);
                            });

                            void AddRow(string label, string value, Color valueColor)
                            {
                                table.Cell().BorderBottom(0.5f).BorderColor(borderColor).Padding(6).Text(label);
                                table.Cell().BorderBottom(0.5f).BorderColor(borderColor).Padding(6).AlignRight().Text(value).Bold().FontColor(valueColor);
                            }

                            AddRow("Bugün Tamamlanan İş Emri", $"{dto.CompletedJobsToday}", successText);
                            AddRow("SLA Gecikmiş Açık İş", $"{dto.OverdueOpenJobs}", dto.OverdueOpenJobs > 0 ? dangerText : darkText);
                            AddRow("Parça Bekleyen İş", $"{dto.WaitingForPartsJobs}", dto.WaitingForPartsJobs > 0 ? warnText : darkText);
                            AddRow("Kritik Stoktaki Ürün", $"{dto.CriticalStockCount}", dto.CriticalStockCount > 0 ? warnText : darkText);
                            AddRow("Maliyet Sapmalı Açık Teklif", $"{dto.OpenQuoteCostDriftCount}", dto.OpenQuoteCostDriftCount > 0 ? dangerText : darkText);
                            AddRow("Kritik Veri Hijyeni Anomalisi", $"{dto.DataHygieneCriticalCount}", dto.DataHygieneCriticalCount > 0 ? dangerText : darkText);
                        });
                    });

                    page.Footer().AlignCenter().Text($"{companyName} · Otomatik Gün Sonu Kapanış Özeti").FontSize(8).FontColor(mutedText);
                });
            }).GeneratePdf(filePath);
        }
    }
}
