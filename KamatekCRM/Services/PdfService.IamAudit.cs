using System;
using System.IO;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.Settings;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace KamatekCrm.Services
{
    public partial class PdfService
    {
        // @anchor: iam360-security-audit-pdf
        public void GenerateSecurityAuditPdf(SecurityAuditExportDto model, string filePath)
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

            Color primaryColor = Color.FromHex("#1E3A8A");
            Color darkText = Color.FromHex("#0F172A");
            Color mutedText = Color.FromHex("#475569");
            Color borderColor = Color.FromHex("#CBD5E1");
            Color headerBg = Color.FromHex("#F1F5F9");
            Color zebraBg = Color.FromHex("#F8FAFC");
            Color whiteColor = Colors.White;
            Color activeFg = Color.FromHex("#15803D");
            Color lockedFg = Color.FromHex("#B45309");
            Color inactiveFg = Color.FromHex("#64748B");

            Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4.Landscape());
                    page.Margin(24);
                    page.DefaultTextStyle(x => x.FontFamily("Segoe UI").FontSize(9).FontColor(darkText));

                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(left =>
                            {
                                left.Item().Text(companyName).FontSize(16).Bold().FontColor(primaryColor);
                                left.Item().Text("IAM 360 — Güvenlik, Yetki & Oturum Denetim Raporu").FontSize(11).SemiBold().FontColor(darkText);
                            });
                            row.ConstantItem(220).AlignRight().Column(right =>
                            {
                                right.Item().AlignRight().Text($"Tarih: {generatedLocal:dd.MM.yyyy HH:mm}").FontSize(8.5f).FontColor(mutedText);
                                right.Item().AlignRight().Text($"Oluşturan: {model.GeneratedBy}").FontSize(8.5f).FontColor(mutedText);
                            });
                        });

                        col.Item().PaddingTop(8).PaddingBottom(8).Row(kpi =>
                        {
                            void AddKpiBox(string label, string val)
                            {
                                kpi.RelativeItem().PaddingRight(6).Border(1).BorderColor(borderColor).Background(headerBg).Padding(6).Column(c =>
                                {
                                    c.Item().Text(label).FontSize(7.5f).FontColor(mutedText);
                                    c.Item().Text(val).FontSize(12).Bold().FontColor(darkText);
                                });
                            }

                            AddKpiBox("Toplam Kullanıcı", model.TotalUsers.ToString());
                            AddKpiBox("Aktif Hesap", model.ActiveUsers.ToString());
                            AddKpiBox("Kilitli Hesap", model.LockedUsers.ToString());
                            AddKpiBox("Aktif Oturum", model.ActiveSessionsTotal.ToString());
                        });
                    });

                    page.Content().Table(table =>
                    {
                        table.ColumnsDefinition(cols =>
                        {
                            cols.RelativeColumn(2.2f); // Kullanıcı
                            cols.RelativeColumn(1.2f); // Rol
                            cols.RelativeColumn(1.1f); // Durum
                            cols.RelativeColumn(1.4f); // Son Giriş
                            cols.RelativeColumn(0.8f); // Override
                            cols.RelativeColumn(1.0f); // İskonto
                            cols.RelativeColumn(0.9f); // Maliyet Altı
                            cols.RelativeColumn(0.9f); // Depo
                            cols.RelativeColumn(0.8f); // Oturum
                        });

                        table.Header(header =>
                        {
                            string[] headers = { "Kullanıcı", "Rol", "Durum", "Son Giriş", "İstisna", "İskonto", "Maliyet Altı", "Depo", "Oturum" };
                            foreach (var h in headers)
                            {
                                header.Cell().Background(primaryColor).Padding(5)
                                    .Text(h).FontSize(8.5f).Bold().FontColor(whiteColor);
                            }
                        });

                        for (int i = 0; i < model.Rows.Count; i++)
                        {
                            var r = model.Rows[i];
                            Color rowBg = i % 2 == 1 ? zebraBg : whiteColor;
                            string statusText = r.IsLockedOut ? "Kilitli" : (r.IsActive ? "Aktif" : "Pasif");
                            Color statusColor = r.IsLockedOut ? lockedFg : (r.IsActive ? activeFg : inactiveFg);
                            string lastLoginText = r.LastLoginDateUtc.HasValue
                                ? r.LastLoginDateUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                                : "-";
                            string discountText = r.MaxDiscountPercent.HasValue ? $"%{r.MaxDiscountPercent.Value:0.##}" : "Varsayılan";
                            string belowCostText = r.CanSellBelowCost ? "Evet" : "Hayır";
                            string warehouseText = r.AllowedWarehouseCount == 0 ? "Tümü" : $"{r.AllowedWarehouseCount} depo";

                            IContainer CellStyle(IContainer c) => c.Background(rowBg).BorderBottom(0.5f).BorderColor(borderColor).Padding(5);

                            table.Cell().Element(CellStyle).Column(u =>
                            {
                                u.Item().Text(r.FullName).SemiBold().FontSize(8.5f);
                                u.Item().Text($"@{r.Username}").FontSize(7.5f).FontColor(mutedText);
                            });
                            table.Cell().Element(CellStyle).Text(r.Role).FontSize(8.5f);
                            table.Cell().Element(CellStyle).Text(statusText).FontSize(8.5f).Bold().FontColor(statusColor);
                            table.Cell().Element(CellStyle).Text(lastLoginText).FontSize(8f).FontColor(mutedText);
                            table.Cell().Element(CellStyle).AlignCenter().Text(r.OverrideCount.ToString()).FontSize(8.5f);
                            table.Cell().Element(CellStyle).AlignRight().Text(discountText).FontSize(8.5f);
                            table.Cell().Element(CellStyle).AlignCenter().Text(belowCostText).FontSize(8.5f);
                            table.Cell().Element(CellStyle).AlignCenter().Text(warehouseText).FontSize(8.5f);
                            table.Cell().Element(CellStyle).AlignCenter().Text(r.ActiveSessionCount.ToString()).FontSize(8.5f);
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
