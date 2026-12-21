using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using KamatekCrm.Settings;

namespace KamatekCrm.Services
{
    public enum CustomerDisplayMode
    {
        Idle,
        ActiveCart,
        PaymentQr,
        ThankYou
    }

    public sealed record CustomerDisplayLineItem(
        string ProductName,
        decimal Quantity,
        decimal UnitPrice,
        decimal LineDiscount,
        decimal LineTotal);

    public sealed record DisplayMonitorInfo(
        string DeviceName,
        int Left,
        int Top,
        int Width,
        int Height,
        bool IsPrimary);

    public sealed record CustomerDisplayState(
        CustomerDisplayMode Mode,
        IReadOnlyList<CustomerDisplayLineItem> Items,
        decimal Subtotal,
        decimal TotalDiscount,
        decimal GrandTotal,
        string PaymentQrSvg,
        string IbanDisplay,
        string BankName,
        string CompanyName,
        string MessageLine,
        DateTime UpdatedAtUtc)
    {
        public static CustomerDisplayState CreateIdle(string companyName, string bankName = "", string ibanDisplay = "", string message = "Hoş Geldiniz") =>
            new(
                CustomerDisplayMode.Idle,
                Array.Empty<CustomerDisplayLineItem>(),
                0m,
                0m,
                0m,
                string.Empty,
                ibanDisplay,
                bankName,
                companyName,
                message,
                DateTime.UtcNow);
    }

    public interface ICustomerDisplayService : IDisposable
    {
        CustomerDisplayState CurrentState { get; }
        event EventHandler<CustomerDisplayState>? StateChanged;

        IReadOnlyList<DisplayMonitorInfo> GetMonitors();
        DisplayMonitorInfo? GetPreferredTargetMonitor();

        void UpdateCart(IReadOnlyList<CustomerDisplayLineItem> items, decimal subtotal, decimal totalDiscount, decimal grandTotal);
        void ShowPaymentQr(decimal amountTry, string? customMessage = null);
        void ShowThankYou(decimal paidTotal, string? message = null);
        void ResetToIdle(string? message = null);
        void Close();
    }

    /// <summary>
    /// İkinci monitör / müşteri ekranı durum köprüsü.
    /// Monitör tespiti ekstra NuGet olmadan hafif Win32 EnumDisplayMonitors P/Invoke ile yapılır.
    /// Ödeme QR'ı yalnızca CompanyBrandProfile.IbanTry gerçek bir TR IBAN içeriyorsa üretilir.
    /// </summary>
    // @anchor: customer-display-bridge-h1a
    public sealed class CustomerDisplayService : ICustomerDisplayService
    {
        private const int QrMaxUtf8Bytes = 62; // QrCodeSvgRenderer Sürüm 4 (EC-M) sınırı
        private const uint MonitorInfoPrimaryFlag = 0x00000001;
        private static readonly Regex TurkishIbanRegex = new(@"^TR\d{24}$", RegexOptions.Compiled);

        private readonly object _gate = new();
        private CustomerDisplayState _currentState;
        private bool _disposed;

        public CustomerDisplayState CurrentState
        {
            get
            {
                lock (_gate) return _currentState;
            }
        }

        public event EventHandler<CustomerDisplayState>? StateChanged;

        public CustomerDisplayService()
        {
            var brand = SafeGetBrandProfile();
            _currentState = CustomerDisplayState.CreateIdle(
                brand.CompanyName,
                brand.BankName,
                NormalizeIbanForDisplay(brand.IbanTry));
        }

        public IReadOnlyList<DisplayMonitorInfo> GetMonitors()
        {
            var result = new List<DisplayMonitorInfo>();
            try
            {
                EnumDisplayMonitors(
                    IntPtr.Zero,
                    IntPtr.Zero,
                    (IntPtr hMonitor, IntPtr hdcMonitor, ref NativeRect lprcMonitor, IntPtr dwData) =>
                    {
                        var info = new NativeMonitorInfoEx
                        {
                            cbSize = Marshal.SizeOf<NativeMonitorInfoEx>()
                        };

                        if (GetMonitorInfo(hMonitor, ref info))
                        {
                            var bounds = info.rcMonitor;
                            result.Add(new DisplayMonitorInfo(
                                string.IsNullOrWhiteSpace(info.szDevice) ? $"DISPLAY{result.Count + 1}" : info.szDevice,
                                bounds.Left,
                                bounds.Top,
                                Math.Max(0, bounds.Right - bounds.Left),
                                Math.Max(0, bounds.Bottom - bounds.Top),
                                (info.dwFlags & MonitorInfoPrimaryFlag) != 0));
                        }

                        return true;
                    },
                    IntPtr.Zero);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CustomerDisplayService] Monitör listesi alınamadı: {ex.Message}");
            }

            return result;
        }

        public DisplayMonitorInfo? GetPreferredTargetMonitor()
        {
            var monitors = GetMonitors();
            if (monitors.Count == 0) return null;

            foreach (var monitor in monitors)
            {
                if (!monitor.IsPrimary) return monitor;
            }

            return monitors[0];
        }

