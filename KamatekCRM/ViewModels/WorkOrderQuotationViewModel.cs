using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Events;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Services;
using KamatekCrm.Services;
using KamatekCrm.Views;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Teklif kalemi satırı — miktar/fiyat/iskonto/KDV düzenlenebilir, satır bazlı
    /// net, KDV ve toplam tutarlar anında hesaplanır.
    /// </summary>
    public sealed class QuotationItemRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>Kayıtlı satırın DB kimliği; yeni satırlarda null.</summary>
        public int? SourceId { get; }

        private int? _productId;
        public int? ProductId { get => _productId; set { _productId = value; OnChanged(); } }

        private string _productName;
        public string ProductName { get => _productName; set { _productName = value; OnChanged(); } }

        private decimal _quantity;
        public decimal Quantity
        {
            get => _quantity;
            set { _quantity = Math.Max(0m, value); OnChanged(); }
        }

        private decimal _unitPrice;
        public decimal UnitPrice
        {
            get => _unitPrice;
            set { _unitPrice = Math.Max(0m, value); OnChanged(); }
        }

        private decimal _discountPercent;
        public decimal DiscountPercent
        {
            get => _discountPercent;
            set { _discountPercent = Math.Max(0m, value); OnChanged(); }
        }

        private decimal _taxPercent;
        public decimal TaxPercent
        {
            get => _taxPercent;
            set { _taxPercent = Math.Max(0m, value); OnChanged(); }
        }

        private decimal? _balancedTax;

        /// <summary>Net satır toplamı (iskonto uygulanmış, KDV hariç).</summary>
        public decimal LineNet => FinancialCalculator.RoundMoney(Quantity * UnitPrice * (1m - DiscountPercent / 100m));

        /// <summary>Satır KDV tutarı (satırın kendi oranıyla, Largest Remainder dengeli).</summary>
        public decimal LineTax => _balancedTax ?? FinancialCalculator.RoundMoney(LineNet * TaxPercent / 100m);

        /// <summary>KDV dahil satır toplamı.</summary>
        public decimal LineTotalWithTax => FinancialCalculator.RoundMoney(LineNet + LineTax);

        internal void SetCalculatedTax(decimal tax)
        {
            if (_balancedTax != tax)
            {
                _balancedTax = tax;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LineTax)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LineTotalWithTax)));
            }
        }

        public QuotationItemRow(QuotationItemDto item)
            : this(item.Id, item.ProductId, item.ProductName, item.Quantity,
                   item.UnitPrice, item.DiscountPercent, item.TaxPercent)
        {
        }

        public QuotationItemRow(
            int? sourceId,
            int? productId,
            string productName,
            decimal quantity,
            decimal unitPrice,
            decimal discountPercent,
            decimal taxPercent)
        {
            SourceId = sourceId;
            ProductId = productId;
            _productName = productName;
            _quantity = quantity;
            _unitPrice = unitPrice;
            _discountPercent = discountPercent;
            _taxPercent = taxPercent;
        }

        private void OnChanged()
        {
            _balancedTax = null;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }
    }

    /// <summary>İki teklif revizyonu arasındaki malzeme ve fiyat farkı satırı.</summary>
    public sealed record QuotationRevisionDiffRow(
        string ProductName,
        string ChangeBadge,
        string Detail,
        decimal PriceDelta);

    /// <summary>
    /// İş emri teklif düzenleme ekranı: malzeme ekleme (stok/özel/hizmet), satır
    /// silme/çoğaltma/sıralama, satır bazlı KDV, işçilik, nakliye, açıklamalar,
    /// garanti, teslim süresi ve ödeme şartları.
    /// </summary>
    public partial class WorkOrderQuotationViewModel : ViewModelBase
    {
        private readonly int _jobId;
        private readonly IServiceJobReadService _readService;
        private readonly IServiceJobCommandService _commandService;
        private readonly PdfService _pdfService;
        private readonly IDialogService _dialogService;
        private readonly IToastService _toastService;
        private readonly IWorkOrderIntelligenceService? _intelligenceService;
        private readonly IDomainEventBus? _eventBus;
        private readonly DebouncedSearchController _productSearchDebouncer = new(220);

        private WorkOrderQuotationDto _quotation = null!;

        // ── Hızlı Trigram Ürün Arama + Malzeme Kiti + Revizyon Farkı ──
        public ObservableCollection<QuotationProductLookupDto> QuickProductSearchResults { get; } = new();
        public ObservableCollection<QuickMaterialKitDto> AvailableKits { get; } = new();
        public ObservableCollection<QuotationRevisionDiffRow> RevisionDiffs { get; } = new();

        private string _productSearchText = string.Empty;
        public string ProductSearchText
        {
            get => _productSearchText;
            set
            {
                if (SetProperty(ref _productSearchText, value))
                {
                    _productSearchDebouncer.TriggerAsync(SearchProductsInlineAsync)
                        .SafeFireAndForget("WorkOrderQuotationViewModel.SearchProductsInline");
                }
            }
        }

        public bool HasQuickProductResults => QuickProductSearchResults.Count > 0;

        private QuickMaterialKitDto? _selectedKit;
        public QuickMaterialKitDto? SelectedKit
        {
            get => _selectedKit;
            set
            {
                if (SetProperty(ref _selectedKit, value))
                {
                    ApplySelectedKitCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private string _revisionDiffSummary = string.Empty;
        public string RevisionDiffSummary
        {
            get => _revisionDiffSummary;
            private set => SetProperty(ref _revisionDiffSummary, value);
        }

        public bool HasRevisionDiff => RevisionDiffs.Count > 0;
        private ServiceJobDocumentDto _jobDocument = null!;

        public event Action? RequestClose;
        public event Action? RequestCloseWithSuccess;

        public ObservableCollection<QuotationItemRow> Items { get; } = new();

        public string QuotationNumber { get; private set; } = string.Empty;
        public string StatusDisplay { get; private set; } = string.Empty;
        public string RevisionDisplay { get; private set; } = "Revizyon 0";
        public bool IsEditable { get; private set; } = true;

        /// <summary>Taslak teklif doğrudan düzenlenebildiği için revizyon yalnızca diğer durumlarda açılır.</summary>
        public bool CanCreateRevision { get; private set; }

        /// <summary>"Teklifi Gönder" yalnızca Taslak teklifte anlamlıdır (gönderildi → durum değişir).</summary>
        public bool CanSendQuotation => _quotation is not null && IsEditable && _quotation.Status == QuotationStatus.Draft;

        /// <summary>Kabul edilmiş/reddedilmiş teklif veya geçmiş revizyon görüntülenirken salt okunur mod.</summary>
        public bool IsViewMode { get; private set; }

        /// <summary>Geçmiş bir revizyon görüntülenirken true (güncel kayıt değil).</summary>
        public bool IsViewingHistoricRevision { get; private set; }
        public string ViewingRevisionDisplay { get; private set; } = string.Empty;
        public string ViewModeBannerText { get; private set; } = string.Empty;

        public ObservableCollection<QuotationRevisionSummaryDto> Revisions { get; } = new();
        public QuotationRevisionSummaryDto? SelectedRevision { get; set; }

        private int _currentQuotationId;

        private string _description = string.Empty;
        public string Description { get => _description; set => SetProperty(ref _description, value); }

        private string _warranty = string.Empty;
        public string Warranty { get => _warranty; set => SetProperty(ref _warranty, value); }

        private string _deliveryTime = string.Empty;
        public string DeliveryTime { get => _deliveryTime; set => SetProperty(ref _deliveryTime, value); }

        private string _paymentTerms = string.Empty;
        public string PaymentTerms { get => _paymentTerms; set => SetProperty(ref _paymentTerms, value); }

        private decimal _laborCost;
        public decimal LaborCost { get => _laborCost; set { SetProperty(ref _laborCost, value); RecalculateTotals(); } }

        private decimal _shippingCost;
        public decimal ShippingCost { get => _shippingCost; set { SetProperty(ref _shippingCost, value); RecalculateTotals(); } }

        private decimal _discountAmount;
        public decimal DiscountAmount { get => _discountAmount; set { SetProperty(ref _discountAmount, value); RecalculateTotals(); } }

        /// <summary>Yeni eklenen satırlar için varsayılan KDV oranı (%).</summary>
        private decimal _taxRate = 20m;
        public decimal TaxRate { get => _taxRate; set { SetProperty(ref _taxRate, value); RecalculateTotals(); } }

        /// <summary>Malzeme/hizmet net toplamı (satır bazlı iskonto uygulanmış, KDV hariç).</summary>
        public decimal Subtotal => FinancialCalculator.RoundMoney(Items.Sum(i => i.LineNet));
        public decimal NetTotal => FinancialCalculator.RoundMoney(Subtotal - DiscountAmount + LaborCost + ShippingCost);

        /// <summary>KDV tutarı — satır bazlı oranların toplamı (Largest Remainder dengeli).</summary>
        public decimal TaxAmount => FinancialCalculator.RoundMoney(Items.Sum(i => i.LineTax));
        public decimal TotalAmount => FinancialCalculator.RoundMoney(NetTotal + TaxAmount);

        public WorkOrderQuotationViewModel(
            int jobId,
            IServiceJobReadService readService,
            IServiceJobCommandService commandService,
            PdfService pdfService,
            IDialogService dialogService,
            IToastService toastService,
            IWorkOrderIntelligenceService? intelligenceService = null,
            IDomainEventBus? eventBus = null)
        {
            _jobId = jobId;
            _readService = readService;
            _commandService = commandService;
            _pdfService = pdfService;
            _dialogService = dialogService;
            _toastService = toastService;
            _intelligenceService = intelligenceService;
            _eventBus = eventBus;

            Items.CollectionChanged += (_, _) => RecalculateTotals();
            QuickProductSearchResults.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasQuickProductResults));
            RevisionDiffs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasRevisionDiff));
        }

        public async Task<bool> InitializeAsync()
        {
            var workflow = await _readService.GetWorkOrderWorkflowAsync(_jobId);
            if (workflow.IsFailure || workflow.Value is null || workflow.Value.Quotation is null)
            {
                _toastService.ShowError(workflow.Error ?? "Bu iş emri için teklif bulunamadı.");
                return false;
            }

            var document = await _readService.GetDocumentAsync(_jobId);
            if (document.IsFailure || document.Value is null)
            {
                _toastService.ShowError(document.Error);
                return false;
            }

            _quotation = workflow.Value.Quotation;
            _jobDocument = document.Value;
            _currentQuotationId = _quotation.Id;

            var revisions = await _readService.GetQuotationRevisionsAsync(_jobId);
            if (revisions.IsSuccess && revisions.Value is not null)
            {
                Revisions.Clear();
                foreach (var revision in revisions.Value) Revisions.Add(revision);
            }
            else if (revisions.IsFailure)
            {
                _toastService.ShowError(revisions.Error);
            }

            if (_intelligenceService != null)
            {
                var kitsRes = await _intelligenceService.GetQuickMaterialKitsAsync();
                AvailableKits.Clear();
                if (kitsRes.IsSuccess && kitsRes.Value != null)
                {
                    foreach (var kit in kitsRes.Value)
                    {
                        AvailableKits.Add(kit);
                    }
                }
            }

            bool isJobTerminal = workflow.Value.JobStatus is JobStatus.Completed or JobStatus.Delivered or JobStatus.Cancelled;
            IsEditable = !isJobTerminal && _quotation.Status is QuotationStatus.Draft or QuotationStatus.Sent;
            CanCreateRevision = !isJobTerminal && _quotation.Status != QuotationStatus.Draft;
            IsViewMode = !IsEditable;
            IsViewingHistoricRevision = false;
            ViewingRevisionDisplay = string.Empty;
            UpdateBanner();

            ApplyQuotation(_quotation);
            if (Items.Count == 0 && IsEditable)
            {
                await ImportFromDiscovery();
            }
            return true;
        }

        /// <summary>Ekranda gösterilecek teklifi alanlara uygular (başlangıç, revizyon görüntüleme, güncele dönüş).</summary>
        private void ApplyQuotation(WorkOrderQuotationDto quotation)
        {
            _quotation = quotation;

            QuotationNumber = quotation.QuotationNumber;
            RevisionDisplay = $"Revizyon {quotation.RevisionNumber}";
            StatusDisplay = QuotationStatusLabels.Map(quotation.Status);

            Description = quotation.Description ?? string.Empty;
            Warranty = quotation.Warranty ?? string.Empty;
            DeliveryTime = quotation.DeliveryTime ?? string.Empty;
            PaymentTerms = quotation.PaymentTerms ?? string.Empty;
            LaborCost = quotation.LaborCost;
            ShippingCost = quotation.ShippingCost;
            DiscountAmount = quotation.DiscountAmount;
            TaxRate = quotation.TaxRate;

            Items.Clear();
            foreach (var item in quotation.Items)
            {
                Items.Add(new QuotationItemRow(item));
            }

            OnPropertyChanged(nameof(IsEditable));
            OnPropertyChanged(nameof(CanCreateRevision));
            OnPropertyChanged(nameof(CanSendQuotation));
            OnPropertyChanged(nameof(IsViewMode));
            OnPropertyChanged(nameof(IsViewingHistoricRevision));
            OnPropertyChanged(nameof(ViewingRevisionDisplay));
            OnPropertyChanged(nameof(ViewModeBannerText));
            OnPropertyChanged(nameof(QuotationNumber));
            OnPropertyChanged(nameof(StatusDisplay));
            OnPropertyChanged(nameof(RevisionDisplay));
            RecalculateTotals();
        }

        private void UpdateBanner()
        {
            ViewModeBannerText = IsViewingHistoricRevision
                ? "🕓 Geçmiş revizyon görüntüleniyor (salt okunur). Güncel kayda dönmek için 'Güncel Revizyona Dön' kullanın."
                : IsViewMode
                    ? "🔒 Görüntüleme modu — bu teklif kabul edilmiş/reddedilmiş durumda; değişiklik için yeni revizyon oluşturun."
                    : string.Empty;
            OnPropertyChanged(nameof(ViewModeBannerText));
        }

        private void RecalculateTotals()
        {
            if (Items.Count > 0)
            {
                var inputs = Items.Select(i => new LineCalculationInput(
                    i.SourceId, i.ProductId, i.ProductName, i.Quantity, i.UnitPrice, i.DiscountPercent, i.TaxPercent
                )).ToList();

                var result = FinancialCalculator.CalculateMultiLine(
                    inputs,
                    DiscountAmount,
                    LaborCost,
                    ShippingCost,
                    applyDiscountBeforeTax: false);

                for (int idx = 0; idx < Items.Count && idx < result.Lines.Count; idx++)
                {
                    Items[idx].SetCalculatedTax(result.Lines[idx].TaxAmount);
                }
            }

            OnPropertyChanged(nameof(Subtotal));
            OnPropertyChanged(nameof(NetTotal));
            OnPropertyChanged(nameof(TaxAmount));
            OnPropertyChanged(nameof(TotalAmount));
            SaveCommand.NotifyCanExecuteChanged();
        }

        private bool CanSave() => IsEditable && Items.Any(i => i.Quantity > 0);

        [RelayCommand(CanExecute = nameof(CanSave))]
        private async Task Save()
        {
            if (await SaveQuotationCoreAsync(showToast: true))
            {
                RequestCloseWithSuccess?.Invoke();
            }
        }

        private async Task<bool> SaveQuotationCoreAsync(bool showToast)
        {
            if (!IsEditable)
            {
                _toastService.ShowWarning("Bu teklif düzenlenemez; durum kilidi aktif.");
                return false;
            }

            if (!Items.Any(i => i.Quantity > 0))
            {
                _toastService.ShowWarning("Teklifte en az bir geçerli kalem bulunmalıdır.");
                return false;
            }

            var request = new UpdateWorkOrderQuotationRequest(
                _quotation.Id,
                Description,
                Warranty,
                DeliveryTime,
                PaymentTerms,
                LaborCost,
                ShippingCost,
                DiscountAmount,
                TaxRate,
                Items.Select((i, index) => new QuotationItemInput(
                    i.SourceId, i.ProductId, i.ProductName, i.Quantity,
                    i.UnitPrice, i.DiscountPercent, i.TaxPercent, index)).ToList());

            var result = await _commandService.UpdateQuotationAsync(request);
            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error ?? "Teklif güncellenemedi.");
                return false;
            }

            var refreshed = await _readService.GetQuotationByIdAsync(_quotation.Id);
            if (refreshed.IsSuccess && refreshed.Value is not null)
            {
                _quotation = refreshed.Value;
            }

            if (showToast)
            {
                _toastService.ShowSuccess($"Teklif güncellendi — Genel Toplam: {result.Value.TotalAmount:N2} ₺");
            }

            return true;
        }

        // ── Satır yönetimi ──

        [RelayCommand]
        private async Task AddStockItem()
        {
            if (!IsEditable)
            {
                _toastService.ShowWarning("Bu teklif düzenlenemez; durum kilidi aktif.");
                return;
            }

            var picker = new ProductPickerWindow(async term =>
            {
                var result = await _readService.SearchProductsAsync(term);
                return result.IsSuccess && result.Value is not null ? result.Value : [];
            });
            picker.Owner = Application.Current?.MainWindow;
            if (WpfDialogService.ShowModalWindow(picker) != true || picker.SelectedProduct is null) return;

            var product = picker.SelectedProduct;
            AddRow(
                product.Id,
                product.ProductName,
                product.SalePrice,
                product.StockQuantity);
        }

        [RelayCommand]
        private async Task AddCustomItem()
        {
            if (!IsEditable)
            {
                _toastService.ShowWarning("Bu teklif düzenlenemez; durum kilidi aktif.");
                return;
            }
            string? name = await _dialogService.ShowInputAsync("Özel malzeme adı:", "Özel Malzeme Ekle");
            if (string.IsNullOrWhiteSpace(name)) return;
            AddRow(null, name.Trim(), 0m, null);
        }

        [RelayCommand]
        private async Task AddServiceItem()
        {
            if (!IsEditable)
            {
                _toastService.ShowWarning("Bu teklif düzenlenemez; durum kilidi aktif.");
                return;
            }
            string? name = await _dialogService.ShowInputAsync(
                "Hizmet / işçilik açıklaması:", "Hizmet ve İşçilik Ekle", "İşçilik");
            if (string.IsNullOrWhiteSpace(name)) return;
            AddRow(null, name.Trim(), 0m, null);
        }

        [RelayCommand]
        private void RemoveItem(QuotationItemRow? row)
        {
            if (!IsEditable || row is null) return;
            Items.Remove(row);
            RecalculateTotals();
        }

        [RelayCommand]
        private void DuplicateItem(QuotationItemRow? row)
        {
            if (!IsEditable || row is null) return;
            var copy = new QuotationItemRow(
                null, row.ProductId, row.ProductName, row.Quantity,
                row.UnitPrice, row.DiscountPercent, row.TaxPercent);
            int index = Items.IndexOf(row);
            Items.Insert(index + 1, copy);
            RecalculateTotals();
        }

        [RelayCommand]
        private void MoveItemUp(QuotationItemRow? row)
        {
            if (!IsEditable || row is null) return;
            int index = Items.IndexOf(row);
            if (index <= 0) return;
            Items.Move(index, index - 1);
        }

        [RelayCommand]
        private void MoveItemDown(QuotationItemRow? row)
        {
            if (!IsEditable || row is null) return;
            int index = Items.IndexOf(row);
            if (index < 0 || index >= Items.Count - 1) return;
            Items.Move(index, index + 1);
        }

        private void AddRow(int? productId, string name, decimal unitPrice, int? stockQuantity)
        {
            if (!IsEditable) return;

            var row = new QuotationItemRow(
                null, productId, name, 1, unitPrice, 0m, TaxRate);
            Items.Add(row);

            _toastService.ShowInfo(
                productId.HasValue && stockQuantity is { } stock
                    ? $"'{name}' teklife eklendi (stok: {stock})."
                    : $"'{name}' satırı eklendi.");
            RecalculateTotals();
        }

        [RelayCommand]
        private async Task CreateRevision()
        {
            if (IsViewingHistoricRevision)
            {
                _toastService.ShowWarning("Geçmiş revizyon üzerinden revizyon oluşturulamaz; önce güncel teklife dönün.");
                return;
            }
            if (_quotation.Status == QuotationStatus.Draft)
            {
                _toastService.ShowInfo("Taslak teklif doğrudan düzenlenebilir; revizyon oluşturmaya gerek yok.");
                return;
            }

            var result = await _commandService.CreateRevisionAsync(_quotation.Id, "Kullanıcı");
            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            _eventBus?.Publish(new QuoteRevisedEvent(
                QuoteId: result.Value.NewQuotationId,
                ServiceJobId: _jobId,
                NewRevisionNumber: result.Value.RevisionNumber,
                NewTotalAmount: TotalAmount,
                Reason: "Yeni teklif revizyonu oluşturuldu",
                Actor: App.CurrentUser?.Username ?? "Sistem",
                OccurredAtUtc: DateTime.UtcNow));

            _toastService.ShowSuccess($"Revizyon {result.Value.RevisionNumber} oluşturuldu; önceki sürüm salt okunur arşivlendi.");
            await InitializeAsync();
        }

        [RelayCommand]
        private async Task SendQuotation()
        {
            if (IsViewingHistoricRevision)
            {
                _toastService.ShowWarning("Geçmiş revizyon üzerinde işlem yapılamaz; önce güncel teklife dönün.");
                return;
            }
            if (_quotation.Status == QuotationStatus.Sent)
            {
                _toastService.ShowInfo("Teklif zaten müşteriye gönderilmiş durumda.");
                return;
            }
            if (_quotation.Status != QuotationStatus.Draft)
            {
                _toastService.ShowWarning("Bu teklif gönderilemez; yalnızca taslak teklif gönderilir.");
                return;
            }

            var result = await _commandService.SendQuotationAsync(
                _quotation.Id, App.CurrentUser?.Username ?? "Sistem");
            if (result.IsFailure)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            _toastService.ShowSuccess("Teklif müşteriye gönderildi. Müşteri cevabı (kabul/ret) artık kaydedilebilir.");
            RequestCloseWithSuccess?.Invoke();
        }

        [RelayCommand]
        private async Task Accept()
        {
            if (IsViewingHistoricRevision)
            {
                _toastService.ShowWarning("Geçmiş revizyon üzerinde işlem yapılamaz; önce güncel teklife dönün.");
                return;
            }
            if (_quotation.Status == QuotationStatus.Accepted)
            {
                _toastService.ShowInfo("Teklif zaten kabul edilmiş durumda.");
                return;
            }

            var result = await _commandService.AcceptQuotationAsync(_quotation.Id, "Kullanıcı");
            if (result.IsFailure)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            _toastService.ShowSuccess("Teklif kabul edildi. 'Montaj Yapılacak' aşaması artık kullanılabilir.");
            RequestCloseWithSuccess?.Invoke();
        }

        [RelayCommand]
        private async Task Reject()
        {
            if (IsViewingHistoricRevision)
            {
                _toastService.ShowWarning("Geçmiş revizyon üzerinde işlem yapılamaz; önce güncel teklife dönün.");
                return;
            }
            string? reason = await _dialogService.ShowInputAsync("Red gerekçesi:", "Teklif Reddi", "Fiyat uygun bulunmadı.");
            if (reason is null) return;

            var result = await _commandService.RejectQuotationAsync(_quotation.Id, reason.Trim(), "Kullanıcı");
            if (result.IsFailure)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            _toastService.ShowSuccess("Teklif reddedildi.");
            RequestCloseWithSuccess?.Invoke();
        }

        [RelayCommand]
        private async Task ViewRevision(QuotationRevisionSummaryDto? revision)
        {
            if (revision is null)
            {
                _toastService.ShowInfo("Görüntülemek için listeden bir revizyon seçin.");
                return;
            }

            // Güncel teklif zaten ekranda; onu kilitlemek yanlış olur (taslak/sent düzenlenebilir).
            if (revision.Id == _currentQuotationId)
            {
                _toastService.ShowInfo("Bu zaten güncel teklif; doğrudan düzenleyebilirsiniz.");
                return;
            }

            var result = await _readService.GetQuotationByIdAsync(revision.Id);
            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            IsViewingHistoricRevision = revision.Id != _currentQuotationId;
            IsEditable = false;
            CanCreateRevision = false;
            IsViewMode = true;
            ViewingRevisionDisplay = IsViewingHistoricRevision
                ? $"Revizyon {revision.RevisionNumber} görüntüleniyor"
                : string.Empty;
            UpdateBanner();
            ApplyQuotation(result.Value);
            SaveCommand.NotifyCanExecuteChanged();
            await CompareWithCurrentRevisionAsync(result.Value);
        }

        private async Task SearchProductsInlineAsync(CancellationToken ct)
        {
            var term = _productSearchText?.Trim() ?? string.Empty;
            if (term.Length < 3)
            {
                Application.Current?.Dispatcher.Invoke(() => QuickProductSearchResults.Clear());
                return;
            }

            try
            {
                var res = await _readService.SearchProductsAsync(term, 15, ct);
                if (ct.IsCancellationRequested) return;
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    QuickProductSearchResults.Clear();
                    if (res.IsSuccess && res.Value != null)
                    {
                        foreach (var p in res.Value)
                        {
                            QuickProductSearchResults.Add(p);
                        }
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Debounce iptali normal akış
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Hızlı teklif ürün araması başarısız oldu.");
            }
        }

        [RelayCommand]
        private void AddQuickProduct(QuotationProductLookupDto? product)
        {
            if (!IsEditable || product == null) return;
            var row = new QuotationItemRow(
                sourceId: null,
                productId: product.Id,
                productName: product.ProductName,
                quantity: 1m,
                unitPrice: product.SalePrice,
                discountPercent: 0m,
                taxPercent: TaxRate);
            row.PropertyChanged += (_, _) => RecalculateTotals();
            Items.Add(row);
            ProductSearchText = string.Empty;
            QuickProductSearchResults.Clear();
            _toastService.ShowSuccess($"{product.ProductName} teklife eklendi.");
        }

        private bool CanApplySelectedKit() => IsEditable && SelectedKit != null;

        [RelayCommand(CanExecute = nameof(CanApplySelectedKit))]
        private void ApplySelectedKit()
        {
            if (!IsEditable || SelectedKit == null) return;
            foreach (var kitItem in SelectedKit.Items)
            {
                var row = new QuotationItemRow(
                    sourceId: null,
                    productId: kitItem.ProductId,
                    productName: kitItem.ProductName,
                    quantity: kitItem.Quantity,
                    unitPrice: kitItem.UnitPrice,
                    discountPercent: 0m,
                    taxPercent: TaxRate);
                row.PropertyChanged += (_, _) => RecalculateTotals();
                Items.Add(row);
            }
            _toastService.ShowSuccess($"'{SelectedKit.Name}' paketi ({SelectedKit.Items.Count} kalem) teklife eklendi.");
        }

        [RelayCommand]
        private async Task CompareSelectedRevisionAsync(QuotationRevisionSummaryDto? revision)
        {
            if (revision == null)
            {
                _toastService.ShowInfo("Karşılaştırmak için bir revizyon seçin.");
                return;
            }

            var targetRes = await _readService.GetQuotationByIdAsync(revision.Id);
            if (targetRes.IsFailure || targetRes.Value == null)
            {
                _toastService.ShowError(targetRes.Error ?? "Revizyon yüklenemedi.");
                return;
            }

            await CompareWithCurrentRevisionAsync(targetRes.Value);
        }

        private async Task CompareWithCurrentRevisionAsync(WorkOrderQuotationDto otherRevision)
        {
            RevisionDiffs.Clear();
            var currentRes = await _readService.GetQuotationByIdAsync(_currentQuotationId);
            if (currentRes.IsFailure || currentRes.Value == null)
            {
                RevisionDiffSummary = string.Empty;
                return;
            }

            var current = currentRes.Value;
            if (current.Id == otherRevision.Id)
            {
                RevisionDiffSummary = "Güncel revizyon seçili; fark görmek için önceki bir revizyon seçin.";
                return;
            }

            var oldMap = otherRevision.Items
                .GroupBy(i => i.ProductName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (Qty: g.Sum(x => x.Quantity), Total: g.Sum(x => x.LineTotal)), StringComparer.OrdinalIgnoreCase);

            var newMap = current.Items
                .GroupBy(i => i.ProductName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (Qty: g.Sum(x => x.Quantity), Total: g.Sum(x => x.LineTotal)), StringComparer.OrdinalIgnoreCase);

            foreach (var kv in newMap)
            {
                if (!oldMap.TryGetValue(kv.Key, out var oldVal))
                {
                    RevisionDiffs.Add(new QuotationRevisionDiffRow(kv.Key, "EKLENDİ", $"Miktar: {kv.Value.Qty:N0}", kv.Value.Total));
                }
                else if (oldVal.Qty != kv.Value.Qty || oldVal.Total != kv.Value.Total)
                {
                    var delta = FinancialCalculator.RoundMoney(kv.Value.Total - oldVal.Total);
                    RevisionDiffs.Add(new QuotationRevisionDiffRow(
                        kv.Key,
                        "DEĞİŞTİ",
                        $"Miktar {oldVal.Qty:N0} → {kv.Value.Qty:N0}",
                        delta));
                }
            }

            foreach (var kv in oldMap)
            {
                if (!newMap.ContainsKey(kv.Key))
                {
                    RevisionDiffs.Add(new QuotationRevisionDiffRow(kv.Key, "ÇIKARILDI", $"Eski miktar: {kv.Value.Qty:N0}", -kv.Value.Total));
                }
            }

            var totalDelta = FinancialCalculator.RoundMoney(current.TotalAmount - otherRevision.TotalAmount);
            var sign = totalDelta >= 0 ? "+" : string.Empty;
            RevisionDiffSummary = $"v{otherRevision.RevisionNumber} → v{current.RevisionNumber} Farkı: {sign}{totalDelta:N2} ₺ ({RevisionDiffs.Count} kalem değişikliği)";
        }

        [RelayCommand]
        private async Task BackToCurrent()
        {
            var result = await _readService.GetQuotationByIdAsync(_currentQuotationId);
            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            var quote = result.Value;
            IsEditable = quote.Status is QuotationStatus.Draft or QuotationStatus.Sent;
            CanCreateRevision = quote.Status != QuotationStatus.Draft;
            IsViewingHistoricRevision = false;
            IsViewMode = !IsEditable;
            ViewingRevisionDisplay = string.Empty;
            UpdateBanner();
            ApplyQuotation(quote);
            SaveCommand.NotifyCanExecuteChanged();
        }

        /// <summary>
        /// Kaydetmeden geçerli ekran durumunu (düzenlenmemiş değişiklikler dahil)
        /// geçici bir PDF'e basıp sistem görüntüleyicisinde açar.
        /// </summary>
        [RelayCommand]
        private async Task PreviewPdf()
        {
            try
            {
                var preview = new WorkOrderQuotationDto(
                    _quotation.Id,
                    _quotation.ServiceJobId,
                    _quotation.QuotationNumber,
                    _quotation.Status,
                    _quotation.IssuedDate,
                    _quotation.ValidUntil,
                    Description,
                    Warranty,
                    DeliveryTime,
                    PaymentTerms,
                    LaborCost,
                    ShippingCost,
                    DiscountAmount,
                    TaxRate,
                    TaxAmount,
                    TotalAmount,
                    _quotation.SentDate,
                    _quotation.AcceptedAt,
                    _quotation.RejectedAt,
                    _quotation.RejectionReason,
                    Items.Select(i => new QuotationItemDto(
                        i.SourceId ?? 0, i.ProductId, i.ProductName, i.Quantity,
                        i.UnitPrice, i.DiscountPercent, i.TaxPercent, i.LineNet, 0)).ToList(),
                    _quotation.RevisionNumber,
                    _quotation.ParentQuotationId);

                // Önizleme dosyası bilinçli olarak aynı geçici yola yazılır (her önizleme üzerine yazar);
                // açık görüntüleyici dosyayı okurken silinmemesi için temizlik yapılmaz.
                string filePath = Path.Combine(
                    Path.GetTempPath(), $"KamatekTeklifOnizleme_{_jobId}.pdf");
                _pdfService.GenerateWorkOrderQuotationPdf(preview, _jobDocument, filePath);
                Process.Start(new ProcessStartInfo { FileName = filePath, UseShellExecute = true });
                _toastService.ShowInfo("Önizleme PDF'i açıldı (henüz kaydedilmemiş değişiklikler dahildir).");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Önizleme oluşturulamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task PrintPdf()
        {
            // Düzenlenebilir durumdaysa PDF üretmeden önce ekrandaki son değişiklikleri DB'ye kaydet
            if (IsEditable)
            {
                if (!await SaveQuotationCoreAsync(showToast: false))
                {
                    return;
                }
            }

            var defaultFileName = KamatekCrm.Helpers.WorkOrderPdfFileNameBuilder.Build(_jobDocument, "Fiyat Teklifi");
            var filePath = await _dialogService.ShowSaveFileDialogAsync(
                "Fiyat Teklifini Kaydet",
                "PDF Dosyası (*.pdf)|*.pdf",
                defaultFileName);
            if (string.IsNullOrWhiteSpace(filePath)) return;

            try
            {
                _pdfService.GenerateWorkOrderQuotationPdf(_quotation, _jobDocument, filePath);
                Process.Start(new ProcessStartInfo { FileName = filePath, UseShellExecute = true });
                _toastService.ShowSuccess("Fiyat teklifi kaydedildi ve PDF olarak oluşturuldu.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"PDF oluşturulurken hata: {ex.Message}");
            }
        }

        /// <summary>
        /// Keşif aşamasında girilen malzemeleri güncel ürün fiyatları ve KDV'leriyle teklif kalemlerine aktarır.
        /// </summary>
        [RelayCommand]
        public async Task ImportFromDiscovery()
        {
            if (!IsEditable)
            {
                _toastService.ShowWarning("Bu teklif düzenleme modunda değil.");
                return;
            }

            var workflow = await _readService.GetWorkOrderWorkflowAsync(_jobId);
            if (workflow.IsFailure || workflow.Value?.Discovery is null)
            {
                _toastService.ShowWarning("İş emrine ait keşif raporu veya keşif malzemesi bulunamadı.");
                return;
            }

            var discoveryMaterials = workflow.Value.Discovery.Materials;
            if (discoveryMaterials.Count == 0)
            {
                _toastService.ShowWarning("Keşif raporunda aktarılacak malzeme kalemi yok.");
                return;
            }

            int addedCount = 0;
            foreach (var mat in discoveryMaterials)
            {
                var existing = Items.FirstOrDefault(i => (mat.ProductId.HasValue && i.ProductId == mat.ProductId)
                                                         || string.Equals(i.ProductName, mat.ProductName, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    existing.Quantity += mat.Quantity;
                    addedCount++;
                    continue;
                }

                decimal unitPrice = 0m;
                decimal tax = TaxRate;
                if (mat.ProductId.HasValue)
                {
                    var productLookup = await _readService.SearchProductsAsync(mat.ProductName);
                    var prod = productLookup.IsSuccess && productLookup.Value is not null
                        ? productLookup.Value.FirstOrDefault(p => p.Id == mat.ProductId.Value)
                        : null;
                    if (prod != null)
                    {
                        unitPrice = prod.SalePrice;
                    }
                }

                Items.Add(new QuotationItemRow(
                    null,
                    mat.ProductId,
                    mat.ProductName,
                    mat.Quantity,
                    unitPrice,
                    0m,
                    tax));
                addedCount++;
            }

            RecalculateTotals();
            _toastService.ShowSuccess($"{addedCount} kalem keşiften teklife aktarıldı.");
        }

        [RelayCommand]
        private void Cancel() => RequestClose?.Invoke();
    }
}
