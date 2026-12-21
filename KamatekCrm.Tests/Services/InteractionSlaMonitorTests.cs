using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Infrastructure.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace KamatekCrm.Tests.Services
{
    public class InteractionSlaMonitorTests
    {
        private static (Mock<IDbContextFactory<AppDbContext>> Factory, Mock<IInteractionEventNotifier> Events, Mock<IWorkstationDataChangeNotifier> Workstation, InteractionSlaMonitorService Monitor)
            CreateService(string dbName)
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(dbName)
                .Options;

            var factory = new Mock<IDbContextFactory<AppDbContext>>();
            factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new AppDbContext(options));

            var events = new Mock<IInteractionEventNotifier>();
            var workstation = new Mock<IWorkstationDataChangeNotifier>();
            var monitor = new InteractionSlaMonitorService(factory.Object, events.Object, workstation.Object);

            return (factory, events, workstation, monitor);
        }

        private static CustomerInteraction NewInteraction(
            string number,
            DateTime? slaDueUtc,
            InteractionStatus status = InteractionStatus.New,
            bool isActive = true,
            bool isArchived = false,
            DateTime? snoozedUntilUtc = null)
        {
            return new CustomerInteraction
            {
                InteractionNumber = number,
                CallerName = "SLA Test Kullanıcısı",
                CallerPhone = "05550001122",
                NormalizedPhone = "+905550001122",
                Subject = "SLA Testi",
                Summary = "SLA izleyici testi.",
                RequestType = InteractionRequestType.TechnicalSupport,
                Priority = InteractionPriority.High,
                Status = status,
                SlaDueAtUtc = slaDueUtc,
                SnoozedUntilUtc = snoozedUntilUtc,
                IsActive = isActive,
                IsArchived = isArchived,
                InteractionDate = DateTime.UtcNow,
                EntriesJson = "[]"
            };
        }

        [Fact]
        public async Task ProcessDueAsync_WarnsOnceThenEscalates_WhenSlaNearsAndPasses()
        {
            var dbName = Guid.NewGuid().ToString();
            var (_, events, workstation, monitor) = CreateService(dbName);
            var nowUtc = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

            int targetId;
            int farId;
            await using (var seed = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options))
            {
                var target = NewInteraction("TALEP-SLA-100", nowUtc.AddMinutes(20));
                var far = NewInteraction("TALEP-SLA-FAR", nowUtc.AddHours(3));
                seed.CustomerInteractions.AddRange(target, far);
                await seed.SaveChangesAsync();
                targetId = target.Id;
                farId = far.Id;
            }

            // 1) Hedefe 20 dk kalmış -> tek uyarı üretilir; 3 saat kalan etkilenmez.
            var first = await monitor.ProcessDueAsync(nowUtc);
            first.WarnedCount.Should().Be(1);
            first.EscalatedCount.Should().Be(0);

            await using (var verify = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options))
            {
                var target = await verify.CustomerInteractions.SingleAsync(i => i.Id == targetId);
                target.SlaWarnedAtUtc.Should().Be(nowUtc);
                target.SlaEscalatedAtUtc.Should().BeNull();
                target.RequiresManagerAttention.Should().BeFalse();
                target.EntriesJson.Should().Contain("[SLA]");
                target.EntriesJson.Should().Contain("30 dakikadan az");

                var far = await verify.CustomerInteractions.SingleAsync(i => i.Id == farId);
                far.SlaWarnedAtUtc.Should().BeNull();
                far.SlaEscalatedAtUtc.Should().BeNull();

                (await verify.ActivityLogs.CountAsync(l => l.Action == "SlaWarning" && l.RecordId == targetId.ToString())).Should().Be(1);
                (await verify.ActivityLogs.CountAsync(l => l.Action == "SlaEscalated")).Should().Be(0);
            }

            events.Verify(e => e.NotifyInteractionChanged(targetId, "TALEP-SLA-100", null, "Updated"), Times.Once);
            workstation.Verify(w => w.NotifyChanged("Interactions", targetId), Times.Once);

            // 2) Sonraki turda uyarı tekrarlanmaz.
            var second = await monitor.ProcessDueAsync(nowUtc.AddMinutes(5));
            second.TotalChanged.Should().Be(0);

            // 3) Hedef aşıldığında eskalasyon üretilir.
            var breachTime = nowUtc.AddMinutes(21);
            var third = await monitor.ProcessDueAsync(breachTime);
            third.WarnedCount.Should().Be(0);
            third.EscalatedCount.Should().Be(1);

            await using (var verify = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options))
            {
                var target = await verify.CustomerInteractions.SingleAsync(i => i.Id == targetId);
                target.SlaEscalatedAtUtc.Should().Be(breachTime);
                target.SlaWarnedAtUtc.Should().Be(nowUtc);
                target.RequiresManagerAttention.Should().BeTrue();
                target.ModifiedDate.Should().Be(breachTime);
                target.EntriesJson.Should().Contain("yönetici dikkatine alındı");
                (await verify.ActivityLogs.CountAsync(l => l.Action == "SlaEscalated" && l.RecordId == targetId.ToString())).Should().Be(1);
            }

            // 4) Aynı eskalasyon tekrar üretilmez.
            var fourth = await monitor.ProcessDueAsync(breachTime.AddMinutes(1));
            fourth.TotalChanged.Should().Be(0);

            await using (var verify = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options))
            {
                var target = await verify.CustomerInteractions.SingleAsync(i => i.Id == targetId);
                target.EntriesJson.Split("[SLA]").Length.Should().Be(3, "Bir uyarı + bir eskalasyon = 2 sistem notu.");
            }
        }

        [Fact]
        public async Task ProcessDueAsync_BreachedOpenItem_EscalatesDirectly_AndSkipsClosedArchivedInactiveSnoozed()
        {
            var dbName = Guid.NewGuid().ToString();
            var (_, _, _, monitor) = CreateService(dbName);
            var nowUtc = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

            int breachedId;
            await using (var seed = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options))
            {
                var breached = NewInteraction("TALEP-SLA-BREACH", nowUtc.AddMinutes(-5));
                var completed = NewInteraction("TALEP-SLA-DONE", nowUtc.AddMinutes(-5), status: InteractionStatus.Completed);
                var cancelled = NewInteraction("TALEP-SLA-CANCEL", nowUtc.AddMinutes(-5), status: InteractionStatus.Cancelled);
                var archived = NewInteraction("TALEP-SLA-ARCH", nowUtc.AddMinutes(-5), isArchived: true);
                var inactive = NewInteraction("TALEP-SLA-PASSIVE", nowUtc.AddMinutes(-5), isActive: false);
                var snoozed = NewInteraction("TALEP-SLA-SNOOZE", nowUtc.AddMinutes(-10), snoozedUntilUtc: nowUtc.AddHours(1));
                seed.CustomerInteractions.AddRange(breached, completed, cancelled, archived, inactive, snoozed);
                await seed.SaveChangesAsync();
                breachedId = breached.Id;
            }

            var result = await monitor.ProcessDueAsync(nowUtc);

            result.WarnedCount.Should().Be(0);
            result.EscalatedCount.Should().Be(1);

            await using (var verify = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(dbName).Options))
            {
                var breached = await verify.CustomerInteractions.SingleAsync(i => i.Id == breachedId);
                breached.SlaEscalatedAtUtc.Should().Be(nowUtc);
                breached.SlaWarnedAtUtc.Should().BeNull("İhlal edilmiş kayda ayrıca geç uyarı yazılmaz.");
                breached.RequiresManagerAttention.Should().BeTrue();

                var others = await verify.CustomerInteractions.Where(i => i.Id != breachedId).ToListAsync();
                others.Should().OnlyContain(i => i.SlaWarnedAtUtc == null && i.SlaEscalatedAtUtc == null,
                    "Kapalı, arşivli, pasif veya ertelenmiş kayıtlar SLA taramasına girmez.");
            }

            // Snooze süresi geçtikten sonra kayıt yeniden değerlendirmeye girer.
            var afterSnooze = await monitor.ProcessDueAsync(nowUtc.AddHours(2));
            afterSnooze.EscalatedCount.Should().Be(1);
        }

        [Fact]
        public async Task ProcessDueAsync_RelationalSqlite_EscalatesUnanswered48hOnceAndSkipsFresh()
        {
            await using var connection = new SqliteConnection("DataSource=:memory:");
            await connection.OpenAsync();

            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection)
                .Options;

            await using (var init = new AppDbContext(options))
            {
                await init.Database.EnsureCreatedAsync();
            }

            var factory = new Mock<IDbContextFactory<AppDbContext>>();
            factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new AppDbContext(options));

            var events = new Mock<IInteractionEventNotifier>();
            var workstation = new Mock<IWorkstationDataChangeNotifier>();
            var monitor = new InteractionSlaMonitorService(factory.Object, events.Object, workstation.Object);

            var nowUtc = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            int oldId;
            int freshId;

            await using (var seed = new AppDbContext(options))
            {
                var oldUnanswered = NewInteraction("TALEP-48H-OLD", slaDueUtc: null);
                var freshUnanswered = NewInteraction("TALEP-48H-NEW", slaDueUtc: null);
                seed.CustomerInteractions.AddRange(oldUnanswered, freshUnanswered);
                await seed.SaveChangesAsync();

                // ApplyAuditInformation CreatedDate'i overwrite ettiği için SQL ile test zaman damgası verilir
                await seed.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE \"CustomerInteractions\" SET \"CreatedDate\" = {nowUtc.AddHours(-49)} WHERE \"Id\" = {oldUnanswered.Id}");
                await seed.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE \"CustomerInteractions\" SET \"CreatedDate\" = {nowUtc.AddHours(-12)} WHERE \"Id\" = {freshUnanswered.Id}");

                oldId = oldUnanswered.Id;
                freshId = freshUnanswered.Id;
            }

            var firstRun = await monitor.ProcessDueAsync(nowUtc);
            firstRun.EscalatedCount.Should().Be(1);
            firstRun.WarnedCount.Should().Be(0);

            // İdempotent: ikinci çalıştırmada aynı kayıt tekrar eskale edilmez
            var secondRun = await monitor.ProcessDueAsync(nowUtc.AddMinutes(5));
            secondRun.EscalatedCount.Should().Be(0);
            secondRun.WarnedCount.Should().Be(0);

            await using (var verify = new AppDbContext(options))
            {
                var escalated = await verify.CustomerInteractions.SingleAsync(i => i.Id == oldId);
                escalated.SlaEscalatedAtUtc.Should().Be(nowUtc);
                escalated.RequiresManagerAttention.Should().BeTrue();
                escalated.EntriesJson.Should().Contain("48 saati");

                var fresh = await verify.CustomerInteractions.SingleAsync(i => i.Id == freshId);
                fresh.SlaEscalatedAtUtc.Should().BeNull();
                fresh.RequiresManagerAttention.Should().BeFalse();

                var logCount = await verify.ActivityLogs.CountAsync(l => l.RecordId == oldId.ToString() && l.Action == "SlaEscalated");
                logCount.Should().Be(1);
            }
        }
    }
}
