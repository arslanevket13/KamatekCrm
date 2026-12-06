using System;
using System.Threading.Tasks;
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
        WorkspaceTabItem OpenQuickInteractionTab(Action? onSaved = null);
        WorkspaceTabItem OpenWorkOrderWorkspaceTab(int jobId, string jobLabel, Func<WorkOrderWorkspaceViewModel> vmFactory, Action? onClosed = null);
        WorkspaceTabItem OpenProjectQuoteTab(int? projectId = null, Action? onClosed = null);
        Task<WorkspaceTabItem> OpenQuotationTabAsync(int? customerId = null);
        WorkspaceTabItem OpenWorkOrderQuotationTab(int jobId, WorkOrderQuotationViewModel vm, Action? onSaved = null);
        WorkspaceTabItem OpenSchedulePlanningTab(SchedulePlanningViewModel vm, int jobId, Func<SchedulePlanningViewModel, Task>? onConfirmedAsync = null);
        WorkspaceTabItem OpenStaffHandoverTab();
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
    }
}
