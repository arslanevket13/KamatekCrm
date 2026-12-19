using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Events;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Repositories;
using KamatekCrm.Infrastructure.Repositories;

using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Shared.Services;
namespace KamatekCrm.Services.Domain
{
    /// <summary>
    /// Stok işlemlerini yöneten domain service - Thread-safe transactional operations
    /// </summary>
    public class InventoryDomainService : IInventoryDomainService
    {
        // Thread safety için SemaphoreSlim
        private static readonly SemaphoreSlim _stockLock = new(1, 1);
        private readonly IAuthService _authService;
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IApplicationAuthorizationService _authorizationService;
        private readonly IAuditTrailService _auditTrail;

        public InventoryDomainService(
            IAuthService authService,
            IDbContextFactory<AppDbContext> dbContextFactory,
            IApplicationAuthorizationService authorizationService,
            IAuditTrailService auditTrail)
        {
            _authService = authService;
            _dbContextFactory = dbContextFactory;
            _authorizationService = authorizationService;
            _auditTrail = auditTrail;
        }

        public TransferResult TransferStock(TransferRequest request)
        {
            var authorization = _authorizationService.Authorize(ApplicationPermission.AdjustInventory);
            if (authorization.IsFailure)
                return TransferResult.Fail(authorization.Error);

            if (request.Quantity <= 0)
                return TransferResult.Fail("Transfer miktarı sıfırdan büyük olmalıdır.");

            if (request.SourceWarehouseId == request.TargetWarehouseId)
                return TransferResult.Fail("Kaynak ve hedef depo aynı olamaz.");

            _stockLock.Wait();
            try
            {
                using var unitOfWork = new UnitOfWork(_dbContextFactory);
                var context = unitOfWork.Context;

                try
                {
                    int oldSourceQty = 0, newSourceQty = 0, oldTargetQty = 0, newTargetQty = 0;
                    StockTransaction? stockTransaction = null;

                    var result = unitOfWork.ExecuteInTransaction(() =>
                    {
                        // 1. Kaynak depo stok kontrolü
                        var sourceInventory = context.Inventories
                            .FirstOrDefault(i => i.ProductId == request.ProductId && i.WarehouseId == request.SourceWarehouseId);

                        if (sourceInventory == null || sourceInventory.Quantity < request.Quantity)
                        {
                            var available = sourceInventory?.Quantity ?? 0;
                            return TransferResult.Fail($"Kaynak depoda yeterli stok yok. Mevcut: {available}, İstenen: {request.Quantity}");
                        }

                        oldSourceQty = sourceInventory.Quantity;
                        sourceInventory.Quantity -= request.Quantity;
                        newSourceQty = sourceInventory.Quantity;

                        // 2. Hedef depo stok güncelleme
                        var targetInventory = context.Inventories
                            .FirstOrDefault(i => i.ProductId == request.ProductId && i.WarehouseId == request.TargetWarehouseId);

                        oldTargetQty = 0;
                        if (targetInventory == null)
                        {
                            targetInventory = new Inventory
                            {
                                ProductId = request.ProductId,
                                WarehouseId = request.TargetWarehouseId,
                                Quantity = request.Quantity
                            };
                            context.Inventories.Add(targetInventory);
                        }
                        else
                        {
                            oldTargetQty = targetInventory.Quantity;
                            targetInventory.Quantity += request.Quantity;
                        }
                        newTargetQty = targetInventory.Quantity;

                        // 3. Stok hareketi kaydı
                        stockTransaction = new StockTransaction
                        {
                            Date = DateTime.UtcNow,
                            ProductId = request.ProductId,
                            SourceWarehouseId = request.SourceWarehouseId,
                            TargetWarehouseId = request.TargetWarehouseId,
                            Quantity = request.Quantity,
                            TransactionType = StockTransactionType.Transfer,
                            Description = request.Description ?? "Depolar arası transfer"
                        };
                        context.StockTransactions.Add(stockTransaction);
                        return (TransferResult?)null;
                    });

                    if (result != null)
                        return result;

                    // 5. Event yayınla
                    EventAggregator.Instance.Publish(new StockUpdatedEvent(
                        request.ProductId,
                        request.SourceWarehouseId,
                        oldSourceQty,
                        newSourceQty,
                        "Depo transferi (çıkış)"
                    ));

                    EventAggregator.Instance.Publish(new StockUpdatedEvent(
                        request.ProductId,
                        request.TargetWarehouseId,
                        oldTargetQty,
                        newTargetQty,
                        "Depo transferi (giriş)"
                    ));

                    // Log
                    WriteAudit(AuditActionType.Create, "StockTransfer", stockTransaction!.Id.ToString(),
                        $"Transfer: Ürün #{request.ProductId}, {request.Quantity} adet, Depo {request.SourceWarehouseId} → {request.TargetWarehouseId}");

                    return TransferResult.Ok(stockTransaction.Id);
                }
                catch (DbUpdateConcurrencyException)
                {
                    WriteAudit(AuditActionType.Create, "StockTransfer", null, "Transfer eşzamanlılık çakışması.");
                    return TransferResult.Fail("Eşzamanlı işlem çakışması tespit edildi. Lütfen stok miktarını kontrol ederek tekrar deneyiniz.");
                }
                catch (Exception ex)
                {
                    WriteAudit(AuditActionType.Create, "StockTransfer", null, $"Transfer hatası: {ex.Message}");
                    return TransferResult.Fail($"Transfer işlemi başarısız: {ex.Message}");
                }
            }
            finally
            {
                _stockLock.Release();
            }
        }

