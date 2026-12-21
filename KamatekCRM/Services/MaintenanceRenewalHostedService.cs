using System;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Services;

// @anchor: wf3a-w07-maintenance-renewal-hosted-service
public sealed class MaintenanceRenewalHostedService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MaintenanceRenewalHostedService> _logger;

    public MaintenanceRenewalHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<MaintenanceRenewalHostedService> logger)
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
                var service = scope.ServiceProvider.GetRequiredService<IMaintenanceContractService>();
                var res = await service.ProcessDueMaintenanceRemindersAsync(leadDays: 15, stoppingToken);
                if (res.IsSuccess && res.Value is { ClaimedAndCreatedCount: > 0 } r)
                {
                    _logger.LogInformation(
                        "Periyodik bakım taraması: {Count} yeni takip etkileşimi oluşturuldu.",
                        r.ClaimedAndCreatedCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Periyodik bakım hatırlatma taramasında hata oluştu.");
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
