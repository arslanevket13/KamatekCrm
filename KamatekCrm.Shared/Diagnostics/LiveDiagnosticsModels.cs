using System;
using System.Collections.Generic;

namespace KamatekCrm.Shared.Diagnostics
{
    public enum DiagnosticSeverity
    {
        Info = 0,
        Warn = 1,
        Error = 2,
        Critical = 3
    }

    public enum DiagnosticCategory
    {
        Exception = 0,
        Binding = 1,
        Sql = 2,
        SlowSql = 3,
        NPlusOne = 4,
        UiFreeze = 5,
        EventStorm = 6,
        Breadcrumb = 7,
        System = 8
    }

    /// <summary>
    /// Canlı tanılama akışı için yapısal olay kaydı.
    /// </summary>
    public sealed record DiagnosticEvent
    {
        public long Id { get; init; }
        public DateTime TimestampUtc { get; init; }
        public DiagnosticSeverity Severity { get; init; }
        public DiagnosticCategory Category { get; init; }
        public string SourceModule { get; init; } = string.Empty;
        public string ActiveScreen { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Summary { get; init; } = string.Empty;
        public string DetailText { get; init; } = string.Empty;
        public string SqlOrBindingPath { get; init; } = string.Empty;
        public double? DurationMs { get; init; }
        public string CorrelationId { get; init; } = string.Empty;

        public string LocalTimeDisplay => TimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff");
        public string DurationDisplay => DurationMs.HasValue ? $"{DurationMs.Value:0} ms" : "—";
    }

    public sealed record DiagnosticBreadcrumb(
        DateTime TimestampUtc,
        string Screen,
        string Action,
        string Detail);

    public sealed record LiveHealthSnapshot(
        double LastUiLagMs,
        double MaxUiLagMs,
        double MemoryMb,
        int ThreadCount,
        string ActiveScreen,
        int TotalEvents,
        int CriticalCount,
        int ErrorCount,
        int WarnCount,
        int SlowSqlCount,
        int BindingCount,
        int FreezeCount,
        int EventStormCount,
        bool IsPaused);

    /// <summary>
    /// Uygulama katmanları arası (WPF + Infrastructure + Shared) canlı tanılama merkezi sözleşmesi.
    /// </summary>
    public interface ILiveDiagnosticsHub
    {
        bool IsPaused { get; set; }
        string ActiveScreen { get; }
        double LastUiLagMs { get; }

        event Action<DiagnosticEvent>? EventRecorded;

        void SetActiveScreen(string screenName, string? displayTitle = null);
        void RecordBreadcrumb(string action, string? detail = null, string? sourceModule = null);
        void RecordWorkstationEvent(string scope, int? entityId = null);
        void UpdateUiLag(double lagMs);

        DiagnosticEvent? Publish(
            DiagnosticSeverity severity,
            DiagnosticCategory category,
            string sourceModule,
            string title,
            string summary,
            string? detailText = null,
            string? sqlOrBindingPath = null,
            double? durationMs = null,
            string? correlationId = null);

        IReadOnlyList<DiagnosticEvent> GetEventsSnapshot();
        IReadOnlyList<DiagnosticBreadcrumb> GetBreadcrumbsSnapshot();
        LiveHealthSnapshot GetHealthSnapshot();
        void Clear();

        string FormatForAiBugReport(DiagnosticEvent ev);
        string FormatBatchForClipboard(IEnumerable<DiagnosticEvent> events, string? filterDescription = null);
        IDisposable SuppressScope();
    }
}
