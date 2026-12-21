using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su3b-u05-repair-fault-suggestions-vm
    public partial class RepairListViewModel
    {
        public ObservableCollection<string> SuggestedFaults { get; } = new();
        public ObservableCollection<FaultPartSuggestionDto> SuggestedParts { get; } = new();
        public ObservableCollection<OverdueUnapprovedRepairDto> OverdueUnapprovedRepairs { get; } = new();

        [ObservableProperty] private string? _faultSuggestionStatus;
        [ObservableProperty] private string _faultSearchSymptom = string.Empty;
        [ObservableProperty] private bool _isOverdueUnapprovedOpen;

        public bool HasFaultSuggestions => SuggestedFaults.Count > 0 || SuggestedParts.Count > 0;
        public bool HasOverdueUnapprovedRepairs => OverdueUnapprovedRepairs.Count > 0;

        [RelayCommand]
        private async Task LoadFaultSuggestionsAsync()
        {
            var svc = App.ServiceProvider?.GetService<IFaultSuggestionService>();
            if (svc is null) return;

            var res = await svc.GetSuggestionsForIntakeAsync(null, null, FaultSearchSymptom);
            SuggestedFaults.Clear();
            SuggestedParts.Clear();
            if (res.IsSuccess && res.Value is not null)
            {
                foreach (var f in res.Value.CommonFaults) SuggestedFaults.Add(f);
                foreach (var p in res.Value.CommonParts) SuggestedParts.Add(p);
                FaultSuggestionStatus = res.Value.SampleCount > 0
                    ? $"{res.Value.SampleCount} benzer iş | Medyan süre: {res.Value.MedianDurationMinutes ?? 0} dk"
                    : "Benzer geçmiş iş bulunamadı.";
            }
            OnPropertyChanged(nameof(HasFaultSuggestions));
        }

        [RelayCommand]
        private async Task ToggleOverdueUnapprovedAsync()
        {
            if (IsOverdueUnapprovedOpen)
            {
                IsOverdueUnapprovedOpen = false;
                return;
            }

            var svc = App.ServiceProvider?.GetService<IFaultSuggestionService>();
            if (svc is null) return;

            var res = await svc.GetOverdueUnapprovedRepairsAsync(48);
            OverdueUnapprovedRepairs.Clear();
            if (res.IsSuccess && res.Value is not null)
            {
                foreach (var r in res.Value)
                    OverdueUnapprovedRepairs.Add(r);
            }
            IsOverdueUnapprovedOpen = true;
            OnPropertyChanged(nameof(HasOverdueUnapprovedRepairs));
        }

        [RelayCommand]
        private void SendApprovalReminderWhatsApp(OverdueUnapprovedRepairDto? repair)
        {
            if (repair is null) return;
            var quickMsg = App.ServiceProvider?.GetService<IQuickMessageTemplateService>();
            if (quickMsg is null) return;

            var msg = $"Merhaba {repair.CustomerName}, #{repair.ServiceJobId} ({repair.Title}) numaralı servis kaydınız {repair.WaitingHours} saattir onayınızı beklemektedir. Bilginize sunarız.";
            var url = quickMsg.BuildWhatsAppUrl(repair.CustomerPhone, msg);
            if (!string.IsNullOrWhiteSpace(url))
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}
