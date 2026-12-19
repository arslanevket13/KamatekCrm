using KamatekCrm.ApplicationCore.Interfaces;

namespace KamatekCrm.Services;

/// <summary>
/// Infrastructure servislerinden WPF EventAggregator'a WorkstationDataChangedEvent yayınlar.
/// </summary>
public sealed class WorkstationDataChangeNotifier : IWorkstationDataChangeNotifier
{
    public void NotifyChanged(string scope, int? entityId = null)
    {
        EventAggregator.Instance.Publish(new WorkstationDataChangedEvent(scope, entityId));
    }
}
