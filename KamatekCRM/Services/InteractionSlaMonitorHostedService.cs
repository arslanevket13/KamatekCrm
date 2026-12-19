using System;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Shared.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Açık iletişim/talep kayıtlarındaki SLA uyarı ve eskalasyonlarını periyodik çalıştırır.
    /// Çoklu istasyon güvenliği veritabanındaki atomik sahiplenme ile sağlanır.
    /// </summary>
    // @anchor: interaction-sla-monitor-host
    public class InteractionSlaMonitorHostedService : BackgroundService
    {
        private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IDatabaseConnectionProvider _connectionProvider;
        private readonly ILogger<InteractionSlaMonitorHostedService> _logger;

        public InteractionSlaMonitorHostedService(
            IServiceScopeFactory scopeFactory,
            IDatabaseConnectionProvider connectionProvider,
            ILogger<InteractionSlaMonitorHostedService> logger)
        {
            _scopeFactory = scopeFactory;
            _connectionProvider = connectionProvider;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await Task.Delay(StartupDelay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                await RunCycleSafeAsync(stoppingToken);

                try
                {
                    await Task.Delay(PollInterval, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }

        private async Task RunCycleSafeAsync(CancellationToken stoppingToken)
        {
            if (!_connectionProvider.IsConnected || string.IsNullOrWhiteSpace(_connectionProvider.GetConnectionString()))
                return;

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var monitor = scope.ServiceProvider.GetRequiredService<IInteractionSlaMonitorService>();
                var result = await monitor.ProcessDueAsync(DateTime.UtcNow, stoppingToken);
                if (result.TotalChanged > 0)
                {
                    _logger.LogInformation(
                        "İletişim SLA taraması: {Warned} uyarı, {Escalated} eskalasyon işlendi.",
                        result.WarnedCount,
                        result.EscalatedCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Uygulama kapanırken beklenen iptal
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "İletişim SLA taraması sırasında hata oluştu.");
            }
        }
    }
}
