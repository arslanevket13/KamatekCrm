using System;
using System.IO;
using System.Linq;
using KamatekCrm.Services.SitePlan;
using KamatekCrm.Settings;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace KamatekCrm.Services
{
    // @anchor: sp1a-siteplan-pdf-annex
    public partial class PdfService : ISitePlanPdfService
    {
        public void GenerateSitePlanProposalPdf(SitePlanPdfModel model, string filePath)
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

            var doc = model.Document ?? new SitePlanDocument();
            var calc = model.Calculation ?? SitePlanCalculator.Calculate(doc);
            var cameras = doc.Nodes.Where(n => n.Kind == SitePlanNodeKind.Camera).ToList();
            var pngBytes = ResolveSitePlanPngBytes(model);

            Color primaryColor = Color.FromHex("#1E3A8A");
            Color darkText = Color.FromHex("#0F172A");
            Color mutedText = Color.FromHex("#475569");
            Color borderColor = Color.FromHex("#CBD5E1");
            Color headerBg = Color.FromHex("#F1F5F9");
            Color cardBg = Color.FromHex("#F8FAFC");
            Color warningBg = Color.FromHex("#FEF3C7");
            Color warningText = Color.FromHex("#92400E");

            Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4.Landscape());
                    page.Margin(22);
                    page.DefaultTextStyle(x => x.FontFamily("Segoe UI").FontSize(8.5f).FontColor(darkText));

                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(left =>
                            {
                                left.Item().Text(companyName).FontSize(15).Bold().FontColor(primaryColor);
                                left.Item().Text(string.IsNullOrWhiteSpace(model.Title) ? "Kat Planı ve Kamera Yerleşim Teklif Eki" : model.Title)
                                    .FontSize(10.5f).SemiBold().FontColor(darkText);
                            });

                            row.ConstantItem(220).AlignRight().Column(right =>
                            {
                                right.Item().Text($"Tarih: {generatedLocal:dd.MM.yyyy HH:mm}").FontSize(8f).FontColor(mutedText);
                                if (!string.IsNullOrWhiteSpace(model.CustomerName))
                                    right.Item().Text($"Müşteri: {model.CustomerName}").FontSize(8.5f).SemiBold().FontColor(darkText);
                                if (!string.IsNullOrWhiteSpace(model.ProjectLabel))
                                    right.Item().Text($"Proje: {model.ProjectLabel}").FontSize(8f).FontColor(mutedText);
                            });
                        });

                        col.Item().PaddingTop(6).LineHorizontal(1.5f).LineColor(primaryColor);
                    });

                    page.Content().PaddingTop(8).Column(content =>
                    {
                        // Özet şeridi
                        content.Item().Row(summary =>
                        {
                            summary.Spacing(8);
                            void AddKpi(string label, string value, string sub)
                            {
                                summary.RelativeItem().Background(cardBg).Border(0.75f).BorderColor(borderColor).Padding(6).Column(c =>
                                {
                                    c.Item().Text(label).FontSize(7.5f).FontColor(mutedText);
                                    c.Item().Text(value).FontSize(12f).Bold().FontColor(primaryColor);
                                    if (!string.IsNullOrWhiteSpace(sub))
                                        c.Item().Text(sub).FontSize(7f).FontColor(mutedText);
                                });
                            }

                            AddKpi("Toplam Kamera", $"{calc.TotalCameras} Adet", $"Dikey iniş: {doc.VerticalDropMetersPerCamera:0.#} m/kam");
                            AddKpi("Önerilen NVR", calc.RecommendedNvrChannels > 0 ? $"{calc.RecommendedNvrChannels} Kanal" : "-", "Kayıt cihazı önerisi");
                            AddKpi("PoE Bütçesi", $"{calc.RecommendedPoeBudgetWatts:0} W", $"Toplam yük: {calc.TotalPoEWatts:0.#} W (+%20)");
                            AddKpi("Cat6 Toplam", $"{calc.TotalCableWithSlackMeters:0} m", $"2D: {calc.TotalCable2DMeters:0.#}m + iniş: {calc.TotalVerticalDropMeters:0.#}m + %{doc.CableSlackPercent:0}");
                        });

                        if (calc.Warnings.Count > 0)
                        {
                            content.Item().PaddingTop(6).Background(warningBg).Border(0.5f).BorderColor(warningText).Padding(6).Column(w =>
                            {
                                foreach (var warning in calc.Warnings)
                                    w.Item().Text($"• {warning}").FontSize(7.5f).FontColor(warningText);
                            });
                        }

                        // Plan görseli + Kamera tablosu
                        content.Item().PaddingTop(8).Row(body =>
                        {
                            body.RelativeItem(1.35f).Border(0.75f).BorderColor(borderColor).Padding(4).Column(imgCol =>
                            {
                                if (pngBytes is { Length: > 0 })
                                {
                                    imgCol.Item().Image(pngBytes).FitArea();
                                }
                                else
                                {
                                    imgCol.Item().Height(260).AlignCenter().AlignMiddle()
                                        .Text("Plan görseli eklenmedi.").FontSize(9f).FontColor(mutedText);
                                }
                            });

                            body.ConstantItem(10);

                            body.RelativeItem(1.0f).Column(rightCol =>
                            {
                                rightCol.Item().Text("Kamera ve Kablo Listesi").FontSize(9.5f).Bold().FontColor(darkText);
                                rightCol.Item().PaddingTop(4).Table(table =>
                                {
                                    table.ColumnsDefinition(cols =>
                                    {
                                        cols.ConstantColumn(22);
                                        cols.RelativeColumn(2.2f);
                                        cols.ConstantColumn(58);
                                        cols.ConstantColumn(34);
                                        cols.ConstantColumn(44);
                                        cols.ConstantColumn(54);
                                    });

                                    table.Header(h =>
                                    {
                                        h.Cell().Background(headerBg).Padding(4).AlignCenter().Text("No").Bold();
                                        h.Cell().Background(headerBg).Padding(4).Text("Ürün").Bold();
                                        h.Cell().Background(headerBg).Padding(4).AlignCenter().Text("Lens/FOV").Bold();
                                        h.Cell().Background(headerBg).Padding(4).AlignRight().Text("IR").Bold();
                                        h.Cell().Background(headerBg).Padding(4).AlignRight().Text("PoE (W)").Bold();
                                        h.Cell().Background(headerBg).Padding(4).AlignRight().Text("Kablo (m)").Bold();
                                    });

                                    for (int i = 0; i < cameras.Count; i++)
                                    {
                                        var cam = cameras[i];
                                        var camCable = calc.CameraCableMetersByNodeId.TryGetValue(cam.Id, out var m) ? m : 0.0;
                                        var lensFov = string.IsNullOrWhiteSpace(cam.LensLabel) ? $"{cam.FovDeg:0}°" : $"{cam.LensLabel} / {cam.FovDeg:0}°";
                                        Color rowBg = i % 2 == 1 ? cardBg : Color.FromHex("#FFFFFF");

                                        table.Cell().Background(rowBg).BorderBottom(0.5f).BorderColor(borderColor).Padding(4).AlignCenter().Text($"{i + 1}");
                                        table.Cell().Background(rowBg).BorderBottom(0.5f).BorderColor(borderColor).Padding(4).Text(cam.Label).SemiBold();
                                        table.Cell().Background(rowBg).BorderBottom(0.5f).BorderColor(borderColor).Padding(4).AlignCenter().Text(lensFov);
                                        table.Cell().Background(rowBg).BorderBottom(0.5f).BorderColor(borderColor).Padding(4).AlignRight().Text($"{cam.IrDistanceM:0}m");
                                        table.Cell().Background(rowBg).BorderBottom(0.5f).BorderColor(borderColor).Padding(4).AlignRight().Text(cam.IsPoE ? $"{cam.PoeWatts:0.#}" : "0");
                                        table.Cell().Background(rowBg).BorderBottom(0.5f).BorderColor(borderColor).Padding(4).AlignRight().Text(camCable > 0 ? $"{camCable:0.#}" : "-");
                                    }
                                });

                                if (!string.IsNullOrWhiteSpace(model.CeilingNotes))
                                {
                                    rightCol.Item().PaddingTop(8).Text($"Tavan / Saha Notları: {model.CeilingNotes}")
                                        .FontSize(7.5f).FontColor(mutedText);
                                }
                            });
                        });
                    });

                    page.Footer().PaddingTop(6).Row(footer =>
                    {
                        footer.RelativeItem().Text(calc.DisclaimerText).FontSize(7.5f).SemiBold().FontColor(mutedText);
                        footer.ConstantItem(120).AlignRight().Text(text =>
                        {
                            text.Span("Sayfa ").FontSize(7.5f).FontColor(mutedText);
                            text.CurrentPageNumber().FontSize(7.5f).FontColor(mutedText);
                            text.Span(" / ").FontSize(7.5f).FontColor(mutedText);
                            text.TotalPages().FontSize(7.5f).FontColor(mutedText);
                        });
                    });
                });
            }).GeneratePdf(filePath);
        }

        private static byte[]? ResolveSitePlanPngBytes(SitePlanPdfModel model)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(model.PlanPngFilePath) && File.Exists(model.PlanPngFilePath))
                    return File.ReadAllBytes(model.PlanPngFilePath);

                if (!string.IsNullOrWhiteSpace(model.PlanPngBase64))
                {
                    var raw = model.PlanPngBase64.Trim();
                    var commaIndex = raw.IndexOf(',');
                    if (commaIndex >= 0 && raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        raw = raw[(commaIndex + 1)..];

                    return Convert.FromBase64String(raw);
                }
            }
            catch
            {
                // Görsel çözülemezse PDF metin/tablo ile üretilmeye devam eder
            }

            return null;
        }
    }
}
