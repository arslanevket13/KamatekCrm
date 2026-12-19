using System;
using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using KamatekCrm.Shared.Diagnostics;

namespace KamatekCrm.Diagnostics
{
    // @anchor: global-exception-monitor
    /// <summary>
    /// Uygulama genelindeki yakalanmamış ve filtrelenmiş FirstChance exception'ları
    /// <see cref="ILiveDiagnosticsHub"/> üzerine aktarır.
    /// </summary>
    public sealed class GlobalExceptionMonitor : IDisposable
    {
        private static readonly TimeSpan FirstChanceDedupWindow = TimeSpan.FromSeconds(2);
        private static readonly AsyncLocal<bool> InFirstChanceHandler = new();

        private readonly ILiveDiagnosticsHub _hub;
        private readonly ConcurrentDictionary<string, DateTime> _firstChanceDedup = new(StringComparer.Ordinal);
        private Application? _application;
        private bool _attached;
        private bool _disposed;

        public GlobalExceptionMonitor(ILiveDiagnosticsHub? hub = null)
        {
            _hub = hub ?? LiveDiagnosticsHub.Instance;
        }

        public void Attach(Application? application)
        {
            if (_attached || _disposed) return;
            _attached = true;
            _application = application;

            if (_application != null)
            {
                _application.DispatcherUnhandledException += OnDispatcherUnhandledException;
            }

            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            try
            {
                var ex = e.Exception;
                _hub.Publish(
                    DiagnosticSeverity.Error,
                    DiagnosticCategory.Exception,
                    ex.Source ?? "WPF.Dispatcher",
                    $"Dispatcher Hatası: {ex.GetType().Name}",
                    ex.Message,
                    detailText: LiveDiagnosticsHub.FormatExceptionChain(ex));
            }
            catch
            {
                // Tanılama hatası uygulamayı etkilememeli
            }
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            try
            {
                var ex = e.ExceptionObject as Exception;
                var severity = e.IsTerminating ? DiagnosticSeverity.Critical : DiagnosticSeverity.Error;
                _hub.Publish(
                    severity,
                    DiagnosticCategory.Exception,
                    ex?.Source ?? "AppDomain",
                    e.IsTerminating
                        ? $"Kritik Uygulama Çökmesi: {ex?.GetType().Name ?? "Unknown"}"
                        : $"Yakalanmamış Domain Hatası: {ex?.GetType().Name ?? "Unknown"}",
                    ex?.Message ?? e.ExceptionObject?.ToString() ?? "Bilinmeyen hata",
                    detailText: LiveDiagnosticsHub.FormatExceptionChain(ex));
            }
            catch
            {
                // Tanılama hatası uygulamayı etkilememeli
            }
        }

        private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            try
            {
                var flattened = e.Exception?.Flatten();
                var primary = flattened?.InnerExceptions.Count > 0
                    ? flattened.InnerExceptions[0]
                    : e.Exception;

                _hub.Publish(
                    DiagnosticSeverity.Error,
                    DiagnosticCategory.Exception,
                    primary?.Source ?? "TaskScheduler",
                    $"Gözlemlenmemiş Task Hatası: {primary?.GetType().Name ?? "AggregateException"}",
                    primary?.Message ?? "Arka plan görevi hata ile sonlandı.",
                    detailText: LiveDiagnosticsHub.FormatExceptionChain(e.Exception));
            }
            catch
            {
                // Tanılama hatası uygulamayı etkilememeli
            }
        }

        private void OnFirstChanceException(object? sender, FirstChanceExceptionEventArgs e)
        {
            if (InFirstChanceHandler.Value || _disposed) return;

            var ex = e.Exception;
            if (ex == null) return;

            // Normal iptal / akış kontrolü istisnalarını atla
            if (ex is OperationCanceledException or TaskCanceledException) return;

            InFirstChanceHandler.Value = true;
            try
            {
                if (!IsRelevantFirstChance(ex)) return;

                var dedupKey = $"{ex.GetType().FullName}|{ex.Message}";
                var nowUtc = DateTime.UtcNow;

                if (_firstChanceDedup.TryGetValue(dedupKey, out var lastSeen) &&
                    (nowUtc - lastSeen) < FirstChanceDedupWindow)
                {
                    return;
                }

                // Bellek sızıntısını önlemek için 512 kayıtta bir temizle
                if (_firstChanceDedup.Count > 512)
                {
                    _firstChanceDedup.Clear();
                }

                _firstChanceDedup[dedupKey] = nowUtc;

                var stack = ex.StackTrace;
                if (string.IsNullOrWhiteSpace(stack))
                {
                    stack = Environment.StackTrace;
                }

                _hub.Publish(
                    DiagnosticSeverity.Warn,
                    DiagnosticCategory.Exception,
                    ex.Source ?? "FirstChance",
                    $"FirstChance: {ex.GetType().Name}",
                    ex.Message,
                    detailText: $"{ex.GetType().FullName}: {ex.Message}\n{stack}");
            }
            catch
            {
                // FirstChance içinden asla exception çıkmamalı
            }
            finally
            {
                InFirstChanceHandler.Value = false;
            }
        }

        private static bool IsRelevantFirstChance(Exception ex)
        {
            if (MatchesFilter(ex.Source) ||
                MatchesFilter(ex.GetType().FullName) ||
                MatchesFilter(ex.StackTrace))
            {
                return true;
            }

            // StackTrace henüz dolmadıysa hedef site / assembly adıyla hızlı kontrol
            var targetAssembly = ex.TargetSite?.DeclaringType?.Assembly.GetName().Name;
            if (MatchesFilter(targetAssembly))
            {
                return true;
            }

            return false;
        }

        private static bool MatchesFilter(string? value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            return value.Contains("KamatekCrm", StringComparison.OrdinalIgnoreCase)
                || value.Contains("Npgsql", StringComparison.OrdinalIgnoreCase)
                || value.Contains("Microsoft.EntityFrameworkCore", StringComparison.OrdinalIgnoreCase)
                || value.Contains("System.Windows.Data", StringComparison.OrdinalIgnoreCase);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_attached)
            {
                if (_application != null)
                {
                    _application.DispatcherUnhandledException -= OnDispatcherUnhandledException;
                }

                AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
                TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
                AppDomain.CurrentDomain.FirstChanceException -= OnFirstChanceException;
                _attached = false;
            }

            _firstChanceDedup.Clear();
        }
    }
}
