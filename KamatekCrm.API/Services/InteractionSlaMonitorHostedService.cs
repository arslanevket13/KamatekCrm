using System;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.API.Services
{
    /// <summary>
    /// API sürecinde açık iletişim/talep kayıtlarının SLA uyarı ve eskalasyonlarını periyodik işler.
    /// Masaüstü istemcilerle aynı anda çalışsa bile atomik DB sahiplenmesi mükerrer kaydı engeller.
    /// </summary>
    // @anchor: interaction-sla-monitor-api-host
    public class InteractionSlaMonitorHostedService : BackgroundService
    {
        private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<InteractionSlaMonitorHostedService> _logger;

        public InteractionSlaMonitorHostedService(
            IServiceScopeFactory scopeFactory,
            ILogger<InteractionSlaMonitorHostedService> logger)
        {
            _scopeFactory = scopeFactory;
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
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "İletişim SLA taraması sırasında hata oluştu.");
                }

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
    }
}
