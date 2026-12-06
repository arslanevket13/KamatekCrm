using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using KamatekCrm.ApplicationCore.Events;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Infrastructure.Repositories;
using KamatekCrm.Infrastructure.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Models.Common;
using KamatekCrm.Shared.Models.WorkOrders;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace KamatekCrm.Tests.CoreEngines;

public sealed class CoreEnginesTests
{
    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public TestDbContextFactory(string dbName)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(dbName)
                .Options;
        }

        public AppDbContext CreateDbContext() => new(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    [Fact]
    public async Task SmartAlertEngine_CheckTechnicianSlot_DetectsConflictAndSuggestsFreeSlots()
    {
        var factory = new TestDbContextFactory(nameof(SmartAlertEngine_CheckTechnicianSlot_DetectsConflictAndSuggestsFreeSlots));
        var baseDay = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc);

        await using (var ctx = factory.CreateDbContext())
        {
            ctx.ServiceJobs.Add(new ServiceJob
            {
                Id = 101,
                CustomerId = 1,
                Title = "Kamera Montajı",
                Description = "4 Kamera kurulumu",
                AssignedTechnicianId = 7,
                AssignedUserId = 7,
                ScheduledDate = baseDay.AddHours(10),
                EstimatedDuration = 120,
                Status = JobStatus.InstallationPlanned
            });
            await ctx.SaveChangesAsync();
        }

        var engine = new SmartAlertEngine(factory, NullLogger<SmartAlertEngine>.Instance);

        var conflictRes = await engine.CheckTechnicianSlotAsync(7, baseDay.AddHours(11), durationMinutes: 90);
        conflictRes.IsSuccess.Should().BeTrue();
        conflictRes.Value!.HasConflict.Should().BeTrue();
        conflictRes.Value.ConflictingJobSummaries.Should().ContainSingle(s => s.Contains("#101"));
        conflictRes.Value.SuggestedFreeSlotsUtc.Should().NotBeEmpty();
        conflictRes.Value.SuggestedFreeSlotsUtc.All(slot => slot >= baseDay.AddHours(12)).Should().BeTrue();

        var freeRes = await engine.CheckTechnicianSlotAsync(7, baseDay.AddHours(14), durationMinutes: 60);
        freeRes.IsSuccess.Should().BeTrue();
        freeRes.Value!.HasConflict.Should().BeFalse();
    }

    [Fact]
    public async Task SmartAlertEngine_EvaluateProactiveAlerts_DetectsAllFourRiskTypes()
    {
        var factory = new TestDbContextFactory(nameof(SmartAlertEngine_EvaluateProactiveAlerts_DetectsAllFourRiskTypes));
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

        await using (var ctx = factory.CreateDbContext())
        {
            // 1. Montaja 2 gün kala eksik stok
            ctx.Inventories.Add(new Inventory { Id = 1, ProductId = 50, WarehouseId = 1, Quantity = 2 });
            ctx.InstallationOrders.Add(new InstallationOrder
            {
                Id = 201,
                ServiceJobId = 301,
                InstallationDate = now.AddDays(2),
                Materials = new List<InstallationMaterial>
                {
                    new() { Id = 1, ProductId = 50, ProductName = "IP Kamera 4MP", Quantity = 6 }
                }
            });

            // 2. SLA aşan yanıtsız müşteri talebi
            ctx.CustomerInteractions.Add(new CustomerInteraction
            {
                Id = 401,
                CustomerId = 1,
                Subject = "Acil keşif talebi",
                Status = InteractionStatus.New,
                SnoozedUntilUtc = now.AddHours(-5),
                CreatedDate = now.AddDays(-2),
                IsActive = true
            });

            // 3. Onay bekleyen sıcak teklif (72 saattir Sent)
            ctx.WorkOrderQuotations.Add(new WorkOrderQuotation
            {
                Id = 501,
                ServiceJobId = 302,
                QuotationNumber = "TKF-2026-501",
                Status = QuotationStatus.Sent,
                SentDate = now.AddHours(-72),
                TotalAmount = 45000m
            });

            // 4. Tedarikçi eksik/yanlış teslimat
            ctx.PurchaseOrders.Add(new PurchaseOrder
            {
                Id = 601,
                SupplierId = 10,
                Status = PurchaseStatus.PartiallyReturned,
                OrderDate = now.AddDays(-4),
                InvoiceNumber = "PO-601"
            });

            await ctx.SaveChangesAsync();
        }

        var engine = new SmartAlertEngine(factory, NullLogger<SmartAlertEngine>.Instance);
        var res = await engine.EvaluateProactiveAlertsAsync(installationStockLookaheadDays: 3, hotQuoteHours: 48, utcNow: now);

        res.IsSuccess.Should().BeTrue();
        res.Value.Should().NotBeNull();
        res.Value!.Should().Contain(a => a.Category == SmartAlertCategory.InstallationStockShortage && a.EntityId == 301);
        res.Value.Should().Contain(a => a.Category == SmartAlertCategory.SlaOrHotQuoteBreach && a.EntityType == "CustomerInteraction" && a.EntityId == 401);
        res.Value.Should().Contain(a => a.Category == SmartAlertCategory.SlaOrHotQuoteBreach && a.EntityType == "WorkOrderQuotation" && a.EntityId == 501);
        res.Value.Should().Contain(a => a.Category == SmartAlertCategory.SupplierDeliveryDiscrepancy && a.EntityId == 601);
    }

    [Fact]
    public async Task HandoverService_ExecuteHandover_TransfersOpenWorkPreservesHistoryAndPublishesEvent()
    {
        var factory = new TestDbContextFactory(nameof(HandoverService_ExecuteHandover_TransfersOpenWorkPreservesHistoryAndPublishesEvent));
        var eventBus = new DomainEventBus();
        WorkOrderHandoverEvent? receivedEvent = null;
        using var sub = eventBus.Subscribe<WorkOrderHandoverEvent>(e => receivedEvent = e);

        await using (var seedCtx = factory.CreateDbContext())
        {
            seedCtx.Users.AddRange(
                new User { Id = 1, Username = "ali", Ad = "Ali", Soyad = "Yılmaz", IsActive = true },
                new User { Id = 2, Username = "veli", Ad = "Veli", Soyad = "Demir", IsActive = true });

            // Açık iş emri (devredilmeli) + kapalı iş emri (korunmalı)
            seedCtx.ServiceJobs.AddRange(
                new ServiceJob
                {
                    Id = 10, CustomerId = 1, Title = "Açık Keşif", Description = "Keşif",
                    AssignedTechnicianId = 1, AssignedUserId = 1, AssignedTechnician = "Ali Yılmaz",
                    Status = JobStatus.PendingDiscovery
                },
                new ServiceJob
                {
                    Id = 11, CustomerId = 1, Title = "Tamamlanan İş", Description = "Bitti",
                    AssignedTechnicianId = 1, AssignedUserId = 1, AssignedTechnician = "Ali Yılmaz",
                    Status = JobStatus.Completed
                });

            seedCtx.CustomerInteractions.Add(new CustomerInteraction
            {
                Id = 20, CustomerId = 1, Subject = "Açık Talep",
                AssignedToUserId = 1, AssignedToUsername = "ali",
                Status = InteractionStatus.InProgress
            });

            seedCtx.InstallationOrders.Add(new InstallationOrder
            {
                Id = 30, ServiceJobId = 10, TechnicianId = 1, TechnicianName = "Ali Yılmaz", CompletedAt = null
            });

            await seedCtx.SaveChangesAsync();
        }

        using var uow = new UnitOfWork(factory);
        var service = new HandoverService(uow, eventBus, NullLogger<HandoverService>.Instance);

        var preview = await service.GetOpenWorkloadPreviewAsync(1);
        preview.IsSuccess.Should().BeTrue();
        preview.Value!.TransferredServiceJobs.Should().Be(1);
        preview.Value.TransferredInteractions.Should().Be(1);
        preview.Value.TransferredInstallations.Should().Be(1);

        var result = await service.ExecuteHandoverAsync(new HandoverRequest(1, 2, "Yıllık izin devri", "admin"));
        result.IsSuccess.Should().BeTrue();
        result.Value!.TransferredServiceJobs.Should().Be(1);
        result.Value.TransferredInteractions.Should().Be(1);
        result.Value.TransferredInstallations.Should().Be(1);

        receivedEvent.Should().NotBeNull();
        receivedEvent!.FromUserId.Should().Be(1);
        receivedEvent.ToUserId.Should().Be(2);

        await using var verifyCtx = factory.CreateDbContext();
        var openJob = await verifyCtx.ServiceJobs.FindAsync(10);
        var closedJob = await verifyCtx.ServiceJobs.FindAsync(11);
        openJob!.AssignedTechnicianId.Should().Be(2);
        openJob.AssignedTechnician.Should().Be("Veli Demir");
        closedJob!.AssignedTechnicianId.Should().Be(1); // Geçmiş bozulmadı!

        var timelineEntries = await verifyCtx.ActivityTimelineEntries.ToListAsync();
        timelineEntries.Should().HaveCount(3);
        timelineEntries.All(t => t.ActionType == "Handover" && t.Reason == "Yıllık izin devri").Should().BeTrue();
    }

    [Fact]
    public async Task HandoverService_ExecuteHandover_RejectsInvalidRequests()
    {
        var factory = new TestDbContextFactory(nameof(HandoverService_ExecuteHandover_RejectsInvalidRequests));
        using var uow = new UnitOfWork(factory);
        var service = new HandoverService(uow, new DomainEventBus(), NullLogger<HandoverService>.Instance);

        var sameUser = await service.ExecuteHandoverAsync(new HandoverRequest(1, 1, "İzin", "admin"));
        sameUser.IsFailure.Should().BeTrue();

        var emptyReason = await service.ExecuteHandoverAsync(new HandoverRequest(1, 2, "   ", "admin"));
        emptyReason.IsFailure.Should().BeTrue();
    }

    [Fact]
    public void DomainEventBus_DisposeStopsDelivery_AndPublishesMandatoryEvents()
    {
        var bus = new DomainEventBus();
        int count = 0;

        var sub = bus.Subscribe<StockReceivedEvent>(_ => count++);
        bus.Publish(new StockReceivedEvent(1, 2, 3, 10, 10, "admin", DateTime.UtcNow));
        count.Should().Be(1);

        sub.Dispose();
        bus.Publish(new StockReceivedEvent(1, 2, 3, 5, 10, "admin", DateTime.UtcNow));
        count.Should().Be(1);
    }
}
