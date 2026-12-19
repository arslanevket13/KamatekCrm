using System;
using FluentAssertions;
using KamatekCrm.Shared.Helpers;
using Xunit;

namespace KamatekCrm.Tests.Services
{
    public class WorkingHoursHelperTests
    {
        [Fact]
        public void AddWorkingTime_AfterWorkHoursOnSaturday_ShouldStartOnMondayMorning()
        {
            // 24 Ekim 2026 Cumartesi 16:00 UTC = 19:00 yerel (mesai 18:00'de bitti).
            var startUtc = new DateTime(2026, 10, 24, 16, 0, 0, DateTimeKind.Utc);

            var deadline = WorkingHoursHelper.AddWorkingTime(startUtc, TimeSpan.FromHours(4));

            deadline.Kind.Should().Be(DateTimeKind.Utc);
            deadline.DayOfWeek.Should().Be(DayOfWeek.Monday);
            deadline.Hour.Should().Be(10, "Pazartesi 09:00 yerel + 4 saat = 13:00 yerel = 10:00 UTC.");
            deadline.Minute.Should().Be(0);
        }

        [Fact]
        public void AddWorkingTime_FridayAfternoon_ShouldCarryRemainderToSaturdayMorning()
        {
            // 2026-10-23 Cuma 14:00 UTC = 17:00 yerel; 2 saatlik SLA'nın 1 saati Cuma, kalan 1 saati Cumartesi.
            var startUtc = new DateTime(2026, 10, 23, 14, 0, 0, DateTimeKind.Utc);

            var deadline = WorkingHoursHelper.AddWorkingTime(startUtc, TimeSpan.FromHours(2));

            deadline.DayOfWeek.Should().Be(DayOfWeek.Saturday);
            deadline.Hour.Should().Be(7, "Cumartesi 09:00 yerel + 1 saat = 10:00 yerel = 07:00 UTC.");
            deadline.Minute.Should().Be(0);
        }

        [Fact]
        public void AddWorkingTime_ShouldSkipFixedPublicHoliday()
        {
            // 28 Ekim 2026 Çarşamba 15:00 UTC = 18:00 yerel (mesai bitişi); 29 Ekim Cumhuriyet Bayramı tatil.
            var startUtc = new DateTime(2026, 10, 28, 15, 0, 0, DateTimeKind.Utc);

            var deadline = WorkingHoursHelper.AddWorkingTime(startUtc, TimeSpan.FromHours(2));

            deadline.DayOfWeek.Should().Be(DayOfWeek.Friday);
            deadline.Hour.Should().Be(8, "Cuma 09:00 yerel + 2 saat = 11:00 yerel = 08:00 UTC.");
            deadline.Minute.Should().Be(0);
        }

        [Fact]
        public void AddWorkingTime_ZeroOrNegativeDuration_ShouldReturnNormalizedStart()
        {
            var startUtc = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

            WorkingHoursHelper.AddWorkingTime(startUtc, TimeSpan.Zero).Should().Be(startUtc);
            WorkingHoursHelper.AddWorkingTime(startUtc, TimeSpan.FromHours(-1)).Should().Be(startUtc);
        }

        [Fact]
        public void GetWorkingTimeBetween_ShouldExcludeWeekendAndFixedHoliday()
        {
            // 28 Ekim Çarşamba 09:00 yerel (06:00 UTC) -> 30 Ekim Cuma 18:00 yerel (15:00 UTC).
            var fromUtc = new DateTime(2026, 10, 28, 6, 0, 0, DateTimeKind.Utc);
            var toUtc = new DateTime(2026, 10, 30, 15, 0, 0, DateTimeKind.Utc);

            var working = WorkingHoursHelper.GetWorkingTimeBetween(fromUtc, toUtc);

            working.Should().Be(TimeSpan.FromHours(18), "Çarşamba 9 saat + Cuma 9 saat; 29 Ekim tatil.");
        }

        [Fact]
        public void GetWorkingTimeBetween_EndBeforeStart_ShouldReturnZero()
        {
            var fromUtc = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
            var toUtc = fromUtc.AddHours(-3);

            WorkingHoursHelper.GetWorkingTimeBetween(fromUtc, toUtc).Should().Be(TimeSpan.Zero);
        }

        [Fact]
        public void AddWorkingTime_ShouldRespectHalfDayArefe_AndSkipReligiousHoliday()
        {
            // 8 Mart 2027 Ramazan Bayramı arefesi (Pazartesi): 09:00 yerel = 06:00 UTC.
            var arefeStart = new DateTime(2027, 3, 8, 6, 0, 0, DateTimeKind.Utc);
            WorkingHoursHelper.AddWorkingTime(arefeStart, TimeSpan.FromHours(2))
                .Should().Be(new DateTime(2027, 3, 8, 8, 0, 0, DateTimeKind.Utc));

            // 12:00 yerel başlangıçta 1 saat kalır; 9-11 Mart Ramazan Bayramı atlanır,
            // kalan 1 saat 12 Mart Cuma 09:00 yerel'den devam eder -> 10:00 yerel = 07:00 UTC.
            var afterHalfDay = new DateTime(2027, 3, 8, 9, 0, 0, DateTimeKind.Utc);
            WorkingHoursHelper.AddWorkingTime(afterHalfDay, TimeSpan.FromHours(2))
                .Should().Be(new DateTime(2027, 3, 12, 7, 0, 0, DateTimeKind.Utc));
        }

        [Fact]
        public void GetWorkingTimeBetween_ShouldCountOnlyMorningOnHalfDayArefe()
        {
            // 8 Mart 2027 arefe: 09:00-18:00 yerel aralığında yalnızca 09:00-13:00 (4 saat) çalışılır.
            var fromUtc = new DateTime(2027, 3, 8, 6, 0, 0, DateTimeKind.Utc);
            var toUtc = new DateTime(2027, 3, 8, 15, 0, 0, DateTimeKind.Utc);

            WorkingHoursHelper.GetWorkingTimeBetween(fromUtc, toUtc).Should().Be(TimeSpan.FromHours(4));
        }

        [Fact]
        public void GetSignedWorkingTimeBetween_ShouldReturnNegative_WhenTargetIsBeforeReference()
        {
            var reference = new DateTime(2027, 3, 12, 9, 0, 0, DateTimeKind.Utc);
            var target = new DateTime(2027, 3, 12, 7, 0, 0, DateTimeKind.Utc);

            WorkingHoursHelper.GetSignedWorkingTimeBetween(reference, target).Should().Be(TimeSpan.FromHours(-2));
            WorkingHoursHelper.GetSignedWorkingTimeBetween(target, reference).Should().Be(TimeSpan.FromHours(2));
        }

        [Fact]
        public void NormalizeToUtc_UnspecifiedKind_ShouldTreatAsLocalAndReturnUtc()
        {
            var unspecified = new DateTime(2026, 12, 17, 12, 30, 0, DateTimeKind.Unspecified);
            var expected = DateTime.SpecifyKind(unspecified, DateTimeKind.Local).ToUniversalTime();

            var normalized = WorkingHoursHelper.NormalizeToUtc(unspecified);

            normalized.Kind.Should().Be(DateTimeKind.Utc);
            normalized.Should().Be(expected);
        }
    }
}
