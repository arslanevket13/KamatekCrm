using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows;
using KamatekCrm.Helpers;

namespace KamatekCrm.Services
{
    public sealed class WindowPlacementRecord
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public WindowState WindowState { get; set; } = WindowState.Normal;
    }

    /// <summary>
    /// Pencere konum ve boyutlarını yerel kullanıcı ayarlarında (JSON) saklar,
    /// açılışta geri yükler ve çıkarılmış monitör durumunda birincil ekrana güvenli çeker.
    /// </summary>
    public static class WindowPlacementService
    {
        private static readonly object SyncLock = new();
        private static readonly string SettingsFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KamatekCrm",
            "window-placements.json");

        private static Dictionary<string, WindowPlacementRecord>? _cache;

        public static bool HasSavedPlacement(string windowKey)
        {
            if (string.IsNullOrWhiteSpace(windowKey)) return false;
            var map = LoadAll();
            return map.TryGetValue(windowKey, out var rec) && rec.Width >= 320 && rec.Height >= 240;
        }

        public static void Attach(Window window, string windowKey, Action<bool>? onRestored = null)
        {
            if (window is null || string.IsNullOrWhiteSpace(windowKey)) return;

            window.SourceInitialized += (_, _) =>
            {
                bool wasRestored = Restore(window, windowKey);
                onRestored?.Invoke(wasRestored);
            };
            window.Closing += (_, _) => Save(window, windowKey);
        }

        public static bool Restore(Window window, string windowKey)
        {
            try
            {
                var map = LoadAll();
                if (!map.TryGetValue(windowKey, out var rec)) return false;

                bool wasRestored = false;
                if (rec.Width >= 320 && rec.Height >= 240)
                {
                    window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = rec.Left;
                    window.Top = rec.Top;
                    window.Width = rec.Width;
                    window.Height = rec.Height;
                    wasRestored = true;
                }

                MonitorHelper.EnsureVisibleOnAnyMonitor(window);

                if (rec.WindowState == WindowState.Maximized)
                {
                    window.WindowState = WindowState.Maximized;
                }

                return wasRestored;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Pencere konumu geri yüklenemedi. Key={Key}", windowKey);
                return false;
            }
        }

        public static void Save(Window window, string windowKey)
        {
            try
            {
                var bounds = window.WindowState == WindowState.Normal
                    ? new Rect(window.Left, window.Top, window.Width, window.Height)
                    : window.RestoreBounds;

                if (bounds.Width < 200 || bounds.Height < 150) return;

                lock (SyncLock)
                {
                    var map = LoadAll();
                    map[windowKey] = new WindowPlacementRecord
                    {
                        Left = bounds.Left,
                        Top = bounds.Top,
                        Width = bounds.Width,
                        Height = bounds.Height,
                        WindowState = window.WindowState == WindowState.Minimized ? WindowState.Normal : window.WindowState
                    };

                    var dir = Path.GetDirectoryName(SettingsFilePath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    var json = JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true });
                    File.WriteAllText(SettingsFilePath, json);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Pencere konumu kaydedilemedi. Key={Key}", windowKey);
            }
        }

        private static Dictionary<string, WindowPlacementRecord> LoadAll()
        {
            lock (SyncLock)
            {
                if (_cache is not null) return _cache;
                try
                {
                    if (File.Exists(SettingsFilePath))
                    {
                        var json = File.ReadAllText(SettingsFilePath);
                        _cache = JsonSerializer.Deserialize<Dictionary<string, WindowPlacementRecord>>(json)
                                 ?? new Dictionary<string, WindowPlacementRecord>(StringComparer.OrdinalIgnoreCase);
                        return _cache;
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Pencere konumları dosyası okunamadı.");
                }

                _cache = new Dictionary<string, WindowPlacementRecord>(StringComparer.OrdinalIgnoreCase);
                return _cache;
            }
        }
    }
}