        /// <summary>
        /// Belirli bir ürünün belirli bir depodaki stok miktarını döndürür
        /// </summary>
        public int GetAvailableStock(int productId, int warehouseId)
        {
            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;

            var inventory = context.Inventories
                .FirstOrDefault(i => i.ProductId == productId && i.WarehouseId == warehouseId);

            return inventory?.Quantity ?? 0;
        }

        /// <summary>
        /// Stok miktarını günceller ve StockTransaction kaydı oluşturur
        /// </summary>
        public void AdjustStock(StockAdjustmentRequest request)
        {
            EnsureInventoryMutationAuthorized();

            _stockLock.Wait();
            try
            {
                using var unitOfWork = new UnitOfWork(_dbContextFactory);
                var context = unitOfWork.Context;

                try
                {
                    int oldQty = 0, newQty = 0;
                    unitOfWork.ExecuteInTransaction(() =>
                    {
                        var inventory = context.Inventories
                            .FirstOrDefault(i => i.ProductId == request.ProductId && i.WarehouseId == request.WarehouseId);

                        oldQty = 0;
                        if (inventory == null)
                        {
                            if (request.QuantityChange < 0)
                            {
                                throw new InvalidOperationException($"Yetersiz stok. Mevcut: 0, Düşülecek: {Math.Abs(request.QuantityChange)}");
                            }
                            inventory = new Inventory
                            {
                                ProductId = request.ProductId,
                                WarehouseId = request.WarehouseId,
                                Quantity = request.QuantityChange
                            };
                            context.Inventories.Add(inventory);
                        }
                        else
                        {
                            if (request.QuantityChange < 0 && inventory.Quantity + request.QuantityChange < 0)
                            {
                                throw new InvalidOperationException($"Yetersiz stok. Mevcut: {inventory.Quantity}, Düşülecek: {Math.Abs(request.QuantityChange)}");
                            }
                            oldQty = inventory.Quantity;
                            inventory.Quantity += request.QuantityChange;
                        }
                        newQty = inventory.Quantity;

                        // Stok hareketi kaydı
                        var transactionType = request.QuantityChange > 0
                            ? StockTransactionType.AdjustmentPlus
                            : StockTransactionType.AdjustmentMinus;

                        var stockTransaction = new StockTransaction
                        {
                            Date = DateTime.UtcNow,
                            ProductId = request.ProductId,
                            SourceWarehouseId = request.WarehouseId,
                            Quantity = Math.Abs(request.QuantityChange),
                            TransactionType = transactionType,
                            Description = request.Reason,
                            ReferenceId = request.ReferenceId ?? string.Empty
                        };
                        context.StockTransactions.Add(stockTransaction);
                    });

                    // Event yayınla
                    EventAggregator.Instance.Publish(new StockUpdatedEvent(
                        request.ProductId,
                        request.WarehouseId,
                        oldQty,
                        newQty,
                        request.Reason
                    ));
                }
                catch (DbUpdateConcurrencyException)
                {
                    throw new InvalidOperationException("Eşzamanlı işlem çakışması tespit edildi. Lütfen tekrar deneyiniz.");
                }
            }
            finally
            {
                _stockLock.Release();
            }
        }
        /// <summary>
        /// Depoya yeni stok girişi yapar ve Ortalama Maliyet (WAC) hesaplar
        /// </summary>
        public void AddStock(int productId, int warehouseId, int quantity, decimal unitCost, string referenceId)
        {
            EnsureInventoryMutationAuthorized();

             _stockLock.Wait();
            try
            {
                using var unitOfWork = new UnitOfWork(_dbContextFactory);
                var context = unitOfWork.Context;

                try
                {
                    int oldQty = 0, newQty = 0;
                    decimal newAvgCost = 0;
                    unitOfWork.ExecuteInTransaction(() =>
                    {
                        var inventory = context.Inventories
                            .FirstOrDefault(i => i.ProductId == productId && i.WarehouseId == warehouseId);

                        oldQty = 0;
                        decimal oldCost = 0;

                        if (inventory == null)
                        {
                            inventory = new Inventory
                            {
                                ProductId = productId,
                                WarehouseId = warehouseId,
                                Quantity = quantity,
                                AverageCost = unitCost
                            };
                            context.Inventories.Add(inventory);
                        }
                        else
                        {
                            oldQty = inventory.Quantity;
                            oldCost = inventory.AverageCost;

                            // Weighted Average Cost (WAC) Calculation
                            // Mevcut stok pozitifse WAC formülü uygulanır; değilse doğrudan yeni birim maliyet atanır.
                            if (oldQty > 0)
                            {
                                decimal currentTotalValue = oldQty * oldCost;
                                decimal newTotalValue = quantity * unitCost;
                                int totalQty = oldQty + quantity;

                                if (totalQty > 0)
                                {
                                    inventory.AverageCost = FinancialCalculator.RoundMoney((currentTotalValue + newTotalValue) / totalQty);
                                }
                            }
                            else
                            {
                                inventory.AverageCost = FinancialCalculator.RoundMoney(unitCost);
                            }

                            inventory.Quantity += quantity;
                        }
                        newQty = inventory.Quantity;
                        newAvgCost = inventory.AverageCost;

                        // Stok hareketi kaydı
                        var stockTransaction = new StockTransaction
                        {
                            Date = DateTime.UtcNow,
                            ProductId = productId,
                            TargetWarehouseId = warehouseId,
                            Quantity = quantity,
                            TransactionType = StockTransactionType.Purchase,
                            UnitCost = unitCost,
                            Description = $"Satın Alma (WAC Güncellendi) - {referenceId}",
                            ReferenceId = referenceId,
                            UserId = _authService.CurrentUser?.AdSoyad ?? "Sistem"
                        };
                        context.StockTransactions.Add(stockTransaction);
                    });

                    // Event yayınla
                    EventAggregator.Instance.Publish(new StockUpdatedEvent(
                        productId,
                        warehouseId,
                        oldQty,
                        newQty,
                        $"Stok Girişi (Satın Alma) - Yeni Maliyet: {newAvgCost:C2}"
                    ));

                    // Log
                    WriteAudit(AuditActionType.Update, "Inventory", referenceId,
                        $"Stok Girdi: Ürün #{productId}, {quantity} adet @ {unitCost:C2}. Yeni WAC: {newAvgCost:C2}");
                }
                catch (Exception ex)
                {
                    throw new Exception($"Stok ekleme hatası: {ex.Message}", ex);
                }
            }
            finally
            {
                _stockLock.Release();
            }
        }

