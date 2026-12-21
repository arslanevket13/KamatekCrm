using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: wf1b-w02-purchasing-waiting-jobs
    public partial class PurchasingViewModel
    {
        private bool _isPromotingWaitingJob;

        [RelayCommand]
        private async Task PromoteWaitingJobAsync(WaitingRepairMatchDto? match)
        {
            if (match is null || _isPromotingWaitingJob) return;
            if (!match.AllRequiredPartsAvailable)
            {
                _toastService.ShowWarning($"{match.JobCode} için hâlâ eksik parça var; tüm parçalar gelmeden hazır durumuna alınamaz.");
                return;
            }

            _isPromotingWaitingJob = true;
            try
            {
                var actor = App.ServiceProvider?.GetService<IAuthService>()?.CurrentUser?.Username ?? "Sistem";
                var result = await _purchasingCommands.PromoteWaitingJobToReadyAsync(match.JobId, actor);
                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error ?? "İş emri durumu güncellenemedi.");
                    return;
                }

                WaitingRepairs.Remove(match);
                OnPropertyChanged(nameof(HasWaitingRepairs));
                OnPropertyChanged(nameof(WaitingRepairsSummary));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", match.JobId));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Notifications"));
                _toastService.ShowSuccess($"{match.JobCode} tüm parçalar tamamlandığı için devam/hazır durumuna alındı.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"İş emri uyandırılırken hata: {ex.Message}");
            }
            finally
            {
                _isPromotingWaitingJob = false;
            }
        }
    }
}
