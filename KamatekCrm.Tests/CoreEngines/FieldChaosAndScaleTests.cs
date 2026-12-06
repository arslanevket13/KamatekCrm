using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Events;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Infrastructure.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Models.WorkOrders;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace KamatekCrm.Tests.CoreEngines;

public sealed class FieldChaosAndScaleTests
{
    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;
        public TestDbContextFactory(string dbName)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(dbName)
                .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
                .Options;
        }
        public AppDbContext CreateDbContext() => new(_options);
    }

    [Fact]
    public async Task ApprovedQuote_ShouldAppearInPlanningQueue_WithStockShortageFlag()
    {
        var factory = new TestDbContextFactory(nameof(ApprovedQuote_ShouldAppearInPlanningQueue_WithStockShortageFlag));
        var eventBus = new DomainEventBus();

        await using (var ctx = factory.CreateDbContext())
        {
            var customer = new Customer { Id = 1, CustomerCode = "C-1", FullName = "Ahmet Yılmaz", PhoneNumber = "05550001122", CreatedDate = DateTime.UtcNow };
            var product = new Product { Id = 10, ProductName = "IP Kamera 4MP", SKU = "CAM-4MP", TotalStockQuantity = 1, SalePrice = 1500m, CreatedDate = DateTime.UtcNow };
            var job = new ServiceJob { Id = 100, CustomerId = 1, Description = "Kamera Montajı", Status = JobStatus.Quoting, CreatedDate = DateTime.UtcNow };
            var quote = new WorkOrderQuotation
            {
                Id = 50,
                ServiceJobId = 100,
                QuotationNumber = "TKL-2026-0001",
                Status = QuotationStatus.Accepted,
                TotalAmount = 6000m,
                IssuedDate = DateTime.UtcNow.AddDays(-1),
                Items = new List<QuotationItem>
                {
                    new() { ProductId = 10, ProductName = "IP Kamera 4MP", Quantity = 4, UnitPrice = 1500m, LineTotal = 6000m }
                }
            };
            ctx.Customers.Add(customer);
            ctx.Products.Add(product);
            ctx.ServiceJobs.Add(job);
            ctx.WorkOrderQuotations.Add(quote);
            await ctx.SaveChangesAsync();
        }

        var service = new FieldChaosService(factory, eventBus);
        var queue = await service.GetApprovedPlanningQueueAsync();

        Assert.True(queue.IsSuccess);
        Assert.NotNull(queue.Value);
        Assert.Single(queue.Value);
        Assert.True(queue.Value[0].HasStockShortage);
        Assert.Contains("IP Kamera 4MP", queue.Value[0].StockShortageSummary);
    }

    [Fact]
    public async Task ChaosActions_ShouldUpdateJob_AppendTimeline_AndPublishEvents()
    {
        var factory = new TestDbContextFactory(nameof(ChaosActions_ShouldUpdateJob_AppendTimeline_AndPublishEvents));
        var eventBus = new DomainEventBus();
        var rescheduledEvents = new List<AppointmentRescheduledEvent>();
        var handoverEvents = new List<WorkOrderHandoverEvent>();
        using var sub1 = eventBus.Subscribe<AppointmentRescheduledEvent>(e => rescheduledEvents.Add(e));
        using var sub2 = eventBus.Subscribe<WorkOrderHandoverEvent>(e => handoverEvents.Add(e));

        await using (var ctx = factory.CreateDbContext())
        {
            ctx.Users.Add(new User { Id = 2, Username = "tech2", PasswordHash = "x", Ad = "Mehmet", Soyad = "Kaya", Role = "Teknisyen", IsActive = true });
            ctx.ServiceJobs.Add(new ServiceJob { Id = 200, CustomerId = 1, Description = "Alarm Montajı", Status = JobStatus.InstallationPlanned, ScheduledDate = DateTime.UtcNow.AddHours(2), CreatedDate = DateTime.UtcNow });
            await ctx.SaveChangesAsync();
        }

        var service = new FieldChaosService(factory, eventBus);

        var r1 = await service.ReportCustomerAbsentAndRescheduleAsync(200, DateTime.UtcNow.AddDays(1), "admin", "Kapı açılmadı");
        var r2 = await service.ReportMissingOrWrongMaterialAsync(200, "2 adet dedektör eksik", "admin");
        var r3 = await service.ReassignToTeamAsync(200, 2, "admin", "Bölge değişikliği");
        var r4 = await service.ReportCustomerCancelledAsync(200, "Müşteri vazgeçti", "admin");

        Assert.True(r1.IsSuccess);
        Assert.True(r2.IsSuccess);
        Assert.True(r3.IsSuccess);
        Assert.True(r4.IsSuccess);
        Assert.Equal(3, rescheduledEvents.Count);
        Assert.Single(handoverEvents);

        await using (var ctx = factory.CreateDbContext())
        {
            var job = await ctx.ServiceJobs.FindAsync(200);
            Assert.NotNull(job);
            Assert.Equal(JobStatus.Cancelled, job!.Status);
            Assert.Null(job.ScheduledDate);
            Assert.Equal(2, job.AssignedTechnicianId);

            var timelineCount = await ctx.ActivityTimelineEntries.CountAsync(t => t.EntityType == "ServiceJob" && t.EntityId == 200);
            Assert.Equal(4, timelineCount);
        }
    }

    [Fact]
    public async Task StockReceived_ShouldPromoteWaitingInstallation_ToInstallationPlanned()
    {
        var factory = new TestDbContextFactory(nameof(StockReceived_ShouldPromoteWaitingInstallation_ToInstallationPlanned));
        var eventBus = new DomainEventBus();

        await using (var ctx = factory.CreateDbContext())
        {
            ctx.Products.Add(new Product { Id = 77, ProductName = "NVR 16 Kanal", SKU = "NVR-16", TotalStockQuantity = 5, CreatedDate = DateTime.UtcNow });
            ctx.ServiceJobs.Add(new ServiceJob
            {
                Id = 300,
                CustomerId = 1,
                Description = "NVR Montajı",
                Status = JobStatus.WaitingForParts,
                CreatedDate = DateTime.UtcNow,
                ServiceJobItems = new List<ServiceJobItem>
                {
                    new() { ProductId = 77, QuantityUsed = 2, UnitPrice = 4000m }
                }
            });
            await ctx.SaveChangesAsync();
        }

        var service = new FieldChaosService(factory, eventBus);
        var promoted = await service.PromoteReadyInstallationsOnStockReceivedAsync(77, 5, "depo");

        Assert.True(promoted.IsSuccess);
        Assert.Contains(300, promoted.Value!);

        await using (var ctx = factory.CreateDbContext())
        {
            var job = await ctx.ServiceJobs.FindAsync(300);
            Assert.Equal(JobStatus.InstallationPlanned, job!.Status);
        }
    }

    [Fact]
    public async Task ScaleBenchmarkSeeder_ShouldSeedAndMeasureSearchAndKeysetPagination()
    {
        var factory = new TestDbContextFactory(nameof(ScaleBenchmarkSeeder_ShouldSeedAndMeasureSearchAndKeysetPagination));
        var seeder = new ScaleBenchmarkSeeder(factory);

        var report = await seeder.SeedAndBenchmarkAsync(productCount: 250, customerCount: 60);

        Assert.True(report.IsSuccess);
        Assert.NotNull(report.Value);
        Assert.Equal(250, report.Value!.ProductsSeeded);
        Assert.Equal(60, report.Value.CustomersSeeded);
        Assert.Equal(50, report.Value.SearchHits);
        Assert.Equal(50, report.Value.KeysetPageCount);
    }
}
