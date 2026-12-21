using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.Settings;
using Npgsql;

namespace KamatekCrm.Services.LanSync
{
    /// <summary>
    /// Çoklu PC LAN Canlı Senkron Köprüsü — PostgreSQL LISTEN/NOTIFY (P3A).
    /// Ek sunucu gerektirmez; 250ms coalesce, non-pooled keepalive, loop &amp; self-echo koruması.
    /// </summary>
    // @anchor: postgres-lan-sync-bridge-p3a
    public sealed class PostgresLanSyncService : IPostgresLanSyncService
    {
        public const string ChannelName = "kamatek_workstation_sync";
        private const int MaxPayloadBytes = 1900;
        private static readonly int[] BackoffSeconds = [2, 5, 15, 30];

        private readonly object _stateLock = new();
        private readonly ConcurrentDictionary<string, byte> _pendingScopes = new(StringComparer.OrdinalIgnoreCase);

        private CancellationTokenSource? _loopCts;
        private Task? _listenerTask;
        private Timer? _coalesceTimer;
        private bool _subscribed;
        private bool _disposed;

        private LanSyncState _state = LanSyncState.Disconnected;
        private DateTime? _lastSignalAtUtc;
        private long _sentCount;
        private long _receivedCount;
        private string? _lastError;

        public string InstanceId { get; } = Guid.NewGuid().ToString("N")[..12];

        public LanSyncStatusSnapshot CurrentStatus
        {
            get
            {
                lock (_stateLock)
                    return new LanSyncStatusSnapshot(_state, InstanceId, _lastSignalAtUtc, _sentCount, _receivedCount, _lastError);
            }
        }

        public event Action<LanSyncStatusSnapshot>? StatusChanged;

        public void Start()
        {
            if (_disposed) return;
            lock (_stateLock)
            {
                if (_loopCts is not null) return;
                _loopCts = new CancellationTokenSource();
                if (!_subscribed)
                {
                    EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnLocalWorkstationEvent);
                    _subscribed = true;
                }
                _listenerTask = Task.Run(() => RunListenerLoopAsync(_loopCts.Token));
            }
        }

        public async Task ReconnectAsync(CancellationToken ct = default)
        {
            if (_disposed) return;
            CancellationTokenSource? oldCts;
            lock (_stateLock)
            {
                oldCts = _loopCts;
                _loopCts = new CancellationTokenSource();
            }

            if (oldCts is not null)
            {
                oldCts.Cancel();
                oldCts.Dispose();
            }

            lock (_stateLock)
            {
                if (!_subscribed)
                {
                    EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnLocalWorkstationEvent);
                    _subscribed = true;
                }
                _listenerTask = Task.Run(() => RunListenerLoopAsync(_loopCts.Token));
            }

