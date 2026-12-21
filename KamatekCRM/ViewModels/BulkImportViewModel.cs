using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services;
using KamatekCrm.Services.Import;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// 3 Adımlı Toplu Excel/CSV İçe Aktarma Sihirbazı (P4B — 0 ShowDialog).
    /// </summary>
    // @anchor: bulk-import-wizard-vm-p4b
    public partial class BulkImportViewModel : ViewModelBase, IDisposable
    {
        private readonly IBulkImportService _bulkImportService;
        private readonly IDialogService _dialogService;
        private readonly IToastService _toastService;

        private CancellationTokenSource? _cts;
        private bool _disposed;
        private bool _isBusy;
        private BulkImportTarget _selectedTarget = BulkImportTarget.Customers;
        private BulkImportDuplicatePolicy _duplicatePolicy = BulkImportDuplicatePolicy.Skip;
        private string _selectedFilePath = string.Empty;
        private IReadOnlyDictionary<string, string> _currentMapping = new Dictionary<string, string>();
        private IReadOnlyList<BulkImportRowError> _lastErrors = Array.Empty<BulkImportRowError>();

        private int _totalRows;
        private int _validNewCount;
        private int _validUpdateCount;
        private int _skippedCount;
        private int _errorCount;
        private string _commitResultText = string.Empty;

        public ObservableCollection<BulkImportPreviewRow> PreviewRows { get; } = new();

        public BulkImportViewModel(
            IBulkImportService bulkImportService,
            IDialogService dialogService,
            IToastService toastService)
        {
            _bulkImportService = bulkImportService ?? throw new ArgumentNullException(nameof(bulkImportService));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(IsNotBusy));
                    PickAndPreviewFileCommand.NotifyCanExecuteChanged();
                    DownloadTemplateCommand.NotifyCanExecuteChanged();
                    CommitImportCommand.NotifyCanExecuteChanged();
                    ExportErrorsCsvCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool IsNotBusy => !IsBusy;

        public BulkImportTarget SelectedTarget
        {
            get => _selectedTarget;
            set
            {
                if (SetProperty(ref _selectedTarget, value))
                {
                    OnPropertyChanged(nameof(IsCustomersTarget));
                    OnPropertyChanged(nameof(IsSuppliersTarget));
                    OnPropertyChanged(nameof(IsProductsTarget));
                    OnPropertyChanged(nameof(IsOpeningStockTarget));
                }
            }
        }

        public bool IsCustomersTarget => SelectedTarget == BulkImportTarget.Customers;
        public bool IsSuppliersTarget => SelectedTarget == BulkImportTarget.Suppliers;
        public bool IsProductsTarget => SelectedTarget == BulkImportTarget.Products;
        public bool IsOpeningStockTarget => SelectedTarget == BulkImportTarget.OpeningStock;

        public BulkImportDuplicatePolicy DuplicatePolicy
        {
            get => _duplicatePolicy;
            set
            {
                if (SetProperty(ref _duplicatePolicy, value))
                {
                    OnPropertyChanged(nameof(IsSkipPolicy));
                    OnPropertyChanged(nameof(IsUpdatePolicy));
                }
            }
        }

        public bool IsSkipPolicy => DuplicatePolicy == BulkImportDuplicatePolicy.Skip;
        public bool IsUpdatePolicy => DuplicatePolicy == BulkImportDuplicatePolicy.Update;

        public string SelectedFilePath { get => _selectedFilePath; private set => SetProperty(ref _selectedFilePath, value); }
        public int TotalRows { get => _totalRows; private set => SetProperty(ref _totalRows, value); }
        public int ValidNewCount { get => _validNewCount; private set => SetProperty(ref _validNewCount, value); }
        public int ValidUpdateCount { get => _validUpdateCount; private set => SetProperty(ref _validUpdateCount, value); }
        public int SkippedCount { get => _skippedCount; private set => SetProperty(ref _skippedCount, value); }
        public int ErrorCount { get => _errorCount; private set { if (SetProperty(ref _errorCount, value)) OnPropertyChanged(nameof(HasImportErrors)); } }
        public bool HasImportErrors => ErrorCount > 0;
        public string CommitResultText { get => _commitResultText; private set { if (SetProperty(ref _commitResultText, value)) OnPropertyChanged(nameof(HasCommitResult)); } }
        public bool HasCommitResult => !string.IsNullOrWhiteSpace(CommitResultText);

        public void SetInitialTarget(BulkImportTarget target) => SelectedTarget = target;

        private bool CanCommit() => IsNotBusy && !string.IsNullOrWhiteSpace(SelectedFilePath) && (ValidNewCount + ValidUpdateCount) > 0;

        [RelayCommand]
        private void SelectTarget(string? targetKey)
        {
            SelectedTarget = targetKey switch
            {
                "Suppliers" => BulkImportTarget.Suppliers,
                "Products" => BulkImportTarget.Products,
                "OpeningStock" => BulkImportTarget.OpeningStock,
                _ => BulkImportTarget.Customers
            };
        }

        [RelayCommand]
        private void SetDuplicatePolicy(string? policyKey)
        {
            DuplicatePolicy = string.Equals(policyKey, "Update", StringComparison.OrdinalIgnoreCase)
                ? BulkImportDuplicatePolicy.Update
                : BulkImportDuplicatePolicy.Skip;
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task DownloadTemplateAsync()
        {
            var path = await _dialogService.ShowSaveFileDialogAsync(
                "Örnek Excel Şablonu Kaydet",
                "Excel Dosyası (*.xlsx)|*.xlsx",
                $"Kamatek_Sablon_{SelectedTarget}.xlsx");

            if (string.IsNullOrWhiteSpace(path)) return;
            var res = await _bulkImportService.GenerateSampleTemplateAsync(SelectedTarget, path);
            if (res.IsSuccess)
                _toastService.ShowSuccess("Şablon Hazır", Path.GetFileName(path));
            else
                _toastService.ShowError("Şablon Hatası", res.Error ?? "Oluşturulamadı.");
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task PickAndPreviewFileAsync()
        {
            var path = await _dialogService.ShowOpenFileDialogAsync(
                "İçe Aktarılacak Excel / CSV Seçin",
                "Excel & CSV (*.xlsx;*.csv)|*.xlsx;*.csv");

            if (string.IsNullOrWhiteSpace(path)) return;
            await PreviewFileAsync(path);
        }

        public async Task PreviewFileAsync(string path)
        {
            if (_disposed || string.IsNullOrWhiteSpace(path)) return;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            IsBusy = true;
            CommitResultText = string.Empty;
            try
            {
                var res = await _bulkImportService.PreviewAsync(SelectedTarget, path, null, DuplicatePolicy, ct);
                if (ct.IsCancellationRequested || _disposed) return;

                if (res.IsFailure || res.Value is null)
                {
                    _toastService.ShowError("Önizleme Hatası", res.Error ?? "Dosya okunamadı.");
                    return;
                }

                var p = res.Value;
                SelectedFilePath = path;
                _currentMapping = p.SuggestedMapping;
                _lastErrors = p.Errors;
                TotalRows = p.TotalRows;
                ValidNewCount = p.ValidNewCount;
                ValidUpdateCount = p.ValidUpdateCount;
                SkippedCount = p.SkippedDuplicateCount;
                ErrorCount = p.ErrorCount;

                PreviewRows.Clear();
                foreach (var row in p.PreviewRows)
                    PreviewRows.Add(row);

                CommitImportCommand.NotifyCanExecuteChanged();
                ExportErrorsCsvCommand.NotifyCanExecuteChanged();
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                    IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanCommit))]
        private async Task CommitImportAsync()
        {
            if (_disposed || string.IsNullOrWhiteSpace(SelectedFilePath)) return;
            IsBusy = true;
            try
            {
                var res = await _bulkImportService.CommitAsync(
                    SelectedTarget, SelectedFilePath, _currentMapping, DuplicatePolicy, Environment.UserName);

                if (res.IsSuccess && res.Value is not null)
                {
                    var r = res.Value;
                    _lastErrors = r.Errors;
                    ErrorCount = r.ErrorCount;
                    CommitResultText = $"Tamamlandı: +{r.InsertedCount} yeni · ~{r.UpdatedCount} güncellendi · -{r.SkippedCount} atlandı · !{r.ErrorCount} hata";
                    _toastService.ShowSuccess("Toplu Aktarım Tamamlandı", CommitResultText);
                }
                else
                {
                    _toastService.ShowError("Aktarım Hatası", res.Error ?? "Başarısız.");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task ExportErrorsCsvAsync()
        {
            if (_lastErrors.Count == 0) return;
            var path = await _dialogService.ShowSaveFileDialogAsync(
                "Hatalı Satırları CSV Kaydet",
                "CSV Dosyası (*.csv)|*.csv",
                $"HataliSatirlar_{SelectedTarget}_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmm}.csv");

            if (string.IsNullOrWhiteSpace(path)) return;
            var res = await _bulkImportService.ExportErrorsCsvAsync(_lastErrors, path);
            if (res.IsSuccess)
                _toastService.ShowSuccess("Hata Raporu Hazır", Path.GetFileName(path));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cts?.Cancel();
            _cts?.Dispose();
        }
    }
}
