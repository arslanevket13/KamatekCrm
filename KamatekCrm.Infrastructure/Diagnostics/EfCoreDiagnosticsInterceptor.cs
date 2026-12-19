using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.Shared.Diagnostics;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace KamatekCrm.Infrastructure.Diagnostics
{
    // @anchor: ef-core-diagnostics-interceptor
    /// <summary>
    /// EF Core SQL komutlarını izleyip hata, yavaş sorgu (>=300ms) ve N+1 şüphesi (>=15 sorgu/sn)
    /// olaylarını <see cref="ILiveDiagnosticsHub"/> üzerine aktarır. Asla exception fırlatmaz.
    /// </summary>
    public sealed class EfCoreDiagnosticsInterceptor : DbCommandInterceptor
    {
        private const double SlowQueryThresholdMs = 300.0;
        private const int NPlusOneThresholdCount = 15;
        private static readonly TimeSpan NPlusOneWindow = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan NPlusOneCooldown = TimeSpan.FromSeconds(2);

        // SQL içindeki tek tırnaklı string literallerini maskele (hassas veri sızıntısını önle)
        private static readonly Regex SqlStringLiteralRegex = new(
            @"'(?:''|[^'])*'",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly ILiveDiagnosticsHub _hub;
        private readonly object _windowLock = new();
        private readonly Queue<DateTime> _recentQueriesUtc = new();
        private DateTime _lastNPlusOneAlertUtc = DateTime.MinValue;

        public EfCoreDiagnosticsInterceptor(ILiveDiagnosticsHub? hub = null)
        {
            _hub = hub ?? LiveDiagnosticsHub.Instance;
        }

        public override void CommandFailed(DbCommand command, CommandErrorEventData eventData)
        {
            SafeRecordFailure(command, eventData);
            base.CommandFailed(command, eventData);
        }

        public override Task CommandFailedAsync(
            DbCommand command,
            CommandErrorEventData eventData,
            CancellationToken cancellationToken = default)
        {
            SafeRecordFailure(command, eventData);
            return base.CommandFailedAsync(command, eventData, cancellationToken);
        }

        public override DbDataReader ReaderExecuted(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result)
        {
            SafeRecordExecuted(command, eventData);
            return base.ReaderExecuted(command, eventData, result);
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            SafeRecordExecuted(command, eventData);
            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }

        public override int NonQueryExecuted(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result)
        {
            SafeRecordExecuted(command, eventData);
            return base.NonQueryExecuted(command, eventData, result);
        }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            SafeRecordExecuted(command, eventData);
            return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }

        public override object? ScalarExecuted(
            DbCommand command,
            CommandExecutedEventData eventData,
            object? result)
        {
            SafeRecordExecuted(command, eventData);
            return base.ScalarExecuted(command, eventData, result);
        }

        public override ValueTask<object?> ScalarExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            object? result,
            CancellationToken cancellationToken = default)
        {
            SafeRecordExecuted(command, eventData);
            return base.ScalarExecutedAsync(command, eventData, result, cancellationToken);
        }

        private void SafeRecordFailure(DbCommand? command, CommandErrorEventData? eventData)
        {
            try
            {
                var sql = SanitizeSql(command?.CommandText);
                var durationMs = eventData?.Duration.TotalMilliseconds;
                var ex = eventData?.Exception;
                var summary = ex != null
                    ? $"{ex.GetType().Name}: {ex.Message}"
                    : "SQL komutu başarısız oldu.";

                _hub.Publish(
                    DiagnosticSeverity.Error,
                    DiagnosticCategory.Sql,
                    "EFCore",
                    "SQL Komut Hatası",
                    summary,
                    detailText: LiveDiagnosticsHub.FormatExceptionChain(ex),
                    sqlOrBindingPath: sql,
                    durationMs: durationMs,
                    correlationId: eventData?.CommandId.ToString("N")[..8]);
            }
            catch
            {
                // Interceptor asla EF akışını kesmemeli
            }
        }

        private void SafeRecordExecuted(DbCommand? command, CommandExecutedEventData? eventData)
        {
            try
            {
                var durationMs = eventData?.Duration.TotalMilliseconds ?? 0;
                string? sanitizedSql = null;

                if (durationMs >= SlowQueryThresholdMs)
                {
                    sanitizedSql = SanitizeSql(command?.CommandText);
                    var firstLine = ExtractFirstLine(sanitizedSql);
                    _hub.Publish(
                        DiagnosticSeverity.Warn,
                        DiagnosticCategory.SlowSql,
                        "EFCore",
                        $"Yavaş SQL ({durationMs:0} ms)",
                        firstLine,
                        detailText: $"Süre: {durationMs:0.##} ms (Eşik: {SlowQueryThresholdMs:0} ms)\nKomut Tipi: {command?.CommandType}\n\n{sanitizedSql}",
                        sqlOrBindingPath: sanitizedSql,
                        durationMs: durationMs,
                        correlationId: eventData?.CommandId.ToString("N")[..8]);
                }

                // 1 saniyelik kayan pencerede >= 15 sorgu -> N+1 uyarısı
                var nowUtc = DateTime.UtcNow;
                bool triggerNPlusOne = false;
                int countInWindow = 0;

                lock (_windowLock)
                {
                    _recentQueriesUtc.Enqueue(nowUtc);
                    var cutoff = nowUtc - NPlusOneWindow;
                    while (_recentQueriesUtc.Count > 0 && _recentQueriesUtc.Peek() < cutoff)
                    {
                        _recentQueriesUtc.Dequeue();
                    }

                    if (_recentQueriesUtc.Count >= NPlusOneThresholdCount &&
                        (nowUtc - _lastNPlusOneAlertUtc) >= NPlusOneCooldown)
                    {
                        _lastNPlusOneAlertUtc = nowUtc;
                        triggerNPlusOne = true;
                        countInWindow = _recentQueriesUtc.Count;
                    }
                }

                if (triggerNPlusOne)
                {
                    sanitizedSql ??= SanitizeSql(command?.CommandText);
                    _hub.Publish(
                        DiagnosticSeverity.Warn,
                        DiagnosticCategory.NPlusOne,
                        "EFCore",
                        $"Olası N+1 Sorgu Patlaması ({countInWindow} sorgu / 1 sn)",
                        $"Son 1 saniyede {countInWindow} adet SQL komutu çalıştırıldı. Örnek: {ExtractFirstLine(sanitizedSql)}",
                        detailText: $"Pencere: 1 sn | Eşik: >={NPlusOneThresholdCount} sorgu | Tespit: {countInWindow} sorgu\n\nÖrnek SQL:\n{sanitizedSql}",
                        sqlOrBindingPath: sanitizedSql,
                        durationMs: durationMs,
                        correlationId: eventData?.CommandId.ToString("N")[..8]);
                }
            }
            catch
            {
                // Interceptor asla EF akışını kesmemeli
            }
        }

        private static string SanitizeSql(string? rawSql)
        {
            if (string.IsNullOrWhiteSpace(rawSql)) return string.Empty;

            var scrubbed = SqlStringLiteralRegex.Replace(rawSql, "'***'");
            scrubbed = LiveDiagnosticsHub.ScrubSecrets(scrubbed) ?? scrubbed;
            return scrubbed.Trim();
        }

        private static string ExtractFirstLine(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return "(SQL boş)";
            var collapsed = Regex.Replace(sql, @"\s+", " ").Trim();
            return collapsed.Length <= 180 ? collapsed : collapsed[..180] + "…";
        }
    }
}