            await Task.Delay(50, ct);
        }

        public async Task<bool> SendTestPingAsync(CancellationToken ct = default)
        {
            return await SendNotifyPayloadAsync(["Ping"], ct);
        }

        private void OnLocalWorkstationEvent(WorkstationDataChangedEvent evt)
        {
            if (_disposed || evt.IsFromRemoteLan || string.IsNullOrWhiteSpace(evt.Scope))
                return;

            _pendingScopes[evt.Scope.Trim()] = 1;

            lock (_stateLock)
            {
                _coalesceTimer?.Dispose();
                _coalesceTimer = new Timer(_ => _ = FlushPendingScopesAsync(), null, TimeSpan.FromMilliseconds(250), Timeout.InfiniteTimeSpan);
            }
        }

        private async Task FlushPendingScopesAsync()
        {
            if (_disposed) return;
            var scopes = _pendingScopes.Keys.Take(16).ToArray();
            if (scopes.Length == 0) return;

            foreach (var key in scopes)
                _pendingScopes.TryRemove(key, out _);

            await SendNotifyPayloadAsync(scopes, CancellationToken.None);
        }

        private async Task<bool> SendNotifyPayloadAsync(IReadOnlyList<string> scopes, CancellationToken ct)
        {
            var connStr = ResolvePostgresConnectionString();
            if (string.IsNullOrWhiteSpace(connStr))
                return false;

            try
            {
                var payloadObj = new
                {
                    s = InstanceId,
                    m = Environment.MachineName,
                    k = scopes,
                    u = DateTime.UtcNow.ToString("O")
                };

                var json = JsonSerializer.Serialize(payloadObj);
                if (Encoding.UTF8.GetByteCount(json) > MaxPayloadBytes)
                    json = JsonSerializer.Serialize(new { s = InstanceId, k = scopes.Take(4).ToArray() });

                await using var conn = new NpgsqlConnection(connStr);
                await conn.OpenAsync(ct);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT pg_notify('kamatek_workstation_sync', @p)";
                cmd.Parameters.AddWithValue("p", json);
                await cmd.ExecuteNonQueryAsync(ct);

                UpdateStatus(sentDelta: 1, lastSignalUtc: DateTime.UtcNow);
                return true;
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "LAN pg_notify broadcast failed.");
                UpdateStatus(lastError: ex.Message);
                return false;
            }
        }

        private async Task RunListenerLoopAsync(CancellationToken ct)
        {
            int attempt = 0;

            while (!ct.IsCancellationRequested && !_disposed)
            {
                var rawConnStr = ResolvePostgresConnectionString();
                if (string.IsNullOrWhiteSpace(rawConnStr))
                {
                    UpdateStatus(state: LanSyncState.LocalOnly, lastError: null);
                    try { await Task.Delay(TimeSpan.FromSeconds(15), ct); } catch (OperationCanceledException) { break; }
                    continue;
                }

                try
                {
                    var builder = new NpgsqlConnectionStringBuilder(rawConnStr)
                    {
                        Pooling = false,
                        KeepAlive = 30,
                        ApplicationName = "KamatekCRM-LanSync"
                    };

                    await using var conn = new NpgsqlConnection(builder.ConnectionString);
                    conn.Notification += OnPostgresNotification;
                    await conn.OpenAsync(ct);

                    await using (var listenCmd = conn.CreateCommand())
                    {
                        listenCmd.CommandText = $"LISTEN {ChannelName};";
                        await listenCmd.ExecuteNonQueryAsync(ct);
                    }

                    attempt = 0;
                    UpdateStatus(state: LanSyncState.Connected, lastError: null);

                    while (!ct.IsCancellationRequested && !_disposed)
                    {
                        await conn.WaitAsync(ct);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is NpgsqlException or IOException or SocketException or InvalidOperationException)
                {
                    var delaySec = BackoffSeconds[Math.Min(attempt, BackoffSeconds.Length - 1)];
                    attempt++;
                    UpdateStatus(state: LanSyncState.Reconnecting, lastError: ex.Message);
                    Serilog.Log.Debug(ex, "LAN sync listener reconnecting in {Delay}s.", delaySec);

                    try { await Task.Delay(TimeSpan.FromSeconds(delaySec), ct); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        private void OnPostgresNotification(object? sender, NpgsqlNotificationEventArgs e)
        {
            if (_disposed || string.IsNullOrWhiteSpace(e.Payload))
                return;

            try
            {
                using var doc = JsonDocument.Parse(e.Payload);
                var root = doc.RootElement;

                if (root.TryGetProperty("s", out var senderProp) &&
                    string.Equals(senderProp.GetString(), InstanceId, StringComparison.Ordinal))
                {
                    // Kendi yayınımızı yoksay (ZERO self-echo).
                    return;
                }

                UpdateStatus(receivedDelta: 1, lastSignalUtc: DateTime.UtcNow);

                if (root.TryGetProperty("k", out var scopesProp) && scopesProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in scopesProp.EnumerateArray())
                    {
                        var scope = item.GetString();
                        if (!string.IsNullOrWhiteSpace(scope) && !string.Equals(scope, "Ping", StringComparison.OrdinalIgnoreCase))
                        {
                            EventAggregator.Instance.Publish(new WorkstationDataChangedEvent(scope) { IsFromRemoteLan = true });
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "LAN sync payload parse error.");
            }
        }

        private static string? ResolvePostgresConnectionString()
        {
            var conn = AppSettings.PostgreSqlConnectionString;
            if (string.IsNullOrWhiteSpace(conn)) return null;
            if (!conn.Contains("Host=", StringComparison.OrdinalIgnoreCase) &&
                !conn.Contains("Server=", StringComparison.OrdinalIgnoreCase))
                return null;
            return conn;
        }

        private void UpdateStatus(
            LanSyncState? state = null,
            long sentDelta = 0,
            long receivedDelta = 0,
            DateTime? lastSignalUtc = null,
            string? lastError = null)
        {
            LanSyncStatusSnapshot snapshot;
            lock (_stateLock)
            {
                if (state.HasValue) _state = state.Value;
                if (sentDelta != 0) _sentCount += sentDelta;
                if (receivedDelta != 0) _receivedCount += receivedDelta;
                if (lastSignalUtc.HasValue) _lastSignalAtUtc = lastSignalUtc.Value;
                if (lastError is not null || state == LanSyncState.Connected || state == LanSyncState.LocalOnly)
                    _lastError = lastError;

                snapshot = new LanSyncStatusSnapshot(_state, InstanceId, _lastSignalAtUtc, _sentCount, _receivedCount, _lastError);
            }

            StatusChanged?.Invoke(snapshot);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _coalesceTimer?.Dispose();
            _coalesceTimer = null;
            if (_subscribed)
            {
                EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnLocalWorkstationEvent);
                _subscribed = false;
            }
            _loopCts?.Cancel();
            _loopCts?.Dispose();
            _loopCts = null;
        }

        public async ValueTask DisposeAsync()
        {
            Dispose();
            if (_listenerTask is not null)
            {
                try { await _listenerTask.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (Exception ex) { Serilog.Log.Debug(ex, "LAN listener shutdown timeout."); }
            }
        }
    }
}
