using System;
using System.Threading;
using System.Threading.Tasks;

namespace KamatekCrm.Shared.Repositories
{
    /// <summary>
    /// Unit of Work arayüzü - Tüm veritabanı işlemlerini tek bir transaction altında yönetir.
    /// EF Core tiplerini sızdırmayan temiz mimari arayüzü.
    /// </summary>
    public interface IUnitOfWork : IDisposable, IAsyncDisposable
    {
        IRepository<TEntity> Repository<TEntity>() where TEntity : class;

        void BeginTransaction();
        Task BeginTransactionAsync(CancellationToken cancellationToken = default);

        int SaveChanges();
        Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

        void Commit();
        Task CommitAsync(CancellationToken cancellationToken = default);

        void Rollback();
        Task RollbackAsync(CancellationToken cancellationToken = default);

        void ExecuteInTransaction(Action action);
        TResult ExecuteInTransaction<TResult>(Func<TResult> action);
        Task ExecuteInTransactionAsync(Func<Task> action, CancellationToken cancellationToken = default);
        Task<TResult> ExecuteInTransactionAsync<TResult>(Func<Task<TResult>> action, CancellationToken cancellationToken = default);

        void SetOriginalConcurrencyToken<TEntity>(TEntity entity, uint originalRowVersion) where TEntity : class;
        uint GetCurrentConcurrencyToken<TEntity>(TEntity entity) where TEntity : class;
        Task<(bool Saved, bool ConcurrencyConflict)> TrySaveChangesAsync(CancellationToken cancellationToken = default);
        Task<uint> GetCustomerRowVersionAsync(int customerId, CancellationToken cancellationToken = default);
        Task<(int Id, string CustomerCode, string FullName, string PhoneNumber, string MatchReason)?> FindDuplicateCustomerAsync(
            int? excludeCustomerId,
            string? normalizedPhone,
            string? tcKimlikNo,
            string? taxNumber,
            string? email,
            CancellationToken cancellationToken = default);
    }
}