        // ======================== ASYNC METODLAR ========================

        public async Task<TransferResult> TransferStockAsync(TransferRequest request, CancellationToken cancellationToken = default)
        {
            var authorization = _authorizationService.Authorize(ApplicationPermission.AdjustInventory);
            if (authorization.IsFailure)
                return TransferResult.Fail(authorization.Error);

            if (request.Quantity <= 0)
                return TransferResult.Fail("Transfer miktarı sıfırdan büyük olmalıdır.");

            if (request.SourceWarehouseId == request.TargetWarehouseId)
                return TransferResult.Fail("Kaynak ve hedef depo aynı olamaz.");

            await _stockLock.WaitAsync(cancellationToken);
            try
            {
                using var unitOfWork = new UnitOfWork(_dbContextFactory);
                var context = unitOfWork.Context;

                try
                {
                    int oldSourceQty = 0, newSourceQty = 0, oldTargetQty = 0, newTargetQty = 0;
                    StockTransaction? stockTransaction = null;

                    var result = await unitOfWork.ExecuteInTransactionAsync(async () =>
                    {
                        var sourceInventory = await context.Inventories
                            .FirstOrDefaultAsync(i => i.ProductId == request.ProductId && i.WarehouseId == request.SourceWarehouseId, cancellationToken);

                        if (sourceInventory == null || sourceInventory.Quantity < request.Quantity)
                        {
                            var available = sourceInventory?.Quantity ?? 0;
                            return TransferResult.Fail($"Kaynak depoda yeterli stok yok. Mevcut: {available}, İstenen: {request.Quantity}");
                        }

                        oldSourceQty = sourceInventory.Quantity;
                        sourceInventory.Quantity -= request.Quantity;
                        newSourceQty = sourceInventory.Quantity;

                        var targetInventory = await context.Inventories
                            .FirstOrDefaultAsync(i => i.ProductId == request.ProductId && i.WarehouseId == request.TargetWarehouseId, cancellationToken);

                        oldTargetQty = 0;
                        if (targetInventory == null)
                        {
                            targetInventory = new Inventory
                            {
                                ProductId = request.ProductId,
                                WarehouseId = request.TargetWarehouseId,
                                Quantity = request.Quantity
                            };
                            context.Inventories.Add(targetInventory);
                        }
                        else
                        {
                            oldTargetQty = targetInventory.Quantity;
                            targetInventory.Quantity += request.Quantity;
                        }
                        newTargetQty = targetInventory.Quantity;

                        stockTransaction = new StockTransaction
                        {
                            Date = DateTime.UtcNow,
                            ProductId = request.ProductId,
                            SourceWarehouseId = request.SourceWarehouseId,
                            TargetWarehouseId = request.TargetWarehouseId,
                            Quantity = request.Quantity,
                            TransactionType = StockTransactionType.Transfer,
                            Description = request.Description ?? "Depolar arası transfer"
                        };
                        context.StockTransactions.Add(stockTransaction);
                        return (TransferResult?)null;
                    }, cancellationToken);

                    if (result != null)
                        return result;

                    EventAggregator.Instance.Publish(new StockUpdatedEvent(request.ProductId, request.SourceWarehouseId, oldSourceQty, newSourceQty, "Transfer (çıkış)"));
                    EventAggregator.Instance.Publish(new StockUpdatedEvent(request.ProductId, request.TargetWarehouseId, oldTargetQty, newTargetQty, "Transfer (giriş)"));

                    return TransferResult.Ok(stockTransaction!.Id);
                }
                catch (DbUpdateConcurrencyException)
                {
                    return TransferResult.Fail("Eşzamanlı işlem çakışması tespit edildi. Lütfen stok miktarını kontrol ederek tekrar deneyiniz.");
                }
                catch (Exception ex)
                {
                    return TransferResult.Fail($"Transfer başarısız: {ex.Message}");
                }
            }
            finally
            {
                _stockLock.Release();
            }
        }

        public async Task<int> GetAvailableStockAsync(int productId, int warehouseId, CancellationToken cancellationToken = default)
        {
            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;

            var inventory = await context.Inventories
                .FirstOrDefaultAsync(i => i.ProductId == productId && i.WarehouseId == warehouseId, cancellationToken);

            return inventory?.Quantity ?? 0;
        }

