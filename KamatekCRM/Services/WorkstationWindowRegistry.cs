using System;
using System.Collections.Generic;
using System.Windows;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Non-modal iş istasyonu pencerelerinin (İş Emri, Teklif, Ayrılmış Modüller)
    /// aynı kimlik için çift açılmasını önler; açıksa mevcut pencereyi öne getirir.
    /// </summary>
    public static class WorkstationWindowRegistry
    {
        private static readonly Dictionary<string, Window> OpenWindows = new(StringComparer.OrdinalIgnoreCase);

        public static bool TryActivate(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            if (!OpenWindows.TryGetValue(key, out var existing)) return false;

            try
            {
                if (existing.WindowState == WindowState.Minimized)
                {
                    existing.WindowState = WindowState.Normal;
                }
                existing.Activate();
                existing.Focus();
                return true;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Mevcut pencere etkinleştirilemedi; kayıt temizleniyor. Key={Key}", key);
                OpenWindows.Remove(key);
                return false;
            }
        }

        /// <summary>
        /// Pencereyi MainWindow'dan tamamen bağımsız (Owner=null, Topmost=false, ShowInTaskbar=true)
        /// olarak yapılandırır; Z-order kilidini ve sol menü donmasını önler.
        /// </summary>
        public static void ConfigureIndependent(Window window)
        {
            if (window is null) return;
            window.Owner = null;
            window.Topmost = false;
            window.ShowInTaskbar = true;
        }

        public static void Register(string key, Window window)
        {
            if (string.IsNullOrWhiteSpace(key) || window is null) return;
            ConfigureIndependent(window);
            OpenWindows[key] = window;
            window.Closed += (_, _) =>
            {
                if (OpenWindows.TryGetValue(key, out var current) && ReferenceEquals(current, window))
                {
                    OpenWindows.Remove(key);
                }
            };
        }

        /// <summary>
        /// Ana pencere kapatıldığında tüm açık bağımsız iş istasyonu pencerelerini temizce kapatır.
        /// </summary>
        public static void CloseAll()
        {
            var snapshot = new List<Window>(OpenWindows.Values);
            OpenWindows.Clear();
            foreach (var win in snapshot)
            {
                try
                {
                    win.Close();
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Bağımsız iş istasyonu penceresi kapatılırken hata oluştu.");
                }
            }
        }

        public static void PopOutModule(string moduleKey, string title, Func<FrameworkElement> viewFactory)
        {
            var registryKey = $"Detached:{moduleKey}";
            if (TryActivate(registryKey)) return;

            var view = viewFactory();
            bool hasSavedPlacement = WindowPlacementService.HasSavedPlacement(registryKey);
            var window = new Views.DetachedModuleWindow(title, registryKey, view);
            Register(registryKey, window);
            window.Show();
            if (!hasSavedPlacement && Helpers.MonitorHelper.HasMultipleMonitors)
            {
                Helpers.MonitorHelper.SendToNextMonitor(window, maximize: true);
            }
        }
    }
}
