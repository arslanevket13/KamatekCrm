using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services.Import
{
    /// <summary>
    /// ClosedXML + UTF-8/Win-1254 CSV toplu veri içe aktarma motoru (P4A).
    /// Önizleme %100 salt-okunurdur; aktarım tek transaction + ActivityLog + LAN event yayınlar.
    /// </summary>
    // @anchor: bulk-import-service-p4a
    public sealed class BulkImportService : IBulkImportService
    {
        private static readonly CultureInfo TrCulture = CultureInfo.GetCultureInfo("tr-TR");
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

        public BulkImportService(IDbContextFactory<AppDbContext> dbContextFactory)
        {
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        }

        public IReadOnlyList<string> GetExpectedFields(BulkImportTarget target) => target switch
        {
            BulkImportTarget.Customers => ["FullName", "PhoneNumber", "Email", "City", "TaxNumber"],
            BulkImportTarget.Suppliers => ["CompanyName", "Phone", "Email", "TaxNumber", "Address"],
            BulkImportTarget.Products => ["SKU", "Barcode", "ProductName", "PurchasePrice", "SalePrice"],
            BulkImportTarget.OpeningStock => ["SKU", "Quantity", "Note"],
            _ => []
        };

        public async Task<Result<string>> GenerateSampleTemplateAsync(
            BulkImportTarget target,
            string outputPath,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
                return Result.Failure<string>("Hedef dosya yolu boş olamaz.");

            try
            {
                await Task.Run(() =>
                {
                    var dir = Path.GetDirectoryName(outputPath);
                    if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

                    using var wb = new XLWorkbook();
                    var ws = wb.Worksheets.Add(target.ToString());
                    var fields = GetExpectedFields(target);

                    for (int c = 0; c < fields.Count; c++)
                    {
                        var cell = ws.Cell(1, c + 1);
                        cell.Value = fields[c];
                        cell.Style.Font.Bold = true;
                    }

                    string[] row2 = target switch
                    {
                        BulkImportTarget.Customers => ["Örnek Müşteri Ltd.", "05321234567", "info@ornek.com", "Eskişehir", "1234567890"],
                        BulkImportTarget.Suppliers => ["Örnek Tedarikçi A.Ş.", "02121234567", "satis@tedarik.com", "9876543210", "İstanbul"],
                        BulkImportTarget.Products => ["PRD-001", "8690000000012", "Örnek Güvenlik Kamerası", "1250,00", "1850,00"],
                        BulkImportTarget.OpeningStock => ["PRD-001", "25", "Açılış sayımı"],
                        _ => []
                    };

                    for (int c = 0; c < row2.Length; c++)
                        ws.Cell(2, c + 1).Value = row2[c];

                    ws.Columns().AdjustToContents();
                    wb.SaveAs(outputPath);
                }, ct);

                return Result.Success(outputPath);
            }
            catch (Exception ex)
            {
                return Result.Failure<string>($"Şablon oluşturulamadı: {ex.Message}");
            }
        }

        public async Task<Result<BulkImportPreviewResult>> PreviewAsync(
            BulkImportTarget target,
            string filePath,
            IReadOnlyDictionary<string, string>? customMapping = null,
            BulkImportDuplicatePolicy duplicatePolicy = BulkImportDuplicatePolicy.Skip,
            CancellationToken ct = default)
        {
            var tableRes = await ReadTableAsync(filePath, ct);
            if (tableRes.IsFailure || tableRes.Value.Columns is null || tableRes.Value.Rows is null)
                return Result.Failure<BulkImportPreviewResult>(tableRes.Error ?? "Dosya okunamadı.");

            var (columns, rows) = tableRes.Value;
            var mapping = customMapping is not null && customMapping.Count > 0
                ? new Dictionary<string, string>(customMapping, StringComparer.OrdinalIgnoreCase)
                : SuggestMapping(target, columns);

            var errors = new List<BulkImportRowError>();
            var previewRows = new List<BulkImportPreviewRow>(Math.Min(100, rows.Count));
            int validNew = 0, validUpdate = 0, skipped = 0;

            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

            var existingKeys = await LoadExistingKeysAsync(ctx, target, ct);

            for (int i = 0; i < rows.Count; i++)
            {
                int rowNum = i + 2;
                var row = rows[i];

                string keyVal = target switch
                {
                    BulkImportTarget.Customers => GetCell(row, mapping, "PhoneNumber").Length > 0 ? GetCell(row, mapping, "PhoneNumber") : GetCell(row, mapping, "FullName"),
                    BulkImportTarget.Suppliers => GetCell(row, mapping, "TaxNumber").Length > 0 ? GetCell(row, mapping, "TaxNumber") : GetCell(row, mapping, "CompanyName"),
                    _ => GetCell(row, mapping, "SKU")
                };

                string primary = target switch
                {
                    BulkImportTarget.Customers => GetCell(row, mapping, "FullName"),
                    BulkImportTarget.Suppliers => GetCell(row, mapping, "CompanyName"),
                    _ => GetCell(row, mapping, "ProductName")
                };

                if (string.IsNullOrWhiteSpace(keyVal) || (target != BulkImportTarget.OpeningStock && string.IsNullOrWhiteSpace(primary)))
                {
                    errors.Add(new BulkImportRowError(rowNum, "Zorunlu Alan", "Anahtar veya isim boş.", keyVal));
                    if (previewRows.Count < 100)
                        previewRows.Add(new BulkImportPreviewRow(rowNum, "Error", keyVal, primary, "", "Zorunlu alan eksik"));
                    continue;
                }

                bool exists = existingKeys.Contains(keyVal.Trim());
                string status;
                if (target == BulkImportTarget.OpeningStock)
                {
                    if (!exists)
                    {
                        errors.Add(new BulkImportRowError(rowNum, "SKU", "Ürün bulunamadı.", keyVal));
                        status = "Error";
                    }
                    else if (!int.TryParse(GetCell(row, mapping, "Quantity"), out var qty) || qty < 0)
                    {
                        errors.Add(new BulkImportRowError(rowNum, "Quantity", "Geçersiz miktar.", GetCell(row, mapping, "Quantity")));
                        status = "Error";
                    }
                    else
                    {
                        validUpdate++;
                        status = "Update";
                    }
                }
                else if (exists)
                {
                    if (duplicatePolicy == BulkImportDuplicatePolicy.Update)
                    {
                        validUpdate++;
                        status = "Update";
                    }
                    else
                    {
                        skipped++;
                        status = "Skip";
                    }
                }
                else
                {
                    validNew++;
                    status = "New";
                }

                if (previewRows.Count < 100)
                    previewRows.Add(new BulkImportPreviewRow(rowNum, status, keyVal, primary, ""));
            }

            return Result.Success(new BulkImportPreviewResult(
                target, columns, mapping, rows.Count, validNew, validUpdate, skipped, errors.Count, previewRows, errors));
        }

        public async Task<Result<BulkImportCommitResult>> CommitAsync(
            BulkImportTarget target,
            string filePath,
            IReadOnlyDictionary<string, string> mapping,
            BulkImportDuplicatePolicy duplicatePolicy,
            string actorName,
            CancellationToken ct = default)
        {
            var tableRes = await ReadTableAsync(filePath, ct);
            if (tableRes.IsFailure || tableRes.Value.Columns is null || tableRes.Value.Rows is null)
                return Result.Failure<BulkImportCommitResult>(tableRes.Error ?? "Dosya okunamadı.");

            var (_, rows) = tableRes.Value;
            var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();
            var nowUtc = DateTime.UtcNow;
            var errors = new List<BulkImportRowError>();
            int inserted = 0, updated = 0, skipped = 0;

            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
            return await ctx.ExecuteInTransactionAsync(async tx =>
            {
                try
                {
                for (int i = 0; i < rows.Count; i++)
                {
                    int rowNum = i + 2;
                    var row = rows[i];

                    if (target == BulkImportTarget.Customers)
                    {
                        var name = GetCell(row, mapping, "FullName");
                        var phone = GetCell(row, mapping, "PhoneNumber");
                        if (string.IsNullOrWhiteSpace(name)) { errors.Add(new BulkImportRowError(rowNum, "FullName", "Ad soyad boş.", "")); continue; }

                        var existing = !string.IsNullOrWhiteSpace(phone)
                            ? await ctx.Customers.FirstOrDefaultAsync(c => c.PhoneNumber == phone, ct)
                            : await ctx.Customers.FirstOrDefaultAsync(c => c.FullName == name, ct);

                        if (existing is not null)
                        {
                            if (duplicatePolicy == BulkImportDuplicatePolicy.Skip) { skipped++; continue; }
                            existing.FullName = name;
                            existing.Email = GetCell(row, mapping, "Email");
                            existing.City = GetCell(row, mapping, "City");
                            existing.TaxNumber = GetCell(row, mapping, "TaxNumber");
                            updated++;
                        }
                        else
                        {
                            ctx.Customers.Add(new Customer
                            {
                                FullName = name,
                                PhoneNumber = phone,
                                Email = GetCell(row, mapping, "Email"),
                                City = GetCell(row, mapping, "City"),
                                TaxNumber = GetCell(row, mapping, "TaxNumber"),
                                CreatedDate = nowUtc
                            });
                            inserted++;
                        }
                    }
                    else if (target == BulkImportTarget.Suppliers)
                    {
                        var name = GetCell(row, mapping, "CompanyName");
                        var tax = GetCell(row, mapping, "TaxNumber");
                        if (string.IsNullOrWhiteSpace(name)) { errors.Add(new BulkImportRowError(rowNum, "CompanyName", "Firma adı boş.", "")); continue; }

                        var existing = !string.IsNullOrWhiteSpace(tax)
                            ? await ctx.Suppliers.FirstOrDefaultAsync(s => s.TaxNumber == tax && !s.IsDeleted, ct)
                            : await ctx.Suppliers.FirstOrDefaultAsync(s => s.CompanyName == name && !s.IsDeleted, ct);

                        if (existing is not null)
                        {
                            if (duplicatePolicy == BulkImportDuplicatePolicy.Skip) { skipped++; continue; }
                            existing.CompanyName = name;
                            existing.Name = name;
                            existing.Phone = GetCell(row, mapping, "Phone");
                            existing.Email = GetCell(row, mapping, "Email");
                            existing.Address = GetCell(row, mapping, "Address");
                            updated++;
                        }
                        else
                        {
                            ctx.Suppliers.Add(new Supplier
                            {
                                Name = name,
                                CompanyName = name,
                                Phone = GetCell(row, mapping, "Phone"),
                                Email = GetCell(row, mapping, "Email"),
                                TaxNumber = tax,
                                Address = GetCell(row, mapping, "Address"),
                                IsActive = true
                            });
                            inserted++;
                        }
                    }
                    else if (target == BulkImportTarget.Products)
                    {
                        var sku = GetCell(row, mapping, "SKU");
                        var name = GetCell(row, mapping, "ProductName");
                        if (string.IsNullOrWhiteSpace(sku) || string.IsNullOrWhiteSpace(name))
                        {
                            errors.Add(new BulkImportRowError(rowNum, "SKU/ProductName", "SKU veya ürün adı boş.", sku));
                            continue;
                        }

                        var existing = await ctx.Products.FirstOrDefaultAsync(p => p.SKU == sku && !p.IsDeleted, ct);
                        decimal purchasePrice = ParseDecimal(GetCell(row, mapping, "PurchasePrice"));
                        decimal salePrice = ParseDecimal(GetCell(row, mapping, "SalePrice"));

                        if (existing is not null)
                        {
                            if (duplicatePolicy == BulkImportDuplicatePolicy.Skip) { skipped++; continue; }
                            existing.ProductName = name;
                            existing.Barcode = GetCell(row, mapping, "Barcode");
                            if (purchasePrice > 0m) existing.PurchasePrice = purchasePrice;
                            if (salePrice > 0m) existing.SalePrice = salePrice;
                            updated++;
                        }
                        else
                        {
                            ctx.Products.Add(new Product
                            {
                                SKU = sku,
                                Barcode = GetCell(row, mapping, "Barcode"),
                                ProductName = name,
                                PurchasePrice = purchasePrice,
                                AverageCost = purchasePrice,
                                SalePrice = salePrice
                            });
                            inserted++;
                        }
                    }
                    else if (target == BulkImportTarget.OpeningStock)
                    {
                        var sku = GetCell(row, mapping, "SKU");
                        if (!int.TryParse(GetCell(row, mapping, "Quantity"), out var qty) || qty < 0)
                        {
                            errors.Add(new BulkImportRowError(rowNum, "Quantity", "Geçersiz miktar.", GetCell(row, mapping, "Quantity")));
                            continue;
                        }

                        var product = await ctx.Products.FirstOrDefaultAsync(p => p.SKU == sku && !p.IsDeleted, ct);
                        if (product is null)
                        {
                            errors.Add(new BulkImportRowError(rowNum, "SKU", "Ürün bulunamadı.", sku));
                            continue;
                        }

                        product.TotalStockQuantity = qty;
                        ctx.StockTransactions.Add(new StockTransaction
                        {
                            ProductId = product.Id,
                            Quantity = qty,
                            TransactionType = StockTransactionType.OpeningStock,
                            Date = nowUtc,
                            Description = string.IsNullOrWhiteSpace(GetCell(row, mapping, "Note"))
                                ? "Toplu Excel açılış stoku"
                                : GetCell(row, mapping, "Note")
                        });
                        updated++;
                    }
                }

                ctx.ActivityLogs.Add(new ActivityLog
                {
                    Action = "Create",
                    ActionType = "Create",
                    EntityName = $"BulkImport:{target}",
                    RecordId = rows.Count.ToString(),
                    ReferenceId = Path.GetFileName(filePath),
                    Description = $"Toplu içe aktarım ({target}): +{inserted} yeni, ~{updated} güncellendi, -{skipped} atlandı, !{errors.Count} hata.",
                    Username = actor,
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await ctx.SaveChangesAsync(ct);
                if (tx is not null) await tx.CommitAsync(ct);

                var scope = target switch
                {
                    BulkImportTarget.Customers => "Customer",
                    BulkImportTarget.Suppliers => "Suppliers",
                    _ => "Inventory"
                };
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent(scope));

                return Result.Success(new BulkImportCommitResult(target, inserted, updated, skipped, errors.Count, errors));
            }
            catch (Exception ex)
            {
                if (tx is not null) await tx.RollbackAsync(ct);
                return Result.Failure<BulkImportCommitResult>($"Toplu içe aktarım başarısız: {ex.Message}");
            }
            }, cancellationToken: ct);
        }

        public async Task<Result<string>> ExportErrorsCsvAsync(
            IReadOnlyList<BulkImportRowError> errors,
            string outputPath,
            CancellationToken ct = default)
        {
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("Satir;Alan;Hata;Deger");
                foreach (var e in errors)
                {
                    sb.AppendLine($"{e.RowNumber};{FinanceCsvExporter.EscapeCsvField(e.Field)};{FinanceCsvExporter.EscapeCsvField(e.Message)};{FinanceCsvExporter.EscapeCsvField(e.RawValue)}");
                }
                var dir = Path.GetDirectoryName(outputPath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                await File.WriteAllTextAsync(outputPath, sb.ToString(), new UTF8Encoding(true), ct);
                return Result.Success(outputPath);
            }
            catch (Exception ex)
            {
                return Result.Failure<string>($"Hata raporu yazılamadı: {ex.Message}");
            }
        }

        private static async Task<Result<(List<string> Columns, List<Dictionary<string, string>> Rows)>> ReadTableAsync(
            string filePath, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return Result.Failure<(List<string>, List<Dictionary<string, string>>)>("Dosya bulunamadı.");

            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            if (ext == ".xlsx")
            {
                return await Task.Run(() =>
                {
                    using var wb = new XLWorkbook(filePath);
                    var ws = wb.Worksheets.FirstOrDefault();
                    if (ws is null) return Result.Failure<(List<string>, List<Dictionary<string, string>>)>("Excel sayfası boş.");

                    var range = ws.RangeUsed();
                    if (range is null) return Result.Failure<(List<string>, List<Dictionary<string, string>>)>("Excel dosyasında veri yok.");

                    var headerRow = range.FirstRow();
                    var cols = headerRow.Cells().Select(c => c.GetString().Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList();
                    var rows = new List<Dictionary<string, string>>();

                    foreach (var r in range.RowsUsed().Skip(1))
                    {
                        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        for (int c = 0; c < cols.Count; c++)
                            dict[cols[c]] = r.Cell(c + 1).GetString().Trim();
                        rows.Add(dict);
                    }

                    return Result.Success((cols, rows));
                }, ct);
            }

            if (ext == ".csv")
            {
                var lines = await File.ReadAllLinesAsync(filePath, Encoding.UTF8, ct);
                if (lines.Length == 0)
                    return Result.Failure<(List<string>, List<Dictionary<string, string>>)>("CSV dosyası boş.");

                var delim = lines[0].Contains(';') ? ';' : ',';
                var cols = lines[0].TrimStart('\uFEFF').Split(delim).Select(x => x.Trim().Trim('"')).ToList();
                var rows = new List<Dictionary<string, string>>();

                for (int i = 1; i < lines.Length; i++)
                {
                    if (string.IsNullOrWhiteSpace(lines[i])) continue;
                    var vals = lines[i].Split(delim);
                    var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int c = 0; c < cols.Count; c++)
                        dict[cols[c]] = c < vals.Length ? vals[c].Trim().Trim('"') : string.Empty;
                    rows.Add(dict);
                }

                return Result.Success((cols, rows));
            }

            return Result.Failure<(List<string>, List<Dictionary<string, string>>)>("Yalnızca .xlsx ve .csv desteklenir.");
        }

        private Dictionary<string, string> SuggestMapping(BulkImportTarget target, IReadOnlyList<string> columns)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var expected in GetExpectedFields(target))
            {
                var exact = columns.FirstOrDefault(c => string.Equals(c, expected, StringComparison.OrdinalIgnoreCase));
                if (exact is not null) { map[expected] = exact; continue; }
                var partial = columns.FirstOrDefault(c => c.Contains(expected, StringComparison.OrdinalIgnoreCase));
                if (partial is not null) map[expected] = partial;
            }
            return map;
        }

        private static async Task<HashSet<string>> LoadExistingKeysAsync(AppDbContext ctx, BulkImportTarget target, CancellationToken ct)
        {
            return target switch
            {
                BulkImportTarget.Customers => (await ctx.Customers.AsNoTracking().Select(c => c.PhoneNumber ?? c.FullName).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase),
                BulkImportTarget.Suppliers => (await ctx.Suppliers.AsNoTracking().Where(s => !s.IsDeleted).Select(s => s.TaxNumber != "" ? s.TaxNumber : s.CompanyName).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase),
                _ => (await ctx.Products.AsNoTracking().Where(p => !p.IsDeleted).Select(p => p.SKU).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase)
            };
        }

        private static string GetCell(Dictionary<string, string> row, IReadOnlyDictionary<string, string> mapping, string field)
        {
            if (mapping.TryGetValue(field, out var colName) && row.TryGetValue(colName, out var val))
                return val ?? string.Empty;
            return row.TryGetValue(field, out var direct) ? direct ?? string.Empty : string.Empty;
        }

        private static decimal ParseDecimal(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0m;
            if (decimal.TryParse(raw, NumberStyles.Any, TrCulture, out var tr)) return Math.Max(0m, tr);
            if (decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var inv)) return Math.Max(0m, inv);
            return 0m;
        }
    }
}