        public async Task AdjustStockAsync(StockAdjustmentRequest request, CancellationToken cancellationToken = default)
        {
            EnsureInventoryMutationAuthorized();

            await _stockLock.WaitAsync(cancellationToken);
            try
            {
                using var unitOfWork = new UnitOfWork(_dbContextFactory);
                var context = unitOfWork.Context;

                try
                {
                    int oldQty = 0, newQty = 0;
                    await unitOfWork.ExecuteInTransactionAsync(async () =>
                    {
                        var inventory = await context.Inventories
                            .FirstOrDefaultAsync(i => i.ProductId == request.ProductId && i.WarehouseId == request.WarehouseId, cancellationToken);

                        oldQty = 0;
                        if (inventory == null)
                        {
                            if (request.QuantityChange < 0)
                            {
                                throw new InvalidOperationException($"Yetersiz stok. Mevcut: 0, Düşülecek: {Math.Abs(request.QuantityChange)}");
                            }
                            inventory = new Inventory
                            {
                                ProductId = request.ProductId,
                                WarehouseId = request.WarehouseId,
                                Quantity = request.QuantityChange
                            };
                            context.Inventories.Add(inventory);
                        }
                        else
                        {
                            if (request.QuantityChange < 0 && inventory.Quantity + request.QuantityChange < 0)
                            {
                                throw new InvalidOperationException($"Yetersiz stok. Mevcut: {inventory.Quantity}, Düşülecek: {Math.Abs(request.QuantityChange)}");
                            }
                            oldQty = inventory.Quantity;
                            inventory.Quantity += request.QuantityChange;
                        }
                        newQty = inventory.Quantity;

                        var transactionType = request.QuantityChange > 0 ? StockTransactionType.AdjustmentPlus : StockTransactionType.AdjustmentMinus;

                        var stockTransaction = new StockTransaction
                        {
                            Date = DateTime.UtcNow,
                            ProductId = request.ProductId,
                            SourceWarehouseId = request.WarehouseId,
                            Quantity = Math.Abs(request.QuantityChange),
                            TransactionType = transactionType,
                            Description = request.Reason,
                            ReferenceId = request.ReferenceId ?? string.Empty
                        };
                        context.StockTransactions.Add(stockTransaction);
                    }, cancellationToken);

                    EventAggregator.Instance.Publish(new StockUpdatedEvent(request.ProductId, request.WarehouseId, oldQty, newQty, request.Reason));
                }
                catch (DbUpdateConcurrencyException)
                {
                    throw new InvalidOperationException("Eşzamanlı işlem çakışması tespit edildi. Lütfen tekrar deneyiniz.");
                }
            }
            finally
            {
                _stockLock.Release();
            }
        }

        public async Task AddStockAsync(int productId, int warehouseId, int quantity, decimal unitCost, string referenceId, CancellationToken cancellationToken = default)
        {
            EnsureInventoryMutationAuthorized();

            await _stockLock.WaitAsync(cancellationToken);
            try
            {
                using var unitOfWork = new UnitOfWork(_dbContextFactory);
                var context = unitOfWork.Context;

                try
                {
                    int oldQty = 0, newQty = 0;
                    decimal newAvgCost = 0;
                    await unitOfWork.ExecuteInTransactionAsync(async () =>
                    {
                        var inventory = await context.Inventories
                            .FirstOrDefaultAsync(i => i.ProductId == productId && i.WarehouseId == warehouseId, cancellationToken);

                        oldQty = 0;
                        decimal oldCost = 0;

                        if (inventory == null)
                        {
                            inventory = new Inventory
                            {
                                ProductId = productId,
                                WarehouseId = warehouseId,
                                Quantity = quantity,
                                AverageCost = unitCost
                            };
                            context.Inventories.Add(inventory);
                        }
                        else
                        {
                            oldQty = inventory.Quantity;
                            oldCost = inventory.AverageCost;

                            // Weighted Average Cost (WAC) Calculation
                            if (oldQty > 0)
                            {
                                decimal currentTotalValue = oldQty * oldCost;
                                decimal newTotalValue = quantity * unitCost;
                                int totalQty = oldQty + quantity;

                                if (totalQty > 0)
                                {
                                    inventory.AverageCost = FinancialCalculator.RoundMoney((currentTotalValue + newTotalValue) / totalQty);
                                }
                            }
                            else
                            {
                                inventory.AverageCost = FinancialCalculator.RoundMoney(unitCost);
                            }

                            inventory.Quantity += quantity;
                        }
                        newQty = inventory.Quantity;
                        newAvgCost = inventory.AverageCost;

                        var stockTransaction = new StockTransaction
                        {
                            Date = DateTime.UtcNow,
                            ProductId = productId,
                            TargetWarehouseId = warehouseId,
                            Quantity = quantity,
                            TransactionType = StockTransactionType.Purchase,
                            UnitCost = unitCost,
                            Description = $"Satın Alma - {referenceId}",
                            ReferenceId = referenceId,
                            UserId = _authService.CurrentUser?.AdSoyad ?? "Sistem"
                        };
                        context.StockTransactions.Add(stockTransaction);
                    }, cancellationToken);

                    EventAggregator.Instance.Publish(new StockUpdatedEvent(productId, warehouseId, oldQty, newQty, $"Stok Girişi - WAC: {newAvgCost:C2}"));
                }
                catch (DbUpdateConcurrencyException)
                {
                    throw new InvalidOperationException("Eşzamanlı işlem çakışması tespit edildi. Lütfen tekrar deneyiniz.");
                }
            }
            finally
            {
                _stockLock.Release();
            }
        }

        // ======================== STOK DEĞERLEME ========================

