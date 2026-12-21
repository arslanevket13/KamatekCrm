using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using KamatekCrm.Services;

namespace KamatekCrm.Views
{
    /// <summary>
    /// İkinci monitör / müşteri ekranı (non-modal Window.Show(), 0 ShowDialog).
    /// </summary>
    // @anchor: customer-display-window-h1b
    public partial class CustomerDisplayWindow : Window
    {
        private readonly ICustomerDisplayService _displayService;
        private static readonly CultureInfo TrCulture = CultureInfo.GetCultureInfo("tr-TR");

        public CustomerDisplayWindow(ICustomerDisplayService displayService)
        {
            InitializeComponent();
            _displayService = displayService;

            PositionOnPreferredMonitor();
            ApplyState(_displayService.CurrentState);

            _displayService.StateChanged += OnDisplayStateChanged;
            Closed += OnWindowClosed;
        }

        private void PositionOnPreferredMonitor()
        {
            var target = _displayService.GetPreferredTargetMonitor();
            if (target == null) return;

            if (!target.IsPrimary)
            {
                Left = target.Left;
                Top = target.Top;
                Width = target.Width;
                Height = target.Height;
                WindowState = WindowState.Maximized;
            }
            else
            {
                // Tek monitör: güvenli önizleme penceresi
                Width = Math.Min(1024, Math.Max(760, target.Width - 120));
                Height = Math.Min(640, Math.Max(500, target.Height - 120));
                Left = target.Left + (target.Width - Width) / 2.0;
                Top = target.Top + (target.Height - Height) / 2.0;
            }
        }

        private void OnDisplayStateChanged(object? sender, CustomerDisplayState state)
        {
            if (Dispatcher.CheckAccess())
            {
                ApplyState(state);
            }
            else
            {
                Dispatcher.BeginInvoke(() => ApplyState(state));
            }
        }

        private void ApplyState(CustomerDisplayState state)
        {
            CompanyNameText.Text = string.IsNullOrWhiteSpace(state.CompanyName) ? "KAMATEK" : state.CompanyName;
            MessageLineText.Text = state.MessageLine;
            UpdatedAtText.Text = $"Güncelleme: {state.UpdatedAtUtc.ToLocalTime():HH:mm:ss}";
            FooterBankText.Text = string.IsNullOrWhiteSpace(state.IbanDisplay)
                ? string.Empty
                : $"{state.BankName}  •  {state.IbanDisplay}";

            IdlePanel.Visibility = state.Mode == CustomerDisplayMode.Idle ? Visibility.Visible : Visibility.Collapsed;
            CartPanel.Visibility = state.Mode == CustomerDisplayMode.ActiveCart ? Visibility.Visible : Visibility.Collapsed;
            QrPanel.Visibility = state.Mode == CustomerDisplayMode.PaymentQr ? Visibility.Visible : Visibility.Collapsed;
            ThankYouPanel.Visibility = state.Mode == CustomerDisplayMode.ThankYou ? Visibility.Visible : Visibility.Collapsed;

            ModeBadgeText.Text = state.Mode switch
            {
                CustomerDisplayMode.ActiveCart => "SEPET AKTİF",
                CustomerDisplayMode.PaymentQr => "QR ÖDEME",
                CustomerDisplayMode.ThankYou => "TAMAMLANDI",
                _ => "HAZIR"
            };

            if (state.Mode == CustomerDisplayMode.ActiveCart)
            {
                CartGrid.ItemsSource = state.Items;
                SubtotalText.Text = FormatTry(state.Subtotal);
                DiscountText.Text = state.TotalDiscount > 0m ? $"-{FormatTry(state.TotalDiscount)}" : FormatTry(0m);
                GrandTotalText.Text = FormatTry(state.GrandTotal);
            }
            else if (state.Mode == CustomerDisplayMode.PaymentQr)
            {
                QrAmountText.Text = FormatTry(state.GrandTotal);
                BankNameText.Text = state.BankName;
                IbanDisplayText.Text = state.IbanDisplay;
                QrHintText.Text = state.MessageLine;

                if (!string.IsNullOrWhiteSpace(state.PaymentQrSvg) && !string.IsNullOrWhiteSpace(state.IbanDisplay))
                {
                    var compactIban = state.IbanDisplay.Replace(" ", string.Empty, StringComparison.Ordinal);
                    var payload = CustomerDisplayService.BuildFastQrPayload(compactIban, state.GrandTotal);
                    QrCodeImage.Source = RenderQrDrawingImage(payload);
                    QrCodeImage.Visibility = Visibility.Visible;
                    QrMissingText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    QrCodeImage.Source = null;
                    QrCodeImage.Visibility = Visibility.Collapsed;
                    QrMissingText.Text = string.IsNullOrWhiteSpace(state.MessageLine)
                        ? "IBAN Ayarlarda Tanımlı Değil"
                        : state.MessageLine;
                    QrMissingText.Visibility = Visibility.Visible;
                }
            }
            else if (state.Mode == CustomerDisplayMode.ThankYou)
            {
                ThankYouAmountText.Text = FormatTry(state.GrandTotal);
                ThankYouMessageText.Text = state.MessageLine;
            }
        }

        private static DrawingImage RenderQrDrawingImage(string payload)
        {
            var matrix = QrCodeSvgRenderer.EncodeMatrix(payload);
            int n = matrix.GetLength(0);
            const int quiet = 2;
            int total = n + quiet * 2;

            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(
                Brushes.White,
                null,
                new RectangleGeometry(new Rect(0, 0, total, total))));

            var blackModules = new GeometryGroup();
            for (int r = 0; r < n; r++)
            {
                for (int c = 0; c < n; c++)
                {
                    if (matrix[r, c])
                    {
                        blackModules.Children.Add(new RectangleGeometry(new Rect(c + quiet, r + quiet, 1, 1)));
                    }
                }
            }

            group.Children.Add(new GeometryDrawing(Brushes.Black, null, blackModules));
            var image = new DrawingImage(group);
            image.Freeze();
            return image;
        }

        private static string FormatTry(decimal amount) => $"{amount.ToString("N2", TrCulture)} ₺";

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _displayService.StateChanged -= OnDisplayStateChanged;
        }
    }
}
