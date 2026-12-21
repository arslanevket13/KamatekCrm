using System.Windows;
using System.Windows.Controls;
using KamatekCrm.Helpers;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class BulkImportView : UserControl
    {
        public BulkImportView()
        {
            InitializeComponent();
        }

        private void PreviewGrid_Drop(object sender, DragEventArgs e)
        {
            if (DataContext is not BulkImportViewModel vm) return;
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                files.Length > 0)
            {
                vm.PreviewFileAsync(files[0]).SafeFireAndForget("BulkImportView.Drop");
            }
        }
    }
}
