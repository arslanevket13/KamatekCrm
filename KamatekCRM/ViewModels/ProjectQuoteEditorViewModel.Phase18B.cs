using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
        public bool IsManagerOrAdmin
        {
            get
            {
                var role = App.CurrentUser?.Role;
                return string.Equals(role, "Admin", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(role, "Manager", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(role, "Yönetici", StringComparison.OrdinalIgnoreCase);
            }
        }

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

        public bool ShowFinancialMargins => IsManagerOrAdmin && !IsCustomerPresentationMode;
        public string CustomerPresentationButtonLabel => IsCustomerPresentationMode
            ? "Maliyetleri Göster"
            : "Müşteri Görünümü";

        [RelayCommand]
        private void ToggleCustomerPresentationMode()
        {
            if (!IsManagerOrAdmin) return;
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

        private void BuildInfraSuggestions()
        {
            int blocks = Math.Max(1, BlockCount);
            int floors = Math.Max(1, FloorCount);
            int flats = Math.Max(1, TotalFlatCount);
            int switchCount = Math.Max(1, (int)Math.Ceiling(flats / 4.0));
            int psuCount = Math.Max(1, (int)Math.Ceiling(flats / 16.0));
            int cableMeters = (int)Math.Ceiling((blocks * floors * 14 + flats * 18) * (1.0 + InfraWastePercent / 100.0));

            var prevProducts = InfraSuggestionRows.ToDictionary(r => r.RoleKey, r => r.MatchedProduct);
            InfraSuggestionRows.Clear();

            InfraSuggestionRows.Add(new InfraSuggestionRow
            {
                RoleKey = "panel",
                RoleLabel = "Blok Giriş Zil / Dış Panel",
                FormulaHint = $"{blocks} blok × 1 adet",
                Quantity = blocks,
                MatchedProduct = prevProducts.GetValueOrDefault("panel") ?? MatchCatalogProduct("zil", "panel", "diyafon", "dış")
            });
            InfraSuggestionRows.Add(new InfraSuggestionRow
            {
                RoleKey = "switch",
                RoleLabel = "Kat Dağıtıcı / PoE Switch",
                FormulaHint = $"{flats} daire / 4",
                Quantity = switchCount,
                MatchedProduct = prevProducts.GetValueOrDefault("switch") ?? MatchCatalogProduct("switch", "dağıtıcı", "poe", "port")
            });
            InfraSuggestionRows.Add(new InfraSuggestionRow
            {
                RoleKey = "psu",
                RoleLabel = "Merkezi Güç Kaynağı (24V/12V)",
                FormulaHint = $"{flats} daire / 16",
                Quantity = psuCount,
                MatchedProduct = prevProducts.GetValueOrDefault("psu") ?? MatchCatalogProduct("güç", "adaptör", "trafo", "power", "psu")
            });
            InfraSuggestionRows.Add(new InfraSuggestionRow
            {
                RoleKey = "cable",
                RoleLabel = "CAT6 / DT8 Sistem Kablosu (m)",
                FormulaHint = $"Geometri + %{InfraWastePercent} fire",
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
        }
    }
}
