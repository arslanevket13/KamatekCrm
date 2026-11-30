using System.Windows;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class WorkCategoryManagerWindow : Window
    {
        public WorkCategoryManagerWindow(WorkCategoryManagerViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            viewModel.RequestClose += () =>
            {
                DialogResult = viewModel.HasChanges;
                Close();
            };
        }
    }
}
