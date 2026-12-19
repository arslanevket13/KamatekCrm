using System;
using System.Collections.Generic;

namespace KamatekCrm.Shared.Helpers
{
    /// <summary>
    /// Türkiye mesai takvimi (UTC+3, Pazartesi–Cumartesi 09:00–18:00) üzerinden çalışma süresi
    /// ekleme yardımcıları. Pazar günleri, sabit resmi tatiller ve Diyanet 2026–2030 dini bayram
    /// günleri tam gün tatildir; arife günlerinde mesai 13:00'te biter.
    /// </summary>
    public static class WorkingHoursHelper
    {
        public static readonly TimeSpan TurkeyUtcOffset = TimeSpan.FromHours(3);
        private static readonly TimeSpan WorkStart = TimeSpan.FromHours(9);
        private static readonly TimeSpan WorkEnd = TimeSpan.FromHours(18);
        private static readonly TimeSpan HalfDayEnd = TimeSpan.FromHours(13);

        private static readonly HashSet<(int Month, int Day)> FixedHolidays = new()
        {
            (1, 1),   // Yılbaşı
            (4, 23),  // Ulusal Egemenlik ve Çocuk Bayramı
            (5, 1),   // İşçi ve Emek Bayramı
            (5, 19),  // Atatürk'ü Anma, Gençlik ve Spor Bayramı
            (7, 15),  // Demokrasi ve Millî Birlik Günü
            (8, 30),  // Zafer Bayramı
            (10, 29)  // Cumhuriyet Bayramı
        };

        // Diyanet İşleri Başkanlığı 2026–2030 dini günler takvimi (tam gün tatiller).
        // Tablo dışındaki yıllarda dini bayramlar tatil olarak işaretlenmez.
        private static readonly HashSet<(int Year, int Month, int Day)> ReligiousHolidays = new()
        {
            // 2026: Ramazan Bayramı 20–22 Mart, Kurban Bayramı 27–30 Mayıs
            (2026, 3, 20), (2026, 3, 21), (2026, 3, 22),
            (2026, 5, 27), (2026, 5, 28), (2026, 5, 29), (2026, 5, 30),
            // 2027: Ramazan Bayramı 9–11 Mart, Kurban Bayramı 16–19 Mayıs
            (2027, 3, 9), (2027, 3, 10), (2027, 3, 11),
            (2027, 5, 16), (2027, 5, 17), (2027, 5, 18), (2027, 5, 19),
            // 2028: Ramazan Bayramı 26–28 Şubat, Kurban Bayramı 5–8 Mayıs
            (2028, 2, 26), (2028, 2, 27), (2028, 2, 28),
            (2028, 5, 5), (2028, 5, 6), (2028, 5, 7), (2028, 5, 8),
            // 2029: Ramazan Bayramı 14–16 Şubat, Kurban Bayramı 24–27 Nisan
            (2029, 2, 14), (2029, 2, 15), (2029, 2, 16),
            (2029, 4, 24), (2029, 4, 25), (2029, 4, 26), (2029, 4, 27),
            // 2030: Ramazan Bayramı 4–6 Şubat, Kurban Bayramı 13–16 Nisan
            (2030, 2, 4), (2030, 2, 5), (2030, 2, 6),
            (2030, 4, 13), (2030, 4, 14), (2030, 4, 15), (2030, 4, 16)
        };

        // Arefe günleri: 13:00'ten itibaren yarım gün tatil.
        private static readonly HashSet<(int Year, int Month, int Day)> HalfDayHolidays = new()
        {
            (2026, 3, 19), (2026, 5, 26),
            (2027, 3, 8), (2027, 5, 15),
            (2028, 2, 25), (2028, 5, 4),
            (2029, 2, 13), (2029, 4, 23),
            (2030, 2, 3), (2030, 4, 12)
        };

        public static DateTime? NormalizeToUtc(DateTime? value) => value.HasValue ? NormalizeToUtc(value.Value) : null;

        public static DateTime NormalizeToUtc(DateTime value) => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime()
        };

        public static bool IsNonWorkingDay(DateTime localDate) =>
            localDate.DayOfWeek == DayOfWeek.Sunday ||
            FixedHolidays.Contains((localDate.Month, localDate.Day)) ||
            ReligiousHolidays.Contains((localDate.Year, localDate.Month, localDate.Day));

