using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using KamatekCrm.Helpers;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    /// <summary>
    /// FaultTicketWindow — FaultTicketView içeriğini barındıran ince, DPI güvenli pencere sarmalayıcısı.
    /// </summary>
    public partial class FaultTicketWindow : Window
    {
        private readonly FaultTicketViewModel _viewModel;
        private bool _allowClose;
        private bool _isConfirmingClose;

        public int? CreatedJobId => _viewModel.CreatedJobId;

        public FaultTicketWindow(FaultTicketViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            DataContext = _viewModel;

            Loaded += OnWindowLoaded;
            _viewModel.RequestClose += OnViewModelRequestClose;
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            // 1366x768 @ 125% DPI ekranlarda alt eylem çubuğunun taşmasını önle
            var workArea = SystemParameters.WorkArea;
            if (workArea.Width > 0 && workArea.Height > 0)
            {
                double maxW = Math.Max(MinWidth, workArea.Width - 24);
                double maxH = Math.Max(MinHeight, workArea.Height - 24);
                if (Width > maxW) Width = maxW;
                if (Height > maxH) Height = maxH;
                if (MaxHeight > maxH) MaxHeight = maxH;
            }
        }

        private void OnViewModelRequestClose(bool result)
        {
            _allowClose = true;
            try
            {
                DialogResult = result;
            }
            catch (Exception catchEx)
            {
                Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "FaultTicketWindow.xaml.cs");
            }
            Close();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_allowClose && _viewModel.IsDirty)
            {
                e.Cancel = true;
                if (!_isConfirmingClose)
                {
                    ConfirmAndCloseAsync().SafeFireAndForget("FaultTicketWindow.ConfirmAndCloseAsync");
                }
                return;
            }

            _viewModel.RequestClose -= OnViewModelRequestClose;
            base.OnClosing(e);
        }

        private async Task ConfirmAndCloseAsync()
        {
            _isConfirmingClose = true;
            try
            {
                if (await _viewModel.ConfirmCloseAsync())
                {
                    _allowClose = true;
                    Close();
                }
            }
            finally
            {
                _isConfirmingClose = false;
            }
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            WindowControlHelper.SetupWindowControls(this);
        }
    }
}