        public void UpdateCart(IReadOnlyList<CustomerDisplayLineItem> items, decimal subtotal, decimal totalDiscount, decimal grandTotal)
        {
            var brand = SafeGetBrandProfile();
            var safeItems = items ?? Array.Empty<CustomerDisplayLineItem>();
            var mode = safeItems.Count > 0 ? CustomerDisplayMode.ActiveCart : CustomerDisplayMode.Idle;
            var message = mode == CustomerDisplayMode.Idle
                ? "Hoş Geldiniz"
                : $"{safeItems.Count} kalem ürün";

            Publish(new CustomerDisplayState(
                mode,
                safeItems,
                Math.Max(0m, subtotal),
                Math.Max(0m, totalDiscount),
                Math.Max(0m, grandTotal),
                string.Empty,
                NormalizeIbanForDisplay(brand.IbanTry),
                brand.BankName ?? string.Empty,
                brand.CompanyName ?? string.Empty,
                message,
                DateTime.UtcNow));
        }

        public void ShowPaymentQr(decimal amountTry, string? customMessage = null)
        {
            var brand = SafeGetBrandProfile();
            var cleanIban = NormalizeIbanCompact(brand.IbanTry);
            var previous = CurrentState;

            string qrSvg = string.Empty;
            string ibanDisplay = NormalizeIbanForDisplay(cleanIban);
            string message;

            if (string.IsNullOrEmpty(cleanIban) || !TurkishIbanRegex.IsMatch(cleanIban))
            {
                message = "IBAN Ayarlarda Tanımlı Değil";
                ibanDisplay = string.Empty;
            }
            else
            {
                var payload = BuildFastQrPayload(cleanIban, Math.Max(0m, amountTry));
                if (Encoding.UTF8.GetByteCount(payload) <= QrMaxUtf8Bytes)
                {
                    qrSvg = QrCodeSvgRenderer.RenderSvg(payload, 240);
                    message = string.IsNullOrWhiteSpace(customMessage)
                        ? "Mobil bankacılık ile QR okutarak FAST / Havale ödeyebilirsiniz."
                        : customMessage.Trim();
                }
                else
                {
                    message = "Ödeme QR verisi boyut sınırını aştı; lütfen IBAN ile ödeme alınız.";
                }
            }

            Publish(new CustomerDisplayState(
                CustomerDisplayMode.PaymentQr,
                previous.Items,
                previous.Subtotal,
                previous.TotalDiscount,
                Math.Max(0m, amountTry),
                qrSvg,
                ibanDisplay,
                brand.BankName ?? string.Empty,
                brand.CompanyName ?? string.Empty,
                message,
                DateTime.UtcNow));
        }

        public void ShowThankYou(decimal paidTotal, string? message = null)
        {
            var brand = SafeGetBrandProfile();
            Publish(new CustomerDisplayState(
                CustomerDisplayMode.ThankYou,
                Array.Empty<CustomerDisplayLineItem>(),
                0m,
                0m,
                Math.Max(0m, paidTotal),
                string.Empty,
                NormalizeIbanForDisplay(brand.IbanTry),
                brand.BankName ?? string.Empty,
                brand.CompanyName ?? string.Empty,
                string.IsNullOrWhiteSpace(message) ? "Teşekkür ederiz, yine bekleriz!" : message.Trim(),
                DateTime.UtcNow));
        }

        public void ResetToIdle(string? message = null)
        {
            var brand = SafeGetBrandProfile();
            Publish(CustomerDisplayState.CreateIdle(
                brand.CompanyName ?? string.Empty,
                brand.BankName ?? string.Empty,
                NormalizeIbanForDisplay(brand.IbanTry),
                string.IsNullOrWhiteSpace(message) ? "Hoş Geldiniz" : message.Trim()));
        }

        public void Close()
        {
            ResetToIdle();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            StateChanged = null;
        }

        private void Publish(CustomerDisplayState state)
        {
            lock (_gate)
            {
                _currentState = state;
            }

            StateChanged?.Invoke(this, state);
        }

        internal static string BuildFastQrPayload(string compactTurkishIban, decimal amountTry)
        {
            var amountText = amountTry.ToString("0.00", CultureInfo.InvariantCulture);
            return $"{compactTurkishIban}|{amountText}TRY";
        }

        private static string NormalizeIbanCompact(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            var sb = new StringBuilder(raw.Length);
            foreach (var ch in raw)
            {
                if (char.IsLetterOrDigit(ch))
                    sb.Append(char.ToUpperInvariant(ch));
            }
            return sb.ToString();
        }

        private static string NormalizeIbanForDisplay(string? raw)
        {
            var compact = NormalizeIbanCompact(raw);
            if (!TurkishIbanRegex.IsMatch(compact)) return string.Empty;

            var sb = new StringBuilder(compact.Length + 8);
            for (int i = 0; i < compact.Length; i++)
            {
                if (i > 0 && i % 4 == 0) sb.Append(' ');
                sb.Append(compact[i]);
            }
            return sb.ToString();
        }

        private static KamatekCrm.Shared.Models.CompanyBrandProfile SafeGetBrandProfile()
        {
            try
            {
                return AppSettings.GetBrandProfile() ?? KamatekCrm.Shared.Models.CompanyBrandProfile.CreateDefaultKamatek();
            }
            catch
            {
                return KamatekCrm.Shared.Models.CompanyBrandProfile.CreateDefaultKamatek();
            }
        }

        #region Win32 Monitor Detection

        private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeRect lprcMonitor, IntPtr dwData);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref NativeMonitorInfoEx lpmi);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct NativeMonitorInfoEx
        {
            public int cbSize;
            public NativeRect rcMonitor;
            public NativeRect rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szDevice;
        }

        #endregion
    }
}
