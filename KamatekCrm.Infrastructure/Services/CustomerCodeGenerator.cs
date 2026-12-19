using System.Data;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

public sealed class CustomerCodeGenerator : ICustomerCodeGenerator
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

    public CustomerCodeGenerator(IDbContextFactory<AppDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<string> GenerateNextCodeAsync(CancellationToken cancellationToken = default)
    {
        int year = DateTime.UtcNow.Year;
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        if (context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
        {
            var conn = context.Database.GetDbConnection();
            bool shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose)
            {
                await conn.OpenAsync(cancellationToken);
            }

            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT nextval('customer_code_seq')";
                var scalar = await cmd.ExecuteScalarAsync(cancellationToken);
                long seqVal = Convert.ToInt64(scalar);
                return $"MŞ-{year}-{seqVal:D4}";
            }
            finally
            {
                if (shouldClose && conn.State == ConnectionState.Open)
                {
                    await conn.CloseAsync();
                }
            }
        }

        // SQLite / InMemory fallback: mevcut yılın en yüksek son ekini +1 artır
        string prefix = $"MŞ-{year}-";
        var existingCodes = await context.Customers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.CustomerCode.StartsWith(prefix))
            .Select(c => c.CustomerCode)
            .ToListAsync(cancellationToken);

        long maxSuffix = 0;
        foreach (var code in existingCodes)
        {
            var suffix = code.Length > prefix.Length ? code[prefix.Length..] : string.Empty;
            var digits = new string(suffix.TakeWhile(char.IsDigit).ToArray());
            if (long.TryParse(digits, out var parsed) && parsed > maxSuffix)
            {
                maxSuffix = parsed;
            }
        }

        return $"{prefix}{(maxSuffix + 1):D4}";
    }
}
