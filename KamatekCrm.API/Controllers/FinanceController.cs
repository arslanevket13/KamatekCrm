using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using KamatekCrm.API.Services;
using KamatekCrm.ApplicationCore.DTOs.Finance;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Shared.DTOs;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.API.Controllers
{
    // @anchor: api-finance-controller-hardened
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class FinanceController : ControllerBase
    {
        private const int MaxPageSize = 100;

        private readonly IFinanceReadService _financeReadService;
        private readonly IFinanceCommandService _financeCommandService;
        private readonly IApplicationAuthorizationService _authorization;
        private readonly ICacheService _cache;

        public FinanceController(
            IFinanceReadService financeReadService,
            IFinanceCommandService financeCommandService,
            IApplicationAuthorizationService authorization,
            ICacheService cache)
        {
            _financeReadService = financeReadService;
            _financeCommandService = financeCommandService;
            _authorization = authorization;
            _cache = cache;
        }

        private bool TryAuthorizeFinance(out IActionResult? forbiddenResult)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure)
            {
                forbiddenResult = StatusCode(StatusCodes.Status403Forbidden, ApiResponse<object>.Fail(auth.Error));
                return false;
            }

            forbiddenResult = null;
            return true;
        }

        /// <summary>Kasa durumu — SQL agregasyonlu anlık nakit/banka/POS toplamları ve günlük akış</summary>
        [HttpGet("cash-position")]
        public async Task<IActionResult> GetCashPosition(CancellationToken ct = default)
        {
            if (!TryAuthorizeFinance(out var forbidden)) return forbidden!;

            var todayLocal = DateTime.UtcNow.ToLocalTime().Date;
            var cacheKey = $"dashboard:cashposition:{todayLocal:yyyyMMdd}";

            var result = await _cache.GetOrCreateAsync(cacheKey, async () =>
            {
                var wsResult = await _financeReadService.GetFinanceWorkspaceAsync(
                    todayLocal,
                    todayLocal,
                    accountIdFilter: null,
                    canViewCost: false,
                    ct: ct);

                if (wsResult.IsFailure || wsResult.Value is not { } ws)
                    return null;

                var cashBalance = ws.Accounts
                    .Where(a => string.Equals(a.AccountType, "Cash", StringComparison.OrdinalIgnoreCase))
                    .Sum(a => a.CurrentBalance);
                var cardBalance = ws.Accounts
                    .Where(a => string.Equals(a.AccountType, "Pos", StringComparison.OrdinalIgnoreCase))
                    .Sum(a => a.CurrentBalance);
                var bankBalance = ws.Accounts
                    .Where(a => string.Equals(a.AccountType, "Bank", StringComparison.OrdinalIgnoreCase))
                    .Sum(a => a.CurrentBalance);

                return new
                {
                    CashBalance = cashBalance,
                    CardBalance = cardBalance,
                    BankBalance = bankBalance,
                    TotalBalance = ws.TotalLiquidity,
                    TodaysIncome = ws.TotalOperatingIncome,
                    TodaysExpense = ws.TotalOperatingExpense,
                    Accounts = ws.Accounts,
                    GeneratedAt = DateTime.UtcNow
                };
            }, CacheService.DashboardTtl);

            if (result is null)
                return StatusCode(StatusCodes.Status500InternalServerError, ApiResponse<object>.Fail("Kasa durumu hesaplanamadı."));

            return Ok(ApiResponse<object>.Ok(result));
        }

        /// <summary>Kasa hareketleri (filtrelenebilir, sayfalı, AsNoTracking)</summary>
        [HttpGet("cash-transactions")]
        public async Task<IActionResult> GetCashTransactions(
            [FromQuery] CashTransactionType? type,
            [FromQuery] PaymentMethod? paymentMethod,
            [FromQuery] DateTime? startDate,
            [FromQuery] DateTime? endDate,
            [FromQuery] int? accountId = null,
            [FromQuery] string? category = null,
            [FromQuery] string? search = null,
            [FromQuery] bool includeReversed = true,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20,
            CancellationToken ct = default)
        {
            if (!TryAuthorizeFinance(out var forbidden)) return forbidden!;

            var safePage = Math.Max(1, page);
            var safePageSize = Math.Clamp(pageSize, 1, MaxPageSize);

            var filter = new CashTransactionQueryFilter(
                LocalStartDate: startDate,
                LocalEndDate: endDate,
                AccountId: accountId,
                TransactionType: type,
                Category: category,
                SearchText: search,
                IncludeReversed: includeReversed,
                Page: safePage,
                PageSize: safePageSize,
                PaymentMethod: paymentMethod);

            var pagedResult = await _financeReadService.GetPagedCashTransactionsAsync(filter, ct);
            if (pagedResult.IsFailure || pagedResult.Value is not { } paged)
                return BadRequest(ApiResponse<object>.Fail(pagedResult.Error));

            var pagination = new PaginationMeta
            {
                Page = paged.Page,
                PageSize = paged.PageSize,
                TotalCount = paged.TotalCount
            };

            return Ok(ApiResponse<object>.Ok(paged.Items, pagination));
        }

        /// <summary>Doğrulanmış DTO ile append-only manuel kasa hareketi oluştur</summary>
        [HttpPost("cash-transactions")]
        public async Task<IActionResult> CreateCashTransaction(
            [FromBody] CreateCashTransactionApiRequest request,
            CancellationToken ct = default)
        {
            if (!TryAuthorizeFinance(out var forbidden)) return forbidden!;

            if (request is null || request.Amount <= 0m)
                return BadRequest(ApiResponse<object>.Fail("Tutar sıfırdan büyük olmalıdır."));

            if (string.IsNullOrWhiteSpace(request.Description))
                return BadRequest(ApiResponse<object>.Fail("Açıklama zorunludur."));

            var isIncome = request.IsIncome ??
                (request.TransactionType.HasValue && FinancialTransactionPolicy.IsCashIncome(request.TransactionType.Value));

            var actor = User.Identity?.Name;
            if (string.IsNullOrWhiteSpace(actor)) actor = "API";

            var cmd = new CreateManualCashTransactionRequest(
                IsIncome: isIncome,
                AccountId: request.AccountId,
                PaymentMethod: request.PaymentMethod,
                Amount: request.Amount,
                Category: string.IsNullOrWhiteSpace(request.Category) ? "Genel" : request.Category.Trim(),
                Description: request.Description.Trim(),
                ReferenceNumber: string.IsNullOrWhiteSpace(request.ReferenceNumber) ? null : request.ReferenceNumber.Trim(),
                Actor: actor);

            var createResult = await _financeCommandService.AddManualTransactionAsync(cmd, ct);
            if (createResult.IsFailure)
                return BadRequest(ApiResponse<object>.Fail(createResult.Error));

            _cache.RemoveByPrefix("dashboard:cashposition");
            return Ok(ApiResponse<object>.Ok(new { Id = createResult.Value }));
        }

        /// <summary>Birleşik alacak-borç ve 30 günlük nakit akışı özeti (TotalSpent hatası giderilmiş)</summary>
        [HttpGet("accounts-summary")]
        public async Task<IActionResult> GetAccountsSummary(CancellationToken ct = default)
        {
            if (!TryAuthorizeFinance(out var forbidden)) return forbidden!;

            var agingResult = await _financeReadService.GetUnifiedAgingAndCashFlowAsync(30, ct);
            if (agingResult.IsFailure || agingResult.Value is not { } aging)
                return BadRequest(ApiResponse<object>.Fail(agingResult.Error));

            var receivable = aging.CustomerReceivables.Total;
            var payable = aging.SupplierPayables.Total;

            return Ok(ApiResponse<object>.Ok(new
            {
                AccountsReceivable = receivable,
                AccountsPayable = payable,
                UnpaidInvoices = payable,
                OverdueReceivables = aging.CustomerReceivables.Overdue,
                OverduePayables = aging.SupplierPayables.Overdue,
                CurrentLiquidBalance = aging.CurrentLiquidBalance,
                ProjectedNetCash30d = aging.ProjectedNetCash30d,
                NetPosition = receivable - payable
            }));
        }
    }

    public sealed class CreateCashTransactionApiRequest
    {
        public bool? IsIncome { get; set; }
        public CashTransactionType? TransactionType { get; set; }
        public int? AccountId { get; set; }
        public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Cash;

        [Range(0.01, 1_000_000_000)]
        public decimal Amount { get; set; }

        [MaxLength(100)]
        public string? Category { get; set; }

        [Required]
        [MaxLength(500)]
        public string Description { get; set; } = string.Empty;

        [MaxLength(100)]
        public string? ReferenceNumber { get; set; }
    }
}
