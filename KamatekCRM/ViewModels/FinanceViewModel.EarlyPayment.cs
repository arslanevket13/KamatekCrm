using System;
using System.Collections.Generic;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// FinanceViewModel erken ödeme iskontosu optimizasyon kartı.
    /// Saf kapalı-form hesaplama (EarlyPaymentDiscountCalculator).
    /// </summary>
    // @anchor: finance-early-payment-h1b
    public partial class FinanceViewModel
    {
        private bool _isEarlyPaymentOpen;
        private decimal _earlyInvoiceAmount = 100000m;
        private decimal _earlyDiscountPercent = 3m;
        private int _earlyFullTermDays = 60;
        private int _earlyDiscountWindowDays = 10;
        private decimal _earlyAnnualCapitalCostPct = 35m;
        private EarlyPaymentDiscountResult _earlyPaymentResult =
            EarlyPaymentDiscountCalculator.Calculate(100000m, 3m, 60, 10, 35m);

        private ICommand? _toggleEarlyPaymentCommand;

        public ICommand ToggleEarlyPaymentCommand =>
            _toggleEarlyPaymentCommand ??= new RelayCommand(() => IsEarlyPaymentOpen = !IsEarlyPaymentOpen);

        public bool IsEarlyPaymentOpen
        {
            get => _isEarlyPaymentOpen;
            set => SetProperty(ref _isEarlyPaymentOpen, value);
        }

        public decimal EarlyInvoiceAmount
        {
            get => _earlyInvoiceAmount;
            set { if (SetProperty(ref _earlyInvoiceAmount, value)) RecalculateEarlyPayment(); }
        }

        public decimal EarlyDiscountPercent
        {
            get => _earlyDiscountPercent;
            set { if (SetProperty(ref _earlyDiscountPercent, value)) RecalculateEarlyPayment(); }
        }

        public int EarlyFullTermDays
        {
            get => _earlyFullTermDays;
            set { if (SetProperty(ref _earlyFullTermDays, value)) RecalculateEarlyPayment(); }
        }

        public int EarlyDiscountWindowDays
        {
            get => _earlyDiscountWindowDays;
            set { if (SetProperty(ref _earlyDiscountWindowDays, value)) RecalculateEarlyPayment(); }
        }

        public decimal EarlyAnnualCapitalCostPct
        {
            get => _earlyAnnualCapitalCostPct;
            set { if (SetProperty(ref _earlyAnnualCapitalCostPct, value)) RecalculateEarlyPayment(); }
        }

        public EarlyPaymentDiscountResult EarlyPaymentResult
        {
            get => _earlyPaymentResult;
            private set
            {
                if (SetProperty(ref _earlyPaymentResult, value))
                {
                    OnPropertyChanged(nameof(EarlyPaymentVerdictBadge));
                    OnPropertyChanged(nameof(EarlyPaymentIsPayToday));
                    OnPropertyChanged(nameof(EarlyPaymentRatesSummary));
                }
            }
        }

        public bool EarlyPaymentIsPayToday => EarlyPaymentResult.Verdict == EarlyPaymentVerdict.PayToday;

        public string EarlyPaymentVerdictBadge => EarlyPaymentResult.Verdict switch
        {
            EarlyPaymentVerdict.PayToday => $"Bugün Öde — Net +{EarlyPaymentResult.NetAdvantagePayTodayTL:N2} ₺",
            EarlyPaymentVerdict.WaitForTerm => $"Vadeyi Bekle ({EarlyPaymentResult.NetAdvantagePayTodayTL:N2} ₺)",
            _ => "Geçersiz Giriş"
        };

        public string EarlyPaymentRatesSummary => EarlyPaymentResult.IsValid
            ? $"Basit Yıllık: %{EarlyPaymentResult.SimpleAnnualizedRatePct:N1}  •  Bileşik Efektif: {(double.IsFinite(EarlyPaymentResult.EffectiveAnnualizedRatePct) ? $"%{EarlyPaymentResult.EffectiveAnnualizedRatePct:N1}" : "Çok Yüksek")}"
            : EarlyPaymentResult.ErrorMessage;

        private void RecalculateEarlyPayment()
        {
            EarlyPaymentResult = EarlyPaymentDiscountCalculator.Calculate(
                EarlyInvoiceAmount,
                EarlyDiscountPercent,
                EarlyFullTermDays,
                EarlyDiscountWindowDays,
                EarlyAnnualCapitalCostPct);
        }

        public IReadOnlyList<ExplainWhyFormulaStep> BuildEarlyPaymentExplainSteps()
        {
            var r = EarlyPaymentResult;
            return new List<ExplainWhyFormulaStep>
            {
                new("İskonto Tutarı", $"{EarlyInvoiceAmount:N2} × %{EarlyDiscountPercent:N2}", $"{r.DiscountTL:N2} ₺"),
                new("Bugün Ödenecek", $"{EarlyInvoiceAmount:N2} - {r.DiscountTL:N2}", $"{r.PayTodayTL:N2} ₺"),
                new("Fırsat Maliyeti", $"{r.PayTodayTL:N2} × %{EarlyAnnualCapitalCostPct:N1} × ({r.NetDays}/365)", $"{r.OpportunityCostTL:N2} ₺"),
                new("Net Avantaj", "İskonto Tutarı - Fırsat Maliyeti", $"{r.NetAdvantagePayTodayTL:N2} ₺")
            };
        }
    }
}
