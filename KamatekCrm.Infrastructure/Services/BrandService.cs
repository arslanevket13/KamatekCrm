using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

public sealed class BrandService : IBrandService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogoMediaService? _logoMediaService;
    private readonly IWorkstationDataChangeNotifier? _workstationNotifier;

    public BrandService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogoMediaService? logoMediaService = null,
        IWorkstationDataChangeNotifier? workstationNotifier = null)
    {
        _dbContextFactory = dbContextFactory;
        _logoMediaService = logoMediaService;
        _workstationNotifier = workstationNotifier;
    }

    public async Task<Result<IReadOnlyList<BrandDto>>> GetActiveBrandsAsync(CancellationToken ct = default)
    {
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var list = await ctx.Brands.AsNoTracking()
            .Where(b => b.IsActive)
            .OrderBy(b => b.Name)
            .Take(500)
            .Select(b => new BrandDto(
                b.Id,
                string.IsNullOrWhiteSpace(b.Name) ? b.BrandName : b.Name,
                b.LogoPath,
                b.LogoSha256,
                b.Website,
                b.IsActive,
                b.CreatedAtUtc))
            .ToListAsync(ct);

        return Result.Success<IReadOnlyList<BrandDto>>(list);
    }

    // @anchor: brand-upsert-with-logo
    public async Task<Result<BrandDto>> UpsertBrandAsync(
        string name,
        string? logoSourcePath = null,
        string? website = null,
        CancellationToken ct = default)
    {
        var trimmedName = name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedName))
            return Result.Failure<BrandDto>("Marka adı boş olamaz.");

        if (trimmedName.Length > 150)
            return Result.Failure<BrandDto>("Marka adı en fazla 150 karakter olabilir.");

        var normalizedLower = trimmedName.ToLowerInvariant();
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var brand = await ctx.Brands
            .FirstOrDefaultAsync(
                b => b.Name.ToLower() == normalizedLower || b.BrandName.ToLower() == normalizedLower,
                ct);

        if (brand is null)
        {
            brand = new Brand
            {
                Name = trimmedName,
                BrandName = trimmedName,
                Website = string.IsNullOrWhiteSpace(website) ? null : website.Trim(),
                IsActive = true,
                CreatedAtUtc = DateTime.UtcNow
            };
            ctx.Brands.Add(brand);
            await ctx.SaveChangesAsync(ct);
        }
        else
        {
            brand.Name = trimmedName;
            brand.BrandName = trimmedName;
            brand.IsActive = true;
            if (website is not null)
            {
                brand.Website = string.IsNullOrWhiteSpace(website) ? null : website.Trim();
            }
            await ctx.SaveChangesAsync(ct);
        }

        if (!string.IsNullOrWhiteSpace(logoSourcePath))
        {
            if (_logoMediaService is null)
                return Result.Failure<BrandDto>("Logo medya servisi yapılandırılmamış.");

            var logoResult = await _logoMediaService.SaveLogoAsync("Brand", brand.Id, logoSourcePath, ct);
            if (!logoResult.IsSuccess || logoResult.Value is null)
                return Result.Failure<BrandDto>(string.IsNullOrWhiteSpace(logoResult.Error) ? "Marka logosu kaydedilemedi." : logoResult.Error);

            brand.LogoPath = logoResult.Value.StoredPath;
            brand.LogoSha256 = logoResult.Value.Sha256;
            await ctx.SaveChangesAsync(ct);
        }

        _workstationNotifier?.NotifyChanged("Brand", brand.Id);

        return Result.Success(ToDto(brand));
    }

    public async Task<Result<BrandDto>> AssignBrandLogoAsync(
        int brandId,
        string? logoSourcePath,
        CancellationToken ct = default)
    {
        if (brandId <= 0)
            return Result.Failure<BrandDto>("Geçerli bir marka kimliği gereklidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var brand = await ctx.Brands.FirstOrDefaultAsync(b => b.Id == brandId, ct);
        if (brand is null)
            return Result.Failure<BrandDto>("Marka bulunamadı.");

        if (string.IsNullOrWhiteSpace(logoSourcePath))
        {
            if (_logoMediaService is not null)
                await _logoMediaService.DeleteLogoAsync("Brand", brandId, ct);

            brand.LogoPath = null;
            brand.LogoSha256 = null;
        }
        else
        {
            if (_logoMediaService is null)
                return Result.Failure<BrandDto>("Logo medya servisi yapılandırılmamış.");

            var logoResult = await _logoMediaService.SaveLogoAsync("Brand", brandId, logoSourcePath, ct);
            if (!logoResult.IsSuccess || logoResult.Value is null)
                return Result.Failure<BrandDto>(string.IsNullOrWhiteSpace(logoResult.Error) ? "Marka logosu kaydedilemedi." : logoResult.Error);

            brand.LogoPath = logoResult.Value.StoredPath;
            brand.LogoSha256 = logoResult.Value.Sha256;
        }

        await ctx.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged("Brand", brand.Id);

        return Result.Success(ToDto(brand));
    }

    private static BrandDto ToDto(Brand brand) => new(
        brand.Id,
        string.IsNullOrWhiteSpace(brand.Name) ? brand.BrandName : brand.Name,
        brand.LogoPath,
        brand.LogoSha256,
        brand.Website,
        brand.IsActive,
        brand.CreatedAtUtc);
}
