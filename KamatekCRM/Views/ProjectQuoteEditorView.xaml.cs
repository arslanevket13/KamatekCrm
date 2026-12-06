using System.Windows;
using System.Windows.Controls;
using KamatekCrm.Shared.Models;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class ProjectQuoteEditorView : UserControl
    {
        public ProjectQuoteEditorView()
        {
            InitializeComponent();
        }

        private void TreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (DataContext is ProjectQuoteEditorViewModel viewModel && e.NewValue is ScopeNode selectedNode)
            {
                viewModel.SelectedNode = selectedNode;
            }
        }
    }
}
