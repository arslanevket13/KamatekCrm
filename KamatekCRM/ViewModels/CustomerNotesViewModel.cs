using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels
{
    public sealed record CustomerNoteJobOption(int? JobId, string Display);

    public sealed partial class CustomerNoteReminderItem : ObservableObject
    {
        public CustomerNoteReminderDto Dto { get; }

        public long NoteId => Dto.NoteId;
        public int CustomerId => Dto.CustomerId;
        public string CustomerName => Dto.CustomerName;
        public string CustomerPhone => Dto.CustomerPhone;
        public CustomerNoteCategory Category => Dto.Category;
        public string CategoryDisplay => Dto.CategoryDisplay;
        public string? Title => Dto.Title;
        public string ContentPreview => Dto.ContentPreview;
        public string TitleOrPreview => !string.IsNullOrWhiteSpace(Dto.Title) ? Dto.Title! : Dto.ContentPreview;
        public DateTime FollowUpAtUtc => Dto.FollowUpAtUtc;
        public bool IsOverdue => Dto.IsOverdue;
        public bool IsDueToday => !Dto.IsOverdue && ToLocal(Dto.FollowUpAtUtc).Date == DateTime.Today;
        public bool IsUpcoming => !Dto.IsOverdue && !IsDueToday;
        public bool IsPrivate => Dto.IsPrivate;
        public int? LinkedServiceJobId => Dto.LinkedServiceJobId;
        public string FollowUpLocalDisplay => ToLocal(Dto.FollowUpAtUtc).ToString("dd.MM HH:mm");

        [ObservableProperty] private bool _isSnoozeMenuOpen;

        public CustomerNoteReminderItem(CustomerNoteReminderDto dto)
        {
            Dto = dto;
        }

        private static DateTime ToLocal(DateTime dt) =>
            dt.Kind == DateTimeKind.Utc
                ? dt.ToLocalTime()
                : DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
    }

    public sealed partial class CustomerNoteCardItem : ObservableObject
    {
        public CustomerNoteDto Dto { get; private set; }

        public long Id => Dto.Id;
        public int CustomerId => Dto.CustomerId;
        public CustomerNoteCategory Category => Dto.Category;
        public string CategoryDisplay => Dto.CategoryDisplay;
        public string? Title => Dto.Title;
        public bool HasTitle => !string.IsNullOrWhiteSpace(Dto.Title);
        public string HeaderPreview => HasTitle
            ? Dto.Title!
            : (Dto.Content.Length > 72 ? Dto.Content[..72] + "..." : Dto.Content);
        public string Content => Dto.Content;
        public string Tags => Dto.Tags;
        public bool HasTags => TagChips.Count > 0;
        public IReadOnlyList<string> TagChips { get; private set; } = Array.Empty<string>();
        public bool IsPinned => Dto.IsPinned;
        public bool IsPrivate => Dto.IsPrivate;
        public string PinActionLabel => IsPinned ? "Sabiti Kaldır" : "Sabitle";

        public bool HasFollowUp => Dto.FollowUpAtUtc.HasValue;
        public bool IsFollowUpCompleted => Dto.IsFollowUpCompleted;
        public bool IsFollowUpOverdue =>
            HasFollowUp && !IsFollowUpCompleted && Dto.FollowUpAtUtc!.Value < DateTime.UtcNow;
        public bool IsFollowUpDueToday =>
            HasFollowUp && !IsFollowUpCompleted && !IsFollowUpOverdue &&
            ToLocal(Dto.FollowUpAtUtc!.Value).Date == DateTime.Today;
        public bool IsFollowUpUpcoming =>
            HasFollowUp && !IsFollowUpCompleted && !IsFollowUpOverdue && !IsFollowUpDueToday;

        public string FollowUpDisplay => HasFollowUp
            ? $"Hatırlatma: {ToLocal(Dto.FollowUpAtUtc!.Value):dd.MM.yyyy HH:mm}"
            : string.Empty;

        public string FollowUpActionLabel => IsFollowUpCompleted ? "Yeniden Aç" : "Tamamla";

        public int? LinkedServiceJobId => Dto.LinkedServiceJobId;
        public string? LinkedServiceJobLabel => Dto.LinkedServiceJobLabel;
        public bool HasLinkedJob => !string.IsNullOrWhiteSpace(Dto.LinkedServiceJobLabel);

        public IReadOnlyList<CustomerNoteAttachmentPreview> Attachments => Dto.Attachments;
        public bool HasAttachments => Dto.Attachments.Count > 0;

        public string CreatedBy => string.IsNullOrWhiteSpace(Dto.CreatedBy) ? "Sistem" : Dto.CreatedBy;
        public string CreatedAtDisplay => ToLocal(Dto.CreatedAtUtc).ToString("dd.MM.yyyy HH:mm");
        public bool IsEdited => Dto.UpdatedAtUtc.HasValue;
        public string EditedTooltip => Dto.UpdatedAtUtc.HasValue
            ? $"Düzenlendi: {ToLocal(Dto.UpdatedAtUtc.Value):dd.MM.yyyy HH:mm} ({Dto.UpdatedBy ?? "Sistem"})"
            : string.Empty;

        // Satır içi düzenleme durumu (0 modal)
        [ObservableProperty] private bool _isEditing;
        [ObservableProperty] private CustomerNoteCategory _editCategory;
        [ObservableProperty] private string _editTitle = string.Empty;
        [ObservableProperty] private string _editContent = string.Empty;
        [ObservableProperty] private string _editTags = string.Empty;
        [ObservableProperty] private bool _editIsPinned;
        [ObservableProperty] private bool _editIsPrivate;
        [ObservableProperty] private DateTime? _editFollowUpDate;

        public CustomerNoteCardItem(CustomerNoteDto dto)
        {
            Dto = dto;
            RebuildTags();
        }

        public void RefreshFrom(CustomerNoteDto dto)
        {
            Dto = dto;
            RebuildTags();
            OnPropertyChanged(string.Empty);
        }

        public void BeginEdit()
        {
            EditCategory = Dto.Category;
            EditTitle = Dto.Title ?? string.Empty;
            EditContent = Dto.Content;
            EditTags = Dto.Tags;
            EditIsPinned = Dto.IsPinned;
            EditIsPrivate = Dto.IsPrivate;
            EditFollowUpDate = Dto.FollowUpAtUtc.HasValue ? ToLocal(Dto.FollowUpAtUtc.Value).Date : null;
            IsEditing = true;
        }

        public void CancelEdit()
        {
            IsEditing = false;
        }

        private void RebuildTags()
        {
            if (string.IsNullOrWhiteSpace(Dto.Tags))
            {
                TagChips = Array.Empty<string>();
                return;
            }

            TagChips = Dto.Tags
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim())
                .Where(t => t.Length > 0)
                .Select(t => t.StartsWith("#", StringComparison.Ordinal) ? t : "#" + t)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .ToList();
        }

        private static DateTime ToLocal(DateTime dt) =>
            dt.Kind == DateTimeKind.Utc
                ? dt.ToLocalTime()
                : DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime();
    }

    // @anchor: customer-notes-viewmodel-workbench
    public sealed partial class CustomerNotesViewModel : ObservableObject, IDisposable
    {
        private readonly ICustomerNoteService _noteService;
        private readonly ICustomerDocumentService? _documentService;
        private readonly IToastService _toastService;
        private readonly IDialogService? _dialogService;
        private readonly Action? _onJumpToNotesTab;
        private readonly Action? _onNotesMutated;

        private int _customerId;
        private CancellationTokenSource? _searchDebounceCts;
        private CancellationTokenSource? _loadCts;
        private bool _disposed;

        public bool CanManagePrivateNotes =>
            string.Equals(App.CurrentUser?.Role, "Admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(App.CurrentUser?.Role, "Manager", StringComparison.OrdinalIgnoreCase);

        public ObservableCollection<CustomerNoteCardItem> Notes { get; } = new();
        public ObservableCollection<CustomerNoteCardItem> PinnedNotes { get; } = new();
        public ObservableCollection<CustomerNoteAttachmentPreview> PendingAttachments { get; } = new();
        public ObservableCollection<CustomerNoteJobOption> CustomerJobOptions { get; } = new();

        public IReadOnlyList<CustomerNoteCategory> CategoryOptions { get; } = CustomerNoteCategoryHelper.AllCategories;
        public IReadOnlyList<string> FollowUpPresetOptions { get; } = new[]
        {
            "Yok",
            "Yarın 10:00",
            "3 Gün",
            "1 Hafta",
            "Tarih"
        };
        public IReadOnlyList<string> QuickTemplates { get; } = new[]
        {
            "Cevap vermedi",
            "Fiyat bilgisi verildi",
            "Ödeme sözü alındı",
            "Geri dönüş bekleniyor"
        };

        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private int _tabCountBadge;

        public bool HasPinnedNotes => PinnedNotes.Count > 0;
        public bool HasNoNotes => Notes.Count == 0 && !IsBusy;
        public bool HasPendingAttachments => PendingAttachments.Count > 0;

        // ===== COMPOSER STATE =====

        [ObservableProperty] private CustomerNoteCategory _composerCategory = CustomerNoteCategory.General;
        [ObservableProperty] private string _composerTitle = string.Empty;

        private string _composerContent = string.Empty;
        public string ComposerContent
        {
            get => _composerContent;
            set
            {
                if (SetProperty(ref _composerContent, value))
                {
                    OnPropertyChanged(nameof(ComposerCharCountDisplay));
                    SaveNewNoteCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string ComposerCharCountDisplay => $"{(_composerContent ?? string.Empty).Length} / 4000";

        [ObservableProperty] private string _composerTags = string.Empty;
        [ObservableProperty] private bool _composerIsPinned;
        [ObservableProperty] private bool _composerIsPrivate;

        private string _selectedFollowUpPreset = "Yok";
        public string SelectedFollowUpPreset
        {
            get => _selectedFollowUpPreset;
            set
            {
                if (SetProperty(ref _selectedFollowUpPreset, value))
                {
                    OnPropertyChanged(nameof(IsCustomFollowUpDateVisible));
                }
            }
        }

        public bool IsCustomFollowUpDateVisible => string.Equals(_selectedFollowUpPreset, "Tarih", StringComparison.Ordinal);

        [ObservableProperty] private DateTime? _composerCustomFollowUpDate;
        [ObservableProperty] private CustomerNoteJobOption? _selectedLinkedJobOption;

        // ===== FILTER & SEARCH STATE (250ms DEBOUNCE) =====

        private string _searchText = string.Empty;
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    OnPropertyChanged(nameof(HasActiveFilters));
                    ScheduleDebouncedReload();
                }
            }
        }

        private bool _filterPinnedOnly;
        public bool FilterPinnedOnly
        {
            get => _filterPinnedOnly;
            set
            {
                if (SetProperty(ref _filterPinnedOnly, value))
                {
                    OnPropertyChanged(nameof(HasActiveFilters));
                    ReloadNotesAsync().SafeFireAndForget("CustomerNotesViewModel.FilterPinned");
                }
            }
        }

        private bool _filterOpenFollowUpsOnly;
        public bool FilterOpenFollowUpsOnly
        {
            get => _filterOpenFollowUpsOnly;
            set
            {
                if (SetProperty(ref _filterOpenFollowUpsOnly, value))
                {
                    OnPropertyChanged(nameof(HasActiveFilters));
                    ReloadNotesAsync().SafeFireAndForget("CustomerNotesViewModel.FilterFollowUp");
                }
            }
        }

        private CustomerNoteCategory? _selectedFilterCategory;
        public CustomerNoteCategory? SelectedFilterCategory
        {
            get => _selectedFilterCategory;
            set
            {
                if (SetProperty(ref _selectedFilterCategory, value))
                {
                    OnPropertyChanged(nameof(HasActiveFilters));
                    ReloadNotesAsync().SafeFireAndForget("CustomerNotesViewModel.FilterCategory");
                }
            }
        }

        public bool HasActiveFilters =>
            !string.IsNullOrWhiteSpace(SearchText) ||
            FilterPinnedOnly ||
            FilterOpenFollowUpsOnly ||
            SelectedFilterCategory.HasValue;

        public CustomerNotesViewModel(
            ICustomerNoteService noteService,
            ICustomerDocumentService? documentService,
            IToastService toastService,
            IDialogService? dialogService = null,
            Action? onJumpToNotesTab = null,
            Action? onNotesMutated = null)
        {
            _noteService = noteService;
            _documentService = documentService;
            _toastService = toastService;
            _dialogService = dialogService;
            _onJumpToNotesTab = onJumpToNotesTab;
            _onNotesMutated = onNotesMutated;

            CustomerJobOptions.Add(new CustomerNoteJobOption(null, "İş Emri Bağlantısı Yok"));
            SelectedLinkedJobOption = CustomerJobOptions[0];
        }

        public async Task InitializeAsync(int customerId, IEnumerable<ServiceJob>? recentJobs = null)
        {
            _customerId = customerId;
            PendingAttachments.Clear();
            OnPropertyChanged(nameof(HasPendingAttachments));

            CustomerJobOptions.Clear();
            CustomerJobOptions.Add(new CustomerNoteJobOption(null, "İş Emri Bağlantısı Yok"));
            if (recentJobs is not null)
            {
                foreach (var job in recentJobs.Take(15))
                {
                    var label = !string.IsNullOrWhiteSpace(job.Title)
                        ? $"#TK-{job.Id:D4} · {job.Title}"
                        : $"#TK-{job.Id:D4} · {job.DeviceBrand} {job.DeviceModel}".Trim();
                    CustomerJobOptions.Add(new CustomerNoteJobOption(job.Id, label));
                }
            }
            SelectedLinkedJobOption = CustomerJobOptions[0];
            SaveNewNoteCommand.NotifyCanExecuteChanged();

            await ReloadNotesAsync();
        }

        private void ScheduleDebouncedReload()
        {
            _searchDebounceCts?.Cancel();
            _searchDebounceCts?.Dispose();
            _searchDebounceCts = new CancellationTokenSource();
            var ct = _searchDebounceCts.Token;

            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(250, ct);
                    if (!ct.IsCancellationRequested)
                    {
                        await ReloadNotesAsync();
                    }
                }
                catch (OperationCanceledException)
                {
                    // Yeni tuş basımı geldi
                }
            }, ct);
        }

        public async Task ReloadNotesAsync()
        {
            if (_customerId <= 0 || _disposed) return;

            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = new CancellationTokenSource();
            var ct = _loadCts.Token;

            IsBusy = true;
            SaveNewNoteCommand.NotifyCanExecuteChanged();
            try
            {
                var filter = new CustomerNoteFilter
                {
                    Category = SelectedFilterCategory,
                    PinnedOnly = FilterPinnedOnly,
                    OpenFollowUpsOnly = FilterOpenFollowUpsOnly,
                    SearchText = SearchText
                };

                var filteredResult = await _noteService.GetNotesAsync(_customerId, filter, CanManagePrivateNotes, ct);
                var allResult = HasActiveFilters
                    ? await _noteService.GetNotesAsync(_customerId, null, CanManagePrivateNotes, ct)
                    : filteredResult;

                if (ct.IsCancellationRequested) return;

                if (filteredResult.IsFailure || filteredResult.Value is null)
                {
                    _toastService.ShowError("Hata", filteredResult.Error);
                    return;
                }

                var list = filteredResult.Value;
                var allList = allResult.IsSuccess && allResult.Value is not null ? allResult.Value : list;

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Notes.Clear();
                    foreach (var dto in list) Notes.Add(new CustomerNoteCardItem(dto));

                    PinnedNotes.Clear();
                    foreach (var dto in allList.Where(n => n.IsPinned).Take(3))
                        PinnedNotes.Add(new CustomerNoteCardItem(dto));

                    TabCountBadge = allList.Count;
                    OnPropertyChanged(nameof(HasPinnedNotes));
                    OnPropertyChanged(nameof(HasNoNotes));
                });
            }
            catch (OperationCanceledException)
            {
                // İptal edildi
            }
            finally
            {
                IsBusy = false;
                SaveNewNoteCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(HasNoNotes));
            }
        }

        private bool CanSaveNewNote() =>
            !IsBusy && _customerId > 0 && !string.IsNullOrWhiteSpace(ComposerContent);

        [RelayCommand]
        private void SelectComposerCategory(CustomerNoteCategory category) => ComposerCategory = category;

        [RelayCommand]
        private void AppendTemplate(string? templateText)
        {
            if (string.IsNullOrWhiteSpace(templateText)) return;
            if (string.IsNullOrWhiteSpace(ComposerContent))
                ComposerContent = templateText;
            else
                ComposerContent = ComposerContent.TrimEnd() + Environment.NewLine + templateText;
        }

        [RelayCommand(CanExecute = nameof(CanSaveNewNote))]
        private async Task SaveNewNoteAsync()
        {
            if (!CanSaveNewNote()) return;

            IsBusy = true;
            SaveNewNoteCommand.NotifyCanExecuteChanged();
            try
            {
                var followUpUtc = ResolveComposerFollowUpUtc();
                var actor = App.CurrentUser?.Username ?? "Sistem";

                var result = await _noteService.CreateNoteAsync(new CustomerNoteCreateRequest
                {
                    CustomerId = _customerId,
                    Category = ComposerCategory,
                    Title = ComposerTitle,
                    Content = ComposerContent,
                    Tags = ComposerTags,
                    IsPinned = ComposerIsPinned,
                    IsPrivate = CanManagePrivateNotes && ComposerIsPrivate,
                    FollowUpAtUtc = followUpUtc,
                    LinkedServiceJobId = SelectedLinkedJobOption?.JobId,
                    AttachedDocumentIds = PendingAttachments.Select(a => a.DocumentId).ToList(),
                    CreatedBy = actor
                });

                if (result.IsFailure)
                {
                    _toastService.ShowError("Hata", result.Error);
                    return;
                }

                ComposerTitle = string.Empty;
                ComposerContent = string.Empty;
                ComposerTags = string.Empty;
                ComposerIsPinned = false;
                ComposerIsPrivate = false;
                SelectedFollowUpPreset = "Yok";
                ComposerCustomFollowUpDate = null;
                SelectedLinkedJobOption = CustomerJobOptions.FirstOrDefault();
                PendingAttachments.Clear();
                OnPropertyChanged(nameof(HasPendingAttachments));

                await ReloadNotesAsync();
                _onNotesMutated?.Invoke();
                _toastService.ShowSuccess("Müşteri notu kaydedildi.");
            }
            finally
            {
                IsBusy = false;
                SaveNewNoteCommand.NotifyCanExecuteChanged();
            }
        }

        [RelayCommand]
        private async Task AttachFilesAsync()
        {
            if (IsBusy || _customerId <= 0) return;

            if (_dialogService is null)
            {
                _toastService.ShowWarning("Uyarı", "Dosya seçici servisi kullanılamıyor.");
                return;
            }

            var paths = await _dialogService.ShowOpenFilesDialogAsync(
                "Nota Dosya Ekle",
                "Belgeler ve Görseller|*.jpg;*.jpeg;*.png;*.webp;*.pdf;*.docx;*.xlsx;*.txt|Tüm Dosyalar|*.*");

            if (paths is null || paths.Count == 0) return;

            IsBusy = true;
            try
            {
                var actor = App.CurrentUser?.Username ?? "Sistem";
                int attached = 0;
                foreach (var path in paths)
                {
                    if (!File.Exists(path)) continue;
                    var bytes = await File.ReadAllBytesAsync(path);
                    var upload = await _noteService.UploadNoteAttachmentAsync(
                        _customerId,
                        null,
                        bytes,
                        Path.GetFileName(path),
                        actor);

                    if (upload.IsSuccess && upload.Value is not null)
                    {
                        var doc = upload.Value.Document;
                        if (!PendingAttachments.Any(a => a.DocumentId == doc.Id))
                        {
                            PendingAttachments.Add(new CustomerNoteAttachmentPreview(
                                doc.Id, doc.Title, doc.OriginalFileName, doc.RelativePath, doc.MimeType));
                            attached++;
                        }
                    }
                    else if (upload.IsFailure)
                    {
                        _toastService.ShowWarning("Uyarı", upload.Error);
                    }
                }

                OnPropertyChanged(nameof(HasPendingAttachments));
                if (attached > 0)
                    _toastService.ShowSuccess($"{attached} dosya DMS'e yüklenip nota bağlandı.");
            }
            finally
            {
                IsBusy = false;
            }
        }

        public async Task PasteImageFromClipboardAsync()
        {
            if (IsBusy || _customerId <= 0 || !Clipboard.ContainsImage()) return;

            IsBusy = true;
            try
            {
                var bitmap = Clipboard.GetImage();
                if (bitmap is null) return;

                byte[] pngBytes;
                using (var ms = new MemoryStream())
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    encoder.Save(ms);
                    pngBytes = ms.ToArray();
                }

                var fileName = $"not_pano_{DateTime.UtcNow:yyyyMMdd_HHmmss}.png";
                var upload = await _noteService.UploadNoteAttachmentAsync(
                    _customerId,
                    null,
                    pngBytes,
                    fileName,
                    App.CurrentUser?.Username ?? "Sistem");

                if (upload.IsFailure || upload.Value is null)
                {
                    _toastService.ShowWarning("Uyarı", upload.Error);
                    return;
                }

                var doc = upload.Value.Document;
                if (!PendingAttachments.Any(a => a.DocumentId == doc.Id))
                {
                    PendingAttachments.Add(new CustomerNoteAttachmentPreview(
                        doc.Id, doc.Title, doc.OriginalFileName, doc.RelativePath, doc.MimeType));
                    OnPropertyChanged(nameof(HasPendingAttachments));
                }

                _toastService.ShowSuccess("Panodaki görsel DMS'e yüklendi ve nota eklendi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError("Hata", $"Pano görseli eklenemedi: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private void RemovePendingAttachment(CustomerNoteAttachmentPreview? item)
        {
            if (item is null) return;
            PendingAttachments.Remove(item);
            OnPropertyChanged(nameof(HasPendingAttachments));
        }

        [RelayCommand]
        private void SetFilterCategory(CustomerNoteCategory? category)
        {
            SelectedFilterCategory = SelectedFilterCategory == category ? null : category;
        }

        [RelayCommand]
        private void ClearFilters()
        {
            _searchText = string.Empty;
            _filterPinnedOnly = false;
            _filterOpenFollowUpsOnly = false;
            _selectedFilterCategory = null;
            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(FilterPinnedOnly));
            OnPropertyChanged(nameof(FilterOpenFollowUpsOnly));
            OnPropertyChanged(nameof(SelectedFilterCategory));
            OnPropertyChanged(nameof(HasActiveFilters));
            ReloadNotesAsync().SafeFireAndForget("CustomerNotesViewModel.ClearFilters");
        }

        [RelayCommand]
        private async Task TogglePinAsync(CustomerNoteCardItem? item)
        {
            if (item is null || IsBusy) return;
            var res = await _noteService.TogglePinAsync(item.Id, App.CurrentUser?.Username ?? "Sistem");
            if (res.IsFailure)
            {
                _toastService.ShowError("Hata", res.Error);
                return;
            }

            await ReloadNotesAsync();
            _onNotesMutated?.Invoke();
        }

        [RelayCommand]
        private async Task ToggleFollowUpCompletedAsync(CustomerNoteCardItem? item)
        {
            if (item is null || IsBusy) return;
            var res = await _noteService.ToggleFollowUpCompletedAsync(item.Id, App.CurrentUser?.Username ?? "Sistem");
            if (res.IsFailure)
            {
                _toastService.ShowError("Hata", res.Error);
                return;
            }

            await ReloadNotesAsync();
            _onNotesMutated?.Invoke();
        }

        [RelayCommand]
        private void BeginEditNote(CustomerNoteCardItem? item)
        {
            if (item is null) return;
            foreach (var n in Notes) n.CancelEdit();
            item.BeginEdit();
        }

        [RelayCommand]
        private void CancelEditNote(CustomerNoteCardItem? item)
        {
            item?.CancelEdit();
        }

        [RelayCommand]
        private async Task SaveEditNoteAsync(CustomerNoteCardItem? item)
        {
            if (item is null || IsBusy) return;
            if (string.IsNullOrWhiteSpace(item.EditContent))
            {
                _toastService.ShowWarning("Uyarı", "Not içeriği boş olamaz.");
                return;
            }

            DateTime? followUpUtc = item.EditFollowUpDate.HasValue
                ? DateTime.SpecifyKind(item.EditFollowUpDate.Value.Date.AddHours(10), DateTimeKind.Local).ToUniversalTime()
                : null;

            var res = await _noteService.UpdateNoteAsync(new CustomerNoteUpdateRequest
            {
                NoteId = item.Id,
                Category = item.EditCategory,
                Title = item.EditTitle,
                Content = item.EditContent,
                Tags = item.EditTags,
                IsPinned = item.EditIsPinned,
                IsPrivate = CanManagePrivateNotes && item.EditIsPrivate,
                FollowUpAtUtc = followUpUtc,
                LinkedServiceJobId = item.LinkedServiceJobId,
                LinkedQuoteId = item.Dto.LinkedQuoteId,
                UpdatedBy = App.CurrentUser?.Username ?? "Sistem"
            });

            if (res.IsFailure)
            {
                _toastService.ShowError("Hata", res.Error);
                return;
            }

            item.CancelEdit();
            await ReloadNotesAsync();
            _onNotesMutated?.Invoke();
            _toastService.ShowSuccess("Not güncellendi.");
        }

        [RelayCommand]
        private async Task DeleteNoteAsync(CustomerNoteCardItem? item)
        {
            if (item is null || IsBusy) return;
            if (_dialogService is not null)
            {
                var confirmed = await _dialogService.ShowConfirmationAsync(
                    "Bu müşteri notu arşivden kaldırılacak. Devam etmek istiyor musunuz?",
                    "Not Silme Onayı");
                if (!confirmed) return;
            }

            var res = await _noteService.SoftDeleteNoteAsync(item.Id, App.CurrentUser?.Username ?? "Sistem");
            if (res.IsFailure)
            {
                _toastService.ShowError("Hata", res.Error);
                return;
            }

            await ReloadNotesAsync();
            _onNotesMutated?.Invoke();
            _toastService.ShowSuccess("Not kaldırıldı.");
        }

        [RelayCommand]
        private void OpenAttachment(CustomerNoteAttachmentPreview? attachment)
        {
            if (attachment is null || _documentService is null) return;
            var fullPath = _documentService.ResolveFullPath(attachment.RelativePath);
            if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
            {
                _toastService.ShowWarning("Uyarı", "Bağlı belge dosyası diskte bulunamadı.");
                return;
            }

            Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
        }

        [RelayCommand]
        private void JumpToNotesTab() => _onJumpToNotesTab?.Invoke();

        private DateTime? ResolveComposerFollowUpUtc() => SelectedFollowUpPreset switch
        {
            "Yarın 10:00" => DateTime.SpecifyKind(DateTime.Today.AddDays(1).AddHours(10), DateTimeKind.Local).ToUniversalTime(),
            "3 Gün" => DateTime.SpecifyKind(DateTime.Today.AddDays(3).AddHours(10), DateTimeKind.Local).ToUniversalTime(),
            "1 Hafta" => DateTime.SpecifyKind(DateTime.Today.AddDays(7).AddHours(10), DateTimeKind.Local).ToUniversalTime(),
            "Tarih" when ComposerCustomFollowUpDate.HasValue =>
                DateTime.SpecifyKind(ComposerCustomFollowUpDate.Value.Date.AddHours(10), DateTimeKind.Local).ToUniversalTime(),
            _ => null
        };

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _searchDebounceCts?.Cancel();
            _searchDebounceCts?.Dispose();
            _loadCts?.Cancel();
            _loadCts?.Dispose();
        }
    }
}
