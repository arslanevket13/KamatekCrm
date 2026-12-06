using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Extensions
{
    /// <summary>
    /// OFFSET yerine yüksek ölçekli (500.000+ satır) cursor-tabanlı sayfalama sonucu.
    /// </summary>
    public sealed record KeysetPageResult<T>(
        IReadOnlyList<T> Items,
        int? NextCursorId,
        bool HasMore);

    /// <summary>
    /// Bileşik (CreatedAtUtc, Id) keyset cursor değeri.
    /// </summary>
    public sealed record KeysetDateCursor(
        DateTime CreatedAtUtc,
        int Id);

    /// <summary>
    /// Bileşik (CreatedAtUtc, Id) keyset sayfalama sonucu.
    /// </summary>
    public sealed record KeysetDatePageResult<T>(
        IReadOnlyList<T> Items,
        KeysetDateCursor? NextCursor,
        bool HasMore,
        int? TotalCount = null);

    /// <summary>
    /// PostgreSQL / EF Core için jenerik Keyset Pagination sorgu uzantıları.
    /// OFFSET/COUNT(*) darboğazını kaldırır; tek index seek ile sabit O(log N) performans verir.
    /// </summary>
    public static class KeysetPaginationExtensions
    {
        public static async Task<KeysetPageResult<T>> ToKeysetPageByIdAsync<T>(
            this IQueryable<T> query,
            Expression<Func<T, int>> idSelector,
            int? afterId,
            int pageSize = 50,
            bool descending = true,
            CancellationToken cancellationToken = default)
        {
            if (pageSize <= 0) pageSize = 50;
            if (pageSize > 500) pageSize = 500;

            var filtered = query;
            if (afterId.HasValue)
            {
                var param = idSelector.Parameters[0];
                var cursorConst = Expression.Constant(afterId.Value, typeof(int));
                BinaryExpression comparison = descending
                    ? Expression.LessThan(idSelector.Body, cursorConst)
                    : Expression.GreaterThan(idSelector.Body, cursorConst);
                var predicate = Expression.Lambda<Func<T, bool>>(comparison, param);
                filtered = filtered.Where(predicate);
            }

            var ordered = descending
                ? filtered.OrderByDescending(idSelector)
                : filtered.OrderBy(idSelector);

            var batch = await ordered
                .Take(pageSize + 1)
                .ToListAsync(cancellationToken);

            bool hasMore = batch.Count > pageSize;
            if (hasMore)
            {
                batch.RemoveAt(batch.Count - 1);
            }

            int? nextCursor = null;
            if (hasMore && batch.Count > 0)
            {
                var compiled = idSelector.Compile();
                nextCursor = compiled(batch[^1]);
            }

            return new KeysetPageResult<T>(batch, nextCursor, hasMore);
        }

        /// <summary>
        /// Bileşik (CreatedAtUtc, Id) keyset cursor ile sıfır-OFFSET sayfalama uygular.
        /// </summary>
        public static async Task<KeysetDatePageResult<T>> ToKeysetPageByDateAndIdAsync<T>(
            this IQueryable<T> query,
            Expression<Func<T, DateTime>> dateSelector,
            Expression<Func<T, int>> idSelector,
            KeysetDateCursor? afterCursor,
            int pageSize = 50,
            bool descending = true,
            int? totalCount = null,
            CancellationToken cancellationToken = default)
        {
            if (pageSize <= 0) pageSize = 50;
            if (pageSize > 500) pageSize = 500;

            var filtered = query;
            if (afterCursor is not null)
            {
                var param = dateSelector.Parameters[0];
                var idBody = ReplaceParameter(idSelector.Body, idSelector.Parameters[0], param);
                var cursorDateUtc = DateTime.SpecifyKind(afterCursor.CreatedAtUtc, DateTimeKind.Utc);
                var dateConst = Expression.Constant(cursorDateUtc, typeof(DateTime));
                var idConst = Expression.Constant(afterCursor.Id, typeof(int));

                var dateCompare = descending
                    ? Expression.LessThan(dateSelector.Body, dateConst)
                    : Expression.GreaterThan(dateSelector.Body, dateConst);
                var dateEqual = Expression.Equal(dateSelector.Body, dateConst);
                var idCompare = descending
                    ? Expression.LessThan(idBody, idConst)
                    : Expression.GreaterThan(idBody, idConst);

                var combined = Expression.OrElse(dateCompare, Expression.AndAlso(dateEqual, idCompare));
                var predicate = Expression.Lambda<Func<T, bool>>(combined, param);
                filtered = filtered.Where(predicate);
            }

            var ordered = descending
                ? filtered.OrderByDescending(dateSelector).ThenByDescending(idSelector)
                : filtered.OrderBy(dateSelector).ThenBy(idSelector);

            var batch = await ordered
                .Take(pageSize + 1)
                .ToListAsync(cancellationToken);

            bool hasMore = batch.Count > pageSize;
            if (hasMore)
            {
                batch.RemoveAt(batch.Count - 1);
            }

            KeysetDateCursor? nextCursor = null;
            if (hasMore && batch.Count > 0)
            {
                var last = batch[^1];
                var nextDate = DateTime.SpecifyKind(dateSelector.Compile()(last), DateTimeKind.Utc);
                var nextId = idSelector.Compile()(last);
                nextCursor = new KeysetDateCursor(nextDate, nextId);
            }

            return new KeysetDatePageResult<T>(batch, nextCursor, hasMore, totalCount);
        }

        private static Expression ReplaceParameter(Expression body, ParameterExpression source, ParameterExpression target)
        {
            return new ParameterReplaceVisitor(source, target).Visit(body);
        }

        private sealed class ParameterReplaceVisitor : ExpressionVisitor
        {
            private readonly ParameterExpression _source;
            private readonly ParameterExpression _target;

            public ParameterReplaceVisitor(ParameterExpression source, ParameterExpression target)
            {
                _source = source;
                _target = target;
            }

            protected override Expression VisitParameter(ParameterExpression node)
                => node == _source ? _target : base.VisitParameter(node);
        }
    }
}
