using System;
using System.Threading.Tasks;
using KamatekCrm.Helpers;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using KamatekCrm.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Veri giriş formlarını ve çalışma alanlarını modal ShowDialog() kilidi olmadan
    /// canlı Zero-Loss çalışma sekmeleri olarak açan merkezi başlatıcı sözleşmesi.
    /// </summary>
    public interface IWorkspaceTabLauncher
    {
        WorkspaceTabItem OpenNewServiceJobTab(ServiceJobViewModel preparedVm, string? title = null, Action? onSaved = null);
        WorkspaceTabItem OpenEditServiceJobTab(ServiceJobViewModel preparedVm, int jobId, Action? onSaved = null);
        WorkspaceTabItem OpenAddProductTab(Product? productToEdit = null, Action? onSaved = null);
        WorkspaceTabItem OpenAddCustomerTab(Action? onSaved = null);
        WorkspaceTabItem OpenFaultTicketTab(Action<int>? onSaved = null);
        WorkspaceTabItem OpenFaultTicketPrefilledTab(int? customerId, string? customerName, string? phone, string? subject, string? description, Action<int>? onSaved = null)
            => OpenFaultTicketTab(onSaved);
        WorkspaceTabItem OpenQuickInteractionTab(Action? onSaved = null);
        WorkspaceTabItem OpenInteractionComposerForCustomer(int customerId, string presetSubject) => OpenQuickInteractionTab();
        WorkspaceTabItem OpenWorkOrderWorkspaceTab(int jobId, string jobLabel, Func<WorkOrderWorkspaceViewModel> vmFactory, Action? onClosed = null);
        WorkspaceTabItem OpenProjectQuoteTab(int? projectId = null, Action? onClosed = null);
        Task<WorkspaceTabItem> OpenQuotationTabAsync(int? customerId = null);
        Task<WorkspaceTabItem> OpenMaterialQuoteTabAsync(int quoteId);
        WorkspaceTabItem OpenWorkOrderQuotationTab(int jobId, WorkOrderQuotationViewModel vm, Action? onSaved = null);
        WorkspaceTabItem OpenSchedulePlanningTab(SchedulePlanningViewModel vm, int jobId, Func<SchedulePlanningViewModel, Task>? onConfirmedAsync = null);
        WorkspaceTabItem OpenStaffHandoverTab();
        WorkspaceTabItem OpenCustomerDetailTab(int customerId, string? customerName = null, string? initialSection = null);
        WorkspaceTabItem OpenPurchasingTab();
        WorkspaceTabItem OpenSuppliersTab(int? supplierId = null, int initialTabIndex = 0);
        WorkspaceTabItem OpenSupplierById(int supplierId, string? targetTab = null) => OpenSuppliersTab(supplierId, 0);
        WorkspaceTabItem OpenProductById(int productId) => OpenAddProductTab();
        WorkspaceTabItem OpenBulkImportTab(KamatekCrm.Services.Import.BulkImportTarget? initialTarget = null) => OpenPurchasingTab();
        WorkspaceTabItem OpenFinanceTab(int? initialTabIndex = null);
        WorkspaceTabItem OpenInteractionById(int interactionId) => OpenQuickInteractionTab();
        WorkspaceTabItem OpenDirectSalesFromQuote(int quoteId) => OpenPurchasingTab();
        WorkspaceTabItem OpenSitePlanStudioTab(KamatekCrm.Services.SitePlan.SitePlanLaunchContext? context = null) => OpenProjectQuoteTab();
    }

    public sealed class WorkspaceTabLauncher : IWorkspaceTabLauncher
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly IWorkspaceTabService _tabService;
        private readonly IDialogService _dialogService;

        public WorkspaceTabLauncher(
            IServiceProvider serviceProvider,
            IWorkspaceTabService tabService,
            IDialogService dialogService)
        {
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _tabService = tabService ?? throw new ArgumentNullException(nameof(tabService));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
        }

        public WorkspaceTabItem OpenNewServiceJobTab(ServiceJobViewModel preparedVm, string? title = null, Action? onSaved = null)
        {
            var tabKey = $"new-job-{Guid.NewGuid():N}";
            return OpenServiceJobFormTabCore(tabKey, title ?? "Yeni İş Emri", preparedVm, onSaved);
        }

        public WorkspaceTabItem OpenEditServiceJobTab(ServiceJobViewModel preparedVm, int jobId, Action? onSaved = null)
        {
            var tabKey = $"edit-job-{jobId}";
            return OpenServiceJobFormTabCore(tabKey, $"İş Düzenle #{jobId}", preparedVm, onSaved);
        }

        private WorkspaceTabItem OpenServiceJobFormTabCore(string tabKey, string title, ServiceJobViewModel preparedVm, Action? onSaved)
        {
            var wrapper = new NewServiceJobTabViewModel(preparedVm);
            var tab = _tabService.OpenOrFocus(
                tabKey,
                title,
                "\uE90F",
                () => wrapper,
                isClosable: true,
                isPinned: false,
                isTransientForm: true);

            wrapper.RequestCloseTab = () => tab.RequestCloseTab?.Invoke();

            void OnSaveCompleted()
            {
                wrapper.IsSaved = true;
                wrapper.IsDirty = false;
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob"));
                onSaved?.Invoke();
                tab.RequestCloseTab?.Invoke();
            }

            void OnCancelRequested()
            {
                _ = _tabService.CloseAsync(tab, skipConfirm: false);
            }

            preparedVm.SaveCompleted += OnSaveCompleted;
            preparedVm.CancelRequested += OnCancelRequested;

            tab.ConfirmCloseAsync = async () =>
            {
                if (!wrapper.IsDirty || wrapper.IsSaved) return true;
                return await _dialogService.ShowConfirmationAsync(
                    "Kaydedilmemiş değişiklikler var. Sekmeyi kapatmak istiyor musunuz?",
                    "Kaydedilmemiş Değişiklikler");
            };

            return tab;
        }

        public WorkspaceTabItem OpenAddProductTab(Product? productToEdit = null, Action? onSaved = null)
        {
            var isEdit = productToEdit is not null && productToEdit.Id > 0;
            var tabKey = isEdit ? $"product-edit-{productToEdit!.Id}" : "product-add";
            var title = isEdit ? $"Stok Düzenle: {productToEdit!.ProductName}" : "Yeni Stok Kartı";

            AddProductViewModel? createdVm = null;
            bool isSaved = false;

            var tab = _tabService.OpenOrFocus(
                tabKey,
                title,
                "\uE7B8",
                () =>
                {
                    createdVm = _serviceProvider.GetRequiredService<AddProductViewModel>();
                    createdVm.Initialize(productToEdit);
                    return createdVm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: true);

            if (createdVm is not null)
            {
                createdVm.RequestClose += success =>
                {
                    if (success)
                    {
                        isSaved = true;
                        EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Product", productToEdit?.Id));
                        onSaved?.Invoke();
                    }
                    tab.RequestCloseTab?.Invoke();
                };

                tab.ConfirmCloseAsync = async () =>
                {
                    if (isSaved || string.IsNullOrWhiteSpace(createdVm.ProductName)) return true;
                    return await _dialogService.ShowConfirmationAsync(
                        "Stok kartındaki kaydedilmemiş değişiklikler kaybolacak. Kapatmak istiyor musunuz?",
                        "Kaydedilmemiş Değişiklikler");
                };
            }

            return tab;
        }

        public WorkspaceTabItem OpenAddCustomerTab(Action? onSaved = null)
        {
            CustomerAddViewModel? createdVm = null;
            bool isSaved = false;

            var tab = _tabService.OpenOrFocus(
                "customer-add",
                "Yeni Müşteri",
                "\uE716",
                () =>
                {
                    createdVm = _serviceProvider.GetRequiredService<CustomerAddViewModel>();
                    return createdVm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: true);

            if (createdVm is not null)
            {
                createdVm.RequestClose += success =>
                {
                    if (success)
                    {
                        isSaved = true;
                        EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Customer"));
                        onSaved?.Invoke();
                    }
                    tab.RequestCloseTab?.Invoke();
                };

                tab.ConfirmCloseAsync = async () =>
                {
                    if (isSaved || string.IsNullOrWhiteSpace(createdVm.FullName)) return true;
                    return await _dialogService.ShowConfirmationAsync(
                        "Müşteri formundaki kaydedilmemiş değişiklikler kaybolacak. Kapatmak istiyor musunuz?",
                        "Kaydedilmemiş Değişiklikler");
                };
            }

            return tab;
        }

        public WorkspaceTabItem OpenFaultTicketTab(Action<int>? onSaved = null)
        {
            FaultTicketViewModel? createdVm = null;
            bool isSaved = false;

            var tab = _tabService.OpenOrFocus(
                "fault-ticket-intake",
                "Yeni Cihaz Kabul",
                "\uE90F",
                () =>
                {
                    createdVm = _serviceProvider.GetRequiredService<FaultTicketViewModel>();
                    return createdVm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: true);

            if (createdVm is not null)
            {
                createdVm.RequestClose += success =>
                {
                    if (success)
                    {
                        isSaved = true;
                        if (createdVm.CreatedJobId.HasValue)
                            onSaved?.Invoke(createdVm.CreatedJobId.Value);
                    }
                    tab.RequestCloseTab?.Invoke();
                };

                tab.ConfirmCloseAsync = async () =>
                {
                    if (isSaved || !createdVm.IsDirty) return true;
                    return await createdVm.ConfirmCloseAsync();
                };
            }

            return tab;
        }

        public WorkspaceTabItem OpenFaultTicketPrefilledTab(
            int? customerId,
            string? customerName,
            string? phone,
            string? subject,
            string? description,
            Action<int>? onSaved = null)
        {
            FaultTicketViewModel? createdVm = null;
            bool isSaved = false;

            var tab = _tabService.OpenOrFocus(
                $"fault-ticket-prefill-{Guid.NewGuid():N}",
                "Yeni Arıza / Tamir",
                "\uE90F",
                () =>
                {
                    createdVm = _serviceProvider.GetRequiredService<FaultTicketViewModel>();
                    createdVm.SetInitialData(customerId, customerName ?? string.Empty, phone ?? string.Empty, subject ?? string.Empty, description ?? string.Empty);
                    return createdVm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: true);

            if (createdVm is not null)
            {
                createdVm.RequestClose += success =>
                {
                    if (success)
                    {
                        isSaved = true;
                        if (createdVm.CreatedJobId.HasValue)
                            onSaved?.Invoke(createdVm.CreatedJobId.Value);
                    }
                    tab.RequestCloseTab?.Invoke();
                };

                tab.ConfirmCloseAsync = async () =>
                {
                    if (isSaved || !createdVm.IsDirty) return true;
                    return await createdVm.ConfirmCloseAsync();
                };
            }

            return tab;
        }

        public WorkspaceTabItem OpenQuickInteractionTab(Action? onSaved = null)
        {
            var tabKey = $"quick-interaction-{Guid.NewGuid():N}";
            QuickInteractionAddViewModel? createdVm = null;
            bool isSaved = false;

            var tab = _tabService.OpenOrFocus(
                tabKey,
                "Hızlı Talep",
                "\uE717",
                () =>
                {
                    createdVm = _serviceProvider.GetRequiredService<QuickInteractionAddViewModel>();
                    return createdVm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: true);

            if (createdVm is not null)
            {
                createdVm.OnSaved += () =>
                {
                    isSaved = true;
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Interaction"));
                    onSaved?.Invoke();
                    tab.RequestCloseTab?.Invoke();
                };

                createdVm.OnSavedAndRequestTask += _ =>
                {
                    isSaved = true;
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Interaction"));
                    onSaved?.Invoke();
                    tab.RequestCloseTab?.Invoke();
                };

                tab.ConfirmCloseAsync = async () =>
                {
                    if (isSaved || string.IsNullOrWhiteSpace(createdVm.Subject)) return true;
                    return await _dialogService.ShowConfirmationAsync(
                        "Hızlı talep formundaki kaydedilmemiş bilgiler kaybolacak. Kapatmak istiyor musunuz?",
                        "Kaydedilmemiş Değişiklikler");
                };
            }

            return tab;
        }

        // @anchor: ia1-prefill-interaction-composer
        public WorkspaceTabItem OpenInteractionComposerForCustomer(int customerId, string presetSubject)
        {
            var tab = OpenQuickInteractionTab();
            if (tab.ViewModel is QuickInteractionAddViewModel vm)
            {
                vm.PrefillForCustomerAsync(customerId, presetSubject)
                    .SafeFireAndForget("WorkspaceTabLauncher.OpenInteractionComposerForCustomer");
            }
            return tab;
        }

        public WorkspaceTabItem OpenWorkOrderWorkspaceTab(
            int jobId,
            string jobLabel,
            Func<WorkOrderWorkspaceViewModel> vmFactory,
            Action? onClosed = null)
        {
            var tabKey = $"job-{jobId}";
            var title = string.IsNullOrWhiteSpace(jobLabel) ? $"İş #{jobId}" : $"İş #{jobLabel}";

            WorkOrderWorkspaceViewModel? createdVm = null;
            var tab = _tabService.OpenOrFocus(
                tabKey,
                title,
                "\uE90F",
                () =>
                {
                    createdVm = vmFactory();
                    return createdVm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: false);

            if (createdVm is not null)
            {
                tab.ConfirmCloseAsync = async () =>
                {
                    if (!createdVm.IsDirty) return true;
                    return await _dialogService.ShowConfirmationAsync(
                        "İş emri çalışma alanında kaydedilmemiş değişiklikler var. Sekmeyi kapatmak istiyor musunuz?",
                        "Kaydedilmemiş Değişiklikler");
                };
            }

            return tab;
        }

        public WorkspaceTabItem OpenProjectQuoteTab(int? projectId = null, Action? onClosed = null)
        {
            bool isEdit = projectId.HasValue && projectId.Value > 0;
            var tabKey = isEdit ? $"project-quote-{projectId!.Value}" : $"project-quote-new-{Guid.NewGuid():N}";
            var title = isEdit ? $"Proje Teklifi #{projectId!.Value}" : "Proje Teklifi";

            ProjectQuoteEditorViewModel? createdVm = null;
            var tab = _tabService.OpenOrFocus(
                tabKey,
                title,
                "\uE8A5",
                () =>
                {
                    var vm = _serviceProvider.GetRequiredService<ProjectQuoteEditorViewModel>();
                    createdVm = vm;
                    if (isEdit)
                    {
                        vm.LoadExistingProject(projectId!.Value);
                    }
                    return vm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: false);

            if (createdVm is not null)
            {
                createdVm.RequestCloseTab = () => _ = _tabService.CloseAsync(tab, skipConfirm: false);
                createdVm.SaveCompleted += () =>
                {
                    onClosed?.Invoke();
                    _ = _tabService.CloseAsync(tab, skipConfirm: true);
                };
                tab.ConfirmCloseAsync = async () =>
                {
                    if (!createdVm.CanUndo) return true;
                    return await _dialogService.ShowConfirmationAsync(
                        "Proje teklifinde kaydedilmemiş değişiklikler var. Sekmeyi kapatmak istiyor musunuz?",
                        "Kaydedilmemiş Değişiklikler");
                };
            }

            return tab;
        }

        public async Task<WorkspaceTabItem> OpenQuotationTabAsync(int? customerId = null)
        {
            var tabKey = customerId.HasValue && customerId.Value > 0
                ? $"quote-customer-{customerId.Value}"
                : $"quote-new-{Guid.NewGuid():N}";

            QuotationViewModel? createdVm = null;
            var tab = _tabService.OpenOrFocus(
                tabKey,
                "Teklif",
                "\uE8A5",
                () =>
                {
                    createdVm = _serviceProvider.GetRequiredService<QuotationViewModel>();
                    return createdVm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: false);

            if (createdVm is not null && customerId.HasValue && customerId.Value > 0)
            {
                await createdVm.SelectCustomerByIdAsync(customerId.Value);
            }

            return tab;
        }

        public async Task<WorkspaceTabItem> OpenMaterialQuoteTabAsync(int quoteId)
        {
            var existingTab = _tabService.Tabs.FirstOrDefault(t => t.ViewModel is QuotationViewModel);
            if (existingTab is not null && existingTab.ViewModel is QuotationViewModel existingVm)
            {
                _tabService.Activate(existingTab);
                if (quoteId > 0)
                    await existingVm.LoadQuoteByIdAsync(quoteId);
                return existingTab;
            }

            QuotationViewModel? createdVm = null;
            var tab = _tabService.OpenOrFocus(
                "material-quotation-workspace",
                "Fiyat Teklifi",
                "\uE8A5",
                () =>
                {
                    createdVm = _serviceProvider.GetRequiredService<QuotationViewModel>();
                    return createdVm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: false);

            var targetVm = createdVm ?? tab.ViewModel as QuotationViewModel;
            if (targetVm is not null && quoteId > 0)
                await targetVm.LoadQuoteByIdAsync(quoteId);

            return tab;
        }

        public WorkspaceTabItem OpenWorkOrderQuotationTab(int jobId, WorkOrderQuotationViewModel vm, Action? onSaved = null)
        {
            var tabKey = $"quote-{jobId}";
            var tab = _tabService.OpenOrFocus(
                tabKey,
                $"Teklif #{jobId}",
                "\uE8A5",
                () => vm,
                isClosable: true,
                isPinned: false,
                isTransientForm: false);

            vm.RequestClose += () => tab.RequestCloseTab?.Invoke();
            vm.RequestCloseWithSuccess += () =>
            {
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Quote", jobId));
                onSaved?.Invoke();
                tab.RequestCloseTab?.Invoke();
            };

            return tab;
        }

        public WorkspaceTabItem OpenSchedulePlanningTab(
            SchedulePlanningViewModel vm,
            int jobId,
            Func<SchedulePlanningViewModel, Task>? onConfirmedAsync = null)
        {
            var tabKey = $"schedule-{jobId}";
            var tab = _tabService.OpenOrFocus(
                tabKey,
                $"Planlama #{jobId}",
                "\uE787",
                () => vm,
                isClosable: true,
                isPinned: false,
                isTransientForm: true);

            vm.RequestClose += confirmed =>
            {
                if (confirmed && onConfirmedAsync is not null)
                {
                    _ = ExecuteScheduleConfirmAsync(vm, tab, onConfirmedAsync);
                    return;
                }
                tab.RequestCloseTab?.Invoke();
            };

            return tab;
        }

        private static async Task ExecuteScheduleConfirmAsync(
            SchedulePlanningViewModel vm,
            WorkspaceTabItem tab,
            Func<SchedulePlanningViewModel, Task> onConfirmedAsync)
        {
            try
            {
                await onConfirmedAsync(vm);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Planlama sekmesi onay işlemi sırasında hata oluştu.");
            }
            finally
            {
                tab.RequestCloseTab?.Invoke();
            }
        }

        public WorkspaceTabItem OpenStaffHandoverTab()
        {
            StaffHandoverViewModel? createdVm = null;
            var tab = _tabService.OpenOrFocus(
                "staff-handover",
                "Personel Devir Merkezi",
                "\uE716",
                () =>
                {
                    createdVm = _serviceProvider.GetRequiredService<StaffHandoverViewModel>();
                    _ = createdVm.InitializeAsync();
                    return createdVm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: true);

            if (createdVm is not null)
            {
                createdVm.RequestClose += succeeded =>
                {
                    if (succeeded)
                    {
                        EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Handover"));
                    }
                    tab.RequestCloseTab?.Invoke();
                };
            }

            return tab;
        }

        public WorkspaceTabItem OpenSitePlanStudioTab(KamatekCrm.Services.SitePlan.SitePlanLaunchContext? context = null)
        {
            var planKey = string.IsNullOrWhiteSpace(context?.PlanKey) ? "draft-default" : context.PlanKey.Trim();
            var tabKey = $"siteplan-studio-{planKey}";
            var title = string.IsNullOrWhiteSpace(context?.Title) ? "Kat Planı Stüdyosu" : context.Title.Trim();

            SitePlanStudioViewModel? createdVm = null;
            var tab = _tabService.OpenOrFocus(
                tabKey,
                title,
                "\uE80A",
                () =>
                {
                    createdVm = _serviceProvider.GetRequiredService<SitePlanStudioViewModel>();
                    _ = createdVm.InitializeAsync(context);
                    return createdVm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: true);

            return tab;
        }

        public WorkspaceTabItem OpenCustomerDetailTab(int customerId, string? customerName = null, string? initialSection = null)
        {
            var title = string.IsNullOrWhiteSpace(customerName)
                ? $"Müşteri #{customerId}"
                : customerName.Trim();

            var targetTabIndex = string.Equals(initialSection, "Notes", StringComparison.OrdinalIgnoreCase)
                ? 6
                : string.Equals(initialSection, "Documents", StringComparison.OrdinalIgnoreCase)
                    ? 5
                    : 0;

            var tab = _tabService.OpenOrFocus(
                $"customer-{customerId}",
                title,
                "\uE77B",
                () =>
                {
                    var vm = _serviceProvider.GetRequiredService<CustomerDetailViewModel>();
                    vm.InitializeAsync(customerId, initialTabIndex: targetTabIndex).SafeFireAndForget("WorkspaceTabLauncher.OpenCustomerDetailTab");
                    return vm;
                },
                isClosable: true,
                isPinned: false,
                isTransientForm: false);

            if (targetTabIndex > 0 && tab.ViewModel is CustomerDetailViewModel existingVm)
            {
                existingVm.SelectedTabIndex = targetTabIndex;
            }

            return tab;
        }

        public WorkspaceTabItem OpenPurchasingTab()
        {
            return _tabService.OpenOrFocus(
                "Module:PurchasingViewModel",
                "Satın Alma",
                "\uE7BF",
                () => _serviceProvider.GetRequiredService<PurchasingViewModel>(),
                isClosable: true,
                isPinned: false,
                isTransientForm: false);
        }

        public WorkspaceTabItem OpenSuppliersTab(int? supplierId = null, int initialTabIndex = 0)
        {
            var tab = _tabService.OpenOrFocus(
                "Module:SuppliersViewModel",
                "Tedarikçiler",
                "\uE716",
                () => _serviceProvider.GetRequiredService<SuppliersViewModel>(),
                isClosable: true,
                isPinned: false,
                isTransientForm: false);

            if (supplierId.HasValue && supplierId.Value > 0 && tab.ViewModel is SuppliersViewModel suppliersVm)
            {
                suppliersVm.FocusSupplier(supplierId.Value, initialTabIndex);
            }

            return tab;
        }

        public WorkspaceTabItem OpenFinanceTab(int? initialTabIndex = null)
        {
            var tab = _tabService.OpenOrFocus(
                "Module:FinanceViewModel",
                "Finans & Kasa",
                "\uEAFD",
                () => _serviceProvider.GetRequiredService<FinanceViewModel>(),
                isClosable: true,
                isPinned: false,
                isTransientForm: false);

            if (initialTabIndex.HasValue && tab.ViewModel is FinanceViewModel financeVm)
            {
                financeVm.SelectedTabIndex = Math.Clamp(initialTabIndex.Value, 0, 3);
            }

            return tab;
        }

        public WorkspaceTabItem OpenInteractionById(int interactionId)
        {
            var tab = _tabService.OpenOrFocus(
                "Module:CustomerInteractionsViewModel",
                "İletişim & Talepler",
                "\uE8BD",
                () => _serviceProvider.GetRequiredService<CustomerInteractionsViewModel>(),
                isClosable: true,
                isPinned: false,
                isTransientForm: false);

            if (interactionId > 0 && tab.ViewModel is CustomerInteractionsViewModel interactionsVm)
            {
                interactionsVm.FocusInteractionAsync(interactionId)
                    .SafeFireAndForget("WorkspaceTabLauncher.OpenInteractionById");
            }

            return tab;
        }

        // @anchor: wf1a-w05-open-pos-from-quote
        public WorkspaceTabItem OpenDirectSalesFromQuote(int quoteId)
        {
            var tab = _tabService.OpenOrFocus(
                "Module:DirectSalesViewModel",
                "Perakende Satış (POS)",
                "\uE7BF",
                () => _serviceProvider.GetRequiredService<DirectSalesViewModel>(),
                isClosable: true,
                isPinned: false,
                isTransientForm: false);

            if (quoteId > 0 && tab.ViewModel is DirectSalesViewModel posVm)
            {
                posVm.LoadApprovedQuoteAsync(quoteId)
                    .SafeFireAndForget("WorkspaceTabLauncher.OpenDirectSalesFromQuote");
            }

            return tab;
        }
    }
}
