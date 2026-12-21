using System;
using System.IO;
using System.Linq;
using KamatekCrm.ApplicationCore.DTOs.Suppliers;
using KamatekCrm.Settings;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace KamatekCrm.Services
{
    public partial class PdfService
    {
        // @anchor: supplier360-summary-pdf
        public void GenerateSupplier360SummaryPdf(Supplier360PdfModel model, string filePath)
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
            var sc = model.Scorecard;

            Color primaryColor = Color.FromHex("#1E3A8A");
            Color darkText = Color.FromHex("#0F172A");
            Color mutedText = Color.FromHex("#475569");
            Color borderColor = Color.FromHex("#CBD5E1");
            Color cardBg = Color.FromHex("#F8FAFC");
            Color dangerText = Color.FromHex("#B91C1C");
            Color successText = Color.FromHex("#15803D");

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
                                left.Item().Text($"Tedarikçi 360 Özet Raporu — {model.SupplierName}").FontSize(11).SemiBold().FontColor(darkText);
                            });
                            row.ConstantItem(180).AlignRight().Column(right =>
                            {
                                right.Item().AlignRight().Text($"Rapor Tarihi: {generatedLocal:dd.MM.yyyy HH:mm}").FontSize(8.5f).FontColor(mutedText);
                                right.Item().AlignRight().Text($"Oluşturan: {model.GeneratedBy}").FontSize(8.5f).FontColor(mutedText);
                            });
                        });
                        col.Item().PaddingTop(8).LineHorizontal(1).LineColor(borderColor);
                    });

                    page.Content().PaddingTop(12).Column(col =>
                    {
                        col.Spacing(10);

                        // Profil & Karne Kartı
                        col.Item().Border(1).BorderColor(borderColor).Background(cardBg).Padding(10).Column(info =>
                        {
                            info.Spacing(4);
                            info.Item().Text(model.SupplierName).FontSize(12).Bold().FontColor(darkText);
                            info.Item().Text($"Tel: {model.Phone ?? "-"}  |  E-posta: {model.Email ?? "-"}  |  Vergi: {model.TaxInfo ?? "-"}").FontSize(8.5f).FontColor(mutedText);
                            if (!string.IsNullOrWhiteSpace(model.Address))
                                info.Item().Text($"Adres: {model.Address}").FontSize(8.5f).FontColor(mutedText);

                            Color scoreColor = sc.ScoreOutOf100 >= 75 ? successText : dangerText;
                            info.Item().PaddingTop(4).Row(metrics =>
                            {
                                metrics.RelativeItem().Text($"Karne: {sc.ScoreOutOf100}/100").Bold().FontColor(scoreColor);
                                metrics.RelativeItem().Text($"Sipariş: {sc.TotalOrdersCount} (Teslim: {(sc.OnTimeDeliveryPercent.HasValue ? $"{sc.OnTimeDeliveryPercent:N1}%" : "-")})");
                                metrics.RelativeItem().Text($"Açık Bakiye: {sc.OpenBalance:N2} ₺").FontColor(sc.OverdueBalance > 0m ? dangerText : darkText);
                                metrics.RelativeItem().Text($"Açık RMA: {sc.OpenRmaCount}/{sc.TotalRmaCount}");
                            });
                        });

                        // Yaklaşan Hatırlatıcılar
                        if (model.UpcomingReminders.Any())
                        {
                            col.Item().Text("Yaklaşan Hatırlatıcılar").FontSize(10.5f).Bold().FontColor(primaryColor);
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(c =>
                                {
                                    c.ConstantColumn(95);
                                    c.RelativeColumn();
                                    c.ConstantColumn(75);
                                });
                                table.Header(h =>
                                {
                                    h.Cell().PaddingBottom(3).Text("Tarih").SemiBold();
                                    h.Cell().PaddingBottom(3).Text("Başlık").SemiBold();
                                    h.Cell().PaddingBottom(3).Text("Öncelik").SemiBold();
                                });
                                foreach (var rem in model.UpcomingReminders.Take(8))
                                {
                                    Color dueColor = rem.IsOverdue ? dangerText : darkText;
                                    table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3)
                                        .Text(rem.DueAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm")).FontColor(dueColor);
                                    table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3).Text(rem.Title);
                                    table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3).Text(rem.Priority);
                                }
                            });
                        }

                        // Son 15 Zaman Çizelgesi Olayı
                        col.Item().Text("Son Zaman Çizelgesi Olayları").FontSize(10.5f).Bold().FontColor(primaryColor);
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(c =>
                            {
                                c.ConstantColumn(90);
                                c.ConstantColumn(65);
                                c.RelativeColumn();
                                c.ConstantColumn(80);
                            });
                            table.Header(h =>
                            {
                                h.Cell().PaddingBottom(3).Text("Tarih").SemiBold();
                                h.Cell().PaddingBottom(3).Text("Tür").SemiBold();
                                h.Cell().PaddingBottom(3).Text("Özet").SemiBold();
                                h.Cell().PaddingBottom(3).AlignRight().Text("Tutar").SemiBold();
                            });

                            foreach (var item in model.RecentTimeline.Take(15))
                            {
                                table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3)
                                    .Text(item.OccurredAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm")).FontSize(8f);
                                table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3)
                                    .Text(item.EventType).FontSize(8f).FontColor(mutedText);
                                table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3)
                                    .Text($"{item.Title} — {item.Subtitle}".Trim(' ', '—')).FontSize(8f);
                                table.Cell().BorderTop(0.5f).BorderColor(borderColor).PaddingVertical(3).AlignRight()
                                    .Text(item.Amount.HasValue ? $"{item.Amount.Value:N2} ₺" : "-").FontSize(8f);
                            }
                        });
                    });

                    page.Footer().AlignCenter().Text(text =>
                    {
                        text.Span($"{companyName} · Tedarikçi 360 Raporu · Sayfa ").FontSize(8).FontColor(mutedText);
                        text.CurrentPageNumber().FontSize(8).FontColor(mutedText);
                        text.Span(" / ").FontSize(8).FontColor(mutedText);
                        text.TotalPages().FontSize(8).FontColor(mutedText);
                    });
                });
            }).GeneratePdf(filePath);
        }
    }
}
