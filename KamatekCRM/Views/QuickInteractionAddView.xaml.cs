using System.Windows;
using System.Windows.Controls;
using KamatekCrm.Services;

namespace KamatekCrm.Views
{
    public partial class QuickInteractionAddView : UserControl
    {
        public QuickInteractionAddView()
        {
            InitializeComponent();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            WorkspaceTabEngine.Instance.CloseActiveTab();
        }
    }
}
