using System.Windows.Controls;

namespace KamatekCrm.Views
{
    public partial class QuoteListView : UserControl
    {
        public QuoteListView()
        {
            InitializeComponent();
        }

        private void PopOutButton_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            Services.WorkstationWindowRegistry.PopOutModule(
                "Quotes",
                "Proje & Fiyat Teklifi",
                () => new QuoteListView { DataContext = DataContext });
        }
    }
}
