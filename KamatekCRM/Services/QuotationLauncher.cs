using KamatekCrm.ViewModels;
using KamatekCrm.Views;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.Services;

public interface IQuotationLauncher
{
    Task ShowAsync(int? customerId = null);
}

public sealed class QuotationLauncher : IQuotationLauncher
{
    private readonly IServiceProvider _serviceProvider;

    public QuotationLauncher(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public async Task ShowAsync(int? customerId = null)
    {
        var tabLauncher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
        if (tabLauncher is not null)
        {
            await tabLauncher.OpenQuotationTabAsync(customerId);
            return;
        }

        var registryKey = customerId.HasValue ? $"Quotation:Customer:{customerId.Value}" : $"Quotation:{Guid.NewGuid():N}";
        if (customerId.HasValue && WorkstationWindowRegistry.TryActivate(registryKey)) return;

        bool hasSavedPlacement = WindowPlacementService.HasSavedPlacement(registryKey);
        var window = _serviceProvider.GetRequiredService<QuotationWindow>();
        WindowPlacementService.Attach(window, registryKey);
        WorkstationWindowRegistry.Register(registryKey, window);
        if (customerId.HasValue && window.DataContext is QuotationViewModel viewModel)
            await viewModel.SelectCustomerByIdAsync(customerId.Value);

        window.Show();
        if (!hasSavedPlacement && Helpers.MonitorHelper.HasMultipleMonitors)
        {
            Helpers.MonitorHelper.SendToNextMonitor(window, maximize: false);
        }
    }
}
