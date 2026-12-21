using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Kullanıcı arayüz yerleşiminin (daraltılmış ray, sütun genişlikleri) kalıcı modeli.
    /// </summary>
    public sealed class GridColumnLayoutState
    {
        public string Header { get; set; } = string.Empty;
        public int DisplayIndex { get; set; }
        public double? PixelWidth { get; set; }
        public bool IsVisible { get; set; } = true;
    }

    public sealed class SavedTabDescriptor
    {
        public string TabKey { get; set; } = string.Empty;
        public bool IsPinned { get; set; }
        public bool IsActive { get; set; }
    }

    public sealed class UserLayoutState
    {
        public bool SidebarCollapsed { get; set; }

        public List<SavedTabDescriptor> OpenTabs { get; set; } = new();

        public Dictionary<string, double[]> SplitterColumns { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public Dictionary<string, List<GridColumnLayoutState>> GridColumns { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Kullanıcıya özel arayüz yerleşimini %LocalAppData%\KamatekCRM\user_layout.json üzerinde
    /// iş parçacığı güvenli biçimde saklar. Bozuk veya eksik dosya uygulamayı asla düşürmez.
    /// </summary>
    public static class UserLayoutPersistenceService
    {
        private static readonly object SyncRoot = new();

        private static readonly string LayoutFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KamatekCRM",
            "user_layout.json");

        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true
        };

        private static UserLayoutState? _state;

        /// <summary>
        /// Kayıtlı daraltma tercihini döndürür; kayıt yoksa <paramref name="fallback"/> kullanılır.
        /// </summary>
        public static bool GetSidebarCollapsed(bool fallback)
        {
            lock (SyncRoot)
            {
                if (_state is not null) return _state.SidebarCollapsed;

                var loaded = TryLoadUnsafe();
                if (loaded is null) return fallback;

                _state = loaded;
                return loaded.SidebarCollapsed;
            }
        }

        /// <summary>
        /// Daraltma tercihini kalıcı olarak kaydeder.
        /// </summary>
        public static void SetSidebarCollapsed(bool collapsed)
        {
            lock (SyncRoot)
            {
                var state = _state ?? TryLoadUnsafe() ?? new UserLayoutState();
                state.SidebarCollapsed = collapsed;
                state.UpdatedAtUtc = DateTime.UtcNow;
                _state = state;
                SaveUnsafe(state);
            }
        }

        public static IReadOnlyList<SavedTabDescriptor> GetOpenTabs()
        {
            lock (SyncRoot)
            {
                var state = _state ?? TryLoadUnsafe();
                if (state?.OpenTabs is null || state.OpenTabs.Count == 0)
                    return Array.Empty<SavedTabDescriptor>();
                return state.OpenTabs.ToArray();
            }
        }

        public static void SetOpenTabs(IEnumerable<SavedTabDescriptor> tabs)
        {
            lock (SyncRoot)
            {
                var state = _state ?? TryLoadUnsafe() ?? new UserLayoutState();
                state.OpenTabs = new List<SavedTabDescriptor>();
                foreach (var t in tabs)
                {
                    if (string.IsNullOrWhiteSpace(t.TabKey)) continue;
                    state.OpenTabs.Add(t);
                    if (state.OpenTabs.Count >= 10) break;
                }
                state.UpdatedAtUtc = DateTime.UtcNow;
                _state = state;
                SaveUnsafe(state);
            }
        }

        /// <summary>
        /// Verilen yerleşim anahtarına ait kayıtlı sütun genişliklerini (piksel) döndürür.
        /// Kayıt yoksa null döner.
        /// </summary>
        public static double[]? GetSplitterWidths(string layoutKey)
        {
            if (string.IsNullOrWhiteSpace(layoutKey)) return null;

            lock (SyncRoot)
            {
                if (_state is null)
                {
                    var loaded = TryLoadUnsafe();
                    if (loaded is null) return null;
                    _state = loaded;
                }

                if (!_state.SplitterColumns.TryGetValue(layoutKey, out var widths) || widths is null || widths.Length == 0)
                {
                    return null;
                }

                return (double[])widths.Clone();
            }
        }

        /// <summary>
        /// Verilen yerleşim anahtarı için sütun genişliklerini (piksel) kalıcı olarak kaydeder.
        /// </summary>
        public static void SetSplitterWidths(string layoutKey, IReadOnlyList<double> widths)
        {
            if (string.IsNullOrWhiteSpace(layoutKey) || widths is null || widths.Count == 0) return;

            lock (SyncRoot)
            {
                var state = _state ?? TryLoadUnsafe() ?? new UserLayoutState();
                var copy = new double[widths.Count];
                for (var i = 0; i < widths.Count; i++)
                {
                    copy[i] = widths[i];
                }

                state.SplitterColumns[layoutKey] = copy;
                state.UpdatedAtUtc = DateTime.UtcNow;
                _state = state;
                SaveUnsafe(state);
            }
        }

        public static List<GridColumnLayoutState>? GetGridColumns(string gridKey)
        {
            if (string.IsNullOrWhiteSpace(gridKey)) return null;

            lock (SyncRoot)
            {
                if (_state is null)
                {
                    var loaded = TryLoadUnsafe();
                    if (loaded is null) return null;
                    _state = loaded;
                }

                if (_state.GridColumns is null ||
                    !_state.GridColumns.TryGetValue(gridKey, out var cols) ||
                    cols is null ||
                    cols.Count == 0)
                {
                    return null;
                }

                return new List<GridColumnLayoutState>(cols);
            }
        }

        public static void SetGridColumns(string gridKey, List<GridColumnLayoutState> columns)
        {
            if (string.IsNullOrWhiteSpace(gridKey) || columns is null) return;

            lock (SyncRoot)
            {
                var state = _state ?? TryLoadUnsafe() ?? new UserLayoutState();
                state.GridColumns ??= new Dictionary<string, List<GridColumnLayoutState>>(StringComparer.OrdinalIgnoreCase);
                state.GridColumns[gridKey] = columns;
                state.UpdatedAtUtc = DateTime.UtcNow;
                _state = state;
                SaveUnsafe(state);
            }
        }

        public static void ResetGridColumns(string gridKey)
        {
            if (string.IsNullOrWhiteSpace(gridKey)) return;

            lock (SyncRoot)
            {
                var state = _state ?? TryLoadUnsafe();
                if (state?.GridColumns is null) return;

                if (state.GridColumns.Remove(gridKey))
                {
                    state.UpdatedAtUtc = DateTime.UtcNow;
                    _state = state;
                    SaveUnsafe(state);
                }
            }
        }

        private static UserLayoutState? TryLoadUnsafe()
        {
            try
            {
                if (!File.Exists(LayoutFilePath)) return null;

                var json = File.ReadAllText(LayoutFilePath);
                if (string.IsNullOrWhiteSpace(json)) return null;

                var state = JsonSerializer.Deserialize<UserLayoutState>(json, SerializerOptions);
                if (state is null) return null;

                var normalized = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
                if (state.SplitterColumns is not null)
                {
                    foreach (var pair in state.SplitterColumns)
                    {
                        if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null) continue;
                        normalized[pair.Key] = pair.Value;
                    }
                }

                state.SplitterColumns = normalized;
                state.GridColumns = state.GridColumns is not null
                    ? new Dictionary<string, List<GridColumnLayoutState>>(state.GridColumns, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, List<GridColumnLayoutState>>(StringComparer.OrdinalIgnoreCase);
                if (state.UpdatedAtUtc.Kind != DateTimeKind.Utc)
                {
                    state.UpdatedAtUtc = state.UpdatedAtUtc.ToUniversalTime();
                }

                return state;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Kullanıcı yerleşim dosyası okunamadı: {Path}", LayoutFilePath);
                return null;
            }
        }

        private static void SaveUnsafe(UserLayoutState state)
        {
            try
            {
                var directory = Path.GetDirectoryName(LayoutFilePath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                var json = JsonSerializer.Serialize(state, SerializerOptions);
                File.WriteAllText(LayoutFilePath, json);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Kullanıcı yerleşimi kaydedilemedi: {Path}", LayoutFilePath);
            }
        }
    }
}
