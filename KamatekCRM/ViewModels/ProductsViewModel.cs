using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Services.Domain;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// ProductsView için konvansiyon-uyumlu ViewModel takma adı (G11/G12 tam komut doğrulaması).
    /// </summary>
    public sealed class ProductsViewModel : ProductViewModel
    {
        public ProductsViewModel(
            IInventoryDomainService inventoryDomainService,
            IDbContextFactory<AppDbContext> dbContextFactory,
            IDialogService? dialogService = null,
            IToastService? toastService = null,
            IWorkOrderIntelligenceService? intelligenceService = null,
            IServiceJobReadService? serviceJobReadService = null,
            IWorkspaceTabLauncher? tabLauncher = null,
            IApplicationAuthorizationService? authorizationService = null)
            : base(
                inventoryDomainService,
                dbContextFactory,
                dialogService,
                toastService,
                intelligenceService,
                serviceJobReadService,
                tabLauncher,
                authorizationService)
        {
        }
    }
}