        public async Task<decimal> GetTotalInventoryValueAsync(int? warehouseId = null, CancellationToken cancellationToken = default)
        {
            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;

            var query = context.Inventories.AsQueryable();

            if (warehouseId.HasValue)
            {
                query = query.Where(i => i.WarehouseId == warehouseId.Value);
            }

            var totalVal = await query.AsNoTracking().Where(i => i.Quantity > 0).SumAsync(i => (decimal?)(i.Quantity * i.AverageCost), cancellationToken) ?? 0m; var inventories = Array.Empty<Inventory>();

            return totalVal;
        }

        public async Task<IEnumerable<LowStockProduct>> GetLowStockProductsAsync(int? warehouseId = null, CancellationToken cancellationToken = default)
        {
            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;

            var query = from i in context.Inventories
                        join p in context.Products on i.ProductId equals p.Id
                        join w in context.Warehouses on i.WarehouseId equals w.Id
                        where i.Quantity < p.MinStockLevel
                        where !p.IsDeleted
                        where i.Quantity > 0
                        select new LowStockProduct
                        {
                            ProductId = p.Id,
                            ProductName = p.ProductName,
                            WarehouseId = i.WarehouseId ?? 0,
                            WarehouseName = w.Name,
                            CurrentStock = i.Quantity,
                            MinStockLevel = p.MinStockLevel
                        };

            if (warehouseId.HasValue)
            {
                query = query.Where(x => x.WarehouseId == warehouseId.Value);
            }

            return await query.ToListAsync(cancellationToken);
        }

        public async Task<IEnumerable<StockTransaction>> GetStockTransactionsAsync(StockTransactionQuery query, CancellationToken cancellationToken = default)
        {
            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;

            var q = context.StockTransactions.AsQueryable();

            if (query.ProductId.HasValue)
                q = q.Where(t => t.ProductId == query.ProductId.Value);

            if (query.WarehouseId.HasValue)
                q = q.Where(t => t.SourceWarehouseId == query.WarehouseId.Value || t.TargetWarehouseId == query.WarehouseId.Value);

            if (query.TransactionType.HasValue)
                q = q.Where(t => t.TransactionType == query.TransactionType.Value);

            if (query.StartDate.HasValue)
                q = q.Where(t => t.Date >= query.StartDate.Value);

            if (query.EndDate.HasValue)
                q = q.Where(t => t.Date <= query.EndDate.Value);

            return await q
                .OrderByDescending(t => t.Date)
                .Skip((query.PageNumber - 1) * query.PageSize)
                .Take(query.PageSize)
                .ToListAsync(cancellationToken);
        }

        // ======================== STOK REZERVASYON ========================

        public async Task<ReservationResult> ReserveStockAsync(StockReservationRequest request, CancellationToken cancellationToken = default)
        {
            var authorization = _authorizationService.Authorize(ApplicationPermission.AdjustInventory);
            if (authorization.IsFailure)
                return ReservationResult.Fail(authorization.Error);

            if (request.Quantity <= 0)
                return ReservationResult.Fail("Rezervasyon miktarı sıfırdan büyük olmalıdır.");

            await _stockLock.WaitAsync(cancellationToken);
            try
            {
                using var unitOfWork = new UnitOfWork(_dbContextFactory);
                var context = unitOfWork.Context;

                var availableStock = await GetAvailableStockAsync(request.ProductId, request.WarehouseId, cancellationToken);
                var reservedStock = await GetReservedQuantityAsync(request.ProductId, request.WarehouseId, cancellationToken);
                var netAvailable = availableStock - reservedStock;

                if (netAvailable < request.Quantity)
                {
                    return ReservationResult.Fail($"Yeterli stok yok. Mevcut: {netAvailable}, İstenen: {request.Quantity}");
                }

                var reservation = new StockReservation
                {
                    ProductId = request.ProductId,
                    WarehouseId = request.WarehouseId,
                    Quantity = request.Quantity,
                    ReferenceType = request.ReferenceType,
                    ReferenceId = request.ReferenceId,
                    ExpiresAt = request.ExpiresAt,
                    ReservedBy = _authService.CurrentUser?.AdSoyad ?? "Sistem",
                    IsActive = true
                };

                context.StockReservations.Add(reservation);
                await unitOfWork.CommitAsync(cancellationToken);

                return ReservationResult.Ok(reservation.Id);
            }
            finally
            {
                _stockLock.Release();
            }
        }

        public async Task<bool> CancelReservationAsync(int reservationId, CancellationToken cancellationToken = default)
        {
            if (!_authorizationService.IsAuthorized(ApplicationPermission.AdjustInventory))
                return false;

            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;

            var reservation = await context.StockReservations.FindAsync(new object[] { reservationId }, cancellationToken);
            if (reservation == null || !reservation.IsActive)
                return false;

            reservation.IsActive = false;
            await unitOfWork.CommitAsync(cancellationToken);

            return true;
        }

        public async Task<int> GetReservedQuantityAsync(int productId, int warehouseId, CancellationToken cancellationToken = default)
        {
            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;
            var nowUtc = DateTime.UtcNow;

            return await context.StockReservations
                .AsNoTracking()
                .Where(r => r.ProductId == productId && r.WarehouseId == warehouseId && r.IsActive)
                .Where(r => !r.ExpiresAt.HasValue || r.ExpiresAt > nowUtc)
                .SumAsync(r => r.Quantity, cancellationToken);
        }

