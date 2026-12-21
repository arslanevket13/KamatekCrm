using System;

namespace KamatekCrm.Shared.Models
{
    /// <summary>
    /// Kayıtlı analitik/rapor filtre şablonu (pinlenebilir preset).
    /// </summary>
    public class SavedReportTemplate
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string ModuleKey { get; set; } = "Summary";
        public string PeriodKey { get; set; } = "Month";
        public string FiltersJson { get; set; } = "{}";
        public bool IsPinned { get; set; }
        public string CreatedBy { get; set; } = string.Empty;
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Zamanlanmış otomatik rapor paketi çalıştırma kaydı.
    /// </summary>
    public class ScheduledReportRun
    {
        public long Id { get; set; }
        public int? TemplateId { get; set; }
        public DateTime PeriodStartUtc { get; set; }
        public DateTime PeriodEndUtc { get; set; }
        public string OutputFormat { get; set; } = "Pdf";
        public string FilePath { get; set; } = string.Empty;
        public string Status { get; set; } = "Completed";
        public string? ErrorMessage { get; set; }
        public DateTime ExecutedAtUtc { get; set; } = DateTime.UtcNow;
    }
}
