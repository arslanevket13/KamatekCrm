using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels
{
    public sealed partial class InstallmentPreviewRow : ObservableObject
    {
        private readonly Action _onChanged;

        public int Index { get; set; }
        public string IndexLabel => $"Taksit {Index}";

        [ObservableProperty] private DateTime _dueDate;

        private decimal _amount;
        public decimal Amount
        {
            get => _amount;
            set
            {
                if (SetProperty(ref _amount, Math.Max(0m, value)))
                    _onChanged();
            }
        }

        [ObservableProperty] private string _note = string.Empty;

        public InstallmentPreviewRow(int index, DateTime dueDate, decimal amount, Action onChanged)
        {
            Index = index;
            _dueDate = dueDate;
            _amount = amount;
            _onChanged = onChanged;
        }
    }

    public sealed partial class CollectionLineRow : ObservableObject
    {
        private readonly Action _onChanged;

        public static IReadOnlyList<string> MethodOptions { get; } = new[]
        {
            "Nakit",
            "Havale/EFT",
            "Kredi Kartı",
            "Çek",
            "Senet"
        };

        private string _methodLabel = "Nakit";
        public string MethodLabel
        {
            get => _methodLabel;
            set
            {
                if (SetProperty(ref _methodLabel, value))
                {
                    OnPropertyChanged(nameof(MethodCode));
                    OnPropertyChanged(nameof(IsInstrument));
                    _onChanged();
                }
            }
        }

        public string MethodCode => _methodLabel switch
        {
            "Havale/EFT" => "BankTransfer",
            "Kredi Kartı" => "CreditCard",
            "Çek" => "Check",
            "Senet" => "PromissoryNote",
            _ => "Cash"
        };

        public bool IsInstrument => MethodCode is "Check" or "PromissoryNote";

        private decimal _amount;
        public decimal Amount
        {
            get => _amount;
            set
            {
                if (SetProperty(ref _amount, Math.Max(0m, value)))
                    _onChanged();
            }
        }

        [ObservableProperty] private string _referenceNo = string.Empty;
        [ObservableProperty] private string _instrumentDocumentNumber = string.Empty;
        [ObservableProperty] private string _bankName = string.Empty;
        [ObservableProperty] private string _branchName = string.Empty;
        [ObservableProperty] private string _drawerName = string.Empty;
        [ObservableProperty] private DateTime _instrumentDueDate = DateTime.Today.AddDays(30);

        public CollectionLineRow(Action onChanged, decimal initialAmount = 0m)
        {
            _onChanged = onChanged;
            _amount = initialAmount;
        }
    }

    public sealed partial class OpenDebtPickerRow : ObservableObject
    {
        private readonly Action _onChanged;
        public OpenDebtSummaryDto Dto { get; }

        public int TransactionId => Dto.TransactionId;
        public string Description => Dto.Description;
        public decimal RemainingAmount => Dto.RemainingAmount;
        public string DueDateDisplay => Dto.DueDateUtc.ToLocalTime().ToString("dd.MM.yyyy");
        public bool HasOverdue => Dto.OverdueDays > 0;
        public string OverdueText => Dto.OverdueDays > 0 ? $"{Dto.OverdueDays}g gecikmiş" : "Vadesinde";

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (SetProperty(ref _isSelected, value))
                {
                    if (value && _allocatedAmount <= 0m)
                        _allocatedAmount = Dto.RemainingAmount;
                    else if (!value)
                        _allocatedAmount = 0m;
                    OnPropertyChanged(nameof(AllocatedAmount));
                    _onChanged();
                }
            }
        }

        private decimal _allocatedAmount;
        public decimal AllocatedAmount
        {
            get => _allocatedAmount;
            set
            {
                var clamped = Math.Clamp(value, 0m, Dto.RemainingAmount);
                if (SetProperty(ref _allocatedAmount, clamped))
                {
                    if (clamped > 0m && !_isSelected)
                    {
                        _isSelected = true;
                        OnPropertyChanged(nameof(IsSelected));
                    }
                    _onChanged();
                }
            }
        }

        public OpenDebtPickerRow(OpenDebtSummaryDto dto, Action onChanged)
        {
            Dto = dto;
            _onChanged = onChanged;
        }
    }

    // @anchor: customer-finance-drawer-viewmodel
    public sealed partial class CustomerFinanceDrawerViewModel : ObservableObject
    {
        private readonly ICustomerLedgerService _ledgerService;
        private readonly ICustomerDocumentService? _documentService;
        private readonly PdfService? _pdfService;
        private readonly IToastService _toastService;
        private readonly IDialogService? _dialogService;
        private readonly Func<Task> _onLedgerMutatedAsync;
        private readonly Func<(Customer? Customer, List<Transaction> Transactions, decimal Balance)> _snapshotProvider;

        private int _customerId;
        private string _customerName = string.Empty;
        private string _customerPhone = string.Empty;
        private decimal _lastSavedCollectionTotal;

        public IReadOnlyList<string> DownPaymentMethods { get; } = new[] { "Nakit", "Havale/EFT", "Kredi Kartı" };

        public ObservableCollection<CustomerNoteJobOption> CustomerJobOptions { get; } = new();
        public ObservableCollection<InstallmentPreviewRow> InstallmentRows { get; } = new();
        public ObservableCollection<CollectionLineRow> CollectionLines { get; } = new();
        public ObservableCollection<OpenDebtPickerRow> OpenDebtPickers { get; } = new();

        [ObservableProperty] private bool _isOpen;
        [ObservableProperty] private bool _isBusy;

        private bool _isDebtMode = true;
        public bool IsDebtMode
        {
            get => _isDebtMode;
            set
            {
                if (SetProperty(ref _isDebtMode, value))
                {
                    OnPropertyChanged(nameof(IsCollectionMode));
                    OnPropertyChanged(nameof(DrawerTitle));
                    RecalculateLiveMath();
                }
            }
        }

        public bool IsCollectionMode => !IsDebtMode;
        public string DrawerTitle => IsDebtMode ? "Borçlandırma / Taksit Planı" : "Tahsilat & Mahsuplaşma";

        // Canlı Matematik Başlığı
        [ObservableProperty] private decimal _currentBalance;
        [ObservableProperty] private decimal _operationDelta;
        [ObservableProperty] private decimal _projectedBalance;
        [ObservableProperty] private decimal _criticalOverdueAmount;
        public bool HasCriticalRisk => CriticalOverdueAmount > 0m;
        public string CriticalRiskDisplay => $"60+ Gün Gecikmiş Kritik Risk: {CriticalOverdueAmount:N2} ₺";

        // ===== BORÇLANDIRMA ALANLARI =====

        private bool _isInstallmentMode;
        public bool IsInstallmentMode
        {
            get => _isInstallmentMode;
            set
            {
                if (SetProperty(ref _isInstallmentMode, value))
                {
                    if (value && InstallmentRows.Count == 0)
                        RegenerateInstallments();
                    RecalculateLiveMath();
                }
            }
        }

        private decimal _debtTotalAmount;
        public decimal DebtTotalAmount
        {
            get => _debtTotalAmount;
            set
            {
                if (SetProperty(ref _debtTotalAmount, Math.Max(0m, value)))
                {
                    if (IsInstallmentMode) RegenerateInstallments();
                    RecalculateLiveMath();
                }
            }
        }

        private DateTime _debtDueDate = DateTime.Today.AddDays(15);
        public DateTime DebtDueDate
        {
            get => _debtDueDate;
            set => SetProperty(ref _debtDueDate, value);
        }

        [ObservableProperty] private string _debtReferenceNo = string.Empty;
        [ObservableProperty] private string _debtDescription = string.Empty;
        [ObservableProperty] private CustomerNoteJobOption? _selectedDebtJobOption;

        private decimal _downPaymentAmount;
        public decimal DownPaymentAmount
        {
            get => _downPaymentAmount;
            set
            {
                if (SetProperty(ref _downPaymentAmount, Math.Max(0m, value)))
                {
                    if (IsInstallmentMode) RegenerateInstallments();
                    RecalculateLiveMath();
                }
            }
        }

        [ObservableProperty] private string _selectedDownPaymentMethod = "Nakit";

        private int _installmentCount = 3;
        public int InstallmentCount
        {
            get => _installmentCount;
            set
            {
                var clamped = Math.Clamp(value, 2, 24);
                if (SetProperty(ref _installmentCount, clamped) && IsInstallmentMode)
                    RegenerateInstallments();
            }
        }

        private DateTime _firstInstallmentDate = DateTime.Today.AddMonths(1);
        public DateTime FirstInstallmentDate
        {
            get => _firstInstallmentDate;
            set
            {
                if (SetProperty(ref _firstInstallmentDate, value) && IsInstallmentMode)
                    RegenerateInstallments();
            }
        }

        public decimal InstallmentRowsSum => FinancialCalculator.RoundMoney(InstallmentRows.Sum(r => r.Amount));
        public decimal ExpectedFinancedAmount => FinancialCalculator.RoundMoney(Math.Max(0m, DebtTotalAmount - DownPaymentAmount));
        public bool HasInstallmentSumMismatch => IsInstallmentMode && Math.Abs(InstallmentRowsSum - ExpectedFinancedAmount) > 0.01m;
        public string InstallmentSumDisplay => $"Taksit Toplamı: {InstallmentRowsSum:N2} ₺ / Hedef: {ExpectedFinancedAmount:N2} ₺";

        // ===== TAHSİLAT & MAHSUP ALANLARI =====

        private bool _isAutoFifoMode = true;
        public bool IsAutoFifoMode
        {
            get => _isAutoFifoMode;
            set
            {
                if (SetProperty(ref _isAutoFifoMode, value))
                {
                    OnPropertyChanged(nameof(IsManualAllocationMode));
                    RecalculateLiveMath();
                }
            }
        }

        public bool IsManualAllocationMode
        {
            get => !_isAutoFifoMode;
            set => IsAutoFifoMode = !value;
        }

        private decimal _settlementDiscountAmount;
        public decimal SettlementDiscountAmount
        {
            get => _settlementDiscountAmount;
            set
            {
                if (SetProperty(ref _settlementDiscountAmount, Math.Max(0m, value)))
                    RecalculateLiveMath();
            }
        }

        [ObservableProperty] private string _collectionDescription = string.Empty;

        public decimal TotalCollectionLinesAmount => FinancialCalculator.RoundMoney(CollectionLines.Sum(l => l.Amount));
        public decimal TotalOpenDebtsAmount => FinancialCalculator.RoundMoney(OpenDebtPickers.Sum(d => d.RemainingAmount));
        public decimal ProjectedUnallocatedAdvance => FinancialCalculator.RoundMoney(Math.Max(0m, TotalCollectionLinesAmount - TotalOpenDebtsAmount));
        public bool HasUnallocatedAdvance => IsCollectionMode && ProjectedUnallocatedAdvance > 0m;

        // ===== DEKONT / ÇEK FOTOĞRAFI (DMS) =====

        [ObservableProperty] private long? _attachedReceiptDocumentId;
        [ObservableProperty] private string _attachedReceiptFileName = string.Empty;
        public bool HasAttachedReceipt => AttachedReceiptDocumentId.HasValue;

        // ===== KAYIT SONRASI ŞERİT (MAKBUZ PDF + WHATSAPP ÖZETİ) =====

        [ObservableProperty] private bool _isPostSaveBarVisible;
        [ObservableProperty] private string _postSaveSummaryText = string.Empty;
        [ObservableProperty] private bool _isPostSaveWhatsAppOpen;
        [ObservableProperty] private string _postSaveWhatsAppDraft = string.Empty;

        public CustomerFinanceDrawerViewModel(
            ICustomerLedgerService ledgerService,
            ICustomerDocumentService? documentService,
            PdfService? pdfService,
            IToastService toastService,
            IDialogService? dialogService,
            Func<Task> onLedgerMutatedAsync,
            Func<(Customer? Customer, List<Transaction> Transactions, decimal Balance)> snapshotProvider)
        {
            _ledgerService = ledgerService;
            _documentService = documentService;
            _pdfService = pdfService;
            _toastService = toastService;
            _dialogService = dialogService;
            _onLedgerMutatedAsync = onLedgerMutatedAsync;
            _snapshotProvider = snapshotProvider;
        }

        public void OpenForDebt(
            int customerId,
            string customerName,
            string customerPhone,
            decimal currentBalance,
            decimal criticalOverdue,
            IEnumerable<ServiceJob>? recentJobs)
        {
            PrepareCommon(customerId, customerName, customerPhone, currentBalance, criticalOverdue);
            IsDebtMode = true;
            IsInstallmentMode = false;
            DebtTotalAmount = 0m;
            DownPaymentAmount = 0m;
            DebtDueDate = DateTime.Today.AddDays(15);
            FirstInstallmentDate = DateTime.Today.AddMonths(1);
            InstallmentCount = 3;
            DebtReferenceNo = string.Empty;
            DebtDescription = string.Empty;
            InstallmentRows.Clear();

            CustomerJobOptions.Clear();
            CustomerJobOptions.Add(new CustomerNoteJobOption(null, "İş Emri Bağlantısı Yok"));
            if (recentJobs is not null)
            {
                foreach (var j in recentJobs.Take(15))
                {
                    var lbl = !string.IsNullOrWhiteSpace(j.Title)
                        ? $"#TK-{j.Id:D4} · {j.Title}"
                        : $"#TK-{j.Id:D4} · {j.DeviceBrand} {j.DeviceModel}".Trim();
                    CustomerJobOptions.Add(new CustomerNoteJobOption(j.Id, lbl));
                }
            }
            SelectedDebtJobOption = CustomerJobOptions[0];
            IsOpen = true;
            RecalculateLiveMath();
        }

        public void OpenForCollection(
            int customerId,
            string customerName,
            string customerPhone,
            decimal currentBalance,
            decimal criticalOverdue,
            IReadOnlyList<OpenDebtSummaryDto> openDebts,
            int? preselectedDebtId = null)
        {
            PrepareCommon(customerId, customerName, customerPhone, currentBalance, criticalOverdue);
            IsDebtMode = false;
            SettlementDiscountAmount = 0m;
            CollectionDescription = string.Empty;

            OpenDebtPickers.Clear();
            decimal suggestedAmount = 0m;
            foreach (var d in openDebts)
            {
                var row = new OpenDebtPickerRow(d, RecalculateLiveMath);
                if (preselectedDebtId.HasValue && d.TransactionId == preselectedDebtId.Value)
                {
                    row.IsSelected = true;
                    suggestedAmount = d.RemainingAmount;
                }
                OpenDebtPickers.Add(row);
            }

            IsAutoFifoMode = !preselectedDebtId.HasValue;
            if (suggestedAmount <= 0m && currentBalance > 0m)
                suggestedAmount = currentBalance;

            CollectionLines.Clear();
            CollectionLines.Add(new CollectionLineRow(RecalculateLiveMath, suggestedAmount)
            {
                DrawerName = customerName
            });

            IsOpen = true;
            RecalculateLiveMath();
        }

        private void PrepareCommon(int customerId, string customerName, string customerPhone, decimal currentBalance, decimal criticalOverdue)
        {
            _customerId = customerId;
            _customerName = customerName;
            _customerPhone = customerPhone;
            CurrentBalance = currentBalance;
            CriticalOverdueAmount = criticalOverdue;
            OnPropertyChanged(nameof(HasCriticalRisk));
            OnPropertyChanged(nameof(CriticalRiskDisplay));

            AttachedReceiptDocumentId = null;
            AttachedReceiptFileName = string.Empty;
            OnPropertyChanged(nameof(HasAttachedReceipt));
            IsPostSaveBarVisible = false;
            IsPostSaveWhatsAppOpen = false;
            PostSaveSummaryText = string.Empty;
        }

        [RelayCommand]
        private void CloseDrawer()
        {
            IsOpen = false;
            IsPostSaveBarVisible = false;
            IsPostSaveWhatsAppOpen = false;
        }

        [RelayCommand]
        private void SetDueDateOffset(object? daysParam)
        {
            if (int.TryParse(daysParam?.ToString(), out var days))
                DebtDueDate = DateTime.Today.AddDays(days);
        }

        [RelayCommand]
        private void RegenerateInstallments()
        {
            InstallmentRows.Clear();
            var financed = ExpectedFinancedAmount;
            if (financed <= 0m || InstallmentCount < 2)
            {
                RecalculateLiveMath();
                return;
            }

            var basePart = FinancialCalculator.RoundMoney(Math.Floor((financed / InstallmentCount) * 100m) / 100m);
            decimal running = 0m;
            for (int i = 0; i < InstallmentCount; i++)
            {
                var isLast = i == InstallmentCount - 1;
                var amt = isLast ? FinancialCalculator.RoundMoney(financed - running) : basePart;
                running = FinancialCalculator.RoundMoney(running + amt);
                InstallmentRows.Add(new InstallmentPreviewRow(i + 1, FirstInstallmentDate.AddMonths(i), amt, RecalculateLiveMath));
            }

            RecalculateLiveMath();
        }

        [RelayCommand]
        private void AddCollectionLine()
        {
            CollectionLines.Add(new CollectionLineRow(RecalculateLiveMath, 0m) { DrawerName = _customerName });
            RecalculateLiveMath();
        }

        [RelayCommand]
        private void RemoveCollectionLine(CollectionLineRow? row)
        {
            if (row is null || CollectionLines.Count <= 1) return;
            CollectionLines.Remove(row);
            RecalculateLiveMath();
        }

        [RelayCommand]
        private async Task AttachReceiptFileAsync()
        {
            if (IsBusy || _customerId <= 0 || _documentService is null || _dialogService is null) return;
            var path = await _dialogService.ShowOpenFileDialogAsync(
                "Dekont / Çek Fotoğrafı Seç",
                "Görsel ve PDF|*.jpg;*.jpeg;*.png;*.webp;*.pdf|Tüm Dosyalar|*.*");
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

            IsBusy = true;
            try
            {
                var bytes = await File.ReadAllBytesAsync(path);
                await UploadReceiptBytesCoreAsync(bytes, Path.GetFileName(path));
            }
            finally
            {
                IsBusy = false;
            }
        }

        public async Task PasteReceiptImageFromClipboardAsync()
        {
            if (!IsOpen || IsBusy || _customerId <= 0 || _documentService is null || !Clipboard.ContainsImage())
                return;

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

                await UploadReceiptBytesCoreAsync(pngBytes, $"dekont_pano_{DateTime.UtcNow:yyyyMMdd_HHmmss}.png");
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task UploadReceiptBytesCoreAsync(byte[] bytes, string fileName)
        {
            if (_documentService is null) return;
            var res = await _documentService.UploadBytesAsync(
                new CustomerDocumentUploadRequest
                {
                    CustomerId = _customerId,
                    Category = CustomerDocumentCategory.InvoiceReceipt,
                    Title = Path.GetFileNameWithoutExtension(fileName),
                    Tags = "#tahsilat,#dekont",
                    SourceModule = "CustomerLedger",
                    SourceEntityType = "Customer",
                    SourceEntityId = _customerId,
                    CapturedByOverride = App.CurrentUser?.Username ?? "Sistem"
                },
                bytes,
                fileName);

            if (res.IsFailure || res.Value is null)
            {
                _toastService.ShowWarning("Uyarı", res.Error);
                return;
            }

            AttachedReceiptDocumentId = res.Value.Document.Id;
            AttachedReceiptFileName = res.Value.Document.OriginalFileName;
            OnPropertyChanged(nameof(HasAttachedReceipt));
            _toastService.ShowSuccess("Dekont DMS arşivine yüklendi ve işleme bağlandı.");
        }

        [RelayCommand]
        private void ClearAttachedReceipt()
        {
            AttachedReceiptDocumentId = null;
            AttachedReceiptFileName = string.Empty;
            OnPropertyChanged(nameof(HasAttachedReceipt));
        }

        private bool CanSaveDebt() =>
            !IsBusy && IsDebtMode && _customerId > 0 && DebtTotalAmount > 0m && !HasInstallmentSumMismatch;

        [RelayCommand(CanExecute = nameof(CanSaveDebt))]
        private async Task SaveDebtAsync()
        {
            if (!CanSaveDebt()) return;
            IsBusy = true;
            SaveDebtCommand.NotifyCanExecuteChanged();
            try
            {
                var downMethodCode = SelectedDownPaymentMethod switch
                {
                    "Havale/EFT" => "BankTransfer",
                    "Kredi Kartı" => "CreditCard",
                    _ => "Cash"
                };

                var customSchedule = IsInstallmentMode && InstallmentRows.Count > 0
                    ? InstallmentRows.Select(r => new InstallmentScheduleInput(
                        DateTime.SpecifyKind(r.DueDate.Date, DateTimeKind.Local).ToUniversalTime(),
                        r.Amount,
                        r.Note)).ToList()
                    : null;

                var res = await _ledgerService.AddDebtOrInstallmentPlanAsync(new CreateDebtRequest
                {
                    CustomerId = _customerId,
                    TotalAmount = DebtTotalAmount,
                    DueDateUtc = DateTime.SpecifyKind(DebtDueDate.Date, DateTimeKind.Local).ToUniversalTime(),
                    Description = string.IsNullOrWhiteSpace(DebtDescription) ? "Cari Borçlandırma" : DebtDescription.Trim(),
                    ReferenceNo = DebtReferenceNo,
                    ServiceJobId = SelectedDebtJobOption?.JobId,
                    ReceiptDocumentId = AttachedReceiptDocumentId,
                    InstallmentCount = IsInstallmentMode ? InstallmentRows.Count : 1,
                    DownPaymentAmount = IsInstallmentMode ? DownPaymentAmount : 0m,
                    DownPaymentMethodCode = downMethodCode,
                    CustomInstallments = customSchedule,
                    PerformedBy = App.CurrentUser?.Username ?? "Sistem"
                });

                if (res.IsFailure)
                {
                    _toastService.ShowError("Hata", res.Error);
                    return;
                }

                await _onLedgerMutatedAsync();
                _toastService.ShowSuccess(IsInstallmentMode
                    ? $"{DebtTotalAmount:N2} ₺ tutarında {InstallmentRows.Count} taksitli borç planı kaydedildi."
                    : $"{DebtTotalAmount:N2} ₺ cari borç kaydedildi.");
                IsOpen = false;
            }
            finally
            {
                IsBusy = false;
                SaveDebtCommand.NotifyCanExecuteChanged();
            }
        }

        private bool CanSaveCollection() =>
            !IsBusy && IsCollectionMode && _customerId > 0 && TotalCollectionLinesAmount > 0m;

        [RelayCommand(CanExecute = nameof(CanSaveCollection))]
        private async Task SaveCollectionAsync()
        {
            if (!CanSaveCollection()) return;
            IsBusy = true;
            SaveCollectionCommand.NotifyCanExecuteChanged();
            try
            {
                var lines = CollectionLines.Select(l => new CollectionLineInput
                {
                    PaymentMethodCode = l.MethodCode,
                    Amount = l.Amount,
                    ReferenceNo = l.ReferenceNo,
                    InstrumentDocumentNumber = l.IsInstrument ? l.InstrumentDocumentNumber : null,
                    BankName = l.IsInstrument ? l.BankName : null,
                    BranchName = l.IsInstrument ? l.BranchName : null,
                    DrawerName = l.IsInstrument ? l.DrawerName : null,
                    InstrumentDueDateUtc = l.IsInstrument
                        ? DateTime.SpecifyKind(l.InstrumentDueDate.Date, DateTimeKind.Local).ToUniversalTime()
                        : null,
                    ReceiptDocumentId = AttachedReceiptDocumentId
                }).ToList();

                var manualAllocations = IsManualAllocationMode
                    ? OpenDebtPickers
                        .Where(d => d.IsSelected && d.AllocatedAmount > 0m)
                        .Select(d => new DebtAllocationInput(d.TransactionId, d.AllocatedAmount))
                        .ToList()
                    : null;

                var res = await _ledgerService.RecordCollectionAsync(new RecordCollectionRequest
                {
                    CustomerId = _customerId,
                    Lines = lines,
                    AllocationMode = IsManualAllocationMode ? LedgerAllocationMode.ManualSelection : LedgerAllocationMode.AutoFifo,
                    ManualAllocations = manualAllocations,
                    SettlementDiscountAmount = SettlementDiscountAmount,
                    Description = CollectionDescription,
                    ReceiptDocumentId = AttachedReceiptDocumentId,
                    PerformedBy = App.CurrentUser?.Username ?? "Sistem"
                });

                if (res.IsFailure || res.Value is null)
                {
                    _toastService.ShowError("Hata", res.Error);
                    return;
                }

                _lastSavedCollectionTotal = res.Value.TotalCollected;
                await _onLedgerMutatedAsync();

                var snapshot = _snapshotProvider();
                CurrentBalance = snapshot.Balance;
                PostSaveSummaryText = $"Tahsilat Kaydedildi: {res.Value.TotalCollected:N2} ₺ · Güncel Bakiye: {snapshot.Balance:N2} ₺";
                IsPostSaveBarVisible = true;
                _toastService.ShowSuccess(PostSaveSummaryText);
            }
            finally
            {
                IsBusy = false;
                SaveCollectionCommand.NotifyCanExecuteChanged();
            }
        }

        [RelayCommand]
        private async Task ArchiveAndOpenReceiptPdfAsync()
        {
            if (_pdfService is null)
            {
                _toastService.ShowWarning("Uyarı", "PDF servisi kullanılamıyor.");
                return;
            }

            var snapshot = _snapshotProvider();
            if (snapshot.Customer is null) return;

            try
            {
                var fileName = $"TahsilatMakbuzu_{_customerId}_{DateTime.UtcNow:yyyyMMdd_HHmmss}.pdf";
                var tempPath = Path.Combine(Path.GetTempPath(), fileName);
                _pdfService.GenerateCustomerStatement(snapshot.Customer, snapshot.Transactions, snapshot.Balance, tempPath);

                string openPath = tempPath;
                if (_documentService is not null && File.Exists(tempPath))
                {
                    var bytes = await File.ReadAllBytesAsync(tempPath);
                    var upload = await _documentService.UploadBytesAsync(
                        new CustomerDocumentUploadRequest
                        {
                            CustomerId = _customerId,
                            Category = CustomerDocumentCategory.InvoiceReceipt,
                            Title = $"Tahsilat Makbuzu ({_lastSavedCollectionTotal:N2} TL)",
                            Tags = "#tahsilat,#makbuz",
                            SourceModule = "CustomerLedger",
                            SourceEntityType = "Customer",
                            SourceEntityId = _customerId,
                            CapturedByOverride = App.CurrentUser?.Username ?? "Sistem"
                        },
                        bytes,
                        fileName);

                    if (upload.IsSuccess && upload.Value is not null)
                    {
                        var resolved = _documentService.ResolveFullPath(upload.Value.Document.RelativePath);
                        if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
                            openPath = resolved;
                    }
                }

                Process.Start(new ProcessStartInfo(openPath) { UseShellExecute = true });
                _toastService.ShowSuccess("Makbuz PDF oluşturuldu ve DMS arşivine kaydedildi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError("Hata", $"Makbuz PDF oluşturulamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private void TogglePostSaveWhatsApp()
        {
            if (!IsPostSaveWhatsAppOpen)
            {
                var snapshot = _snapshotProvider();
                PostSaveWhatsAppDraft =
                    $"Merhaba {_customerName}, {_lastSavedCollectionTotal:N2} TL tutarındaki ödemeniz hesabınıza işlenmiştir. " +
                    $"Güncel cari bakiyeniz: {snapshot.Balance:N2} TL. Teşekkür ederiz.";
            }
            IsPostSaveWhatsAppOpen = !IsPostSaveWhatsAppOpen;
        }

        [RelayCommand]
        private void ConfirmOpenPostSaveWhatsApp()
        {
            var normalized = CustomerValidationHelper.NormalizePhoneNumber(_customerPhone);
            var e164 = normalized.Length == 11 && normalized.StartsWith("0", StringComparison.Ordinal)
                ? "9" + normalized
                : normalized;

            if (string.IsNullOrWhiteSpace(e164) || e164.Length < 10)
            {
                _toastService.ShowWarning("Uyarı", "WhatsApp özeti için geçerli müşteri telefonu bulunamadı.");
                return;
            }

            var url = $"https://wa.me/{e164}?text={Uri.EscapeDataString(PostSaveWhatsAppDraft ?? string.Empty)}";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            IsPostSaveWhatsAppOpen = false;
        }

        private void RecalculateLiveMath()
        {
            if (IsDebtMode)
            {
                var netDebtDelta = IsInstallmentMode
                    ? FinancialCalculator.RoundMoney(Math.Max(0m, DebtTotalAmount - DownPaymentAmount))
                    : FinancialCalculator.RoundMoney(DebtTotalAmount);
                OperationDelta = netDebtDelta;
                ProjectedBalance = FinancialCalculator.RoundMoney(CurrentBalance + netDebtDelta);
            }
            else
            {
                var creditDelta = FinancialCalculator.RoundMoney(TotalCollectionLinesAmount + SettlementDiscountAmount);
                OperationDelta = -creditDelta;
                ProjectedBalance = FinancialCalculator.RoundMoney(CurrentBalance - creditDelta);
            }

            OnPropertyChanged(nameof(InstallmentRowsSum));
            OnPropertyChanged(nameof(ExpectedFinancedAmount));
            OnPropertyChanged(nameof(HasInstallmentSumMismatch));
            OnPropertyChanged(nameof(InstallmentSumDisplay));
            OnPropertyChanged(nameof(TotalCollectionLinesAmount));
            OnPropertyChanged(nameof(ProjectedUnallocatedAdvance));
            OnPropertyChanged(nameof(HasUnallocatedAdvance));

            SaveDebtCommand.NotifyCanExecuteChanged();
            SaveCollectionCommand.NotifyCanExecuteChanged();
        }
    }
}
