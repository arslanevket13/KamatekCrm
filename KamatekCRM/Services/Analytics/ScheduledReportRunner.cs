using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Analytics;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services.Analytics
{
    public sealed record ScheduledPackResultDto(
        string OutputFolder,
        string PdfFilePath,
        string CsvFilePath);

    public interface IScheduledReportRunner : IDisposable
    {
        Task<Result<ScheduledPackResultDto>> RunPackNowAsync(
            int? templateId,
            DateTime localStart,
            DateTime localEnd,
            bool canViewCost,
            string actorName,
            CancellationToken ct = default);
    }

    /// <summary>
    /// Yönetici PDF + Mali Müşavir UTF-8 BOM CSV otomatik rapor paketleyici (AN3A).
    /// </summary>
    // @anchor: analytics-scheduled-report-runner
    public sealed class ScheduledReportRunner : IScheduledReportRunner
    {
        private readonly IAnalyticsReadService _analyticsReadService;
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly PdfService _pdfService;
        private bool _disposed;

        public ScheduledReportRunner(
            IAnalyticsReadService analyticsReadService,
            IDbContextFactory<AppDbContext> dbContextFactory,
            PdfService pdfService)
        {
            _analyticsReadService = analyticsReadService ?? throw new ArgumentNullException(nameof(analyticsReadService));
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
            _pdfService = pdfService ?? throw new ArgumentNullException(nameof(pdfService));
        }

        public async Task<Result<ScheduledPackResultDto>> RunPackNowAsync(
            int? templateId,
            DateTime localStart,
            DateTime localEnd,
            bool canViewCost,
            string actorName,
            CancellationToken ct = default)
        {
            if (_disposed) return Result.Failure<ScheduledPackResultDto>("Rapor paketleyici kapatıldı.");

            var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();
            var nowUtc = DateTime.UtcNow;
            var stamp = nowUtc.ToLocalTime().ToString("yyyyMMdd_HHmm");
            var periodLabel = $"{localStart:dd.MM.yyyy} - {localEnd:dd.MM.yyyy}";

            var outputDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "KamatekCRM", "Raporlar", "Otomatik");
            Directory.CreateDirectory(outputDir);

            var pdfPath = Path.Combine(outputDir, $"YoneticiPaketi_{stamp}.pdf");
            var csvPath = Path.Combine(outputDir, $"YoneticiPaketi_{stamp}.csv");

            try
            {
                var wsResult = await _analyticsReadService.GetAnalyticsWorkspaceAsync(localStart, localEnd, "Summary", canViewCost, ct);
                if (wsResult.IsFailure || wsResult.Value is null)
                    return Result.Failure<ScheduledPackResultDto>(wsResult.Error ?? "Analitik verisi alınamadı.");

                var ws = wsResult.Value;
                var pdfModel = new AnalyticsExecutivePdfModel(periodLabel, ws, nowUtc, actor);
                await Task.Run(() => _pdfService.GenerateAnalyticsExecutivePdf(pdfModel, pdfPath), ct);

                var sb = new StringBuilder();
                sb.AppendLine("Metrik;Deger");
                sb.AppendLine($"Donem;{FinanceCsvExporter.EscapeCsvField(periodLabel)}");
                sb.AppendLine($"Net Satis;{FinanceCsvExporter.EscapeCsvField(ws.NetSales.ToString("N2"))}");
                sb.AppendLine($"Iadeler;{FinanceCsvExporter.EscapeCsvField(ws.SalesReturnsTotal.ToString("N2"))}");
                sb.AppendLine($"Operasyonel Gelir;{FinanceCsvExporter.EscapeCsvField(ws.OperatingIncome.ToString("N2"))}");
                sb.AppendLine($"Operasyonel Gider;{FinanceCsvExporter.EscapeCsvField(ws.OperatingExpense.ToString("N2"))}");
                sb.AppendLine($"Operasyonel Net;{FinanceCsvExporter.EscapeCsvField(ws.NetOperatingProfit.ToString("N2"))}");
                sb.AppendLine($"Toplam Servis Is;{ws.TotalServiceJobs}");
                sb.AppendLine($"Tamamlanan Servis Is;{ws.CompletedServiceJobs}");
                sb.AppendLine($"Basari Orani;{ws.ServiceSuccessRate:N1}%");
                if (!ws.CostMasked && ws.GrossProfit.HasValue)
                    sb.AppendLine($"Brut Kar;{FinanceCsvExporter.EscapeCsvField(ws.GrossProfit.Value.ToString("N2"))}");

                var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                await File.WriteAllTextAsync(csvPath, sb.ToString(), utf8Bom, ct);

                await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
                ctx.ScheduledReportRuns.Add(new ScheduledReportRun
                {
                    TemplateId = templateId,
                    PeriodStartUtc = ws.StartUtc,
                    PeriodEndUtc = ws.EndUtc,
                    OutputFormat = "Pdf+Csv",
                    FilePath = pdfPath,
                    Status = "Completed",
                    ExecutedAtUtc = nowUtc
                });
                ctx.ActivityLogs.Add(new ActivityLog
                {
                    Action = "Create",
                    ActionType = "Create",
                    EntityName = "ScheduledReportRun",
                    RecordId = stamp,
                    ReferenceId = "Pdf+Csv",
                    Description = $"Yönetici analitik paketi üretildi ({periodLabel}).",
                    Username = actor,
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });
                await ctx.SaveChangesAsync(ct);

                return Result.Success(new ScheduledPackResultDto(outputDir, pdfPath, csvPath));
            }
            catch (Exception ex)
            {
                return Result.Failure<ScheduledPackResultDto>($"Yönetici paketi üretilemedi: {ex.Message}");
            }
        }

        public void Dispose()
        {
            _disposed = true;
        }
    }
}
