using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record BrandDto(
    int Id,
    string Name,
    string? LogoPath,
    string? LogoSha256,
    string? Website,
    bool IsActive,
    DateTime CreatedAtUtc);

/// <summary>
/// Marka kataloğu ve marka logosu yönetim servisi.
/// </summary>
public interface IBrandService
{
    Task<Result<IReadOnlyList<BrandDto>>> GetActiveBrandsAsync(CancellationToken ct = default);

    Task<Result<BrandDto>> UpsertBrandAsync(
        string name,
        string? logoSourcePath = null,
        string? website = null,
        CancellationToken ct = default);

    Task<Result<BrandDto>> AssignBrandLogoAsync(
        int brandId,
        string? logoSourcePath,
        CancellationToken ct = default);
}
