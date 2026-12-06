using System.Linq;
using System.Windows;
using System.Windows.Controls;
using KamatekCrm.Services;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class WorkOrderWorkspaceView : UserControl
    {
        public WorkOrderWorkspaceView()
        {
            InitializeComponent();
        }

        private void SendToScreenButton_Click(object sender, RoutedEventArgs e)
        {
            var activeTab = WorkspaceTabEngine.Instance.ActiveTab;
            if (activeTab is not null)
            {
                WorkspaceTabEngine.Instance.TearOff(activeTab, forceSendToNextMonitor: true);
            }
        }

        private void OnPhotoAreaDrop(object sender, DragEventArgs e)
        {
            if (DataContext is WorkOrderWorkspaceViewModel vm &&
                e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                files.Length > 0)
            {
                vm.AddDroppedPhotoPaths(files.Where(f => !string.IsNullOrWhiteSpace(f)));
            }
        }
    }
}
