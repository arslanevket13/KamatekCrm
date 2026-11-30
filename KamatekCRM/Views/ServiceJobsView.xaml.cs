using System.Windows.Controls;
using System.Windows.Input;

namespace KamatekCrm.Views
{
    /// <summary>
    /// Interaction logic for ServiceJobsView.xaml
    /// </summary>
    public partial class ServiceJobsView : UserControl
    {
        public ServiceJobsView()
        {
            InitializeComponent();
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
