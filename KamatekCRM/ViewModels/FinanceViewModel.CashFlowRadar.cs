using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Finance;
using KamatekCrm.Services;
using KamatekCrm.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: wf1b-w10-finance-cashflow-radar
    public partial class FinanceViewModel
    {
        public ObservableCollection<DailyCashFlowPointDto> CashFlowRadarDays { get; } = new();
        public ObservableCollection<CashFlowActionableItemDto> RadarOverdueReceivables { get; } = new();
        public ObservableCollection<CashFlowActionableItemDto> RadarOverduePayables { get; } = new();

        [ObservableProperty]
        private bool _isCashFlowRadarLoading;

        [ObservableProperty]
        private decimal _radarCurrentLiquid;

        [ObservableProperty]
        private decimal _radarLowestBalance;

        [ObservableProperty]
        private string _radarLowestBalanceDateDisplay = "-";

        [ObservableProperty]
        private int _radarNegativeDaysCount;

        [ObservableProperty]
        private bool _radarHasNegativeRisk;

        public bool HasRadarOverdueReceivables => RadarOverdueReceivables.Count > 0;
        public bool HasRadarOverduePayables => RadarOverduePayables.Count > 0;

        [RelayCommand]
        private async Task LoadCashFlowRadarAsync()
        {
            if (IsCashFlowRadarLoading) return;
            IsCashFlowRadarLoading = true;
            try
            {
                var res = await _financeReadService.GetDailyCashFlowRadar30dAsync();
                if (res.IsFailure || res.Value is null)
                {
                    _toastService?.ShowError(res.Error ?? "30 günlük nakit akışı radarı yüklenemedi.");
                    return;
                }

                var d = res.Value;
                RadarCurrentLiquid = d.CurrentLiquidBalance;
                RadarLowestBalance = d.LowestProjectedBalance;
                RadarLowestBalanceDateDisplay = d.LowestBalanceDate.ToString("dd.MM.yyyy");
                RadarNegativeDaysCount = d.NegativeDaysCount;
                RadarHasNegativeRisk = d.NegativeDaysCount > 0 || d.LowestProjectedBalance < 0m;

                CashFlowRadarDays.Clear();
                foreach (var day in d.Days) CashFlowRadarDays.Add(day);

                RadarOverdueReceivables.Clear();
                foreach (var r in d.OverdueReceivables) RadarOverdueReceivables.Add(r);

                RadarOverduePayables.Clear();
                foreach (var p in d.OverduePayables) RadarOverduePayables.Add(p);

                OnPropertyChanged(nameof(HasRadarOverdueReceivables));
                OnPropertyChanged(nameof(HasRadarOverduePayables));
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Nakit akışı radarı hatası: {ex.Message}");
            }
            finally
            {
                IsCashFlowRadarLoading = false;
            }
        }

        [RelayCommand]
        private void SendReceivableDueReminderWhatsApp(CashFlowActionableItemDto? item)
        {
            if (item is null) return;
            var msgService = App.ServiceProvider?.GetService<IQuickMessageTemplateService>();
            if (msgService is null)
            {
                _toastService?.ShowError("Mesaj şablon servisi bulunamadı.");
                return;
            }

            var draft = msgService.BuildMessage(
                QuickMessageTemplateKey.PaymentDueReminder,
                new QuickMessageContext(
                    CustomerName: item.PartyName,
                    Amount: item.Amount,
                    JobNo: item.ReferenceNo));

            var url = msgService.BuildWhatsAppUrl(item.Phone, draft.Body);
            if (string.IsNullOrWhiteSpace(url))
            {
                _toastService?.ShowWarning($"{item.PartyName} için geçerli WhatsApp telefon numarası bulunamadı.");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                _toastService?.ShowSuccess($"{item.PartyName} için vade hatırlatma taslağı WhatsApp'ta açıldı.");
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"WhatsApp açılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private void OpenPayableSupplierPayment(CashFlowActionableItemDto? item)
        {
            if (item is null) return;
            _tabLauncher?.OpenSuppliersTab(item.PartyId, 0);
        }
    }
}
