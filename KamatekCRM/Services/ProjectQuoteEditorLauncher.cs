using KamatekCrm.ViewModels;
using KamatekCrm.Views;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.Services;

public interface IProjectQuoteEditorLauncher
{
    void ShowNew();
    void ShowEdit(int projectId);
}

/// <summary>
/// Pencere oluşturma ayrıntısını ViewModel'lerden ayıran masaüstü adaptörü.
/// </summary>
public sealed class ProjectQuoteEditorLauncher : IProjectQuoteEditorLauncher
{
    private readonly IServiceProvider _serviceProvider;

    public ProjectQuoteEditorLauncher(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public void ShowNew()
    {
        var window = CreateWindow();
        WindowPlacementService.Attach(window, "ProjectQuoteEditor");
        window.Closed += (_, _) => EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Quote"));
        window.Show();
    }

    public void ShowEdit(int projectId)
    {
        var key = $"ProjectQuote:{projectId}";
        if (WorkstationWindowRegistry.TryActivate(key)) return;

        var window = CreateWindow();
        if (window.DataContext is ProjectQuoteEditorViewModel viewModel)
            viewModel.LoadExistingProject(projectId);

        WindowPlacementService.Attach(window, "ProjectQuoteEditor");
        WorkstationWindowRegistry.Register(key, window);
        window.Closed += (_, _) => EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Quote", projectId));
        window.Show();
    }

    private ProjectQuoteEditorWindow CreateWindow() =>
        _serviceProvider.GetRequiredService<ProjectQuoteEditorWindow>();
}
