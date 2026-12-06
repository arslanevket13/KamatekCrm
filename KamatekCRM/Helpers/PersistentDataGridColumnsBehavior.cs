using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using KamatekCrm.Services;
using Serilog;

namespace KamatekCrm.Helpers
{
    /// <summary>
    /// DataGrid sütun görünürlüğü, sırası ve genişliklerini kullanıcı bazında kalıcı hale getirir
    /// ve başlık satırına sağ tık "Sütunları Özelleştir" menüsü ekler.
    /// </summary>
    public static class PersistentDataGridColumnsBehavior
    {
        public static readonly DependencyProperty GridKeyProperty =
            DependencyProperty.RegisterAttached(
                "GridKey",
                typeof(string),
                typeof(PersistentDataGridColumnsBehavior),
                new PropertyMetadata(null, OnGridKeyChanged));

        public static string? GetGridKey(DependencyObject obj) => (string?)obj.GetValue(GridKeyProperty);
        public static void SetGridKey(DependencyObject obj, string? value) => obj.SetValue(GridKeyProperty, value);

        private static void OnGridKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not DataGrid grid) return;

            grid.Loaded -= OnGridLoaded;
            grid.Unloaded -= OnGridUnloaded;
            grid.ColumnReordered -= OnColumnReordered;
            grid.PreviewMouseRightButtonUp -= OnPreviewMouseRightButtonUp;

            if (e.NewValue is string key && !string.IsNullOrWhiteSpace(key))
            {
                grid.CanUserReorderColumns = true;
                grid.CanUserResizeColumns = true;
                grid.Loaded += OnGridLoaded;
                grid.Unloaded += OnGridUnloaded;
                grid.ColumnReordered += OnColumnReordered;
                grid.PreviewMouseRightButtonUp += OnPreviewMouseRightButtonUp;
            }
        }

        private static void OnGridLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not DataGrid grid) return;
            var key = GetGridKey(grid);
            if (string.IsNullOrWhiteSpace(key)) return;

            try
            {
                var saved = UserLayoutPersistenceService.GetGridColumns(key);
                if (saved is null || saved.Count == 0) return;

                var byHeader = saved
                    .Where(c => !string.IsNullOrWhiteSpace(c.Header))
                    .GroupBy(c => c.Header, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                foreach (var col in grid.Columns)
                {
                    var header = ResolveColumnKey(col);
                    if (string.IsNullOrWhiteSpace(header) || !byHeader.TryGetValue(header, out var state))
                        continue;

                    col.Visibility = state.IsVisible ? Visibility.Visible : Visibility.Collapsed;
                    if (state.PixelWidth.HasValue && state.PixelWidth.Value >= 40 && state.PixelWidth.Value <= 1200)
                    {
                        col.Width = new DataGridLength(state.PixelWidth.Value, DataGridLengthUnitType.Pixel);
                    }
                }

                // DisplayIndex sıralamasını en son uygula (aralık taşması olmadan)
                var ordered = grid.Columns
                    .Select(c => new { Col = c, Key = ResolveColumnKey(c) })
                    .Where(x => !string.IsNullOrWhiteSpace(x.Key) && byHeader.ContainsKey(x.Key!))
                    .OrderBy(x => byHeader[x.Key!].DisplayIndex)
                    .ToList();

                foreach (var entry in ordered)
                {
                    var targetIndex = Math.Clamp(byHeader[entry.Key!].DisplayIndex, 0, grid.Columns.Count - 1);
                    if (entry.Col.DisplayIndex != targetIndex)
                    {
                        entry.Col.DisplayIndex = targetIndex;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "DataGrid sütun yerleşimi yüklenemedi (GridKey={GridKey})", key);
            }
        }

        private static void OnGridUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is DataGrid grid)
            {
                PersistColumns(grid);
            }
        }

        private static void OnColumnReordered(object? sender, DataGridColumnEventArgs e)
        {
            if (sender is DataGrid grid)
            {
                PersistColumns(grid);
            }
        }

        private static void OnPreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is not DataGrid grid) return;
            if (!IsWithinColumnHeader(e.OriginalSource as DependencyObject)) return;

            var key = GetGridKey(grid);
            if (string.IsNullOrWhiteSpace(key)) return;

            var menu = new ContextMenu();
            var titleItem = new MenuItem
            {
                Header = "Sütunları Özelleştir",
                IsEnabled = false,
                FontWeight = FontWeights.SemiBold
            };
            menu.Items.Add(titleItem);
            menu.Items.Add(new Separator());

            foreach (var col in grid.Columns)
            {
                var header = ResolveColumnKey(col);
                if (string.IsNullOrWhiteSpace(header)) continue;

                var item = new MenuItem
                {
                    Header = header,
                    IsCheckable = true,
                    IsChecked = col.Visibility == Visibility.Visible
                };
                item.Click += (_, _) =>
                {
                    int visibleCount = grid.Columns.Count(c => c.Visibility == Visibility.Visible);
                    if (!item.IsChecked && visibleCount <= 1)
                    {
                        item.IsChecked = true;
                        return;
                    }

                    col.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
                    PersistColumns(grid);
                };
                menu.Items.Add(item);
            }

            menu.Items.Add(new Separator());
            var resetItem = new MenuItem { Header = "Sütunları Varsayılana Sıfırla" };
            resetItem.Click += (_, _) =>
            {
                for (int i = 0; i < grid.Columns.Count; i++)
                {
                    grid.Columns[i].Visibility = Visibility.Visible;
                    grid.Columns[i].DisplayIndex = i;
                }
                UserLayoutPersistenceService.ResetGridColumns(key);
            };
            menu.Items.Add(resetItem);

            menu.PlacementTarget = grid;
            menu.IsOpen = true;
            e.Handled = true;
        }

        private static void PersistColumns(DataGrid grid)
        {
            var key = GetGridKey(grid);
            if (string.IsNullOrWhiteSpace(key)) return;

            try
            {
                var states = new List<GridColumnLayoutState>();
                foreach (var col in grid.Columns)
                {
                    var header = ResolveColumnKey(col);
                    if (string.IsNullOrWhiteSpace(header)) continue;

                    double? pixelWidth = col.ActualWidth > 0 && !col.Width.IsStar
                        ? Math.Round(col.ActualWidth, 1)
                        : null;

                    states.Add(new GridColumnLayoutState
                    {
                        Header = header,
                        DisplayIndex = col.DisplayIndex,
                        PixelWidth = pixelWidth,
                        IsVisible = col.Visibility == Visibility.Visible
                    });
                }

                UserLayoutPersistenceService.SetGridColumns(key, states);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "DataGrid sütun yerleşimi kaydedilemedi (GridKey={GridKey})", key);
            }
        }

        private static string? ResolveColumnKey(DataGridColumn col)
        {
            if (col.Header is string s && !string.IsNullOrWhiteSpace(s))
                return s.Trim();
            return null;
        }

        private static bool IsWithinColumnHeader(DependencyObject? source)
        {
            while (source is not null)
            {
                if (source is DataGridColumnHeader) return true;
                source = VisualTreeHelper.GetParent(source);
            }
            return false;
        }
    }
}