        /// <summary>
        /// Verilen UTC başlangıç anından itibaren çalışma saatlerine düşen süreyi ekleyip UTC döndürür.
        /// Mesai dışı başlangıçlarda sayaç bir sonraki iş günü 09:00'dan başlar; arife günlerinde 13:00'te durur.
        /// </summary>
        public static DateTime AddWorkingTime(DateTime startUtc, TimeSpan duration)
        {
            var normalizedUtc = NormalizeToUtc(startUtc);
            if (duration <= TimeSpan.Zero)
                return normalizedUtc;

            var currentLocal = DateTime.SpecifyKind(normalizedUtc.Add(TurkeyUtcOffset), DateTimeKind.Unspecified);
            var remaining = duration;

            // Güvenlik sınırı: yıllık ~200 iş günü; 5 yıl (yaklaşık 1300 iş günü) fazlasıyla yeterli.
            int guard = 0;
            while (remaining > TimeSpan.Zero && guard++ < 5000)
            {
                if (IsNonWorkingDay(currentLocal.Date))
                {
                    currentLocal = currentLocal.Date.AddDays(1).Add(WorkStart);
                    continue;
                }

                var workStartLocal = currentLocal.Date.Add(WorkStart);
                var workEndLocal = currentLocal.Date.Add(GetWorkEnd(currentLocal));

                if (currentLocal < workStartLocal)
                    currentLocal = workStartLocal;
                else if (currentLocal >= workEndLocal)
                {
                    currentLocal = currentLocal.Date.AddDays(1).Add(WorkStart);
                    continue;
                }

                var availableToday = workEndLocal - currentLocal;
                if (remaining <= availableToday)
                {
                    currentLocal = currentLocal.Add(remaining);
                    remaining = TimeSpan.Zero;
                }
                else
                {
                    remaining -= availableToday;
                    currentLocal = currentLocal.Date.AddDays(1).Add(WorkStart);
                }
            }

            return DateTime.SpecifyKind(currentLocal.Subtract(TurkeyUtcOffset), DateTimeKind.Utc);
        }

        /// <summary>
        /// İki UTC anı arasındaki çalışma saatini döndürür (mesai dışı ve tatilleri saymaz).
        /// </summary>
        public static TimeSpan GetWorkingTimeBetween(DateTime fromUtc, DateTime toUtc)
        {
            var from = NormalizeToUtc(fromUtc);
            var to = NormalizeToUtc(toUtc);
            if (to <= from) return TimeSpan.Zero;

            var cursor = DateTime.SpecifyKind(from.Add(TurkeyUtcOffset), DateTimeKind.Unspecified);
            var endLocal = DateTime.SpecifyKind(to.Add(TurkeyUtcOffset), DateTimeKind.Unspecified);
            var total = TimeSpan.Zero;

            int guard = 0;
            while (cursor < endLocal && guard++ < 5000)
            {
                if (IsNonWorkingDay(cursor.Date))
                {
                    cursor = cursor.Date.AddDays(1).Add(WorkStart);
                    continue;
                }

                var workStartLocal = cursor.Date.Add(WorkStart);
                var workEndLocal = cursor.Date.Add(GetWorkEnd(cursor));

                if (cursor >= workEndLocal)
                {
                    cursor = cursor.Date.AddDays(1).Add(WorkStart);
                    continue;
                }

                var segmentStart = cursor < workStartLocal ? workStartLocal : cursor;
                var segmentEnd = endLocal < workEndLocal ? endLocal : workEndLocal;
                if (segmentEnd > segmentStart)
                    total += segmentEnd - segmentStart;

                cursor = cursor.Date.AddDays(1).Add(WorkStart);
            }

            return total;
        }

        /// <summary>
        /// Yönlü çalışma süresi farkı: hedef başlangıçtan önceyse negatif döner (gecikme hesabı için).
        /// </summary>
        public static TimeSpan GetSignedWorkingTimeBetween(DateTime fromUtc, DateTime toUtc)
        {
            var from = NormalizeToUtc(fromUtc);
            var to = NormalizeToUtc(toUtc);
            if (from == to) return TimeSpan.Zero;
            return to > from
                ? GetWorkingTimeBetween(from, to)
                : -GetWorkingTimeBetween(to, from);
        }

        private static TimeSpan GetWorkEnd(DateTime localDate) =>
            HalfDayHolidays.Contains((localDate.Year, localDate.Month, localDate.Day))
                ? HalfDayEnd
                : WorkEnd;
    }
}
