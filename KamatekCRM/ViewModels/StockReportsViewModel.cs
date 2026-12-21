using KamatekCrm.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Services.Domain;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Stok Hareketleri Raporlama ViewModel
    /// </summary>
    public partial class StockReportsViewModel : ObservableObject
    {
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IApplicationAuthorizationService? _authorizationService;
        private readonly IInventoryDomainService? _inventoryDomainService;
        private readonly IPurchasingCommandService? _purchasingCommandService;
        private readonly IToastService? _toastService;

        public bool CanViewCost => _authorizationService?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;

        // Filtreler
        [ObservableProperty] private DateTime? _startDate;
        [ObservableProperty] private DateTime? _endDate;
        [ObservableProperty] private StockTransactionType? _selectedTransactionType;
        [ObservableProperty] private Product? _selectedProduct;
        [ObservableProperty] private Warehouse? _selectedWarehouse;
        [ObservableProperty] private string _statusMessage = string.Empty;
        [ObservableProperty] private bool _isLoading;

        // Koleksiyonlar
        public ObservableCollection<StockTransactionReportItem> Transactions { get; set; }
        public ObservableCollection<CriticalStockReportItem> CriticalStockItems { get; set; } = new();
        public ObservableCollection<DeadStockReportItem> DeadStockItems { get; set; } = new();
        public ObservableCollection<BurnRateReorderSuggestion> BurnRateSuggestions { get; } = new();
        public ObservableCollection<Warehouse> Warehouses { get; set; }
        public ObservableCollection<Product> Products { get; set; }
        public ObservableCollection<TransactionTypeItem> TransactionTypes { get; set; }

        #region Summary Properties

        [ObservableProperty] private int _totalIn;
        [ObservableProperty] private int _totalOut;
        [ObservableProperty] private int _transactionCount;

        public int NetChange => TotalIn - TotalOut;

        [ObservableProperty] private int _criticalStockCount;
        [ObservableProperty] private int _deadStockCount;
        [ObservableProperty] private decimal _deadStockTotalValue;
        [ObservableProperty] private decimal _totalInventoryValuation;

        #endregion

        public StockReportsViewModel(
            IDbContextFactory<AppDbContext> dbContextFactory,
            IApplicationAuthorizationService? authorizationService = null,
            IInventoryDomainService? inventoryDomainService = null,
            IPurchasingCommandService? purchasingCommandService = null,
            IToastService? toastService = null)
        {
            _dbContextFactory = dbContextFactory;
            _authorizationService = authorizationService;
            _inventoryDomainService = inventoryDomainService;
            _purchasingCommandService = purchasingCommandService;
            _toastService = toastService;

            Transactions = new ObservableCollection<StockTransactionReportItem>();
            Warehouses = new ObservableCollection<Warehouse>();
            Products = new ObservableCollection<Product>();

            TransactionTypes = new ObservableCollection<TransactionTypeItem>
            {
                new() { Type = null, DisplayName = "Tümü" },
                new() { Type = StockTransactionType.OpeningStock, DisplayName = "Açılış / Devir Stoğu" },
                new() { Type = StockTransactionType.Purchase, DisplayName = "Satınalma" },
                new() { Type = StockTransactionType.Sale, DisplayName = "Satış" },
                new() { Type = StockTransactionType.ServiceUsage, DisplayName = "Servis Kullanımı" },
                new() { Type = StockTransactionType.Transfer, DisplayName = "Transfer" },
                new() { Type = StockTransactionType.AdjustmentPlus, DisplayName = "Sayım / Düzeltme Fazlası" },
                new() { Type = StockTransactionType.AdjustmentMinus, DisplayName = "Sayım / Düzeltme Eksiği" },
                new() { Type = StockTransactionType.ReturnToSupplier, DisplayName = "Tedarikçiye İade" },
                new() { Type = StockTransactionType.ReturnFromCustomer, DisplayName = "Müşteriden İade" }
            };

            // Varsayılan tarih aralığı: Son 30 gün
            StartDate = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc).AddDays(-30);
            EndDate = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);

            // İlk yükleme (asenkron — 500k ölçek uyumlu)
            InitializeFiltersAsync().SafeFireAndForget("StockReportsViewModel.InitializeFiltersAsync");
            SearchAsync().SafeFireAndForget("StockReportsViewModel.SearchAsync");
            RefreshStockAnalysisAsync().SafeFireAndForget("StockReportsViewModel.RefreshStockAnalysisAsync");
        }

        private async Task InitializeFiltersAsync()
        {
            try
            {
                await using var context = await _dbContextFactory.CreateDbContextAsync();
                var warehouses = await context.Warehouses.AsNoTracking()
                    .OrderBy(w => w.Name)
                    .Take(200)
                    .ToListAsync();
                var products = await context.Products.AsNoTracking()
                    .OrderBy(p => p.ProductName)
                    .Take(200)
                    .ToListAsync();

                Warehouses.Clear();
                foreach (var w in warehouses) Warehouses.Add(w);

                Products.Clear();
                foreach (var p in products) Products.Add(p);
            }
            catch (Exception ex)
            {
                StatusMessage = $"Filtreler yüklenirken hata: {ex.Message}";
            }
        }

        /// <summary>
        /// Filtrelere göre stok hareketlerini sorgular
        /// </summary>
        [RelayCommand]
        private async Task Search()
        {
            await SearchAsync();
        }

        private async Task SearchAsync()
        {
            IsLoading = true;
            Transactions.Clear();

            try
            {
                await using var context = await _dbContextFactory.CreateDbContextAsync();
                var query = context.StockTransactions.AsNoTracking()
                    .Include(t => t.Product)
                    .Include(t => t.SourceWarehouse)
                    .Include(t => t.TargetWarehouse)
                    .AsQueryable();

                // Tarih filtreleri (PostgreSQL timestamptz uyumlu UTC)
                if (StartDate.HasValue)
                {
                    var startUtc = StartDate.Value.Kind == DateTimeKind.Utc
                        ? StartDate.Value
                        : DateTime.SpecifyKind(StartDate.Value.Date, DateTimeKind.Utc);
                    query = query.Where(t => t.Date >= startUtc);
                }

                if (EndDate.HasValue)
                {
                    var endUtc = EndDate.Value.Kind == DateTimeKind.Utc
                        ? EndDate.Value
                        : DateTime.SpecifyKind(EndDate.Value.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Utc);
                    query = query.Where(t => t.Date <= endUtc);
                }

                // İşlem tipi filtresi
                if (SelectedTransactionType.HasValue)
                    query = query.Where(t => t.TransactionType == SelectedTransactionType.Value);

                // Ürün filtresi
                if (SelectedProduct != null)
                    query = query.Where(t => t.ProductId == SelectedProduct.Id);

                // Depo filtresi (kaynak veya hedef)
                if (SelectedWarehouse != null)
                    query = query.Where(t => t.SourceWarehouseId == SelectedWarehouse.Id ||
                                             t.TargetWarehouseId == SelectedWarehouse.Id);

                // Sonuçları getir ve dönüştür
                var results = await query
                    .OrderByDescending(t => t.Date)
                    .ThenByDescending(t => t.Id)
                    .Take(500)
                    .ToListAsync();

                foreach (var tx in results)
                {
                    Transactions.Add(new StockTransactionReportItem
                    {
                        Id = tx.Id,
                        Date = tx.Date,
                        TransactionType = tx.TransactionType,
                        TransactionTypeName = GetTransactionTypeName(tx.TransactionType),
                        ProductCode = tx.Product?.SKU ?? $"P-{tx.ProductId:D4}",
                        ProductName = tx.Product?.ProductName ?? "Bilinmeyen Ürün",
                        SourceWarehouseName = tx.SourceWarehouse?.Name ?? "-",
                        TargetWarehouseName = tx.TargetWarehouse?.Name ?? "-",
                        Quantity = tx.Quantity,
                        UnitCost = tx.UnitCost,
                        ReferenceId = tx.ReferenceId ?? "-",
                        Description = tx.Description ?? "",
                        IsIncoming = IsIncomingTransaction(tx.TransactionType)
                    });
                }

                // Özet hesaplamaları
                CalculateSummaries(results);

                TransactionCount = Transactions.Count;
                StatusMessage = $"{TransactionCount} kayıt bulundu.";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Hata: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }
        }

        /// <summary>
        /// Kritik stoklar, önerilen sipariş miktarları ve son 90 gün hareketsiz (dead) stok analizini
        /// 500k ürün ölçeğinde SQL filtreleme ve agregasyon ile hesaplar.
        /// </summary>
        [RelayCommand]
        public async Task RefreshStockAnalysisAsync()
        {
            try
            {
                await using var context = await _dbContextFactory.CreateDbContextAsync();

                // Açık satın alma siparişi bekleyen ürün ID'leri (MinStockLevel == 0 olsa bile izlenir)
                var openPoProductIds = await context.PurchaseOrderItems.AsNoTracking()
                    .Where(i => i.ProductId.HasValue &&
                                i.PurchaseOrder != null &&
                                (i.PurchaseOrder.Status == PurchaseStatus.Pending ||
                                 i.PurchaseOrder.Status == PurchaseStatus.Ordered ||
                                 i.PurchaseOrder.Status == PurchaseStatus.PartiallyReceived))
                    .Select(i => i.ProductId!.Value)
                    .Distinct()
                    .ToListAsync();

                // 1. Kritik Stok Analizi (SQL filtreli — MinStockLevel == 0 ama tükenen veya açık PO bekleyenler dahil)
                var criticalQuery = context.Products.AsNoTracking()
                    .Where(p =>
                        (p.MinStockLevel > 0 && p.TotalStockQuantity <= p.MinStockLevel) ||
                        (p.MinStockLevel == 0 && (p.TotalStockQuantity <= 0 || openPoProductIds.Contains(p.Id))));

                CriticalStockCount = await criticalQuery.CountAsync();
                var criticals = await criticalQuery
                    .OrderBy(p => p.TotalStockQuantity)
                    .ThenBy(p => p.ProductName)
                    .Take(200)
                    .Select(p => new
                    {
                        p.Id,
                        p.SKU,
                        p.ProductName,
                        p.TotalStockQuantity,
                        p.MinStockLevel,
                        p.PurchasePrice
                    })
                    .ToListAsync();

                CriticalStockItems.Clear();
                foreach (var p in criticals)
                {
                    int targetFloor = p.MinStockLevel > 0 ? p.MinStockLevel : 5;
                    int suggestedQty = Math.Max(1, (targetFloor * 2) - Math.Max(0, p.TotalStockQuantity));
                    CriticalStockItems.Add(new CriticalStockReportItem
                    {
                        ProductId = p.Id,
                        ProductCode = p.SKU,
                        ProductName = p.ProductName,
                        CurrentStock = p.TotalStockQuantity,
                        MinStockLevel = p.MinStockLevel,
                        SuggestedOrderQuantity = suggestedQty,
                        UnitCost = p.PurchasePrice,
                        EstimatedCost = suggestedQty * p.PurchasePrice
                    });
                }

                // 2. Hareketsiz (Dead) Stok Analizi (Son 90 gün — SQL filtreli + SQL agregasyon)
                DeadStockItems.Clear();
                var nowUtc = DateTime.UtcNow;
                var cutoffDate = nowUtc.AddDays(-90);

                var outgoingTxTypes = new[]
                {
                    StockTransactionType.Sale,
                    StockTransactionType.ServiceUsage,
                    StockTransactionType.AdjustmentMinus,
                    StockTransactionType.ReturnToSupplier
                };

                var recentActiveProductIds = await context.StockTransactions.AsNoTracking()
                    .Where(t => t.ProductId.HasValue &&
                                t.Date >= cutoffDate &&
                                outgoingTxTypes.Contains(t.TransactionType))
                    .Select(t => t.ProductId!.Value)
                    .Distinct()
                    .ToListAsync();

                var deadQuery = context.Products.AsNoTracking()
                    .Where(p => p.TotalStockQuantity > 0 && !recentActiveProductIds.Contains(p.Id));

                DeadStockCount = await deadQuery.CountAsync();
                DeadStockTotalValue = await deadQuery
                    .SumAsync(p => (decimal?)(p.TotalStockQuantity * p.PurchasePrice)) ?? 0m;

                var deadCandidates = await deadQuery
                    .OrderByDescending(p => p.TotalStockQuantity * p.PurchasePrice)
                    .Take(200)
                    .Select(p => new
                    {
                        p.Id,
                        p.SKU,
                        p.ProductName,
                        p.TotalStockQuantity,
                        p.PurchasePrice
                    })
                    .ToListAsync();

                var deadIds = deadCandidates.Select(d => d.Id).ToList();
                var lastOutgoingByDeadProduct = deadIds.Count > 0
                    ? await context.StockTransactions.AsNoTracking()
                        .Where(t => t.ProductId.HasValue &&
                                    deadIds.Contains(t.ProductId.Value) &&
                                    outgoingTxTypes.Contains(t.TransactionType))
                        .GroupBy(t => t.ProductId!.Value)
                        .Select(g => new { ProductId = g.Key, LastDate = g.Max(t => t.Date) })
                        .ToDictionaryAsync(x => x.ProductId, x => (DateTime?)x.LastDate)
                    : new Dictionary<int, DateTime?>();

                foreach (var p in deadCandidates)
                {
                    lastOutgoingByDeadProduct.TryGetValue(p.Id, out var lastTxDate);

                    int daysWithoutMovement = lastTxDate.HasValue
                        ? (int)(nowUtc - lastTxDate.Value).TotalDays
                        : 90;

                    decimal itemValue = Math.Max(0, p.TotalStockQuantity) * p.PurchasePrice;

                    DeadStockItems.Add(new DeadStockReportItem
                    {
                        ProductId = p.Id,
                        ProductCode = p.SKU,
                        ProductName = p.ProductName,
                        CurrentStock = p.TotalStockQuantity,
                        UnitCost = p.PurchasePrice,
                        TotalValue = itemValue,
                        LastOutgoingDate = lastTxDate,
                        DaysWithoutMovement = Math.Max(90, daysWithoutMovement)
                    });
                }

                // 3. Negatif stok korumalı toplam envanter maliyet değerlemesi (SQL Sum)
                TotalInventoryValuation = await context.Products.AsNoTracking()
                    .Where(p => p.TotalStockQuantity > 0)
                    .SumAsync(p => (decimal?)(p.TotalStockQuantity * p.PurchasePrice)) ?? 0m;

                // 4. 0-LLM Tükenme Hızı (Burn-Rate) & Tek Tık PO Önerileri
                if (_inventoryDomainService != null)
                {
                    var suggestions = await _inventoryDomainService.GetBurnRateReorderSuggestionsAsync(30, 100);
                    BurnRateSuggestions.Clear();
                    foreach (var s in suggestions) BurnRateSuggestions.Add(s);
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Stok analiz hatası: {ex.Message}";
            }
        }

        [RelayCommand]
        private async Task CreateDraftPurchaseOrders()
        {
            if (_purchasingCommandService == null)
            {
                _toastService?.ShowWarning("Satın alma servisi hazır değil.");
                return;
            }

            var grouped = BurnRateSuggestions
                .Where(s => s.SupplierId.HasValue && s.SupplierId.Value > 0 && s.SuggestedOrderQuantity > 0)
                .GroupBy(s => s.SupplierId!.Value)
                .ToList();

            if (grouped.Count == 0)
            {
                _toastService?.ShowWarning("Tedarikçisi tanımlı kritik/tükenme önerisi bulunamadı.");
                return;
            }

            int createdCount = 0;
            foreach (var group in grouped)
            {
                var lines = group.Select(item => new PurchaseLineInput(
                    item.ProductId,
                    item.ProductName,
                    item.SuggestedOrderQuantity,
                    item.PurchasePrice,
                    0m,
                    20m,
                    Math.Round(item.SuggestedOrderQuantity * item.PurchasePrice * 1.20m, 2),
                    item.Sku)).ToList();

                var cmd = new CreatePurchaseCommand(
                    group.Key,
                    $"PO-AUTO-{DateTime.UtcNow:yyyyMMddHHmm}-{group.Key}",
                    DateTime.UtcNow,
                    lines,
                    "Burn-Rate kritik stok analizinden otomatik taslak sipariş",
                    App.CurrentUser?.AdSoyad ?? "Sistem",
                    Guid.NewGuid().ToString(),
                    ReceiveImmediately: false);

                var res = await _purchasingCommandService.CreatePurchaseAsync(cmd);
                if (res.IsSuccess) createdCount++;
            }

            if (createdCount > 0)
            {
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Purchasing"));
                StatusMessage = $"{createdCount} tedarikçi için taslak satın alma siparişi oluşturuldu.";
                _toastService?.ShowSuccess("Tek Tık PO Taslağı", StatusMessage);
            }
            else
            {
                _toastService?.ShowWarning("Sipariş taslağı oluşturulamadı.");
            }
        }

        [RelayCommand]
        private void CopyWhatsAppOrderText()
        {
            if (BurnRateSuggestions.Count == 0)
            {
                _toastService?.ShowWarning("Kopyalanacak sipariş önerisi yok.");
                return;
            }

            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"Merhaba, güncel sipariş talebimiz ({DateTime.UtcNow.ToLocalTime():dd.MM.yyyy}):");
            foreach (var group in BurnRateSuggestions.GroupBy(s => s.SupplierName))
            {
                sb.AppendLine();
                sb.AppendLine($"[{group.Key}]");
                foreach (var item in group.Take(25))
                {
                    sb.AppendLine($"- {item.ProductName} ({item.Sku}): {item.SuggestedOrderQuantity} adet");
                }
            }
            sb.AppendLine();
            sb.AppendLine("Uygun fiyat ve termin bilginizi rica ederiz.");

            System.Windows.Clipboard.SetText(sb.ToString());
            StatusMessage = "Tedarikçi sipariş metni panoya kopyalandı (WhatsApp/E-posta gönderimine hazır).";
            _toastService?.ShowSuccess("Sipariş Metni Kopyalandı", StatusMessage);
        }

        /// <summary>
        /// Özet değerleri hesaplar
        /// </summary>
        private void CalculateSummaries(List<StockTransaction> transactions)
        {
            TotalIn = 0;
            TotalOut = 0;

            foreach (var tx in transactions)
            {
                if (IsIncomingTransaction(tx.TransactionType))
                    TotalIn += tx.Quantity;
                else
                    TotalOut += tx.Quantity;
            }

            OnPropertyChanged(nameof(NetChange));
        }

        /// <summary>
        /// İşlemin giriş mi çıkış mı olduğunu belirler
        /// </summary>
        private bool IsIncomingTransaction(StockTransactionType type)
        {
            return type switch
            {
                StockTransactionType.OpeningStock => true,
                StockTransactionType.Purchase => true,
                StockTransactionType.AdjustmentPlus => true,
                StockTransactionType.ReturnFromCustomer => true,
                StockTransactionType.Transfer => true,
                _ => false
            };
        }

        /// <summary>
        /// İşlem tipinin Türkçe karşılığını döner
        /// </summary>
        private string GetTransactionTypeName(StockTransactionType type)
        {
            return type switch
            {
                StockTransactionType.OpeningStock => "Açılış / Devir Stoğu",
                StockTransactionType.Purchase => "Satınalma",
                StockTransactionType.Sale => "Satış",
                StockTransactionType.ServiceUsage => "Servis Kullanımı",
                StockTransactionType.Transfer => "Transfer",
                StockTransactionType.AdjustmentPlus => "Sayım / Düzeltme Fazlası",
                StockTransactionType.AdjustmentMinus => "Sayım / Düzeltme Eksiği",
                StockTransactionType.ReturnToSupplier => "Tedarikçiye İade",
                StockTransactionType.ReturnFromCustomer => "Müşteriden İade",
                _ => type.ToString()
            };
        }

        /// <summary>
        /// Filtreleri temizler
        /// </summary>
        [RelayCommand]
        private void ClearFilters()
        {
            StartDate = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc).AddDays(-30);
            EndDate = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);
            SelectedTransactionType = null;
            SelectedProduct = null;
            SelectedWarehouse = null;
            SearchAsync().SafeFireAndForget("StockReportsViewModel.ClearFilters");
        }

        private bool CanExport() => Transactions != null && Transactions.Any();

        /// <summary>
        /// Sonuçları UTF-8 BOM, ';' ayırıcılı, RFC-4180 ve formül enjeksiyon korumalı CSV olarak kaydeder (0 ShowDialog).
        /// </summary>
        [RelayCommand(CanExecute = nameof(CanExport))]
        private void Export()
        {
            try
            {
                var reportsDir = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "KamatekCRM", "Raporlar");
                System.IO.Directory.CreateDirectory(reportsDir);

                var fileName = $"StokHareketleri_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmm}.csv";
                var filePath = System.IO.Path.Combine(reportsDir, fileName);

                var sb = new System.Text.StringBuilder();
                sb.AppendLine("Tarih;İşlem Tipi;Ürün Kodu;Ürün Adı;Kaynak;Hedef;Miktar;Referans");

                foreach (var tx in Transactions)
                {
                    sb.Append(KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.EscapeCsvField(tx.Date.ToLocalTime().ToString("dd.MM.yyyy HH:mm"))).Append(';')
                      .Append(KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.EscapeCsvField(tx.TransactionTypeName)).Append(';')
                      .Append(KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.EscapeCsvField(tx.ProductCode)).Append(';')
                      .Append(KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.EscapeCsvField(tx.ProductName)).Append(';')
                      .Append(KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.EscapeCsvField(tx.SourceWarehouseName)).Append(';')
                      .Append(KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.EscapeCsvField(tx.TargetWarehouseName)).Append(';')
                      .Append(KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.EscapeCsvField(tx.Quantity.ToString())).Append(';')
                      .AppendLine(KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.EscapeCsvField(tx.ReferenceId));
                }

                var utf8Bom = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                System.IO.File.WriteAllText(filePath, sb.ToString(), utf8Bom);
                StatusMessage = $"CSV kaydedildi: {filePath}";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Export hatası: {ex.Message}";
            }
        }
    }

    /// <summary>
    /// Kritik stok seviyesi ve önerilen sipariş kalemi
    /// </summary>
    public class CriticalStockReportItem
    {
        public int ProductId { get; set; }
        public string ProductCode { get; set; } = string.Empty;
        public string ProductName { get; set; } = string.Empty;
        public int CurrentStock { get; set; }
        public int MinStockLevel { get; set; }
        public int SuggestedOrderQuantity { get; set; }
        public decimal UnitCost { get; set; }
        public decimal EstimatedCost { get; set; }
    }

    /// <summary>
    /// Hareketsiz (Dead) stok analiz kalemi
    /// </summary>
    public class DeadStockReportItem
    {
        public int ProductId { get; set; }
        public string ProductCode { get; set; } = string.Empty;
        public string ProductName { get; set; } = string.Empty;
        public int CurrentStock { get; set; }
        public decimal UnitCost { get; set; }
        public decimal TotalValue { get; set; }
        public DateTime? LastOutgoingDate { get; set; }
        public int DaysWithoutMovement { get; set; }
    }

    /// <summary>
    /// İşlem tipi dropdown için wrapper sınıfı
    /// </summary>
    public class TransactionTypeItem
    {
        public StockTransactionType? Type { get; set; }
        public string DisplayName { get; set; } = string.Empty;
    }

    /// <summary>
    /// Rapor görünümü için stok hareketi wrapper sınıfı
    /// </summary>
    public class StockTransactionReportItem
    {
        public int Id { get; set; }
        public DateTime Date { get; set; }
        public StockTransactionType TransactionType { get; set; }
        public string TransactionTypeName { get; set; } = string.Empty;
        public string ProductCode { get; set; } = string.Empty;
        public string ProductName { get; set; } = string.Empty;
        public string SourceWarehouseName { get; set; } = "-";
        public string TargetWarehouseName { get; set; } = "-";
        public int Quantity { get; set; }
        public decimal UnitCost { get; set; }
        public string ReferenceId { get; set; } = "-";
        public string Description { get; set; } = string.Empty;
        public bool IsIncoming { get; set; }
    }
}