        public async Task<Dictionary<int, int>> GetReservedQuantitiesByProductIdsAsync(IEnumerable<int> productIds, CancellationToken cancellationToken = default)
        {
            var ids = productIds?
                .Where(id => id > 0)
                .Distinct()
                .ToList();

            if (ids == null || ids.Count == 0)
                return new Dictionary<int, int>();

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var nowUtc = DateTime.UtcNow;

            return await context.StockReservations
                .AsNoTracking()
                .Where(r => ids.Contains(r.ProductId) && r.IsActive)
                .Where(r => !r.ExpiresAt.HasValue || r.ExpiresAt > nowUtc)
                .GroupBy(r => r.ProductId)
                .Select(g => new { ProductId = g.Key, Total = g.Sum(r => r.Quantity) })
                .ToDictionaryAsync(x => x.ProductId, x => x.Total, cancellationToken);
        }

        // ======================== STOK GÖRSELLERİ ========================

        public async Task<InventoryImage> AddInventoryImageAsync(InventoryImageRequest request, CancellationToken cancellationToken = default)
        {
            EnsureInventoryMutationAuthorized();

            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;

            var image = new InventoryImage
            {
                ProductId = request.ProductId,
                WarehouseId = request.WarehouseId,
                ImagePath = request.ImagePath,
                ThumbnailPath = request.ThumbnailPath ?? request.ImagePath,
                Description = request.Description ?? string.Empty,
                UploadedBy = request.UploadedBy,
                UploadedAt = DateTime.UtcNow
            };

            context.InventoryImages.Add(image);
            await unitOfWork.CommitAsync(cancellationToken);

            return image;
        }

        public async Task<IEnumerable<InventoryImage>> GetInventoryImagesAsync(int productId, int warehouseId, CancellationToken cancellationToken = default)
        {
            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;

            return await context.InventoryImages
                .Where(i => i.ProductId == productId && i.WarehouseId == warehouseId)
                .OrderByDescending(i => i.UploadedAt)
                .ToListAsync(cancellationToken);
        }

        public async Task<bool> DeleteInventoryImageAsync(int imageId, CancellationToken cancellationToken = default)
        {
            if (!_authorizationService.IsAuthorized(ApplicationPermission.DeleteRecords))
                return false;

            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;

            var image = await context.InventoryImages.FindAsync(new object[] { imageId }, cancellationToken);
            if (image == null)
                return false;

            context.InventoryImages.Remove(image);
            await unitOfWork.CommitAsync(cancellationToken);

            return true;
        }

        // ======================== BATCH OPERATIONS ========================

        public async Task<BatchOperationResult> AddStockBatchAsync(IEnumerable<BatchStockEntry> entries, CancellationToken cancellationToken = default)
        {
            var authorization = _authorizationService.Authorize(ApplicationPermission.AdjustInventory);
            if (authorization.IsFailure)
            {
                var denied = new BatchOperationResult { Success = false, FailureCount = 1 };
                denied.Errors.Add(authorization.Error);
                return denied;
            }

            var result = new BatchOperationResult { Success = true };

            await _stockLock.WaitAsync(cancellationToken);
            try
            {
                using var unitOfWork = new UnitOfWork(_dbContextFactory);
                var context = unitOfWork.Context;

                try
                {
                    await unitOfWork.ExecuteInTransactionAsync(async () =>
                    {
                        result.SuccessCount = 0;
                        foreach (var entry in entries)
                        {
                            var inventory = await context.Inventories
                                .FirstOrDefaultAsync(i => i.ProductId == entry.ProductId && i.WarehouseId == 1, cancellationToken);

                            if (inventory == null)
                            {
                                inventory = new Inventory
                                {
                                    ProductId = entry.ProductId,
                                    WarehouseId = 1,
                                    Quantity = entry.Quantity,
                                    AverageCost = entry.UnitCost
                                };
                                context.Inventories.Add(inventory);
                            }
                            else
                            {
                                decimal currentValue = inventory.Quantity * inventory.AverageCost;
                                decimal newValue = entry.Quantity * entry.UnitCost;
                                int totalQty = inventory.Quantity + entry.Quantity;

                                if (totalQty > 0)
                                    inventory.AverageCost = (currentValue + newValue) / totalQty;

                                inventory.Quantity += entry.Quantity;
                            }

                            var transaction = new StockTransaction
                            {
                                Date = DateTime.UtcNow,
                                ProductId = entry.ProductId,
                                TargetWarehouseId = 1,
                                Quantity = entry.Quantity,
                                TransactionType = StockTransactionType.Purchase,
                                UnitCost = entry.UnitCost,
                                ReferenceId = entry.ReferenceId,
                                UserId = _authService.CurrentUser?.AdSoyad ?? "Sistem"
                            };
                            context.StockTransactions.Add(transaction);

                            result.SuccessCount++;
                        }
                    }, cancellationToken);
                }
                catch (DbUpdateConcurrencyException)
                {
                    result.Success = false;
                    result.FailureCount = entries.Count();
                    result.Errors.Add("Eşzamanlı işlem çakışması tespit edildi. Lütfen tekrar deneyiniz.");
                }
                catch (Exception ex)
                {
                    result.Success = false;
                    result.FailureCount = entries.Count();
                    result.Errors.Add($"Toplu stok girişi başarısız: {ex.Message}");
                }
            }
            finally
            {
                _stockLock.Release();
            }

            return result;
        }

        private void WriteAudit(AuditActionType action, string entity, string? recordId, string description)
        {
            var result = _auditTrail.WriteAsync(action, entity, recordId, description).GetAwaiter().GetResult();
            if (result.IsFailure)
                System.Diagnostics.Debug.WriteLine(result.Error);
        }

        private void EnsureInventoryMutationAuthorized()
        {
            var authorization = _authorizationService.Authorize(ApplicationPermission.AdjustInventory);
            if (authorization.IsFailure)
                throw new UnauthorizedAccessException(authorization.Error);
        }

