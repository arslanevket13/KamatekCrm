using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Shared.Enums;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace KamatekCrm.ViewModels
{
    public partial class CustomerInteractionsViewModel
    {
        private bool _isLeftRailCollapsed;
        public bool IsLeftRailCollapsed
        {
            get => _isLeftRailCollapsed;
            set
            {
                if (SetProperty(ref _isLeftRailCollapsed, value))
                {
                    OnPropertyChanged(nameof(LeftRailColumnWidth));
                    OnPropertyChanged(nameof(LeftRailToggleTooltip));
                }
            }
        }

        public GridLength LeftRailColumnWidth => IsLeftRailCollapsed ? new GridLength(0) : new GridLength(220);
        public string LeftRailToggleTooltip => IsLeftRailCollapsed ? "Kuyruk panelini aç" : "Kuyruk panelini daralt";

        [RelayCommand]
        private void ToggleLeftRail() => IsLeftRailCollapsed = !IsLeftRailCollapsed;

        // 32px Yüksek Sinyal Durum Şeridi + 6 Segmentli İlerleme
        public int BlockedCasesCount => CountBlocked;
        public int TodayAppointmentsCount => CountToday;
        public int PendingApprovalCount => CountBallInCourtCustomer;

        public string QueueHealthProgressSegments
        {
            get
            {
                int total = Math.Max(1, CountAll);
                int completed = Math.Clamp(CountCompleted, 0, total);
                int filled = Math.Clamp((int)Math.Round((completed / (double)total) * 6.0), 0, 6);
                return new string('█', filled) + new string('░', 6 - filled);
            }
        }

        // Daraltılabilir 90 Günlük Müşteri Hafızası & Açık Bakiye Yan Paneli
        private bool _isCustomerMemoryOpen;
        public bool IsCustomerMemoryOpen
        {
            get => _isCustomerMemoryOpen;
            set => SetProperty(ref _isCustomerMemoryOpen, value);
        }

        private decimal _customerOpenBalance;
        public decimal CustomerOpenBalance
        {
            get => _customerOpenBalance;
            private set => SetProperty(ref _customerOpenBalance, value);
        }

        private int _customer90DayInteractionCount;
        public int Customer90DayInteractionCount
        {
            get => _customer90DayInteractionCount;
            private set => SetProperty(ref _customer90DayInteractionCount, value);
        }

        private int _customerOpenJobsCount;
        public int CustomerOpenJobsCount
        {
            get => _customerOpenJobsCount;
            private set => SetProperty(ref _customerOpenJobsCount, value);
        }

        private string _customerMemoryStatusText = "Müşteri hafızası hazır.";
        public string CustomerMemoryStatusText
        {
            get => _customerMemoryStatusText;
            private set => SetProperty(ref _customerMemoryStatusText, value);
        }

        [RelayCommand]
        private void ToggleCustomerMemory()
        {
            IsCustomerMemoryOpen = !IsCustomerMemoryOpen;
            if (IsCustomerMemoryOpen && SelectedInteraction is not null)
            {
                RefreshCustomerMemoryAsync(SelectedInteraction).SafeFireAndForget("CustomerInteractions.RefreshCustomerMemory");
            }
        }

        public async Task RefreshCustomerMemoryAsync(CustomerInteractionDto? item)
        {
            CustomerOpenBalance = 0m;
            Customer90DayInteractionCount = 0;
            CustomerOpenJobsCount = 0;
            CustomerMemoryStatusText = "Müşteri seçilmedi.";

            if (item is null) return;

            try
            {
                var ninetyDaysAgoUtc = DateTime.UtcNow.AddDays(-90);
                if (item.CustomerId.HasValue && item.CustomerId.Value > 0)
                {
                    var historyRes = await _readService.FilterAsync(new CustomerInteractionFilterDto
                    {
                        CustomerId = item.CustomerId.Value,
                        StartDate = ninetyDaysAgoUtc,
                        PageNumber = 1,
                        PageSize = 50
                    });
                    if (historyRes.IsSuccess && historyRes.Value is not null)
                    {
                        Customer90DayInteractionCount = historyRes.Value.TotalCount;
                    }
                }

                var phoneSearch = !string.IsNullOrWhiteSpace(item.CallerPhone) && item.CallerPhone != "-"
                    ? item.CallerPhone
                    : item.CustomerName;
                if (!string.IsNullOrWhiteSpace(phoneSearch))
                {
                    var ctxRes = await _readService.LookupCallerContextAsync(phoneSearch);
                    if (ctxRes.IsSuccess && ctxRes.Value is not null)
                    {
                        CustomerOpenJobsCount = ctxRes.Value.OpenServiceJobsCount;
                        CustomerOpenBalance = ctxRes.Value.CurrentBalance;
                    }
                }

                CustomerMemoryStatusText = $"Son 90 günde {Customer90DayInteractionCount} görüşme • {CustomerOpenJobsCount} açık iş emri";
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "90 günlük müşteri hafızası yüklenemedi (InteractionId={Id})", item.Id);
                CustomerMemoryStatusText = "Müşteri hafızası alınamadı.";
            }
        }

        // Slash Şablonları (/kesif, /teklif, /randevu)
        [RelayCommand]
        private void InsertSlashTemplate(string? templateKey)
        {
            var snippet = (templateKey ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "/kesif" => "[KEŞİF TALEBİ] Adres teyit edildi. Saha keşfi için uygun gün/saat: __.__.____ __:__ • Gerekli cihaz/keşif notu: ",
                "/teklif" => "[TEKLİF ÖZETİ] Müşteriye revize fiyat teklifi iletildi. Toplam tutar: ___ ₺ + KDV • Geçerlilik: 15 gün • Onay takibi: ",
                "/randevu" => "[RANDEVU ONAYI] Teknik ekip ziyaret randevusu planlandı. Tarih/Saat: __.__.____ __:__ • İrtibat: ",
                _ => string.Empty
            };

            if (string.IsNullOrEmpty(snippet)) return;

            NewThreadNoteContent = string.IsNullOrWhiteSpace(NewThreadNoteContent)
                ? snippet
                : $"{NewThreadNoteContent.TrimEnd()}\n{snippet}";
        }

        // 1-Tık Omnichannel Aksiyonları
        private bool CanRunSelectedCaseAction() => SelectedInteraction is not null;

        [RelayCommand(CanExecute = nameof(CanRunSelectedCaseAction))]
        private async Task MarkAsBlockedAsync()
        {
            if (SelectedInteraction is null) return;
            try
            {
                var res = await _commandService.AddThreadEntryAsync(SelectedInteraction.Id, new AddThreadEntryDto
                {
                    EntryType = ThreadEntryType.Handoff,
                    Content = "[BLOKAJ] Vaka blokeli duruma alındı — yönetici/tedarikçi müdahalesi bekleniyor.",
                    NewBallInCourt = BallInCourtStatus.Manager
                });
                if (res.IsSuccess)
                {
                    var updated = await _readService.GetByIdAsync(SelectedInteraction.Id);
                    if (updated.IsSuccess && updated.Value is not null)
                    {
                        SelectedInteraction = updated.Value;
                    }
                    PublishInteractionChanged(SelectedInteraction, Events.InteractionChangeType.Updated);
                    await LoadInteractionsAsync();
                    _toastService.ShowWarning("Vaka blokeli olarak kaydedildi.", "Blokaj İşaretlendi");
                }
                else
                {
                    _toastService.ShowError(res.Error ?? "Blokaj işaretlenemedi.");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Blokaj işaretleme sırasında hata oluştu (InteractionId={Id})", SelectedInteraction.Id);
                _toastService.ShowError("Blokaj işaretlenemedi.");
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunSelectedCaseAction))]
        private void LinkToExistingJob()
        {
            if (SelectedInteraction is null) return;
            _toastService.ShowInfo($"'{SelectedInteraction.InteractionNumber}' vakası için mevcut iş emri bağlama modülü açılıyor.");
            ConvertToServiceJobCommand.Execute(null);
        }

        [RelayCommand(CanExecute = nameof(CanRunSelectedCaseAction))]
        private async Task QuickSetReminderAsync()
        {
            if (SelectedInteraction is null) return;
            await QuickSnoozeCommand.ExecuteAsync("+2s");
        }
    }
}
