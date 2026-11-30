using System.Windows;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class MaterialKitManagerWindow : Window
    {
        public MaterialKitManagerWindow(MaterialKitManagerViewModel viewModel)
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
