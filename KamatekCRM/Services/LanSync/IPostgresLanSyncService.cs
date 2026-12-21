using System;
using System.Threading;
using System.Threading.Tasks;

namespace KamatekCrm.Services.LanSync
{
    public enum LanSyncState
    {
        Disconnected,
        LocalOnly,
        Reconnecting,
        Connected
    }

    public sealed record LanSyncStatusSnapshot(
        LanSyncState State,
        string InstanceId,
        DateTime? LastSignalAtUtc,
        long SentCount,
        long ReceivedCount,
        string? LastError);

    public interface IPostgresLanSyncService : IDisposable, IAsyncDisposable
    {
        string InstanceId { get; }
        LanSyncStatusSnapshot CurrentStatus { get; }
        event Action<LanSyncStatusSnapshot>? StatusChanged;

        void Start();
        Task ReconnectAsync(CancellationToken ct = default);
        Task<bool> SendTestPingAsync(CancellationToken ct = default);
    }
}
