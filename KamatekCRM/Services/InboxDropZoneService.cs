using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ExcelDataReader;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services
{
    public enum InboxDraftStatus
    {
        PendingReview,
        ParseWarning,
        Error,
        Applied,
        Ignored
    }

    public sealed class InboxDraftLine
    {
        public int? MatchedProductId { get; set; }
        public string RawDescription { get; set; } = string.Empty;
        public string ProductName { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
        public int ConfidenceScore { get; set; }
        public decimal? LiveReferenceCost { get; set; }
        public decimal? PriceDriftPercent { get; set; }
        public bool RequiresManualUnlock { get; set; }
        public bool IsManualUnlockConfirmed { get; set; }
        public bool IsCostMasked { get; set; }
    }

    public sealed class InboxDraftItem
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public string FilePath { get; init; } = string.Empty;
        public string FileName { get; init; } = string.Empty;
        public string Sha256 { get; init; } = string.Empty;
        public string DetectedSupplier { get; set; } = "Belirlenemedi";
        public DateTime ScannedAtUtc { get; init; } = DateTime.UtcNow;
        public InboxDraftStatus Status { get; set; } = InboxDraftStatus.PendingReview;
        public string StatusMessage { get; set; } = string.Empty;
        public int AverageConfidenceScore { get; set; }
        public bool HasPriceDriftLock { get; set; }
        public List<InboxDraftLine> Lines { get; init; } = new();
    }

    public interface IInboxDropZoneService : IDisposable
    {
        string WatchFolder { get; }
        bool IsWatching { get; }
        IReadOnlyList<InboxDraftItem> PendingDrafts { get; }

        event EventHandler<InboxDraftItem>? DraftQueued;
        event EventHandler? DraftsChanged;

        bool Start(string? customFolder = null);
        void Stop();
        Task<InboxDraftItem?> ScanFileAsync(string filePath, CancellationToken ct = default);
        void IgnoreDraft(Guid draftId);
        bool MarkDraftProcessed(Guid draftId, out string? errorMessage);
    }

    /// <summary>
    /// Fatura / teklif bırakma klasörü izleyicisi (%USERPROFILE%\Downloads\KamatekInbox).
    /// SERT GÜVENLİK KURALI: Veritabanına ASLA otomatik yazmaz; yalnızca bellek içi taslak kuyruğu üretir.
    /// Dosya işlendiğinde taşıma yalnızca kullanıcı açıkça onayladığında (MarkDraftProcessed) yapılır.
    /// </summary>
    // @anchor: inbox-drop-zone-watcher-h1a
    public sealed class InboxDropZoneService : IInboxDropZoneService
    {
        public const long MaxFileSizeBytes = 25L * 1024L * 1024L; // 25 MB
        public const decimal PriceDriftLockThresholdPct = 15m;

        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".xls", ".xlsx"
        };

        private static readonly string[] IgnoredSuffixes = { ".tmp", ".crdownload", ".part" };
        private static readonly int[] LockRetryDelaysMs = { 250, 500, 1000, 1500, 2000 };

        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly InvoiceScannerService _scannerService;
        private readonly PdfInvoiceParserService _pdfParserService;
        private readonly ICurrentUserContext? _currentUser;

        private readonly ConcurrentDictionary<string, byte> _seenHashes = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<Guid, InboxDraftItem> _drafts = new();
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _debounceMap = new(StringComparer.OrdinalIgnoreCase);

        private FileSystemWatcher? _watcher;
        private readonly object _watcherLock = new();
        private bool _disposed;

        public string WatchFolder { get; private set; }
        public bool IsWatching { get; private set; }

        public IReadOnlyList<InboxDraftItem> PendingDrafts =>
            _drafts.Values
                .Where(d => d.Status is InboxDraftStatus.PendingReview or InboxDraftStatus.ParseWarning or InboxDraftStatus.Error)
                .OrderByDescending(d => d.ScannedAtUtc)
                .ToList();

        public event EventHandler<InboxDraftItem>? DraftQueued;
        public event EventHandler? DraftsChanged;

        public InboxDropZoneService(
            IDbContextFactory<AppDbContext> dbContextFactory,
            InvoiceScannerService scannerService,
            PdfInvoiceParserService pdfParserService,
            ICurrentUserContext? currentUser = null)
        {
            _dbContextFactory = dbContextFactory;
            _scannerService = scannerService;
            _pdfParserService = pdfParserService;
            _currentUser = currentUser;

            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            WatchFolder = Path.Combine(userProfile, "Downloads", "KamatekInbox");
        }

        public bool Start(string? customFolder = null)
        {
            lock (_watcherLock)
            {
                if (_disposed) return false;
                if (!string.IsNullOrWhiteSpace(customFolder))
                {
                    WatchFolder = customFolder.Trim();
                }

                try
                {
                    if (!Directory.Exists(WatchFolder))
                    {
                        Directory.CreateDirectory(WatchFolder);
                    }

                    StopInternal();

                    _watcher = new FileSystemWatcher(WatchFolder)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                        EnableRaisingEvents = true
                    };
                    _watcher.Created += OnFileEvent;
                    _watcher.Renamed += OnFileRenamed;
                    _watcher.Changed += OnFileEvent;

                    IsWatching = true;
                    return true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[InboxDropZoneService] İzleyici başlatılamadı: {ex.Message}");
                    IsWatching = false;
                    return false;
                }
            }
        }

        public void Stop()
        {
            lock (_watcherLock)
            {
                StopInternal();
            }
        }

        private void StopInternal()
        {
            if (_watcher != null)
            {
                _watcher.Created -= OnFileEvent;
                _watcher.Renamed -= OnFileRenamed;
                _watcher.Changed -= OnFileEvent;
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
                _watcher = null;
            }

            foreach (var kv in _debounceMap)
            {
                if (_debounceMap.TryRemove(kv.Key, out var cts))
                {
                    cts.Cancel();
                    cts.Dispose();
                }
            }

            IsWatching = false;
        }

        private void OnFileEvent(object sender, FileSystemEventArgs e) => ScheduleDebouncedScan(e.FullPath);
        private void OnFileRenamed(object sender, RenamedEventArgs e) => ScheduleDebouncedScan(e.FullPath);

        private void ScheduleDebouncedScan(string fullPath)
        {
            if (!IsEligibleFilePath(fullPath)) return;

            var newCts = new CancellationTokenSource();
            var prev = _debounceMap.AddOrUpdate(fullPath, newCts, (_, old) =>
            {
                old.Cancel();
                old.Dispose();
                return newCts;
            });

            if (!ReferenceEquals(prev, newCts))
            {
                newCts.Dispose();
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(350, newCts.Token).ConfigureAwait(false);
                    await ScanFileAsync(fullPath, newCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Yeni dosya olayı geldi, debounce iptal edildi.
                }
                finally
                {
                    _debounceMap.TryRemove(new KeyValuePair<string, CancellationTokenSource>(fullPath, newCts));
                    newCts.Dispose();
                }
            });
        }

        public async Task<InboxDraftItem?> ScanFileAsync(string filePath, CancellationToken ct = default)
        {
            if (!IsEligibleFilePath(filePath)) return null;

            var readyStream = await TryOpenWhenUnlockedAsync(filePath, ct).ConfigureAwait(false);
            if (readyStream == null)
            {
                return null;
            }

            string sha256;
            long length;
            await using (readyStream)
            {
                length = readyStream.Length;
                if (length == 0 || length > MaxFileSizeBytes)
                {
                    return null;
                }

                var hashBytes = await SHA256.HashDataAsync(readyStream, ct).ConfigureAwait(false);
                sha256 = Convert.ToHexString(hashBytes);
            }

            if (!_seenHashes.TryAdd(sha256, 1))
            {
                return null; // Aynı dosya içeriği daha önce tarandı.
            }

            var canViewCosts = _currentUser?.HasPermission(ApplicationPermission.ViewCosts) ?? false;
            var fileName = Path.GetFileName(filePath);
            var ext = Path.GetExtension(filePath);

            var draft = new InboxDraftItem
            {
                FilePath = filePath,
                FileName = fileName,
                Sha256 = sha256,
                DetectedSupplier = InferSupplierFromFileName(fileName)
            };

            try
            {
                var products = await LoadProductsReadOnlyAsync(ct).ConfigureAwait(false);
                List<RawParsedLine> parsedLines;

                if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var pdfItems = _pdfParserService.Parse(filePath, products);
                    parsedLines = pdfItems.Select(i => new RawParsedLine(
                        i.ProductName ?? string.Empty,
                        i.Quantity,
                        i.UnitPrice,
                        i.LineTotal > 0m ? i.LineTotal : i.Quantity * i.UnitPrice,
                        i.ProductId > 0 ? i.ProductId : null)).ToList();
                }
                else
                {
                    var excelResult = ParseExcelFile(filePath, ext);
                    if (!excelResult.Success)
                    {
                        draft.Status = InboxDraftStatus.Error;
                        draft.StatusMessage = excelResult.Message;
                        RegisterDraft(draft);
                        return draft;
                    }

                    parsedLines = excelResult.Lines;
                    if (!string.IsNullOrWhiteSpace(excelResult.DetectedSupplier))
                    {
                        draft.DetectedSupplier = excelResult.DetectedSupplier;
                    }
                }

                foreach (var raw in parsedLines)
                {
                    var matched = raw.SuggestedProductId.HasValue
                        ? products.FirstOrDefault(p => p.Id == raw.SuggestedProductId.Value)
                        : _scannerService.FindBestMatch(raw.Description, products);

                    int confidence = matched != null
                        ? ComputeConfidenceScore(raw.Description, matched)
                        : 0;

                    decimal? liveCost = null;
                    decimal? driftPct = null;
                    bool requiresUnlock = false;

                    if (matched != null)
                    {
                        var reference = matched.PurchasePrice > 0m ? matched.PurchasePrice : matched.AverageCost;
                        if (reference > 0m && raw.UnitPrice > 0m)
                        {
                            var computedDrift = ((raw.UnitPrice - reference) / reference) * 100m;
                            if (Math.Abs(computedDrift) > PriceDriftLockThresholdPct)
                            {
                                requiresUnlock = true;
                            }

                            if (canViewCosts)
                            {
                                liveCost = Math.Round(reference, 2);
                                driftPct = Math.Round(computedDrift, 2);
                            }
                        }
                    }

                    draft.Lines.Add(new InboxDraftLine
                    {
                        MatchedProductId = matched?.Id,
                        RawDescription = raw.Description,
                        ProductName = matched?.ProductName ?? raw.Description,
                        Quantity = raw.Quantity,
                        UnitPrice = raw.UnitPrice,
                        LineTotal = raw.LineTotal > 0m ? raw.LineTotal : raw.Quantity * raw.UnitPrice,
                        ConfidenceScore = confidence,
                        LiveReferenceCost = liveCost,
                        PriceDriftPercent = driftPct,
                        RequiresManualUnlock = requiresUnlock,
                        IsCostMasked = !canViewCosts
                    });
                }

                draft.AverageConfidenceScore = draft.Lines.Count > 0
                    ? (int)Math.Round(draft.Lines.Average(l => l.ConfidenceScore))
                    : 0;
                draft.HasPriceDriftLock = draft.Lines.Any(l => l.RequiresManualUnlock);
                draft.Status = draft.Lines.Count > 0 ? InboxDraftStatus.PendingReview : InboxDraftStatus.ParseWarning;
                draft.StatusMessage = draft.Lines.Count > 0
                    ? $"{draft.Lines.Count} satır taslak olarak hazırlandı."
                    : "Dosyadan satır ayrıştırılamadı; lütfen manuel kontrol edin.";
            }
            catch (Exception ex)
            {
                draft.Status = InboxDraftStatus.Error;
                draft.StatusMessage = $"Dosya taranamadı: {ex.Message}";
            }

            RegisterDraft(draft);
            return draft;
        }

        public void IgnoreDraft(Guid draftId)
        {
            if (_drafts.TryGetValue(draftId, out var draft))
            {
                draft.Status = InboxDraftStatus.Ignored;
                DraftsChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool MarkDraftProcessed(Guid draftId, out string? errorMessage)
        {
            errorMessage = null;
            if (!_drafts.TryGetValue(draftId, out var draft))
            {
                errorMessage = "Taslak bulunamadı.";
                return false;
            }

            try
            {
                draft.Status = InboxDraftStatus.Applied;

                if (File.Exists(draft.FilePath))
                {
                    var processedDir = Path.Combine(Path.GetDirectoryName(draft.FilePath) ?? WatchFolder, "Processed");
                    Directory.CreateDirectory(processedDir);

                    var destPath = Path.Combine(processedDir, draft.FileName);
                    if (File.Exists(destPath))
                    {
                        var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
                        var nameNoExt = Path.GetFileNameWithoutExtension(draft.FileName);
                        var ext = Path.GetExtension(draft.FileName);
                        destPath = Path.Combine(processedDir, $"{nameNoExt}_{stamp}{ext}");
                    }

                    File.Move(draft.FilePath, destPath);
                }

                DraftsChanged?.Invoke(this, EventArgs.Empty);
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = $"Dosya 'Processed' klasörüne taşınamadı: {ex.Message}";
                return false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            DraftQueued = null;
            DraftsChanged = null;
        }

        private void RegisterDraft(InboxDraftItem draft)
        {
            _drafts[draft.Id] = draft;
            DraftQueued?.Invoke(this, draft);
            DraftsChanged?.Invoke(this, EventArgs.Empty);
        }

        private async Task<List<Product>> LoadProductsReadOnlyAsync(CancellationToken ct)
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            return await context.Products
                .AsNoTracking()
                .ToListAsync(ct)
                .ConfigureAwait(false);
        }

        private int ComputeConfidenceScore(string rawDescription, Product matched)
        {
            var trimmed = rawDescription.Trim();
            if ((!string.IsNullOrWhiteSpace(matched.SKU) &&
                 (string.Equals(matched.SKU, trimmed, StringComparison.OrdinalIgnoreCase) ||
                  trimmed.Contains(matched.SKU, StringComparison.OrdinalIgnoreCase))) ||
                (!string.IsNullOrWhiteSpace(matched.Barcode) &&
                 (string.Equals(matched.Barcode, trimmed, StringComparison.OrdinalIgnoreCase) ||
                  trimmed.Contains(matched.Barcode, StringComparison.OrdinalIgnoreCase))))
            {
                return 100;
            }

            var normDesc = InvoiceScannerService.NormalizeText(trimmed);
            var normProd = InvoiceScannerService.NormalizeText(matched.ProductName);
            if (!string.IsNullOrEmpty(normDesc) && normDesc == normProd)
            {
                return 95;
            }

            var sim = InvoiceScannerService.CalculateCombinedSimilarity(normDesc, normProd);
            return Math.Clamp((int)Math.Round(sim * 100.0), 0, 100);
        }

        private static bool IsEligibleFilePath(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return false;

            var name = Path.GetFileName(fullPath);
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (name.StartsWith("~$", StringComparison.Ordinal)) return false;

            foreach (var suffix in IgnoredSuffixes)
            {
                if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            var ext = Path.GetExtension(name);
            return AllowedExtensions.Contains(ext);
        }

        private static async Task<FileStream?> TryOpenWhenUnlockedAsync(string filePath, CancellationToken ct)
        {
            for (int attempt = 0; attempt < LockRetryDelaysMs.Length; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!File.Exists(filePath)) return null;
                    return new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                }
                catch (IOException)
                {
                    await Task.Delay(LockRetryDelaysMs[attempt], ct).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException)
                {
                    return null;
                }
            }

            return null;
        }

        private static (bool Success, string Message, string? DetectedSupplier, List<RawParsedLine> Lines) ParseExcelFile(string filePath, string ext)
        {
            var lines = new List<RawParsedLine>();
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            }
            catch (Exception ex)
            {
                if (ext.Equals(".xls", StringComparison.OrdinalIgnoreCase))
                {
                    return (false,
                        $"Eski .xls kodlama desteği yüklenemedi ({ex.Message}). Lütfen dosyayı .xlsx olarak kaydedip tekrar bırakınız.",
                        null,
                        lines);
                }
            }

            try
            {
                using var stream = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = ExcelReaderFactory.CreateReader(stream);
                var dataSet = reader.AsDataSet();
                if (dataSet.Tables.Count == 0)
                {
                    return (false, "Excel dosyasında okunabilir sayfa bulunamadı.", null, lines);
                }

                var table = dataSet.Tables[0];
                int nameCol = -1, qtyCol = -1, priceCol = -1, totalCol = -1;
                int headerRow = -1;

                for (int r = 0; r < Math.Min(10, table.Rows.Count); r++)
                {
                    for (int c = 0; c < table.Columns.Count; c++)
                    {
                        var text = InvoiceScannerService.NormalizeText(Convert.ToString(table.Rows[r][c]));
                        if (string.IsNullOrEmpty(text)) continue;

                        if (nameCol < 0 && (text.Contains("urun") || text.Contains("aciklama") || text.Contains("malzeme") || text.Contains("stok adi") || text.Contains("tanim")))
                            nameCol = c;
                        if (qtyCol < 0 && (text.Contains("miktar") || text.Contains("adet") || text == "qty"))
                            qtyCol = c;
                        if (priceCol < 0 && (text.Contains("birim fiyat") || text.Contains("fiyat") || text.Contains("price")))
                            priceCol = c;
                        if (totalCol < 0 && (text.Contains("tutar") || text.Contains("toplam") || text.Contains("total")))
                            totalCol = c;
                    }

                    if (nameCol >= 0 && (qtyCol >= 0 || priceCol >= 0))
                    {
                        headerRow = r;
                        break;
                    }
                }

                if (headerRow < 0)
                {
                    headerRow = 0;
                    nameCol = 0;
                    qtyCol = table.Columns.Count > 1 ? 1 : -1;
                    priceCol = table.Columns.Count > 2 ? 2 : -1;
                    totalCol = table.Columns.Count > 3 ? 3 : -1;
                }

                for (int r = headerRow + 1; r < table.Rows.Count; r++)
                {
                    var desc = nameCol >= 0 ? Convert.ToString(table.Rows[r][nameCol])?.Trim() ?? string.Empty : string.Empty;
                    if (desc.Length < 2 || desc.Contains("toplam", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var qty = qtyCol >= 0 ? ParseDecimalFlexible(table.Rows[r][qtyCol]) : 1m;
                    var price = priceCol >= 0 ? ParseDecimalFlexible(table.Rows[r][priceCol]) : 0m;
                    var total = totalCol >= 0 ? ParseDecimalFlexible(table.Rows[r][totalCol]) : 0m;
                    if (qty <= 0m) qty = 1m;
                    if (total <= 0m && price > 0m) total = qty * price;
                    if (price <= 0m && total > 0m) price = total / qty;

                    lines.Add(new RawParsedLine(desc, qty, price, total, null));
                }

                return (true, string.Empty, null, lines);
            }
            catch (Exception ex) when (ext.Equals(".xls", StringComparison.OrdinalIgnoreCase))
            {
                return (false,
                    $"Eski .xls dosyası okunamadı ({ex.Message}). Lütfen dosyayı .xlsx olarak kaydedip tekrar deneyin.",
                    null,
                    lines);
            }
            catch (Exception ex)
            {
                return (false, $"Excel dosyası okunurken hata oluştu: {ex.Message}", null, lines);
            }
        }

        private static decimal ParseDecimalFlexible(object? value)
        {
            if (value == null || value == DBNull.Value) return 0m;
            if (value is decimal d) return d;
            if (value is double db) return (decimal)db;
            if (value is int i) return i;
            if (value is long l) return l;

            var s = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();
            if (string.IsNullOrWhiteSpace(s)) return 0m;

            s = s.Replace("₺", "", StringComparison.Ordinal)
                 .Replace("TL", "", StringComparison.OrdinalIgnoreCase)
                 .Replace(" ", "", StringComparison.Ordinal);

            if (s.Contains(',') && s.Contains('.'))
            {
                s = s.LastIndexOf(',') > s.LastIndexOf('.')
                    ? s.Replace(".", "").Replace(",", ".")
                    : s.Replace(",", "");
            }
            else if (s.Contains(','))
            {
                s = s.Replace(",", ".");
            }

            return decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : 0m;
        }

        private static string InferSupplierFromFileName(string fileName)
        {
            var baseName = Path.GetFileNameWithoutExtension(fileName);
            var parts = baseName.Split(new[] { '_', '-', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 ? parts[0] : "Belirlenemedi";
        }

        private sealed record RawParsedLine(string Description, decimal Quantity, decimal UnitPrice, decimal LineTotal, int? SuggestedProductId);
    }
}
