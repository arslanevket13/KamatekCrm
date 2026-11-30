using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Global iş kategorilerini ekleme, düzenleme ve arşivleme penceresi ViewModel'i.
    /// Herhangi bir sektör için özelleştirilebilir.
    /// </summary>
    public partial class WorkCategoryManagerViewModel : ViewModelBase
    {
        private readonly IWorkOrderIntelligenceService _intelligenceService;
        private readonly IToastService _toastService;

        public ObservableCollection<WorkCategoryDto> Categories { get; } = new();
        public ObservableCollection<string> ColorPresets { get; } = new(new[]
        {
            "#2563EB", "#059669", "#0891B2", "#DC2626", "#D97706", "#7C3AED", "#DB2777", "#475569"
        });

        private WorkCategoryDto? _selectedCategory;
        public WorkCategoryDto? SelectedCategory
        {
            get => _selectedCategory;
            set
            {
                if (SetProperty(ref _selectedCategory, value))
                {
                    if (value is not null)
                    {
                        EditingId = value.Id;
                        CategoryName = value.Name;
                        SelectedColorHex = string.IsNullOrWhiteSpace(value.ColorHex) ? "#2563EB" : value.ColorHex;
                        DisplayOrder = value.DisplayOrder;
                        IsActive = value.IsActive;
                    }
                    ToggleArchiveCommand.NotifyCanExecuteChanged();
                }
            }
        }

        [ObservableProperty]
        private int? _editingId;

        private string _categoryName = string.Empty;
        public string CategoryName
        {
            get => _categoryName;
            set
            {
                if (SetProperty(ref _categoryName, value))
                {
                    SaveCategoryCommand.NotifyCanExecuteChanged();
                }
            }
        }

        [ObservableProperty]
        private string _selectedColorHex = "#2563EB";

        [ObservableProperty]
        private int _displayOrder;

        [ObservableProperty]
        private bool _isActive = true;

        public bool HasChanges { get; private set; }

        public event Action? RequestClose;

        public WorkCategoryManagerViewModel(
            IWorkOrderIntelligenceService intelligenceService,
            IToastService toastService)
        {
            _intelligenceService = intelligenceService ?? throw new ArgumentNullException(nameof(intelligenceService));
            _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        }

        public async Task InitializeAsync()
        {
            await LoadCategoriesAsync();
        }

        private async Task LoadCategoriesAsync()
        {
            try
            {
                var res = await _intelligenceService.GetWorkCategoriesAsync(includeArchived: true);
                if (res.IsFailure || res.Value is null)
                {
                    _toastService.ShowError(res.Error);
                    return;
                }

                Categories.Clear();
                foreach (var cat in res.Value)
                {
                    Categories.Add(cat);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Kategori listesi yüklenemedi.");
                _toastService.ShowError("Kategoriler yüklenemedi.");
            }
        }

        [RelayCommand]
        private void NewCategory()
        {
            SelectedCategory = null;
            EditingId = null;
            CategoryName = string.Empty;
            SelectedColorHex = "#2563EB";
            DisplayOrder = Categories.Count + 1;
            IsActive = true;
        }

        private bool CanSaveCategory() => !string.IsNullOrWhiteSpace(CategoryName);

        [RelayCommand(CanExecute = nameof(CanSaveCategory))]
        private async Task SaveCategoryAsync()
        {
            var res = await _intelligenceService.SaveWorkCategoryAsync(new SaveWorkCategoryRequest(
                EditingId,
                CategoryName.Trim(),
                SelectedColorHex,
                SelectedCategory?.DefaultChecklistJson ?? "[]",
                IsActive,
                DisplayOrder));

            if (res.IsFailure)
            {
                _toastService.ShowError(res.Error);
                return;
            }

            HasChanges = true;
            _toastService.ShowSuccess(EditingId.HasValue ? "Kategori güncellendi." : "Yeni kategori eklendi.");
            await LoadCategoriesAsync();
            NewCategory();
        }

        private bool CanToggleArchive() => SelectedCategory is not null;

        [RelayCommand(CanExecute = nameof(CanToggleArchive))]
        private async Task ToggleArchiveAsync()
        {
            if (SelectedCategory is null) return;
            bool nextActive = !SelectedCategory.IsActive;
            var res = await _intelligenceService.ToggleArchiveWorkCategoryAsync(SelectedCategory.Id, nextActive);
            if (res.IsFailure)
            {
                _toastService.ShowError(res.Error);
                return;
            }

            HasChanges = true;
            _toastService.ShowSuccess(nextActive ? "Kategori aktifleştirildi." : "Kategori arşivlendi.");
            await LoadCategoriesAsync();
        }

        [RelayCommand]
        private void Close()
        {
            RequestClose?.Invoke();
        }
    }
}
