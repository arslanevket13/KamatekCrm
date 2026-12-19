using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: customer-ledger-engine-service
public sealed class CustomerLedgerService : ICustomerLedgerService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IWorkstationDataChangeNotifier? _workstationNotifier;
    private readonly ILogger<CustomerLedgerService>? _logger;

    public CustomerLedgerService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IWorkstationDataChangeNotifier? workstationNotifier = null,
        ILogger<CustomerLedgerService>? logger = null)
    {
        _dbContextFactory = dbContextFactory;
        _workstationNotifier = workstationNotifier;
        _logger = logger;
    }

    public async Task<Result<IReadOnlyList<int>>> AddDebtOrInstallmentPlanAsync(
        CreateDebtRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || request.CustomerId <= 0)
            return Result.Failure<IReadOnlyList<int>>("Geçerli bir müşteri seçilmelidir.");

        var totalAmount = FinancialCalculator.RoundMoney(request.TotalAmount);
        if (totalAmount <= 0m)
            return Result.Failure<IReadOnlyList<int>>("Borç tutarı sıfırdan büyük olmalıdır.");

        if (request.DueDateUtc == default)
            return Result.Failure<IReadOnlyList<int>>("Vade tarihi zorunludur.");

        var downPayment = FinancialCalculator.RoundMoney(Math.Max(0m, request.DownPaymentAmount));
        if (downPayment > totalAmount)
            return Result.Failure<IReadOnlyList<int>>("Peşinat tutarı toplam borçtan büyük olamaz.");

        var installmentCount = Math.Max(1, request.InstallmentCount);
        var description = string.IsNullOrWhiteSpace(request.Description) ? "Cari Borçlandırma" : request.Description.Trim();
        var refNo = TrimOrNull(request.ReferenceNo, 64);
        var actor = NormalizeActor(request.PerformedBy);
        var nowUtc = DateTime.UtcNow;
        var baseDueUtc = EnsureUtc(request.DueDateUtc);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var result = await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var customer = await context.Customers.FirstOrDefaultAsync(c => c.Id == request.CustomerId, cancellationToken);
                if (customer is null)
                    return Result.Failure<IReadOnlyList<int>>($"Müşteri bulunamadı (ID: {request.CustomerId}).");

                var createdDebts = new List<Transaction>();

                if (installmentCount == 1 && (request.CustomInstallments is null || request.CustomInstallments.Count == 0))
                {
                    var remainingAfterDown = FinancialCalculator.RoundMoney(Math.Max(0m, totalAmount - downPayment));
                    var debt = new Transaction
                    {
                        CustomerId = request.CustomerId,
                        ServiceJobId = request.ServiceJobId,
                        SalesOrderId = request.SalesOrderId,
                        Amount = totalAmount,
                        RemainingAmount = remainingAfterDown,
                        Date = nowUtc,
                        DueDateUtc = baseDueUtc,
                        Type = TransactionType.Debt,
                        PaymentMethod = PaymentMethod.OnAccount,
                        PaymentMethodCode = "OnAccount",
                        ReferenceNo = refNo,
                        InvoiceNo = refNo,
                        ReceiptDocumentId = request.ReceiptDocumentId,
                        Description = description,
                        RecordedByUser = actor
                    };
                    context.Transactions.Add(debt);
                    createdDebts.Add(debt);
                }
                else
                {
                    var groupId = Guid.NewGuid();
                    var financedAmount = FinancialCalculator.RoundMoney(totalAmount - downPayment);
                    var schedule = BuildInstallmentSchedule(financedAmount, installmentCount, baseDueUtc, request.CustomInstallments);
                    if (schedule.Count == 0)
                        return Result.Failure<IReadOnlyList<int>>("Geçerli taksit planı oluşturulamadı.");

                    var scheduleSum = FinancialCalculator.RoundMoney(schedule.Sum(s => s.Amount));
                    if (Math.Abs(scheduleSum - financedAmount) > 0.01m)
                        return Result.Failure<IReadOnlyList<int>>($"Taksit toplamı ({scheduleSum:N2} ₺) kalan tutara ({financedAmount:N2} ₺) eşit olmalıdır.");

                    // Peşinat varsa ayrı anında kapanan peşinat borç satırı + tahsilat satırı
                    if (downPayment > 0m)
                    {
                        var downDebt = new Transaction
                        {
                            CustomerId = request.CustomerId,
                            ServiceJobId = request.ServiceJobId,
                            SalesOrderId = request.SalesOrderId,
                            Amount = downPayment,
                            RemainingAmount = 0m,
                            Date = nowUtc,
                            DueDateUtc = nowUtc,
                            Type = TransactionType.Debt,
                            PaymentMethod = PaymentMethod.OnAccount,
                            PaymentMethodCode = "OnAccount",
                            ReferenceNo = refNo,
                            InvoiceNo = refNo,
                            InstallmentGroupId = groupId,
                            InstallmentIndex = 0,
                            InstallmentCount = schedule.Count,
                            ReceiptDocumentId = request.ReceiptDocumentId,
                            Description = $"{description} (Peşinat)",
                            RecordedByUser = actor
                        };
                        context.Transactions.Add(downDebt);
                        createdDebts.Add(downDebt);
                    }

                    for (int i = 0; i < schedule.Count; i++)
                    {
                        var item = schedule[i];
                        var instDebt = new Transaction
                        {
                            CustomerId = request.CustomerId,
                            ServiceJobId = request.ServiceJobId,
                            SalesOrderId = request.SalesOrderId,
                            Amount = item.Amount,
                            RemainingAmount = item.Amount,
                            Date = nowUtc,
                            DueDateUtc = EnsureUtc(item.DueDateUtc),
                            Type = TransactionType.Debt,
                            PaymentMethod = PaymentMethod.OnAccount,
                            PaymentMethodCode = "OnAccount",
                            ReferenceNo = refNo,
                            InvoiceNo = refNo,
                            InstallmentGroupId = groupId,
                            InstallmentIndex = i + 1,
                            InstallmentCount = schedule.Count,
                            ReceiptDocumentId = request.ReceiptDocumentId,
                            Description = string.IsNullOrWhiteSpace(item.Note)
                                ? $"{description} (Taksit {i + 1}/{schedule.Count})"
                                : $"{description} (Taksit {i + 1}/{schedule.Count} — {item.Note.Trim()})",
                            RecordedByUser = actor
                        };
                        context.Transactions.Add(instDebt);
                        createdDebts.Add(instDebt);
                    }
                }

                await context.SaveChangesAsync(cancellationToken);

                // Peşinat > 0 ise atomik tahsilat + mahsup + kasa kaydı
                if (downPayment > 0m && createdDebts.Count > 0)
                {
                    var methodCode = NormalizeMethodCode(request.DownPaymentMethodCode);
                    var paymentEnum = MapPaymentMethodEnum(methodCode);
                    var downPaymentTx = new Transaction
                    {
                        CustomerId = request.CustomerId,
                        ServiceJobId = request.ServiceJobId,
                        SalesOrderId = request.SalesOrderId,
                        Amount = downPayment,
                        RemainingAmount = 0m,
                        Date = nowUtc,
                        Type = TransactionType.Payment,
                        PaymentMethod = paymentEnum,
                        PaymentMethodCode = methodCode,
                        ReferenceNo = refNo,
                        InvoiceNo = refNo,
                        ReceiptDocumentId = request.ReceiptDocumentId,
                        Description = $"{description} — Peşinat Tahsilatı",
                        RecordedByUser = actor
                    };
                    context.Transactions.Add(downPaymentTx);
                    await context.SaveChangesAsync(cancellationToken);

                    context.TransactionAllocations.Add(new TransactionAllocation
                    {
                        CustomerId = request.CustomerId,
                        PaymentTransactionId = downPaymentTx.Id,
                        DebtTransactionId = createdDebts[0].Id,
                        AllocatedAmount = downPayment,
                        DiscountApplied = 0m,
                        AllocatedAtUtc = nowUtc,
                        IsReversed = false
                    });

                    if (IsCashImmediateMethod(methodCode))
                    {
                        context.CashTransactions.Add(new CashTransaction
                        {
                            CustomerId = request.CustomerId,
                            Amount = downPayment,
                            Date = nowUtc,
                            TransactionType = MapCashIncomeType(methodCode),
                            PaymentMethod = paymentEnum,
                            Description = $"{customer.FullName} — {description} Peşinat",
                            Category = "Cari Tahsilat",
                            ReferenceNumber = refNo ?? $"TX-{downPaymentTx.Id}",
                            CreatedBy = actor,
                            CreatedAt = nowUtc
                        });
                    }
                }

                customer.LastInteractionDate = nowUtc;
                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success<IReadOnlyList<int>>(createdDebts.Select(d => d.Id).ToList());
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                _logger?.LogError(ex, "Cari borçlandırma/taksit planı kaydedilemedi (CustomerId={CustomerId}).", request.CustomerId);
                return Result.Failure<IReadOnlyList<int>>($"Borçlandırma kaydedilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);

        if (result.IsSuccess)
            PublishLedgerChanged(request.CustomerId);

        return result;
    }

    public async Task<Result<CollectionResultDto>> RecordCollectionAsync(
        RecordCollectionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || request.CustomerId <= 0)
            return Result.Failure<CollectionResultDto>("Geçerli bir müşteri seçilmelidir.");

        if (request.Lines is null || request.Lines.Count == 0)
            return Result.Failure<CollectionResultDto>("En az bir tahsilat satırı girilmelidir.");

        var settlementDiscount = FinancialCalculator.RoundMoney(Math.Max(0m, request.SettlementDiscountAmount));
        foreach (var line in request.Lines)
        {
            if (FinancialCalculator.RoundMoney(line.Amount) <= 0m)
                return Result.Failure<CollectionResultDto>("Tüm tahsilat satırlarının tutarı sıfırdan büyük olmalıdır.");

            var code = NormalizeMethodCode(line.PaymentMethodCode);
            if (code is "Check" or "PromissoryNote" && string.IsNullOrWhiteSpace(line.InstrumentDocumentNumber))
                return Result.Failure<CollectionResultDto>("Çek veya Senet tahsilatında evrak numarası zorunludur.");
        }

        var actor = NormalizeActor(request.PerformedBy);
        var nowUtc = DateTime.UtcNow;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var result = await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var customer = await context.Customers.FirstOrDefaultAsync(c => c.Id == request.CustomerId, cancellationToken);
                if (customer is null)
                    return Result.Failure<CollectionResultDto>($"Müşteri bulunamadı (ID: {request.CustomerId}).");

                var createdPaymentIds = new List<int>();
                var createdInstrumentIds = new List<long>();
                var createdPayments = new List<Transaction>();
                decimal totalCollected = 0m;

                // 1) Her ödeme satırı için Transaction + (Nakit/Havale/POS ise Kasa, Çek/Senet ise Portföy)
                foreach (var line in request.Lines)
                {
                    var lineAmount = FinancialCalculator.RoundMoney(line.Amount);
                    var methodCode = NormalizeMethodCode(line.PaymentMethodCode);
                    var paymentEnum = MapPaymentMethodEnum(methodCode);
                    var lineRef = TrimOrNull(line.ReferenceNo ?? line.InstrumentDocumentNumber, 64);
                    var lineDocId = line.ReceiptDocumentId ?? request.ReceiptDocumentId;

                    var txDesc = !string.IsNullOrWhiteSpace(request.Description)
                        ? $"{request.Description.Trim()} ({GetMethodDisplayName(methodCode)})"
                        : $"Cari Tahsilat ({GetMethodDisplayName(methodCode)})";

                    var paymentTx = new Transaction
                    {
                        CustomerId = request.CustomerId,
                        Amount = lineAmount,
                        RemainingAmount = 0m,
                        Date = nowUtc,
                        Type = TransactionType.Payment,
                        PaymentMethod = paymentEnum,
                        PaymentMethodCode = methodCode,
                        ReferenceNo = lineRef,
                        InvoiceNo = lineRef,
                        ReceiptDocumentId = lineDocId,
                        Description = txDesc,
                        RecordedByUser = actor
                    };
                    context.Transactions.Add(paymentTx);
                    await context.SaveChangesAsync(cancellationToken);

                    createdPaymentIds.Add(paymentTx.Id);
                    createdPayments.Add(paymentTx);
                    totalCollected = FinancialCalculator.RoundMoney(totalCollected + lineAmount);

                    if (IsCashImmediateMethod(methodCode))
                    {
                        context.CashTransactions.Add(new CashTransaction
                        {
                            CustomerId = request.CustomerId,
                            Amount = lineAmount,
                            Date = nowUtc,
                            TransactionType = MapCashIncomeType(methodCode),
                            PaymentMethod = paymentEnum,
                            Description = $"{customer.FullName} — {txDesc}",
                            Category = "Cari Tahsilat",
                            ReferenceNumber = lineRef ?? $"TX-{paymentTx.Id}",
                            CreatedBy = actor,
                            CreatedAt = nowUtc
                        });
                    }
                    else if (methodCode is "Check" or "PromissoryNote")
                    {
                        var instrument = new CustomerPaymentInstrument
                        {
                            CustomerId = request.CustomerId,
                            LinkedTransactionId = paymentTx.Id,
                            InstrumentType = methodCode == "PromissoryNote"
                                ? PaymentInstrumentType.PromissoryNote
                                : PaymentInstrumentType.Check,
                            DocumentNumber = line.InstrumentDocumentNumber!.Trim(),
                            BankName = TrimOrNull(line.BankName, 120),
                            BranchName = TrimOrNull(line.BranchName, 120),
                            DrawerName = TrimOrNull(line.DrawerName ?? customer.FullName, 160),
                            Amount = lineAmount,
                            IssueDateUtc = nowUtc,
                            DueDateUtc = EnsureUtc(line.InstrumentDueDateUtc ?? nowUtc.AddDays(30)),
                            Status = PaymentInstrumentStatus.Portfolio,
                            ReceiptDocumentId = lineDocId,
                            CreatedAtUtc = nowUtc,
                            CreatedBy = actor,
                            IsDeleted = false
                        };
                        context.CustomerPaymentInstruments.Add(instrument);
                        await context.SaveChangesAsync(cancellationToken);
                        createdInstrumentIds.Add(instrument.Id);
                    }
                }

                // 2) Kapama İskontosu varsa ilk tahsilat hareketine kaydet + CreditNote yerine DiscountAmount ile izle
                var primaryPaymentTx = createdPayments[0];
                if (settlementDiscount > 0m)
                {
                    primaryPaymentTx.DiscountAmount = settlementDiscount;
                }

                // 3) Borç Mahsuplaşması (FIFO veya Manuel Seçim — asla negatif RemainingAmount yok!)
                var openDebts = await context.Transactions
                    .Where(t => t.CustomerId == request.CustomerId
                                && t.Type == TransactionType.Debt
                                && !t.IsReversed
                                && t.RemainingAmount > 0m)
                    .OrderBy(t => t.DueDateUtc ?? t.Date)
                    .ThenBy(t => t.Date)
                    .ThenBy(t => t.Id)
                    .ToListAsync(cancellationToken);

                decimal poolToAllocate = totalCollected;
                decimal discountPool = settlementDiscount;
                decimal totalAllocated = 0m;
                decimal totalDiscountApplied = 0m;

                if (request.AllocationMode == LedgerAllocationMode.ManualSelection &&
                    request.ManualAllocations is { Count: > 0 })
                {
                    var debtLookup = openDebts.ToDictionary(d => d.Id);
                    foreach (var alloc in request.ManualAllocations)
                    {
                        if (poolToAllocate <= 0m && discountPool <= 0m) break;
                        if (!debtLookup.TryGetValue(alloc.DebtTransactionId, out var debt)) continue;
                        if (debt.RemainingAmount <= 0m) continue;

                        var requested = FinancialCalculator.RoundMoney(Math.Max(0m, alloc.Amount));
                        var payApplied = FinancialCalculator.RoundMoney(Math.Min(debt.RemainingAmount, Math.Min(poolToAllocate, requested)));
                        debt.RemainingAmount = FinancialCalculator.RoundMoney(Math.Max(0m, debt.RemainingAmount - payApplied));
                        poolToAllocate = FinancialCalculator.RoundMoney(Math.Max(0m, poolToAllocate - payApplied));

                        decimal discApplied = 0m;
                        if (debt.RemainingAmount > 0m && discountPool > 0m)
                        {
                            discApplied = FinancialCalculator.RoundMoney(Math.Min(debt.RemainingAmount, discountPool));
                            debt.RemainingAmount = FinancialCalculator.RoundMoney(Math.Max(0m, debt.RemainingAmount - discApplied));
                            discountPool = FinancialCalculator.RoundMoney(Math.Max(0m, discountPool - discApplied));
                        }

                        if (payApplied > 0m || discApplied > 0m)
                        {
                            context.TransactionAllocations.Add(new TransactionAllocation
                            {
                                CustomerId = request.CustomerId,
                                PaymentTransactionId = primaryPaymentTx.Id,
                                DebtTransactionId = debt.Id,
                                AllocatedAmount = payApplied,
                                DiscountApplied = discApplied,
                                AllocatedAtUtc = nowUtc,
                                IsReversed = false
                            });
                            totalAllocated = FinancialCalculator.RoundMoney(totalAllocated + payApplied);
                            totalDiscountApplied = FinancialCalculator.RoundMoney(totalDiscountApplied + discApplied);
                        }
                    }
                }
                else
                {
                    foreach (var debt in openDebts)
                    {
                        if (poolToAllocate <= 0m && discountPool <= 0m) break;
                        if (debt.RemainingAmount <= 0m) continue;

                        var payApplied = FinancialCalculator.RoundMoney(Math.Min(debt.RemainingAmount, poolToAllocate));
                        debt.RemainingAmount = FinancialCalculator.RoundMoney(Math.Max(0m, debt.RemainingAmount - payApplied));
                        poolToAllocate = FinancialCalculator.RoundMoney(Math.Max(0m, poolToAllocate - payApplied));

                        decimal discApplied = 0m;
                        if (debt.RemainingAmount > 0m && discountPool > 0m)
                        {
                            discApplied = FinancialCalculator.RoundMoney(Math.Min(debt.RemainingAmount, discountPool));
                            debt.RemainingAmount = FinancialCalculator.RoundMoney(Math.Max(0m, debt.RemainingAmount - discApplied));
                            discountPool = FinancialCalculator.RoundMoney(Math.Max(0m, discountPool - discApplied));
                        }

                        if (payApplied > 0m || discApplied > 0m)
                        {
                            context.TransactionAllocations.Add(new TransactionAllocation
                            {
                                CustomerId = request.CustomerId,
                                PaymentTransactionId = primaryPaymentTx.Id,
                                DebtTransactionId = debt.Id,
                                AllocatedAmount = payApplied,
                                DiscountApplied = discApplied,
                                AllocatedAtUtc = nowUtc,
                                IsReversed = false
                            });
                            totalAllocated = FinancialCalculator.RoundMoney(totalAllocated + payApplied);
                            totalDiscountApplied = FinancialCalculator.RoundMoney(totalDiscountApplied + discApplied);
                        }
                    }
                }

                // Fazla ödeme (avans) güvenle RemainingAmount > 0 olarak ödeme üzerinde tutulur (negatif borç yok)
                var advanceCredit = FinancialCalculator.RoundMoney(Math.Max(0m, poolToAllocate));
                if (advanceCredit > 0m)
                {
                    primaryPaymentTx.RemainingAmount = advanceCredit;
                }

                // Uygulanan kapama iskontosunu netleştir
                primaryPaymentTx.DiscountAmount = totalDiscountApplied;

                customer.LastInteractionDate = nowUtc;
                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new CollectionResultDto(
                    CreatedPaymentTransactionIds: createdPaymentIds,
                    CreatedInstrumentIds: createdInstrumentIds,
                    TotalCollected: totalCollected,
                    TotalAllocated: totalAllocated,
                    DiscountApplied: totalDiscountApplied,
                    AdvanceCreditCreated: advanceCredit));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                _logger?.LogError(ex, "Tahsilat kaydedilemedi (CustomerId={CustomerId}).", request.CustomerId);
                return Result.Failure<CollectionResultDto>($"Tahsilat kaydedilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);

        if (result.IsSuccess)
            PublishLedgerChanged(request.CustomerId);

        return result;
    }

    public async Task<Result<CustomerInstrumentDto>> TransitionInstrumentStatusAsync(
        long instrumentId,
        string newStatus,
        string? note,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (instrumentId <= 0)
            return Result.Failure<CustomerInstrumentDto>("Geçerli bir çek/senet kaydı seçilmelidir.");

        var normalizedStatus = (newStatus ?? string.Empty).Trim();
        if (normalizedStatus is not (PaymentInstrumentStatus.Portfolio or PaymentInstrumentStatus.Deposited or PaymentInstrumentStatus.Cleared or PaymentInstrumentStatus.Bounced or PaymentInstrumentStatus.Returned))
            return Result.Failure<CustomerInstrumentDto>("Geçersiz evrak durumu.");

        var cleanActor = NormalizeActor(actor);
        var nowUtc = DateTime.UtcNow;
        int affectedCustomerId = 0;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var result = await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var inst = await context.CustomerPaymentInstruments
                    .Include(i => i.Customer)
                    .FirstOrDefaultAsync(i => i.Id == instrumentId, cancellationToken);
                if (inst is null)
                    return Result.Failure<CustomerInstrumentDto>("Çek/senet kaydı bulunamadı.");

                if (inst.Status == normalizedStatus)
                    return Result.Success(MapInstrumentDto(inst));

                if (inst.Status == PaymentInstrumentStatus.Cleared && normalizedStatus != PaymentInstrumentStatus.Bounced)
                    return Result.Failure<CustomerInstrumentDto>("Tahsil edilmiş evrakın durumu yalnızca karşılıksız/iade işlemiyle değiştirilebilir.");

                affectedCustomerId = inst.CustomerId;
                inst.Status = normalizedStatus;
                inst.StatusNote = TrimOrNull(note, 300);
                inst.UpdatedAtUtc = nowUtc;

                var typeLabel = PaymentInstrumentType.GetDisplayName(inst.InstrumentType);
                var customerName = inst.Customer?.FullName ?? $"Müşteri #{inst.CustomerId}";

                if (normalizedStatus == PaymentInstrumentStatus.Cleared && !inst.ClearedCashTransactionId.HasValue)
                {
                    var cashTx = new CashTransaction
                    {
                        CustomerId = inst.CustomerId,
                        Amount = inst.Amount,
                        Date = nowUtc,
                        TransactionType = CashTransactionType.TransferIncome,
                        PaymentMethod = PaymentMethod.Check,
                        Description = $"{customerName} — {typeLabel} Tahsilatı ({inst.DocumentNumber})",
                        Category = "Çek/Senet Tahsilatı",
                        ReferenceNumber = inst.DocumentNumber,
                        CreatedBy = cleanActor,
                        CreatedAt = nowUtc
                    };
                    context.CashTransactions.Add(cashTx);
                    await context.SaveChangesAsync(cancellationToken);
                    inst.ClearedCashTransactionId = cashTx.Id;
                }
                else if (normalizedStatus == PaymentInstrumentStatus.Bounced)
                {
                    // Karşılıksız: müşteri borcunu geri yükleyen telafi borç kaydı (eski satır silinmez)
                    context.Transactions.Add(new Transaction
                    {
                        CustomerId = inst.CustomerId,
                        Amount = inst.Amount,
                        RemainingAmount = inst.Amount,
                        Date = nowUtc,
                        DueDateUtc = nowUtc,
                        Type = TransactionType.Debt,
                        PaymentMethod = PaymentMethod.Check,
                        PaymentMethodCode = inst.InstrumentType,
                        ReferenceNo = inst.DocumentNumber,
                        InvoiceNo = inst.DocumentNumber,
                        Description = $"Karşılıksız {typeLabel} İadesi ({inst.DocumentNumber})",
                        DetailedNote = TrimOrNull(note, 300),
                        RecordedByUser = cleanActor
                    });

                    context.CustomerActivities.Add(new CustomerActivity
                    {
                        CustomerId = inst.CustomerId,
                        Type = ActivityType.Updated,
                        Description = $"UYARI: {typeLabel} #{inst.DocumentNumber} ({inst.Amount:N2} ₺) karşılıksız çıktı.",
                        CreatedBy = cleanActor,
                        CreatedDate = nowUtc
                    });
                }

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(MapInstrumentDto(inst));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                _logger?.LogError(ex, "Evrak durumu güncellenemedi (InstrumentId={InstrumentId}).", instrumentId);
                return Result.Failure<CustomerInstrumentDto>($"Evrak durumu güncellenemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);

        if (result.IsSuccess && affectedCustomerId > 0)
            PublishLedgerChanged(affectedCustomerId);

        return result;
    }

    public async Task<Result<int>> ReverseTransactionAsync(
        int transactionId,
        string reason,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (transactionId <= 0)
            return Result.Failure<int>("Geçerli bir cari hareket seçilmelidir.");

        var cleanReason = (reason ?? string.Empty).Trim();
        if (cleanReason.Length < 5)
            return Result.Failure<int>("Ters kayıt (storno) gerekçesi en az 5 karakter olmalıdır.");
        if (cleanReason.Length > 300) cleanReason = cleanReason[..300];

        var cleanActor = NormalizeActor(actor);
        var nowUtc = DateTime.UtcNow;
        int affectedCustomerId = 0;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var result = await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var orig = await context.Transactions.FirstOrDefaultAsync(t => t.Id == transactionId, cancellationToken);
                if (orig is null)
                    return Result.Failure<int>("Cari hareket bulunamadı.");

                if (orig.IsReversed)
                    return Result.Failure<int>("Bu hareket zaten ters kayıt (storno) ile iptal edilmiş.");

                affectedCustomerId = orig.CustomerId ?? 0;

                orig.IsReversed = true;
                orig.ReversalReason = cleanReason;
                orig.ReversedAtUtc = nowUtc;
                orig.ReversedBy = cleanActor;
                orig.RemainingAmount = 0m;

                // Ters mahsup: ödeme iptal ediliyorsa kapattığı borçların RemainingAmount değerini geri yükle
                var allocations = await context.TransactionAllocations
                    .Where(a => !a.IsReversed && (a.PaymentTransactionId == orig.Id || a.DebtTransactionId == orig.Id))
                    .ToListAsync(cancellationToken);

                if (allocations.Count > 0)
                {
                    var debtIds = allocations.Select(a => a.DebtTransactionId).Distinct().ToList();
                    var relatedDebts = await context.Transactions
                        .Where(t => debtIds.Contains(t.Id))
                        .ToDictionaryAsync(t => t.Id, cancellationToken);

                    foreach (var alloc in allocations)
                    {
                        alloc.IsReversed = true;
                        if (orig.Type == TransactionType.Payment &&
                            relatedDebts.TryGetValue(alloc.DebtTransactionId, out var debt) &&
                            !debt.IsReversed)
                        {
                            var restore = FinancialCalculator.RoundMoney(alloc.AllocatedAmount + alloc.DiscountApplied);
                            debt.RemainingAmount = FinancialCalculator.RoundMoney(
                                Math.Min(debt.Amount, debt.RemainingAmount + restore));
                        }
                    }
                }

                // Append-only ters kayıt (offsetting transaction)
                var reversalType = orig.Type switch
                {
                    TransactionType.Debt => TransactionType.CreditNote,
                    TransactionType.Payment => TransactionType.Refund,
                    TransactionType.CreditNote => TransactionType.Debt,
                    TransactionType.Refund => TransactionType.Payment,
                    _ => TransactionType.CreditNote
                };

                var reversalTx = new Transaction
                {
                    CustomerId = orig.CustomerId,
                    ServiceJobId = orig.ServiceJobId,
                    SalesOrderId = orig.SalesOrderId,
                    Amount = orig.Amount,
                    RemainingAmount = 0m,
                    Date = nowUtc,
                    Type = reversalType,
                    PaymentMethod = orig.PaymentMethod,
                    PaymentMethodCode = orig.PaymentMethodCode,
                    ReferenceNo = orig.ReferenceNo,
                    InvoiceNo = orig.InvoiceNo,
                    ReversalOfTransactionId = orig.Id,
                    ReversalReason = cleanReason,
                    Description = $"[STORNO #{orig.Id}] {orig.Description}",
                    DetailedNote = cleanReason,
                    RecordedByUser = cleanActor
                };
                context.Transactions.Add(reversalTx);

                // Ödeme nakit/havale/POS kasasına yazıldıysa ters kasa hareketi ekle
                var origMethodCode = orig.PaymentMethodCode ?? orig.PaymentMethod?.ToString() ?? "Cash";
                if (orig.Type == TransactionType.Payment && IsCashImmediateMethod(origMethodCode))
                {
                    context.CashTransactions.Add(new CashTransaction
                    {
                        CustomerId = orig.CustomerId,
                        Amount = orig.Amount,
                        Date = nowUtc,
                        TransactionType = MapCashExpenseType(origMethodCode),
                        PaymentMethod = orig.PaymentMethod ?? PaymentMethod.Cash,
                        Description = $"[STORNO #{orig.Id}] {orig.Description} — {cleanReason}",
                        Category = "Cari Storno İadesi",
                        ReferenceNumber = $"STORNO-{orig.Id}",
                        CreatedBy = cleanActor,
                        CreatedAt = nowUtc
                    });
                }

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(reversalTx.Id);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                _logger?.LogError(ex, "Ters kayıt (storno) oluşturulamadı (TxId={TxId}).", transactionId);
                return Result.Failure<int>($"Ters kayıt oluşturulamadı: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);

        if (result.IsSuccess && affectedCustomerId > 0)
            PublishLedgerChanged(affectedCustomerId);

        return result;
    }

    public async Task<Result<CustomerLedgerSummaryDto>> GetCustomerLedgerSummaryAsync(
        int customerId,
        CancellationToken cancellationToken = default)
    {
        if (customerId <= 0)
            return Result.Failure<CustomerLedgerSummaryDto>("Geçerli bir müşteri seçilmelidir.");

        try
        {
            var nowUtc = DateTime.UtcNow;
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var transactions = await context.Transactions.AsNoTracking()
                .Where(t => t.CustomerId == customerId && !t.IsReversed)
                .OrderByDescending(t => t.Date)
                .ToListAsync(cancellationToken);

            var instruments = await context.CustomerPaymentInstruments.AsNoTracking()
                .Where(i => i.CustomerId == customerId)
                .OrderBy(i => i.DueDateUtc)
                .ToListAsync(cancellationToken);

            decimal totalDebt = transactions
                .Where(t => t.Type is TransactionType.Debt or TransactionType.Refund)
                .Sum(t => t.Amount);
            decimal totalCredit = transactions
                .Where(t => t.Type is TransactionType.Payment or TransactionType.CreditNote)
                .Sum(t => t.Amount + t.DiscountAmount);

            decimal netReceivable = FinancialCalculator.RoundMoney(Math.Max(0m, totalDebt - totalCredit));
            decimal advanceCredit = FinancialCalculator.RoundMoney(Math.Max(0m, totalCredit - totalDebt));

            decimal portfolioTotal = FinancialCalculator.RoundMoney(
                instruments
                    .Where(i => i.Status is PaymentInstrumentStatus.Portfolio or PaymentInstrumentStatus.Deposited)
                    .Sum(i => i.Amount));

            decimal totalRisk = FinancialCalculator.RoundMoney(netReceivable + portfolioTotal);

            decimal notDueYet = 0m, bucket0To30 = 0m, bucket31To60 = 0m, bucket61To90 = 0m, bucket90Plus = 0m;
            var openDebts = new List<OpenDebtSummaryDto>();

            foreach (var t in transactions
                         .Where(x => x.Type == TransactionType.Debt && x.RemainingAmount > 0m)
                         .OrderBy(x => x.DueDateUtc ?? x.Date)
                         .ThenBy(x => x.Id))
            {
                var openAmt = FinancialCalculator.RoundMoney(t.RemainingAmount);
                var dueUtc = t.DueDateUtc.HasValue ? EnsureUtc(t.DueDateUtc.Value) : EnsureUtc(t.Date);
                var overdueDays = (int)Math.Floor((nowUtc - dueUtc).TotalDays);

                if (overdueDays <= 0) notDueYet += openAmt;
                else if (overdueDays <= 30) bucket0To30 += openAmt;
                else if (overdueDays <= 60) bucket31To60 += openAmt;
                else if (overdueDays <= 90) bucket61To90 += openAmt;
                else bucket90Plus += openAmt;

                openDebts.Add(new OpenDebtSummaryDto(
                    TransactionId: t.Id,
                    Description: t.Description,
                    ReferenceNo: t.ReferenceNo ?? t.InvoiceNo,
                    DateUtc: EnsureUtc(t.Date),
                    DueDateUtc: dueUtc,
                    OriginalAmount: t.Amount,
                    RemainingAmount: openAmt,
                    OverdueDays: Math.Max(0, overdueDays),
                    ServiceJobId: t.ServiceJobId,
                    InstallmentIndex: t.InstallmentIndex,
                    InstallmentCount: t.InstallmentCount));
            }

            var lastPaymentUtc = transactions
                .Where(t => t.Type == TransactionType.Payment)
                .OrderByDescending(t => t.Date)
                .Select(t => (DateTime?)EnsureUtc(t.Date))
                .FirstOrDefault();

            var instrumentDtos = instruments.Select(MapInstrumentDto).ToList();

            return Result.Success(new CustomerLedgerSummaryDto(
                OpenReceivableBalance: netReceivable,
                PortfolioInstrumentTotal: portfolioTotal,
                TotalRiskExposure: totalRisk,
                AdvanceCreditBalance: advanceCredit,
                NotDueYetAmount: FinancialCalculator.RoundMoney(notDueYet),
                Overdue0To30Amount: FinancialCalculator.RoundMoney(bucket0To30),
                Overdue31To60Amount: FinancialCalculator.RoundMoney(bucket31To60),
                Overdue61To90Amount: FinancialCalculator.RoundMoney(bucket61To90),
                Overdue90PlusAmount: FinancialCalculator.RoundMoney(bucket90Plus),
                LastPaymentDateUtc: lastPaymentUtc,
                OpenDebts: openDebts,
                ActiveInstruments: instrumentDtos));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Müşteri cari özeti hesaplanamadı (CustomerId={CustomerId}).", customerId);
            return Result.Failure<CustomerLedgerSummaryDto>($"Cari özet yüklenemedi: {ex.Message}");
        }
    }

    private void PublishLedgerChanged(int customerId)
    {
        _workstationNotifier?.NotifyChanged("CustomerLedger", customerId);
        _workstationNotifier?.NotifyChanged("Customer", customerId);
        _workstationNotifier?.NotifyChanged("Finance", customerId);
    }

    private static List<InstallmentScheduleInput> BuildInstallmentSchedule(
        decimal financedAmount,
        int count,
        DateTime firstDueUtc,
        IReadOnlyList<InstallmentScheduleInput>? custom)
    {
        if (custom is { Count: > 0 })
        {
            return custom
                .Select(c => new InstallmentScheduleInput(EnsureUtc(c.DueDateUtc), FinancialCalculator.RoundMoney(c.Amount), c.Note))
                .ToList();
        }

        var result = new List<InstallmentScheduleInput>(count);
        var basePart = FinancialCalculator.RoundMoney(Math.Floor((financedAmount / count) * 100m) / 100m);
        decimal running = 0m;

        for (int i = 0; i < count; i++)
        {
            var isLast = i == count - 1;
            var amt = isLast ? FinancialCalculator.RoundMoney(financedAmount - running) : basePart;
            running = FinancialCalculator.RoundMoney(running + amt);
            result.Add(new InstallmentScheduleInput(firstDueUtc.AddMonths(i), amt));
        }

        return result;
    }

    private static CustomerInstrumentDto MapInstrumentDto(CustomerPaymentInstrument inst) =>
        new(
            Id: inst.Id,
            CustomerId: inst.CustomerId,
            LinkedTransactionId: inst.LinkedTransactionId,
            InstrumentType: inst.InstrumentType,
            InstrumentTypeDisplay: PaymentInstrumentType.GetDisplayName(inst.InstrumentType),
            DocumentNumber: inst.DocumentNumber,
            BankName: inst.BankName,
            BranchName: inst.BranchName,
            DrawerName: inst.DrawerName,
            Amount: inst.Amount,
            IssueDateUtc: EnsureUtc(inst.IssueDateUtc),
            DueDateUtc: EnsureUtc(inst.DueDateUtc),
            Status: inst.Status,
            StatusDisplay: PaymentInstrumentStatus.GetDisplayName(inst.Status),
            StatusNote: inst.StatusNote,
            ClearedCashTransactionId: inst.ClearedCashTransactionId,
            ReceiptDocumentId: inst.ReceiptDocumentId);

    private static bool IsCashImmediateMethod(string code) =>
        code is "Cash" or "BankTransfer" or "CreditCard";

    private static string NormalizeMethodCode(string? code) => (code ?? string.Empty).Trim() switch
    {
        "BankTransfer" or "Havale" or "EFT" or "Havale/EFT" => "BankTransfer",
        "CreditCard" or "Kredi Kartı" or "POS" => "CreditCard",
        "Check" or "Çek" => "Check",
        "PromissoryNote" or "Senet" => "PromissoryNote",
        "Offset" or "Mahsup" => "Offset",
        "Discount" or "İskonto" => "Discount",
        _ => "Cash"
    };

    private static PaymentMethod MapPaymentMethodEnum(string code) => code switch
    {
        "BankTransfer" => PaymentMethod.BankTransfer,
        "CreditCard" => PaymentMethod.CreditCard,
        "Check" => PaymentMethod.Check,
        "PromissoryNote" => PaymentMethod.Check,
        _ => PaymentMethod.Cash
    };

    private static CashTransactionType MapCashIncomeType(string code) => code switch
    {
        "BankTransfer" => CashTransactionType.TransferIncome,
        "CreditCard" => CashTransactionType.CardIncome,
        _ => CashTransactionType.CashIncome
    };

    private static CashTransactionType MapCashExpenseType(string code) => code switch
    {
        "BankTransfer" => CashTransactionType.TransferExpense,
        "CreditCard" => CashTransactionType.CardExpense,
        _ => CashTransactionType.CashExpense
    };

    private static string GetMethodDisplayName(string code) => code switch
    {
        "BankTransfer" => "Havale/EFT",
        "CreditCard" => "Kredi Kartı",
        "Check" => "Çek",
        "PromissoryNote" => "Senet",
        "Offset" => "Mahsup",
        "Discount" => "İskonto",
        _ => "Nakit"
    };

    private static string? TrimOrNull(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim();
        return t.Length > maxLen ? t[..maxLen] : t;
    }

    private static string NormalizeActor(string? actor)
    {
        var clean = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor.Trim();
        return clean.Length > 100 ? clean[..100] : clean;
    }

    private static DateTime EnsureUtc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();

    private static async Task CommitIfPresentAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);
    }

    private static async Task RollbackIfPresentAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (transaction is not null)
            await transaction.RollbackAsync(cancellationToken);
    }
}
