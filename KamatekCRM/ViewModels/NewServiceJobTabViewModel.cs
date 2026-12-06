using System;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// ServiceJobViewModel'i liste görünümüyle (ServiceJobsView) DataTemplate çakışması olmadan
    /// canlı sekme (NewServiceJobView) olarak barındıran hafif sarmalayıcı ViewModel.
    /// </summary>
    public sealed class NewServiceJobTabViewModel : IDisposable
    {
        public ServiceJobViewModel Inner { get; }
        public bool IsDirty { get; set; }
        public bool IsSaved { get; set; }
        public Action? RequestCloseTab { get; set; }

        public NewServiceJobTabViewModel(ServiceJobViewModel inner)
        {
            Inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public void Dispose()
        {
            if (Inner is IDisposable d)
            {
                try { d.Dispose(); }
                catch (Exception ex) { Serilog.Log.Debug(ex, "NewServiceJobTabViewModel.Dispose uyarısı."); }
            }
        }
    }
}
