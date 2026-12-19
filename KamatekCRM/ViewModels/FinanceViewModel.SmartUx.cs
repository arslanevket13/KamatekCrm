using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// FinanceView FU1 akıllı UX yardımcıları: kompakt İşlemler & Dışa Aktar menü durumu.
    /// </summary>
    public partial class FinanceViewModel
    {
        private bool _isActionsMenuOpen;

        public bool IsActionsMenuOpen
        {
            get => _isActionsMenuOpen;
            set => SetProperty(ref _isActionsMenuOpen, value);
        }

        [RelayCommand]
        private void ToggleActionsMenu()
        {
            IsActionsMenuOpen = !IsActionsMenuOpen;
        }

        [RelayCommand]
        private void CloseActionsMenu()
        {
            IsActionsMenuOpen = false;
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void MenuOpenTransferDrawer()
        {
            IsActionsMenuOpen = false;
            OpenTransferDrawerCommand.Execute(null);
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private async Task MenuOpenRecurringDrawer()
        {
            IsActionsMenuOpen = false;
            await OpenRecurringDrawerCommand.ExecuteAsync(null);
        }

        [RelayCommand(CanExecute = nameof(CanRunAccountCreate))]
        private void MenuOpenAccountDrawer()
        {
            IsActionsMenuOpen = false;
            OpenAccountDrawerCommand.Execute(null);
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceRead))]
        private async Task MenuExportCashLedgerPdf()
        {
            IsActionsMenuOpen = false;
            await ExportCashLedgerPdfCommand.ExecuteAsync(null);
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceRead))]
        private async Task MenuExportAccountantCsv()
        {
            IsActionsMenuOpen = false;
            await ExportAccountantCsvCommand.ExecuteAsync(null);
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceRead))]
        private async Task MenuExportProfitLossPdf()
        {
            IsActionsMenuOpen = false;
            await ExportProfitLossPdfCommand.ExecuteAsync(null);
        }
    }
}
