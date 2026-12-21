using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Suppliers;
using KamatekCrm.Helpers;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Tedarikçi 360 (S360-2B) — birleşik zaman çizelgesi, görüşme kaydı,
    /// kategorize evrak kasası, otomatik hatırlatıcılar ve 360 PDF özet.
    /// </summary>
    // @anchor: suppliers-vm-profile360-s360-2b
    public partial class SuppliersViewModel
    {
        private CancellationTokenSource? _profile360Cts;
        private SupplierScorecard360Dto? _profileScorecard;
        private string _timelineTypeFilter = "All";
        private string _timelineSearch = string.Empty;
        private string _docCategoryFilter = "All";
        private int _profileSubTabIndex;

        private bool _isInteractionDrawerOpen;
        private bool _isReminderDrawerOpen;
        private bool _isCategorizedDocDrawerOpen;

        // Görüşme formu
        private string _interactionChannel = "Phone";
        private string _interactionDirection = "Outbound";
        private string _interactionOutcome = "Info";
        private string _interactionSubject = string.Empty;
        private string _interactionSummary = string.Empty;
        private DateTime? _interactionPromisedDateLocal;
        private bool _interactionAutoCreateReminder = true;

        // Hatırlatıcı formu
        private string _reminderType = "CallBack";
        private string _reminderTitle = string.Empty;
        private string _reminderPriority = "Normal";
        private DateTime _reminderDueLocal = DateTime.UtcNow.ToLocalTime().Date.AddDays(1).AddHours(10);
        private string _reminderNotes = string.Empty;

        // Evrak formu
        private string _uploadDocCategory = "Waybill";
        private string _uploadDocNumber = string.Empty;

        public ObservableCollection<SupplierTimelineItemDto> UnifiedTimeline { get; } = new();
        public ObservableCollection<SupplierInteractionDto> SupplierInteractionsList { get; } = new();
        public ObservableCollection<SupplierCategorizedDocumentDto> CategorizedDocuments { get; } = new();
        public ObservableCollection<SupplierReminderDto> SupplierRemindersList { get; } = new();

        public SupplierScorecard360Dto? ProfileScorecard
        {
            get => _profileScorecard;
            private set
            {
                if (SetProperty(ref _profileScorecard, value))
                {
                    OnPropertyChanged(nameof(ScorecardScoreText));
                    OnPropertyChanged(nameof(ScorecardDeliveryText));
                    OnPropertyChanged(nameof(ScorecardOpenRmaText));
                    OnPropertyChanged(nameof(ScorecardOpenBalanceText));
                }
            }
        }

        public string ScorecardScoreText => ProfileScorecard is null ? "-" : $"{ProfileScorecard.ScoreOutOf100}/100";
        public string ScorecardDeliveryText => ProfileScorecard?.OnTimeDeliveryPercent.HasValue == true
            ? $"%{ProfileScorecard.OnTimeDeliveryPercent:N1}"
            : "-";
        public string ScorecardOpenRmaText => ProfileScorecard is null ? "0" : $"{ProfileScorecard.OpenRmaCount}";
        public string ScorecardOpenBalanceText => ProfileScorecard is null ? "0,00 ₺" : $"{ProfileScorecard.OpenBalance:N2} ₺";

        public int ProfileSubTabIndex
        {
            get => _profileSubTabIndex;
            set
            {
                if (SetProperty(ref _profileSubTabIndex, value))
                {
                    OnPropertyChanged(nameof(IsTimelineSubTab));
                    OnPropertyChanged(nameof(IsInteractionsSubTab));
                    OnPropertyChanged(nameof(IsVaultSubTab));
                    OnPropertyChanged(nameof(IsRemindersSubTab));
                }
            }
        }

        public bool IsTimelineSubTab => ProfileSubTabIndex == 0;
        public bool IsInteractionsSubTab => ProfileSubTabIndex == 1;
        public bool IsVaultSubTab => ProfileSubTabIndex == 2;
        public bool IsRemindersSubTab => ProfileSubTabIndex == 3;

        public string TimelineTypeFilter
        {
            get => _timelineTypeFilter;
            set
            {
                if (SetProperty(ref _timelineTypeFilter, value))
                    RefreshTimelineOnlyAsync().SafeFireAndForget("SuppliersViewModel.RefreshTimeline");
            }
        }

        public string TimelineSearch
        {
            get => _timelineSearch;
            set => SetProperty(ref _timelineSearch, value);
        }

        public string DocCategoryFilter
        {
            get => _docCategoryFilter;
            set
            {
                if (SetProperty(ref _docCategoryFilter, value))
                    RefreshDocumentsOnlyAsync().SafeFireAndForget("SuppliersViewModel.RefreshDocs");
            }
        }

        public bool IsInteractionDrawerOpen
        {
            get => _isInteractionDrawerOpen;
            set { if (SetProperty(ref _isInteractionDrawerOpen, value)) OnPropertyChanged(nameof(HasAnyProfile360DrawerOpen)); }
        }

        public bool IsReminderDrawerOpen
        {
            get => _isReminderDrawerOpen;
            set { if (SetProperty(ref _isReminderDrawerOpen, value)) OnPropertyChanged(nameof(HasAnyProfile360DrawerOpen)); }
        }

        public bool IsCategorizedDocDrawerOpen
        {
            get => _isCategorizedDocDrawerOpen;
            set { if (SetProperty(ref _isCategorizedDocDrawerOpen, value)) OnPropertyChanged(nameof(HasAnyProfile360DrawerOpen)); }
        }

        public bool HasAnyProfile360DrawerOpen =>
            IsInteractionDrawerOpen || IsReminderDrawerOpen || IsCategorizedDocDrawerOpen;

        public string InteractionChannel { get => _interactionChannel; set => SetProperty(ref _interactionChannel, value); }
        public string InteractionDirection { get => _interactionDirection; set => SetProperty(ref _interactionDirection, value); }
        public string InteractionOutcome { get => _interactionOutcome; set => SetProperty(ref _interactionOutcome, value); }
        public string InteractionSubject { get => _interactionSubject; set => SetProperty(ref _interactionSubject, value); }
        public string InteractionSummary { get => _interactionSummary; set => SetProperty(ref _interactionSummary, value); }
        public DateTime? InteractionPromisedDateLocal { get => _interactionPromisedDateLocal; set => SetProperty(ref _interactionPromisedDateLocal, value); }
        public bool InteractionAutoCreateReminder { get => _interactionAutoCreateReminder; set => SetProperty(ref _interactionAutoCreateReminder, value); }

        public string ReminderType { get => _reminderType; set => SetProperty(ref _reminderType, value); }
        public string ReminderTitle { get => _reminderTitle; set => SetProperty(ref _reminderTitle, value); }
        public string ReminderPriority { get => _reminderPriority; set => SetProperty(ref _reminderPriority, value); }
        public DateTime ReminderDueLocal { get => _reminderDueLocal; set => SetProperty(ref _reminderDueLocal, value); }
        public string ReminderNotes { get => _reminderNotes; set => SetProperty(ref _reminderNotes, value); }

        public string UploadDocCategory { get => _uploadDocCategory; set => SetProperty(ref _uploadDocCategory, value); }
        public string UploadDocNumber { get => _uploadDocNumber; set => SetProperty(ref _uploadDocNumber, value); }

        private bool CanUseProfile360() =>
            !IsBusy && SelectedSupplier is { Id: > 0 } && _supplier360Service != null;

        [RelayCommand]
        private void SetProfileSubTab(string? tabKey)
        {
            ProfileSubTabIndex = tabKey?.Trim() switch
            {
                "Interactions" => 1,
                "Vault" => 2,
                "Reminders" => 3,
                _ => 0
            };
        }

        [RelayCommand]
        private void SetTimelineFilter(string? filter) =>
            TimelineTypeFilter = string.IsNullOrWhiteSpace(filter) ? "All" : filter.Trim();

        [RelayCommand]
        private void SetDocCategoryFilter(string? category) =>
            DocCategoryFilter = string.IsNullOrWhiteSpace(category) ? "All" : category.Trim();

        [RelayCommand]
        private void OpenInteractionDrawer()
        {
            CloseProfile360Drawers();
            InteractionSubject = string.Empty;
            InteractionSummary = string.Empty;
            InteractionPromisedDateLocal = null;
            InteractionAutoCreateReminder = true;
            IsInteractionDrawerOpen = true;
        }

        [RelayCommand]
        private void OpenReminderDrawer()
        {
            CloseProfile360Drawers();
            ReminderTitle = string.Empty;
            ReminderNotes = string.Empty;
            ReminderDueLocal = DateTime.UtcNow.ToLocalTime().Date.AddDays(1).AddHours(10);
            IsReminderDrawerOpen = true;
        }

        [RelayCommand]
        private void OpenCategorizedDocDrawer()
        {
            CloseProfile360Drawers();
            UploadDocNumber = string.Empty;
            IsCategorizedDocDrawerOpen = true;
        }

        [RelayCommand]
        private void CloseProfile360Drawers()
        {
            IsInteractionDrawerOpen = false;
            IsReminderDrawerOpen = false;
            IsCategorizedDocDrawerOpen = false;
        }

        [RelayCommand]
        private void SetPromisedQuickDate(string? preset)
        {
            var today = DateTime.UtcNow.ToLocalTime().Date;
            InteractionPromisedDateLocal = preset switch
            {
                "Tomorrow" => today.AddDays(1).AddHours(10),
                "Plus3" => today.AddDays(3).AddHours(10),
                "NextWeek" => today.AddDays(7).AddHours(10),
                _ => null
            };
        }

        [RelayCommand]
        private void SetReminderQuickDate(string? preset)
        {
            var today = DateTime.UtcNow.ToLocalTime().Date;
            ReminderDueLocal = preset switch
            {
                "Plus3" => today.AddDays(3).AddHours(10),
                "NextWeek" => today.AddDays(7).AddHours(10),
                _ => today.AddDays(1).AddHours(10)
            };
        }

        [RelayCommand(CanExecute = nameof(CanUseProfile360))]
        private async Task SearchTimelineAsync() => await RefreshTimelineOnlyAsync();

        [RelayCommand(CanExecute = nameof(CanUseProfile360))]
        private async Task SaveInteractionAsync()
        {
            if (SelectedSupplier is null || _supplier360Service is null) return;
            if (string.IsNullOrWhiteSpace(InteractionSubject))
            {
                _toastService?.ShowError("Eksik Bilgi", "Görüşme konusu zorunludur.");
                return;
            }

            IsBusy = true;
            try
            {
                DateTime? promisedUtc = InteractionPromisedDateLocal.HasValue
                    ? DateTime.SpecifyKind(InteractionPromisedDateLocal.Value, DateTimeKind.Local).ToUniversalTime()
                    : null;

                var req = new CreateSupplierInteractionRequest(
                    SelectedSupplier.Id,
                    null,
                    InteractionChannel,
                    InteractionDirection,
                    InteractionOutcome,
                    InteractionSubject.Trim(),
                    InteractionSummary.Trim(),
                    promisedUtc,
                    InteractionAutoCreateReminder,
                    ActorName: Environment.UserName);

                var res = await _supplier360Service.AddSupplierInteractionAsync(req);
                if (res.IsSuccess)
                {
                    CloseProfile360Drawers();
                    await LoadProfile360Async(SelectedSupplier);
                    _toastService?.ShowSuccess(
                        "Görüşme Kaydedildi",
                        promisedUtc.HasValue && InteractionAutoCreateReminder
                            ? "Söz verilen tarih için otomatik takip hatırlatıcısı oluşturuldu."
                            : "Görüşme zaman çizelgesine eklendi.");
                }
                else
                {
                    _toastService?.ShowError("Kayıt Hatası", res.Error ?? "Görüşme kaydedilemedi.");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanUseProfile360))]
        private async Task SaveReminderAsync()
        {
            if (SelectedSupplier is null || _supplier360Service is null) return;
            if (string.IsNullOrWhiteSpace(ReminderTitle))
            {
                _toastService?.ShowError("Eksik Bilgi", "Hatırlatıcı başlığı zorunludur.");
                return;
            }

            IsBusy = true;
            try
            {
                var dueUtc = DateTime.SpecifyKind(ReminderDueLocal, DateTimeKind.Local).ToUniversalTime();
                var res = await _supplier360Service.SaveSupplierReminderAsync(new SaveSupplierReminderRequest(
                    0, SelectedSupplier.Id, null, ReminderTitle.Trim(), ReminderType, dueUtc, ReminderPriority, ReminderNotes, Environment.UserName));

                if (res.IsSuccess)
                {
                    CloseProfile360Drawers();
                    await LoadProfile360Async(SelectedSupplier);
                    _toastService?.ShowSuccess("Hatırlatıcı Eklendi", ReminderTitle.Trim());
                }
                else
                {
                    _toastService?.ShowError("Hata", res.Error ?? "Hatırlatıcı kaydedilemedi.");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanUseProfile360))]
        private async Task CompleteReminderAsync(SupplierReminderDto? reminder)
        {
            if (reminder is null || _supplier360Service is null || SelectedSupplier is null) return;
            var res = await _supplier360Service.CompleteSupplierReminderAsync(reminder.Id, Environment.UserName);
            if (res.IsSuccess)
            {
                await LoadProfile360Async(SelectedSupplier);
                _toastService?.ShowSuccess("Tamamlandı", reminder.Title);
            }
        }

        [RelayCommand(CanExecute = nameof(CanUseProfile360))]
        private async Task SnoozeReminder1DayAsync(SupplierReminderDto? reminder) =>
            await SnoozeReminderByDaysAsync(reminder, 1);

        [RelayCommand(CanExecute = nameof(CanUseProfile360))]
        private async Task SnoozeReminder3DaysAsync(SupplierReminderDto? reminder) =>
            await SnoozeReminderByDaysAsync(reminder, 3);

        private async Task SnoozeReminderByDaysAsync(SupplierReminderDto? reminder, int days)
        {
            if (reminder is null || _supplier360Service is null || SelectedSupplier is null) return;
            var nextDueUtc = DateTime.UtcNow.AddDays(days);
            var res = await _supplier360Service.SnoozeSupplierReminderAsync(reminder.Id, nextDueUtc, Environment.UserName);
            if (res.IsSuccess)
            {
                await LoadProfile360Async(SelectedSupplier);
                _toastService?.ShowInfo("Ertelendi", $"{reminder.Title} (+{days} gün)");
            }
        }

        [RelayCommand(CanExecute = nameof(CanUseProfile360))]
        private async Task UploadCategorizedDocumentAsync()
        {
            if (SelectedSupplier is null || _supplier360Service is null) return;
            if (_dialogService is null)
            {
                _toastService?.ShowError("Dosya Seçilemedi", "Diyalog servisi kullanılamıyor.");
                return;
            }

            var path = await _dialogService.ShowOpenFileDialogAsync(
                "Tedarikçi Evrak / İrsaliye Seçin",
                "Tüm Belgeler (*.pdf;*.png;*.jpg;*.xlsx;*.csv)|*.pdf;*.png;*.jpg;*.xlsx;*.csv|Tüm Dosyalar (*.*)|*.*");

            if (string.IsNullOrWhiteSpace(path)) return;

            IsBusy = true;
            try
            {
                var res = await _supplier360Service.UploadCategorizedSupplierDocumentAsync(
                    SelectedSupplier.Id, path, UploadDocCategory, UploadDocNumber, actorName: Environment.UserName);
                if (res.IsSuccess)
                {
                    CloseProfile360Drawers();
                    await LoadProfile360Async(SelectedSupplier);
                    _toastService?.ShowSuccess("Evrak Eklendi", res.Value?.FileName ?? "Belge kaydedildi.");
                }
                else
                {
                    _toastService?.ShowError("Yükleme Hatası", res.Error ?? "Evrak yüklenemedi.");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanUseProfile360))]
        private async Task ExportSupplier360PdfAsync()
        {
            if (SelectedSupplier is null || _supplier360Service is null || _pdfService is null)
            {
                _toastService?.ShowError("PDF Hatası", "PDF servisi kullanılamıyor.");
                return;
            }

            IsBusy = true;
            try
            {
                var sc = ProfileScorecard ?? (await _supplier360Service.GetSupplierScorecardAsync(SelectedSupplier.Id)).Value;
                if (sc is null)
                {
                    _toastService?.ShowError("PDF Hatası", "Tedarikçi karnesi alınamadı.");
                    return;
                }

                var reportsDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "KamatekCRM", "Raporlar");
                Directory.CreateDirectory(reportsDir);
                var safeName = string.Join("_", (SelectedSupplier.CompanyName ?? $"Tedarikci_{SelectedSupplier.Id}").Split(Path.GetInvalidFileNameChars()));
                var filePath = Path.Combine(reportsDir, $"Tedarikci360_{safeName}_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmm}.pdf");

                var model = new Supplier360PdfModel(
                    SelectedSupplier.Id,
                    string.IsNullOrWhiteSpace(SelectedSupplier.CompanyName) ? SelectedSupplier.Name : SelectedSupplier.CompanyName,
                    SelectedSupplier.TaxNumber,
                    SelectedSupplier.Phone,
                    SelectedSupplier.Email,
                    SelectedSupplier.Address,
                    sc,
                    SupplierRemindersList,
                    UnifiedTimeline,
                    DateTime.UtcNow,
                    Environment.UserName);

                await Task.Run(() => _pdfService.GenerateSupplier360SummaryPdf(model, filePath));
                _toastService?.ShowSuccess("Tedarikçi 360 PDF Hazır", Path.GetFileName(filePath));
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("PDF Hatası", ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoadProfile360Async(Supplier? supplier)
        {
            _profile360Cts?.Cancel();
            _profile360Cts?.Dispose();
            _profile360Cts = new CancellationTokenSource();
            var ct = _profile360Cts.Token;

            SaveInteractionCommand.NotifyCanExecuteChanged();
            SaveReminderCommand.NotifyCanExecuteChanged();
            UploadCategorizedDocumentCommand.NotifyCanExecuteChanged();
            ExportSupplier360PdfCommand.NotifyCanExecuteChanged();

            if (supplier is null || supplier.Id <= 0 || _supplier360Service is null)
            {
                ProfileScorecard = null;
                UnifiedTimeline.Clear();
                SupplierInteractionsList.Clear();
                CategorizedDocuments.Clear();
                SupplierRemindersList.Clear();
                return;
            }

            try
            {
                var scTask = _supplier360Service.GetSupplierScorecardAsync(supplier.Id, ct);
                var tlTask = _supplier360Service.GetSupplierUnifiedTimelineAsync(supplier.Id, TimelineTypeFilter, TimelineSearch, 60, ct);
                var inTask = _supplier360Service.GetSupplierInteractionsAsync(supplier.Id, 50, ct);
                var docTask = _supplier360Service.GetSupplierDocumentsByCategoryAsync(supplier.Id, DocCategoryFilter, ct);
                var remTask = _supplier360Service.GetSupplierRemindersAsync(supplier.Id, false, ct);

                await Task.WhenAll(scTask, tlTask, inTask, docTask, remTask);
                if (ct.IsCancellationRequested) return;

                if (scTask.Result.IsSuccess) ProfileScorecard = scTask.Result.Value;

                UnifiedTimeline.Clear();
                if (tlTask.Result.IsSuccess && tlTask.Result.Value is not null)
                    foreach (var x in tlTask.Result.Value) UnifiedTimeline.Add(x);

                SupplierInteractionsList.Clear();
                if (inTask.Result.IsSuccess && inTask.Result.Value is not null)
                    foreach (var x in inTask.Result.Value) SupplierInteractionsList.Add(x);

                CategorizedDocuments.Clear();
                if (docTask.Result.IsSuccess && docTask.Result.Value is not null)
                    foreach (var x in docTask.Result.Value) CategorizedDocuments.Add(x);

                SupplierRemindersList.Clear();
                if (remTask.Result.IsSuccess && remTask.Result.Value is not null)
                    foreach (var x in remTask.Result.Value) SupplierRemindersList.Add(x);
            }
            catch (OperationCanceledException)
            {
                // Başka tedarikçi seçildi.
            }
        }

        private async Task RefreshTimelineOnlyAsync()
        {
            if (SelectedSupplier is null || SelectedSupplier.Id <= 0 || _supplier360Service is null) return;
            var res = await _supplier360Service.GetSupplierUnifiedTimelineAsync(SelectedSupplier.Id, TimelineTypeFilter, TimelineSearch, 60);
            UnifiedTimeline.Clear();
            if (res.IsSuccess && res.Value is not null)
                foreach (var x in res.Value) UnifiedTimeline.Add(x);
        }

        private async Task RefreshDocumentsOnlyAsync()
        {
            if (SelectedSupplier is null || SelectedSupplier.Id <= 0 || _supplier360Service is null) return;
            var res = await _supplier360Service.GetSupplierDocumentsByCategoryAsync(SelectedSupplier.Id, DocCategoryFilter);
            CategorizedDocuments.Clear();
            if (res.IsSuccess && res.Value is not null)
                foreach (var x in res.Value) CategorizedDocuments.Add(x);
        }
    }
}
