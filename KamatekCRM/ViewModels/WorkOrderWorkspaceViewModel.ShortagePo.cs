using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: wf1b-w01-workorder-shortage-po
    public partial class WorkOrderWorkspaceViewModel
    {
        [ObservableProperty]
        private bool _isCreatingShortagePo;

        [ObservableProperty]
        private string? _shortagePoBannerText;

        [ObservableProperty]
        private bool _hasShortagePoBanner;

        public bool CanCreateShortagePo => !IsCreatingShortagePo && _jobId > 0;

        partial void OnIsCreatingShortagePoChanged(bool value)
        {
            OnPropertyChanged(nameof(CanCreateShortagePo));
            CreateShortageDraftPoCommand.NotifyCanExecuteChanged();
        }

        [RelayCommand(CanExecute = nameof(CanCreateShortagePo))]
        private async Task CreateShortageDraftPoAsync()
        {
            if (IsCreatingShortagePo || _jobId <= 0) return;
            IsCreatingShortagePo = true;
            try
            {
                var actor = App.ServiceProvider?.GetService<IAuthService>()?.CurrentUser?.Username ?? "Sistem";
                var result = await _commandService.CreateShortageDraftPosForJobAsync(_jobId, actor);
                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(result.Error ?? "Eksik malzeme taslak PO oluşturulamadı.");
                    return;
                }

                ShortagePoBannerText = result.Value.SummaryMessage;
                HasShortagePoBanner = !string.IsNullOrWhiteSpace(ShortagePoBannerText);
                if (result.Value.CreatedPoIds.Count > 0)
                {
                    _toastService.ShowSuccess(result.Value.SummaryMessage);
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Purchasing"));
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", _jobId));
                }
                else
                {
                    _toastService.ShowInfo(result.Value.SummaryMessage);
                }
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Taslak PO oluşturulurken hata: {ex.Message}");
            }
            finally
            {
                IsCreatingShortagePo = false;
            }
        }

        [RelayCommand]
        private void OpenPurchasingFromShortageBanner()
        {
            var launcher = App.ServiceProvider?.GetService<IWorkspaceTabLauncher>();
            launcher?.OpenPurchasingTab();
        }

        [RelayCommand]
        private void DismissShortagePoBanner()
        {
            HasShortagePoBanner = false;
            ShortagePoBannerText = null;
        }

        // @anchor: wf2b-w04-completion-collection-handoff
        [RelayCommand]
        private async Task OpenCompletionCollectionAsync()
        {
            if (_jobId <= 0) return;
            try
            {
                var summaryRes = await _commandService.GetJobCompletionCollectionSummaryAsync(_jobId);
                if (summaryRes.IsFailure || summaryRes.Value is null)
                {
                    _toastService.ShowWarning(summaryRes.Error ?? "Tahsilat özeti alınamadı.");
                    return;
                }

                var s = summaryRes.Value;
                if (s.RemainingBalance <= 0m)
                {
                    _toastService.ShowInfo("Bu iş emrinde açık tahsilat bakiyesi bulunmuyor.");
                    return;
                }

                var launcher = App.ServiceProvider?.GetService<IWorkspaceTabLauncher>();
                if (s.CustomerId.HasValue)
                    launcher?.OpenCustomerDetailTab(s.CustomerId.Value, s.CustomerName);
                else
                    launcher?.OpenFinanceTab(0);

                _toastService.ShowInfo($"Kalan Tahsilat: {s.RemainingBalance:N2} TL (Stok Düşümü: {(s.IsStockDeducted ? "Tamam" : "Bekliyor")})");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Tahsilat ekranı açılamadı: {ex.Message}");
            }
        }

        // @anchor: wf3b-w07-create-maintenance-plan
        [RelayCommand]
        private async Task CreateMaintenancePlanAsync()
        {
            if (_jobId <= 0 || _job.CustomerId <= 0)
            {
                _toastService.ShowWarning("Bakım planı için geçerli bir müşteri iş emri gerekir.");
                return;
            }

            try
            {
                var svc = App.ServiceProvider?.GetService<IMaintenanceContractService>();
                if (svc is null)
                {
                    _toastService.ShowError("Bakım sözleşme servisi bulunamadı.");
                    return;
                }

                var actor = App.ServiceProvider?.GetService<IAuthService>()?.CurrentUser?.Username ?? "Sistem";
                var jobLabel = string.IsNullOrWhiteSpace(_job.Description) ? $"İş Emri #{_jobId}" : _job.Description;
                var res = await svc.CreateFromCompletedInstallationAsync(new CreateMaintenanceFromJobRequest(
                    CustomerId: _job.CustomerId,
                    Title: $"{jobLabel} - Periyodik Bakım",
                    FrequencyInMonths: 12,
                    PricePerVisit: 0m,
                    JobDescriptionTemplate: $"İş Emri #{_jobId} kurulumu için yıllık periyodik bakım kontrolü",
                    CreatedBy: actor));

                if (res.IsFailure || res.Value is null)
                {
                    _toastService.ShowError(res.Error ?? "Bakım planı oluşturulamadı.");
                    return;
                }

                var nextLocal = res.Value.NextDueDateUtc.ToLocalTime();
                _toastService.ShowSuccess($"Sonraki bakım: {nextLocal:dd.MM.yyyy} (15 gün önce otomatik takip açılacak).");
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Customers", _job.CustomerId));
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Bakım planı hatası: {ex.Message}");
            }
        }
    }
}
