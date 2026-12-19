using System;
using System.IO;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.Settings;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace KamatekCrm.Services
{
    public partial class PdfService
    {
        // @anchor: interaction-summary-360-pdf
        public void GenerateInteractionSummaryPdf(InteractionSummaryPdfModel model, string filePath)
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
            var interaction = model.Interaction;
            var generatedLocal = model.GeneratedAtUtc.ToLocalTime();

            Color primaryColor = Color.FromHex("#1E3A8A");
            Color darkText = Color.FromHex("#0F172A");
            Color mutedText = Color.FromHex("#475569");
            Color borderColor = Color.FromHex("#CBD5E1");
            Color cardBg = Color.FromHex("#F8FAFC");
            Color whiteColor = Colors.White;

            Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(26);
                    page.DefaultTextStyle(x => x.FontFamily("Segoe UI").FontSize(9.5f).FontColor(darkText));

                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(left =>
                            {
                                left.Item().Text(companyName).FontSize(16).Bold().FontColor(primaryColor);
                                left.Item().Text($"Talep 360 Özet Raporu — {interaction.InteractionNumber}").FontSize(11).SemiBold().FontColor(darkText);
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

                        // Kimlik & Özet Kartı
                        col.Item().Border(1).BorderColor(borderColor).Background(cardBg).Padding(10).Column(info =>
                        {
                            info.Spacing(4);
                            info.Item().Text(interaction.Subject).FontSize(12).Bold().FontColor(darkText);
                            info.Item().Text($"Arayan / Müşteri: {interaction.CallerName} ({interaction.CallerPhone}) — {interaction.CustomerName}").FontSize(9.5f);
                            info.Item().Text($"Kanal: {interaction.Channel}  |  Tür: {interaction.RequestType}  |  Öncelik: {interaction.Priority}  |  Durum: {interaction.Status}").FontSize(9f).FontColor(mutedText);

                            string followUpText = interaction.FollowUpDate.HasValue
                                ? interaction.FollowUpDate.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                                : "Planlanmadı";
                            string ownerText = string.IsNullOrWhiteSpace(interaction.AssignedToUsername) ? "Atanmadı" : interaction.AssignedToUsername;
                            string convertedText = interaction.RelatedEntityId.HasValue
                                ? $"{interaction.RelatedEntityType} ({interaction.RelatedEntityNumber ?? "#" + interaction.RelatedEntityId})"
                                : "Yok";

                            info.Item().Text($"Geri Arama / SLA: {followUpText}  |  Sorumlu: {ownerText}  |  Bağlı ERP Kaydı: {convertedText}").FontSize(9f).FontColor(mutedText);
                        });

                        // Özet & Detay Notlar
                        col.Item().Border(1).BorderColor(borderColor).Padding(10).Column(desc =>
                        {
                            desc.Spacing(4);
                            desc.Item().Text("Talep Özeti & Detaylar").FontSize(10).Bold().FontColor(primaryColor);
                            desc.Item().Text(string.IsNullOrWhiteSpace(interaction.Summary) ? "-" : interaction.Summary).FontSize(9.5f);
                            if (!string.IsNullOrWhiteSpace(interaction.DetailedNotes))
                            {
                                desc.Item().PaddingTop(4).Text(interaction.DetailedNotes).FontSize(9f).FontColor(mutedText);
                            }
                        });

                        // Kronolojik Görüşme / Not Geçmişi
                        col.Item().Column(timeline =>
                        {
                            timeline.Spacing(4);
                            timeline.Item().Text($"Kronolojik Görüşme & İşlem Geçmişi ({interaction.ThreadEntries.Count})").FontSize(10).Bold().FontColor(primaryColor);

                            if (interaction.ThreadEntries.Count == 0)
                            {
                                timeline.Item().Text("Henüz işlem notu eklenmemiş.").FontSize(9f).FontColor(mutedText);
                            }
                            else
                            {
                                foreach (var entry in interaction.ThreadEntries)
                                {
                                    Color entryBg = whiteColor;
                                    timeline.Item().Border(0.5f).BorderColor(borderColor).Background(entryBg).Padding(7).Column(e =>
                                    {
                                        e.Item().Row(r =>
                                        {
                                            r.RelativeItem().Text($"{entry.AuthorName} ({entry.EntryType})").FontSize(8.5f).Bold();
                                            r.ConstantItem(120).AlignRight().Text(entry.CreatedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm")).FontSize(8f).FontColor(mutedText);
                                        });
                                        if (!string.IsNullOrWhiteSpace(entry.CallOutcome))
                                            e.Item().Text($"Sonuç: {entry.CallOutcome}").FontSize(8.5f).FontColor(primaryColor);
                                        e.Item().Text(entry.Content).FontSize(9f);
                                    });
                                }
                            }
                        });

                        // Ek Dosya Listesi
                        if (model.Attachments.Count > 0)
                        {
                            col.Item().Column(atts =>
                            {
                                atts.Spacing(3);
                                atts.Item().Text($"Ek Dosyalar ({model.Attachments.Count})").FontSize(10).Bold().FontColor(primaryColor);
                                foreach (var att in model.Attachments)
                                {
                                    atts.Item().Text($"• {att.FileName} ({att.SizeDisplay}) — {att.UploadedBy}, {att.UploadedLocalDisplay}").FontSize(8.5f).FontColor(mutedText);
                                }
                            });
                        }
                    });

                    page.Footer().AlignCenter().Text(text =>
                    {
                        text.Span($"Oluşturma: {DateTime.UtcNow.ToLocalTime():dd.MM.yyyy HH:mm} — {companyName} | Sayfa ").FontSize(8).FontColor(mutedText);
                        text.CurrentPageNumber().FontSize(8).FontColor(mutedText);
                        text.Span(" / ").FontSize(8).FontColor(mutedText);
                        text.TotalPages().FontSize(8).FontColor(mutedText);
                    });
                });
            }).GeneratePdf(filePath);
        }
    }
}
