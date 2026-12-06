using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace KamatekCrm.Helpers
{
    public sealed record MonitorBounds(
        Rect WorkAreaPx,
        Rect MonitorAreaPx,
        bool IsPrimary,
        double DpiScaleX = 1.0,
        double DpiScaleY = 1.0);

    /// <summary>
    /// Çoklu monitör algılama, Per-Monitor DPI hesaplama, güvenli sınır kontrolü ve tek tıkla diğer ekrana gönderme yardımcısı.
    /// </summary>
    public static class MonitorHelper
    {
        private const int MONITORINFOF_PRIMARY = 0x00000001;
        private const int MDT_EFFECTIVE_DPI = 0;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
        }

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("Shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        private static (double ScaleX, double ScaleY) GetMonitorDpiScale(IntPtr hMonitor)
        {
            try
            {
                if (hMonitor != IntPtr.Zero && GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dpiX, out uint dpiY) == 0)
                {
                    return (dpiX > 0 ? dpiX / 96.0 : 1.0, dpiY > 0 ? dpiY / 96.0 : 1.0);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Shcore GetDpiForMonitor çağrısı başarısız; 96 DPI (1.0) varsayıldı.");
            }
            return (1.0, 1.0);
        }

        public static IReadOnlyList<MonitorBounds> GetMonitors()
        {
            var list = new List<MonitorBounds>();
            try
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref RECT _, IntPtr _) =>
                {
                    var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(hMonitor, ref info))
                    {
                        var work = new Rect(
                            info.rcWork.Left,
                            info.rcWork.Top,
                            Math.Max(1, info.rcWork.Right - info.rcWork.Left),
                            Math.Max(1, info.rcWork.Bottom - info.rcWork.Top));
                        var full = new Rect(
                            info.rcMonitor.Left,
                            info.rcMonitor.Top,
                            Math.Max(1, info.rcMonitor.Right - info.rcMonitor.Left),
                            Math.Max(1, info.rcMonitor.Bottom - info.rcMonitor.Top));
                        var (monScaleX, monScaleY) = GetMonitorDpiScale(hMonitor);
                        list.Add(new MonitorBounds(work, full, (info.dwFlags & MONITORINFOF_PRIMARY) != 0, monScaleX, monScaleY));
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Monitör listesi alınamadı; birincil ekran varsayıldı.");
            }

            if (list.Count == 0)
            {
                var fallback = SystemParameters.WorkArea;
                list.Add(new MonitorBounds(fallback, fallback, true));
            }

            return list;
        }

        public static int GetMonitorCount() => GetMonitors().Count;

        public static bool HasMultipleMonitors => GetMonitorCount() > 1;

        public static void EnsureVisibleOnAnyMonitor(Window window)
        {
            if (window is null) return;
            var monitors = GetMonitors();
            var (scaleX, scaleY) = GetDpiScale(window);

            var winRectPx = new Rect(
                window.Left * scaleX,
                window.Top * scaleY,
                Math.Max(200, window.Width) * scaleX,
                Math.Max(150, window.Height) * scaleY);

            bool intersectsAny = monitors.Any(m =>
            {
                var inter = Rect.Intersect(m.WorkAreaPx, winRectPx);
                return !inter.IsEmpty && inter.Width >= 80 && inter.Height >= 60;
            });

            if (intersectsAny) return;

            var primary = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
            var targetScaleX = primary.DpiScaleX > 0 ? primary.DpiScaleX : scaleX;
            var targetScaleY = primary.DpiScaleY > 0 ? primary.DpiScaleY : scaleY;
            var workDip = new Rect(
                primary.WorkAreaPx.Left / targetScaleX,
                primary.WorkAreaPx.Top / targetScaleY,
                primary.WorkAreaPx.Width / targetScaleX,
                primary.WorkAreaPx.Height / targetScaleY);

            window.Width = Math.Min(window.Width, workDip.Width - 20);
            window.Height = Math.Min(window.Height, workDip.Height - 20);
            window.Left = workDip.Left + Math.Max(0, (workDip.Width - window.Width) / 2);
            window.Top = workDip.Top + Math.Max(0, (workDip.Height - window.Height) / 2);
        }

        public static void SendToNextMonitor(Window window, bool maximize = true)
        {
            if (window is null) return;
            var monitors = GetMonitors();
            if (monitors.Count < 2) return;

            var (scaleX, scaleY) = GetDpiScale(window);
            var centerX = (window.Left + (window.ActualWidth > 0 ? window.ActualWidth : window.Width) / 2) * scaleX;
            var centerY = (window.Top + (window.ActualHeight > 0 ? window.ActualHeight : window.Height) / 2) * scaleY;

            int currentIndex = 0;
            for (int i = 0; i < monitors.Count; i++)
            {
                if (monitors[i].MonitorAreaPx.Contains(centerX, centerY))
                {
                    currentIndex = i;
                    break;
                }
            }

            var target = monitors[(currentIndex + 1) % monitors.Count];
            var targetScaleX = target.DpiScaleX > 0 ? target.DpiScaleX : scaleX;
            var targetScaleY = target.DpiScaleY > 0 ? target.DpiScaleY : scaleY;
            var workDip = new Rect(
                target.WorkAreaPx.Left / targetScaleX,
                target.WorkAreaPx.Top / targetScaleY,
                target.WorkAreaPx.Width / targetScaleX,
                target.WorkAreaPx.Height / targetScaleY);

            window.WindowState = WindowState.Normal;
            window.Width = Math.Min(window.Width > 200 ? window.Width : 1200, workDip.Width - 24);
            window.Height = Math.Min(window.Height > 150 ? window.Height : 760, workDip.Height - 24);
            window.Left = workDip.Left + Math.Max(0, (workDip.Width - window.Width) / 2);
            window.Top = workDip.Top + Math.Max(0, (workDip.Height - window.Height) / 2);

            if (maximize)
            {
                window.WindowState = WindowState.Maximized;
            }
            window.Activate();
        }

        private static (double ScaleX, double ScaleY) GetDpiScale(Window window)
        {
            try
            {
                var source = PresentationSource.FromVisual(window);
                if (source?.CompositionTarget is not null)
                {
                    var m = source.CompositionTarget.TransformToDevice;
                    return (m.M11 > 0 ? m.M11 : 1.0, m.M22 > 0 ? m.M22 : 1.0);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "DPI ölçeği okunamadı; 1.0 kullanıldı.");
            }
            return (1.0, 1.0);
        }
    }
}
