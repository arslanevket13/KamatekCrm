using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using KamatekCrm.Services;

namespace KamatekCrm.Helpers
{
    /// <summary>
    /// Bir <see cref="GridSplitter"/> üzerindeki ekli <c>LayoutKey</c> özelliği ile,
    /// kullanıcının sürüklediği sütun genişliklerini oturumlar arasında korur.
    /// </summary>
    public static class PersistentGridSplitterBehavior
    {
        public static readonly DependencyProperty LayoutKeyProperty = DependencyProperty.RegisterAttached(
            "LayoutKey",
            typeof(string),
            typeof(PersistentGridSplitterBehavior),
            new PropertyMetadata(null, OnLayoutKeyChanged));

        public static string? GetLayoutKey(DependencyObject element)
        {
            return element?.GetValue(LayoutKeyProperty) as string;
        }

        public static void SetLayoutKey(DependencyObject element, string? value)
        {
            element?.SetValue(LayoutKeyProperty, value);
        }

        private static void OnLayoutKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not GridSplitter splitter) return;

            splitter.Loaded -= OnSplitterLoaded;
            splitter.DragCompleted -= OnSplitterDragCompleted;

            if (e.NewValue is string key && !string.IsNullOrWhiteSpace(key))
            {
                splitter.Loaded += OnSplitterLoaded;
                splitter.DragCompleted += OnSplitterDragCompleted;
            }
        }

        private static void OnSplitterLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not GridSplitter splitter) return;
            RestoreWidths(splitter);
        }

        private static void OnSplitterDragCompleted(object sender, DragCompletedEventArgs e)
        {
            if (sender is not GridSplitter splitter) return;
            PersistWidths(splitter, e);
        }

        private static void RestoreWidths(GridSplitter splitter)
        {
            try
            {
                var layoutKey = GetLayoutKey(splitter);
                if (string.IsNullOrWhiteSpace(layoutKey)) return;

                var grid = FindParentGrid(splitter);
                if (grid is null) return;

                var saved = UserLayoutPersistenceService.GetSplitterWidths(layoutKey!);
                if (saved is null || saved.Length == 0) return;

                var columns = GetTargetColumns(grid);
                if (saved.Length != columns.Count) return;

                // Geçersiz değer varsa yerleşime hiç dokunma (kısmi bozulma olmasın).
                for (var i = 0; i < saved.Length; i++)
                {
                    if (double.IsNaN(saved[i]) || double.IsInfinity(saved[i]) || saved[i] <= 0) return;
                }

                for (var i = 0; i < columns.Count; i++)
                {
                    var column = columns[i];

                    // Sağdaki son detay sütunu pencere yeniden boyutlandırmada esnek kalır (1*)
                    if (i == columns.Count - 1)
                    {
                        column.Width = new GridLength(1, GridUnitType.Star);
                        continue;
                    }

                    var width = saved[i];

                    if (column.MinWidth > 0 && width < column.MinWidth) width = column.MinWidth;
                    if (!double.IsNaN(column.MaxWidth) && !double.IsInfinity(column.MaxWidth) && width > column.MaxWidth)
                    {
                        width = column.MaxWidth;
                    }

                    column.Width = new GridLength(width, GridUnitType.Pixel);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Kaydedilmiş sütun genişlikleri geri yüklenemedi.");
            }
        }

        private static void PersistWidths(GridSplitter splitter, DragCompletedEventArgs? e)
        {
            if (e is not null && e.Canceled) return;

            try
            {
                var layoutKey = GetLayoutKey(splitter);
                if (string.IsNullOrWhiteSpace(layoutKey)) return;

                var grid = FindParentGrid(splitter);
                if (grid is null) return;

                var columns = GetTargetColumns(grid);
                if (columns.Count == 0) return;

                var widths = new double[columns.Count];
                for (var i = 0; i < columns.Count; i++)
                {
                    var actual = columns[i].ActualWidth;
                    if (double.IsNaN(actual) || double.IsInfinity(actual) || actual <= 0) return;
                    widths[i] = actual;
                }

                UserLayoutPersistenceService.SetSplitterWidths(layoutKey!, widths);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Sütun genişlikleri kaydedilemedi.");
            }
        }

        private static Grid? FindParentGrid(DependencyObject? element)
        {
            while (element is not null)
            {
                if (element is Grid grid) return grid;
                element = element is FrameworkElement fe ? fe.Parent : null;
            }

            return null;
        }

        /// <summary>
        /// Alt öğelerinde <see cref="GridSplitter"/> barındıran sütunlar hariç tüm sütunları döndürür.
        /// </summary>
        private static List<ColumnDefinition> GetTargetColumns(Grid grid)
        {
            var splitterColumns = new HashSet<int>();

            foreach (UIElement child in grid.Children)
            {
                if (child is not GridSplitter) continue;
                if (Grid.GetColumnSpan(child) != 1) continue;
                splitterColumns.Add(Grid.GetColumn(child));
            }

            var columns = new List<ColumnDefinition>();
            for (var i = 0; i < grid.ColumnDefinitions.Count; i++)
            {
                if (splitterColumns.Contains(i)) continue;
                columns.Add(grid.ColumnDefinitions[i]);
            }

            return columns;
        }
    }
}
