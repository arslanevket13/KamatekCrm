using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using KamatekCrm.Shared.Diagnostics;
using Serilog;

namespace KamatekCrm.Diagnostics
{
    // @anchor: wpf-binding-trace-monitor
    /// <summary>
    /// WPF DataBinding hatalarını yakalayıp binding yolu, kaynak nesne ve hedef öğeyi ayrıştırarak
    /// <see cref="ILiveDiagnosticsHub"/> üzerine yayınlar; aynı zamanda mevcut dosya log uyumluluğunu korur.
    /// </summary>
    public sealed class WpfBindingTraceMonitor : TraceListener
    {
        private static readonly Regex PathRegex = new(
            @"BindingExpression:Path=([^;\s]+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex DataItemRegex = new(
            @"DataItem='([^']+)'",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex TargetElementRegex = new(
            @"target element is '([^']+)'",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex TargetPropertyRegex = new(
            @"target property is '([^']+)'",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly ILiveDiagnosticsHub _hub;
        private readonly ConcurrentDictionary<string, DateTime> _dedup = new(StringComparer.Ordinal);
        private readonly object _fileLock = new();
        private readonly string _logPath;
        private bool _attached;
        private bool _disposed;

        public WpfBindingTraceMonitor(ILiveDiagnosticsHub? hub = null)
        {
            _hub = hub ?? LiveDiagnosticsHub.Instance;

            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "KamatekCrm",
                "logs");
            _logPath = Path.Combine(dir, $"wpf-binding-errors-{DateTime.UtcNow:yyyyMMdd}.log");

            CleanupOldLogs(dir);
        }

        public void Attach()
        {
            if (_attached || _disposed) return;
            _attached = true;

            try
            {
                PresentationTraceSources.Refresh();
                PresentationTraceSources.DataBindingSource.Listeners.Add(this);
                PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning | SourceLevels.Error;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"WpfBindingTraceMonitor attach failed: {ex.Message}");
            }
        }

        public override void Write(string? message)
        {
            // PresentationTraceSources tam mesajları WriteLine ile gönderir.
        }

        public override void WriteLine(string? message)
        {
            if (_disposed || string.IsNullOrWhiteSpace(message)) return;

            var trimmed = message.Trim();
            var nowUtc = DateTime.UtcNow;

            if (_dedup.TryGetValue(trimmed, out var lastSeen) &&
                (nowUtc - lastSeen) < TimeSpan.FromSeconds(3))
            {
                return;
            }

            if (_dedup.Count >= 500)
            {
                _dedup.Clear();
            }

            _dedup[trimmed] = nowUtc;

            var path = MatchGroup(PathRegex, trimmed);
            var dataItem = MatchGroup(DataItemRegex, trimmed);
            var targetElement = MatchGroup(TargetElementRegex, trimmed);
            var targetProperty = MatchGroup(TargetPropertyRegex, trimmed);

            var bindingPathSummary = BuildBindingPathSummary(path, dataItem, targetElement, targetProperty);
            var isSevere = trimmed.Contains("TwoWay or OneWayToSource", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("Error:", StringComparison.OrdinalIgnoreCase);

            var title = !string.IsNullOrEmpty(path)
                ? $"Binding Hatası: {path}"
                : "WPF Binding Uyarısı";

            _hub.Publish(
                isSevere ? DiagnosticSeverity.Error : DiagnosticSeverity.Warn,
                DiagnosticCategory.Binding,
                "WPF.DataBinding",
                title,
                string.IsNullOrEmpty(bindingPathSummary) ? trimmed : bindingPathSummary,
                detailText: trimmed,
                sqlOrBindingPath: string.IsNullOrEmpty(bindingPathSummary) ? trimmed : bindingPathSummary);

            // Mevcut dosya + Serilog uyumluluğunu koru
            Log.Warning("[WPF-BINDING] {Message}", trimmed);
            AppendToLogFile(trimmed);
        }

        protected override void Dispose(bool disposing)
        {
            if (_disposed) return;
            _disposed = true;

            if (disposing && _attached)
            {
                try
                {
                    PresentationTraceSources.DataBindingSource.Listeners.Remove(this);
                }
                catch
                {
                    // Kapanışta yoksay
                }

                _attached = false;
            }

            _dedup.Clear();
            base.Dispose(disposing);
        }

        private static string MatchGroup(Regex regex, string input)
        {
            var match = regex.Match(input);
            return match.Success && match.Groups.Count > 1 ? match.Groups[1].Value : string.Empty;
        }

        private static string BuildBindingPathSummary(
            string path,
            string dataItem,
            string targetElement,
            string targetProperty)
        {
            if (string.IsNullOrEmpty(path) && string.IsNullOrEmpty(targetElement))
            {
                return string.Empty;
            }

            return $"Path={OrDash(path)} | Source={OrDash(dataItem)} | Target={OrDash(targetElement)}.{OrDash(targetProperty)}";
        }

        private static string OrDash(string value) => string.IsNullOrWhiteSpace(value) ? "—" : value;

        private void AppendToLogFile(string trimmed)
        {
            try
            {
                var dir = Path.GetDirectoryName(_logPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                lock (_fileLock)
                {
                    File.AppendAllText(
                        _logPath,
                        $"[{DateTime.UtcNow:O}] {trimmed}{Environment.NewLine}");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"WpfBindingTraceMonitor file write failed: {ex.Message}");
            }
        }

        private static void CleanupOldLogs(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;

                var legacyPath = Path.Combine(dir, "wpf-binding-errors.log");
                if (File.Exists(legacyPath))
                {
                    File.Delete(legacyPath);
                }

                var cutoffUtc = DateTime.UtcNow.AddDays(-7);
                foreach (var oldFile in Directory.GetFiles(dir, "wpf-binding-errors-*.log"))
                {
                    if (File.GetLastWriteTimeUtc(oldFile) < cutoffUtc)
                    {
                        File.Delete(oldFile);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"WpfBindingTraceMonitor retention cleanup failed: {ex.Message}");
            }
        }
    }
}