        // ======================== SON KULLANMA TARİHİ ========================

        public async Task<IEnumerable<ExpiringStock>> GetExpiringStockAsync(int daysThreshold = 30, int? warehouseId = null, CancellationToken cancellationToken = default)
        {
            using var unitOfWork = new UnitOfWork(_dbContextFactory);
            var context = unitOfWork.Context;

            var nowUtc = DateTime.UtcNow;
            var thresholdDate = nowUtc.AddDays(daysThreshold);

            var query = from ps in context.ProductSerials
                        join p in context.Products on ps.ProductId equals p.Id
                        join i in context.Inventories on p.Id equals i.ProductId
                        join w in context.Warehouses on i.WarehouseId equals w.Id
                        where ps.ExpiryDate.HasValue
                        where ps.ExpiryDate <= thresholdDate
                        where i.Quantity > 0
                        select new ExpiringStock
                        {
                            ProductId = p.Id,
                            ProductName = p.ProductName,
                            SerialNumber = ps.SerialNumber,
                            ExpiryDate = ps.ExpiryDate!.Value,
                            DaysUntilExpiry = (ps.ExpiryDate.Value - nowUtc).Days,
                            Quantity = i.Quantity,
                            WarehouseName = w.Name
                        };

            if (warehouseId.HasValue)
                query = query.Where(x => x.Quantity > 0);

            return await query
                .OrderBy(x => x.ExpiryDate)
                .Take(100)
                .ToListAsync(cancellationToken);
        }

        // ======================== S3: BURN-RATE, SERİ NO İZLENEBİLİRLİĞİ & ARAÇ STOĞU ========================

        public async Task<IReadOnlyList<BurnRateReorderSuggestion>> GetBurnRateReorderSuggestionsAsync(
            int lookbackDays = 30,
            int take = 100,
            CancellationToken cancellationToken = default)
        {
            var safeDays = Math.Clamp(lookbackDays, 7, 180);
            var safeTake = Math.Clamp(take, 1, 300);
            var nowUtc = DateTime.UtcNow;
            var sinceUtc = nowUtc.AddDays(-safeDays);

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var outgoingTypes = new[]
            {
                StockTransactionType.Sale,
                StockTransactionType.ServiceUsage,
                StockTransactionType.AdjustmentMinus
            };

            var burnByProduct = await context.StockTransactions.AsNoTracking()
                .Where(t => t.ProductId.HasValue && t.Date >= sinceUtc && outgoingTypes.Contains(t.TransactionType))
                .GroupBy(t => t.ProductId!.Value)
                .Select(g => new { ProductId = g.Key, TotalOut = g.Sum(t => t.Quantity) })
                .ToDictionaryAsync(x => x.ProductId, x => x.TotalOut, cancellationToken);

            var candidateIds = burnByProduct.Where(kv => kv.Value > 0).Select(kv => kv.Key).ToList();

            var products = await context.Products.AsNoTracking()
                .Include(p => p.Supplier)
                .Where(p =>
                    (p.MinStockLevel > 0 && p.TotalStockQuantity <= p.MinStockLevel) ||
                    p.TotalStockQuantity <= 0 ||
                    candidateIds.Contains(p.Id))
                .OrderBy(p => p.TotalStockQuantity)
                .Take(safeTake * 2)
                .Select(p => new
                {
                    p.Id,
                    p.SKU,
                    p.ProductName,
                    p.SupplierId,
                    SupplierName = p.Supplier != null
                        ? (string.IsNullOrWhiteSpace(p.Supplier.CompanyName) ? p.Supplier.Name : p.Supplier.CompanyName)
                        : (string.IsNullOrWhiteSpace(p.SupplierName) ? "Tedarikçi Atanmamış" : p.SupplierName),
                    SupplierPhone = p.Supplier != null ? p.Supplier.Phone : string.Empty,
                    p.TotalStockQuantity,
                    p.MinStockLevel,
                    LeadTimeDays = p.LeadTimeDays > 0 ? p.LeadTimeDays : 3,
                    p.PurchasePrice
                })
                .ToListAsync(cancellationToken);

            var productIds = products.Select(p => p.Id).ToList();
            var reservedMap = await GetReservedQuantitiesByProductIdsAsync(productIds, cancellationToken);

            var results = new List<BurnRateReorderSuggestion>();
            foreach (var p in products)
            {
                var reserved = reservedMap.TryGetValue(p.Id, out var r) ? r : 0;
                var available = Math.Max(0, p.TotalStockQuantity - reserved);
                var totalOut = burnByProduct.TryGetValue(p.Id, out var o) ? o : 0;
                var dailyBurn = totalOut > 0 ? Math.Round((decimal)totalOut / safeDays, 2) : 0m;
                int? daysRemaining = dailyBurn > 0m ? (int)Math.Floor(available / dailyBurn) : (int?)null;

                bool needsReorder = available <= p.MinStockLevel ||
                                    available <= 0 ||
                                    (daysRemaining.HasValue && daysRemaining.Value <= p.LeadTimeDays + 10);
                if (!needsReorder) continue;

                var burnTarget = dailyBurn > 0m
                    ? (int)Math.Ceiling(dailyBurn * (p.LeadTimeDays + 14))
                    : 0;
                var minTarget = p.MinStockLevel > 0 ? p.MinStockLevel * 2 : 5;
                var targetStock = Math.Max(burnTarget, minTarget);
                var suggestedQty = Math.Max(1, targetStock - available);

                results.Add(new BurnRateReorderSuggestion
                {
                    ProductId = p.Id,
                    Sku = p.SKU,
                    ProductName = p.ProductName,
                    SupplierId = p.SupplierId,
                    SupplierName = p.SupplierName,
                    SupplierPhone = p.SupplierPhone,
                    PhysicalStock = p.TotalStockQuantity,
                    ReservedStock = reserved,
                    MinStockLevel = p.MinStockLevel,
                    LeadTimeDays = p.LeadTimeDays,
                    DailyBurnRate = dailyBurn,
                    DaysRemaining = daysRemaining,
                    SuggestedOrderQuantity = suggestedQty,
                    PurchasePrice = p.PurchasePrice
                });
            }

            return results
                .OrderBy(x => x.DaysRemaining ?? int.MaxValue)
                .ThenBy(x => x.AvailableStock)
                .Take(safeTake)
                .ToList();
        }

