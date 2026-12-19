using System;
using FluentAssertions;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.ViewModels;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace KamatekCrm.Tests.Services
{
    public class SlaAndStatusTests
    {
        [Theory]
        [InlineData(JobStatus.WaitingForParts, true)]
        [InlineData(JobStatus.WaitingForApproval, true)]
        [InlineData(JobStatus.Pending, false)]
        [InlineData(JobStatus.InProgress, false)]
        [InlineData(JobStatus.Completed, false)]
        [InlineData(JobStatus.Cancelled, false)]
        public void SlaService_IsSlaPaused_ShouldReturnTrueOnlyForWaitingStatuses(JobStatus status, bool expectedPaused)
        {
            // Arrange
            var dbFactoryMock = new Mock<IDbContextFactory<AppDbContext>>();
            var slaService = new SlaService(dbFactoryMock.Object);

            // Act
            var isPaused = slaService.IsSlaPaused(status);

            // Assert
            isPaused.Should().Be(expectedPaused);
        }

        [Fact]
        public void SlaService_CalculateWorkingHoursDeadline_ShouldSkipSundaysAndNonWorkingHours()
        {
            // Arrange
            var dbFactoryMock = new Mock<IDbContextFactory<AppDbContext>>();
            var slaService = new SlaService(dbFactoryMock.Object);

            // 24 Ekim 2026 Cumartesi 16:00 UTC = 19:00 yerel; mesai 18:00'de bitmiş durumda.
            // 4 saatlik SLA: Pazar atlanır, Pazartesi 09:00 yerel'den 4 saat -> 13:00 yerel = 10:00 UTC.
            var saturdayAfternoon = new DateTime(2026, 10, 24, 16, 0, 0, DateTimeKind.Utc); // 24 Ekim 2026 Cumartesi
            var slaDuration = TimeSpan.FromHours(4);

            // Act
            var deadline = slaService.CalculateWorkingHoursDeadline(saturdayAfternoon, slaDuration);

            // Assert
            deadline.DayOfWeek.Should().Be(DayOfWeek.Monday);
            deadline.Hour.Should().Be(10);
            deadline.Minute.Should().Be(0);
        }

        [Fact]
        public void SlaService_CalculateWorkingHoursDeadline_ShouldSkipReligiousHolidays_AndRespectHalfDayArefe()
        {
            var dbFactoryMock = new Mock<IDbContextFactory<AppDbContext>>();
            var slaService = new SlaService(dbFactoryMock.Object);

            // 8 Mart 2027 Pazartesi Ramazan Bayramı arefesi: mesai 13:00'te biter.
            // 06:00 UTC = 09:00 yerel; 2 saatlik SLA -> 11:00 yerel = 08:00 UTC (aynı gün).
            var arefeStartUtc = new DateTime(2027, 3, 8, 6, 0, 0, DateTimeKind.Utc);
            var arefeDeadline = slaService.CalculateWorkingHoursDeadline(arefeStartUtc, TimeSpan.FromHours(2));
            arefeDeadline.Date.Should().Be(new DateTime(2027, 3, 8));
            arefeDeadline.Hour.Should().Be(8);
            arefeDeadline.Minute.Should().Be(0);

            // 4 saatlik SLA tamamen arefe sabahı (09:00-13:00) doldurulur -> 13:00 yerel = 10:00 UTC.
            var halfDayFull = slaService.CalculateWorkingHoursDeadline(arefeStartUtc, TimeSpan.FromHours(4));
            halfDayFull.Should().Be(new DateTime(2027, 3, 8, 10, 0, 0, DateTimeKind.Utc));

            // 09:00 UTC = 12:00 yerel (arefe son 1 saat); kalan 1 saat 9-11 Mart bayramı atlanıp
            // 12 Mart Cuma 09:00 yerel'den devam eder -> 10:00 yerel = 07:00 UTC.
            var afterHalfDayStart = new DateTime(2027, 3, 8, 9, 0, 0, DateTimeKind.Utc);
            var holidayDeadline = slaService.CalculateWorkingHoursDeadline(afterHalfDayStart, TimeSpan.FromHours(2));
            holidayDeadline.DayOfWeek.Should().Be(DayOfWeek.Friday);
            holidayDeadline.Date.Should().Be(new DateTime(2027, 3, 12));
            holidayDeadline.Hour.Should().Be(7);
            holidayDeadline.Minute.Should().Be(0);
        }

        [Theory]
        [InlineData(RepairStatus.Registered, RepairStatus.Diagnosing, true)]
        [InlineData(RepairStatus.Diagnosing, RepairStatus.InRepair, true)]
        [InlineData(RepairStatus.InRepair, RepairStatus.Testing, true)]
        [InlineData(RepairStatus.Testing, RepairStatus.ReadyForPickup, true)]
        [InlineData(RepairStatus.ReadyForPickup, RepairStatus.Delivered, true)]
        public void RepairStatusHelper_CanTransition_ShouldAllowValidTransitions(RepairStatus from, RepairStatus to, bool expectedCanTransition)
        {
            // Act
            var result = RepairStatusHelper.CanTransition(from, to, out var reason);

            // Assert
            result.Should().Be(expectedCanTransition);
            reason.Should().BeNull();
        }

        [Fact]
        public void RepairStatusHelper_CanTransition_ShouldBlockDirectDeliveryFromRegistered()
        {
            // Act: Kayıt aşamasındaki cihaz doğrudan teslim edilemez
            var result = RepairStatusHelper.CanTransition(RepairStatus.Registered, RepairStatus.Delivered, out var reason);

            // Assert
            result.Should().BeFalse();
            reason.Should().Contain("doğrudan teslim edilemez");
        }

        [Fact]
        public void RepairStatusHelper_CanTransition_ShouldBlockModification_WhenStatusIsDelivered()
        {
            // Act: Teslim edilmiş bir cihazın durumu geriye dönük değiştirilemez
            var result = RepairStatusHelper.CanTransition(RepairStatus.Delivered, RepairStatus.InRepair, out var reason);

            // Assert
            result.Should().BeFalse();
            reason.Should().Contain("Teslim edilmiş bir cihazın durumu");
        }

        [Fact]
        public void RepairStatusHelper_CanTransition_ShouldBlockModification_WhenStatusIsUnrepairable()
        {
            // Act: Tamir edilemez kapatılmış bir cihazın durumu değiştirilemez
            var result = RepairStatusHelper.CanTransition(RepairStatus.Unrepairable, RepairStatus.Diagnosing, out var reason);

            // Assert
            result.Should().BeFalse();
            reason.Should().Contain("Tamir edilemez olarak kapatılmış");
        }
    }
}
