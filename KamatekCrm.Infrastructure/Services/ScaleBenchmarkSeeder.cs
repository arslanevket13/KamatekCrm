using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Infrastructure.Extensions;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

public sealed record ScaleBenchmarkReport(
    int ProductsSeeded,
    int CustomersSeeded,
    long SeedElapsedMs,
    long SearchElapsedMs,
    long KeysetPageElapsedMs,
    int SearchHits,
    int KeysetPageCount);

/// <summary>
/// Geliştirme/benchmark ortamları için opsiyonel 500.000 ürün + 20.000 müşteri
/// üretici ve trigram arama + keyset sayfalama performans doğrulayıcısı.
/// Normal uygulama açılışında ASLA otomatik çalışmaz; yalnızca açıkça tetiklendiğinde çalışır.
/// </summary>
public sealed class ScaleBenchmarkSeeder
{
    private readonly IDbContextFactory<AppDbContext> _contextFactory;

    public ScaleBenchmarkSeeder(IDbContextFactory<AppDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
    }

    public async Task<Result<ScaleBenchmarkReport>> SeedAndBenchmarkAsync(
        int productCount = 500_000,
        int customerCount = 20_000,
        CancellationToken cancellationToken = default)
    {
        if (productCount < 0 || customerCount < 0)
            return Result.Failure<ScaleBenchmarkReport>("Kayıt sayıları negatif olamaz.");

        try
        {
            var swSeed = Stopwatch.StartNew();
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

            if (context.Database.IsNpgsql())
            {
                await SeedPostgreSqlFastAsync(context, productCount, customerCount, cancellationToken);
            }
            else
            {
                await SeedBatchedEfCoreAsync(context, productCount, customerCount, cancellationToken);
            }
            swSeed.Stop();

            // 1) Trigram / ortadan 3+ karakter arama hızı ölçümü
            var swSearch = Stopwatch.StartNew();
            var searchHits = await context.Products
                .AsNoTracking()
                .Where(p => p.ProductName.Contains("BMK"))
                .OrderBy(p => p.Id)
                .Take(50)
                .CountAsync(cancellationToken);
            swSearch.Stop();

            // 2) Keyset pagination (OFFSET'siz) sayfalama hızı ölçümü
            var swKeyset = Stopwatch.StartNew();
            var page = await context.Products
                .AsNoTracking()
                .ToKeysetPageByIdAsync(
                    idSelector: p => p.Id,
                    afterId: null,
                    pageSize: 50,
                    descending: true,
                    cancellationToken: cancellationToken);
            swKeyset.Stop();

            return Result.Success(new ScaleBenchmarkReport(
                ProductsSeeded: productCount,
                CustomersSeeded: customerCount,
                SeedElapsedMs: swSeed.ElapsedMilliseconds,
                SearchElapsedMs: swSearch.ElapsedMilliseconds,
                KeysetPageElapsedMs: swKeyset.ElapsedMilliseconds,
                SearchHits: searchHits,
                KeysetPageCount: page.Items.Count));
        }
        catch (Exception ex)
        {
            Trace.TraceError($"500K benchmark seed işlemi başarısız oldu: {ex}");
            return Result.Failure<ScaleBenchmarkReport>($"Benchmark seed başarısız: {ex.Message}");
        }
    }

    private static async Task SeedPostgreSqlFastAsync(
        AppDbContext context,
        int productCount,
        int customerCount,
        CancellationToken ct)
    {
        await context.ExecuteInTransactionAsync(async _ =>
        {
            if (productCount > 0)
            {
                await context.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO ""Products""
    (""ProductName"", ""SKU"", ""Barcode"", ""Unit"", ""VatRate"", ""PurchasePrice"", ""SalePrice"", ""Currency"",
     ""TotalStockQuantity"", ""MinStockLevel"", ""AverageCost"", ""ProductCategoryType"", ""IsActive"", ""IsDeleted"", ""CreatedDate"")
SELECT
    'BMK Güvenlik Kamerası ' || g,
    'BMK-SKU-' || g,
    '869000' || lpad(g::text, 7, '0'),
    'Adet', 20, 1200, 1850, 'TRY',
    (g % 150), 5, 1200, 0, TRUE, FALSE, NOW() AT TIME ZONE 'UTC'
FROM generate_series(1, {productCount}) AS g
ON CONFLICT DO NOTHING;", ct);
            }

            if (customerCount > 0)
            {
                await context.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO ""Customers""
    (""CustomerCode"", ""FullName"", ""PhoneNumber"", ""Email"", ""City"", ""District"", ""Street"",
     ""Type"", ""IsActive"", ""IsDeleted"", ""CreatedDate"")
SELECT
    'BMK-C-' || g,
    'BMK Müşteri ' || g,
    '0555' || lpad(g::text, 7, '0'),
    'bmk' || g || '@kamatek.local',
    'İstanbul', 'Kadıköy', 'Test Cad. No:' || g,
    0, TRUE, FALSE, NOW() AT TIME ZONE 'UTC'
FROM generate_series(1, {customerCount}) AS g
ON CONFLICT DO NOTHING;", ct);
            }

            return true;
        }, cancellationToken: ct);
    }

    private static async Task SeedBatchedEfCoreAsync(
        AppDbContext context,
        int productCount,
        int customerCount,
        CancellationToken ct)
    {
        const int batchSize = 500;
        var nowUtc = DateTime.UtcNow;

        for (int offset = 0; offset < productCount; offset += batchSize)
        {
            var count = Math.Min(batchSize, productCount - offset);
            var batch = new List<Product>(count);
            for (int i = 1; i <= count; i++)
            {
                var idx = offset + i;
                batch.Add(new Product
                {
                    ProductName = $"BMK Güvenlik Kamerası {idx}",
                    SKU = $"BMK-SKU-{idx}",
                    Barcode = $"869000{idx:D7}",
                    Unit = "Adet",
                    VatRate = 20,
                    PurchasePrice = 1200m,
                    SalePrice = 1850m,
                    Currency = "TRY",
                    TotalStockQuantity = idx % 150,
                    MinStockLevel = 5,
                    AverageCost = 1200m,
                    ProductCategoryType = ProductCategoryType.Camera,
                    CreatedDate = nowUtc
                });
            }
            context.Products.AddRange(batch);
            await context.SaveChangesAsync(ct);
            context.ChangeTracker.Clear();
        }

        for (int offset = 0; offset < customerCount; offset += batchSize)
        {
            var count = Math.Min(batchSize, customerCount - offset);
            var batch = new List<Customer>(count);
            for (int i = 1; i <= count; i++)
            {
                var idx = offset + i;
                batch.Add(new Customer
                {
                    CustomerCode = $"BMK-C-{idx}",
                    FullName = $"BMK Müşteri {idx}",
                    PhoneNumber = $"0555{idx:D7}",
                    Email = $"bmk{idx}@kamatek.local",
                    City = "İstanbul",
                    District = "Kadıköy",
                    Street = $"Test Cad. No:{idx}",
                    Type = CustomerType.Individual,
                    CreatedDate = nowUtc
                });
            }
            context.Customers.AddRange(batch);
            await context.SaveChangesAsync(ct);
            context.ChangeTracker.Clear();
        }
    }
}
