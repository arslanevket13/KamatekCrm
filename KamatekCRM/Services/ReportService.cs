using System;
using System.Collections.Generic;
using System.Linq;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.Services;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Rapor oluşturma servisi
    /// </summary>
    public class ReportService
    {
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IPersonalDataProtectionService _personalDataProtection;
        private readonly IAuditTrailService _auditTrail;

        public ReportService(
            IDbContextFactory<AppDbContext> dbContextFactory,
            IPersonalDataProtectionService personalDataProtection,
            IAuditTrailService auditTrail)
        {
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
            _personalDataProtection = personalDataProtection;
            _auditTrail = auditTrail;
        }

        /// <summary>
        /// Satış özet raporu
        /// </summary>
        public ReportResult GetSalesSummaryReport(DateTime? startDate, DateTime? endDate)
        {
            var result = new ReportResult
            {
                Title = "Satış Özet Raporu",
                StartDate = startDate,
                EndDate = endDate,
                Columns = new List<string> { "Tarih", "Satış Sayısı", "Toplam Tutar", "Ortalama" }
            };

            using var context = _dbContextFactory.CreateDbContext();
            var query = context.SalesOrders.AsNoTracking()
                .Where(s => s.Status != SalesOrderStatus.Draft && s.Status != SalesOrderStatus.Cancelled);

            if (startDate.HasValue)
                query = query.Where(s => s.Date >= startDate.Value);
            if (endDate.HasValue)
                query = query.Where(s => s.Date <= endDate.Value);

            var sales = query.ToList();
            var returnsQuery = context.SalesReturns.AsNoTracking();
            if (startDate.HasValue)
                returnsQuery = returnsQuery.Where(item => item.Date >= startDate.Value);
            if (endDate.HasValue)
                returnsQuery = returnsQuery.Where(item => item.Date <= endDate.Value);
            var returns = returnsQuery.ToList();
            var grouped = sales.Select(item => new { Date = item.Date.Date, Amount = item.TotalAmount, Count = 1 })
                .Concat(returns.Select(item => new { Date = item.Date.Date, Amount = -item.TotalAmount, Count = 0 }))
                .GroupBy(item => item.Date)
                .OrderBy(group => group.Key);

            foreach (var group in grouped)
            {
                var total = group.Sum(item => item.Amount);
                var saleCount = group.Sum(item => item.Count);
                result.Rows.Add(new Dictionary<string, object>
                {
                    { "Tarih", group.Key.ToString("dd.MM.yyyy") },
                    { "Satış Sayısı", saleCount },
                    { "Toplam Tutar", total },
                    { "Ortalama", saleCount > 0 ? total / saleCount : 0 }
                });
            }

            result.TotalAmount = sales.Sum(s => s.TotalAmount) - returns.Sum(item => item.TotalAmount);
            result.TotalCount = sales.Count;
            result.Summary = new Dictionary<string, decimal>
            {
                { "Toplam Satış", result.TotalAmount ?? 0 },
                { "Toplam Adet", result.TotalCount }
            };

            return result;
        }

        /// <summary>
        /// Müşteri listesi raporu
        /// </summary>
        public ReportResult GetCustomerListReport()
        {
            WriteAudit(
                AuditActionType.View,
                "CustomerReport",
                description: "Müşteri listesi raporu oluşturuldu; kişisel veri alanları rol politikasına göre işlendi.");
            var result = new ReportResult
            {
                Title = "Müşteri Listesi Raporu",
                Columns = new List<string> { "Müşteri Kodu", "Ad Soyad", "Telefon", "Şehir", "Tip", "Toplam Harcama" }
            };

            using var context = _dbContextFactory.CreateDbContext();
            var customers = context.Customers.ToList();

            foreach (var customer in customers)
            {
                result.Rows.Add(new Dictionary<string, object>
                {
                    { "Müşteri Kodu", customer.CustomerCode },
                    { "Ad Soyad", customer.FullName },
                    { "Telefon", _personalDataProtection.Protect(customer.PhoneNumber, PersonalDataKind.Phone) },
                    { "Şehir", customer.City },
                    { "Tip", customer.Type.ToString() },
                    { "Toplam Harcama", customer.TotalSpent }
                });
            }

            result.TotalCount = customers.Count;
            result.Summary = new Dictionary<string, decimal>
            {
                { "Toplam Müşteri", result.TotalCount },
                { "Toplam Harcama", customers.Sum(c => c.TotalSpent) }
            };

            return result;
        }

        /// <summary>
        /// Stok durumu raporu
        /// </summary>
        public ReportResult GetInventoryReport()
        {
            var result = new ReportResult
            {
                Title = "Stok Durumu Raporu",
                Columns = new List<string> { "Ürün Kodu", "Ürün Adı", "Kategori", "Miktar", "Birim Fiyat", "Toplam Değer" }
            };

            using var context = _dbContextFactory.CreateDbContext();
            var products = context.Products.AsNoTracking().Include(p => p.Category).ToList();
            var inventoryTotals = context.Inventories.AsNoTracking()
                .Where(i => i.ProductId.HasValue)
                .GroupBy(i => i.ProductId!.Value)
                .Select(g => new { ProductId = g.Key, Quantity = g.Sum(i => i.Quantity) })
                .ToDictionary(x => x.ProductId, x => x.Quantity);

            decimal totalInventoryValue = 0m;
            foreach (var product in products)
            {
                inventoryTotals.TryGetValue(product.Id, out var quantity);
                var totalValue = quantity * product.SalePrice;
                totalInventoryValue += totalValue;

                result.Rows.Add(new Dictionary<string, object>
                {
                    { "Ürün Kodu", product.SKU },
                    { "Ürün Adı", product.ProductName },
                    { "Kategori", product.Category?.Name ?? "-" },
                    { "Miktar", quantity },
                    { "Birim Fiyat", product.SalePrice },
                    { "Toplam Değer", totalValue }
                });
            }

            result.TotalCount = products.Count;
            result.TotalAmount = totalInventoryValue;
            result.Summary = new Dictionary<string, decimal>
            {
                { "Toplam Ürün", result.TotalCount },
                { "Toplam Stok Değeri", result.TotalAmount ?? 0 }
            };

            return result;
        }

        /// <summary>
        /// Servis işleri raporu
        /// </summary>
        public ReportResult GetServiceJobsReport(DateTime? startDate, DateTime? endDate)
        {
            var result = new ReportResult
            {
                Title = "Servis İşleri Raporu",
                StartDate = startDate,
                EndDate = endDate,
                Columns = new List<string> { "İş No", "Müşteri", "Teknisyen", "Tarih", "Durum", "Tutar" }
            };

            using var context = _dbContextFactory.CreateDbContext();
            var query = context.ServiceJobs.Include(j => j.Customer).AsQueryable();

            if (startDate.HasValue)
                query = query.Where(j => j.CreatedDate >= startDate.Value);
            if (endDate.HasValue)
                query = query.Where(j => j.CreatedDate <= endDate.Value);

            var jobs = query.ToList();

            foreach (var job in jobs)
            {
                result.Rows.Add(new Dictionary<string, object>
                {
                    { "İş No", $"İŞ-{job.Id}" },
                    { "Müşteri", job.Customer?.FullName ?? "-" },
                    { "Teknisyen", job.AssignedTechnician ?? "-" },
                    { "Tarih", job.CreatedDate.ToString("dd.MM.yyyy") },
                    { "Durum", job.StatusDisplay },
                    { "Tutar", job.Price }
                });
            }

            result.TotalCount = jobs.Count;
            result.TotalAmount = jobs.Sum(j => j.Price);
            result.Summary = new Dictionary<string, decimal>
            {
                { "Toplam İş", result.TotalCount },
                { "Toplam Tutar", result.TotalAmount ?? 0 }
            };

            return result;
        }

        /// <summary>
        /// En çok satan müşteriler
        /// </summary>
        public ReportResult GetTopCustomersReport(int topN = 10)
        {
            WriteAudit(
                AuditActionType.View,
                "CustomerReport",
                description: "En değerli müşteriler raporu oluşturuldu; kişisel veri alanları rol politikasına göre işlendi.");
            var result = new ReportResult
            {
                Title = $"En Çok Harcayan {topN} Müşteri",
                Columns = new List<string> { "Sıra", "Müşteri Kodu", "Ad Soyad", "Telefon", "Toplam Harcama", "Alışveriş Sayısı" }
            };

            using var context = _dbContextFactory.CreateDbContext();
            var customers = context.Customers
                .OrderByDescending(c => c.TotalSpent)
                .Take(topN)
                .ToList();

            int rank = 1;
            foreach (var customer in customers)
            {
                result.Rows.Add(new Dictionary<string, object>
                {
                    { "Sıra", rank++ },
                    { "Müşteri Kodu", customer.CustomerCode },
                    { "Ad Soyad", customer.FullName },
                    { "Telefon", _personalDataProtection.Protect(customer.PhoneNumber, PersonalDataKind.Phone) },
                    { "Toplam Harcama", customer.TotalSpent },
                    { "Alışveriş Sayısı", customer.TotalPurchaseCount }
                });
            }

            result.TotalCount = customers.Count;
            result.TotalAmount = customers.Sum(c => c.TotalSpent);
            result.Summary = new Dictionary<string, decimal>
            {
                { "Toplam", result.TotalAmount ?? 0 }
            };

            return result;
        }

        /// <summary>
        /// Finansal özet raporu
        /// </summary>
        public ReportResult GetFinancialSummaryReport(DateTime? startDate, DateTime? endDate)
        {
            var result = new ReportResult
            {
                Title = "Finansal Özet Raporu",
                StartDate = startDate,
                EndDate = endDate,
                Columns = new List<string> { "Kalem", "Tutar" }
            };

            using var context = _dbContextFactory.CreateDbContext();
            var query = context.CashTransactions.AsQueryable();
            if (startDate.HasValue)
                query = query.Where(t => t.Date >= startDate.Value);
            if (endDate.HasValue)
                query = query.Where(t => t.Date <= endDate.Value);

            var transactions = query.ToList();

            var income = transactions
                .Where(t => FinancialTransactionPolicy.IsCashIncome(t.TransactionType))
                .Sum(t => t.Amount);

            var expense = transactions
                .Where(t => FinancialTransactionPolicy.IsCashExpense(t.TransactionType))
                .Sum(t => t.Amount);

            result.Rows.Add(new Dictionary<string, object> { { "Kalem", "Gelirler" }, { "Tutar", income } });
            result.Rows.Add(new Dictionary<string, object> { { "Kalem", "Giderler" }, { "Tutar", expense } });
            result.Rows.Add(new Dictionary<string, object> { { "Kalem", "Net Kar/Zarar" }, { "Tutar", income - expense } });

            result.Summary = new Dictionary<string, decimal>
            {
                { "Gelir", income },
                { "Gider", expense },
                { "Net", income - expense }
            };

            return result;
        }

        /// <summary>
        /// Raporu UTF-8 BOM, ';' ayırıcılı, RFC-4180 ve Excel formül enjeksiyon korumalı CSV olarak dışa aktarır.
        /// </summary>
        public byte[] ExportToExcel(ReportResult report)
        {
            var sb = new System.Text.StringBuilder();
            var tr = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");
            sb.AppendLine(string.Join(";", report.Columns.Select(KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.EscapeCsvField)));

            foreach (var row in report.Rows)
            {
                var values = report.Columns.Select(col =>
                {
                    if (!row.TryGetValue(col, out var raw) || raw is null)
                        return string.Empty;

                    var text = raw switch
                    {
                        decimal d => d.ToString("N2", tr),
                        double db => db.ToString("N2", tr),
                        DateTime dt => dt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", tr),
                        _ => raw.ToString() ?? string.Empty
                    };
                    return KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.EscapeCsvField(text);
                });
                sb.AppendLine(string.Join(";", values));
            }

            var preamble = System.Text.Encoding.UTF8.GetPreamble();
            var body = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
            var result = new byte[preamble.Length + body.Length];
            Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
            Buffer.BlockCopy(body, 0, result, preamble.Length, body.Length);
            return result;
        }

        private void WriteAudit(
            AuditActionType action,
            string entity,
            string? recordId = null,
            string? description = null)
        {
            var result = _auditTrail.WriteAsync(action, entity, recordId, description).GetAwaiter().GetResult();
            if (result.IsFailure)
                System.Diagnostics.Debug.WriteLine(result.Error);
        }
    }
}
