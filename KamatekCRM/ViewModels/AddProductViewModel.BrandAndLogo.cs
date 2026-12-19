using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.ViewModels
{
    public partial class AddProductViewModel
    {
        private readonly IBrandService? _brandService;
        private readonly ILogoMediaService? _logoMediaService;
        private string? _pendingProductLogoSourcePath;
        private bool _removeProductLogoRequested;

        public ObservableCollection<BrandDto> AvailableBrands { get; } = new();

        private BrandDto? _selectedBrandItem;
        public BrandDto? SelectedBrandItem
        {
            get => _selectedBrandItem;
            set
            {
                if (SetProperty(ref _selectedBrandItem, value))
                {
                    if (_newProduct != null)
                    {
                        _newProduct.BrandId = value?.Id;
                        if (value != null)
                        {
                            _newProduct.Brand ??= new KamatekCrm.Shared.Models.Brand();
                            _newProduct.Brand.Id = value.Id;
                            _newProduct.Brand.Name = value.Name;
                            _newProduct.Brand.BrandName = value.Name;
                            _newProduct.Brand.LogoPath = value.LogoPath;
                        }
                        OnPropertyChanged(nameof(NewProduct));
                    }

                    OnPropertyChanged(nameof(InheritedBrandLogoPath));
                }
            }
        }

        private string? _productLogoPath;
        public string? ProductLogoPath
        {
            get => _productLogoPath;
            set => SetProperty(ref _productLogoPath, value);
        }

        public string? InheritedBrandLogoPath => SelectedBrandItem?.LogoPath;

        private bool _isQuickBrandDrawerOpen;
        public bool IsQuickBrandDrawerOpen
        {
            get => _isQuickBrandDrawerOpen;
            set => SetProperty(ref _isQuickBrandDrawerOpen, value);
        }

        private string _newBrandName = string.Empty;
        public string NewBrandName
        {
            get => _newBrandName;
            set => SetProperty(ref _newBrandName, value);
        }

        private string? _newBrandLogoSourcePath;
        public string? NewBrandLogoSourcePath
        {
            get => _newBrandLogoSourcePath;
            set => SetProperty(ref _newBrandLogoSourcePath, value);
        }

        private void InitializeBrandAndLogo()
        {
            _pendingProductLogoSourcePath = null;
            _removeProductLogoRequested = false;
            ProductLogoPath = _newProduct?.LogoPath;
            IsQuickBrandDrawerOpen = false;
            NewBrandName = string.Empty;
            NewBrandLogoSourcePath = null;

            LoadBrandsForProductAsync().SafeFireAndForget("AddProductViewModel.LoadBrandsForProductAsync");
        }

        private async Task LoadBrandsForProductAsync()
        {
            try
            {
                if (_brandService != null)
                {
                    var result = await _brandService.GetActiveBrandsAsync();
                    if (!result.IsSuccess || result.Value is null)
                        return;

                    ApplyLoadedBrands(result.Value);
                    return;
                }

                await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                var fallback = await ctx.Brands.AsNoTracking()
                    .Where(b => b.IsActive)
                    .OrderBy(b => b.Name)
                    .Take(500)
                    .Select(b => new BrandDto(
                        b.Id,
                        string.IsNullOrWhiteSpace(b.Name) ? b.BrandName : b.Name,
                        b.LogoPath,
                        b.LogoSha256,
                        b.Website,
                        b.IsActive,
                        b.CreatedAtUtc))
                    .ToListAsync();

                ApplyLoadedBrands(fallback);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Markalar yüklenemedi.");
            }
        }

        private void ApplyLoadedBrands(System.Collections.Generic.IReadOnlyList<BrandDto> brands)
        {
            AvailableBrands.Clear();
            foreach (var brand in brands)
            {
                AvailableBrands.Add(brand);
            }

            if (_newProduct?.BrandId is int brandId && brandId > 0)
            {
                SelectedBrandItem = AvailableBrands.FirstOrDefault(b => b.Id == brandId);
            }
            else if (!string.IsNullOrWhiteSpace(_newProduct?.Brand?.Name))
            {
                SelectedBrandItem = AvailableBrands.FirstOrDefault(
                    b => b.Name.Equals(_newProduct.Brand.Name, StringComparison.OrdinalIgnoreCase));
            }
        }

        [RelayCommand]
        private void ToggleQuickBrandDrawer()
        {
            IsQuickBrandDrawerOpen = !IsQuickBrandDrawerOpen;
            if (!IsQuickBrandDrawerOpen)
            {
                NewBrandName = string.Empty;
                NewBrandLogoSourcePath = null;
            }
        }

        [RelayCommand]
        private void SelectNewBrandLogoFile(string? filePath)
        {
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                NewBrandLogoSourcePath = filePath;
            }
        }

        [RelayCommand]
        private void ClearNewBrandLogo()
        {
            NewBrandLogoSourcePath = null;
        }

        [RelayCommand]
        private async Task SaveQuickBrandAsync()
        {
            if (string.IsNullOrWhiteSpace(NewBrandName))
            {
                _toastService?.ShowWarning("Uyarı", "Marka adı boş olamaz.");
                return;
            }

            if (_brandService is null)
            {
                _toastService?.ShowError("Hata", "Marka servisi kullanılamıyor.");
                return;
            }

            var result = await _brandService.UpsertBrandAsync(NewBrandName.Trim(), NewBrandLogoSourcePath);
            if (!result.IsSuccess || result.Value is null)
            {
                _toastService?.ShowError("Hata", string.IsNullOrWhiteSpace(result.Error) ? "Marka kaydedilemedi." : result.Error);
                return;
            }

            var saved = result.Value;
            var existing = AvailableBrands.FirstOrDefault(b => b.Id == saved.Id);
            if (existing is not null)
            {
                var idx = AvailableBrands.IndexOf(existing);
                AvailableBrands[idx] = saved;
            }
            else
            {
                AvailableBrands.Add(saved);
            }

            SelectedBrandItem = saved;
            IsQuickBrandDrawerOpen = false;
            NewBrandName = string.Empty;
            NewBrandLogoSourcePath = null;
            _toastService?.ShowSuccess("Marka Kaydedildi", $"{saved.Name} marka listesine eklendi.");
        }

        [RelayCommand]
        private void SelectProductLogoFile(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return;

            _pendingProductLogoSourcePath = filePath;
            _removeProductLogoRequested = false;
            ProductLogoPath = filePath;
        }

        [RelayCommand]
        private void RemoveProductLogo()
        {
            _pendingProductLogoSourcePath = null;
            _removeProductLogoRequested = true;
            ProductLogoPath = null;
            if (_newProduct != null)
            {
                _newProduct.LogoPath = null;
            }
        }

        private async Task PersistPendingProductLogoAsync(int productId)
        {
            if (productId <= 0 || _logoMediaService is null)
                return;

            if (!string.IsNullOrWhiteSpace(_pendingProductLogoSourcePath))
            {
                var saveRes = await _logoMediaService.SaveLogoAsync("Product", productId, _pendingProductLogoSourcePath);
                if (saveRes.IsSuccess && saveRes.Value is not null)
                {
                    await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                    var tracked = await ctx.Products.FirstOrDefaultAsync(p => p.Id == productId);
                    if (tracked is not null)
                    {
                        tracked.LogoPath = saveRes.Value.StoredPath;
                        await ctx.SaveChangesAsync();
                    }

                    if (_newProduct != null)
                        _newProduct.LogoPath = saveRes.Value.StoredPath;
                    ProductLogoPath = saveRes.Value.StoredPath;
                }
                else
                {
                    _toastService?.ShowWarning("Logo Uyarısı", string.IsNullOrWhiteSpace(saveRes.Error) ? "Ürün logosu kaydedilemedi." : saveRes.Error);
                }

                _pendingProductLogoSourcePath = null;
                _removeProductLogoRequested = false;
            }
            else if (_removeProductLogoRequested)
            {
                await _logoMediaService.DeleteLogoAsync("Product", productId);
                await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                var tracked = await ctx.Products.FirstOrDefaultAsync(p => p.Id == productId);
                if (tracked is not null && tracked.LogoPath is not null)
                {
                    tracked.LogoPath = null;
                    await ctx.SaveChangesAsync();
                }

                if (_newProduct != null)
                    _newProduct.LogoPath = null;
                ProductLogoPath = null;
                _removeProductLogoRequested = false;
            }
        }
    }
}
