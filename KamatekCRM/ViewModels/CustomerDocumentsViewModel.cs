using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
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
    public sealed class CustomerDocumentCategoryOption
    {
        public CustomerDocumentCategory Category { get; init; }
        public string DisplayName { get; init; } = string.Empty;
    }

    public sealed partial class DocumentCategoryNode : ObservableObject
    {
        public CustomerDocumentCategory? Category { get; init; }
        public string DisplayName { get; init; } = string.Empty;
        public string SymbolName { get; init; } = "Folder24";

        [ObservableProperty]
        private int _count;

        [ObservableProperty]
        private bool _isSelected;
    }

    public sealed partial class DocumentQuickTagChip : ObservableObject
    {
        public string Tag { get; init; } = string.Empty;
        public string Label { get; init; } = string.Empty;

        [ObservableProperty]
        private bool _isSelected;
    }

    public sealed class CustomerDocumentRowViewModel
    {
        public CustomerDocumentDto Dto { get; }
        public long Id => Dto.Id;
        public int CustomerId => Dto.CustomerId;
        public string CustomerName => Dto.CustomerName;
        public string CustomerCode => Dto.CustomerCode;
        public string CustomerPhone => Dto.CustomerPhone;
        public CustomerDocumentCategory Category => Dto.Category;
        public string CategoryDisplayName => Dto.CategoryDisplayName;
        public string Title => string.IsNullOrWhiteSpace(Dto.Title) ? Dto.OriginalFileName : Dto.Title;
        public string OriginalFileName => Dto.OriginalFileName;
        public string RelativePath => Dto.RelativePath;
        public string Sha256Short => Dto.Sha256.Length >= 10 ? Dto.Sha256[..10] : Dto.Sha256;
        public string MimeType => Dto.MimeType;
        public long ByteSize => Dto.ByteSize;
        public string FormattedSize => FormatBytes(Dto.ByteSize);
        public string Tags => Dto.Tags;
        public bool HasTags => !string.IsNullOrWhiteSpace(Dto.Tags);
        public DateTime CapturedAtLocal => Dto.CapturedAtUtc.ToLocalTime();
        public string CapturedAtText => CapturedAtLocal.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        public string CapturedBy => string.IsNullOrWhiteSpace(Dto.CapturedBy) ? "Sistem" : Dto.CapturedBy;
        public string SourceModule => Dto.SourceModule;
        public string SourceBadge => Dto.SourceEntityId.HasValue && !string.IsNullOrWhiteSpace(Dto.SourceEntityType)
            ? $"{Dto.SourceEntityType} #{Dto.SourceEntityId.Value}"
            : Dto.SourceModule;
        public string Extension => Path.GetExtension(Dto.OriginalFileName).ToLowerInvariant();
        public bool IsImage => Extension is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif";
        public bool IsPdf => Extension == ".pdf";

        public CustomerDocumentRowViewModel(CustomerDocumentDto dto)
        {
            Dto = dto;
        }

        private static string FormatBytes(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] units = { "B", "KB", "MB", "GB" };
            double size = bytes;
            int idx = 0;
            while (size >= 1024 && idx < units.Length - 1)
            {
                size /= 1024;
                idx++;
            }
            return idx == 0
                ? $"{bytes} B"
                : $"{size.ToString("0.#", CultureInfo.InvariantCulture)} {units[idx]}";
        }
    }

    /// <summary>
    /// Müşteri Detay -> "Belgeler" 6. sekmesi ViewModel'i (Unified Smart DMS).
    /// 3 panelli çalışma alanı: sol kategori ağacı + etiket çipleri, orta 250ms debounced arama/liste/toolbar, sağ canlı önizleme.
    /// </summary>
    public sealed partial class CustomerDocumentsViewModel : ObservableObject, IDisposable
    {
        private readonly ICustomerDocumentService _documentService;
        private readonly IToastService _toastService;
        private readonly IDialogService? _dialogService;
        private readonly DebouncedSearchController _debouncedSearch = new(250);

        private int _customerId;
        private int _loadGeneration;
        private bool _isDisposed;
        private bool _suppressSearchDebounce;
        private long? _pendingSelectDocumentId;

        [ObservableProperty]
        private int _totalDocumentCount;

        [ObservableProperty]
        private bool _isLoading;

        [ObservableProperty]
        private bool _isDragOver;

        [ObservableProperty]
        private string _searchText = string.Empty;

        [ObservableProperty]
        private CustomerDocumentCategory? _selectedCategory;

        [ObservableProperty]
        private string? _selectedTagFilter;

        [ObservableProperty]
        private CustomerDocumentRowViewModel? _selectedDocument;

        [ObservableProperty]
        private BitmapImage? _previewImage;

        [ObservableProperty]
        private bool _isImagePreview;

        [ObservableProperty]
        private bool _isPdfPreview;

        [ObservableProperty]
        private bool _isPreviewFileMissing;

        [ObservableProperty]
        private double _previewZoom = 1.0;

        [ObservableProperty]
        private bool _isEditPopoverOpen;

        [ObservableProperty]
        private string _editTitle = string.Empty;

        [ObservableProperty]
        private CustomerDocumentCategory _editCategory = CustomerDocumentCategory.Other;

        [ObservableProperty]
        private string _editTags = string.Empty;

        private long _editingDocumentId;

        public ObservableCollection<DocumentCategoryNode> CategoryNodes { get; } = new();
        public ObservableCollection<DocumentQuickTagChip> QuickTagChips { get; } = new();
        public ObservableCollection<CustomerDocumentRowViewModel> Documents { get; } = new();
        public IReadOnlyList<CustomerDocumentCategoryOption> EditableCategories { get; }

        public bool IsEmpty => !IsLoading && Documents.Count == 0;
        public bool HasSelectedDocument => SelectedDocument is not null;
        public bool HasActiveFilters => !string.IsNullOrWhiteSpace(SearchText) || SelectedCategory.HasValue || !string.IsNullOrWhiteSpace(SelectedTagFilter);
        public string ZoomPercentText => $"{Math.Round(PreviewZoom * 100)}%";
        public string TabCountBadge => TotalDocumentCount.ToString(CultureInfo.InvariantCulture);

        public CustomerDocumentsViewModel(
            ICustomerDocumentService documentService,
            IToastService toastService,
            IDialogService? dialogService = null)
        {
            _documentService = documentService ?? throw new ArgumentNullException(nameof(documentService));
            _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
            _dialogService = dialogService;

            EditableCategories = CustomerDocumentCategoryHelper.AllCategories
                .Select(c => new CustomerDocumentCategoryOption
                {
                    Category = c,
                    DisplayName = CustomerDocumentCategoryHelper.GetDisplayName(c)
                })
                .ToList();

            BuildInitialCategories();
            BuildQuickTagChips();

            EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
        }

        private void BuildInitialCategories()
        {
            CategoryNodes.Clear();
            CategoryNodes.Add(new DocumentCategoryNode
            {
                Category = null,
                DisplayName = "Tümü",
                SymbolName = "Folder24",
                IsSelected = true
            });

            foreach (var cat in CustomerDocumentCategoryHelper.AllCategories)
            {
                CategoryNodes.Add(new DocumentCategoryNode
                {
                    Category = cat,
                    DisplayName = CustomerDocumentCategoryHelper.GetDisplayName(cat),
                    SymbolName = GetCategorySymbol(cat),
                    IsSelected = false
                });
            }
        }

        private void BuildQuickTagChips()
        {
            QuickTagChips.Clear();
            var defaults = new[]
            {
                ("#sıvı-teması", "#sıvı-teması"),
                ("#şema", "#şema"),
                ("#garanti", "#garanti"),
                ("#ekstre", "#ekstre"),
                ("#teklif", "#teklif"),
                ("#onay", "#onay")
            };

            foreach (var (tag, label) in defaults)
            {
                QuickTagChips.Add(new DocumentQuickTagChip { Tag = tag, Label = label });
            }
        }

        public async Task InitializeAsync(int customerId, long? focusDocumentId = null)
        {
            _customerId = customerId;
            _pendingSelectDocumentId = focusDocumentId;
            await RefreshInternalAsync(CancellationToken.None);
        }

        partial void OnSearchTextChanged(string value)
        {
            OnPropertyChanged(nameof(HasActiveFilters));
            if (_suppressSearchDebounce) return;
            _debouncedSearch.TriggerAsync(async ct =>
            {
                await RefreshInternalAsync(ct);
            }).SafeFireAndForget("CustomerDocumentsViewModel.Search");
        }

        partial void OnTotalDocumentCountChanged(int value)
        {
            OnPropertyChanged(nameof(TabCountBadge));
        }

        partial void OnIsLoadingChanged(bool value)
        {
            OnPropertyChanged(nameof(IsEmpty));
        }

        partial void OnPreviewZoomChanged(double value)
        {
            OnPropertyChanged(nameof(ZoomPercentText));
        }

        partial void OnSelectedDocumentChanged(CustomerDocumentRowViewModel? value)
        {
            OnPropertyChanged(nameof(HasSelectedDocument));
            IsEditPopoverOpen = false;
            PreviewZoom = 1.0;
            LoadPreviewForSelected(value);
        }

        private void LoadPreviewForSelected(CustomerDocumentRowViewModel? doc)
        {
            PreviewImage = null;
            IsImagePreview = false;
            IsPdfPreview = false;
            IsPreviewFileMissing = false;

            if (doc is null)
                return;

            var fullPath = _documentService.ResolveFullPath(doc.RelativePath);
            if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
            {
                IsPreviewFileMissing = true;
                return;
            }

            if (doc.IsPdf)
            {
                IsPdfPreview = true;
                return;
            }

            if (doc.IsImage)
            {
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 960;
                    bmp.UriSource = new Uri(fullPath, UriKind.Absolute);
                    bmp.EndInit();
                    bmp.Freeze();

                    PreviewImage = bmp;
                    IsImagePreview = true;
                }
                catch (Exception ex)
                {
                    Serilog.Log.Debug(ex, "Belge görsel önizlemesi yüklenemedi: {Path}", fullPath);
                    IsImagePreview = false;
                }
            }
        }

        [RelayCommand]
        private async Task RefreshAsync()
        {
            await RefreshInternalAsync(CancellationToken.None);
        }

        [RelayCommand]
        private async Task SelectCategoryAsync(DocumentCategoryNode? node)
        {
            if (node is null) return;

            SelectedCategory = node.Category;
            foreach (var item in CategoryNodes)
                item.IsSelected = ReferenceEquals(item, node);

            OnPropertyChanged(nameof(HasActiveFilters));
            await RefreshInternalAsync(CancellationToken.None);
        }

        [RelayCommand]
        private async Task SelectTagFilterAsync(DocumentQuickTagChip? chip)
        {
            if (chip is null) return;

            if (string.Equals(SelectedTagFilter, chip.Tag, StringComparison.OrdinalIgnoreCase))
            {
                SelectedTagFilter = null;
                chip.IsSelected = false;
            }
            else
            {
                SelectedTagFilter = chip.Tag;
                foreach (var c in QuickTagChips)
                    c.IsSelected = ReferenceEquals(c, chip);
            }

            OnPropertyChanged(nameof(HasActiveFilters));
            await RefreshInternalAsync(CancellationToken.None);
        }

        [RelayCommand]
        private async Task ClearFiltersAsync()
        {
            _suppressSearchDebounce = true;
            try
            {
                SearchText = string.Empty;
            }
            finally
            {
                _suppressSearchDebounce = false;
            }
            SelectedCategory = null;
            SelectedTagFilter = null;

            foreach (var node in CategoryNodes)
                node.IsSelected = node.Category is null;
            foreach (var chip in QuickTagChips)
                chip.IsSelected = false;

            OnPropertyChanged(nameof(HasActiveFilters));
            await RefreshInternalAsync(CancellationToken.None);
        }

        [RelayCommand]
        private async Task UploadFilesViaPickerAsync()
        {
            if (_customerId <= 0)
            {
                _toastService.ShowWarning("Önce geçerli bir müşteri kaydı yüklenmelidir.");
                return;
            }

            if (_dialogService is null)
            {
                _toastService.ShowWarning("Dosya seçim servisi hazır değil.");
                return;
            }

            var files = await _dialogService.ShowOpenFilesDialogAsync(
                "Müşteri Belgesi Yükle",
                "Desteklenen Belgeler (*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.docx;*.xlsx;*.txt;*.zip)|*.pdf;*.png;*.jpg;*.jpeg;*.webp;*.docx;*.xlsx;*.txt;*.zip|Tüm Dosyalar (*.*)|*.*");

            if (files is null || files.Count == 0)
                return;

            await UploadFilePathsAsync(files, "ManualPicker");
        }

        [RelayCommand]
        public async Task PasteFromClipboardAsync()
        {
            if (_customerId <= 0)
            {
                _toastService.ShowWarning("Önce geçerli bir müşteri kaydı yüklenmelidir.");
                return;
            }

            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var dropList = Clipboard.GetFileDropList();
                    var paths = dropList.Cast<string>().Where(File.Exists).ToList();
                    if (paths.Count > 0)
                    {
                        await UploadFilePathsAsync(paths, "ClipboardFileDrop");
                        return;
                    }
                }

                if (Clipboard.ContainsImage())
                {
                    var imageSource = Clipboard.GetImage();
                    if (imageSource is not null)
                    {
                        var pngBytes = EncodeBitmapSourceToPng(imageSource);
                        var fileName = $"Pano_{DateTime.Now:yyyyMMdd_HHmmss}.png";
                        var category = SelectedCategory ?? CustomerDocumentCategory.DeviceProof;

                        var result = await _documentService.UploadBytesAsync(
                            new CustomerDocumentUploadRequest
                            {
                                CustomerId = _customerId,
                                Category = category,
                                Title = $"Pano Görseli ({DateTime.Now:dd.MM.yyyy HH:mm})",
                                Tags = SelectedTagFilter,
                                SourceModule = "ClipboardPaste"
                            },
                            pngBytes,
                            fileName);

                        if (result.IsSuccess && result.Value is not null)
                        {
                            _pendingSelectDocumentId = result.Value.Document.Id;
                            if (result.Value.IsDuplicate)
                                _toastService.ShowInfo("Aynı görsel zaten bu müşterinin belgelerinde mevcut.");
                            else
                                _toastService.ShowSuccess("Pano görseli müşteri belgelerine eklendi.");

                            await RefreshInternalAsync(CancellationToken.None);
                        }
                        else
                        {
                            _toastService.ShowError(string.IsNullOrWhiteSpace(result.Error) ? "Pano görseli kaydedilemedi." : result.Error);
                        }
                        return;
                    }
                }

                _toastService.ShowInfo("Panoda yapıştırılacak görsel veya dosya bulunamadı.");
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Panodan belge yapıştırma hatası. CustomerId={CustomerId}", _customerId);
                _toastService.ShowError($"Panodan yükleme başarısız: {ex.Message}");
            }
        }

        public async Task HandleDroppedFilesAsync(string[]? filePaths)
        {
            IsDragOver = false;
            if (filePaths is null || filePaths.Length == 0 || _customerId <= 0)
                return;

            var validFiles = filePaths.Where(File.Exists).ToList();
            if (validFiles.Count == 0)
            {
                _toastService.ShowWarning("Bırakılan öğeler arasında geçerli dosya bulunamadı.");
                return;
            }

            await UploadFilePathsAsync(validFiles, "DragDrop");
        }

        private async Task UploadFilePathsAsync(IReadOnlyList<string> filePaths, string sourceModule)
        {
            int added = 0;
            int duplicates = 0;
            int failed = 0;
            long? lastAddedId = null;

            foreach (var path in filePaths)
            {
                var category = SelectedCategory ?? GuessCategoryFromPath(path);
                var result = await _documentService.UploadFromFileAsync(
                    new CustomerDocumentUploadRequest
                    {
                        CustomerId = _customerId,
                        Category = category,
                        Tags = SelectedTagFilter,
                        SourceModule = sourceModule
                    },
                    path);

                if (result.IsSuccess && result.Value is not null)
                {
                    lastAddedId = result.Value.Document.Id;
                    if (result.Value.IsDuplicate)
                        duplicates++;
                    else
                        added++;
                }
                else
                {
                    failed++;
                }
            }

            if (lastAddedId.HasValue)
                _pendingSelectDocumentId = lastAddedId.Value;

            if (added > 0 && duplicates == 0 && failed == 0)
                _toastService.ShowSuccess($"{added} belge müşteri arşivine eklendi.");
            else if (added > 0 || duplicates > 0)
                _toastService.ShowInfo($"Eklendi: {added} | Zaten mevcut (tekilleştirildi): {duplicates}" + (failed > 0 ? $" | Hata: {failed}" : string.Empty));
            else if (failed > 0)
                _toastService.ShowError($"{failed} dosya yüklenemedi.");

            await RefreshInternalAsync(CancellationToken.None);
        }

        [RelayCommand]
        private void OpenCustomerFolder()
        {
            if (_customerId <= 0) return;

            try
            {
                var dir = _documentService.GetCustomerStorageDirectory(_customerId, ensureCreated: true);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Klasör açılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private void OpenDocument(CustomerDocumentRowViewModel? row)
        {
            var target = row ?? SelectedDocument;
            if (target is null) return;

            try
            {
                var fullPath = _documentService.ResolveFullPath(target.RelativePath);
                if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
                {
                    _toastService.ShowWarning("Dosya diskte bulunamadı.");
                    return;
                }

                Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Dosya açılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private void ShowInFolder(CustomerDocumentRowViewModel? row)
        {
            var target = row ?? SelectedDocument;
            if (target is null) return;

            try
            {
                var fullPath = _documentService.ResolveFullPath(target.RelativePath);
                if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
                {
                    OpenCustomerFolder();
                    return;
                }

                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Klasörde gösterilemedi: {ex.Message}");
            }
        }

        [RelayCommand]
        private void ShareDocument(CustomerDocumentRowViewModel? row)
        {
            var target = row ?? SelectedDocument;
            if (target is null) return;

            try
            {
                var fullPath = _documentService.ResolveFullPath(target.RelativePath);
                if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
                {
                    _toastService.ShowWarning("Paylaşılacak dosya diskte bulunamadı.");
                    return;
                }

                var list = new StringCollection { fullPath };
                Clipboard.SetFileDropList(list);
                _toastService.ShowSuccess("Dosya panoya kopyalandı (WhatsApp / e-posta penceresine Ctrl+V ile yapıştırabilirsiniz).");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Dosya paylaşılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private void BeginEditMetadata(CustomerDocumentRowViewModel? row)
        {
            var target = row ?? SelectedDocument;
            if (target is null) return;

            SelectedDocument = target;
            _editingDocumentId = target.Id;
            EditTitle = target.Title;
            EditCategory = target.Category;
            EditTags = target.Tags;
            IsEditPopoverOpen = true;
        }

        [RelayCommand]
        private async Task SaveMetadataAsync()
        {
            if (_editingDocumentId <= 0) return;

            var result = await _documentService.UpdateMetadataAsync(
                _editingDocumentId,
                EditTitle,
                EditCategory,
                EditTags);

            if (result.IsSuccess)
            {
                IsEditPopoverOpen = false;
                _pendingSelectDocumentId = _editingDocumentId;
                _toastService.ShowSuccess("Belge başlık ve etiket bilgileri güncellendi.");
                await RefreshInternalAsync(CancellationToken.None);
            }
            else
            {
                _toastService.ShowError(string.IsNullOrWhiteSpace(result.Error) ? "Belge güncellenemedi." : result.Error);
            }
        }

        [RelayCommand]
        private void CancelEditMetadata()
        {
            IsEditPopoverOpen = false;
        }

        [RelayCommand]
        private async Task DeleteDocumentAsync(CustomerDocumentRowViewModel? row)
        {
            var target = row ?? SelectedDocument;
            if (target is null) return;

            if (_dialogService is not null)
            {
                var confirmed = await _dialogService.ShowConfirmationAsync(
                    $"'{target.Title}' belgesi arşive/çöp kutusuna taşınacaktır. Devam edilsin mi?",
                    "Belgeyi Sil");
                if (!confirmed)
                    return;
            }

            var result = await _documentService.SoftDeleteAsync(target.Id, "Kullanıcı sildi");
            if (result.IsSuccess)
            {
                _toastService.ShowSuccess("Belge güvenle çöp kutusuna taşındı.");
                await RefreshInternalAsync(CancellationToken.None);
            }
            else
            {
                _toastService.ShowError(string.IsNullOrWhiteSpace(result.Error) ? "Belge silinemedi." : result.Error);
            }
        }

        [RelayCommand]
        private void ZoomIn()
        {
            PreviewZoom = Math.Min(3.0, Math.Round(PreviewZoom + 0.25, 2));
        }

        [RelayCommand]
        private void ZoomOut()
        {
            PreviewZoom = Math.Max(0.5, Math.Round(PreviewZoom - 0.25, 2));
        }

        [RelayCommand]
        private void ResetZoom()
        {
            PreviewZoom = 1.0;
        }

        private async Task RefreshInternalAsync(CancellationToken cancellationToken)
        {
            if (_customerId <= 0 || _isDisposed)
                return;

            var generation = Interlocked.Increment(ref _loadGeneration);

            try
            {
                IsLoading = true;

                var result = await _documentService.SearchAsync(new CustomerDocumentSearchQuery
                {
                    CustomerId = _customerId,
                    QueryText = SearchText,
                    Category = SelectedCategory,
                    Tag = SelectedTagFilter,
                    Page = 1,
                    PageSize = 100
                }, cancellationToken);

                if (generation != Volatile.Read(ref _loadGeneration) || _isDisposed)
                    return;

                if (!result.IsSuccess || result.Value is null)
                {
                    _toastService.ShowError(string.IsNullOrWhiteSpace(result.Error) ? "Belgeler yüklenemedi." : result.Error);
                    return;
                }

                var data = result.Value;
                var totalAllCategories = data.CategoryCounts.Values.Sum();

                // Filtre yokken sekme rozetini güncel tut; filtre varken toplamı koru veya en azından güncel tut
                if (!HasActiveFilters)
                    TotalDocumentCount = totalAllCategories;
                else if (TotalDocumentCount == 0 && totalAllCategories > 0)
                    TotalDocumentCount = totalAllCategories;

                foreach (var node in CategoryNodes)
                {
                    node.Count = node.Category.HasValue
                        ? (data.CategoryCounts.TryGetValue(node.Category.Value, out var c) ? c : 0)
                        : totalAllCategories;
                }

                var previousId = _pendingSelectDocumentId ?? SelectedDocument?.Id;
                _pendingSelectDocumentId = null;

                Documents.Clear();
                foreach (var dto in data.Items)
                    Documents.Add(new CustomerDocumentRowViewModel(dto));

                SelectedDocument = previousId.HasValue
                    ? Documents.FirstOrDefault(d => d.Id == previousId.Value) ?? Documents.FirstOrDefault()
                    : Documents.FirstOrDefault();

                OnPropertyChanged(nameof(IsEmpty));
            }
            catch (OperationCanceledException)
            {
                // Debounce iptali
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Müşteri belgeleri yüklenirken hata oluştu. CustomerId={CustomerId}", _customerId);
            }
            finally
            {
                if (generation == Volatile.Read(ref _loadGeneration))
                {
                    IsLoading = false;
                    OnPropertyChanged(nameof(IsEmpty));
                }
            }
        }

        private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
        {
            if (_isDisposed || _customerId <= 0) return;
            if (!string.Equals(evt.Scope, "CustomerDocument", StringComparison.Ordinal)) return;
            if (evt.EntityId.HasValue && evt.EntityId.Value != _customerId) return;

            Application.Current?.Dispatcher.InvokeAsync(async () =>
            {
                if (!_isDisposed)
                    await RefreshInternalAsync(CancellationToken.None);
            });
        }

        private static byte[] EncodeBitmapSourceToPng(BitmapSource source)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }

        private static CustomerDocumentCategory GuessCategoryFromPath(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            if (name.Contains("teklif") || name.Contains("sozlesme") || name.Contains("sözleşme"))
                return CustomerDocumentCategory.QuoteContract;
            if (name.Contains("fatura") || name.Contains("dekont") || name.Contains("ekstre"))
                return CustomerDocumentCategory.InvoiceReceipt;
            if (name.Contains("servis") || name.Contains("teslim") || name.Contains("fis") || name.Contains("fiş"))
                return CustomerDocumentCategory.ServiceDelivery;
            if (name.Contains("sema") || name.Contains("şema") || name.Contains("proje") || name.Contains("ip") || ext == ".dwg")
                return CustomerDocumentCategory.ProjectSchema;
            if (name.Contains("whatsapp") || name.Contains("onay"))
                return CustomerDocumentCategory.CustomerApproval;
            if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp")
                return CustomerDocumentCategory.DeviceProof;
            return CustomerDocumentCategory.Other;
        }

        private static string GetCategorySymbol(CustomerDocumentCategory category) => category switch
        {
            CustomerDocumentCategory.DeviceProof => "Camera24",
            CustomerDocumentCategory.ProjectSchema => "Diagram24",
            CustomerDocumentCategory.QuoteContract => "DocumentText24",
            CustomerDocumentCategory.ServiceDelivery => "ClipboardCheckmark24",
            CustomerDocumentCategory.InvoiceReceipt => "Receipt24",
            CustomerDocumentCategory.CustomerApproval => "Chat24",
            _ => "Document24"
        };

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
            _debouncedSearch.Dispose();
        }
    }
}
