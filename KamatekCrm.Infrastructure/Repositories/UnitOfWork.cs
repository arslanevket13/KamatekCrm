using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Repositories;

namespace KamatekCrm.Infrastructure.Repositories
{
    public class UnitOfWork : IUnitOfWork
    {
        private readonly AppDbContext _context;
        private readonly IDbContextFactory<AppDbContext> _contextFactory;
        private IDbContextTransaction? _transaction;
        private readonly ConcurrentDictionary<Type, object> _repositories = new();
        private bool _disposed;

        public UnitOfWork(IDbContextFactory<AppDbContext> contextFactory)
        {
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
            _context = _contextFactory.CreateDbContext();
        }

        public AppDbContext Context => _context;

        public IRepository<TEntity> Repository<TEntity>() where TEntity : class
        {
            return (IRepository<TEntity>)_repositories.GetOrAdd(
                typeof(TEntity),
                _ => new Repository<TEntity>(_context));
        }

        public void BeginTransaction()
        {
            var strategy = _context.Database.CreateExecutionStrategy();
            _transaction = strategy.Execute(() => _context.Database.BeginTransaction());
        }

        public async Task BeginTransactionAsync(CancellationToken cancellationToken = default)
        {
            var strategy = _context.Database.CreateExecutionStrategy();
            _transaction = await strategy.ExecuteAsync(async () => await _context.Database.BeginTransactionAsync(cancellationToken));
        }

        public int SaveChanges()
        {
            return _context.SaveChanges();
        }

        public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            return await _context.SaveChangesAsync(cancellationToken);
        }

