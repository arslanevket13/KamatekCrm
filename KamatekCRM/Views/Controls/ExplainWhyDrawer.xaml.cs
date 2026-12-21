using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KamatekCrm.Services;

namespace KamatekCrm.Views.Controls
{
    /// <summary>
    /// Yeniden kullanılabilir Açıkla-Neden çekmecesi (ActivityLogs + Formül Adımları + ViewCosts maskesi).
    /// </summary>
    // @anchor: explain-why-drawer-h1b
    public partial class ExplainWhyDrawer : UserControl
    {
        public event EventHandler? CloseRequested;

        public ExplainWhyDrawer()
        {
            InitializeComponent();
        }

        public async Task LoadAsync(
            IExplainWhyService service,
            string title,
            string entityName,
            string entityId,
            IReadOnlyList<ExplainWhyFormulaStep>? formulaSteps = null)
        {
            TitleText.Text = string.IsNullOrWhiteSpace(title)
                ? "Nasıl Hesaplandı / Kim Değiştirdi?"
                : title;

            try
            {
                var result = await service.ExplainAsync(entityName, entityId, formulaSteps);
                MaskNoticeBorder.Visibility = result.CostsMasked ? Visibility.Visible : Visibility.Collapsed;
                FormulaItems.ItemsSource = result.FormulaSteps;
                FormulaSection.Visibility = result.FormulaSteps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                HistoryGrid.ItemsSource = result.ChangeHistory;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ExplainWhyDrawer] Yükleme hatası: {ex.Message}");
                HistoryGrid.ItemsSource = Array.Empty<ExplainWhyChangeRow>();
            }
        }

        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
