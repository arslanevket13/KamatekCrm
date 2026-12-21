using System;

namespace KamatekCrm.Services
{
    public enum EarlyPaymentVerdict
    {
        InvalidInput,
        PayToday,
        WaitForTerm
    }

    public sealed record EarlyPaymentDiscountResult(
        bool IsValid,
        string ErrorMessage,
        int NetDays,
        decimal DiscountTL,
        decimal PayTodayTL,
        double SimpleAnnualizedRatePct,
        double EffectiveAnnualizedRatePct,
        decimal OpportunityCostTL,
        decimal NetAdvantagePayTodayTL,
        double BreakEvenAnnualRatePct,
        EarlyPaymentVerdict Verdict,
        string ExplanationLine,
        string AssumptionNote)
    {
        public static EarlyPaymentDiscountResult Invalid(string message) =>
            new(false, message, 0, 0m, 0m, 0d, 0d, 0m, 0m, 0d, EarlyPaymentVerdict.InvalidInput, message, AssumptionText);

        public const string AssumptionText = "Basit yıllık maliyet varsayımı (bileşik efektif oran ayrıca gösterilmiştir).";
    }

    /// <summary>
    /// Erken ödeme iskontosu vs. vade finansmanı kapalı-form hesaplayıcısı (saf statik motor).
    /// </summary>
    // @anchor: early-payment-discount-calculator-h1a
    public static class EarlyPaymentDiscountCalculator
    {
        public static EarlyPaymentDiscountResult Calculate(
            decimal invoiceAmount,
            decimal discountPercent,
            int fullTermDays,
            int discountWindowDays,
            decimal annualCostOfCapitalPercent)
        {
            if (invoiceAmount <= 0m)
                return EarlyPaymentDiscountResult.Invalid("Fatura tutarı sıfırdan büyük olmalıdır.");

            if (discountPercent <= 0m || discountPercent >= 100m)
                return EarlyPaymentDiscountResult.Invalid("İskonto oranı %0 ile %100 arasında olmalıdır.");

            if (fullTermDays <= 0)
                return EarlyPaymentDiscountResult.Invalid("Tam vade süresi sıfırdan büyük olmalıdır.");

            if (discountWindowDays < 0 || discountWindowDays >= fullTermDays)
                return EarlyPaymentDiscountResult.Invalid("İskonto penceresi 0 ile tam vade günü arasında olmalıdır.");

            if (annualCostOfCapitalPercent < 0m)
                return EarlyPaymentDiscountResult.Invalid("Yıllık sermaye maliyeti negatif olamaz.");

            int netDays = fullTermDays - discountWindowDays;
            decimal discountTL = Math.Round(invoiceAmount * (discountPercent / 100m), 2, MidpointRounding.AwayFromZero);
            decimal payTodayTL = invoiceAmount - discountTL;

            if (payTodayTL <= 0m || netDays <= 0)
                return EarlyPaymentDiscountResult.Invalid("Hesaplama parametreleri geçerli bir net süre veya tutar üretmedi.");

            double ratio = (double)(discountTL / payTodayTL);
            double periodsPerYear = 365.0 / netDays;

            double simpleAnnualizedPct = ratio * periodsPerYear * 100.0;
            double effectiveAnnualizedPct = ComputeSafeEffectiveAnnualRatePct(ratio, periodsPerYear);

            decimal opportunityCostTL = Math.Round(
                payTodayTL * (annualCostOfCapitalPercent / 100m) * (netDays / 365m),
                2,
                MidpointRounding.AwayFromZero);

            decimal netAdvantageTL = Math.Round(discountTL - opportunityCostTL, 2, MidpointRounding.AwayFromZero);
            bool payToday = netAdvantageTL > 0m;

            string explanation = payToday
                ? $"Bugün ödemek {netDays} gün için net +{netAdvantageTL:N2} ₺ avantaj sağlar (yıllık başabaş %{simpleAnnualizedPct:N1})."
                : $"Vadeyi beklemek daha kârlı; erken ödeme net {netAdvantageTL:N2} ₺ fark yaratır (yıllık başabaş %{simpleAnnualizedPct:N1}).";

            return new EarlyPaymentDiscountResult(
                IsValid: true,
                ErrorMessage: string.Empty,
                NetDays: netDays,
                DiscountTL: discountTL,
                PayTodayTL: payTodayTL,
                SimpleAnnualizedRatePct: Math.Round(simpleAnnualizedPct, 2),
                EffectiveAnnualizedRatePct: Math.Round(effectiveAnnualizedPct, 2),
                OpportunityCostTL: opportunityCostTL,
                NetAdvantagePayTodayTL: netAdvantageTL,
                BreakEvenAnnualRatePct: Math.Round(simpleAnnualizedPct, 2),
                Verdict: payToday ? EarlyPaymentVerdict.PayToday : EarlyPaymentVerdict.WaitForTerm,
                ExplanationLine: explanation,
                AssumptionNote: EarlyPaymentDiscountResult.AssumptionText);
        }

        private static double ComputeSafeEffectiveAnnualRatePct(double ratio, double periodsPerYear)
        {
            if (ratio <= 0d || periodsPerYear <= 0d) return 0d;

            // ln(1+r) * n > ~20 ise aşırı büyük / overflow riskini engelle
            double logTerm = Math.Log(1.0 + ratio) * periodsPerYear;
            if (double.IsNaN(logTerm) || double.IsInfinity(logTerm) || logTerm > 20.0)
            {
                return double.PositiveInfinity;
            }

            double effective = (Math.Exp(logTerm) - 1.0) * 100.0;
            return double.IsFinite(effective) ? effective : double.PositiveInfinity;
        }
    }
}