        public async Task<SerialTraceResult?> TraceSerialNumberAsync(
            string serialNumber,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(serialNumber)) return null;
            var normalized = serialNumber.Trim();

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var serial = await context.ProductSerials.AsNoTracking()
                .FirstOrDefaultAsync(s => s.SerialNumber.ToLower() == normalized.ToLower(), cancellationToken);

            var movements = await context.StockTransactions.AsNoTracking()
                .Include(t => t.SourceWarehouse)
                .Include(t => t.TargetWarehouse)
                .Where(t => t.SerialNumber != null && t.SerialNumber.ToLower() == normalized.ToLower())
                .OrderByDescending(t => t.Date)
                .Take(50)
                .Select(t => new SerialMovementItem
                {
                    DateUtc = t.Date,
                    TransactionType = t.TransactionType.ToString(),
                    SourceWarehouse = t.SourceWarehouse != null ? t.SourceWarehouse.Name : "-",
                    TargetWarehouse = t.TargetWarehouse != null ? t.TargetWarehouse.Name : "-",
                    ReferenceId = t.ReferenceId,
                    Description = t.Description
                })
                .ToListAsync(cancellationToken);

            if (serial is null && movements.Count == 0)
                return null;

            Product? product = null;
            string currentWh = "-";
            string poInvoice = "-";
            string supplierName = "-";
            DateTime? purchasedAt = null;
            string customerName = "-";

            if (serial != null)
            {
                product = await context.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == serial.ProductId, cancellationToken);
                if (serial.CurrentWarehouseId.HasValue)
                {
                    currentWh = await context.Warehouses.AsNoTracking()
                        .Where(w => w.Id == serial.CurrentWarehouseId.Value)
                        .Select(w => w.Name)
                        .FirstOrDefaultAsync(cancellationToken) ?? "-";
                }
                if (serial.PurchaseOrderId.HasValue)
                {
                    var po = await context.PurchaseOrders.AsNoTracking()
                        .Include(o => o.Supplier)
                        .Where(o => o.Id == serial.PurchaseOrderId.Value)
                        .Select(o => new
                        {
                            o.InvoiceNumber,
                            o.OrderDate,
                            SupplierName = string.IsNullOrWhiteSpace(o.Supplier.CompanyName) ? o.Supplier.Name : o.Supplier.CompanyName
                        })
                        .FirstOrDefaultAsync(cancellationToken);
                    if (po != null)
                    {
                        poInvoice = po.InvoiceNumber;
                        supplierName = po.SupplierName;
                        purchasedAt = po.OrderDate;
                    }
                }
                if (serial.ServiceJobId.HasValue)
                {
                    customerName = await context.ServiceJobs.AsNoTracking()
                        .Include(j => j.Customer)
                        .Where(j => j.Id == serial.ServiceJobId.Value)
                        .Select(j => j.Customer != null
                            ? (string.IsNullOrWhiteSpace(j.Customer.FullName) ? j.Customer.CompanyName : j.Customer.FullName)
                            : $"İş Emri #{j.Id}")
                        .FirstOrDefaultAsync(cancellationToken) ?? "-";
                }
            }

            return new SerialTraceResult
            {
                SerialNumber = serial?.SerialNumber ?? normalized,
                ProductId = serial?.ProductId ?? 0,
                Sku = product?.SKU ?? "-",
                ProductName = product?.ProductName ?? "Seri No Hareketi",
                CurrentWarehouseName = currentWh,
                PurchaseOrderId = serial?.PurchaseOrderId,
                PurchaseInvoiceNo = poInvoice,
                SupplierName = supplierName,
                PurchasedAtUtc = purchasedAt,
                ServiceJobId = serial?.ServiceJobId,
                CustomerName = customerName,
                WarrantyEndDateUtc = serial?.WarrantyEndDateUtc,
                ExpiryDate = serial?.ExpiryDate,
                Movements = movements
            };
        }

        public async Task<IReadOnlyList<VehicleStockSummaryItem>> GetVehicleStockSummaryAsync(CancellationToken cancellationToken = default)
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await context.Inventories.AsNoTracking()
                .Where(i => i.Quantity > 0 && i.Warehouse.IsActive && i.Warehouse.Type == WarehouseType.Vehicle && i.Product != null)
                .OrderBy(i => i.Warehouse.Name)
                .ThenBy(i => i.Product!.ProductName)
                .Take(250)
                .Select(i => new VehicleStockSummaryItem
                {
                    WarehouseId = i.WarehouseId!.Value,
                    WarehouseName = i.Warehouse.Name,
                    ProductId = i.ProductId!.Value,
                    Sku = i.Product!.SKU,
                    ProductName = i.Product.ProductName,
                    Quantity = i.Quantity
                })
                .ToListAsync(cancellationToken);
        }
    }
}
