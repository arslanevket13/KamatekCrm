using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: wf3a-w07-maintenance-contract-service
public sealed class MaintenanceContractService : IMaintenanceContractService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IWorkstationDataChangeNotifier? _notifier;

    public MaintenanceContractService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IWorkstationDataChangeNotifier? notifier = null)
    {
        _dbContextFactory = dbContextFactory;
        _notifier = notifier;
    }

    public async Task<Result<MaintenanceContractDto>> CreateFromCompletedInstallationAsync(
        CreateMaintenanceFromJobRequest request,
        CancellationToken ct = default)
    {
        if (request.CustomerId <= 0 || string.IsNullOrWhiteSpace(request.Title))
            return Result.Failure<MaintenanceContractDto>("Müşteri ve sözleşme başlığı zorunludur.");

        var freq = request.FrequencyInMonths is 3 or 6 or 12 ? request.FrequencyInMonths : 12;
        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(request.CreatedBy) ? "Sistem" : request.CreatedBy.Trim();

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var customerName = await ctx.Customers.AsNoTracking()
            .Where(c => c.Id == request.CustomerId)
            .Select(c => string.IsNullOrWhiteSpace(c.FullName) ? c.CompanyName : c.FullName)
            .SingleOrDefaultAsync(ct) ?? $"Müşteri #{request.CustomerId}";

        var contract = new MaintenanceContract
        {
            CustomerId = request.CustomerId,
            Title = request.Title.Trim(),
            IsActive = true,
            FrequencyInMonths = freq,
            NextDueDate = nowUtc.AddMonths(freq),
            PricePerVisit = Math.Max(0m, request.PricePerVisit),
            JobDescriptionTemplate = request.JobDescriptionTemplate?.Trim() ?? string.Empty
        };

        ctx.MaintenanceContracts.Add(contract);
        await ctx.SaveChangesAsync(ct);

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "Create",
            ActionType = "Create",
            EntityName = "MaintenanceContract",
            RecordId = contract.Id.ToString(),
            Description = $"Periyodik bakım planı oluşturuldu: {contract.Title} ({freq} ay)",
            Username = actor,
            Timestamp = nowUtc,
            UserAgent = "WPF Client"
        });
        await ctx.SaveChangesAsync(ct);

        _notifier?.NotifyChanged("Customers", request.CustomerId);
        _notifier?.NotifyChanged("Notifications", contract.Id);

        return Result.Success(new MaintenanceContractDto(
            contract.Id, contract.CustomerId, customerName ?? string.Empty, contract.Title,
            contract.IsActive, contract.NextDueDate, contract.FrequencyInMonths,
            contract.PricePerVisit, contract.JobDescriptionTemplate, contract.LastGeneratedPeriodKey));
    }

    public async Task<Result<IReadOnlyList<MaintenanceContractDto>>> GetContractsForCustomerAsync(
        int customerId,
        CancellationToken ct = default)
    {
        if (customerId <= 0)
            return Result.Success<IReadOnlyList<MaintenanceContractDto>>(Array.Empty<MaintenanceContractDto>());

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var list = await ctx.MaintenanceContracts.AsNoTracking()
            .Where(c => c.CustomerId == customerId)
            .OrderByDescending(c => c.IsActive)
            .ThenBy(c => c.NextDueDate)
            .Select(c => new MaintenanceContractDto(
                c.Id,
                c.CustomerId,
                c.Customer != null ? (string.IsNullOrWhiteSpace(c.Customer.FullName) ? c.Customer.CompanyName : c.Customer.FullName) ?? string.Empty : string.Empty,
                c.Title,
                c.IsActive,
                c.NextDueDate,
                c.FrequencyInMonths,
                c.PricePerVisit,
                c.JobDescriptionTemplate,
                c.LastGeneratedPeriodKey))
            .ToListAsync(ct);
        return Result.Success<IReadOnlyList<MaintenanceContractDto>>(list);
    }

    public async Task<Result<IReadOnlyList<MaintenanceContractDto>>> GetUpcomingContractsAsync(
        int withinDays = 30,
        CancellationToken ct = default)
    {
        var horizonUtc = DateTime.UtcNow.AddDays(Math.Clamp(withinDays, 1, 365));
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var list = await ctx.MaintenanceContracts.AsNoTracking()
            .Where(c => c.IsActive && c.NextDueDate <= horizonUtc)
            .OrderBy(c => c.NextDueDate)
            .Take(100)
            .Select(c => new MaintenanceContractDto(
                c.Id,
                c.CustomerId,
                c.Customer != null ? (string.IsNullOrWhiteSpace(c.Customer.FullName) ? c.Customer.CompanyName : c.Customer.FullName) ?? string.Empty : string.Empty,
                c.Title,
                c.IsActive,
                c.NextDueDate,
                c.FrequencyInMonths,
                c.PricePerVisit,
                c.JobDescriptionTemplate,
                c.LastGeneratedPeriodKey))
            .ToListAsync(ct);
        return Result.Success<IReadOnlyList<MaintenanceContractDto>>(list);
    }

    public async Task<Result<MaintenanceContractDto>> AdvanceContractToNextCycleAsync(
        int contractId,
        string actorName,
        CancellationToken ct = default)
    {
        if (contractId <= 0) return Result.Failure<MaintenanceContractDto>("Geçersiz bakım sözleşmesi.");
        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var contract = await ctx.MaintenanceContracts
            .Include(c => c.Customer)
            .SingleOrDefaultAsync(c => c.Id == contractId, ct);
        if (contract is null) return Result.Failure<MaintenanceContractDto>("Bakım sözleşmesi bulunamadı.");

        var months = contract.FrequencyInMonths > 0 ? contract.FrequencyInMonths : 12;
        contract.NextDueDate = contract.NextDueDate.AddMonths(months);
        contract.LastGeneratedPeriodKey = null;

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "Update",
            ActionType = "Update",
            EntityName = "MaintenanceContract",
            RecordId = contract.Id.ToString(),
            Description = $"Bakım sözleşmesi sonraki döneme ilerletildi: {contract.NextDueDate:dd.MM.yyyy}",
            Username = actor,
            Timestamp = nowUtc,
            UserAgent = "WPF Client"
        });
        await ctx.SaveChangesAsync(ct);

        _notifier?.NotifyChanged("Customers", contract.CustomerId);
        var customerName = contract.Customer != null
            ? (string.IsNullOrWhiteSpace(contract.Customer.FullName) ? contract.Customer.CompanyName : contract.Customer.FullName)
            : string.Empty;

        return Result.Success(new MaintenanceContractDto(
            contract.Id, contract.CustomerId, customerName ?? string.Empty, contract.Title,
            contract.IsActive, contract.NextDueDate, contract.FrequencyInMonths,
            contract.PricePerVisit, contract.JobDescriptionTemplate, contract.LastGeneratedPeriodKey));
    }

    // @anchor: wf3a-w07-atomic-claim-reminder-runner
    public async Task<Result<MaintenanceReminderRunResult>> ProcessDueMaintenanceRemindersAsync(
        int leadDays = 15,
        CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var horizonUtc = nowUtc.AddDays(Math.Clamp(leadDays, 1, 90));
        var createdCount = 0;

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var candidates = await ctx.MaintenanceContracts.AsNoTracking()
            .Where(c => c.IsActive && c.NextDueDate <= horizonUtc)
            .Select(c => new
            {
                c.Id,
                c.CustomerId,
                CustomerName = c.Customer != null
                    ? (string.IsNullOrWhiteSpace(c.Customer.FullName) ? c.Customer.CompanyName : c.Customer.FullName)
                    : string.Empty,
                CustomerPhone = c.Customer != null ? c.Customer.PhoneNumber : string.Empty,
                c.Title,
                c.NextDueDate,
                c.LastGeneratedPeriodKey
            })
            .Take(100)
            .ToListAsync(ct);

        var isNpgsql = ctx.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

        foreach (var c in candidates)
        {
            var periodKey = $"{c.NextDueDate:yyyy-MM}";
            if (string.Equals(c.LastGeneratedPeriodKey, periodKey, StringComparison.Ordinal))
                continue;

            int rowsAffected;
            if (isNpgsql)
            {
                rowsAffected = await ctx.Database.ExecuteSqlInterpolatedAsync(
                    $@"UPDATE ""MaintenanceContracts""
                       SET ""LastGeneratedPeriodKey"" = {periodKey}
                       WHERE ""Id"" = {c.Id}
                         AND (""LastGeneratedPeriodKey"" IS NULL OR ""LastGeneratedPeriodKey"" <> {periodKey})",
                    ct);
            }
            else
            {
                var tracked = await ctx.MaintenanceContracts.SingleOrDefaultAsync(x => x.Id == c.Id, ct);
                if (tracked is null || string.Equals(tracked.LastGeneratedPeriodKey, periodKey, StringComparison.Ordinal))
                    rowsAffected = 0;
                else
                {
                    tracked.LastGeneratedPeriodKey = periodKey;
                    rowsAffected = await ctx.SaveChangesAsync(ct);
                }
            }

            if (rowsAffected != 1) continue;

            var dueLocal = c.NextDueDate.ToLocalTime();
            var interaction = new CustomerInteraction
            {
                InteractionNumber = $"MNT-{nowUtc:yyyyMMdd}-{c.Id}-{periodKey}",
                CustomerId = c.CustomerId,
                CustomerName = string.IsNullOrWhiteSpace(c.CustomerName) ? "Müşteri" : c.CustomerName,
                CallerName = string.IsNullOrWhiteSpace(c.CustomerName) ? "Sistem Bakım" : c.CustomerName,
                CallerPhone = c.CustomerPhone ?? string.Empty,
                NormalizedPhone = new string((c.CustomerPhone ?? string.Empty).Where(char.IsDigit).ToArray()),
                Channel = InteractionChannel.Phone,
                RequestType = InteractionRequestType.Appointment,
                Subject = $"Periyodik Bakım Zamanı: {c.Title}",
                Summary = $"{dueLocal:dd.MM.yyyy} tarihli periyodik bakım yaklaşmıştır ({periodKey}). Müşteriyle randevu planlayın.",
                Priority = (c.NextDueDate - nowUtc).TotalDays <= 7 ? InteractionPriority.High : InteractionPriority.Normal,
                Status = InteractionStatus.New,
                SlaDueAtUtc = c.NextDueDate,
                CreatedDate = nowUtc
            };
            ctx.CustomerInteractions.Add(interaction);
            await ctx.SaveChangesAsync(ct);
            createdCount++;
        }

        if (createdCount > 0)
        {
            _notifier?.NotifyChanged("Interactions", null);
            _notifier?.NotifyChanged("Notifications", null);
        }

        return Result.Success(new MaintenanceReminderRunResult(candidates.Count, createdCount));
    }
}
