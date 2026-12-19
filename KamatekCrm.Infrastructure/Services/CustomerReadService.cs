using System.Diagnostics;
using System.Globalization;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Customers;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Infrastructure.Extensions;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Müşteri listeleme için SQL seviyesinde Türkçe katlanmış arama, KPI sayımı ve (CreatedDate DESC, Id DESC) keyset sayfalama servisi.
/// </summary>
public sealed class CustomerReadService : ICustomerReadService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

    public CustomerReadService(IDbContextFactory<AppDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<Result<CustomerPagedQueryResult>> GetPagedAsync(
        string? searchText,
        CustomerType? typeFilter,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var activeQuery = context.Customers.AsNoTracking().Where(c => !c.IsDeleted);
            int totalCustomers = await activeQuery.CountAsync(cancellationToken);

            var searchQuery = ApplyFoldedSearch(activeQuery, searchText);

            // Tip kırılım sayıları yalnızca arama filtresine bağlıdır (SelectedTypeFilter'dan bağımsız)
            var typeCounts = await searchQuery
                .GroupBy(c => c.Type)
                .Select(g => new { Type = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken);

            int individualCount = typeCounts.FirstOrDefault(x => x.Type == CustomerType.Individual)?.Count ?? 0;
            int corporateCount = typeCounts.FirstOrDefault(x => x.Type == CustomerType.Corporate)?.Count ?? 0;
            int walkInCount = typeCounts.FirstOrDefault(x => x.Type == CustomerType.WalkIn)?.Count ?? 0;
            int allSearchMatches = typeCounts.Sum(x => x.Count);

            var filteredQuery = typeFilter.HasValue
                ? searchQuery.Where(c => c.Type == typeFilter.Value)
                : searchQuery;

            int filteredCount = typeFilter.HasValue
                ? typeFilter.Value switch
                {
                    CustomerType.Individual => individualCount,
                    CustomerType.Corporate => corporateCount,
                    CustomerType.WalkIn => walkInCount,
                    _ => await filteredQuery.CountAsync(cancellationToken)
                }
                : allSearchMatches;

            int safePageSize = Math.Clamp(pageSize, 1, 200);
            int safePage = Math.Max(1, page);

            var items = await filteredQuery
                .OrderByDescending(c => c.CreatedDate)
                .ThenByDescending(c => c.Id)
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .Select(c => new CustomerListItemDto
                {
                    Id = c.Id,
                    CustomerCode = c.CustomerCode,
                    FullName = c.FullName,
                    CompanyName = c.CompanyName,
                    PhoneNumber = c.PhoneNumber,
                    Email = c.Email,
                    City = c.City,
                    District = c.District,
                    Type = c.Type,
                    Segment = c.Segment,
                    TotalSpent = c.TotalSpent,
                    CreatedDate = c.CreatedDate
                })
                .ToListAsync(cancellationToken);

            return Result.Success(new CustomerPagedQueryResult(
                items,
                filteredCount,
                totalCustomers,
                individualCount,
                corporateCount,
                walkInCount));
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Müşteriler sayfalanırken hata oluştu (Search={searchText}, Page={page}): {ex}");
            return Result.Failure<CustomerPagedQueryResult>($"Müşteriler yüklenirken hata oluştu: {ex.Message}");
        }
    }

    /// <summary>
    /// 500.000+ müşteri ölçeğinde sıfır-OFFSET (CreatedDate DESC, Id DESC) keyset sayfalama + tek kontratta KPI/filtre sayıları.
    /// </summary>
    public async Task<Result<CustomerKeysetQueryResult>> GetKeysetPageAsync(
        string? searchText,
        CustomerType? typeFilter,
        string? afterCursor = null,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var activeQuery = context.Customers.AsNoTracking().Where(c => !c.IsDeleted);
            int totalCustomers = await activeQuery.CountAsync(cancellationToken);

            var searchQuery = ApplyFoldedSearch(activeQuery, searchText);

            var typeCounts = await searchQuery
                .GroupBy(c => c.Type)
                .Select(g => new { Type = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken);

            int individualCount = typeCounts.FirstOrDefault(x => x.Type == CustomerType.Individual)?.Count ?? 0;
            int corporateCount = typeCounts.FirstOrDefault(x => x.Type == CustomerType.Corporate)?.Count ?? 0;
            int walkInCount = typeCounts.FirstOrDefault(x => x.Type == CustomerType.WalkIn)?.Count ?? 0;
            int allSearchMatches = typeCounts.Sum(x => x.Count);

            var filteredQuery = typeFilter.HasValue
                ? searchQuery.Where(c => c.Type == typeFilter.Value)
                : searchQuery;

            int filteredCount = typeFilter.HasValue
                ? typeFilter.Value switch
                {
                    CustomerType.Individual => individualCount,
                    CustomerType.Corporate => corporateCount,
                    CustomerType.WalkIn => walkInCount,
                    _ => await filteredQuery.CountAsync(cancellationToken)
                }
                : allSearchMatches;

            var parsedCursor = TryParseCursor(afterCursor);
            int safePageSize = Math.Clamp(pageSize, 1, 200);

            var projected = filteredQuery.Select(c => new CustomerListItemDto
            {
                Id = c.Id,
                CustomerCode = c.CustomerCode,
                FullName = c.FullName,
                CompanyName = c.CompanyName,
                PhoneNumber = c.PhoneNumber,
                Email = c.Email,
                City = c.City,
                District = c.District,
                Type = c.Type,
                Segment = c.Segment,
                TotalSpent = c.TotalSpent,
                CreatedDate = c.CreatedDate
            });

            var pageResult = await projected.ToKeysetPageByDateAndIdAsync(
                c => c.CreatedDate,
                c => c.Id,
                parsedCursor,
                safePageSize,
                descending: true,
                cancellationToken: cancellationToken);

            string? nextCursor = pageResult.NextCursor != null
                ? FormatCursor(pageResult.NextCursor)
                : null;

            return Result.Success(new CustomerKeysetQueryResult(
                pageResult.Items,
                nextCursor,
                pageResult.HasMore,
                filteredCount,
                totalCustomers,
                individualCount,
                corporateCount,
                walkInCount));
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Müşteriler keyset sayfalanırken hata oluştu: {ex}");
            return Result.Failure<CustomerKeysetQueryResult>($"Müşteri keyset sorgusu başarısız: {ex.Message}");
        }
    }

    private static IQueryable<Customer> ApplyFoldedSearch(IQueryable<Customer> query, string? searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
            return query;

        string folded = CustomerValidationHelper.FoldForSearch(searchText);
        string digits = CustomerValidationHelper.ExtractPhoneDigits(searchText);
        string foldedPattern = $"%{folded}%";

        if (!string.IsNullOrEmpty(folded) && digits.Length >= 3)
        {
            return query.Where(c =>
                EF.Functions.ILike(c.SearchText, foldedPattern) ||
                c.PhoneDigits.Contains(digits));
        }

        if (!string.IsNullOrEmpty(folded))
        {
            return query.Where(c => EF.Functions.ILike(c.SearchText, foldedPattern));
        }

        if (digits.Length >= 3)
        {
            return query.Where(c => c.PhoneDigits.Contains(digits));
        }

        return query;
    }

    private static string FormatCursor(KeysetDateCursor cursor)
    {
        var utc = cursor.CreatedAtUtc.Kind == DateTimeKind.Utc
            ? cursor.CreatedAtUtc
            : DateTime.SpecifyKind(cursor.CreatedAtUtc, DateTimeKind.Utc);
        return $"{utc.Ticks.ToString(CultureInfo.InvariantCulture)}|{cursor.Id.ToString(CultureInfo.InvariantCulture)}";
    }

    private static KeysetDateCursor? TryParseCursor(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var parts = raw.Split('|', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2) return null;
        if (long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            return new KeysetDateCursor(new DateTime(ticks, DateTimeKind.Utc), id);
        }
        return null;
    }
}
