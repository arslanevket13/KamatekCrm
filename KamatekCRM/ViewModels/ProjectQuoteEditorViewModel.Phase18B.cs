using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ProjectQuotes;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Services.Geometry;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels
{
    public sealed class InfraSuggestionRow : ObservableObject
    {
        public string RoleKey { get; init; } = string.Empty;
        public string RoleLabel { get; init; } = string.Empty;
        public string FormulaHint { get; set; } = string.Empty;

        private bool _isIncluded = true;
        public bool IsIncluded
        {
            get => _isIncluded;
            set => SetProperty(ref _isIncluded, value);
        }

        private int _quantity;
        public int Quantity
        {
            get => _quantity;
            set
            {
                if (SetProperty(ref _quantity, Math.Max(0, value)))
                {
                    OnPropertyChanged(nameof(EstimatedTotal));
                }
            }
        }

        private Product? _matchedProduct;
        public Product? MatchedProduct
        {
            get => _matchedProduct;
            set
            {
                if (SetProperty(ref _matchedProduct, value))
                {
                    OnPropertyChanged(nameof(HasMatchedProduct));
                    OnPropertyChanged(nameof(UnitPriceDisplay));
                    OnPropertyChanged(nameof(EstimatedTotal));
                }
            }
        }

        public bool HasMatchedProduct => MatchedProduct is not null;
        public string UnitPriceDisplay => MatchedProduct is not null
            ? $"₺{MatchedProduct.SalePrice:N0}"
            : "Katalogdan seçin";
        public decimal EstimatedTotal => MatchedProduct is not null
            ? FinancialCalculator.RoundMoney(MatchedProduct.SalePrice * Quantity)
            : 0m;
    }

    public partial class ProjectQuoteEditorViewModel
    {
        private const string AutoInfraPrefix = "[Oto-Altyapı] ";

        // ════════════════════════════════════════════════════════════════════
        // 1. PER-APARTMENT COST & SALE INDICATOR (DAİRE BAŞINA TUTAR)
        // ════════════════════════════════════════════════════════════════════
        public int TotalFlatCount
        {
            get
            {
                int count = CountFlatsRecursive(RootNodes);
                if (count > 0) return count;
                return Math.Max(0, BlockCount * FloorCount * FlatsPerFloor);
            }
        }

        public decimal PerApartmentAmount => TotalFlatCount > 0
            ? FinancialCalculator.RoundMoney(GrandTotal / TotalFlatCount)
            : 0m;

        public string PerApartmentDisplay => TotalFlatCount > 0
            ? $"Daire Başı: ₺{PerApartmentAmount:N0} ({TotalFlatCount} Daire)"
            : "Daire sayısı tanımlı değil";

        private static int CountFlatsRecursive(IEnumerable<ScopeNode> nodes)
        {
            int total = 0;
            foreach (var node in nodes)
            {
                if (node.Type == NodeType.Flat)
                {
                    total += Math.Max(1, node.Multiplier);
                }
                else if (node.Children.Count > 0)
                {
                    total += CountFlatsRecursive(node.Children);
                }
            }
            return total;
        }

        // ════════════════════════════════════════════════════════════════════
        // 2. CONSOLIDATED BOQ TOGGLE (MAHAL KALEMLERİ | TOPLAM BOQ)
        // ════════════════════════════════════════════════════════════════════
        private bool _isBoqViewActive;
        public bool IsBoqViewActive
        {
            get => _isBoqViewActive;
            set
            {
                if (SetProperty(ref _isBoqViewActive, value))
                {
                    OnPropertyChanged(nameof(IsRoomItemsViewActive));
                }
            }
        }

        public bool IsRoomItemsViewActive => !IsBoqViewActive;
        public string BoqTabLabel => $"Toplam BOQ ({ConsolidatedBomItems.Count})";

        [RelayCommand]
        private void ShowRoomItemsView() => IsBoqViewActive = false;

        [RelayCommand]
        private void ShowBoqView() => IsBoqViewActive = true;

        [RelayCommand]
        private void CopyBoqSummary()
        {
            if (ConsolidatedBomItems.Count == 0)
            {
                _toastService?.ShowWarning("Kopyalanacak konsolide malzeme kalemi bulunmuyor.");
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine($"Proje: {ProjectName} ({CurrentProject.ProjectCode}) | {PerApartmentDisplay}");
            sb.AppendLine("Ürün\tAdet\tBirim Fiyat\tToplam");
            foreach (var item in ConsolidatedBomItems)
            {
                sb.AppendLine($"{item.ProductName}\t{item.TotalQuantity}\t{item.UnitPrice:N2}\t{item.GrandTotal:N2}");
            }
            sb.AppendLine($"GENEL TOPLAM (KDV Dahil): {GrandTotalDisplay}");

            try
            {
                Clipboard.SetText(sb.ToString());
                _toastService?.ShowSuccess($"{ConsolidatedBomItems.Count} kalemlik BOQ özeti panoya kopyalandı.");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "BOQ özeti panoya kopyalanamadı.");
                _toastService?.ShowError("Panoya kopyalama başarısız oldu.");
            }
        }

        // ════════════════════════════════════════════════════════════════════
        // 3. RBAC & CUSTOMER PRESENTATION MODE (MÜŞTERİ GÖRÜNÜMÜ)
        // ════════════════════════════════════════════════════════════════════
        public bool CanViewCost =>
            _authorizationService?.IsAuthorized(KamatekCrm.ApplicationCore.Security.ApplicationPermission.ViewCosts) ?? false;

        public bool IsManagerOrAdmin => CanViewCost;

        private bool _isScopePanelVisible = true;
        public bool IsScopePanelVisible
        {
            get => _isScopePanelVisible;
            set => SetProperty(ref _isScopePanelVisible, value);
        }

        private bool _isCatalogPanelVisible = true;
        public bool IsCatalogPanelVisible
        {
            get => _isCatalogPanelVisible;
            set => SetProperty(ref _isCatalogPanelVisible, value);
        }

        [RelayCommand]
        private void ToggleScopePanel() => IsScopePanelVisible = !IsScopePanelVisible;

        [RelayCommand]
        private void ToggleCatalogPanel() => IsCatalogPanelVisible = !IsCatalogPanelVisible;

        private bool _isCustomerPresentationMode;
        public bool IsCustomerPresentationMode
        {
            get => _isCustomerPresentationMode;
            set
            {
                if (SetProperty(ref _isCustomerPresentationMode, value))
                {
                    OnPropertyChanged(nameof(ShowFinancialMargins));
                    OnPropertyChanged(nameof(CustomerPresentationButtonLabel));
                }
            }
        }

        public bool ShowFinancialMargins => CanViewCost && !IsCustomerPresentationMode;
        public string CustomerPresentationButtonLabel => IsCustomerPresentationMode
            ? "Maliyetleri Göster"
            : "Müşteri Görünümü";

        [RelayCommand]
        private void ToggleCustomerPresentationMode()
        {
            if (!CanViewCost) return;
            IsCustomerPresentationMode = !IsCustomerPresentationMode;
            _toastService?.ShowInfo(IsCustomerPresentationMode
                ? "Müşteri Görünümü aktif — alış, maliyet ve kâr alanları gizlendi."
                : "Yönetici görünümüne dönüldü.");
        }

        // ════════════════════════════════════════════════════════════════════
        // 4. IDEMPOTENT CATALOG-BACKED AUTO INFRASTRUCTURE / CABLE ASSISTANT
        // ════════════════════════════════════════════════════════════════════
        private bool _isInfraPopoverOpen;
        public bool IsInfraPopoverOpen
        {
            get => _isInfraPopoverOpen;
            set => SetProperty(ref _isInfraPopoverOpen, value);
        }

        private int _infraWastePercent = 10;
        public int InfraWastePercent
        {
            get => _infraWastePercent;
            set
            {
                if (SetProperty(ref _infraWastePercent, Math.Clamp(value, 0, 35)))
                {
                    BuildInfraSuggestions();
                }
            }
        }

        public ObservableCollection<InfraSuggestionRow> InfraSuggestionRows { get; } = new();

        [RelayCommand]
        private void OpenInfraPopover()
        {
            BuildInfraSuggestions();
            IsInfraPopoverOpen = !IsInfraPopoverOpen;
        }

        [RelayCommand]
        private void CloseInfraPopover() => IsInfraPopoverOpen = false;

        [ObservableProperty]
        private string _infraCalculationModeLabel = string.Empty;

        [ObservableProperty]
        private string _infraEngineeringSummary = string.Empty;

        private void BuildInfraSuggestions()
        {
            int blocks = Math.Max(1, BlockCount);
            int floors = Math.Max(1, FloorCount);
            int flats = Math.Max(1, TotalFlatCount);

            var result = SiteGeometryEngine.Evaluate(new SiteTopologyGraph
            {
                RootNodes = RootNodes.ToList(),
                PlanDocument = null,
                WastePercent = InfraWastePercent,
                LegacyBlocks = blocks,
                LegacyFloors = floors,
                LegacyFlats = flats
            });

            InfraCalculationModeLabel = result.SourceDisplayLabel;
            InfraEngineeringSummary =
                $"ΔV: {result.WorstCaseVoltageDrop.DeltaVolts:0.00}V (uç: {result.WorstCaseVoltageDrop.EndVoltageV:0.0}V)" +
                (result.TotalCameraCount > 0 ? $" • NVR: {result.Storage.SummaryLabel}" : string.Empty);

            int switchCount = result.RecommendedSwitchCount;
            int psuCount = result.RecommendedPsuCount;
            int cableMeters = result.RecommendedCableMeters;

            var prevProducts = InfraSuggestionRows.ToDictionary(r => r.RoleKey, r => r.MatchedProduct);
            InfraSuggestionRows.Clear();

            InfraSuggestionRows.Add(new InfraSuggestionRow
            {
                RoleKey = "panel",
                RoleLabel = "Blok Giriş Zil / Dış Panel",
                FormulaHint = $"{Math.Max(1, result.BlockCount)} blok × 1 adet",
                Quantity = Math.Max(1, result.BlockCount),
                MatchedProduct = prevProducts.GetValueOrDefault("panel") ?? MatchCatalogProduct("zil", "panel", "diyafon", "dış")
            });
            InfraSuggestionRows.Add(new InfraSuggestionRow
            {
                RoleKey = "switch",
                RoleLabel = "Kat Dağıtıcı / PoE Switch",
                FormulaHint = result.CalculationSource == GeometryCalculationSource.TopologyParametric
                    ? $"Topoloji ({result.TotalDeviceCount} cihaz / {result.FlatCount} daire)"
                    : $"{flats} daire / 4",
                Quantity = switchCount,
                MatchedProduct = prevProducts.GetValueOrDefault("switch") ?? MatchCatalogProduct("switch", "dağıtıcı", "poe", "port")
            });
            InfraSuggestionRows.Add(new InfraSuggestionRow
            {
                RoleKey = "psu",
                RoleLabel = "Merkezi Güç Kaynağı (24V/12V)",
                FormulaHint = result.CalculationSource == GeometryCalculationSource.TopologyParametric
                    ? $"Topoloji (PoE sınıfı: {result.WorstCaseVoltageDrop.PoeClass})"
                    : $"{flats} daire / 16",
                Quantity = psuCount,
                MatchedProduct = prevProducts.GetValueOrDefault("psu") ?? MatchCatalogProduct("güç", "adaptör", "trafo", "power", "psu")
            });
            InfraSuggestionRows.Add(new InfraSuggestionRow
            {
                RoleKey = "cable",
                RoleLabel = "CAT6 / DT8 Sistem Kablosu (m)",
                FormulaHint = result.SourceDisplayLabel,
                Quantity = cableMeters,
                MatchedProduct = prevProducts.GetValueOrDefault("cable") ?? MatchCatalogProduct("cat6", "dt8", "kablo", "cctv kablo")
            });
        }

        private Product? MatchCatalogProduct(params string[] keywords)
        {
            foreach (var kw in keywords)
            {
                var found = ProductCatalog.FirstOrDefault(p =>
                    !string.IsNullOrWhiteSpace(p.ProductName) &&
                    p.ProductName.Contains(kw, StringComparison.OrdinalIgnoreCase));
                if (found is not null) return found;
            }
            return null;
        }

        [RelayCommand]
        private void ApplyInfraSuggestions()
        {
            var selectedRows = InfraSuggestionRows
                .Where(r => r.IsIncluded && r.Quantity > 0 && r.MatchedProduct is not null)
                .ToList();

            if (selectedRows.Count == 0)
            {
                _toastService?.ShowWarning("Uygulanacak en az bir satır için katalogdan gerçek ürün seçmelisiniz.");
                return;
            }

            var root = RootNodes.FirstOrDefault();
            if (root is null)
            {
                _toastService?.ShowWarning("Önce proje yapı ağacı oluşturulmalıdır.");
                return;
            }

            var commonNode = root.Children.FirstOrDefault(c =>
                c.Type == NodeType.Zone &&
                c.Name.Contains("Ortak Alan", StringComparison.OrdinalIgnoreCase));
            if (commonNode is null)
            {
                commonNode = root.AddChild("Ortak Alanlar & Altyapı", NodeType.Zone);
            }

            int added = 0;
            int updated = 0;

            foreach (var row in selectedRows)
            {
                var product = row.MatchedProduct!;
                string taggedName = $"{AutoInfraPrefix}{product.ProductName}";

                // Idempotent match: update existing auto-infra item for same ProductId instead of duplicating
                var existing = commonNode.Items.FirstOrDefault(i =>
                    i.ProductId == product.Id &&
                    (i.ProductName.StartsWith(AutoInfraPrefix, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(i.ProductName, product.ProductName, StringComparison.OrdinalIgnoreCase)));

                if (existing is not null)
                {
                    existing.Quantity = row.Quantity;
                    existing.UnitCost = product.PurchasePrice;
                    existing.UnitPrice = product.SalePrice;
                    updated++;
                }
                else
                {
                    commonNode.Items.Add(new ScopeNodeItem
                    {
                        ProductId = product.Id,
                        ProductName = taggedName,
                        Quantity = row.Quantity,
                        UnitCost = product.PurchasePrice,
                        UnitPrice = product.SalePrice,
                        LaborCost = 0m
                    });
                    added++;
                }
            }

            SelectedNode = commonNode;
            commonNode.IsExpanded = true;
            SaveSnapshot();
            NotifyFinancialsChanged();
            IsInfraPopoverOpen = false;
            _toastService?.ShowSuccess($"Altyapı & kablo metrajı uygulandı ({added} eklendi, {updated} güncellendi — Ctrl+Z ile geri alınabilir).");
        }

        private void NotifyPhase18BProperties()
        {
            OnPropertyChanged(nameof(TotalFlatCount));
            OnPropertyChanged(nameof(PerApartmentAmount));
            OnPropertyChanged(nameof(PerApartmentDisplay));
            OnPropertyChanged(nameof(BoqTabLabel));
            OnPropertyChanged(nameof(IsNegativeMargin));
            OnPropertyChanged(nameof(IsLowMargin));
            OnPropertyChanged(nameof(HasMarginWarning));
            OnPropertyChanged(nameof(MarginWarningBanner));
            OnPropertyChanged(nameof(GrandTotalTryEquivalentDisplay));
            OnPropertyChanged(nameof(CurrencySymbol));
            OnPropertyChanged(nameof(IsQuoteApproved));
            OpenConversionDrawerCommand.NotifyCanExecuteChanged();
        }

        // ════════════════════════════════════════════════════════════════════
        // 5. PQ2A: DÖVİZ (TRY/USD/EUR), MARJ KALKANI, ŞABLONLAR, REVİZYON,
        //          2 MODLU PDF, CTRL+V DMS & ONAYLI WHATSAPP
        // ════════════════════════════════════════════════════════════════════
        public IReadOnlyList<string> CurrencyOptions { get; } = new[] { "TRY", "USD", "EUR" };

        private string _currencyCode = "TRY";
        public string CurrencyCode
        {
            get => _currencyCode;
            set
            {
                var normalized = ProjectQuotePricingPolicy.NormalizeCurrency(value);
                if (SetProperty(ref _currencyCode, normalized))
                {
                    CurrentProject.CurrencyCode = normalized;
                    if (normalized == "TRY")
                    {
                        _exchangeRate = 1m;
                        ExchangeRateDateUtc = null;
                        OnPropertyChanged(nameof(ExchangeRate));
                    }
                    else if (_exchangeRate <= 0m || _exchangeRate == 1m)
                    {
                        ExchangeRateDateUtc = DateTime.UtcNow;
                    }
                    OnPropertyChanged(nameof(IsForeignCurrency));
                    OnPropertyChanged(nameof(CurrencySymbol));
                    OnPropertyChanged(nameof(GrandTotalTryEquivalentDisplay));
                    if (!_suppressDirty) IsDirty = true;
                }
            }
        }

        private decimal _exchangeRate = 1m;
        public decimal ExchangeRate
        {
            get => _exchangeRate;
            set
            {
                var safe = value > 0m ? value : 1m;
                if (SetProperty(ref _exchangeRate, safe))
                {
                    CurrentProject.ExchangeRate = safe;
                    ExchangeRateDateUtc = IsForeignCurrency ? DateTime.UtcNow : null;
                    OnPropertyChanged(nameof(GrandTotalTryEquivalentDisplay));
                    if (!_suppressDirty) IsDirty = true;
                }
            }
        }

        private DateTime? _exchangeRateDateUtc;
        public DateTime? ExchangeRateDateUtc
        {
            get => _exchangeRateDateUtc;
            set
            {
                if (SetProperty(ref _exchangeRateDateUtc, value))
                {
                    CurrentProject.ExchangeRateDateUtc = value;
                    OnPropertyChanged(nameof(ExchangeRateDateDisplay));
                }
            }
        }

        public bool IsForeignCurrency => !string.Equals(CurrencyCode, "TRY", StringComparison.OrdinalIgnoreCase);
        public string CurrencySymbol => ProjectQuotePricingPolicy.CurrencySymbol(CurrencyCode);
        public string ExchangeRateDateDisplay => ExchangeRateDateUtc.HasValue
            ? $"Kur Tarihi: {ExchangeRateDateUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm}"
            : string.Empty;
        public string GrandTotalTryEquivalentDisplay => IsForeignCurrency
            ? $"≈ ₺{Math.Round(GrandTotal * ExchangeRate, 2, MidpointRounding.AwayFromZero):N2}"
            : string.Empty;

        public bool IsNegativeMargin => CanViewCost && TotalProfit < 0m;
        public bool IsLowMargin => CanViewCost && !IsNegativeMargin && SubTotalAfterDiscount > 0m && OverallMargin < ProjectQuotePricingPolicy.LowMarginThresholdPercent;
        public bool HasMarginWarning => IsNegativeMargin || IsLowMargin;
        public string MarginWarningBanner => IsNegativeMargin
            ? $"Negatif Marj Uyarısı: Net zarar {TotalProfitDisplay} (%{OverallMargin:N1})."
            : IsLowMargin
                ? $"Düşük Marj Uyarısı: Kâr marjı %{OverallMargin:N1} (eşik: %{ProjectQuotePricingPolicy.LowMarginThresholdPercent:N0})."
                : string.Empty;

        // --- Hazır Paket Şablonları ---
        public ObservableCollection<QuotePackageTemplateDto> PackageTemplates { get; } = new();
        private bool _isTemplateDrawerOpen;
        public bool IsTemplateDrawerOpen { get => _isTemplateDrawerOpen; set => SetProperty(ref _isTemplateDrawerOpen, value); }

        private bool _isPq2Busy;
        public bool IsPq2Busy
        {
            get => _isPq2Busy;
            set
            {
                if (SetProperty(ref _isPq2Busy, value))
                {
                    ApplyPackageTemplateCommand.NotifyCanExecuteChanged();
                    SaveCurrentAsPackageTemplateCommand.NotifyCanExecuteChanged();
                    DeletePackageTemplateCommand.NotifyCanExecuteChanged();
                    ExportSummaryPdfCommand.NotifyCanExecuteChanged();
                    OpenConversionDrawerCommand.NotifyCanExecuteChanged();
                    ExecuteApprovedConversionCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private string _templateSearchText = string.Empty;
        public string TemplateSearchText
        {
            get => _templateSearchText;
            set
            {
                if (SetProperty(ref _templateSearchText, value))
                    LoadPackageTemplatesAsync().SafeFireAndForget("ProjectQuoteEditorViewModel.LoadPackageTemplates");
            }
        }

        private bool _refreshPricesOnTemplateApply = true;
        public bool RefreshPricesOnTemplateApply
        {
            get => _refreshPricesOnTemplateApply;
            set => SetProperty(ref _refreshPricesOnTemplateApply, value);
        }

        private string _newTemplateName = string.Empty;
        public string NewTemplateName { get => _newTemplateName; set => SetProperty(ref _newTemplateName, value); }

        private string _newTemplateCategory = "Kamera / Güvenlik";
        public string NewTemplateCategory { get => _newTemplateCategory; set => SetProperty(ref _newTemplateCategory, value); }

        private string _newTemplateDescription = string.Empty;
        public string NewTemplateDescription { get => _newTemplateDescription; set => SetProperty(ref _newTemplateDescription, value); }

        [RelayCommand]
        private async Task OpenTemplateDrawer()
        {
            IsRevisionDrawerOpen = false;
            IsWhatsAppDrawerOpen = false;
            IsTemplateDrawerOpen = true;
            await LoadPackageTemplatesAsync();
        }

        [RelayCommand]
        private void CloseTemplateDrawer() => IsTemplateDrawerOpen = false;

        private async Task LoadPackageTemplatesAsync()
        {
            var res = await _readService.GetPackageTemplatesAsync(null, TemplateSearchText);
            if (res.IsFailure || res.Value is null) return;
            PackageTemplates.Clear();
            foreach (var t in res.Value) PackageTemplates.Add(t);
        }

        private bool CanRunPq2Action() => !IsPq2Busy;

        [RelayCommand(CanExecute = nameof(CanRunPq2Action))]
        private async Task ApplyPackageTemplate(QuotePackageTemplateDto? template)
        {
            if (template is null) return;
            IsPq2Busy = true;
            try
            {
                var res = await _readService.HydrateTemplateNodesWithCurrentPricesAsync(
                    template.Id, RefreshPricesOnTemplateApply, CanViewCost);
                if (res.IsFailure || res.Value is null)
                {
                    _toastService?.ShowError(res.Error);
                    return;
                }

                foreach (var node in res.Value)
                {
                    RootNodes.Add(node);
                }

                SaveSnapshot();
                NotifyFinancialsChanged();
                IsTemplateDrawerOpen = false;
                _toastService?.ShowSuccess($"'{template.Name}' paketi teklife eklendi.");
            }
            finally { IsPq2Busy = false; }
        }

        [RelayCommand(CanExecute = nameof(CanRunPq2Action))]
        private async Task SaveCurrentAsPackageTemplate()
        {
            if (string.IsNullOrWhiteSpace(NewTemplateName) || RootNodes.Count == 0)
            {
                _toastService?.ShowWarning("Şablon adı girin ve en az bir kapsam düğümü ekleyin.");
                return;
            }

            IsPq2Busy = true;
            try
            {
                var nodesJson = ProjectScopeService.Serialize(RootNodes.ToList());
                var res = await _commandService.SavePackageTemplateAsync(new SaveQuotePackageTemplateRequest(
                    0, NewTemplateName, NewTemplateCategory, NewTemplateDescription,
                    nodesJson, DiscountPercent, KdvRate, App.CurrentUser?.AdSoyad ?? "Sistem"));
                if (res.IsFailure) { _toastService?.ShowError(res.Error); return; }

                NewTemplateName = string.Empty;
                NewTemplateDescription = string.Empty;
                await LoadPackageTemplatesAsync();
                _toastService?.ShowSuccess("Paket şablonu kaydedildi.");
            }
            finally { IsPq2Busy = false; }
        }

        [RelayCommand(CanExecute = nameof(CanRunPq2Action))]
        private async Task DeletePackageTemplate(QuotePackageTemplateDto? template)
        {
            if (template is null) return;
            var ok = await _dialogService.ShowConfirmationAsync(
                $"'{template.Name}' şablonunu silmek istiyor musunuz?", "Şablon Sil");
            if (!ok) return;

            IsPq2Busy = true;
            try
            {
                var res = await _commandService.SoftDeletePackageTemplateAsync(
                    template.Id, App.CurrentUser?.AdSoyad ?? "Sistem");
                if (res.IsFailure) { _toastService?.ShowError(res.Error); return; }
                await LoadPackageTemplatesAsync();
                _toastService?.ShowSuccess("Paket şablonu silindi.");
            }
            finally { IsPq2Busy = false; }
        }

        // --- Revizyon Geçmişi & Güvenli Geri Yükleme ---
        public ObservableCollection<QuoteRevisionSummaryDto> RevisionHistory { get; } = new();
        private bool _isRevisionDrawerOpen;
        public bool IsRevisionDrawerOpen { get => _isRevisionDrawerOpen; set => SetProperty(ref _isRevisionDrawerOpen, value); }

        [RelayCommand]
        private void OpenRevisionDrawer()
        {
            IsTemplateDrawerOpen = false;
            IsWhatsAppDrawerOpen = false;
            LoadRevisionHistoryFromProject();
            IsRevisionDrawerOpen = true;
        }

        [RelayCommand]
        private void CloseRevisionDrawer() => IsRevisionDrawerOpen = false;

        private void LoadRevisionHistoryFromProject()
        {
            RevisionHistory.Clear();
            if (string.IsNullOrWhiteSpace(CurrentProject.RevisionsJson)) return;
            try
            {
                var raw = System.Text.Json.JsonSerializer.Deserialize<List<QuoteRevision>>(
                    CurrentProject.RevisionsJson,
                    new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();

                foreach (var rev in raw.OrderByDescending(r => r.RevisionNumber))
                {
                    var nodes = ProjectScopeService.Deserialize(rev.ScopeSnapshotJson);
                    var itemCount = nodes.SelectMany(n => n.GetAllDescendantsOrSelf()).Sum(n => n.Items.Count);
                    var delta = Math.Round(SubTotalAfterDiscount - rev.TotalBudget, 2, MidpointRounding.AwayFromZero);
                    RevisionHistory.Add(new QuoteRevisionSummaryDto(
                        rev.RevisionNumber, rev.CreatedDate, rev.ChangeDescription,
                        rev.TotalBudget, delta, rev.DiscountPercent, itemCount, rev.ScopeSnapshotJson));
                }
            }
            catch (System.Text.Json.JsonException ex)
            {
                Serilog.Log.Debug(ex, "Revizyon geçmişi JSON çözümlenemedi.");
            }
        }

        [RelayCommand]
        private async Task RestoreRevision(QuoteRevisionSummaryDto? rev)
        {
            if (rev is null) return;
            var ok = await _dialogService.ShowConfirmationAsync(
                $"R{rev.RevisionNumber} revizyonu çalışma alanına geri yüklenecek (kaydettiğinizde yeni revizyon olarak arşivlenir). Devam edilsin mi?",
                "Revizyon Geri Yükle");
            if (!ok) return;

            var restoredNodes = ProjectScopeService.Deserialize(rev.ScopeSnapshotJson);
            RootNodes.Clear();
            foreach (var n in restoredNodes) RootNodes.Add(n);
            DiscountPercent = rev.DiscountPercent;
            SaveSnapshot();
            NotifyFinancialsChanged();
            IsRevisionDrawerOpen = false;
            _toastService?.ShowSuccess($"R{rev.RevisionNumber} geri yüklendi. Yeni revizyon olarak kalıcılaştırmak için Kaydet'e basın.");
        }

        // --- İki Modlu PDF (Birim Fiyat Gizli Özet), Ctrl+V DMS & Onaylı WhatsApp ---
        [RelayCommand(CanExecute = nameof(CanRunPq2Action))]
        private async Task ExportSummaryPdf()
        {
            if (!RootNodes.Any())
            {
                _toastService?.ShowWarning("Dışa aktarılacak teklif kapsamı yok.");
                return;
            }

            var filePath = await _dialogService.ShowSaveFileDialogAsync(
                "Paket Toplamlı Teklif PDF Kaydet (Fiyat Gizli)",
                "PDF Belgeleri (.pdf)|*.pdf",
                $"TeklifOzet_{SanitizeFileName(ProjectName)}_{DateTime.UtcNow:yyyyMMdd}.pdf");
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                await GeneratePdfAsync(filePath, true, hideLineUnitPrices: true);
            }
        }

        private int _attachedDocumentCount;
        public int AttachedDocumentCount
        {
            get => _attachedDocumentCount;
            private set { if (SetProperty(ref _attachedDocumentCount, value)) OnPropertyChanged(nameof(HasAttachedDocuments)); }
        }
        public bool HasAttachedDocuments => AttachedDocumentCount > 0;

        public async Task PasteSketchOrSignedDocumentAsync(byte[] bytes, string fileName)
        {
            if (bytes is null || bytes.Length == 0) return;
            if (SelectedCustomer is null || SelectedCustomer.Id <= 0)
            {
                _toastService?.ShowWarning("Belge/kroki eklemek için önce bir müşteri seçmelisiniz.");
                return;
            }
            if (_customerDocumentService is null)
            {
                _toastService?.ShowWarning("Belge arşivi servisi kullanılamıyor.");
                return;
            }

            var entityTag = CurrentProject.Id > 0 ? $"#teklif,#proje-{CurrentProject.Id}" : "#teklif,#proje";
            var res = await _customerDocumentService.UploadBytesAsync(
                new CustomerDocumentUploadRequest
                {
                    CustomerId = SelectedCustomer.Id,
                    Category = CustomerDocumentCategory.QuoteContract,
                    Title = $"Teklif Eki — {fileName}",
                    Tags = entityTag,
                    SourceModule = "ProjectQuote",
                    SourceEntityType = "ServiceProject",
                    SourceEntityId = CurrentProject.Id > 0 ? CurrentProject.Id : null
                },
                bytes,
                fileName);

            if (res.IsFailure)
            {
                _toastService?.ShowError(res.Error);
                return;
            }

            AttachedDocumentCount++;
            _toastService?.ShowSuccess("Belge Eklendi", $"{fileName} müşteri belgelerine (DMS) arşivlendi.");
        }

        private bool _isWhatsAppDrawerOpen;
        public bool IsWhatsAppDrawerOpen { get => _isWhatsAppDrawerOpen; set => SetProperty(ref _isWhatsAppDrawerOpen, value); }

        private string _whatsAppDraftText = string.Empty;
        public string WhatsAppDraftText { get => _whatsAppDraftText; set => SetProperty(ref _whatsAppDraftText, value); }

        public string BuildWhatsAppQuoteDraft()
        {
            var customerName = SelectedCustomer?.FullName ?? "Sayın Müşterimiz";
            var quoteNo = string.IsNullOrWhiteSpace(CurrentProject.QuoteNumber) ? CurrentProject.ProjectCode : CurrentProject.QuoteNumber;
            var validUntilStr = CurrentProject.ValidUntil.HasValue
                ? CurrentProject.ValidUntil.Value.ToLocalTime().ToString("dd.MM.yyyy")
                : DateTime.UtcNow.AddDays(15).ToLocalTime().ToString("dd.MM.yyyy");
            var totalStr = $"{GrandTotal:N2} {CurrencySymbol}";
            var tryNote = IsForeignCurrency ? $" ({GrandTotalTryEquivalentDisplay})" : string.Empty;

            return $"Sayın {customerName},\n" +
                   $"'{ProjectName}' ({quoteNo} / {RevisionDisplay}) teklifiniz hazırdır.\n" +
                   $"Genel Toplam (KDV Dahil): {totalStr}{tryNote}\n" +
                   $"Geçerlilik Tarihi: {validUntilStr}\n" +
                   $"Detaylı teklif dokümanını inceleyip onayınızı iletebilirsiniz. İyi çalışmalar dileriz.";
        }

        [RelayCommand]
        private void OpenWhatsAppDraft()
        {
            IsTemplateDrawerOpen = false;
            IsRevisionDrawerOpen = false;
            WhatsAppDraftText = BuildWhatsAppQuoteDraft();
            IsWhatsAppDrawerOpen = true;
        }

        [RelayCommand]
        private void CloseWhatsAppDrawer() => IsWhatsAppDrawerOpen = false;

        [RelayCommand]
        private void CopyWhatsAppDraft()
        {
            if (string.IsNullOrWhiteSpace(WhatsAppDraftText)) return;
            System.Windows.Clipboard.SetText(WhatsAppDraftText);
            _toastService?.ShowSuccess("WhatsApp teklif metni panoya kopyalandı.");
        }

        [RelayCommand]
        private void OpenWhatsAppWeb()
        {
            if (string.IsNullOrWhiteSpace(WhatsAppDraftText)) return;
            var digits = new string((SelectedCustomer?.PhoneNumber ?? string.Empty).Where(char.IsDigit).ToArray());
            if (digits.StartsWith("0") && digits.Length == 11) digits = "9" + digits;
            else if (digits.Length == 10) digits = "90" + digits;

            var encoded = Uri.EscapeDataString(WhatsAppDraftText);
            var url = string.IsNullOrWhiteSpace(digits)
                ? $"https://wa.me/?text={encoded}"
                : $"https://wa.me/{digits}?text={encoded}";

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }

        // ════════════════════════════════════════════════════════════════════
        // 6. PQ3A: TEK TIK ATOMİK ONAY DÖNÜŞÜMÜ (İŞ EMRİ + REZERVE + PO + KAPORA)
        // ════════════════════════════════════════════════════════════════════
        public bool IsQuoteApproved => CurrentProject.Id > 0 && CurrentProject.QuoteStatus == QuoteStatus.Approved;

        private bool _isConversionDrawerOpen;
        public bool IsConversionDrawerOpen { get => _isConversionDrawerOpen; set => SetProperty(ref _isConversionDrawerOpen, value); }

        private ApprovedQuoteConversionPreviewDto? _conversionPreview;
        public ApprovedQuoteConversionPreviewDto? ConversionPreview
        {
            get => _conversionPreview;
            private set
            {
                if (SetProperty(ref _conversionPreview, value))
                {
                    OnPropertyChanged(nameof(IsAlreadyConvertedQuote));
                    OnPropertyChanged(nameof(CanExecuteConversion));
                    OnPropertyChanged(nameof(HasShortageProducts));
                    OnPropertyChanged(nameof(HasUnassignedShortages));
                    ExecuteApprovedConversionCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private ApprovedQuoteConversionResult? _conversionResult;
        public ApprovedQuoteConversionResult? ConversionResult
        {
            get => _conversionResult;
            private set
            {
                if (SetProperty(ref _conversionResult, value))
                {
                    OnPropertyChanged(nameof(HasConversionResult));
                    OnPropertyChanged(nameof(HasConversionWarnings));
                    OnPropertyChanged(nameof(CreatedPoSummaryDisplay));
                }
            }
        }

        public bool IsAlreadyConvertedQuote => ConversionPreview?.IsAlreadyConverted == true;
        public bool HasShortageProducts => ConversionPreview?.ShortageItems.Count > 0;
        public bool HasUnassignedShortages => ConversionPreview?.UnassignedShortageCount > 0;
        public bool HasConversionResult => ConversionResult is not null;
        public bool HasConversionWarnings => ConversionResult?.Warnings.Count > 0;
        public string CreatedPoSummaryDisplay => ConversionResult is { CreatedPoNumbers.Count: > 0 }
            ? string.Join(", ", ConversionResult.CreatedPoNumbers)
            : "Açılmadı";

        private bool _conversionReserveStock = true;
        public bool ConversionReserveStock { get => _conversionReserveStock; set => SetProperty(ref _conversionReserveStock, value); }

        private int _conversionReservationDays = 14;
        public int ConversionReservationDays { get => _conversionReservationDays; set => SetProperty(ref _conversionReservationDays, Math.Clamp(value, 1, 90)); }

        private bool _conversionCreateShortagePos = true;
        public bool ConversionCreateShortagePos { get => _conversionCreateShortagePos; set => SetProperty(ref _conversionCreateShortagePos, value); }

        private bool _conversionPostToLedger;
        public bool ConversionPostToLedger { get => _conversionPostToLedger; set => SetProperty(ref _conversionPostToLedger, value); }

        private decimal _conversionDepositAmount;
        public decimal ConversionDepositAmount
        {
            get => _conversionDepositAmount;
            set
            {
                if (SetProperty(ref _conversionDepositAmount, Math.Max(0m, value)))
                    OnPropertyChanged(nameof(ConversionDepositTryPreview));
            }
        }

        public IReadOnlyList<string> ConversionDepositMethods { get; } = new[] { "Cash", "BankTransfer", "CreditCard" };

        private string _conversionDepositMethod = "Cash";
        public string ConversionDepositMethod { get => _conversionDepositMethod; set => SetProperty(ref _conversionDepositMethod, value); }

        public string ConversionDepositTryPreview => IsForeignCurrency
            ? $"≈ ₺{Math.Round(ConversionDepositAmount * ExchangeRate, 2, MidpointRounding.AwayFromZero):N2}"
            : $"₺{ConversionDepositAmount:N2}";

        private bool CanOpenConversionDrawer() => !IsPq2Busy && IsQuoteApproved;

        [RelayCommand(CanExecute = nameof(CanOpenConversionDrawer))]
        private async Task OpenConversionDrawer()
        {
            IsTemplateDrawerOpen = false;
            IsRevisionDrawerOpen = false;
            IsWhatsAppDrawerOpen = false;
            ConversionResult = null;
            IsPq2Busy = true;
            try
            {
                var res = await _commandService.PreviewApprovedConversionAsync(CurrentProject.Id);
                if (res.IsFailure || res.Value is null)
                {
                    _toastService?.ShowError(res.Error);
                    return;
                }
                ConversionPreview = res.Value;
                ConversionDepositAmount = 0m;
                IsConversionDrawerOpen = true;
            }
            finally { IsPq2Busy = false; }
        }

        [RelayCommand]
        private void CloseConversionDrawer() => IsConversionDrawerOpen = false;

        public bool CanExecuteConversion => !IsPq2Busy && ConversionPreview is { IsAlreadyConverted: false } && !HasConversionResult;

        [RelayCommand(CanExecute = nameof(CanExecuteConversion))]
        private async Task ExecuteApprovedConversion()
        {
            if (ConversionPreview is null || ConversionPreview.IsAlreadyConverted) return;

            IsPq2Busy = true;
            try
            {
                var res = await _commandService.ExecuteApprovedConversionAsync(new ApprovedQuoteConversionRequest(
                    Guid.NewGuid(),
                    CurrentProject.Id,
                    CurrentProject.RevisionNumber,
                    ConversionReserveStock,
                    ConversionReservationDays,
                    ConversionCreateShortagePos,
                    ConversionPostToLedger,
                    ConversionDepositAmount,
                    ConversionDepositMethod));

                if (res.IsFailure || res.Value is null)
                {
                    _toastService?.ShowError(res.Error);
                    return;
                }

                ConversionResult = res.Value;
                CurrentProject.ConvertedJobId = res.Value.JobId;
                CurrentProject.ConvertedAtUtc = DateTime.UtcNow;
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ProjectQuote", CurrentProject.Id));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", res.Value.JobId));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Inventory", CurrentProject.Id));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Purchasing", CurrentProject.Id));
                if (ConversionPostToLedger)
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("CustomerLedger", CurrentProject.CustomerId));

                _toastService?.ShowSuccess("Operasyona Dönüştürüldü", $"İş Emri #{res.Value.JobId} oluşturuldu.");
            }
            finally { IsPq2Busy = false; }
        }

        [RelayCommand]
        private void OpenConvertedPurchasing()
        {
            IsConversionDrawerOpen = false;
            _tabLauncher?.OpenPurchasingTab();
        }

        // ══════════════════════════════════════════════════════════════════
        // K1A: Keşif Talebi -> Proje & Fiyat Teklifi Canlı Köprü Özellikleri
        // ══════════════════════════════════════════════════════════════════

        private int? _discoveryJobId;
        public int? DiscoveryJobId
        {
            get => _discoveryJobId;
            private set
            {
                if (SetProperty(ref _discoveryJobId, value))
                {
                    OnPropertyChanged(nameof(HasDiscoveryJob));
                    OnPropertyChanged(nameof(DiscoveryJobCode));
                    OpenDiscoveryJobCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool HasDiscoveryJob => DiscoveryJobId is > 0;
        public string DiscoveryJobCode => HasDiscoveryJob ? $"İŞ-{DiscoveryJobId}" : string.Empty;

        private string _discoveryJobStatus = string.Empty;
        public string DiscoveryJobStatus
        {
            get => _discoveryJobStatus;
            private set => SetProperty(ref _discoveryJobStatus, value);
        }

        private string _discoveryTechnicianName = string.Empty;
        public string DiscoveryTechnicianName
        {
            get => _discoveryTechnicianName;
            private set => SetProperty(ref _discoveryTechnicianName, value);
        }

        private StructureType? _discoveryStructureType;
        public string DiscoveryStructureTypeDisplay =>
            KamatekCrm.Converters.StructureTypeLocalization.ToTurkish(_discoveryStructureType);

        private string _discoverySummaryText = string.Empty;
        public string DiscoverySummaryText
        {
            get => _discoverySummaryText;
            private set => SetProperty(ref _discoverySummaryText, value);
        }

        private string _discoveryFieldNotes = string.Empty;
        public string DiscoveryFieldNotes
        {
            get => _discoveryFieldNotes;
            private set => SetProperty(ref _discoveryFieldNotes, value);
        }

        private int? _discoveryEstimatedBlockCount;
        public int? DiscoveryEstimatedBlockCount
        {
            get => _discoveryEstimatedBlockCount;
            private set
            {
                if (SetProperty(ref _discoveryEstimatedBlockCount, value))
                {
                    OnPropertyChanged(nameof(HasDiscoverySkeletonData));
                    ApplyDiscoverySkeletonToTreeCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private int? _discoveryEstimatedFloorCount;
        public int? DiscoveryEstimatedFloorCount
        {
            get => _discoveryEstimatedFloorCount;
            private set
            {
                if (SetProperty(ref _discoveryEstimatedFloorCount, value))
                {
                    OnPropertyChanged(nameof(HasDiscoverySkeletonData));
                    ApplyDiscoverySkeletonToTreeCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private int? _discoveryEstimatedUnitCount;
        public int? DiscoveryEstimatedUnitCount
        {
            get => _discoveryEstimatedUnitCount;
            private set
            {
                if (SetProperty(ref _discoveryEstimatedUnitCount, value))
                {
                    OnPropertyChanged(nameof(HasDiscoverySkeletonData));
                    ApplyDiscoverySkeletonToTreeCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool HasDiscoverySkeletonData =>
            (DiscoveryEstimatedBlockCount ?? 0) > 0 ||
            (DiscoveryEstimatedFloorCount ?? 0) > 0 ||
            (DiscoveryEstimatedUnitCount ?? 0) > 0;

        private void ApplyDiscoveryContext(ProjectQuoteDetailDto detail)
        {
            DiscoveryJobId = detail.DiscoveryJobId;
            DiscoveryJobStatus = detail.DiscoveryJobStatus ?? string.Empty;
            DiscoveryTechnicianName = string.IsNullOrWhiteSpace(detail.DiscoveryTechnicianName)
                ? "Atanmadı"
                : detail.DiscoveryTechnicianName;
            _discoveryStructureType = detail.StructureType;
            OnPropertyChanged(nameof(DiscoveryStructureTypeDisplay));
            DiscoverySummaryText = detail.DiscoverySummary ?? string.Empty;
            DiscoveryFieldNotes = detail.DiscoveryFieldNotes ?? string.Empty;
            DiscoveryEstimatedBlockCount = detail.EstimatedBlockCount;
            DiscoveryEstimatedFloorCount = detail.EstimatedFloorCount;
            DiscoveryEstimatedUnitCount = detail.EstimatedUnitCount;
        }

        private bool CanOpenDiscoveryJob() => HasDiscoveryJob && !IsPq2Busy;

        [RelayCommand(CanExecute = nameof(CanOpenDiscoveryJob))]
        private async Task OpenDiscoveryJobAsync()
        {
            if (!DiscoveryJobId.HasValue || DiscoveryJobId.Value <= 0 || _tabLauncher is null)
                return;

            var sp = App.ServiceProvider;
            var jobRead = sp?.GetService(typeof(IServiceJobReadService)) as IServiceJobReadService;
            var jobCmd = sp?.GetService(typeof(IServiceJobCommandService)) as IServiceJobCommandService;
            var pdfSvc = sp?.GetService(typeof(PdfService)) as PdfService;
            if (jobRead is null || jobCmd is null || pdfSvc is null)
            {
                _toastService?.ShowWarning("İş emri çalışma alanı servisleri yüklenemedi.");
                return;
            }

            var jobId = DiscoveryJobId.Value;
            var stubJob = new KamatekCrm.ApplicationCore.DTOs.ServiceJobs.ServiceJobRowDto
            {
                Id = jobId,
                CustomerId = CurrentProject.CustomerId ?? 0,
                CustomerFullName = SelectedCustomer?.FullName ?? string.Empty,
                Description = ProjectName ?? string.Empty
            };
            var workspaceVm = new WorkOrderWorkspaceViewModel(
                stubJob,
                jobRead,
                jobCmd,
                pdfSvc,
                _dialogService,
                _toastService);

            if (!await workspaceVm.InitializeAsync())
            {
                _toastService?.ShowError("Keşif iş emri yüklenemedi.");
                return;
            }

            _tabLauncher.OpenWorkOrderWorkspaceTab(
                jobId,
                jobId.ToString(),
                () => workspaceVm);
        }

        private bool CanApplyDiscoverySkeleton() => HasDiscoverySkeletonData && !IsPq2Busy;

        [RelayCommand(CanExecute = nameof(CanApplyDiscoverySkeleton))]
        private void ApplyDiscoverySkeletonToTree()
        {
            var blocks = Math.Clamp(DiscoveryEstimatedBlockCount ?? 1, 1, 20);
            var floors = Math.Clamp(DiscoveryEstimatedFloorCount ?? 1, 1, 50);
            var totalUnits = Math.Clamp(DiscoveryEstimatedUnitCount ?? 1, 1, 500);

            var root = RootNodes.FirstOrDefault();
            if (root is null)
            {
                var rootTitle = string.IsNullOrWhiteSpace(ProjectName) ? "Keşif Proje Yapısı" : ProjectName.Trim();
                root = new ScopeNode { Name = rootTitle, Type = NodeType.Project };
                RootNodes.Add(root);
            }

            if (blocks == 1)
            {
                var blockNode = root.AddChild("Ana Yapı / Blok A", NodeType.Block);
                if (floors > 1)
                {
                    var floorNode = blockNode.AddChild($"Katlar ({floors} Kat)", NodeType.Floor);
                    floorNode.Multiplier = floors;
                }
                if (totalUnits > 1)
                {
                    var flatNode = blockNode.AddChild($"Bağımsız Bölüm / Daire ({totalUnits} Adet)", NodeType.Flat);
                    flatNode.Multiplier = totalUnits;
                }
            }
            else
            {
                var unitsPerBlock = Math.Max(1, totalUnits / blocks);
                var blockNode = root.AddChild($"Bloklar ({blocks} Blok)", NodeType.Block);
                blockNode.Multiplier = blocks;
                if (floors > 1)
                {
                    var floorNode = blockNode.AddChild($"Katlar ({floors} Kat)", NodeType.Floor);
                    floorNode.Multiplier = floors;
                }
                if (unitsPerBlock > 1)
                {
                    var flatNode = blockNode.AddChild($"Daire / Birim ({unitsPerBlock} Adet/Blok)", NodeType.Flat);
                    flatNode.Multiplier = unitsPerBlock;
                }
            }

            IsDirty = true;
            _toastService?.ShowSuccess("Keşif yapı iskeleti proje ağacına eklendi (mevcut düğümler korundu).");
        }
    }
}
