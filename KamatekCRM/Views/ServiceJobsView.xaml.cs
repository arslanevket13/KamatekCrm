using System.Windows.Controls;
using System.Windows.Input;

namespace KamatekCrm.Views
{
    /// <summary>
    /// Interaction logic for ServiceJobsView.xaml
    /// </summary>
    public partial class ServiceJobsView : UserControl
    {
        private bool _initialWidthApplied;

        public ServiceJobsView()
        {
            InitializeComponent();
            SizeChanged += OnViewSizeChanged;
        }

        private void OnViewSizeChanged(object sender, System.Windows.SizeChangedEventArgs e)
        {
            if (_initialWidthApplied || e.NewSize.Width <= 0) return;
            _initialWidthApplied = true;
            if (DataContext is ViewModels.ServiceJobViewModel vm)
            {
                // 1440px altındaki ekranlarda (örn. 1366x768) önizleme çekmecesi varsayılan kapalı başlar
                vm.IsPeekOpen = e.NewSize.Width >= 1440;
            }
        }

        private void DataGridRow_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is DataGridRow row)
            {
                row.IsSelected = true;
                row.Focus();
            }
        }

        private void PopOutButton_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            Services.WorkstationWindowRegistry.PopOutModule(
                "ServiceJobs",
                "İş Emirleri",
                () => new ServiceJobsView { DataContext = DataContext });
        }
    }
}
