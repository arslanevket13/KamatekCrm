using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.ViewModels
{
    // @anchor: ia2-customer-interactions-quick-sla
    public partial class CustomerInteractionsViewModel
    {
        [RelayCommand]
        private async Task ApplyQuickSlaChipAsync(string? chipKey)
        {
            ActiveKpiFilter = string.Empty;
            SelectedCalendarDate = null;

            ActiveFolder = chipKey switch
            {
                "Overdue" => InteractionFolder.Overdue,
                "Today" => InteractionFolder.Today,
                "AssignedToMe" => InteractionFolder.AssignedToMe,
                "Manager" => InteractionFolder.BallInCourtManager,
                _ => InteractionFolder.All
            };

            OnPropertyChanged(nameof(IsFolderAll));
            OnPropertyChanged(nameof(IsFolderOverdue));
            OnPropertyChanged(nameof(IsFolderToday));
            OnPropertyChanged(nameof(IsFolderAssignedToMe));
            OnPropertyChanged(nameof(IsFolderManager));

            await LoadInteractionsAsync();
        }
    }
}
