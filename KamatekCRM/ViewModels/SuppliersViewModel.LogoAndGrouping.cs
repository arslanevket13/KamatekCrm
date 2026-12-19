using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Suppliers;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ViewModels
{
    public partial class SuppliersViewModel
    {
        private readonly ILogoMediaService? _logoMediaService;

        public ObservableCollection<string> AvailableCategoryFilterChips { get; } = new()
        {
            "Tümü", "Kamera", "Kombi", "TV", "Bilgisayar", "Diafon", "Alarm", "Kategorisiz"
        };

        public ObservableCollection<string> QuickCategorySuggestions { get; } = new()
        {
            "Kamera", "Kombi", "TV", "Bilgisayar", "Diafon", "Alarm", "Ağ & Switch", "Kablo & Sarf"
        };

        public ObservableCollection<SupplierCategoryGroupDto> GroupedSuppliers { get; } = new();
        public ObservableCollection<string> SelectedSupplierCategories { get; } = new();

        private string _selectedCategoryFilterChip = "Tümü";
        public string SelectedCategoryFilterChip
        {
            get => _selectedCategoryFilterChip;
            set
            {
                if (SetProperty(ref _selectedCategoryFilterChip, string.IsNullOrWhiteSpace(value) ? "Tümü" : value))
                {
                    if (!string.Equals(_selectedCategoryFilterChip, "Tümü", StringComparison.OrdinalIgnoreCase) && !IsGroupedByCategory)
                    {
                        IsGroupedByCategory = true;
                    }
                    LoadGroupedSuppliersAsync(CancellationToken.None).SafeFireAndForget("SuppliersViewModel.LoadGroupedSuppliersAsync");
                }
            }
        }

        private bool _isGroupedByCategory;
        public bool IsGroupedByCategory
        {
            get => _isGroupedByCategory;
            set
            {
                if (SetProperty(ref _isGroupedByCategory, value) && value)
                {
                    LoadGroupedSuppliersAsync(CancellationToken.None).SafeFireAndForget("SuppliersViewModel.LoadGroupedSuppliersAsync");
                }
            }
        }

        private string? _selectedSupplierLogoPath;
        public string? SelectedSupplierLogoPath
        {
            get => _selectedSupplierLogoPath;
            set => SetProperty(ref _selectedSupplierLogoPath, value);
        }

        private string _newSupplierCategoryText = string.Empty;
        public string NewSupplierCategoryText
        {
            get => _newSupplierCategoryText;
            set => SetProperty(ref _newSupplierCategoryText, value);
        }

        private void SyncSelectedSupplierLogoAndCategories(Supplier? supplier)
        {
            SelectedSupplierLogoPath = supplier?.LogoPath;
            SelectedSupplierCategories.Clear();
            NewSupplierCategoryText = string.Empty;

            if (supplier is null || string.IsNullOrWhiteSpace(supplier.SpecialtyCategoriesJson))
                return;

            try
            {
                var parsed = JsonSerializer.Deserialize<string[]>(supplier.SpecialtyCategoriesJson);
                if (parsed is null)
                    return;

                foreach (var tag in parsed.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    SelectedSupplierCategories.Add(tag);
                }
            }
            catch
            {
                // Bozuk JSON eski kayıtlarda ekranı bozmaz.
            }
        }

        public async Task LoadGroupedSuppliersAsync(CancellationToken cancellationToken)
        {
            if (_supplier360Service is null)
                return;

            try
            {
                var filter = string.Equals(SelectedCategoryFilterChip, "Tümü", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : SelectedCategoryFilterChip;

                var result = await _supplier360Service.GetSuppliersGroupedByCategoryAsync(
                    SearchText?.Trim(),
                    filter,
                    cancellationToken);

                if (cancellationToken.IsCancellationRequested || !result.IsSuccess || result.Value is null)
                    return;

                GroupedSuppliers.Clear();
                foreach (var grp in result.Value)
                {
                    GroupedSuppliers.Add(grp);
                    if (!AvailableCategoryFilterChips.Any(c => c.Equals(grp.CategoryName, StringComparison.OrdinalIgnoreCase)))
                    {
                        var insertIndex = Math.Max(1, AvailableCategoryFilterChips.Count - 1);
                        AvailableCategoryFilterChips.Insert(insertIndex, grp.CategoryName);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Arama iptal edildiğinde sessiz geçilir.
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Kategori bazlı tedarikçi listesi yüklenemedi.");
            }
        }

        [RelayCommand]
        private void SelectCategoryFilterChip(string? category)
        {
            if (string.IsNullOrWhiteSpace(category))
                return;

            SelectedCategoryFilterChip = category;
        }

        [RelayCommand]
        private void SelectSupplierFromGroupCard(SupplierCategoryCardDto? card)
        {
            if (card is null || card.SupplierId <= 0)
                return;

            FocusSupplier(card.SupplierId, SelectedTabIndex);
        }

        [RelayCommand]
        private async Task UploadSelectedSupplierLogoAsync(string? sourceFilePath)
        {
            if (SelectedSupplier is null || SelectedSupplier.Id <= 0)
            {
                _toastService?.ShowWarning("Uyarı", "Logo yüklemek için önce tedarikçiyi kaydedin.");
                return;
            }

            if (string.IsNullOrWhiteSpace(sourceFilePath))
                return;

            if (_logoMediaService is null || _supplier360Service is null)
            {
                _toastService?.ShowError("Hata", "Logo medya servisi kullanılamıyor.");
                return;
            }

            var saveLogo = await _logoMediaService.SaveLogoAsync("Supplier", SelectedSupplier.Id, sourceFilePath);
            if (!saveLogo.IsSuccess || saveLogo.Value is null)
            {
                _toastService?.ShowError("Logo Hatası", string.IsNullOrWhiteSpace(saveLogo.Error) ? "Logo kaydedilemedi." : saveLogo.Error);
                return;
            }

            var updateRes = await _supplier360Service.UpdateSupplierLogoAndCategoriesAsync(
                SelectedSupplier.Id,
                saveLogo.Value.StoredPath,
                SelectedSupplierCategories.ToList(),
                CancellationToken.None,
                saveLogo.Value.Sha256);

            if (!updateRes.IsSuccess)
            {
                _toastService?.ShowError("Kayıt Hatası", string.IsNullOrWhiteSpace(updateRes.Error) ? "Tedarikçi logosu güncellenemedi." : updateRes.Error);
                return;
            }

            SelectedSupplier.LogoPath = saveLogo.Value.StoredPath;
            SelectedSupplier.LogoSha256 = saveLogo.Value.Sha256;
            SelectedSupplierLogoPath = saveLogo.Value.StoredPath;
            OnPropertyChanged(nameof(SelectedSupplier));
            OnPropertyChanged(nameof(FilteredSuppliers));
            await LoadGroupedSuppliersAsync(CancellationToken.None);
            _toastService?.ShowSuccess("Logo Güncellendi", "Tedarikçi logosu kaydedildi.");
        }

        [RelayCommand]
        private async Task RemoveSelectedSupplierLogoAsync()
        {
            if (SelectedSupplier is null || SelectedSupplier.Id <= 0 || _supplier360Service is null)
                return;

            if (_logoMediaService is not null)
                await _logoMediaService.DeleteLogoAsync("Supplier", SelectedSupplier.Id);

            var updateRes = await _supplier360Service.UpdateSupplierLogoAndCategoriesAsync(
                SelectedSupplier.Id,
                null,
                SelectedSupplierCategories.ToList());

            if (!updateRes.IsSuccess)
            {
                _toastService?.ShowError("Hata", string.IsNullOrWhiteSpace(updateRes.Error) ? "Logo kaldırılamadı." : updateRes.Error);
                return;
            }

            SelectedSupplier.LogoPath = null;
            SelectedSupplier.LogoSha256 = null;
            SelectedSupplierLogoPath = null;
            OnPropertyChanged(nameof(SelectedSupplier));
            OnPropertyChanged(nameof(FilteredSuppliers));
            await LoadGroupedSuppliersAsync(CancellationToken.None);
            _toastService?.ShowSuccess("Logo Kaldırıldı", "Tedarikçi logosu temizlendi.");
        }

        [RelayCommand]
        private async Task ToggleSupplierCategoryChipAsync(string? category)
        {
            if (SelectedSupplier is null || SelectedSupplier.Id <= 0 || string.IsNullOrWhiteSpace(category))
                return;

            var trimmed = category.Trim();
            var existing = SelectedSupplierCategories.FirstOrDefault(c => c.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                SelectedSupplierCategories.Remove(existing);
            }
            else
            {
                SelectedSupplierCategories.Add(trimmed);
            }

            await PersistSelectedSupplierCategoriesAsync();
        }

        [RelayCommand]
        private async Task AddNewSupplierCategoryAsync()
        {
            if (SelectedSupplier is null || SelectedSupplier.Id <= 0)
            {
                _toastService?.ShowWarning("Uyarı", "Kategori eklemek için önce tedarikçiyi kaydedin.");
                return;
            }

            var trimmed = NewSupplierCategoryText?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                return;

            if (!SelectedSupplierCategories.Any(c => c.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                SelectedSupplierCategories.Add(trimmed);
            }

            if (!QuickCategorySuggestions.Any(c => c.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                QuickCategorySuggestions.Add(trimmed);
            }

            if (!AvailableCategoryFilterChips.Any(c => c.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
            {
                var insertIdx = Math.Max(1, AvailableCategoryFilterChips.Count - 1);
                AvailableCategoryFilterChips.Insert(insertIdx, trimmed);
            }

            NewSupplierCategoryText = string.Empty;
            await PersistSelectedSupplierCategoriesAsync();
        }

        [RelayCommand]
        private async Task RemoveSupplierCategoryAsync(string? category)
        {
            if (SelectedSupplier is null || SelectedSupplier.Id <= 0 || string.IsNullOrWhiteSpace(category))
                return;

            var existing = SelectedSupplierCategories.FirstOrDefault(c => c.Equals(category.Trim(), StringComparison.OrdinalIgnoreCase));
            if (existing is null)
                return;

            SelectedSupplierCategories.Remove(existing);
            await PersistSelectedSupplierCategoriesAsync();
        }

        private async Task PersistSelectedSupplierCategoriesAsync()
        {
            if (SelectedSupplier is null || SelectedSupplier.Id <= 0 || _supplier360Service is null)
                return;

            var list = SelectedSupplierCategories.ToList();
            var res = await _supplier360Service.UpdateSupplierLogoAndCategoriesAsync(
                SelectedSupplier.Id,
                SelectedSupplier.LogoPath,
                list);

            if (!res.IsSuccess)
            {
                _toastService?.ShowError("Hata", string.IsNullOrWhiteSpace(res.Error) ? "Kategoriler kaydedilemedi." : res.Error);
                return;
            }

            SelectedSupplier.SpecialtyCategoriesJson = list.Count > 0 ? JsonSerializer.Serialize(list) : null;
            await LoadGroupedSuppliersAsync(CancellationToken.None);
        }
    }
}
