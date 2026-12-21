using System;
using System.IO;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace KamatekCrm.Services
{
    public sealed record ServiceJobQrLabelModel(
        int JobId,
        string CustomerName,
        string DeviceLabel,
        string? SerialNumber,
        DateTime CreatedAtUtc,
        string CompanyName);

    public static partial class BarcodeLabelPdfService
    {
        // @anchor: service-job-qr-label-pdf-p5a
        public static void GenerateServiceJobQrLabelPdf(
            ServiceJobQrLabelModel model,
            BarcodeLabelTemplate template,
            string filePath)
        {
            if (model is null) throw new ArgumentNullException(nameof(model));
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentException("PDF yolu boş olamaz.", nameof(filePath));

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

            var payload = $"KAMATEK:JOB:#{model.JobId}";
            var qrSvg = QrCodeSvgRenderer.RenderSvg(payload, 96);
            var localDate = model.CreatedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");

            Document.Create(container =>
            {
                container.Page(page =>
                {
                    if (template == BarcodeLabelTemplate.Thermal50x30)
                        page.Size(50, 30, Unit.Millimetre);
                    else if (template == BarcodeLabelTemplate.Thermal58x40)
                        page.Size(58, 40, Unit.Millimetre);
                    else
                        page.Size(PageSizes.A4);

                    page.Margin(4);
                    page.DefaultTextStyle(x => x.FontFamily("Segoe UI").FontSize(7.5f));

                    page.Content().Row(row =>
                    {
                        row.ConstantItem(64).AlignMiddle().Svg(qrSvg);
                        row.RelativeItem().PaddingLeft(4).AlignMiddle().Column(col =>
                        {
                            col.Spacing(1);
                            col.Item().Text(model.CompanyName).Bold().FontSize(7f);
                            col.Item().Text($"İŞ #{model.JobId}").Bold().FontSize(9f);
                            col.Item().Text(model.CustomerName).FontSize(7f);
                            col.Item().Text(model.DeviceLabel).FontSize(6.5f);
                            if (!string.IsNullOrWhiteSpace(model.SerialNumber))
                                col.Item().Text($"SN: {model.SerialNumber}").FontSize(6f);
                            col.Item().Text(localDate).FontSize(6f).FontColor(Colors.Grey.Darken1);
                        });
                    });
                });
            }).GeneratePdf(filePath);
        }
    }
}
