using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Helpers;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    public partial class RepairListViewModel
    {
        private CancellationTokenSource? _shelfSearchCts;

        // ===== 1. RAF FİLTRESİ & TEZGÂH BEKLETME (B-01) =====

        private string _shelfFilterText = string.Empty;
        public string ShelfFilterText
        {
            get => _shelfFilterText;
            set
            {
                if (SetProperty(ref _shelfFilterText, value))
                {
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    OnPropertyChanged(nameof(HasActiveFilters));
                    OnPropertyChanged(nameof(HasShelfFilter));
                    DebounceShelfSearchAsync().SafeFireAndForget("RepairListViewModel.DebounceShelfSearchAsync");
                }
            }
        }

        public bool HasShelfFilter => !string.IsNullOrWhiteSpace(ShelfFilterText);

        private async Task DebounceShelfSearchAsync()
        {
            _shelfSearchCts?.Cancel();
            _shelfSearchCts?.Dispose();
            _shelfSearchCts = new CancellationTokenSource();
            var ct = _shelfSearchCts.Token;
            try
            {
                await Task.Delay(250, ct);
                if (!ct.IsCancellationRequested)
                {
                    await RefreshAsync();
                }
            }
            catch (OperationCanceledException)
            {
                // Yeni tuş vuruşu önceki aramayı iptal etti.
            }
        }

        [RelayCommand]
        private void ClearShelfFilter() => ShelfFilterText = string.Empty;

        private bool _isBenchPopoverOpen;
        public bool IsBenchPopoverOpen
        {
            get => _isBenchPopoverOpen;
            set => SetProperty(ref _isBenchPopoverOpen, value);
        }

        private string _editBenchLocation = string.Empty;
        public string EditBenchLocation
        {
            get => _editBenchLocation;
            set => SetProperty(ref _editBenchLocation, value);
        }

        private string _editBenchCheckpointNote = string.Empty;
        public string EditBenchCheckpointNote
        {
            get => _editBenchCheckpointNote;
            set => SetProperty(ref _editBenchCheckpointNote, value);
        }

        private bool _editBenchIsPaused;
        public bool EditBenchIsPaused
        {
            get => _editBenchIsPaused;
            set => SetProperty(ref _editBenchIsPaused, value);
        }

        public bool HasBenchCheckpointBanner =>
            SelectedJob != null &&
            (!string.IsNullOrWhiteSpace(SelectedJob.BenchCheckpointNote) ||
             !string.IsNullOrWhiteSpace(SelectedJob.BenchLocation) ||
             SelectedJob.BenchPausedAtUtc.HasValue);

        public string BenchBannerTitle
        {
            get
            {
                if (SelectedJob == null) return string.Empty;
                var loc = string.IsNullOrWhiteSpace(SelectedJob.BenchLocation) ? "Konum belirtilmedi" : SelectedJob.BenchLocation;
                if (SelectedJob.BenchPausedAtUtc.HasValue)
                {
                    var localPaused = SelectedJob.BenchPausedAtUtc.Value.Kind == DateTimeKind.Utc
                        ? SelectedJob.BenchPausedAtUtc.Value.ToLocalTime()
                        : DateTime.SpecifyKind(SelectedJob.BenchPausedAtUtc.Value, DateTimeKind.Utc).ToLocalTime();
                    return $"Kaldığım Yer · Beklemede ({loc} · {localPaused:dd.MM HH:mm})";
                }
                return $"Tezgâh / Raf Konumu: {loc}";
            }
        }

        public string BenchBannerNote => SelectedJob?.BenchCheckpointNote ?? string.Empty;
        public bool HasBenchBannerNote => !string.IsNullOrWhiteSpace(BenchBannerNote);

        // ===== R2-03: TEZGÂH SÜRE & BURN-IN TEST SAYACI =====

        public bool IsBenchWorkActive => SelectedJob?.StartedAt.HasValue == true;

        public string BenchWorkToggleLabel => IsBenchWorkActive ? "Duraklat" : "Tezgâha Al";

        public string TotalBenchDurationDisplay
        {
            get
            {
                if (SelectedJob == null) return "Toplam Tezgâh: 0dk";
                var totalMinutes = SelectedJob.ActualDuration ?? 0;
                if (SelectedJob.StartedAt.HasValue)
                {
                    var startUtc = SelectedJob.StartedAt.Value.Kind == DateTimeKind.Utc
                        ? SelectedJob.StartedAt.Value
                        : SelectedJob.StartedAt.Value.ToUniversalTime();
                    totalMinutes += Math.Clamp(Math.Max(0, (int)Math.Round((DateTime.UtcNow - startUtc).TotalMinutes)), 0, 1440);
                }

                var hours = totalMinutes / 60;
                var mins = totalMinutes % 60;
                return hours > 0
                    ? $"Toplam Tezgâh: {hours}s {mins}dk"
                    : $"Toplam Tezgâh: {mins}dk";
            }
        }

        public bool ShowBurnInControls =>
            SelectedJob != null &&
            (SelectedJob.RepairStatus == RepairStatus.Testing || SelectedJob.BurnInStartedAtUtc.HasValue);

        public bool HasActiveBurnIn => SelectedJob?.BurnInTargetEndUtc.HasValue == true;

        public bool IsBurnInExpired =>
            SelectedJob?.BurnInTargetEndUtc.HasValue == true &&
            SelectedJob.BurnInTargetEndUtc.Value <= DateTime.UtcNow &&
            SelectedJob.RepairStatus is not (RepairStatus.ReadyForPickup or RepairStatus.Delivered or RepairStatus.Completed or RepairStatus.Cancelled);

        public string BurnInStatusDisplay
        {
            get
            {
                if (SelectedJob?.BurnInTargetEndUtc == null) return "Burn-in testi başlatılmadı";
                var targetUtc = SelectedJob.BurnInTargetEndUtc.Value.Kind == DateTimeKind.Utc
                    ? SelectedJob.BurnInTargetEndUtc.Value
                    : DateTime.SpecifyKind(SelectedJob.BurnInTargetEndUtc.Value, DateTimeKind.Utc);
                var remaining = targetUtc - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                {
                    return $"Test Süresi Doldu (Bitiş: {targetUtc.ToLocalTime():dd.MM HH:mm})";
                }
                var totalHours = (int)remaining.TotalHours;
                return $"Burn-in Kalan: {totalHours}s {remaining.Minutes}dk (Bitiş: {targetUtc.ToLocalTime():dd.MM HH:mm})";
            }
        }

        private void NotifyBenchAndBurnInChanged()
        {
            OnPropertyChanged(nameof(HasBenchCheckpointBanner));
            OnPropertyChanged(nameof(BenchBannerTitle));
            OnPropertyChanged(nameof(BenchBannerNote));
            OnPropertyChanged(nameof(HasBenchBannerNote));
            OnPropertyChanged(nameof(IsBenchWorkActive));
            OnPropertyChanged(nameof(BenchWorkToggleLabel));
            OnPropertyChanged(nameof(TotalBenchDurationDisplay));
            OnPropertyChanged(nameof(ShowBurnInControls));
            OnPropertyChanged(nameof(HasActiveBurnIn));
            OnPropertyChanged(nameof(IsBurnInExpired));
            OnPropertyChanged(nameof(BurnInStatusDisplay));
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task ToggleBenchWorkSessionAsync()
        {
            if (IsBusy || SelectedJob == null) return;

            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var startWork = !IsBenchWorkActive;
                var actor = App.CurrentUser?.Username ?? "Sistem";
                var pauseNote = startWork ? null : EditBenchCheckpointNote;

                var result = await _serviceJobCommandService.ToggleBenchWorkSessionAsync(
                    jobId,
                    startWork,
                    pauseNote,
                    actor);

                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                SelectedJob.StartedAt = result.Value.StartedAt;
                SelectedJob.ActualDuration = result.Value.ActualDuration;
                SelectedJob.BenchPausedAtUtc = result.Value.BenchPausedAtUtc;
                SelectedJob.BenchCheckpointNote = result.Value.BenchCheckpointNote;

                if (SelectedDisplayItem != null && SelectedDisplayItem.Id == jobId)
                {
                    SelectedDisplayItem.IsBenchPaused = result.Value.BenchPausedAtUtc.HasValue;
                }

                NotifyBenchAndBurnInChanged();
                await LoadHistoryAsync(jobId);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess(startWork ? "Cihaz tezgâha alındı (süre başladı)." : "Tezgâh çalışması duraklatıldı ve süre kaydedildi.");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task StartBurnInTestAsync(object? hoursParam)
        {
            if (IsBusy || SelectedJob == null) return;
            if (!int.TryParse(hoursParam?.ToString(), out var durationHours) || durationHours is not (4 or 12 or 24))
                return;

            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var actor = App.CurrentUser?.Username ?? "Sistem";
                var result = await _serviceJobCommandService.StartBurnInTestAsync(jobId, durationHours, actor);
                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                SelectedJob.BurnInStartedAtUtc = result.Value.BurnInStartedAtUtc;
                SelectedJob.BurnInTargetEndUtc = result.Value.BurnInTargetEndUtc;

                if (SelectedDisplayItem != null && SelectedDisplayItem.Id == jobId)
                {
                    SelectedDisplayItem.BurnInTargetEndUtc = result.Value.BurnInTargetEndUtc;
                }

                NotifyBenchAndBurnInChanged();
                await LoadHistoryAsync(jobId);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess($"Burn-in testi başlatıldı ({durationHours} saat).");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private void ToggleBenchPopover()
        {
            if (SelectedJob == null) return;
            if (!IsBenchPopoverOpen)
            {
                EditBenchLocation = SelectedJob.BenchLocation ?? string.Empty;
                EditBenchCheckpointNote = SelectedJob.BenchCheckpointNote ?? string.Empty;
                EditBenchIsPaused = SelectedJob.BenchPausedAtUtc.HasValue || !string.IsNullOrWhiteSpace(SelectedJob.BenchCheckpointNote);
            }
            IsBenchPopoverOpen = !IsBenchPopoverOpen;
        }

        [RelayCommand]
        private void CancelBenchPopover() => IsBenchPopoverOpen = false;

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task SaveBenchCheckpointAsync()
        {
            if (IsBusy || SelectedJob == null) return;
            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var result = await _serviceJobCommandService.UpdateBenchCheckpointAsync(
                    jobId,
                    EditBenchLocation,
                    EditBenchCheckpointNote,
                    EditBenchIsPaused,
                    App.CurrentUser?.Username ?? "Sistem");

                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                IsBenchPopoverOpen = false;
                await LoadFullJobAsync(jobId);

                var row = AllRepairJobs.FirstOrDefault(x => x.Id == jobId);
                if (row != null)
                {
                    row.BenchLocation = string.IsNullOrWhiteSpace(EditBenchLocation) ? string.Empty : EditBenchLocation.Trim();
                    row.IsBenchPaused = EditBenchIsPaused;
                    FilteredRepairJobs.Refresh();
                }

                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess("Raf ve tezgâh notu kaydedildi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Tezgâh kaydı hatası: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ===== 2. KANIT KASASI (SHA-256 + CTRL+V PANO YAPIŞTIRMA, B-02) =====

        public ObservableCollection<EvidenceKindOption> EvidenceKindOptions { get; } = new()
        {
            new EvidenceKindOption(ServiceJobEvidenceKind.IntakePhoto, "Giriş Kanıtı"),
            new EvidenceKindOption(ServiceJobEvidenceKind.BenchDiagnostic, "Tezgâh / Arıza"),
            new EvidenceKindOption(ServiceJobEvidenceKind.RepairProof, "Onarım Sonrası"),
            new EvidenceKindOption(ServiceJobEvidenceKind.CustomerApproval, "Müşteri Onayı"),
            new EvidenceKindOption(ServiceJobEvidenceKind.DeliveryPhoto, "Teslim Kanıtı")
        };

        private EvidenceKindOption? _selectedEvidenceKindOption;
        public EvidenceKindOption? SelectedEvidenceKindOption
        {
            get => _selectedEvidenceKindOption ??= EvidenceKindOptions.FirstOrDefault();
            set => SetProperty(ref _selectedEvidenceKindOption, value);
        }

        public ObservableCollection<EvidenceDisplayItem> EvidenceItems { get; } = new();
        public bool HasEvidenceItems => EvidenceItems.Count > 0;
        public bool HasNoEvidenceItems => EvidenceItems.Count == 0;

        private async Task LoadEvidenceVaultAsync(int jobId, CancellationToken ct)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var dbRows = await ctx.ServiceJobEvidence.AsNoTracking()
                    .Where(e => e.ServiceJobId == jobId)
                    .OrderByDescending(e => e.CapturedAtUtc)
                    .ToListAsync(ct);

                if (ct.IsCancellationRequested) return;

                var displayList = new List<EvidenceDisplayItem>();
                var knownFullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var row in dbRows)
                {
                    var fullPath = EvidenceStorageHelper.ResolveFullPath(row.RelativePath);
                    if (!string.IsNullOrEmpty(fullPath))
                        knownFullPaths.Add(fullPath);

                    var localTime = row.CapturedAtUtc.Kind == DateTimeKind.Utc
                        ? row.CapturedAtUtc.ToLocalTime()
                        : DateTime.SpecifyKind(row.CapturedAtUtc, DateTimeKind.Utc).ToLocalTime();

                    displayList.Add(new EvidenceDisplayItem
                    {
                        EvidenceId = row.Id,
                        FullPath = fullPath,
                        Kind = row.Kind,
                        KindDisplay = ServiceJobEvidenceKind.GetDisplayName(row.Kind),
                        CapturedAtDisplay = localTime.ToString("dd.MM HH:mm"),
                        Sha256 = row.Sha256,
                        Sha256Short = row.Sha256.Length >= 8 ? row.Sha256[..8] : row.Sha256,
                        CanDelete = true
                    });
                }

                // Geriye dönük uyumluluk: eski PhotoPathsJson kayıtları
                if (SelectedJob != null && !string.IsNullOrWhiteSpace(SelectedJob.PhotoPathsJson))
                {
                    try
                    {
                        var legacyPaths = System.Text.Json.JsonSerializer.Deserialize<List<string>>(SelectedJob.PhotoPathsJson);
                        if (legacyPaths != null)
                        {
                            foreach (var lp in legacyPaths)
                            {
                                var resolved = EvidenceStorageHelper.ResolveFullPath(lp);
                                if (!string.IsNullOrWhiteSpace(resolved) && knownFullPaths.Add(resolved))
                                {
                                    displayList.Add(new EvidenceDisplayItem
                                    {
                                        EvidenceId = null,
                                        FullPath = resolved,
                                        Kind = ServiceJobEvidenceKind.IntakePhoto,
                                        KindDisplay = "Arşiv Fotoğraf",
                                        CapturedAtDisplay = "",
                                        Sha256Short = "",
                                        CanDelete = false
                                    });
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Debug(ex, "Eski PhotoPathsJson okunurken hata oluştu.");
                    }
                }

                Application.Current.Dispatcher.Invoke(() =>
                {
                    EvidenceItems.Clear();
                    PhotoPaths.Clear();
                    foreach (var item in displayList)
                    {
                        EvidenceItems.Add(item);
                        PhotoPaths.Add(item.FullPath);
                    }
                    OnPropertyChanged(nameof(HasEvidenceItems));
                    OnPropertyChanged(nameof(HasNoEvidenceItems));
                });
            }
            catch (OperationCanceledException)
            {
                // Seçim değişti.
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Kanıt kasası yüklenemedi.");
            }
        }

        private bool _isEvidenceBusy;

        private bool CanRunEvidenceAction() => CanRunStatusAction() && !_isEvidenceBusy;

        private void SetEvidenceBusy(bool busy)
        {
            _isEvidenceBusy = busy;
            AddPhotoCommand.NotifyCanExecuteChanged();
            DeleteEvidenceCommand.NotifyCanExecuteChanged();
        }

        private async Task MirrorEvidenceToCustomerDmsAsync(
            int customerId,
            int jobId,
            string? serialNumber,
            string kind,
            byte[] contentBytes,
            string fileName,
            string actor)
        {
            if (customerId <= 0 || contentBytes.Length == 0) return;

            try
            {
                var docService = _serviceProvider.GetService(typeof(KamatekCrm.ApplicationCore.Interfaces.ICustomerDocumentService))
                    as KamatekCrm.ApplicationCore.Interfaces.ICustomerDocumentService;
                if (docService is null) return;

                var category = CustomerDocumentCategoryHelper.MapFromEvidenceKind(kind);
                var kindLabel = ServiceJobEvidenceKind.GetDisplayName(kind);
                var tags = string.IsNullOrWhiteSpace(serialNumber)
                    ? $"#tamir,#is-{jobId}"
                    : $"#tamir,#is-{jobId},#{serialNumber.Trim()}";

                await docService.UploadBytesAsync(
                    new KamatekCrm.ApplicationCore.Interfaces.CustomerDocumentUploadRequest
                    {
                        CustomerId = customerId,
                        Category = category,
                        Title = $"{kindLabel} (#{jobId:D4})",
                        Tags = tags,
                        SourceModule = "RepairList",
                        SourceEntityType = "ServiceJob",
                        SourceEntityId = jobId,
                        CapturedByOverride = actor
                    },
                    contentBytes,
                    fileName);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Tamir kanıtı müşteri DMS arşivine aynalanamadı (JobId={JobId}).", jobId);
            }
        }

        private async Task SoftDeleteMirroredCustomerDocumentAsync(int customerId, int jobId, string? sha256)
        {
            if (customerId <= 0 || string.IsNullOrWhiteSpace(sha256)) return;

            try
            {
                var docService = _serviceProvider.GetService(typeof(KamatekCrm.ApplicationCore.Interfaces.ICustomerDocumentService))
                    as KamatekCrm.ApplicationCore.Interfaces.ICustomerDocumentService;
                if (docService is null) return;

                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var matchingDocIds = await ctx.CustomerDocuments.AsNoTracking()
                    .Where(d =>
                        d.CustomerId == customerId &&
                        !d.IsDeleted &&
                        d.SourceEntityType == "ServiceJob" &&
                        d.SourceEntityId == jobId &&
                        d.Sha256 == sha256)
                    .Select(d => d.Id)
                    .ToListAsync();

                foreach (var docId in matchingDocIds)
                {
                    await docService.SoftDeleteAsync(docId, "Tamir kanıtı silindi");
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "DMS aynalanmış belge silinemedi (JobId={JobId}).", jobId);
            }
        }

        private async Task UploadEvidenceFilesInternalAsync()
        {
            if (SelectedJob == null || _isEvidenceBusy) return;

            var openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Görsel ve Kanıt Dosyaları|*.jpg;*.jpeg;*.png;*.bmp;*.webp;*.pdf",
                Multiselect = true
            };

            if (openFileDialog.ShowDialog() != true) return;

            var jobId = SelectedJob.Id;
            var customerId = SelectedJob.CustomerId;
            var serialNumber = SelectedJob.SerialNumber;
            var kind = SelectedEvidenceKindOption?.Code ?? ServiceJobEvidenceKind.IntakePhoto;
            var actor = App.CurrentUser?.Username ?? "Sistem";
            int added = 0;

            SetEvidenceBusy(true);
            try
            {
                foreach (var filePath in openFileDialog.FileNames)
                {
                    try
                    {
                        if (!File.Exists(filePath)) continue;
                        var bytes = await File.ReadAllBytesAsync(filePath);
                        var (w, h) = TryReadImageDimensions(bytes);
                        var fileName = Path.GetFileName(filePath);

                        var result = await _serviceJobCommandService.AddJobEvidenceAsync(
                            jobId,
                            kind,
                            bytes,
                            fileName,
                            w,
                            h,
                            null,
                            actor);

                        if (result.IsFailure)
                        {
                            _toastService.ShowWarning(result.Error);
                        }
                        else
                        {
                            added++;
                            await MirrorEvidenceToCustomerDmsAsync(customerId, jobId, serialNumber, kind, bytes, fileName, actor);
                        }
                    }
                    catch (Exception ex)
                    {
                        _toastService.ShowError($"Kanıt yüklenemedi: {ex.Message}");
                    }
                }

                if (added > 0)
                {
                    if (SelectedJob?.Id == jobId)
                    {
                        await LoadEvidenceVaultAsync(jobId, CancellationToken.None);
                        await LoadHistoryAsync(jobId);
                        if (customerId > 0)
                            await LoadCustomerDmsSummaryAsync(customerId, CancellationToken.None);
                    }
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                    _toastService.ShowSuccess($"{added} kanıt dosyası kasaya ve müşteri arşivine eklendi.");
                }
            }
            finally
            {
                SetEvidenceBusy(false);
            }
        }

        public async Task PasteClipboardEvidenceAsync()
        {
            if (SelectedJob == null || _isEvidenceBusy) return;
            if (!Clipboard.ContainsImage())
            {
                _toastService.ShowInfo("Panoda yapıştırılacak görsel bulunamadı.");
                return;
            }

            SetEvidenceBusy(true);
            try
            {
                var bitmap = Clipboard.GetImage();
                if (bitmap == null) return;

                byte[] pngBytes;
                using (var ms = new MemoryStream())
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    encoder.Save(ms);
                    pngBytes = ms.ToArray();
                }

                var jobId = SelectedJob.Id;
                var customerId = SelectedJob.CustomerId;
                var serialNumber = SelectedJob.SerialNumber;
                var kind = SelectedEvidenceKindOption?.Code ?? ServiceJobEvidenceKind.BenchDiagnostic;
                var actor = App.CurrentUser?.Username ?? "Sistem";

                var result = await _serviceJobCommandService.AddJobEvidenceAsync(
                    jobId,
                    kind,
                    pngBytes,
                    "pano_goruntusu.png",
                    bitmap.PixelWidth,
                    bitmap.PixelHeight,
                    "Pano (Ctrl+V) üzerinden eklendi",
                    actor);

                if (result.IsFailure)
                {
                    _toastService.ShowWarning(result.Error);
                    return;
                }

                await MirrorEvidenceToCustomerDmsAsync(customerId, jobId, serialNumber, kind, pngBytes, "pano_goruntusu.png", actor);

                if (SelectedJob?.Id == jobId)
                {
                    await LoadEvidenceVaultAsync(jobId, CancellationToken.None);
                    await LoadHistoryAsync(jobId);
                    if (customerId > 0)
                        await LoadCustomerDmsSummaryAsync(customerId, CancellationToken.None);
                }
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess($"Panodaki görsel kanıt kasasına ve müşteri arşivine eklendi ({ServiceJobEvidenceKind.GetDisplayName(kind)}).");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Pano görseli kaydedilemedi: {ex.Message}");
            }
            finally
            {
                SetEvidenceBusy(false);
            }
        }

        [RelayCommand]
        private void OpenEvidence(EvidenceDisplayItem? item)
        {
            if (item == null) return;
            OpenPhoto(item.FullPath);
        }

        [RelayCommand(CanExecute = nameof(CanRunEvidenceAction))]
        private async Task DeleteEvidenceAsync(EvidenceDisplayItem? item)
        {
            if (item?.EvidenceId == null || SelectedJob == null || _isEvidenceBusy) return;

            var dialogService = _serviceProvider.GetService(typeof(IDialogService)) as IDialogService;
            if (dialogService != null)
            {
                var confirmed = await dialogService.ShowConfirmationAsync(
                    $"'{item.KindDisplay}' kanıt kaydı hem iş emrinden hem de müşteri arşivinden kaldırılacak. Devam etmek istiyor musunuz?",
                    "Kanıt Silme Onayı");
                if (!confirmed) return;
            }

            var jobId = SelectedJob.Id;
            var customerId = SelectedJob.CustomerId;
            var sha256 = item.Sha256;

            SetEvidenceBusy(true);
            try
            {
                var result = await _serviceJobCommandService.DeleteJobEvidenceAsync(
                    item.EvidenceId.Value,
                    App.CurrentUser?.Username ?? "Sistem");

                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                await SoftDeleteMirroredCustomerDocumentAsync(customerId, jobId, sha256);

                if (SelectedJob?.Id == jobId)
                {
                    await LoadEvidenceVaultAsync(jobId, CancellationToken.None);
                    await LoadHistoryAsync(jobId);
                    if (customerId > 0)
                        await LoadCustomerDmsSummaryAsync(customerId, CancellationToken.None);
                }
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess("Kanıt kaydı arşivden kaldırıldı.");
            }
            finally
            {
                SetEvidenceBusy(false);
            }
        }

        private static (int? Width, int? Height) TryReadImageDimensions(byte[] bytes)
        {
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                var frame = BitmapFrame.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                return (frame.PixelWidth, frame.PixelHeight);
            }
            catch
            {
                return (null, null);
            }
        }

        // ===== 3. ÇOK SEKTÖRLÜ CİHAZ PROFİLİ, AKSESUAR & PARÇA GARANTİSİ =====

        public ObservableCollection<string> SectorPresets { get; } = new(DeviceProfileData.SupportedSectors);
        public ObservableCollection<int> WarrantyMonthOptions { get; } = new() { 0, 3, 6, 12 };

        private string _editSector = "Genel Cihaz";
        public string EditSector
        {
            get => _editSector;
            set
            {
                if (SetProperty(ref _editSector, value))
                {
                    OnPropertyChanged(nameof(EditProfileField1Label));
                    OnPropertyChanged(nameof(EditProfileField2Label));
                    OnPropertyChanged(nameof(EditProfileField3Label));
                    OnPropertyChanged(nameof(EditProfileField4Label));
                }
            }
        }

        public string EditProfileField1Label => DeviceProfileData.GetFieldKeysForSector(EditSector)[0];
        public string EditProfileField2Label => DeviceProfileData.GetFieldKeysForSector(EditSector)[1];
        public string EditProfileField3Label => DeviceProfileData.GetFieldKeysForSector(EditSector)[2];
        public string EditProfileField4Label => DeviceProfileData.GetFieldKeysForSector(EditSector)[3];

        private string _editProfileField1Value = string.Empty;
        public string EditProfileField1Value { get => _editProfileField1Value; set => SetProperty(ref _editProfileField1Value, value); }

        private string _editProfileField2Value = string.Empty;
        public string EditProfileField2Value { get => _editProfileField2Value; set => SetProperty(ref _editProfileField2Value, value); }

        private string _editProfileField3Value = string.Empty;
        public string EditProfileField3Value { get => _editProfileField3Value; set => SetProperty(ref _editProfileField3Value, value); }

        private string _editProfileField4Value = string.Empty;
        public string EditProfileField4Value { get => _editProfileField4Value; set => SetProperty(ref _editProfileField4Value, value); }

        private string _editAccessories = string.Empty;
        public string EditAccessories { get => _editAccessories; set => SetProperty(ref _editAccessories, value); }

        private string _editPhysicalCondition = string.Empty;
        public string EditPhysicalCondition { get => _editPhysicalCondition; set => SetProperty(ref _editPhysicalCondition, value); }

        private int _editPartWarrantyMonths;
        public int EditPartWarrantyMonths { get => _editPartWarrantyMonths; set => SetProperty(ref _editPartWarrantyMonths, value); }

        private string _editWarrantyScopeNote = string.Empty;
        public string EditWarrantyScopeNote { get => _editWarrantyScopeNote; set => SetProperty(ref _editWarrantyScopeNote, value); }

        public bool HasWarrantyEndDate => SelectedJob?.WarrantyEndDateUtc != null;
        public string WarrantyEndDateDisplay
        {
            get
            {
                if (SelectedJob?.WarrantyEndDateUtc == null) return string.Empty;
                var endLocal = SelectedJob.WarrantyEndDateUtc.Value.Kind == DateTimeKind.Utc
                    ? SelectedJob.WarrantyEndDateUtc.Value.ToLocalTime()
                    : DateTime.SpecifyKind(SelectedJob.WarrantyEndDateUtc.Value, DateTimeKind.Utc).ToLocalTime();
                bool active = SelectedJob.WarrantyEndDateUtc.Value >= DateTime.UtcNow;
                return active
                    ? $"Garanti Aktif ({endLocal:dd.MM.yyyy}'e kadar)"
                    : $"Garanti Sona Erdi ({endLocal:dd.MM.yyyy})";
            }
        }

        private void HydrateB1FieldsFromJob(ServiceJob? job)
        {
            OnPropertyChanged(nameof(HasBenchCheckpointBanner));
            OnPropertyChanged(nameof(BenchBannerTitle));
            OnPropertyChanged(nameof(BenchBannerNote));
            OnPropertyChanged(nameof(HasBenchBannerNote));
            OnPropertyChanged(nameof(HasWarrantyEndDate));
            OnPropertyChanged(nameof(WarrantyEndDateDisplay));

            if (job == null)
            {
                IsBenchPopoverOpen = false;
                HasRepeatRepairBanner = false;
                RepeatRepairSummary = string.Empty;
                PreviousRelatedJobId = null;
                WorkshopMemoryNotes.Clear();
                OnPropertyChanged(nameof(HasWorkshopMemory));
                return;
            }

            var parsed = DeviceProfileData.Parse(job.DeviceProfileJson);
            EditSector = SectorPresets.Contains(parsed.Sector) ? parsed.Sector : "Genel Cihaz";
            var keys = DeviceProfileData.GetFieldKeysForSector(EditSector);
            EditProfileField1Value = parsed.Fields.TryGetValue(keys[0], out var v1) ? v1 : string.Empty;
            EditProfileField2Value = parsed.Fields.TryGetValue(keys[1], out var v2) ? v2 : string.Empty;
            EditProfileField3Value = parsed.Fields.TryGetValue(keys[2], out var v3) ? v3 : string.Empty;
            EditProfileField4Value = parsed.Fields.TryGetValue(keys[3], out var v4) ? v4 : string.Empty;

            EditAccessories = job.Accessories ?? string.Empty;
            EditPhysicalCondition = job.PhysicalCondition ?? string.Empty;
            EditPartWarrantyMonths = job.PartWarrantyMonths ?? 0;
            EditWarrantyScopeNote = job.WarrantyScopeNote ?? string.Empty;
        }

        private string? BuildCurrentDeviceProfileJson()
        {
            var profile = new DeviceProfileData { Sector = EditSector };
            if (!string.IsNullOrWhiteSpace(EditProfileField1Value)) profile.Fields[EditProfileField1Label] = EditProfileField1Value.Trim();
            if (!string.IsNullOrWhiteSpace(EditProfileField2Value)) profile.Fields[EditProfileField2Label] = EditProfileField2Value.Trim();
            if (!string.IsNullOrWhiteSpace(EditProfileField3Value)) profile.Fields[EditProfileField3Label] = EditProfileField3Value.Trim();
            if (!string.IsNullOrWhiteSpace(EditProfileField4Value)) profile.Fields[EditProfileField4Label] = EditProfileField4Value.Trim();

            return profile.Fields.Count > 0 || EditSector != "Genel Cihaz"
                ? profile.ToJson()
                : null;
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task SaveRepairMetadataAsync()
        {
            if (IsBusy || SelectedJob == null) return;
            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var result = await _serviceJobCommandService.UpdateRepairMetadataAsync(
                    jobId,
                    BuildCurrentDeviceProfileJson(),
                    EditAccessories,
                    EditPhysicalCondition,
                    EditPartWarrantyMonths > 0 ? EditPartWarrantyMonths : null,
                    EditWarrantyScopeNote,
                    null,
                    null,
                    App.CurrentUser?.Username ?? "Sistem");

                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                await LoadFullJobAsync(jobId);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess("Cihaz profili, aksesuar ve garanti bilgileri kaydedildi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Profil/garanti kaydı hatası: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ===== 4. TEKRAR ARIZA KALKANI & ATÖLYE HAFIZASI RADARI =====

        private bool _hasRepeatRepairBanner;
        public bool HasRepeatRepairBanner
        {
            get => _hasRepeatRepairBanner;
            set => SetProperty(ref _hasRepeatRepairBanner, value);
        }

        private string _repeatRepairSummary = string.Empty;
        public string RepeatRepairSummary
        {
            get => _repeatRepairSummary;
            set => SetProperty(ref _repeatRepairSummary, value);
        }

        private int? _previousRelatedJobId;
        public int? PreviousRelatedJobId
        {
            get => _previousRelatedJobId;
            set
            {
                if (SetProperty(ref _previousRelatedJobId, value))
                {
                    OpenPreviousRelatedJobCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool CanOpenPreviousRelatedJob => PreviousRelatedJobId.HasValue && PreviousRelatedJobId.Value > 0;

        [RelayCommand(CanExecute = nameof(CanOpenPreviousRelatedJob))]
        private async Task OpenPreviousRelatedJobAsync()
        {
            if (!PreviousRelatedJobId.HasValue) return;
            var targetId = PreviousRelatedJobId.Value;

            var inList = AllRepairJobs.FirstOrDefault(x => x.Id == targetId);
            if (inList != null)
            {
                SelectedDisplayItem = inList;
                return;
            }

            await LoadFullJobAsync(targetId);
        }

        public ObservableCollection<WorkshopMemoryItem> WorkshopMemoryNotes { get; } = new();
        public bool HasWorkshopMemory => WorkshopMemoryNotes.Count > 0;

        private async Task LoadRepeatShieldAndWorkshopMemoryAsync(ServiceJob job, CancellationToken ct)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var nowUtc = DateTime.UtcNow;
                var cutoffUtc = nowUtc.AddDays(-90);

                // 1) Tekrar Arıza / Önceki Kayıt Eşleşmesi
                int? targetPriorId = job.PreviousRelatedJobId;
                var serial = job.SerialNumber?.Trim();
                var brand = job.DeviceBrand?.Trim();
                var model = job.DeviceModel?.Trim();

                var priorQuery = ctx.ServiceJobs.AsNoTracking()
                    .Where(j => j.WorkOrderType == WorkOrderType.Repair && j.Id != job.Id && j.CreatedDate <= job.CreatedDate);

                ServiceJob? matchedPrior = null;
                if (targetPriorId.HasValue && targetPriorId.Value > 0)
                {
                    matchedPrior = await ctx.ServiceJobs.AsNoTracking()
                        .FirstOrDefaultAsync(j => j.Id == targetPriorId.Value, ct);
                }
                else
                {
                    bool hasSerial = !string.IsNullOrWhiteSpace(serial) && serial.Length >= 3;
                    bool hasModel = job.CustomerId > 0 && !string.IsNullOrWhiteSpace(brand) && !string.IsNullOrWhiteSpace(model);

                    if (hasSerial && hasModel)
                    {
                        matchedPrior = await priorQuery
                            .Where(j =>
                                (j.SerialNumber != null && EF.Functions.ILike(j.SerialNumber, serial!)) ||
                                (j.CustomerId == job.CustomerId &&
                                 j.DeviceBrand != null && EF.Functions.ILike(j.DeviceBrand, brand!) &&
                                 j.DeviceModel != null && EF.Functions.ILike(j.DeviceModel, model!) &&
                                 (j.CreatedDate >= cutoffUtc || (j.WarrantyEndDateUtc != null && j.WarrantyEndDateUtc >= nowUtc))))
                            .OrderByDescending(j => j.CreatedDate)
                            .FirstOrDefaultAsync(ct);
                    }
                    else if (hasSerial)
                    {
                        matchedPrior = await priorQuery
                            .Where(j => j.SerialNumber != null && EF.Functions.ILike(j.SerialNumber, serial!))
                            .OrderByDescending(j => j.CreatedDate)
                            .FirstOrDefaultAsync(ct);
                    }
                    else if (hasModel)
                    {
                        matchedPrior = await priorQuery
                            .Where(j =>
                                j.CustomerId == job.CustomerId &&
                                j.DeviceBrand != null && EF.Functions.ILike(j.DeviceBrand, brand!) &&
                                j.DeviceModel != null && EF.Functions.ILike(j.DeviceModel, model!) &&
                                (j.CreatedDate >= cutoffUtc || (j.WarrantyEndDateUtc != null && j.WarrantyEndDateUtc >= nowUtc)))
                            .OrderByDescending(j => j.CreatedDate)
                            .FirstOrDefaultAsync(ct);
                    }
                }

                if (ct.IsCancellationRequested) return;

                string repeatText = string.Empty;
                int? resolvedPriorId = null;

                if (matchedPrior != null)
                {
                    resolvedPriorId = matchedPrior.Id;
                    int daysAgo = Math.Max(0, (nowUtc - matchedPrior.CreatedDate).Days);

                    var lastNote = await ctx.ServiceJobHistories.AsNoTracking()
                        .Where(h => h.ServiceJobId == matchedPrior.Id && h.TechnicianNote != null && h.TechnicianNote != "")
                        .OrderByDescending(h => h.Date)
                        .Select(h => h.TechnicianNote)
                        .FirstOrDefaultAsync(ct);

                    string warrantyPart = matchedPrior.WarrantyEndDateUtc.HasValue
                        ? (matchedPrior.WarrantyEndDateUtc.Value >= nowUtc
                            ? $"Aktif parça garantisi: {matchedPrior.WarrantyEndDateUtc.Value.ToLocalTime():dd.MM.yyyy}{(string.IsNullOrWhiteSpace(matchedPrior.WarrantyScopeNote) ? "" : $" ({matchedPrior.WarrantyScopeNote})")}"
                            : $"Parça garantisi dolmuş ({matchedPrior.WarrantyEndDateUtc.Value.ToLocalTime():dd.MM.yyyy})")
                        : "Kayıtlı parça garantisi yok";

                    string actionPart = string.IsNullOrWhiteSpace(lastNote)
                        ? matchedPrior.Title
                        : (lastNote.Length > 100 ? lastNote[..100] + "..." : lastNote);

                    repeatText = $"Tekrar Arıza / Geçmiş Kayıt (#TK-{matchedPrior.Id:D4} · {daysAgo} gün önce): {actionPart} | {warrantyPart}";
                }

                // 2) Atölye Hafızası: Aynı Marka + Model tamamlanmış son 3 çözüm notu
                var memoryList = new List<WorkshopMemoryItem>();
                if (!string.IsNullOrWhiteSpace(brand) && !string.IsNullOrWhiteSpace(model))
                {
                    var completedSameModel = await ctx.ServiceJobs.AsNoTracking()
                        .Where(j => j.WorkOrderType == WorkOrderType.Repair &&
                                    j.Id != job.Id &&
                                    (j.Status == JobStatus.Completed || j.RepairStatus == RepairStatus.Delivered) &&
                                    j.DeviceBrand != null && EF.Functions.ILike(j.DeviceBrand, brand) &&
                                    j.DeviceModel != null && EF.Functions.ILike(j.DeviceModel, model))
                        .OrderByDescending(j => j.CompletedDate ?? j.CreatedDate)
                        .Take(3)
                        .Select(j => new { j.Id, Date = j.CompletedDate ?? j.CreatedDate, j.Title })
                        .ToListAsync(ct);

                    if (completedSameModel.Count > 0)
                    {
                        var jobIds = completedSameModel.Select(x => x.Id).ToList();
                        var histories = await ctx.ServiceJobHistories.AsNoTracking()
                            .Where(h => h.ServiceJobId != null && jobIds.Contains(h.ServiceJobId.Value) && h.TechnicianNote != null && h.TechnicianNote != "")
                            .OrderByDescending(h => h.Date)
                            .Select(h => new { JobId = h.ServiceJobId!.Value, h.TechnicianNote })
                            .ToListAsync(ct);

                        foreach (var cj in completedSameModel)
                        {
                            var bestNote = histories.FirstOrDefault(h => h.JobId == cj.Id)?.TechnicianNote ?? cj.Title;
                            var localDate = cj.Date.Kind == DateTimeKind.Utc
                                ? cj.Date.ToLocalTime()
                                : DateTime.SpecifyKind(cj.Date, DateTimeKind.Utc).ToLocalTime();

                            memoryList.Add(new WorkshopMemoryItem
                            {
                                TicketNo = $"#TK-{cj.Id:D4}",
                                DateDisplay = localDate.ToString("dd.MM.yyyy"),
                                ResolutionSummary = bestNote.Length > 140 ? bestNote[..140] + "..." : bestNote
                            });
                        }
                    }
                }

                if (ct.IsCancellationRequested) return;

                Application.Current.Dispatcher.Invoke(() =>
                {
                    PreviousRelatedJobId = resolvedPriorId;
                    RepeatRepairSummary = repeatText;
                    HasRepeatRepairBanner = resolvedPriorId.HasValue;

                    WorkshopMemoryNotes.Clear();
                    foreach (var m in memoryList) WorkshopMemoryNotes.Add(m);
                    OnPropertyChanged(nameof(HasWorkshopMemory));
                });
            }
            catch (OperationCanceledException)
            {
                // Seçim değişti.
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Tekrar-arıza / atölye hafızası sorgusu atlandı.");
            }
        }
    }

    public sealed record EvidenceKindOption(string Code, string DisplayName);

    public sealed class EvidenceDisplayItem : ObservableObject
    {
        public int? EvidenceId { get; set; }
        public string FullPath { get; set; } = string.Empty;
        public string Kind { get; set; } = string.Empty;
        public string KindDisplay { get; set; } = string.Empty;
        public string CapturedAtDisplay { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
        public string Sha256Short { get; set; } = string.Empty;
        public bool CanDelete { get; set; }
    }

    public sealed class WorkshopMemoryItem
    {
        public string TicketNo { get; set; } = string.Empty;
        public string DateDisplay { get; set; } = string.Empty;
        public string ResolutionSummary { get; set; } = string.Empty;
    }
}
