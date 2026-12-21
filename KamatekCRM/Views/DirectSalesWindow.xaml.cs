using System;
using System.ComponentModel;
using System.Windows;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.Views
{
    /// <summary>
    /// DirectSalesWindow.xaml için etkileşim mantığı
    /// Perakende Satış (POS) Penceresi
    /// </summary>
    public partial class DirectSalesWindow : Window
    {
        private DirectSalesViewModel? _viewModel;
        private bool _isClosing;

        public DirectSalesWindow(DirectSalesViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;

            DirectSalesExplainDrawer.CloseRequested += (_, _) => DirectSalesExplainDrawer.Visibility = Visibility.Collapsed;

            Loaded += DirectSalesWindow_Loaded;
            Closing += DirectSalesWindow_Closing;
            Closed += DirectSalesWindow_Closed;

            if (viewModel is INotifyPropertyChanged npc)
            {
                npc.PropertyChanged += ViewModel_PropertyChanged;
            }
        }

        private void OnExplainWhyClick(object sender, RoutedEventArgs e)
        {
            var explainService = App.ServiceProvider?.GetService<IExplainWhyService>();
            if (explainService == null || _viewModel == null) return;

            var steps = _viewModel.BuildCartExplainSteps();
            DirectSalesExplainDrawer.Visibility = Visibility.Visible;
            DirectSalesExplainDrawer.LoadAsync(explainService, "Perakende Satış — Tutar Açıklaması", "SalesOrder", string.Empty, steps)
                .SafeFireAndForget("DirectSalesWindow.ExplainWhy");
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_isClosing || _viewModel == null) return;

            if (e.PropertyName == nameof(DirectSalesViewModel.FocusBarcodeRequested) && _viewModel.FocusBarcodeRequested)
            {
                FocusBarcode();
                _viewModel.FocusBarcodeRequested = false;
            }
            else if (e.PropertyName == nameof(DirectSalesViewModel.FocusCustomerSearchRequested) && _viewModel.FocusCustomerSearchRequested)
            {
                FocusCustomerSearch();
                _viewModel.FocusCustomerSearchRequested = false;
            }
        }

        private void DirectSalesWindow_Loaded(object sender, RoutedEventArgs e)
        {
            FocusBarcode();
        }

        private void DirectSalesWindow_Closing(object? sender, CancelEventArgs e)
        {
            _isClosing = true;
        }

        private void DirectSalesWindow_Closed(object? sender, EventArgs e)
        {
            Loaded -= DirectSalesWindow_Loaded;
            Closing -= DirectSalesWindow_Closing;
            Closed -= DirectSalesWindow_Closed;

            if (_viewModel is INotifyPropertyChanged npc)
            {
                npc.PropertyChanged -= ViewModel_PropertyChanged;
            }

            if (DataContext is IDisposable disposable)
            {
                disposable.Dispose();
            }

            _viewModel = null;
        }

        public void FocusBarcode()
        {
            if (_isClosing || !IsLoaded) return;
            BarcodeTextBox.Focus();
            BarcodeTextBox.SelectAll();
        }

        public void FocusCustomerSearch()
        {
            if (_isClosing || !IsLoaded) return;
            CustomerSearchTextBox.Focus();
            CustomerSearchTextBox.SelectAll();
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            KamatekCrm.Helpers.WindowControlHelper.SetupWindowControls(this);
        }
    }
}
