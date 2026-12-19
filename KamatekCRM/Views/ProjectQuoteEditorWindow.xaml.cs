using System;
using System.Windows;
using System.Windows.Controls;
using KamatekCrm.Shared.Models;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    /// <summary>
    /// ProjectQuoteEditorWindow.xaml code-behind
    /// </summary>
    public partial class ProjectQuoteEditorWindow : Window
    {
        private readonly ProjectQuoteEditorViewModel _viewModel;

        public ProjectQuoteEditorWindow(ProjectQuoteEditorViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = _viewModel;
            _viewModel.RequestCloseWindow += OnRequestCloseWindow;
            Closing += OnWindowClosing;
            Closed += OnWindowClosed;
        }

        private void OnRequestCloseWindow()
        {
            Close();
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _viewModel.RequestCloseWindow -= OnRequestCloseWindow;
            Closing -= OnWindowClosing;
            Closed -= OnWindowClosed;
            (_viewModel as IDisposable)?.Dispose();
        }

        private bool _forceClose;

        private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            // Pencere kapanırken odak bir TextBox üzerindeyse TSF TextStore.GetVisualInfo
            // PresentationSource null olduğu için 0x80040206 (TS_E_NOLAYOUT) fırlatabilir.
            System.Windows.Input.Keyboard.ClearFocus();

            if (!_forceClose && _viewModel.IsDirty)
            {
                e.Cancel = true;
                ConfirmAndCloseAsync();
            }
        }

        private async void ConfirmAndCloseAsync()
        {
            try
            {
                if (await _viewModel.ConfirmCloseAsync())
                {
                    _forceClose = true;
                    Close();
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Proje teklifi pencere kapatma onayı sırasında hata.");
            }
        }

        /// <summary>
        /// TreeView seçim değişikliği handler
        /// ViewModel'e SelectedNode'u bind etmek için gerekli
        /// </summary>
        private void TreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (DataContext is ProjectQuoteEditorViewModel viewModel && e.NewValue is ScopeNode selectedNode)
            {
                viewModel.SelectedNode = selectedNode;
            }
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            KamatekCrm.Helpers.WindowControlHelper.SetupWindowControls(this);
        }
    }
}