        public void Commit()
        {
            try
            {
                SaveChanges();
                _transaction?.Commit();
            }
            catch
            {
                Rollback();
                throw;
            }
            finally
            {
                _transaction?.Dispose();
                _transaction = null;
            }
        }

        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                await SaveChangesAsync(cancellationToken);
                if (_transaction != null)
                {
                    await _transaction.CommitAsync(cancellationToken);
                }
            }
            catch
            {
                await RollbackAsync(cancellationToken);
                throw;
            }
            finally
            {
                if (_transaction != null)
                {
                    await _transaction.DisposeAsync();
                    _transaction = null;
                }
            }
        }

        public void Rollback()
        {
            try
            {
                _transaction?.Rollback();
            }
            finally
            {
                _transaction?.Dispose();
                _transaction = null;
            }
        }

        public void ExecuteInTransaction(Action action)
        {
            var strategy = _context.Database.CreateExecutionStrategy();
            strategy.Execute(() =>
            {
                _context.ChangeTracker.Clear();
                using var tx = _context.Database.IsRelational()
                    ? _context.Database.BeginTransaction()
                    : null;
                try
                {
                    action();
                    _context.SaveChanges();
                    tx?.Commit();
                }
                catch
                {
                    tx?.Rollback();
                    throw;
                }
            });
        }

        public TResult ExecuteInTransaction<TResult>(Func<TResult> action)
        {
            var strategy = _context.Database.CreateExecutionStrategy();
            return strategy.Execute(() =>
            {
                _context.ChangeTracker.Clear();
                using var tx = _context.Database.IsRelational()
                    ? _context.Database.BeginTransaction()
                    : null;
                try
                {
                    var result = action();
                    _context.SaveChanges();
                    tx?.Commit();
                    return result;
                }
                catch
                {
                    tx?.Rollback();
                    throw;
                }
            });
        }

        public async Task ExecuteInTransactionAsync(Func<Task> action, CancellationToken cancellationToken = default)
        {
            var strategy = _context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                _context.ChangeTracker.Clear();
                await using var tx = _context.Database.IsRelational()
                    ? await _context.Database.BeginTransactionAsync(cancellationToken)
                    : null;
                try
                {
                    await action();
                    await _context.SaveChangesAsync(cancellationToken);
                    if (tx != null)
                        await tx.CommitAsync(cancellationToken);
                }
                catch
                {
                    if (tx != null)
                        await tx.RollbackAsync(cancellationToken);
                    throw;
                }
            });
        }

        public async Task<TResult> ExecuteInTransactionAsync<TResult>(Func<Task<TResult>> action, CancellationToken cancellationToken = default)
        {
            var strategy = _context.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                _context.ChangeTracker.Clear();
                await using var tx = _context.Database.IsRelational()
                    ? await _context.Database.BeginTransactionAsync(cancellationToken)
                    : null;
                try
                {
                    var result = await action();
                    await _context.SaveChangesAsync(cancellationToken);
                    if (tx != null)
                        await tx.CommitAsync(cancellationToken);
                    return result;
                }
                catch
                {
                    if (tx != null)
                        await tx.RollbackAsync(cancellationToken);
                    throw;
                }
            });
        }

        public async Task RollbackAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                if (_transaction != null)
                {
                    await _transaction.RollbackAsync(cancellationToken);
                }
            }
            finally
            {
                if (_transaction != null)
                {
                    await _transaction.DisposeAsync();
                    _transaction = null;
                }
            }
        }

        public void SetOriginalConcurrencyToken<TEntity>(TEntity entity, uint originalRowVersion) where TEntity : class
        {
            if (entity == null || originalRowVersion == 0) return;
            if (_context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) != true) return;

            var entry = _context.Entry(entity);
            var prop = entry.Metadata.FindProperty("xmin");
            if (prop != null)
            {
                entry.Property("xmin").OriginalValue = originalRowVersion;
            }
        }

        public uint GetCurrentConcurrencyToken<TEntity>(TEntity entity) where TEntity : class
        {
            if (entity == null) return 0u;
            if (_context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) != true) return 0u;

            var entry = _context.Entry(entity);
            var prop = entry.Metadata.FindProperty("xmin");
            if (prop != null && entry.Property("xmin").CurrentValue is uint currentVal)
            {
                return currentVal;
            }
            return 0u;
        }

        public async Task<(bool Saved, bool ConcurrencyConflict)> TrySaveChangesAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
                return (true, false);
            }
            catch (DbUpdateConcurrencyException)
            {
                return (false, true);
            }
        }

        public async Task<uint> GetCustomerRowVersionAsync(int customerId, CancellationToken cancellationToken = default)
        {
            if (customerId <= 0) return 0u;
            if (_context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) != true)
                return 0u;

            return await _context.Customers
                .AsNoTracking()
                .Where(c => c.Id == customerId)
                .Select(c => EF.Property<uint>(c, "xmin"))
                .FirstOrDefaultAsync(cancellationToken);
        }

        public async Task<(int Id, string CustomerCode, string FullName, string PhoneNumber, string MatchReason)?> FindDuplicateCustomerAsync(
            int? excludeCustomerId,
            string? normalizedPhone,
            string? tcKimlikNo,
            string? taxNumber,
            string? email,
            CancellationToken cancellationToken = default)
        {
            var cleanPhone = string.IsNullOrWhiteSpace(normalizedPhone) ? null : normalizedPhone.Trim();
            var phoneDigits = cleanPhone != null ? new string(cleanPhone.Where(char.IsDigit).ToArray()) : string.Empty;
            var phoneLast10 = phoneDigits.Length >= 10 ? phoneDigits[^10..] : string.Empty;
            var cleanTc = string.IsNullOrWhiteSpace(tcKimlikNo) ? null : tcKimlikNo.Trim();
            var cleanTax = string.IsNullOrWhiteSpace(taxNumber) ? null : taxNumber.Trim();
            var cleanEmail = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

            if (cleanPhone == null && cleanTc == null && cleanTax == null && cleanEmail == null)
                return null;

            var query = _context.Customers.AsNoTracking().Where(c => !c.IsDeleted);
            if (excludeCustomerId.HasValue && excludeCustomerId.Value > 0)
            {
                int exId = excludeCustomerId.Value;
                query = query.Where(c => c.Id != exId);
            }

            var match = await query
                .Where(c =>
                    (cleanPhone != null && (
                        c.PhoneNumber == cleanPhone ||
                        (phoneLast10.Length == 10 && c.PhoneNumber != null &&
                         c.PhoneNumber.Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "").Replace("+", "").EndsWith(phoneLast10)))) ||
                    (cleanTc != null && c.TcKimlikNo == cleanTc) ||
                    (cleanTax != null && c.TaxNumber == cleanTax) ||
                    (cleanEmail != null && c.Email != null && c.Email.ToLower() == cleanEmail))
                .Select(c => new
                {
                    c.Id,
                    c.CustomerCode,
                    c.FullName,
                    c.PhoneNumber,
                    c.TcKimlikNo,
                    c.TaxNumber,
                    c.Email
                })
                .FirstOrDefaultAsync(cancellationToken);

            if (match == null) return null;

            string reason = "Telefon";
            if (cleanTc != null && string.Equals(match.TcKimlikNo, cleanTc, StringComparison.Ordinal))
                reason = "TC Kimlik No";
            else if (cleanTax != null && string.Equals(match.TaxNumber, cleanTax, StringComparison.Ordinal))
                reason = "Vergi No";
            else if (cleanEmail != null && string.Equals(match.Email?.Trim(), cleanEmail, StringComparison.OrdinalIgnoreCase))
                reason = "E-posta";

            return (match.Id, match.CustomerCode ?? string.Empty, match.FullName ?? string.Empty, match.PhoneNumber ?? string.Empty, reason);
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        public async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                if (_transaction != null)
                {
                    await _transaction.DisposeAsync();
                }
                await _context.DisposeAsync();
                _disposed = true;
            }
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                if (disposing)
                {
                    _transaction?.Dispose();
                    _context.Dispose();
                }
                _disposed = true;
            }
        }
    }
}
