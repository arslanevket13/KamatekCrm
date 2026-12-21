using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: su3a-u07-bank-csv-matcher-service
public sealed class BankCsvMatcherService : IBankCsvMatcherService
{
    private static readonly TimeSpan TurkeyOffset = TimeSpan.FromHours(3);
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService? _auth;
    private readonly IWorkstationDataChangeNotifier? _notifier;

    public BankCsvMatcherService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService? auth = null,
        IWorkstationDataChangeNotifier? notifier = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _auth = auth;
        _notifier = notifier;
    }

    public async Task<Result<BankCsvPreviewResultDto>> PreviewBankCsvAsync(
        string filePath,
        int bankAccountId,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return Result.Failure<BankCsvPreviewResultDto>("Geçerli bir CSV dosyası seçilmelidir.");

        if (_auth is not null && !_auth.IsAuthorized(ApplicationPermission.ViewFinance))
            return Result.Failure<BankCsvPreviewResultDto>("Banka ekstresi okuma yetkiniz bulunmuyor.");

        var bytes = await File.ReadAllBytesAsync(filePath, ct);
        var fileHash = ComputeSha256Hex(bytes);
        var text = DecodeTurkishCsv(bytes);
        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2)
            return Result.Failure<BankCsvPreviewResultDto>("CSV dosyasında veri satırı bulunamadı.");

        var delimiter = lines[0].Count(c => c == ';') >= lines[0].Count(c => c == ',') ? ';' : ',';
        var parsedRows = new List<(int Index, DateTime DateLocal, decimal Amount, string Desc, string Hash)>();

        for (var i = 1; i < lines.Length && parsedRows.Count < 2000; i++)
        {
            var cols = SplitCsvLine(lines[i], delimiter);
            if (cols.Count < 3) continue;

            if (!TryParseTrDate(cols[0], out var dateLocal)) continue;
            if (!TryParseTrAmount(cols[1], out var amount) || amount == 0m) continue;
            var desc = cols[2].Trim();
            if (desc.Length > 280) desc = desc[..280];

            var hashInput = $"{bankAccountId}|{dateLocal:yyyy-MM-dd}|{amount:F2}|{desc.ToUpperInvariant()}";
            var rowHash = ComputeSha256Hex(Encoding.UTF8.GetBytes(hashInput));
            parsedRows.Add((i, dateLocal, amount, desc, rowHash));
        }

        if (parsedRows.Count == 0)
            return Result.Failure<BankCsvPreviewResultDto>("CSV satırları tarih/tutar/açıklama biçiminde ayrıştırılamadı.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var rowHashes = parsedRows.Select(r => r.Hash).ToList();
        var existingHashes = await ctx.BankStatementImportLines.AsNoTracking()
            .Where(l => rowHashes.Contains(l.RowHashSha256))
            .Select(l => l.RowHashSha256)
            .ToHashSetAsync(ct);

        var openDebts = await ctx.Transactions.AsNoTracking()
            .Where(t => !t.IsReversed && t.Type == TransactionType.Debt && t.RemainingAmount > 0m)
            .Select(t => new { t.Id, t.RemainingAmount, t.DueDateUtc, Name = t.Customer != null ? t.Customer.FullName : "", t.InvoiceNo })
            .Take(1000)
            .ToListAsync(ct);

        var previewRows = new List<BankCsvPreviewRowDto>();
        int exact = 0, probable = 0, already = 0;

        foreach (var row in parsedRows)
        {
            var isDup = existingHashes.Contains(row.Hash);
            if (isDup) already++;

            string matchType = "Unmatched";
            int? entityId = null;
            string? label = null;

            if (row.Amount > 0m)
            {
                var exactMatch = openDebts.FirstOrDefault(d =>
                    Math.Abs(d.RemainingAmount - row.Amount) < 0.01m
                    && ((!string.IsNullOrWhiteSpace(d.Name) && row.Desc.Contains(d.Name, StringComparison.OrdinalIgnoreCase))
                        || (!string.IsNullOrWhiteSpace(d.InvoiceNo) && row.Desc.Contains(d.InvoiceNo, StringComparison.OrdinalIgnoreCase))));

                if (exactMatch is not null)
                {
                    matchType = "Exact";
                    entityId = exactMatch.Id;
                    label = $"{exactMatch.Name} ({exactMatch.RemainingAmount:N2} ₺)";
                    exact++;
                }
                else
                {
                    var probMatch = openDebts.FirstOrDefault(d =>
                        Math.Abs(d.RemainingAmount - row.Amount) < 0.01m
                        && (!d.DueDateUtc.HasValue || Math.Abs((d.DueDateUtc.Value.ToLocalTime().Date - row.DateLocal.Date).TotalDays) <= 3));
                    if (probMatch is not null)
                    {
                        matchType = "Probable";
                        entityId = probMatch.Id;
                        label = $"{probMatch.Name} ({probMatch.RemainingAmount:N2} ₺)";
                        probable++;
                    }
                }
            }

            previewRows.Add(new BankCsvPreviewRowDto(
                row.Index, row.Hash, row.DateLocal, row.Amount, row.Desc, isDup, matchType, entityId, label));
        }

        return Result.Success(new BankCsvPreviewResultDto(
            Path.GetFileName(filePath),
            fileHash,
            previewRows.Count,
            exact,
            probable,
            already,
            previewRows));
    }

    public async Task<Result<int>> ApplyMatchedBankRowsAsync(
        ApplyBankMatchesRequest request,
        string actorName,
        CancellationToken ct = default)
    {
        if (_auth is not null && !_auth.IsAuthorized(ApplicationPermission.ViewFinance))
            return Result.Failure<int>("Banka mutabakatı işleme yetkiniz bulunmuyor.");

        if (request.SelectedRows is null || request.SelectedRows.Count == 0)
            return Result.Failure<int>("İşlenecek satır seçilmedi.");

        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        return await ctx.ExecuteInTransactionAsync(async _ =>
        {
            var hashes = request.SelectedRows.Select(r => r.RowHashSha256).Distinct().ToList();
            var alreadyApplied = await ctx.BankStatementImportLines
                .Where(l => hashes.Contains(l.RowHashSha256))
                .Select(l => l.RowHashSha256)
                .ToHashSetAsync(ct);

            var toApply = request.SelectedRows.Where(r => !alreadyApplied.Contains(r.RowHashSha256)).ToList();
            if (toApply.Count == 0)
                return Result.Success(0);

            var header = new BankStatementImport
            {
                FileName = request.FileName,
                FileHashSha256 = request.FileHashSha256,
                BankAccountId = request.BankAccountId,
                ImportedAtUtc = nowUtc,
                ImportedBy = actor,
                TotalRows = request.SelectedRows.Count,
                MatchedRows = toApply.Count(r => r.MatchType != "Unmatched"),
                AppliedRows = toApply.Count
            };
            ctx.BankStatementImports.Add(header);
            await ctx.SaveChangesAsync(ct);

            foreach (var line in toApply)
            {
                var dateUtc = DateTime.SpecifyKind(line.TransactionDateLocal.Date - TurkeyOffset, DateTimeKind.Utc);
                ctx.BankStatementImportLines.Add(new BankStatementImportLine
                {
                    BankStatementImportId = header.Id,
                    RowHashSha256 = line.RowHashSha256,
                    TransactionDateUtc = dateUtc,
                    Amount = line.Amount,
                    Description = line.Description.Length > 300 ? line.Description[..300] : line.Description,
                    MatchType = line.MatchType,
                    MatchedEntityId = line.MatchedEntityId,
                    AppliedAtUtc = nowUtc
                });

                ctx.CashTransactions.Add(new CashTransaction
                {
                    Amount = Math.Abs(line.Amount),
                    Date = dateUtc,
                    TransactionType = line.Amount >= 0m ? CashTransactionType.TransferIncome : CashTransactionType.TransferExpense,
                    PaymentMethod = PaymentMethod.BankTransfer,
                    Description = $"Banka Mutabakat: {line.Description}",
                    Category = "Banka Mutabakat",
                    ReferenceNumber = line.RowHashSha256[..12],
                    AccountId = request.BankAccountId > 0 ? request.BankAccountId : null,
                    CreatedBy = actor,
                    CreatedAt = nowUtc,
                    SourceModule = "BankCsvMatcher",
                    SourceEntityId = header.Id
                });
            }

            ctx.ActivityLogs.Add(new ActivityLog
            {
                Username = actor,
                ActionType = "BankReconcile",
                Action = "Banka CSV Mutabakatı",
                EntityName = "BankStatementImport",
                RecordId = header.Id.ToString(),
                Description = $"{toApply.Count} banka hareketi işlendi ({header.FileName}).",
                Timestamp = nowUtc
            });

            await ctx.SaveChangesAsync(ct);
            _notifier?.NotifyChanged("Finance", header.Id);
            _notifier?.NotifyChanged("Customers", null);
            return Result.Success(toApply.Count);
        }, cancellationToken: ct);
    }

    public async Task<Result<IReadOnlyList<RecurringExpenseDriftDto>>> GetRecurringExpenseDriftAsync(CancellationToken ct = default)
    {
        var canViewCost = _auth?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;
        var canViewFinance = _auth?.IsAuthorized(ApplicationPermission.ViewFinance) ?? false;
        if (!canViewFinance)
            return Result.Failure<IReadOnlyList<RecurringExpenseDriftDto>>("Sabit gider sapma analizi için Finans yetkisi gereklidir.");

        var nowLocal = DateTime.UtcNow.Add(TurkeyOffset).Date;
        var monthStartLocal = new DateTime(nowLocal.Year, nowLocal.Month, 1);
        var monthStartUtc = DateTime.SpecifyKind(monthStartLocal - TurkeyOffset, DateTimeKind.Utc);
        var threeMonthsStartUtc = DateTime.SpecifyKind(monthStartLocal.AddMonths(-3) - TurkeyOffset, DateTimeKind.Utc);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var recurring = await ctx.RecurringExpenses.AsNoTracking()
            .Where(r => r.IsActive)
            .Select(r => new { r.Id, r.Title, r.Category, r.Amount })
            .ToListAsync(ct);

        var curByCat = await ctx.CashTransactions.AsNoTracking()
            .Where(c => !c.IsReversed && c.Date >= monthStartUtc
                        && (c.TransactionType == CashTransactionType.Expense
                            || c.TransactionType == CashTransactionType.CashExpense
                            || c.TransactionType == CashTransactionType.CardExpense
                            || c.TransactionType == CashTransactionType.TransferExpense))
            .GroupBy(c => c.Category)
            .Select(g => new { Cat = g.Key, Total = g.Sum(x => x.Amount) })
            .ToDictionaryAsync(x => x.Cat, x => x.Total, ct);

        var priorByCat = await ctx.CashTransactions.AsNoTracking()
            .Where(c => !c.IsReversed && c.Date >= threeMonthsStartUtc && c.Date < monthStartUtc
                        && (c.TransactionType == CashTransactionType.Expense
                            || c.TransactionType == CashTransactionType.CashExpense
                            || c.TransactionType == CashTransactionType.CardExpense
                            || c.TransactionType == CashTransactionType.TransferExpense))
            .GroupBy(c => c.Category)
            .Select(g => new { Cat = g.Key, Avg = g.Sum(x => x.Amount) / 3m })
            .ToDictionaryAsync(x => x.Cat, x => x.Avg, ct);

        var list = recurring.Select(r =>
        {
            curByCat.TryGetValue(r.Category, out var cur);
            priorByCat.TryGetValue(r.Category, out var avg);
            var drift = avg > 0m ? Math.Round(((cur - avg) / avg) * 100m, 1) : 0m;
            return new RecurringExpenseDriftDto(
                r.Id, r.Title, r.Category,
                canViewCost ? cur : 0m,
                canViewCost ? Math.Round(avg, 2) : 0m,
                canViewCost ? drift : 0m,
                avg > 0m && drift > 15m,
                !canViewCost);
        }).OrderByDescending(x => x.DriftPercent).ToList();

        return Result.Success<IReadOnlyList<RecurringExpenseDriftDto>>(list);
    }

    public async Task<Result<DailyBreakEvenStatusDto>> GetDailyBreakEvenStatusAsync(
        DateTime? localDate = null,
        CancellationToken ct = default)
    {
        var canViewCost = _auth?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;
        var canViewFinance = _auth?.IsAuthorized(ApplicationPermission.ViewFinance) ?? false;
        var targetLocal = (localDate ?? DateTime.UtcNow.Add(TurkeyOffset)).Date;
        var startUtc = DateTime.SpecifyKind(targetLocal - TurkeyOffset, DateTimeKind.Utc);
        var endUtc = startUtc.AddDays(1);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var sales = await ctx.SalesOrders.AsNoTracking()
            .Where(s => s.Date >= startUtc && s.Date < endUtc)
            .SumAsync(s => (decimal?)s.TotalAmount, ct) ?? 0m;
        var returns = await ctx.SalesReturns.AsNoTracking()
            .Where(r => r.Date >= startUtc && r.Date < endUtc && r.Status == ReturnStatus.Completed)
            .SumAsync(r => (decimal?)r.TotalAmount, ct) ?? 0m;
        var netRev = Math.Max(0m, sales - returns);

        if (!canViewCost || !canViewFinance)
        {
            return Result.Success(new DailyBreakEvenStatusDto(targetLocal, netRev, null, null, null, null, false, true));
        }

        var monthlyFixed = await ctx.RecurringExpenses.AsNoTracking()
            .Where(r => r.IsActive)
            .SumAsync(r => (decimal?)r.Amount, ct) ?? 0m;
        var dailyFixed = Math.Round(monthlyFixed / 30m, 2);
        const decimal avgMarginPct = 28m;
        var requiredRev = dailyFixed > 0m ? Math.Round(dailyFixed / (avgMarginPct / 100m), 2) : 0m;
        var progress = requiredRev > 0m ? Math.Min(200m, Math.Round((netRev / requiredRev) * 100m, 1)) : 100m;

        return Result.Success(new DailyBreakEvenStatusDto(
            targetLocal, netRev, dailyFixed, avgMarginPct, requiredRev, progress, requiredRev <= 0m || netRev >= requiredRev, false));
    }

    public async Task<Result<string>> ExportMonthEndAccountantZipAsync(
        int year,
        int month,
        string outputPath,
        string actorName,
        CancellationToken ct = default)
    {
        if (_auth is not null && (!_auth.IsAuthorized(ApplicationPermission.ViewFinance) || !_auth.IsAuthorized(ApplicationPermission.ViewCosts)))
            return Result.Failure<string>("Ay sonu muhasebeci paketi için Finans ve Maliyet yetkisi gereklidir.");

        var startLocal = new DateTime(year, month, 1);
        var endLocal = startLocal.AddMonths(1);
        var startUtc = DateTime.SpecifyKind(startLocal - TurkeyOffset, DateTimeKind.Utc);
        var endUtc = DateTime.SpecifyKind(endLocal - TurkeyOffset, DateTimeKind.Utc);

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(outputPath)) File.Delete(outputPath);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var sales = await ctx.SalesOrders.AsNoTracking()
            .Where(s => s.Date >= startUtc && s.Date < endUtc)
            .Select(s => new { s.OrderNumber, s.Date, s.CustomerName, s.SubTotal, s.TaxTotal, s.TotalAmount, s.PaymentMethod })
            .Take(10000)
            .ToListAsync(ct);

        var returns = await ctx.SalesReturns.AsNoTracking()
            .Where(r => r.Date >= startUtc && r.Date < endUtc)
            .Select(r => new { r.ReturnNumber, r.Date, r.TotalAmount, r.Reason })
            .Take(5000)
            .ToListAsync(ct);

        var expenses = await ctx.CashTransactions.AsNoTracking()
            .Where(c => !c.IsReversed && c.Date >= startUtc && c.Date < endUtc)
            .Select(c => new { c.Date, c.TransactionType, c.Category, c.Description, c.Amount })
            .Take(10000)
            .ToListAsync(ct);

        using (var zip = ZipFile.Open(outputPath, ZipArchiveMode.Create))
        {
            var sbSales = new StringBuilder("BelgeNo;Tarih;Musteri;AraToplam;KDV;GenelToplam;Odeme\n");
            foreach (var s in sales)
                sbSales.AppendLine($"{SafeCsv(s.OrderNumber)};{s.Date.ToLocalTime():dd.MM.yyyy HH:mm};{SafeCsv(s.CustomerName)};{s.SubTotal:F2};{s.TaxTotal:F2};{s.TotalAmount:F2};{SafeCsv(s.PaymentMethod)}");
            WriteZipUtf8Bom(zip, "Satislar.csv", sbSales.ToString());

            var sbRet = new StringBuilder("IadeNo;Tarih;Tutar;Neden\n");
            foreach (var r in returns)
                sbRet.AppendLine($"{SafeCsv(r.ReturnNumber)};{r.Date.ToLocalTime():dd.MM.yyyy HH:mm};{r.TotalAmount:F2};{SafeCsv(r.Reason)}");
            WriteZipUtf8Bom(zip, "Iadeler.csv", sbRet.ToString());

            var sbExp = new StringBuilder("Tarih;Tur;Kategori;Aciklama;Tutar\n");
            foreach (var e in expenses)
                sbExp.AppendLine($"{e.Date.ToLocalTime():dd.MM.yyyy HH:mm};{e.TransactionType};{SafeCsv(e.Category)};{SafeCsv(e.Description)};{e.Amount:F2}");
            WriteZipUtf8Bom(zip, "KasaHareketleri.csv", sbExp.ToString());

            var readme = $"KamatekCRM Ay Sonu Muhasebeci Paketi ({year}-{month:D2})\nOlusturan: {actorName}\nSatis satiri: {sales.Count}\nIade satiri: {returns.Count}\nKasa satiri: {expenses.Count}\nTarih (UTC): {DateTime.UtcNow:O}";
            WriteZipUtf8Bom(zip, "README.txt", readme);
        }

        return Result.Success(outputPath);
    }

    private static void WriteZipUtf8Bom(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.Write(content);
    }

    private static string SafeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var clean = value.Replace(';', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (clean.Length > 0 && (clean[0] is '=' or '+' or '-' or '@'))
            clean = "'" + clean;
        return clean;
    }

    private static string ComputeSha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string DecodeTurkishCsv(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1254).GetString(bytes);
        }
    }

    private static List<string> SplitCsvLine(string line, char delimiter)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else inQuotes = !inQuotes;
            }
            else if (c == delimiter && !inQuotes)
            {
                result.Add(sb.ToString().Trim());
                sb.Clear();
            }
            else sb.Append(c);
        }
        result.Add(sb.ToString().Trim());
        return result;
    }

    private static bool TryParseTrDate(string text, out DateTime date)
    {
        var formats = new[] { "dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd", "dd/MM/yyyy" };
        return DateTime.TryParseExact(text.Trim(), formats, new CultureInfo("tr-TR"), DateTimeStyles.None, out date);
    }

    private static bool TryParseTrAmount(string text, out decimal amount)
    {
        var clean = text.Trim().Replace("₺", "").Replace("TL", "").Replace(" ", "");
        if (decimal.TryParse(clean, NumberStyles.Any, new CultureInfo("tr-TR"), out amount))
            return true;
        return decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out amount);
    }
}
