using System.Windows;
using System.Windows.Controls;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class FirstRunWizardView : UserControl
    {
        public FirstRunWizardView()
        {
            InitializeComponent();
            Loaded += FirstRunWizardView_Loaded;
        }

        private async void FirstRunWizardView_Loaded(object sender, RoutedEventArgs e)
        {
            if (DataContext is FirstRunWizardViewModel vm && vm.IsStep1)
            {
                await vm.DetectSystemPostgresAsync();
            }
        }

        private void PostgresSuperPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (DataContext is FirstRunWizardViewModel vm && sender is PasswordBox pb)
            {
                vm.PostgresSuperPassword = pb.Password;
            }
        }

        private void AdminPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (DataContext is FirstRunWizardViewModel vm && sender is PasswordBox pb)
            {
                vm.AdminPassword = pb.Password;
            }
        }

        private void AdminPasswordConfirmBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (DataContext is FirstRunWizardViewModel vm && sender is PasswordBox pb)
            {
                vm.AdminPasswordConfirm = pb.Password;
            }
        }
    }
}
