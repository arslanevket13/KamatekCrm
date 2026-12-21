using System;
using System.IO;
using System.Linq;
using KamatekCrm.ApplicationCore.DTOs.Analytics;
using KamatekCrm.Settings;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace KamatekCrm.Services
{
    public partial class PdfService
    {
        // @anchor: analytics-executive-pdf-an3a
        public void GenerateAnalyticsExecutivePdf(AnalyticsExecutivePdfModel model, string filePath)
        {
            if (model is null)
                throw new ArgumentNullException(nameof(model));
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("PDF dosya yolu boş olamaz.", nameof(filePath));

            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            var brand = AppSettings.GetBrandProfile();
            var companyName = string.IsNullOrWhiteSpace(brand.CompanyName) ? "KAMATEK CRM" : brand.CompanyName.Trim();
            var generatedLocal = model.GeneratedAtUtc.ToLocalTime();
            var ws = model.Workspace;

            Color primaryColor = Color.FromHex("#1E3A8A");
            Color darkText = Color.FromHex("#0F172A");
            Color mutedText = Color.FromHex("#475569");
            Color borderColor = Color.FromHex("#CBD5E1");
            Color cardBg = Color.FromHex("#F8FAFC");
            Color successText = Color.FromHex("#15803D");
            Color dangerText = Color.FromHex("#B91C1C");

            Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(26);
                    page.DefaultTextStyle(x => x.FontFamily("Segoe UI").FontSize(9f).FontColor(darkText));

                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(left =>
                            {
                                left.Item().Text(companyName).FontSize(16).Bold().FontColor(primaryColor);
                                left.Item().Text($"Yönetici Analitik Paketi — {model.PeriodLabel}").FontSize(11).SemiBold().FontColor(darkText);
                            });
                            row.ConstantItem(180).AlignRight().Column(right =>
                            {
                                right.Item().AlignRight().Text($"Tarih: {generatedLocal:dd.MM.yyyy HH:mm}").FontSize(8.5f).FontColor(mutedText);
                                right.Item().AlignRight().Text($"Oluşturan: {model.GeneratedBy}").FontSize(8.5f).FontColor(mutedText);
                            });
                        });
                        col.Item().PaddingTop(8).LineHorizontal(1).LineColor(borderColor);
                    });

                    page.Content().PaddingTop(12).Column(col =>
                    {
                        col.Spacing(10);

                        col.Item().Border(1).BorderColor(borderColor).Background(cardBg).Padding(10).Column(box =>
                        {
                            box.Spacing(4);
                            Color opColor = ws.NetOperatingProfit >= 0m ? successText : dangerText;
                            box.Item().Row(r =>
                            {
                                r.RelativeItem().Text($"Net Satış: {ws.NetSales:N2} ₺").Bold();
                                r.RelativeItem().Text($"İadeler: {ws.SalesReturnsTotal:N2} ₺").FontColor(mutedText);
                                r.RelativeItem().Text($"Operasyonel Net: {ws.NetOperatingProfit:N2} ₺").Bold().FontColor(opColor);
                            });
                            box.Item().Row(r =>
                            {
                                r.RelativeItem().Text($"Toplam İş: {ws.TotalServiceJobs} (Tamamlanan: {ws.CompletedServiceJobs})");
                                r.RelativeItem().Text($"Başarı Oranı: %{ws.ServiceSuccessRate:N1}");
                                string profitText = ws.CostMasked
                                    ? "Brüt Kâr: Yetki gerekli"
                                    : $"Brüt Kâr: {ws.GrossProfit ?? 0m:N2} ₺ (%{ws.GrossMarginPercent ?? 0m:N1})";
                                r.RelativeItem().Text(profitText);
                            });
                        });

                        if (ws.TopTechnicians.Any())
                        {
                            col.Item().Text("En İyi Teknisyenler (Top 5)").FontSize(10.5f).Bold().FontColor(primaryColor);
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(c =>
                                {
                                    c.RelativeColumn();
                                    c.ConstantColumn(100);
                                });
                                table.Header(h =>
                                {
                                    h.Cell().PaddingBottom(3).Text("Teknisyen").SemiBold();
                                    h.Cell().PaddingBottom(3).AlignRight().Text("Tamamlanan İş").SemiBold();
                                });
                                foreach (var t in ws.TopTechnicians.Take(5))
                                {
                                    table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3).Text(t.Label);
                                    table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3).AlignRight().Text(t.Count.ToString());
                                }
                            });
                        }

                        if (ws.NetSalesTrend.Any())
                        {
                            col.Item().Text("Son 6 Ay Net Satış Trendi").FontSize(10.5f).Bold().FontColor(primaryColor);
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(c =>
                                {
                                    c.RelativeColumn();
                                    c.ConstantColumn(110);
                                    c.ConstantColumn(100);
                                });
                                table.Header(h =>
                                {
                                    h.Cell().PaddingBottom(3).Text("Dönem").SemiBold();
                                    h.Cell().PaddingBottom(3).AlignRight().Text("Net Satış").SemiBold();
                                    h.Cell().PaddingBottom(3).AlignRight().Text("İade").SemiBold();
                                });
                                foreach (var p in ws.NetSalesTrend)
                                {
                                    table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3).Text(p.Label);
                                    table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3).AlignRight().Text($"{p.Value:N2} ₺");
                                    table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3).AlignRight().Text($"{p.SecondaryValue:N2} ₺");
                                }
                            });
                        }
                    });

                    page.Footer().AlignCenter().Text(text =>
                    {
                        text.Span($"{companyName} · Analitik Yönetici Paketi · Sayfa ").FontSize(8).FontColor(mutedText);
                        text.CurrentPageNumber().FontSize(8).FontColor(mutedText);
                        text.Span(" / ").FontSize(8).FontColor(mutedText);
                        text.TotalPages().FontSize(8).FontColor(mutedText);
                    });
                });
            }).GeneratePdf(filePath);
        }
    }
}
