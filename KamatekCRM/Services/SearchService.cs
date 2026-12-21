using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Global arama sonucu
    /// </summary>
    public class SearchResult
    {
        public string Icon { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Subtitle { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string CategoryColor { get; set; } = "#757575";
        public int Id { get; set; }
        public string EntityType { get; set; } = string.Empty;
        public bool IsExactCodeMatch { get; set; }
    }

    public interface ISearchService
    {
        List<SearchResult> Search(string query, int maxResults = 20);
        Task<List<SearchResult>> SearchAsync(string query, int maxResults = 20, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Global arama servisi - Müşteri, Ürün, İş Emri arama
    /// </summary>
    public class SearchService : ISearchService
    {
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IPersonalDataProtectionService _personalDataProtection;

        public SearchService(
            IDbContextFactory<AppDbContext> dbContextFactory,
            IPersonalDataProtectionService personalDataProtection)
        {
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
            _personalDataProtection = personalDataProtection;
        }

        /// <summary>
        /// Tüm entity'lerde arama yap (Senkron)
        /// </summary>
        public List<SearchResult> Search(string query, int maxResults = 20)
        {
            if (string.IsNullOrWhiteSpace(query) || query.Length < 2)
                return new List<SearchResult>();

            var boundedMax = Math.Clamp(maxResults, 1, 50);
            var perCategory = Math.Max(1, boundedMax / 3);
            var results = new List<SearchResult>();
            var search = query.ToLower().Trim();
            var canSearchContactData = _personalDataProtection.CanView(PersonalDataKind.Phone);

            try
            {
                using var context = _dbContextFactory.CreateDbContext();

                // Müşterilerde ara
                var customers = context.Customers.AsNoTracking()
                    .Where(c => c.FullName.ToLower().Contains(search) ||
                               (canSearchContactData && c.PhoneNumber != null && c.PhoneNumber.Contains(search)) ||
                               (canSearchContactData && c.Email != null && c.Email.ToLower().Contains(search)) ||
                               (c.CustomerCode != null && c.CustomerCode.ToLower().Contains(search)))
                    .Take(perCategory)
                    .ToList();

                foreach (var c in customers)
                {
                    results.Add(new SearchResult
                    {
                        Icon = "👤",
                        Title = c.FullName,
                        Subtitle = _personalDataProtection.Protect(
                            c.PhoneNumber ?? c.Email,
                            string.IsNullOrWhiteSpace(c.PhoneNumber) ? PersonalDataKind.Email : PersonalDataKind.Phone),
                        Category = "Müşteri",
                        CategoryColor = "#1976D2",
                        Id = c.Id,
                        EntityType = "Customer"
                    });
                }

                // Ürünlerde ara
                var products = context.Products.AsNoTracking()
                    .Where(p => p.ProductName.ToLower().Contains(search) ||
                               (p.SKU != null && p.SKU.ToLower().Contains(search)) ||
                               (p.Barcode != null && p.Barcode.Contains(search)))
                    .Take(perCategory)
                    .ToList();

                foreach (var p in products)
                {
                    results.Add(new SearchResult
                    {
                        Icon = "📦",
                        Title = p.ProductName,
                        Subtitle = $"Stok: {p.TotalStockQuantity} | {p.SalePrice:N2} ₺",
                        Category = "Ürün",
                        CategoryColor = "#388E3C",
                        Id = p.Id,
                        EntityType = "Product"
                    });
                }

                // İş Emirlerinde ara
                var jobs = context.ServiceJobs.AsNoTracking()
                    .Where(j => j.Description.ToLower().Contains(search))
                    .Take(perCategory)
                    .ToList();

                foreach (var j in jobs)
                {
                    results.Add(new SearchResult
                    {
                        Icon = "🔧",
                        Title = $"İş #{j.Id}",
                        Subtitle = j.Description.Length > 50 ? j.Description.Substring(0, 50) + "..." : j.Description,
                        Category = GetStatusText(j.Status),
                        CategoryColor = GetStatusColor(j.Status),
                        Id = j.Id,
                        EntityType = "ServiceJob"
                    });
                }
            }
            catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "SearchService.cs"); }

            return results.Take(boundedMax).ToList();
        }

        /// <summary>
        /// Tüm entity'lerde arama yap (Asenkron)
        /// </summary>
        public async Task<List<SearchResult>> SearchAsync(string query, int maxResults = 20, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(query) || query.Length < 2)
                return new List<SearchResult>();

            var boundedMax = Math.Clamp(maxResults, 1, 50);
            var perCategory = Math.Max(1, boundedMax / 3);
            var results = new List<SearchResult>();
            var search = query.ToLower().Trim();
            var canSearchContactData = _personalDataProtection.CanView(PersonalDataKind.Phone);

            try
            {
                await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

                var customers = await context.Customers.AsNoTracking()
                    .Where(c => c.FullName.ToLower().Contains(search) ||
                               (canSearchContactData && c.PhoneNumber != null && c.PhoneNumber.Contains(search)) ||
                               (canSearchContactData && c.Email != null && c.Email.ToLower().Contains(search)) ||
                               (c.CustomerCode != null && c.CustomerCode.ToLower().Contains(search)))
                    .Take(perCategory)
                    .ToListAsync(cancellationToken);

                foreach (var c in customers)
                {
                    results.Add(new SearchResult
                    {
                        Icon = "👤",
                        Title = c.FullName,
                        Subtitle = _personalDataProtection.Protect(
                            c.PhoneNumber ?? c.Email,
                            string.IsNullOrWhiteSpace(c.PhoneNumber) ? PersonalDataKind.Email : PersonalDataKind.Phone),
                        Category = "Müşteri",
                        CategoryColor = "#1976D2",
                        Id = c.Id,
                        EntityType = "Customer"
                    });
                }

                var products = await context.Products.AsNoTracking()
                    .Where(p => p.ProductName.ToLower().Contains(search) ||
                               (p.SKU != null && p.SKU.ToLower().Contains(search)) ||
                               (p.Barcode != null && p.Barcode.Contains(search)))
                    .Take(perCategory)
                    .ToListAsync(cancellationToken);

                foreach (var p in products)
                {
                    results.Add(new SearchResult
                    {
                        Icon = "📦",
                        Title = p.ProductName,
                        Subtitle = $"Stok: {p.TotalStockQuantity} | {p.SalePrice:N2} ₺",
                        Category = "Ürün",
                        CategoryColor = "#388E3C",
                        Id = p.Id,
                        EntityType = "Product"
                    });
                }

                // Servis İşleri (#Id ve KAMATEK:JOB:#123 QR etiketi dahil)
                var normalizedJobToken = search.StartsWith("kamatek:job:", StringComparison.OrdinalIgnoreCase)
                    ? search["kamatek:job:".Length..].Trim().TrimStart('#')
                    : search.TrimStart('#');
                int.TryParse(normalizedJobToken, out var exactJobId);
                var jobs = await context.ServiceJobs.AsNoTracking()
                    .Where(j => (exactJobId > 0 && j.Id == exactJobId) ||
                                j.Description.ToLower().Contains(search))
                    .Take(6)
                    .ToListAsync(cancellationToken);

                foreach (var j in jobs)
                {
                    results.Add(new SearchResult
                    {
                        Icon = "S",
                        Title = $"İş #{j.Id}",
                        Subtitle = j.Description.Length > 50 ? j.Description.Substring(0, 50) + "..." : j.Description,
                        Category = GetStatusText(j.Status),
                        CategoryColor = GetStatusColor(j.Status),
                        Id = j.Id,
                        EntityType = "ServiceJob",
                        IsExactCodeMatch = exactJobId > 0 && j.Id == exactJobId
                    });
                }

                // Tedarikçiler (P4A)
                var suppliers = await context.Suppliers.AsNoTracking()
                    .Where(s => !s.IsDeleted &&
                                (s.CompanyName.ToLower().Contains(search) ||
                                 s.Name.ToLower().Contains(search) ||
                                 (s.TaxNumber != "" && s.TaxNumber.Contains(search)) ||
                                 (s.Phone != "" && s.Phone.Contains(search))))
                    .Take(6)
                    .ToListAsync(cancellationToken);

                foreach (var s in suppliers)
                {
                    results.Add(new SearchResult
                    {
                        Icon = "T",
                        Title = string.IsNullOrWhiteSpace(s.CompanyName) ? s.Name : s.CompanyName,
                        Subtitle = s.Phone,
                        Category = "Tedarikçi",
                        CategoryColor = "#00897B",
                        Id = s.Id,
                        EntityType = "Supplier"
                    });
                }

                // Teklifler (P4A)
                var quotes = await context.Quotes.AsNoTracking()
                    .Where(q => q.QuoteNumber.ToLower().Contains(search) ||
                                q.QuoteTitle.ToLower().Contains(search))
                    .Take(6)
                    .ToListAsync(cancellationToken);

                foreach (var q in quotes)
                {
                    results.Add(new SearchResult
                    {
                        Icon = "Q",
                        Title = $"{q.QuoteNumber} — {q.QuoteTitle}",
                        Subtitle = $"{q.GrandTotal:N2} {q.Currency}",
                        Category = "Teklif",
                        CategoryColor = "#5E35B1",
                        Id = q.Id,
                        EntityType = "Quote",
                        IsExactCodeMatch = string.Equals(q.QuoteNumber, query.Trim(), StringComparison.OrdinalIgnoreCase)
                    });
                }

                // Satış Siparişleri (P4A)
                var sales = await context.SalesOrders.AsNoTracking()
                    .Where(o => o.OrderNumber.ToLower().Contains(search) ||
                                o.CustomerName.ToLower().Contains(search))
                    .Take(6)
                    .ToListAsync(cancellationToken);

                foreach (var o in sales)
                {
                    results.Add(new SearchResult
                    {
                        Icon = "$",
                        Title = $"{o.OrderNumber} — {o.CustomerName}",
                        Subtitle = $"{o.TotalAmount:N2} ₺",
                        Category = "Satış",
                        CategoryColor = "#2E7D32",
                        Id = o.Id,
                        EntityType = "SalesOrder",
                        IsExactCodeMatch = string.Equals(o.OrderNumber, query.Trim(), StringComparison.OrdinalIgnoreCase)
                    });
                }
            }
            catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "SearchService.cs"); }

            return results
                .OrderByDescending(r => r.IsExactCodeMatch)
                .Take(boundedMax)
                .ToList();
        }

        private static string GetStatusText(JobStatus status)
        {
            return status switch
            {
                JobStatus.Pending => "Bekliyor",
                JobStatus.InProgress => "Devam Ediyor",
                JobStatus.Completed => "Tamamlandı",
                _ => "Bilinmiyor"
            };
        }

        private static string GetStatusColor(JobStatus status)
        {
            return status switch
            {
                JobStatus.Pending => "#FF9800",
                JobStatus.InProgress => "#2196F3",
                JobStatus.Completed => "#4CAF50",
                _ => "#757575"
            };
        }
    }
}
