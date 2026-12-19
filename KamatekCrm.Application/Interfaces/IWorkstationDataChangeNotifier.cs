namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// Infrastructure katmanından WPF EventAggregator / WorkstationDataChangedEvent yayınlamak için köprü arayüzü.
/// </summary>
public interface IWorkstationDataChangeNotifier
{
    void NotifyChanged(string scope, int? entityId = null);
}
