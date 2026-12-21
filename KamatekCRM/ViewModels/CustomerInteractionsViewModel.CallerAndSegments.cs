using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su4b-u09-interactions-caller-segments-vm
    public partial class CustomerInteractionsViewModel
    {
        public ObservableCollection<SegmentedDraftRowDto> SegmentedDrafts { get; } = new();

        [ObservableProperty] private string _callerSearchPhone = string.Empty;
        [ObservableProperty] private CallerCardDto? _activeCallerCard;
        [ObservableProperty] private bool _isSegmentPanelOpen;
        [ObservableProperty] private string? _callerAndSegmentStatus;

        public bool HasActiveCallerCard => ActiveCallerCard is not null;
        public bool HasSegmentedDrafts => SegmentedDrafts.Count > 0;

        partial void OnActiveCallerCardChanged(CallerCardDto? value)
            => OnPropertyChanged(nameof(HasActiveCallerCard));

        [RelayCommand]
        private async Task LookupCallerFromInputAsync()
        {
            var svc = App.ServiceProvider?.GetService<ICallerCardLookupService>();
            if (svc is null) return;

            var res = await svc.LookupByPhoneAsync(CallerSearchPhone);
            if (!res.IsSuccess)
            {
                CallerAndSegmentStatus = res.Error;
                return;
            }

            ActiveCallerCard = res.Value;
            CallerAndSegmentStatus = res.Value is null
                ? "Bu numaraya ait müşteri bulunamadı."
                : $"{res.Value.FullName} — Bakiye: {res.Value.OpenReceivableBalance:N2} ₺";
        }

        [RelayCommand]
        private async Task LookupCallerFromClipboardAsync()
        {
            try
            {
                var text = Clipboard.ContainsText() ? Clipboard.GetText() : string.Empty;
                if (string.IsNullOrWhiteSpace(text))
                {
                    _toastService.ShowWarning("Panoda telefon numarası bulunamadı.");
                    return;
                }

                CallerSearchPhone = text.Trim();
                await LookupCallerFromInputAsync();
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Pano okunamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task ToggleCallerDoNotContactAsync()
        {
            if (ActiveCallerCard is null) return;
            var svc = App.ServiceProvider?.GetService<ICallerCardLookupService>();
            if (svc is null) return;

            var target = !ActiveCallerCard.DoNotContact;
            var res = await svc.SetCustomerDoNotContactAsync(ActiveCallerCard.CustomerId, target, Environment.UserName);
            if (res.IsSuccess)
            {
                ActiveCallerCard = ActiveCallerCard with { DoNotContact = target };
                _toastService.ShowInfo(target ? "İletişim izni kapatıldı (DoNotContact)." : "İletişim izni yeniden açıldı.");
            }
        }

        [RelayCommand]
        private void OpenActiveCallerCustomer()
        {
            if (ActiveCallerCard is null) return;
            var launcher = App.ServiceProvider?.GetService<IWorkspaceTabLauncher>();
            launcher?.OpenCustomerDetailTab(ActiveCallerCard.CustomerId);
        }

        [RelayCommand]
        private async Task LoadSegmentWarrantyAsync() => await LoadSegmentCoreAsync(DraftSegmentType.ExpiringWarranty, "Garanti (30g)");

        [RelayCommand]
        private async Task LoadSegmentDormantAsync() => await LoadSegmentCoreAsync(DraftSegmentType.Dormant60d, "Pasif (60g)");

        [RelayCommand]
        private async Task LoadSegmentOpenQuoteAsync() => await LoadSegmentCoreAsync(DraftSegmentType.OpenQuote, "Açık Teklif");

        private async Task LoadSegmentCoreAsync(DraftSegmentType segment, string label)
        {
            var svc = App.ServiceProvider?.GetService<ICallerCardLookupService>();
            if (svc is null) return;

            var res = await svc.GetSegmentedDraftQueueAsync(segment, 50);
            SegmentedDrafts.Clear();
            if (res.IsSuccess && res.Value is not null)
            {
                foreach (var r in res.Value)
                    SegmentedDrafts.Add(r);
            }
            IsSegmentPanelOpen = true;
            OnPropertyChanged(nameof(HasSegmentedDrafts));
            CallerAndSegmentStatus = $"{label}: {SegmentedDrafts.Count} uygun müşteri (DoNotContact hariç).";
        }

        [RelayCommand]
        private void OpenSegmentWhatsApp(SegmentedDraftRowDto? row)
        {
            if (row is null) return;
            try
            {
                if (row.UsedClipboardFallback)
                {
                    Clipboard.SetText(row.DraftMessage);
                    _toastService.ShowInfo("Mesaj uzun olduğu için panoya kopyalandı; WhatsApp'ta yapıştırın.");
                }
                Process.Start(new ProcessStartInfo(row.WhatsAppUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"WhatsApp açılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task OptOutSegmentCustomerAsync(SegmentedDraftRowDto? row)
        {
            if (row is null) return;
            var svc = App.ServiceProvider?.GetService<ICallerCardLookupService>();
            if (svc is null) return;

            var res = await svc.SetCustomerDoNotContactAsync(row.CustomerId, true, Environment.UserName);
            if (res.IsSuccess)
            {
                SegmentedDrafts.Remove(row);
                OnPropertyChanged(nameof(HasSegmentedDrafts));
                _toastService.ShowInfo($"{row.CustomerName} iletişim listesinden çıkarıldı.");
            }
        }
    }
}
