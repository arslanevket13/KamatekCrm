using System;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace KamatekCrm.ViewModels
{
    public partial class CustomerInteractionsViewModel
    {
        private const string SavedViewModuleKey = "CustomerInteractions";
        private ISavedViewService? _savedViewService;

        public ObservableCollection<SavedViewDto> SavedViews { get; } = new();

        private string _newSavedViewName = string.Empty;
        public string NewSavedViewName
        {
            get => _newSavedViewName;
            set
            {
                if (SetProperty(ref _newSavedViewName, value))
                {
                    SaveCurrentViewCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private SavedViewDto? _activeSavedView;
        public SavedViewDto? ActiveSavedView
        {
            get => _activeSavedView;
            set => SetProperty(ref _activeSavedView, value);
        }

        private sealed record InteractionSavedFilterPayload(
            string Folder,
            string SearchText,
            string KpiFilter);

        private ISavedViewService? ResolveSavedViewService()
            => _savedViewService ??= _serviceProvider.GetService<ISavedViewService>();

        public async Task LoadSavedViewsAsync()
        {
            var svc = ResolveSavedViewService();
            if (svc is null) return;

            try
            {
                var currentUser = _authService.CurrentUser?.Username;
                var result = await svc.GetByModuleAsync(SavedViewModuleKey, currentUser);
                if (result.IsSuccess && result.Value is not null)
                {
                    SavedViews.Clear();
                    foreach (var v in result.Value)
                    {
                        SavedViews.Add(v);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Kayıtlı görünümler yüklenirken hata oluştu");
            }
        }

        private bool CanSaveCurrentView() => !string.IsNullOrWhiteSpace(NewSavedViewName);

        [RelayCommand(CanExecute = nameof(CanSaveCurrentView))]
        private async Task SaveCurrentViewAsync()
        {
            var svc = ResolveSavedViewService();
            if (svc is null) return;

            var name = NewSavedViewName.Trim();
            if (string.IsNullOrWhiteSpace(name)) return;

            try
            {
                var payload = new InteractionSavedFilterPayload(
                    ActiveFolder.ToString(),
                    SearchText ?? string.Empty,
                    ActiveKpiFilter ?? string.Empty);

                var filterJson = JsonSerializer.Serialize(payload);
                var req = new SaveViewRequest(
                    Id: null,
                    ModuleKey: SavedViewModuleKey,
                    Name: name,
                    OwnerUser: _authService.CurrentUser?.Username ?? string.Empty,
                    FilterJson: filterJson,
                    SortColumn: "InteractionDate",
                    SortDescending: true,
                    ColumnsJson: "[]",
                    IsDefault: false,
                    IsShared: true);

                var res = await svc.SaveAsync(req);
                if (res.IsSuccess)
                {
                    NewSavedViewName = string.Empty;
                    await LoadSavedViewsAsync();
                    _toastService.ShowSuccess($"'{name}' görünümü kaydedildi.");
                }
                else
                {
                    _toastService.ShowError(res.Error ?? "Görünüm kaydedilemedi.");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Görünüm kaydedilirken hata oluştu (Name={Name})", name);
                _toastService.ShowError("Görünüm kaydedilirken beklenmedik bir hata oluştu.");
            }
        }

        [RelayCommand]
        private async Task ApplySavedViewAsync(SavedViewDto? view)
        {
            if (view is null) return;

            try
            {
                ActiveSavedView = view;
                if (!string.IsNullOrWhiteSpace(view.FilterJson))
                {
                    var payload = JsonSerializer.Deserialize<InteractionSavedFilterPayload>(view.FilterJson);
                    if (payload is not null)
                    {
                        if (Enum.TryParse<InteractionFolder>(payload.Folder, out var folder))
                        {
                            _activeFolder = folder;
                            OnPropertyChanged(nameof(ActiveFolder));
                        }

                        _searchText = payload.SearchText ?? string.Empty;
                        OnPropertyChanged(nameof(SearchText));

                        _activeKpiFilter = payload.KpiFilter ?? string.Empty;
                        OnPropertyChanged(nameof(ActiveKpiFilter));
                    }
                }

                await LoadInteractionsAsync();
                _toastService.ShowInfo($"'{view.Name}' görünümü uygulandı.");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Kayıtlı görünüm uygulanamadı (Id={Id})", view.Id);
                _toastService.ShowError("Görünüm uygulanırken hata oluştu.");
            }
        }

        private bool CanDeleteSavedView(SavedViewDto? view) => view is not null && view.Id > 0;

        [RelayCommand(CanExecute = nameof(CanDeleteSavedView))]
        private async Task DeleteSavedViewAsync(SavedViewDto? view)
        {
            if (view is null) return;
            var svc = ResolveSavedViewService();
            if (svc is null) return;

            try
            {
                var res = await svc.DeleteAsync(view.Id);
                if (res.IsSuccess)
                {
                    SavedViews.Remove(view);
                    if (ActiveSavedView?.Id == view.Id)
                    {
                        ActiveSavedView = null;
                    }
                    _toastService.ShowInfo($"'{view.Name}' görünümü silindi.");
                }
                else
                {
                    _toastService.ShowError(res.Error ?? "Görünüm silinemedi.");
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Kayıtlı görünüm silinirken hata oluştu (Id={Id})", view.Id);
                _toastService.ShowError("Görünüm silinirken hata oluştu.");
            }
        }
    }
}
