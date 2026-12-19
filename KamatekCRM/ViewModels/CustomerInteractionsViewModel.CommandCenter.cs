using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.Events;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.ViewModels
{
    public sealed record StudioChipOption<T>(T Value, string Label);

    public sealed record QuickRequestTemplate(
        string Title,
        InteractionRequestType RequestType,
        InteractionPriority Priority,
        string DefaultSubject,
        string DefaultSummary);

    public partial class CustomerInteractionsViewModel
    {
        private CancellationTokenSource? _composerLookupCts;
        private CancellationTokenSource? _smartQueueSearchCts;

        // ======================== DUAL-MODE STATE (DEFAULT = COMPOSER) ========================

        private bool _isComposerMode = true;
        public bool IsComposerMode
        {
            get => _isComposerMode;
            set
            {
                if (SetProperty(ref _isComposerMode, value))
                {
                    OnPropertyChanged(nameof(ShowSelectedInteractionWorkspace));
                }
            }
        }

        public bool ShowSelectedInteractionWorkspace => !IsComposerMode && HasSelectedInteraction;

        // ======================== SMART PRIORITY QUEUE ========================

        public ObservableCollection<SmartQueueItemDto> SmartQueueItems { get; } = new();

        private string _activeSmartQueueFilter = "Open";
        public string ActiveSmartQueueFilter
        {
            get => _activeSmartQueueFilter;
            set
            {
                if (SetProperty(ref _activeSmartQueueFilter, string.IsNullOrWhiteSpace(value) ? "Open" : value))
                {
                    _smartQueuePage = 1;
                    LoadSmartPriorityQueueAsync(CancellationToken.None).SafeFireAndForget("CustomerInteractionsViewModel.LoadSmartPriorityQueueAsync");
                }
            }
        }

        private string _smartQueueSearchText = string.Empty;
        public string SmartQueueSearchText
        {
            get => _smartQueueSearchText;
            set
            {
                if (SetProperty(ref _smartQueueSearchText, value))
                    TriggerSmartQueueSearchDebounce();
            }
        }

        private int _smartQueuePage = 1;
        private int _smartQueueTotalPages = 1;
        private int _smartQueueTotalCount;

        private int _sqOpenCount;
        public int SqOpenCount { get => _sqOpenCount; private set => SetProperty(ref _sqOpenCount, value); }

        private int _sqOverdueCount;
        public int SqOverdueCount { get => _sqOverdueCount; private set => SetProperty(ref _sqOverdueCount, value); }

        private int _sqDueTodayCount;
        public int SqDueTodayCount { get => _sqDueTodayCount; private set => SetProperty(ref _sqDueTodayCount, value); }

        private int _sqUnassignedCount;
        public int SqUnassignedCount { get => _sqUnassignedCount; private set => SetProperty(ref _sqUnassignedCount, value); }

        private int _sqMineCount;
        public int SqMineCount { get => _sqMineCount; private set => SetProperty(ref _sqMineCount, value); }

        private int _sqClosedCount;
        public int SqClosedCount { get => _sqClosedCount; private set => SetProperty(ref _sqClosedCount, value); }

        public string SmartQueuePageDisplay => $"Sayfa {_smartQueuePage}/{_smartQueueTotalPages} ({_smartQueueTotalCount})";

        // ======================== SMART COMPOSER STUDIO ========================

        public ObservableCollection<StudioChipOption<InteractionChannel>> ComposerChannelChips { get; } = new()
        {
            new(InteractionChannel.Phone, "Telefon"),
            new(InteractionChannel.WhatsApp, "WhatsApp"),
            new(InteractionChannel.Email, "E-posta"),
            new(InteractionChannel.InPerson, "Mağaza"),
            new(InteractionChannel.Web, "Web")
        };

        public ObservableCollection<StudioChipOption<InteractionRequestType>> ComposerTypeChips { get; } = new()
        {
            new(InteractionRequestType.PriceQuote, "Fiyat Teklifi"),
            new(InteractionRequestType.Discovery, "Proje Keşif"),
            new(InteractionRequestType.TechnicalSupport, "Tamir / Destek"),
            new(InteractionRequestType.ServiceStatus, "Servis Durumu"),
            new(InteractionRequestType.Complaint, "Şikayet"),
            new(InteractionRequestType.CallBack, "Geri Arama")
        };

        public ObservableCollection<StudioChipOption<InteractionPriority>> ComposerPriorityChips { get; } = new()
        {
            new(InteractionPriority.Critical, "Kritik"),
            new(InteractionPriority.High, "Acil"),
            new(InteractionPriority.Normal, "Normal"),
            new(InteractionPriority.Low, "Düşük")
        };

        public ObservableCollection<QuickRequestTemplate> QuickRequestTemplates { get; } = new()
        {
            new("Cihaz Arıza Kaydı", InteractionRequestType.TechnicalSupport, InteractionPriority.High, "Cihaz arıza bildirimi", "Müşteri cihazında arıza bildirdi, teknik inceleme talep ediyor."),
            new("Fiyat / Teklif İstiyor", InteractionRequestType.PriceQuote, InteractionPriority.Normal, "Fiyat teklifi talebi", "Ürün/hizmet için güncel fiyat teklifi talep edildi."),
            new("Keşif Randevusu", InteractionRequestType.Discovery, InteractionPriority.Normal, "Yerinde keşif talebi", "Proje alanı için ücretsiz keşif randevusu isteniyor."),
            new("Geri Arama Bekliyor", InteractionRequestType.CallBack, InteractionPriority.High, "Acil geri arama talebi", "Müşteri yetkili kişi tarafından geri aranmayı bekliyor.")
        };

        public ObservableCollection<string> CallbackPresetChips { get; } = new()
        {
            "+1 Saat", "Bugün 17:00", "Yarın 10:00", "+3 Gün", "Temizle"
        };

        private bool _isComposerBusy;
        public bool IsComposerBusy
        {
            get => _isComposerBusy;
            set
            {
                if (SetProperty(ref _isComposerBusy, value))
                    SaveComposerRequestCommand.NotifyCanExecuteChanged();
            }
        }

        private string _composerPhone = string.Empty;
        public string ComposerPhone
        {
            get => _composerPhone;
            set
            {
                if (SetProperty(ref _composerPhone, value))
                {
                    TriggerComposerCallerLookup();
                    SaveComposerRequestCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private string _composerCallerName = string.Empty;
        public string ComposerCallerName
        {
            get => _composerCallerName;
            set
            {
                if (SetProperty(ref _composerCallerName, value))
                    SaveComposerRequestCommand.NotifyCanExecuteChanged();
            }
        }

        private int? _composerCustomerId;
        private string _composerCustomerName = string.Empty;

        private string _composerCallerContextBadge = "Telefon yazarak kayıtlı müşteriyi anında tanıyın";
        public string ComposerCallerContextBadge
        {
            get => _composerCallerContextBadge;
            private set => SetProperty(ref _composerCallerContextBadge, value);
        }

        private bool _isComposerKnownCustomer;
        public bool IsComposerKnownCustomer
        {
            get => _isComposerKnownCustomer;
            private set => SetProperty(ref _isComposerKnownCustomer, value);
        }

        private InteractionChannel _composerChannel = InteractionChannel.Phone;
        public InteractionChannel ComposerChannel
        {
            get => _composerChannel;
            set
            {
                if (SetProperty(ref _composerChannel, value))
                    OnPropertyChanged(nameof(ComposerChannelDisplay));
            }
        }

        public string ComposerChannelDisplay => ComposerChannelChips.FirstOrDefault(c => c.Value == ComposerChannel)?.Label ?? ComposerChannel.ToString();

        private InteractionRequestType _composerRequestType = InteractionRequestType.PriceQuote;
        public InteractionRequestType ComposerRequestType
        {
            get => _composerRequestType;
            set
            {
                if (SetProperty(ref _composerRequestType, value))
                    OnPropertyChanged(nameof(ComposerRequestTypeDisplay));
            }
        }

        public string ComposerRequestTypeDisplay => ComposerTypeChips.FirstOrDefault(c => c.Value == ComposerRequestType)?.Label ?? ComposerRequestType.ToString();

        private InteractionPriority _composerPriority = InteractionPriority.Normal;
        public InteractionPriority ComposerPriority
        {
            get => _composerPriority;
            set
            {
                if (SetProperty(ref _composerPriority, value))
                    OnPropertyChanged(nameof(ComposerPriorityDisplay));
            }
        }

        public string ComposerPriorityDisplay => ComposerPriorityChips.FirstOrDefault(c => c.Value == ComposerPriority)?.Label ?? ComposerPriority.ToString();

        private string _composerSubject = string.Empty;
        public string ComposerSubject
        {
            get => _composerSubject;
            set
            {
                if (SetProperty(ref _composerSubject, value))
                    SaveComposerRequestCommand.NotifyCanExecuteChanged();
            }
        }

        private string _composerSummary = string.Empty;
        public string ComposerSummary
        {
            get => _composerSummary;
            set => SetProperty(ref _composerSummary, value);
        }

        private string _composerNotes = string.Empty;
        public string ComposerNotes
        {
            get => _composerNotes;
            set => SetProperty(ref _composerNotes, value);
        }

        private DateTime? _composerFollowUpUtc;
        public string ComposerFollowUpDisplay => _composerFollowUpUtc.HasValue
            ? $"Geri Arama: {_composerFollowUpUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm}"
            : "Geri arama planlanmadı";

        private async Task InitializeCommandCenterAsync()
        {
            await LoadSmartPriorityQueueAsync(CancellationToken.None);
        }

        private void TriggerSmartQueueSearchDebounce()
        {
            _smartQueueSearchCts?.Cancel();
            _smartQueueSearchCts?.Dispose();
            var cts = new CancellationTokenSource();
            _smartQueueSearchCts = cts;
            _smartQueuePage = 1;
            DebouncedSmartQueueLoadAsync(cts.Token).SafeFireAndForget("CustomerInteractionsViewModel.DebouncedSmartQueueLoadAsync");
        }

        private async Task DebouncedSmartQueueLoadAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(250, ct);
                await LoadSmartPriorityQueueAsync(ct);
            }
            catch (OperationCanceledException)
            {
                // Yeni tuş vuruşunda iptal edildi.
            }
        }

        public async Task LoadSmartPriorityQueueAsync(CancellationToken ct)
        {
            try
            {
                var res = await _readService.GetSmartPriorityQueueAsync(
                    ActiveSmartQueueFilter,
                    SmartQueueSearchText,
                    _authService.CurrentUser?.Id,
                    _smartQueuePage,
                    40,
                    ct);

                if (ct.IsCancellationRequested || !res.IsSuccess || res.Value is null)
                    return;

                var page = res.Value;
                _smartQueueTotalCount = page.TotalCount;
                _smartQueueTotalPages = Math.Max(1, (int)Math.Ceiling(page.TotalCount / (double)page.PageSize));
                _smartQueuePage = Math.Clamp(page.Page, 1, _smartQueueTotalPages);

                SqOpenCount = page.Badges.TotalOpen;
                SqOverdueCount = page.Badges.OverdueCount;
                SqDueTodayCount = page.Badges.DueTodayCount;
                SqUnassignedCount = page.Badges.UnassignedCount;
                SqMineCount = page.Badges.MineCount;
                SqClosedCount = page.Badges.ClosedCount;

                SmartQueueItems.Clear();
                foreach (var item in page.Items)
                    SmartQueueItems.Add(item);

                OnPropertyChanged(nameof(SmartQueuePageDisplay));
            }
            catch (OperationCanceledException)
            {
                // İptal edildi.
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Akıllı talep kuyruğu yüklenemedi.");
            }
        }

        private void TriggerComposerCallerLookup()
        {
            _composerLookupCts?.Cancel();
            _composerLookupCts?.Dispose();

            var term = ComposerPhone?.Trim();
            if (string.IsNullOrWhiteSpace(term) || term.Length < 4)
            {
                _composerCustomerId = null;
                _composerCustomerName = string.Empty;
                IsComposerKnownCustomer = false;
                ComposerCallerContextBadge = "Telefon yazarak kayıtlı müşteriyi anında tanıyın";
                return;
            }

            var cts = new CancellationTokenSource();
            _composerLookupCts = cts;
            LookupComposerCallerCoreAsync(term, cts.Token).SafeFireAndForget("CustomerInteractionsViewModel.LookupComposerCaller");
        }

        private async Task LookupComposerCallerCoreAsync(string term, CancellationToken ct)
        {
            try
            {
                await Task.Delay(250, ct);
                var res = await _readService.LookupCallerContextAsync(term, ct);
                if (ct.IsCancellationRequested)
                    return;

                if (res.IsSuccess && res.Value is { IsRegisteredCustomer: true } ctx)
                {
                    var matchedName = ctx.CustomerName ?? string.Empty;
                    _composerCustomerId = ctx.CustomerId;
                    _composerCustomerName = matchedName;
                    IsComposerKnownCustomer = true;
                    if (string.IsNullOrWhiteSpace(ComposerCallerName))
                        ComposerCallerName = matchedName;

                    ComposerCallerContextBadge = $"Kayıtlı Müşteri: {matchedName} | Aktif İş: {ctx.OpenServiceJobsCount} | Açık Teklif: {ctx.PendingQuotesCount}";
                }
                else
                {
                    _composerCustomerId = null;
                    _composerCustomerName = string.Empty;
                    IsComposerKnownCustomer = false;
                    ComposerCallerContextBadge = "Yeni Aday (Lead) — kayıtlı müşteri bulunamadı";
                }
            }
            catch (OperationCanceledException)
            {
                // İptal edildi.
            }
        }

        // ======================== COMMAND CENTER COMMANDS ========================

        [RelayCommand]
        private void OpenComposerMode()
        {
            IsComposerMode = true;
        }

        [RelayCommand]
        private void SelectSmartQueueFilter(string? filter)
        {
            ActiveSmartQueueFilter = string.IsNullOrWhiteSpace(filter) ? "Open" : filter;
        }

        [RelayCommand]
        private async Task SelectSmartQueueItemAsync(SmartQueueItemDto? item)
        {
            if (item is null) return;
            var res = await _readService.GetByIdAsync(item.Id);
            if (res.IsSuccess && res.Value is not null)
            {
                SelectedInteraction = res.Value;
                IsComposerMode = false;
                OnPropertyChanged(nameof(ShowSelectedInteractionWorkspace));
            }
        }

        [RelayCommand]
        private void SelectComposerChannel(StudioChipOption<InteractionChannel>? opt)
        {
            if (opt is not null) ComposerChannel = opt.Value;
        }

        [RelayCommand]
        private void SelectComposerType(StudioChipOption<InteractionRequestType>? opt)
        {
            if (opt is not null) ComposerRequestType = opt.Value;
        }

        [RelayCommand]
        private void SelectComposerPriority(StudioChipOption<InteractionPriority>? opt)
        {
            if (opt is not null) ComposerPriority = opt.Value;
        }

        [RelayCommand]
        private void ApplyQuickRequestTemplate(QuickRequestTemplate? tpl)
        {
            if (tpl is null) return;
            ComposerRequestType = tpl.RequestType;
            ComposerPriority = tpl.Priority;
            if (string.IsNullOrWhiteSpace(ComposerSubject))
                ComposerSubject = tpl.DefaultSubject;
            if (string.IsNullOrWhiteSpace(ComposerSummary))
                ComposerSummary = tpl.DefaultSummary;
        }

        [RelayCommand]
        private void ApplyCallbackPreset(string? preset)
        {
            var localNow = DateTime.UtcNow.ToLocalTime();
            _composerFollowUpUtc = preset switch
            {
                "+1 Saat" => DateTime.UtcNow.AddHours(1),
                "Bugün 17:00" => new DateTime(localNow.Year, localNow.Month, localNow.Day, 17, 0, 0, DateTimeKind.Local).ToUniversalTime(),
                "Yarın 10:00" => new DateTime(localNow.Year, localNow.Month, localNow.Day, 10, 0, 0, DateTimeKind.Local).AddDays(1).ToUniversalTime(),
                "+3 Gün" => DateTime.UtcNow.AddDays(3),
                _ => null
            };
            OnPropertyChanged(nameof(ComposerFollowUpDisplay));
        }

        private bool CanSaveComposerRequest() =>
            !IsComposerBusy &&
            !string.IsNullOrWhiteSpace(ComposerCallerName) &&
            !string.IsNullOrWhiteSpace(ComposerPhone) &&
            !string.IsNullOrWhiteSpace(ComposerSubject);

        [RelayCommand(CanExecute = nameof(CanSaveComposerRequest))]
        private async Task SaveComposerRequestAsync()
        {
            IsComposerBusy = true;
            try
            {
                var dto = new CreateCustomerInteractionDto
                {
                    IdempotencyKey = Guid.NewGuid(),
                    CustomerId = _composerCustomerId,
                    CustomerName = string.IsNullOrWhiteSpace(_composerCustomerName) ? ComposerCallerName.Trim() : _composerCustomerName,
                    CallerName = ComposerCallerName.Trim(),
                    CallerPhone = ComposerPhone.Trim(),
                    Channel = ComposerChannel,
                    RequestType = ComposerRequestType,
                    Priority = ComposerPriority,
                    Subject = ComposerSubject.Trim(),
                    Summary = string.IsNullOrWhiteSpace(ComposerSummary) ? ComposerSubject.Trim() : ComposerSummary.Trim(),
                    DetailedNotes = string.IsNullOrWhiteSpace(ComposerNotes) ? null : ComposerNotes.Trim(),
                    RequiresFollowUp = _composerFollowUpUtc.HasValue,
                    FollowUpDate = _composerFollowUpUtc,
                    Direction = InteractionDirection.InboundRequest,
                    BallInCourt = BallInCourtStatus.Us
                };

                var res = await _commandService.CreateAsync(dto);
                if (!res.IsSuccess || res.Value is null)
                {
                    _toastService.ShowError("Kayıt Hatası", string.IsNullOrWhiteSpace(res.Error) ? "Talep kaydedilemedi." : res.Error);
                    return;
                }

                _toastService.ShowSuccess("Talep Oluşturuldu", $"{res.Value.InteractionNumber} — {res.Value.Subject}");

                // Stüdyo formunu temizle
                ComposerPhone = string.Empty;
                ComposerCallerName = string.Empty;
                ComposerSubject = string.Empty;
                ComposerSummary = string.Empty;
                ComposerNotes = string.Empty;
                _composerFollowUpUtc = null;
                OnPropertyChanged(nameof(ComposerFollowUpDisplay));

                EventAggregator.Instance.Publish(new CustomerInteractionChangedEvent(
                    res.Value.Id,
                    res.Value.InteractionNumber,
                    res.Value.CustomerId,
                    InteractionChangeType.Created));

                await LoadSmartPriorityQueueAsync(CancellationToken.None);
            }
            finally
            {
                IsComposerBusy = false;
            }
        }
    }
}
