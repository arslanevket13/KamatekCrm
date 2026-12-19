namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// Çakışmasız (race-free) müşteri kodu üretici sözleşmesi.
/// PostgreSQL'de atomik customer_code_seq sekansını, SQLite/InMemory ortamlarında güvenli max+1 yedeğini kullanır.
/// </summary>
public interface ICustomerCodeGenerator
{
    Task<string> GenerateNextCodeAsync(CancellationToken cancellationToken = default);
}
