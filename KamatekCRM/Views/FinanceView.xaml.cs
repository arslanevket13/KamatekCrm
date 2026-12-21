using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.Views
{
    public partial class FinanceView : UserControl
    {
        public FinanceView()
        {
            InitializeComponent();
            FinanceExplainDrawer.CloseRequested += (_, _) => FinanceExplainDrawer.Visibility = Visibility.Collapsed;
        }

        private void OnExplainWhyClick(object sender, RoutedEventArgs e)
        {
            var explainService = App.ServiceProvider?.GetService<IExplainWhyService>();
            if (explainService == null) return;

            var vm = DataContext as FinanceViewModel;
            var steps = vm?.BuildEarlyPaymentExplainSteps();
            FinanceExplainDrawer.Visibility = Visibility.Visible;
            FinanceExplainDrawer.LoadAsync(explainService, "Finans — Erken Ödeme & Audit", "Transaction", string.Empty, steps)
                .SafeFireAndForget("FinanceView.ExplainWhy");
        }

        private void SmartAmount_GotFocus(object sender, RoutedEventArgs e)
        {
            if (sender is TextBox tb)
            {
                tb.Dispatcher.BeginInvoke(() => tb.SelectAll());
            }
        }

        private void SmartAmount_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && DataContext is FinanceViewModel vm)
            {
                if (vm.EvaluateAmountExpressionCommand.CanExecute(null))
                    vm.EvaluateAmountExpressionCommand.Execute(null);
                e.Handled = true;
            }
        }

        private void SmartAmount_LostFocus(object sender, RoutedEventArgs e)
        {
            if (DataContext is FinanceViewModel vm && vm.EvaluateAmountExpressionCommand.CanExecute(null))
            {
                vm.EvaluateAmountExpressionCommand.Execute(null);
            }
        }
    }
}
