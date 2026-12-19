using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KamatekCrm.Helpers;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    /// <summary>
    /// Bağımsız Cihaz Kabul &amp; Arıza Kaydı görünümü (canlı sekme + ince pencere sarmalayıcısı ortak içeriği).
    /// </summary>
    public partial class FaultTicketView : UserControl
    {
        public FaultTicketView()
        {
            InitializeComponent();
        }

        private void FaultTicketView_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape)
                return;

            // GUARD: Açık bir ComboBox açılır listesi varsa Esc yalnızca listeyi kapatır, formu kapatmaz
            if (IsAnyComboBoxDropDownOpen(this))
                return;

            if (DataContext is FaultTicketViewModel vm)
            {
                if (vm.IsTaxonomyDrawerOpen)
                {
                    e.Handled = true;
                    vm.CloseTaxonomyDrawerCommand.Execute(null);
                    return;
                }

                if (vm.CancelCommand.CanExecute(null))
                {
                    e.Handled = true;
                    vm.CancelCommand.ExecuteAsync(null).SafeFireAndForget("FaultTicketView.EscCancel");
                }
            }
        }

        private void LaborCostTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (DataContext is FaultTicketViewModel vm)
            {
                vm.CommitLaborCostInput();
            }
        }

        private static bool IsAnyComboBoxDropDownOpen(DependencyObject root)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is ComboBox cb && cb.IsDropDownOpen)
                    return true;
                if (IsAnyComboBoxDropDownOpen(child))
                    return true;
            }
            return false;
        }
    }
}
