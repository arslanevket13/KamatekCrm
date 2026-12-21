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
        // @anchor: wf3a-w09-technician-picklist-pdf
        public void GenerateTechnicianPickListPdf(TechnicianPickListPdfModel model, string filePath)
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
            var routeLocal = model.RouteDateUtc.ToLocalTime();

            Color primaryColor = Color.FromHex("#1E3A8A");
            Color darkText = Color.FromHex("#0F172A");
            Color mutedText = Color.FromHex("#475569");
            Color borderColor = Color.FromHex("#CBD5E1");
            Color headerBg = Color.FromHex("#F1F5F9");
            Color dangerText = Color.FromHex("#B91C1C");

            Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(24);
                    page.DefaultTextStyle(x => x.FontFamily("Segoe UI").FontSize(9f).FontColor(darkText));

                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(left =>
                            {
                                left.Item().Text(companyName).FontSize(16).Bold().FontColor(primaryColor);
                                left.Item().Text("Sabah Çıkış Çantası - Günlük Malzeme Toplama Listesi").FontSize(11).SemiBold().FontColor(darkText);
                            });
                            row.ConstantItem(170).AlignRight().Column(right =>
                            {
                                right.Item().Text($"Tarih: {routeLocal:dd.MM.yyyy HH:mm}").FontSize(8.5f).FontColor(mutedText);
                                right.Item().Text($"Teknisyen: {model.TechnicianName}").FontSize(9f).SemiBold().FontColor(darkText);
                            });
                        });
                        col.Item().PaddingTop(6).Text($"Kaynak Depo: {model.SourceWarehouseName}  |  Araç Deposu: {model.VehicleWarehouseName}  |  İş Emirleri: {model.JobSummaryText}")
                            .FontSize(8.5f).FontColor(mutedText);
                        col.Item().PaddingTop(6).LineHorizontal(1.5f).LineColor(primaryColor);
                    });

                    page.Content().PaddingTop(10).Table(table =>
                    {
                        table.ColumnsDefinition(columns =>
                        {
                            columns.ConstantColumn(28);
                            columns.RelativeColumn(3f);
                            columns.RelativeColumn(1.4f);
                            columns.ConstantColumn(58);
                            columns.ConstantColumn(58);
                            columns.ConstantColumn(62);
                            columns.ConstantColumn(54);
                        });

                        table.Header(h =>
                        {
                            h.Cell().Background(headerBg).Padding(5).AlignCenter().Text("OK").Bold();
                            h.Cell().Background(headerBg).Padding(5).Text("Ürün / SKU").Bold();
                            h.Cell().Background(headerBg).Padding(5).Text("İşler").Bold();
                            h.Cell().Background(headerBg).Padding(5).AlignRight().Text("İhtiyaç").Bold();
                            h.Cell().Background(headerBg).Padding(5).AlignRight().Text("Araçta").Bold();
                            h.Cell().Background(headerBg).Padding(5).AlignRight().Text("Alınacak").Bold();
                            h.Cell().Background(headerBg).Padding(5).AlignRight().Text("Depoda").Bold();
                        });

                        foreach (var line in model.Lines)
                        {
                            Color qtyColor = line.IsShortage ? dangerText : darkText;
                            table.Cell().BorderBottom(0.5f).BorderColor(borderColor).Padding(5).AlignCenter().Text("[ ]");
                            table.Cell().BorderBottom(0.5f).BorderColor(borderColor).Padding(5).Column(c =>
                            {
                                c.Item().Text(line.ProductName).SemiBold();
                                if (!string.IsNullOrWhiteSpace(line.Sku))
                                    c.Item().Text(line.Sku).FontSize(7.5f).FontColor(mutedText);
                            });
                            table.Cell().BorderBottom(0.5f).BorderColor(borderColor).Padding(5).Text(line.ContributingJobLabels).FontSize(8f).FontColor(mutedText);
                            table.Cell().BorderBottom(0.5f).BorderColor(borderColor).Padding(5).AlignRight().Text($"{line.TotalRequiredQty}");
                            table.Cell().BorderBottom(0.5f).BorderColor(borderColor).Padding(5).AlignRight().Text($"{line.AlreadyInVehicleQty}");
                            table.Cell().BorderBottom(0.5f).BorderColor(borderColor).Padding(5).AlignRight().Text($"{line.NetToLoadQty}").Bold().FontColor(qtyColor);
                            table.Cell().BorderBottom(0.5f).BorderColor(borderColor).Padding(5).AlignRight().Text($"{line.SourceWarehouseAvailableQty}").FontColor(qtyColor);
                        }
                    });

                    page.Footer().AlignCenter().Text(x =>
                    {
                        x.Span("KamatekCRM Sabah Çıkış Listesi — Sayfa ").FontSize(8).FontColor(mutedText);
                        x.CurrentPageNumber().FontSize(8).FontColor(mutedText);
                        x.Span(" / ").FontSize(8).FontColor(mutedText);
                        x.TotalPages().FontSize(8).FontColor(mutedText);
                    });
                });
            }).GeneratePdf(filePath);
        }
    }
}
