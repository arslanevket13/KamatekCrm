using System;
using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Uygulama içi view geçişlerini yöneten servis (DI Scoped/Singleton)
    /// </summary>
    public class NavigationService : INotifyPropertyChanged
    {
        private readonly IServiceProvider _serviceProvider;
        private object? _currentView;

        public NavigationService(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
        }

        /// <summary>
        /// Mevcut görünüm
        /// </summary>
        public object? CurrentView
        {
            get => _currentView;
            set
            {
                if (_currentView != value)
                {
                    if (_currentView is LoginViewModel oldLoginViewModel)
                    {
                        oldLoginViewModel.Dispose();
                    }

                    _currentView = value;
                    OnPropertyChanged(nameof(CurrentView));
                }
            }
        }

        /// <summary>
        /// Belirtilen ViewModel tipine geçiş yap (DI'dan çözerek)
        /// </summary>
        public TViewModel NavigateTo<TViewModel>() where TViewModel : notnull
        {
            var vm = _serviceProvider.GetRequiredService<TViewModel>();
            NavigateTo(vm);
            return vm;
        }

        /// <summary>
        /// Belirtilen ViewModel instance'ına geçiş yap
        /// </summary>
        public void NavigateTo(object viewModel)
        {
            if (viewModel is LoginViewModel || viewModel is MainContentViewModel || viewModel is FirstRunWizardViewModel)
            {
                CurrentView = viewModel;
            }
            else
            {
                // Root view MainContentViewModel değilse önce MainContentViewModel'e geç
                if (CurrentView is not MainContentViewModel mainContentVm)
                {
                    mainContentVm = _serviceProvider.GetRequiredService<MainContentViewModel>();
                    CurrentView = mainContentVm;
                }

                // Alt sayfayı Zero-Loss Sekme Motoru + MainContentViewModel içine yerleştir (Sidebar ve yarım formlar korunur)
                var (title, icon) = WorkspaceTabEngine.ResolveTabMeta(viewModel);
                var tabKey = viewModel is CustomerDetailViewModel
                    ? $"Detail:{viewModel.GetType().Name}:{viewModel.GetHashCode()}"
                    : $"Module:{viewModel.GetType().Name}";
                var isClosable = viewModel is not DashboardViewModel;
                var tab = WorkspaceTabEngine.Instance.RegisterExistingInstance(tabKey, title, icon, viewModel, isClosable);
                if (!tab.IsDetached)
                {
                    mainContentVm.CurrentView = tab.ViewModel;
                }
            }
        }

        /// <summary>
        /// Login ekranına git
        /// </summary>
        public void NavigateToLogin()
        {
            NavigateTo<LoginViewModel>();
        }

        /// <summary>
        /// İlk kurulum sihirbazına git
        /// </summary>
        public FirstRunWizardViewModel NavigateToFirstRunWizard(int startStep = 1)
        {
            var vm = _serviceProvider.GetRequiredService<FirstRunWizardViewModel>();
            vm.Initialize(startStep);
            CurrentView = vm;
            return vm;
        }

        /// <summary>
        /// Ana içerik ekranına git
        /// </summary>
        public void NavigateToMainContent()
        {
            // Resolve MainContentViewModel
            CurrentView = _serviceProvider.GetRequiredService<MainContentViewModel>();
        }

        #region INotifyPropertyChanged

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        #endregion
    }
}
