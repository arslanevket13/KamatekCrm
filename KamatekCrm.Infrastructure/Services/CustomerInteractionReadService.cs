using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.ApplicationCore.Interfaces;
using System.Diagnostics;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Infrastructure.Extensions;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Models.Common;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services
{
    public class CustomerInteractionReadService : ICustomerInteractionReadService
    {
        private static readonly JsonSerializerOptions SafeJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private static List<T> SafeDeserializeList<T>(string? json)
        {
            if (string.IsNullOrWhiteSpace(json) || json == "[]") return new List<T>();
            try
            {
                return JsonSerializer.Deserialize<List<T>>(json, SafeJsonOptions) ?? new List<T>();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"CustomerInteraction JSON deserialize failed for {typeof(T).Name}: {ex.Message}");
                return new List<T>();
            }
        }

        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

        public CustomerInteractionReadService(IDbContextFactory<AppDbContext> dbContextFactory)
        {
            _dbContextFactory = dbContextFactory;
        }

        public async Task<Result<CustomerInteractionDto>> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var item = await context.CustomerInteractions
                .AsNoTracking()
                .SingleOrDefaultAsync(i => i.Id == id, cancellationToken);

            if (item is null)
                return Result.Failure<CustomerInteractionDto>($"Görüşme kaydı bulunamadı (ID: {id}).");

            return Result.Success(MapToDto(item));
        }

        public async Task<Result<PagedResult<CustomerInteractionDto>>> FilterAsync(
            CustomerInteractionFilterDto filter,
            CancellationToken cancellationToken = default)
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var query = context.CustomerInteractions.AsNoTracking().Where(i => i.IsActive);

            if (filter.StartDate.HasValue)
                query = query.Where(i => i.InteractionDate >= filter.StartDate.Value);
            if (filter.EndDate.HasValue)
                query = query.Where(i => i.InteractionDate <= filter.EndDate.Value);

            if (filter.RequestType.HasValue)
                query = query.Where(i => i.RequestType == filter.RequestType.Value);
            if (filter.Status.HasValue)
                query = query.Where(i => i.Status == filter.Status.Value);
            if (filter.Priority.HasValue)
                query = query.Where(i => i.Priority == filter.Priority.Value);
            if (filter.AssignedToUserId.HasValue)
                query = query.Where(i => i.AssignedToUserId == filter.AssignedToUserId.Value);
            if (filter.CustomerId.HasValue)
                query = query.Where(i => i.CustomerId == filter.CustomerId.Value);

            if (filter.RequiresManagerAttention.HasValue)
                query = query.Where(i => i.RequiresManagerAttention == filter.RequiresManagerAttention.Value);
            if (filter.RequiresFollowUp.HasValue)
                query = query.Where(i => i.RequiresFollowUp == filter.RequiresFollowUp.Value);
            if (filter.BallInCourt.HasValue)
                query = query.Where(i => i.BallInCourt == filter.BallInCourt.Value);
            if (filter.FollowUpStartDate.HasValue)
                query = query.Where(i => i.FollowUpDate >= filter.FollowUpStartDate.Value);
            if (filter.FollowUpEndDate.HasValue)
                query = query.Where(i => i.FollowUpDate <= filter.FollowUpEndDate.Value);

            if (filter.OnlyOverdue)
            {
                var now = DateTime.UtcNow;
                query = query.Where(i => i.RequiresFollowUp &&
                                         i.FollowUpDate.HasValue &&
                                         i.FollowUpDate.Value < now &&
                                         i.Status != InteractionStatus.Completed &&
                                         i.Status != InteractionStatus.Cancelled);
            }

            if (!string.IsNullOrWhiteSpace(filter.SearchText))
            {
                var ilikePattern = $"%{filter.SearchText.Trim()}%";
                query = query.Where(i =>
                    EF.Functions.ILike(i.CallerName, ilikePattern) ||
                    EF.Functions.ILike(i.CallerPhone, ilikePattern) ||
                    EF.Functions.ILike(i.CustomerName, ilikePattern) ||
                    EF.Functions.ILike(i.Subject, ilikePattern) ||
                    EF.Functions.ILike(i.Summary, ilikePattern) ||
                    EF.Functions.ILike(i.InteractionNumber, ilikePattern));
            }

            var totalCount = await query.CountAsync(cancellationToken);
            var items = await query
                .OrderByDescending(i => i.InteractionDate)
                .ThenByDescending(i => i.Id)
                .Skip((filter.PageNumber - 1) * filter.PageSize)
                .Take(filter.PageSize)
                .ToListAsync(cancellationToken);

            var dtos = items.Select(MapToDto).ToList();
            return Result.Success(new PagedResult<CustomerInteractionDto>(dtos, totalCount, filter.PageNumber, filter.PageSize));
        }

        /// <summary>
        /// Yüksek ölçekli etkileşim listesi için sıfır-OFFSET (CreatedDate, Id) keyset sayfalama sorgusu.
        /// </summary>
        public async Task<Result<KeysetDatePageResult<CustomerInteractionDto>>> GetKeysetPageAsync(
            CustomerInteractionFilterDto filter,
            KeysetDateCursor? afterCursor = null,
            int pageSize = 50,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
                var query = context.CustomerInteractions.AsNoTracking().Where(i => i.IsActive);

                if (filter.Status.HasValue)
                    query = query.Where(i => i.Status == filter.Status.Value);
                if (filter.Priority.HasValue)
                    query = query.Where(i => i.Priority == filter.Priority.Value);
                if (filter.AssignedToUserId.HasValue)
                    query = query.Where(i => i.AssignedToUserId == filter.AssignedToUserId.Value);
                if (filter.CustomerId.HasValue)
                    query = query.Where(i => i.CustomerId == filter.CustomerId.Value);
                if (filter.BallInCourt.HasValue)
                    query = query.Where(i => i.BallInCourt == filter.BallInCourt.Value);

                if (!string.IsNullOrWhiteSpace(filter.SearchText))
                {
                    var ilikePattern = $"%{filter.SearchText.Trim()}%";
                    query = query.Where(i =>
                        EF.Functions.ILike(i.CallerName, ilikePattern) ||
                        EF.Functions.ILike(i.CallerPhone, ilikePattern) ||
                        EF.Functions.ILike(i.CustomerName, ilikePattern) ||
                        EF.Functions.ILike(i.Subject, ilikePattern) ||
                        EF.Functions.ILike(i.Summary, ilikePattern) ||
                        EF.Functions.ILike(i.InteractionNumber, ilikePattern));
                }

                var rawPage = await query.ToKeysetPageByDateAndIdAsync(
                    i => i.CreatedDate,
                    i => i.Id,
                    afterCursor,
                    pageSize,
                    descending: true,
                    cancellationToken: cancellationToken);

                var dtos = rawPage.Items.Select(MapToDto).ToList();
                return Result.Success(new KeysetDatePageResult<CustomerInteractionDto>(
                    dtos,
                    rawPage.NextCursor,
                    rawPage.HasMore,
                    rawPage.TotalCount));
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Müşteri etkileşimleri keyset sayfalanırken hata oluştu: {ex}");
                return Result.Failure<KeysetDatePageResult<CustomerInteractionDto>>($"Etkileşim keyset sorgusu başarısız: {ex.Message}");
            }
        }

        public async Task<Result<List<CustomerPhoneMatchResultDto>>> SearchByPhoneAsync(
            string phoneQuery,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(phoneQuery))
                return Result.Success(new List<CustomerPhoneMatchResultDto>());

            var normalized = PhoneNormalizationHelper.NormalizePhoneNumber(phoneQuery);
            var cleanDigits = new string(phoneQuery.Where(char.IsDigit).ToArray());

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var customers = await context.Customers
                .AsNoTracking()
                .Where(c => c.PhoneNumber.Contains(cleanDigits) ||
                            (normalized.Length > 5 && c.PhoneNumber.Contains(normalized.Substring(normalized.Length - 7))))
                .Take(10)
                .ToListAsync(cancellationToken);

            var results = new List<CustomerPhoneMatchResultDto>();
            foreach (var customer in customers)
            {
                var activeJobs = await context.ServiceJobs
                    .AsNoTracking()
                    .CountAsync(j => j.CustomerId == customer.Id && j.Status != JobStatus.Completed && j.Status != JobStatus.Cancelled, cancellationToken);

                var activeQuotes = await context.Quotes
                    .AsNoTracking()
                    .CountAsync(q => q.CustomerId == customer.Id && q.Status != QuoteStatus.Approved && q.Status != QuoteStatus.Rejected, cancellationToken);

                var pendingInteractions = await context.CustomerInteractions
                    .AsNoTracking()
                    .CountAsync(i => i.CustomerId == customer.Id && i.Status != InteractionStatus.Completed && i.Status != InteractionStatus.Cancelled, cancellationToken);

                results.Add(new CustomerPhoneMatchResultDto
                {
                    CustomerId = customer.Id,
                    FullName = customer.FullName,
                    PhoneNumber = customer.PhoneNumber,
                    Email = customer.Email,
                    FullAddress = customer.FullAddress,
                    ActiveServiceJobsCount = activeJobs,
                    ActiveQuotesCount = activeQuotes,
                    PendingInteractionsCount = pendingInteractions
                });
            }

            return Result.Success(results);
        }

        public async Task<Result<List<CustomerInteractionDto>>> GetByCustomerIdAsync(int customerId, CancellationToken cancellationToken = default)
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var items = await context.CustomerInteractions
                .AsNoTracking()
                .Where(i => i.CustomerId == customerId && i.IsActive)
                .OrderByDescending(i => i.InteractionDate)
                .ToListAsync(cancellationToken);

            return Result.Success(items.Select(MapToDto).ToList());
        }

        public async Task<Result<CustomerInteractionSummaryDto>> GetSummaryMetricsAsync(CancellationToken cancellationToken = default)
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var today = DateTime.UtcNow.Date;
            var now = DateTime.UtcNow;

            var todayQuery = context.CustomerInteractions.AsNoTracking().Where(i => i.IsActive && i.InteractionDate >= today);

            var total = await todayQuery.CountAsync(cancellationToken);
            var followUp = await context.CustomerInteractions.AsNoTracking().CountAsync(i => i.IsActive && i.RequiresFollowUp && i.Status != InteractionStatus.Completed && i.Status != InteractionStatus.Cancelled, cancellationToken);
            var overdue = await context.CustomerInteractions.AsNoTracking().CountAsync(i => i.IsActive && i.RequiresFollowUp && i.FollowUpDate.HasValue && i.FollowUpDate.Value < now && i.Status != InteractionStatus.Completed && i.Status != InteractionStatus.Cancelled, cancellationToken);
            var managerAgenda = await context.CustomerInteractions.AsNoTracking().CountAsync(i => i.IsActive && i.RequiresManagerAttention && i.Status != InteractionStatus.Completed && i.Status != InteractionStatus.Cancelled, cancellationToken);
            var priceQuotes = await todayQuery.CountAsync(i => i.RequestType == InteractionRequestType.PriceQuote, cancellationToken);
            var discoveries = await todayQuery.CountAsync(i => i.RequestType == InteractionRequestType.Discovery, cancellationToken);
            var serviceStatus = await todayQuery.CountAsync(i => i.RequestType == InteractionRequestType.ServiceStatus, cancellationToken);

            return Result.Success(new CustomerInteractionSummaryDto
            {
                TotalInteractionsCount = total,
                FollowUpRequiredCount = followUp,
                OverdueCount = overdue,
                ManagerAgendaCount = managerAgenda,
                PriceQuoteRequestsCount = priceQuotes,
                DiscoveryRequestsCount = discoveries,
                ServiceStatusRequestsCount = serviceStatus
            });
        }

        public async Task<Result<List<CustomerInteractionDto>>> GetManagerAgendaAsync(CancellationToken cancellationToken = default)
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var nowUtc = DateTime.UtcNow;
            var todayUtc = nowUtc.Date;
            var agendaList = new List<CustomerInteractionDto>();

            // 1. İletişim & Talep Kayıtları (Gecikmişler, Bugünküler, Yönetici İlgisi, Kritik Şikâyetler)
            var interactions = await context.CustomerInteractions
                .AsNoTracking()
                .Where(i => i.IsActive &&
                            (i.RequiresManagerAttention || 
                             i.BallInCourt == BallInCourtStatus.Manager ||
                             i.RequestType == InteractionRequestType.ManagerAgenda || 
                             i.Priority == InteractionPriority.Critical ||
                             (i.RequiresFollowUp && i.FollowUpDate.HasValue)) &&
                            i.Status != InteractionStatus.Completed &&
                            i.Status != InteractionStatus.Cancelled)
                .ToListAsync(cancellationToken);

            agendaList.AddRange(interactions.Select(MapToDto));

            // 2. SLA Süresi Dolan veya İhlal Edilmiş Açık Servis İş Emirleri
            var openJobs = await context.ServiceJobs
                .AsNoTracking()
                .Include(j => j.Customer)
                .Where(j => j.Status != JobStatus.Completed && j.Status != JobStatus.Cancelled &&
                            (j.SlaDeadline.HasValue || j.ScheduledDate.HasValue))
                .ToListAsync(cancellationToken);

            var openJobIds = openJobs.Select(j => j.Id).ToList();
            var reviewedJobIds = openJobIds.Count > 0
                ? (await context.ServiceJobHistories
                    .AsNoTracking()
                    .Where(h => h.ServiceJobId.HasValue && openJobIds.Contains(h.ServiceJobId.Value) && h.Action == "Yönetici İncelemesi")
                    .Select(h => h.ServiceJobId!.Value)
                    .Distinct()
                    .ToListAsync(cancellationToken)).ToHashSet()
                : new HashSet<int>();

            foreach (var job in openJobs)
            {
                bool isReviewed = reviewedJobIds.Contains(job.Id);
                int? assignedToId = job.AssignedUserId ?? job.AssignedTechnicianId;

                // SLA Kontrolü (Duraklatılmış durumlar hariç)
                if (job.SlaDeadline.HasValue)
                {
                    bool isPaused = job.Status == JobStatus.WaitingForParts || job.Status == JobStatus.WaitingForApproval;
                    if (!isPaused)
                    {
                        if (job.SlaDeadline.Value < nowUtc)
                        {
                            var hours = (int)(nowUtc - job.SlaDeadline.Value).TotalHours;
                            agendaList.Add(new CustomerInteractionDto
                            {
                                Id = -job.Id,
                                SourceEntityId = job.Id,
                                SourceType = "ServiceJob",
                                InteractionNumber = $"SLA-{job.Id:D5}",
                                CustomerId = job.CustomerId,
                                CustomerName = job.Customer?.FullName ?? "Müşteri",
                                CallerName = job.Customer?.FullName ?? "Müşteri",
                                CallerPhone = job.Customer?.PhoneNumber ?? string.Empty,
                                AssignedToUserId = assignedToId,
                                AssignedToUsername = job.AssignedTechnician,
                                Subject = $"SLA İHLALİ: {job.JobCategory} - {job.Description}",
                                Summary = $"İş Emri #{job.Id}. Hedef SLA süresi {job.SlaDeadline:dd.MM.yyyy HH:mm} tarihinde aşıldı ({hours} saat gecikme).",
                                ManagerNotes = "SLA ihlali yönetici müdahalesi gerektiriyor.",
                                Priority = InteractionPriority.Critical,
                                PriorityLevel = "Critical",
                                PriorityScore = 250 + Math.Min(50, hours * 2),
                                Status = isReviewed ? InteractionStatus.Seen : InteractionStatus.New,
                                IsOverdue = true,
                                OverdueText = $"SLA İhlali ({hours} saat)",
                                InteractionDate = job.CreatedDate,
                                FollowUpDate = job.SlaDeadline
                            });
                        }
                        else if ((job.SlaDeadline.Value - nowUtc).TotalHours <= 4)
                        {
                            var remainHours = Math.Max(1, (int)(job.SlaDeadline.Value - nowUtc).TotalHours);
                            agendaList.Add(new CustomerInteractionDto
                            {
                                Id = -job.Id,
                                SourceEntityId = job.Id,
                                SourceType = "ServiceJob",
                                InteractionNumber = $"SLA-RISK-{job.Id:D5}",
                                CustomerId = job.CustomerId,
                                CustomerName = job.Customer?.FullName ?? "Müşteri",
                                CallerName = job.Customer?.FullName ?? "Müşteri",
                                CallerPhone = job.Customer?.PhoneNumber ?? string.Empty,
                                AssignedToUserId = assignedToId,
                                AssignedToUsername = job.AssignedTechnician,
                                Subject = $"SLA KRİTİK: {job.JobCategory} - {job.Description}",
                                Summary = $"İş Emri #{job.Id} için SLA bitimine {remainHours} saat kaldı.",
                                Priority = InteractionPriority.Critical,
                                PriorityLevel = "Critical",
                                PriorityScore = 180,
                                Status = isReviewed ? InteractionStatus.Seen : InteractionStatus.New,
                                IsOverdue = false,
                                InteractionDate = job.CreatedDate,
                                FollowUpDate = job.SlaDeadline
                            });
                        }
                    }
                }

                // Saha Randevusu Kontrolü
                if (job.ScheduledDate.HasValue)
                {
                    if (job.ScheduledDate.Value.Date == todayUtc)
                    {
                        agendaList.Add(new CustomerInteractionDto
                        {
                            Id = -100000 - job.Id,
                            SourceEntityId = job.Id,
                            SourceType = "ServiceJob",
                            InteractionNumber = $"RANDEVU-{job.Id:D5}",
                            CustomerId = job.CustomerId,
                            CustomerName = job.Customer?.FullName ?? "Müşteri",
                            CallerName = job.Customer?.FullName ?? "Müşteri",
                            CallerPhone = job.Customer?.PhoneNumber ?? string.Empty,
                            AssignedToUserId = assignedToId,
                            AssignedToUsername = job.AssignedTechnician,
                            Subject = $"Bugünkü Saha Randevusu: {job.Customer?.FullName}",
                            Summary = $"İş Emri #{job.Id}. Planlanan Saat: {job.ScheduledDate:HH:mm}. {job.Description}",
                            Priority = InteractionPriority.High,
                            PriorityLevel = "High",
                            PriorityScore = 75,
                            Status = isReviewed ? InteractionStatus.Seen : InteractionStatus.Scheduled,
                            IsOverdue = false,
                            InteractionDate = job.CreatedDate,
                            FollowUpDate = job.ScheduledDate
                        });
                    }
                    else if (job.ScheduledDate.Value.Date < todayUtc)
                    {
                        var days = (int)(todayUtc - job.ScheduledDate.Value.Date).TotalDays;
                        agendaList.Add(new CustomerInteractionDto
                        {
                            Id = -100000 - job.Id,
                            SourceEntityId = job.Id,
                            SourceType = "ServiceJob",
                            InteractionNumber = $"GECIKEN-{job.Id:D5}",
                            CustomerId = job.CustomerId,
                            CustomerName = job.Customer?.FullName ?? "Müşteri",
                            CallerName = job.Customer?.FullName ?? "Müşteri",
                            CallerPhone = job.Customer?.PhoneNumber ?? string.Empty,
                            AssignedToUserId = assignedToId,
                            AssignedToUsername = job.AssignedTechnician,
                            Subject = $"Gecikmiş Saha Randevusu: {job.Customer?.FullName}",
                            Summary = $"İş Emri #{job.Id}. Planlanan tarih: {job.ScheduledDate:dd.MM.yyyy}. Randevu gerçekleştirilemedi.",
                            Priority = InteractionPriority.Critical,
                            PriorityLevel = "Critical",
                            PriorityScore = 150 + Math.Min(30, days * 5),
                            Status = isReviewed ? InteractionStatus.Seen : InteractionStatus.Scheduled,
                            IsOverdue = true,
                            OverdueText = $"{days} gün gecikti",
                            InteractionDate = job.CreatedDate,
                            FollowUpDate = job.ScheduledDate
                        });
                    }
                }
            }

            // 3. Uzun Süredir Onay Bekleyen Teklifler (7+ Gün)
            var staleDate = nowUtc.AddDays(-7);
            var staleProjects = await context.ServiceProjects
                .AsNoTracking()
                .Include(p => p.Customer)
                .Where(p => p.PipelineStage == PipelineStage.Quoted && p.CreatedDate <= staleDate)
                .Take(10)
                .ToListAsync(cancellationToken);

            foreach (var sp in staleProjects)
            {
                var days = (int)(nowUtc - sp.CreatedDate).TotalDays;
                agendaList.Add(new CustomerInteractionDto
                {
                    Id = -200000 - sp.Id,
                    SourceEntityId = sp.Id,
                    SourceType = "QuoteApproval",
                    InteractionNumber = $"TEKLIF-{sp.Id:D5}",
                    CustomerId = sp.CustomerId,
                    CustomerName = sp.Customer?.FullName ?? "Müşteri",
                    CallerName = sp.Customer?.FullName ?? "Müşteri",
                    CallerPhone = sp.Customer?.PhoneNumber ?? string.Empty,
                    Subject = $"Onay Bekleyen Fırsat: {sp.Title}",
                    Summary = $"{sp.Customer?.FullName} için {sp.CreatedDate:dd.MM.yyyy} tarihinde oluşturulan teklif {days} gündür onay bekliyor.",
                    Priority = InteractionPriority.Normal,
                    PriorityLevel = "Normal",
                    PriorityScore = 40 + Math.Min(20, days),
                    Status = InteractionStatus.New,
                    IsOverdue = false,
                    InteractionDate = sp.CreatedDate
                });
            }

            // Öncelik puanına ve ardından takip/etkileşim saatine göre sırala
            var sortedList = agendaList
                .OrderByDescending(x => x.PriorityScore)
                .ThenBy(x => x.FollowUpDate ?? x.InteractionDate)
                .ToList();

            return Result.Success(sortedList);
        }

        public async Task<Result<List<CustomerInteractionDto>>> GetOverdueFollowUpsAsync(CancellationToken cancellationToken = default)
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var now = DateTime.UtcNow;

            var items = await context.CustomerInteractions
                .AsNoTracking()
                .Where(i => i.IsActive &&
                            i.RequiresFollowUp &&
                            i.FollowUpDate.HasValue &&
                            i.FollowUpDate.Value < now &&
                            i.Status != InteractionStatus.Completed &&
                            i.Status != InteractionStatus.Cancelled)
                .OrderBy(i => i.FollowUpDate)
                .ToListAsync(cancellationToken);

            return Result.Success(items.Select(MapToDto).ToList());
        }

        public async Task<Result<CallerContextDto>> LookupCallerContextAsync(
            string phoneOrQuery,
            CancellationToken cancellationToken = default)
        {
            var result = new CallerContextDto
            {
                PhoneNumber = phoneOrQuery ?? string.Empty,
                MatchedPhone = phoneOrQuery ?? string.Empty
            };

            if (string.IsNullOrWhiteSpace(phoneOrQuery))
                return Result.Success(result);

            var cleanDigits = new string(phoneOrQuery.Where(char.IsDigit).ToArray());
            var queryLower = phoneOrQuery.Trim().ToLower();
            var normalized = PhoneNormalizationHelper.NormalizePhoneNumber(phoneOrQuery);

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            // @anchor: caller-lookup-exact-phone-match
            // Yanlış müşteri eşleştirmesini önlemek için önce TAM eşleşme, sonra
            // yalnızca tek aday dönen son-10-hane eşleşmesi kullanılır. Son 7 hane
            // Contains araması kaldırıldı (0212 123 45 67 != 0532 123 45 67).
            Customer? customer = null;
            if (cleanDigits.Length >= 10)
            {
                customer = await context.Customers
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.PhoneDigits == cleanDigits ||
                                              c.PhoneNumber == phoneOrQuery.Trim(), cancellationToken);

                if (customer is null)
                {
                    var lastTen = cleanDigits[^10..];
                    var candidates = await context.Customers
                        .AsNoTracking()
                        .Where(c => c.PhoneDigits.EndsWith(lastTen))
                        .Take(2)
                        .ToListAsync(cancellationToken);

                    // Birden fazla aday varsa otomatik bağlama yapılmaz.
                    customer = candidates.Count == 1 ? candidates[0] : null;
                }
            }
            else if (queryLower.Length >= 2)
            {
                customer = await context.Customers
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.FullName.ToLower().Contains(queryLower), cancellationToken);
            }

            if (customer != null)
            {
                result.CustomerId = customer.Id;
                result.FullName = customer.FullName;
                result.PhoneNumber = customer.PhoneNumber;
                result.MatchedPhone = customer.PhoneNumber;
                result.Email = customer.Email;
                result.FullAddress = customer.FullAddress;

                // Açık İş Emirleri Sayısı
                result.OpenServiceJobsCount = await context.ServiceJobs
                    .AsNoTracking()
                    .CountAsync(j => j.CustomerId == customer.Id &&
                                     j.Status != JobStatus.Completed &&
                                     j.Status != JobStatus.Cancelled, cancellationToken);

                // Bekleyen Teklif Sayısı
                result.PendingQuotesCount = await context.Quotes
                    .AsNoTracking()
                    .CountAsync(q => q.CustomerId == customer.Id &&
                                     q.Status != QuoteStatus.Approved &&
                                     q.Status != QuoteStatus.Rejected, cancellationToken);

                // Bekleyen Görüşme/Talep Sayısı
                result.PendingInteractionsCount = await context.CustomerInteractions
                    .AsNoTracking()
                    .CountAsync(i => i.CustomerId == customer.Id &&
                                     i.Status != InteractionStatus.Completed &&
                                     i.Status != InteractionStatus.Cancelled, cancellationToken);

                // Cari Bakiye Hesaplama (Borç - Alacak)
                try
                {
                    var balanceSum = await context.Transactions
                        .AsNoTracking()
                        .Where(t => t.CustomerId == customer.Id)
                        .SumAsync(t => t.Type == TransactionType.Debt ? t.Amount : -t.Amount, cancellationToken);
                    result.CurrentBalance = balanceSum;
                }
                catch
                {
                    result.CurrentBalance = 0m;
                }

                // Son 3 Görüşme
                var recent = await context.CustomerInteractions
                    .AsNoTracking()
                    .Where(i => i.CustomerId == customer.Id)
                    .OrderByDescending(i => i.CreatedDate)
                    .Take(3)
                    .Select(i => new CallerRecentInteractionDto
                    {
                        Id = i.Id,
                        InteractionNumber = i.InteractionNumber,
                        InteractionDate = i.InteractionDate,
                        Subject = i.Subject,
                        Summary = i.Summary,
                        Status = i.Status,
                        RequestType = i.RequestType,
                        CreatedByUsername = i.CreatedByUsername
                    })
                    .ToListAsync(cancellationToken);

                result.RecentInteractions = recent;
            }
            else if (cleanDigits.Length >= 10)
            {
                // Kayıtlı müşteri yoksa, numara bazlı geçmiş görüşme özetleri (tam/son-10 eşleşme)
                var lastTen = cleanDigits[^10..];
                var pastInteractions = await context.CustomerInteractions
                    .AsNoTracking()
                    .Where(i => (normalized != "" && i.NormalizedPhone == normalized) ||
                                i.NormalizedPhone.EndsWith(lastTen) ||
                                i.CallerPhone.EndsWith(lastTen))
                    .OrderByDescending(i => i.CreatedDate)
                    .Take(3)
                    .Select(i => new CallerRecentInteractionDto
                    {
                        Id = i.Id,
                        InteractionNumber = i.InteractionNumber,
                        InteractionDate = i.InteractionDate,
                        Subject = i.Subject,
                        Summary = i.Summary,
                        Status = i.Status,
                        RequestType = i.RequestType,
                        CreatedByUsername = i.CreatedByUsername
                    })
                    .ToListAsync(cancellationToken);

                result.RecentInteractions = pastInteractions;
                result.PendingInteractionsCount = await context.CustomerInteractions
                    .AsNoTracking()
                    .CountAsync(i => ((normalized != "" && i.NormalizedPhone == normalized) ||
                                      i.NormalizedPhone.EndsWith(lastTen) ||
                                      i.CallerPhone.EndsWith(lastTen)) &&
                                     i.Status != InteractionStatus.Completed &&
                                     i.Status != InteractionStatus.Cancelled, cancellationToken);
            }

            return Result.Success(result);
        }

        public async Task<Result<List<CalendarDaySummaryDto>>> GetCalendarDayCountsAsync(
            int year,
            int month,
            CancellationToken cancellationToken = default)
        {
            // @anchor: ia1-utc-plus-3-calendar-boundaries
            var localMonthStart = DateTime.SpecifyKind(new DateTime(year, month, 1), DateTimeKind.Local);
            var startUtc = localMonthStart.ToUniversalTime();
            var endUtc = localMonthStart.AddMonths(1).ToUniversalTime();
            var nowUtc = DateTime.UtcNow;

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            // Hafif SQL projeksiyonu -> yerel gün (.ToLocalTime().Date) gruplaması (00:00-02:59 UTC+3 kayması önlenir)
            var rawRows = await context.CustomerInteractions
                .AsNoTracking()
                .Where(i => i.IsActive && !i.IsDraft &&
                            ((i.FollowUpDate >= startUtc && i.FollowUpDate < endUtc) ||
                             (i.FollowUpDate == null && i.InteractionDate >= startUtc && i.InteractionDate < endUtc)))
                .Select(i => new
                {
                    TargetUtc = i.FollowUpDate ?? i.InteractionDate,
                    IsOverdue = i.FollowUpDate.HasValue && i.FollowUpDate.Value < nowUtc &&
                                i.Status != InteractionStatus.Completed && i.Status != InteractionStatus.Cancelled,
                    IsManager = i.RequiresManagerAttention || i.BallInCourt == BallInCourtStatus.Manager || i.RequestType == InteractionRequestType.ManagerAgenda
                })
                .ToListAsync(cancellationToken);

            var list = rawRows
                .GroupBy(x => x.TargetUtc.ToLocalTime().Date)
                .Select(g => new CalendarDaySummaryDto
                {
                    Date = g.Key,
                    Day = g.Key.Day,
                    TotalCount = g.Count(),
                    OverdueCount = g.Count(x => x.IsOverdue),
                    HasManagerAgenda = g.Any(x => x.IsManager)
                })
                .OrderBy(x => x.Day)
                .ToList();

            return Result.Success(list);
        }

        private static CustomerInteractionDto MapToDto(CustomerInteraction entity)
        {
            var nowUtc = DateTime.UtcNow;
            bool isOverdue = entity.RequiresFollowUp &&
                             entity.FollowUpDate.HasValue &&
                             entity.FollowUpDate.Value < nowUtc &&
                             entity.Status != InteractionStatus.Completed &&
                             entity.Status != InteractionStatus.Cancelled;

            string? overdueText = null;
            if (isOverdue)
            {
                var diff = nowUtc - entity.FollowUpDate!.Value;
                if (diff.TotalDays >= 1)
                    overdueText = $"{(int)diff.TotalDays} gün gecikti";
                else
                    overdueText = $"{(int)Math.Max(1, diff.TotalHours)} saat gecikti";
            }

            int score = 0;
            if (entity.Priority == InteractionPriority.Critical) score += 100;
            else if (entity.Priority == InteractionPriority.High) score += 60;
            else score += 20;

            if (isOverdue)
            {
                score += 100;
                var hours = (int)(nowUtc - entity.FollowUpDate!.Value).TotalHours;
                score += Math.Min(50, hours * 2);
            }
            else if (entity.FollowUpDate.HasValue && entity.FollowUpDate.Value.Date == nowUtc.Date)
            {
                score += 40;
            }

            if (entity.RequiresManagerAttention || entity.BallInCourt == BallInCourtStatus.Manager) score += 50;
            if (entity.RequestType == InteractionRequestType.Complaint) score += 40;

            string priorityLevel = score >= 120 ? "Critical" : (score >= 60 ? "High" : "Normal");

            var threadEntries = SafeDeserializeList<InteractionThreadEntry>(entity.EntriesJson);

            foreach (var entry in threadEntries)
            {
                if (!string.IsNullOrEmpty(entry.Content))
                {
                    entry.Content = entry.Content
                        .Replace("★ PATRON TALİMATI:", "[YÖNETİCİ TALİMATI]")
                        .Replace("★ Vaka yönetici / patron incelemesine ve kararına sevk edildi.", "Vaka yönetici incelemesine ve kararına sevk edildi.")
                        .Replace("Top durumu güncellendi:", "Sorumluluk durumu güncellendi:")
                        .TrimStart('★', ' ');
                }
            }

            var checklist = SafeDeserializeList<InteractionChecklistItem>(entity.ChecklistJson);

            return new CustomerInteractionDto
            {
                Id = entity.Id,
                SourceEntityId = entity.Id,
                SourceType = "Interaction",
                InteractionNumber = entity.InteractionNumber,
                CustomerId = entity.CustomerId,
                CustomerName = entity.CustomerName,
                CallerName = entity.CallerName,
                CallerPhone = entity.CallerPhone,
                NormalizedPhone = entity.NormalizedPhone,
                Channel = entity.Channel,
                RequestType = entity.RequestType,
                Subject = entity.Subject,
                Summary = entity.Summary,
                DetailedNotes = entity.DetailedNotes,
                Priority = entity.Priority,
                PriorityScore = score,
                PriorityLevel = priorityLevel,
                Status = isOverdue ? InteractionStatus.Scheduled : entity.Status,
                IsOverdue = isOverdue,
                OverdueText = overdueText,
                InteractionDate = entity.InteractionDate,
                CreatedByUserId = entity.CreatedByUserId,
                CreatedByUsername = entity.CreatedByUsername,
                AssignedToUserId = entity.AssignedToUserId,
                AssignedToUsername = entity.AssignedToUsername,
                RequiresFollowUp = entity.RequiresFollowUp,
                FollowUpDate = entity.FollowUpDate,
                RequiresManagerAttention = entity.RequiresManagerAttention,
                ManagerNotes = entity.ManagerNotes,
                CompletedDate = entity.CompletedDate,
                ResolutionNotes = entity.ResolutionNotes,
                RelatedEntityType = entity.RelatedEntityType ?? entity.ConvertedEntityType ?? entity.LinkedEntityType,
                RelatedEntityId = entity.RelatedEntityId ?? entity.ConvertedEntityId ?? entity.LinkedEntityId,
                RelatedEntityNumber = entity.RelatedEntityNumber ?? entity.ConvertedEntityNumber,
                Direction = entity.Direction,
                BallInCourt = entity.BallInCourt,
                SnoozedUntilUtc = entity.SnoozedUntilUtc,
                SlaDueAtUtc = entity.SlaDueAtUtc,
                SlaWarnedAtUtc = entity.SlaWarnedAtUtc,
                SlaEscalatedAtUtc = entity.SlaEscalatedAtUtc,
                LinkedEntityType = entity.LinkedEntityType,
                LinkedEntityId = entity.LinkedEntityId,
                EntriesJson = entity.EntriesJson,
                ChecklistJson = entity.ChecklistJson,
                ThreadEntries = threadEntries,
                ChecklistItems = checklist,
                IsDraft = entity.IsDraft,
                CreatedDate = entity.CreatedDate
            };
        }

        // @anchor: interaction-smart-priority-queue-read
        public async Task<Result<SmartPriorityQueuePageDto>> GetSmartPriorityQueueAsync(
            string? queueFilter = "Open",
            string? search = null,
            int? currentUserId = null,
            int page = 1,
            int pageSize = 40,
            CancellationToken cancellationToken = default)
        {
            var safePage = Math.Max(1, page);
            var safePageSize = Math.Clamp(pageSize, 1, 50);
            var nowUtc = DateTime.UtcNow;
            var todayStartUtc = nowUtc.Date;
            var tomorrowStartUtc = todayStartUtc.AddDays(1);

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var activeBase = context.CustomerInteractions.AsNoTracking()
                .Where(i => i.IsActive && !i.IsArchived);

            var openBase = activeBase
                .Where(i => i.Status != InteractionStatus.Completed && i.Status != InteractionStatus.Cancelled);

            // SQL aggregate badge counts (0 in-memory ToList)
            var totalOpen = await openBase.CountAsync(cancellationToken);
            var overdueCount = await openBase.CountAsync(i =>
                (i.SlaDueAtUtc != null && i.SlaDueAtUtc < nowUtc) ||
                (i.RequiresFollowUp && i.FollowUpDate != null && i.FollowUpDate < nowUtc), cancellationToken);
            var dueTodayCount = await openBase.CountAsync(i =>
                (i.FollowUpDate != null && i.FollowUpDate >= todayStartUtc && i.FollowUpDate < tomorrowStartUtc) ||
                (i.SlaDueAtUtc != null && i.SlaDueAtUtc >= todayStartUtc && i.SlaDueAtUtc < tomorrowStartUtc), cancellationToken);
            var unassignedCount = await openBase.CountAsync(i => i.AssignedToUserId == null, cancellationToken);
            var mineCount = currentUserId.HasValue && currentUserId.Value > 0
                ? await openBase.CountAsync(i => i.AssignedToUserId == currentUserId.Value, cancellationToken)
                : 0;
            var closedCount = await activeBase.CountAsync(i =>
                i.Status == InteractionStatus.Completed || i.Status == InteractionStatus.Cancelled, cancellationToken);

            var badges = new SmartQueueBadgesDto(totalOpen, overdueCount, dueTodayCount, unassignedCount, mineCount, closedCount);

            var filter = string.IsNullOrWhiteSpace(queueFilter) ? "Open" : queueFilter.Trim();
            IQueryable<CustomerInteraction> query = filter.ToLowerInvariant() switch
            {
                "overdue" or "geciken" => openBase.Where(i =>
                    (i.SlaDueAtUtc != null && i.SlaDueAtUtc < nowUtc) ||
                    (i.RequiresFollowUp && i.FollowUpDate != null && i.FollowUpDate < nowUtc)),
                "duetoday" or "today" or "bugün" or "bugun" => openBase.Where(i =>
                    (i.FollowUpDate != null && i.FollowUpDate >= todayStartUtc && i.FollowUpDate < tomorrowStartUtc) ||
                    (i.SlaDueAtUtc != null && i.SlaDueAtUtc >= todayStartUtc && i.SlaDueAtUtc < tomorrowStartUtc)),
                "unassigned" or "sahipsiz" or "atanmamış" => openBase.Where(i => i.AssignedToUserId == null),
                "mine" or "bana atanan" => currentUserId.HasValue && currentUserId.Value > 0
                    ? openBase.Where(i => i.AssignedToUserId == currentUserId.Value)
                    : openBase.Where(i => false),
                "closed" or "kapandı" or "tamamlanan" => activeBase.Where(i =>
                    i.Status == InteractionStatus.Completed || i.Status == InteractionStatus.Cancelled),
                "all" or "tümü" => activeBase,
                _ => openBase
            };

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLowerInvariant();
                query = query.Where(i =>
                    i.CallerName.ToLower().Contains(term) ||
                    i.CallerPhone.ToLower().Contains(term) ||
                    i.CustomerName.ToLower().Contains(term) ||
                    i.Subject.ToLower().Contains(term) ||
                    i.Summary.ToLower().Contains(term) ||
                    i.InteractionNumber.ToLower().Contains(term));
            }

            var totalFiltered = await query.CountAsync(cancellationToken);

            var rows = await query
                .OrderByDescending(i =>
                    i.Status != InteractionStatus.Completed &&
                    i.Status != InteractionStatus.Cancelled &&
                    ((i.SlaDueAtUtc != null && i.SlaDueAtUtc < nowUtc) ||
                     (i.RequiresFollowUp && i.FollowUpDate != null && i.FollowUpDate < nowUtc)))
                .ThenByDescending(i => (int)i.Priority)
                .ThenByDescending(i => i.FollowUpDate != null && i.FollowUpDate >= todayStartUtc && i.FollowUpDate < tomorrowStartUtc)
                .ThenByDescending(i => i.AssignedToUserId == null)
                .ThenByDescending(i => i.CreatedDate)
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .Select(i => new
                {
                    i.Id,
                    i.InteractionNumber,
                    i.CustomerId,
                    i.CustomerName,
                    i.CallerName,
                    i.CallerPhone,
                    i.Channel,
                    i.RequestType,
                    i.Subject,
                    i.Summary,
                    i.Priority,
                    i.Status,
                    i.AssignedToUserId,
                    i.AssignedToUsername,
                    i.SlaDueAtUtc,
                    i.FollowUpDate,
                    i.RequiresFollowUp,
                    i.CreatedDate,
                    ConvertedType = i.ConvertedEntityType ?? i.RelatedEntityType,
                    ConvertedId = i.ConvertedEntityId ?? i.RelatedEntityId,
                    ConvertedNo = i.ConvertedEntityNumber ?? i.RelatedEntityNumber
                })
                .ToListAsync(cancellationToken);

            var items = rows.Select(r =>
            {
                var isClosed = r.Status == InteractionStatus.Completed || r.Status == InteractionStatus.Cancelled;
                var targetDueUtc = r.FollowUpDate ?? r.SlaDueAtUtc;
                var isOverdue = !isClosed && targetDueUtc.HasValue && targetDueUtc.Value < nowUtc;
                var remainingLabel = FormatSlaRemainingLabel(targetDueUtc, nowUtc, isClosed);

                return new SmartQueueItemDto(
                    r.Id,
                    r.InteractionNumber,
                    r.CustomerId,
                    r.CustomerName,
                    r.CallerName,
                    r.CallerPhone,
                    r.Channel,
                    r.RequestType,
                    r.Subject,
                    r.Summary,
                    r.Priority,
                    r.Status,
                    r.AssignedToUserId,
                    r.AssignedToUsername,
                    r.SlaDueAtUtc,
                    r.FollowUpDate,
                    r.CreatedDate,
                    isOverdue,
                    remainingLabel,
                    !r.AssignedToUserId.HasValue,
                    r.ConvertedId.HasValue,
                    r.ConvertedType,
                    r.ConvertedNo);
            }).ToList();

            return Result.Success(new SmartPriorityQueuePageDto(items, totalFiltered, safePage, safePageSize, badges));
        }

        private static string FormatSlaRemainingLabel(DateTime? targetDueUtc, DateTime nowUtc, bool isClosed)
        {
            if (isClosed) return "Kapandı";
            if (!targetDueUtc.HasValue) return "-";

            var diff = targetDueUtc.Value - nowUtc;
            if (diff.TotalMinutes < 0)
            {
                var abs = diff.Duration();
                if (abs.TotalDays >= 1) return $"{(int)abs.TotalDays}g Gecikti";
                if (abs.TotalHours >= 1) return $"{(int)abs.TotalHours}s Gecikti";
                return $"{Math.Max(1, (int)abs.TotalMinutes)}dk Gecikti";
            }

            var localDue = targetDueUtc.Value.ToLocalTime();
            var localToday = nowUtc.ToLocalTime().Date;
            if (localDue.Date == localToday) return $"Bugün {localDue:HH:mm}";
            if (localDue.Date == localToday.AddDays(1)) return $"Yarın {localDue:HH:mm}";
            return localDue.ToString("dd.MM HH:mm");
        }

        public async Task<Result<IReadOnlyList<InteractionAttachmentDto>>> GetAttachmentsAsync(
            int interactionId,
            CancellationToken cancellationToken = default)
        {
            if (interactionId <= 0)
                return Result.Success<IReadOnlyList<InteractionAttachmentDto>>(Array.Empty<InteractionAttachmentDto>());

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var list = await context.CustomerInteractionAttachments.AsNoTracking()
                .Where(a => a.InteractionId == interactionId && !a.IsDeleted)
                .OrderByDescending(a => a.UploadedAtUtc)
                .Take(100)
                .Select(a => new InteractionAttachmentDto(
                    a.Id,
                    a.InteractionId,
                    a.FileName,
                    a.RelativePath,
                    a.MimeType,
                    a.SizeBytes,
                    a.Sha256,
                    a.UploadedBy,
                    a.UploadedAtUtc))
                .ToListAsync(cancellationToken);

            return Result.Success<IReadOnlyList<InteractionAttachmentDto>>(list);
        }

        // @anchor: interaction-agenda-dashboard-pulse
        public async Task<Result<InteractionAgendaPulseDto>> GetInteractionPulseForAgendaAsync(
            int? currentUserId,
            int topUrgentTake = 8,
            CancellationToken cancellationToken = default)
        {
            var safeTake = Math.Clamp(topUrgentTake, 1, 20);
            var nowUtc = DateTime.UtcNow;
            var localToday = nowUtc.ToLocalTime().Date;
            var localDayStartUtc = DateTime.SpecifyKind(localToday, DateTimeKind.Local).ToUniversalTime();
            var localDayEndUtc = DateTime.SpecifyKind(localToday.AddDays(1), DateTimeKind.Local).ToUniversalTime();

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var openBase = context.CustomerInteractions.AsNoTracking()
                .Where(i => i.IsActive && !i.IsArchived &&
                            i.Status != InteractionStatus.Completed &&
                            i.Status != InteractionStatus.Cancelled);

            var overdueCount = await openBase.CountAsync(i =>
                (i.SlaDueAtUtc != null && i.SlaDueAtUtc < nowUtc) ||
                (i.RequiresFollowUp && i.FollowUpDate != null && i.FollowUpDate < nowUtc), cancellationToken);

            var dueTodayCount = await openBase.CountAsync(i =>
                (i.FollowUpDate != null && i.FollowUpDate >= localDayStartUtc && i.FollowUpDate < localDayEndUtc) ||
                (i.SlaDueAtUtc != null && i.SlaDueAtUtc >= localDayStartUtc && i.SlaDueAtUtc < localDayEndUtc), cancellationToken);

            var unassignedCount = await openBase.CountAsync(i => i.AssignedToUserId == null, cancellationToken);

            var mineOpenCount = currentUserId.HasValue && currentUserId.Value > 0
                ? await openBase.CountAsync(i => i.AssignedToUserId == currentUserId.Value, cancellationToken)
                : 0;

            var urgentRows = await openBase
                .Where(i =>
                    (i.SlaDueAtUtc != null && i.SlaDueAtUtc < nowUtc) ||
                    (i.RequiresFollowUp && i.FollowUpDate != null && i.FollowUpDate < nowUtc) ||
                    i.Priority == InteractionPriority.Critical ||
                    i.Priority == InteractionPriority.High ||
                    i.AssignedToUserId == null)
                .OrderByDescending(i =>
                    (i.SlaDueAtUtc != null && i.SlaDueAtUtc < nowUtc) ||
                    (i.RequiresFollowUp && i.FollowUpDate != null && i.FollowUpDate < nowUtc))
                .ThenByDescending(i => (int)i.Priority)
                .ThenByDescending(i => i.AssignedToUserId == null)
                .ThenByDescending(i => i.CreatedDate)
                .Take(safeTake)
                .Select(i => new
                {
                    i.Id,
                    i.InteractionNumber,
                    i.Subject,
                    i.CallerName,
                    i.Priority,
                    TargetDue = i.FollowUpDate ?? i.SlaDueAtUtc,
                    i.AssignedToUserId,
                    i.Channel
                })
                .ToListAsync(cancellationToken);

            var urgentItems = urgentRows.Select(r => new UrgentInteractionPulseItemDto(
                r.Id,
                r.InteractionNumber,
                r.Subject,
                r.CallerName,
                r.Priority,
                r.TargetDue,
                r.TargetDue.HasValue && r.TargetDue.Value < nowUtc,
                !r.AssignedToUserId.HasValue,
                r.Channel)).ToList();

            return Result.Success(new InteractionAgendaPulseDto(
                overdueCount,
                dueTodayCount,
                unassignedCount,
                mineOpenCount,
                urgentItems));
        }

        public async Task<Result<InteractionExportResultDto>> GetInteractionsForExportAsync(
            InteractionExportFilter filter,
            CancellationToken cancellationToken = default)
        {
            filter ??= new InteractionExportFilter();
            if (filter.StartUtc.HasValue && filter.EndUtc.HasValue &&
                (filter.EndUtc.Value - filter.StartUtc.Value).TotalDays > 366)
            {
                return Result.Failure<InteractionExportResultDto>("Dışa aktarım tarih aralığı en fazla 366 gün olabilir.");
            }

            var nowUtc = DateTime.UtcNow;
            var todayStartUtc = nowUtc.Date;
            var tomorrowStartUtc = todayStartUtc.AddDays(1);
            const int maxExportCap = 10_000;

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var activeBase = context.CustomerInteractions.AsNoTracking()
                .Where(i => i.IsActive && !i.IsArchived);

            var openBase = activeBase
                .Where(i => i.Status != InteractionStatus.Completed && i.Status != InteractionStatus.Cancelled);

            var queueKey = string.IsNullOrWhiteSpace(filter.QueueFilter) ? "All" : filter.QueueFilter.Trim();
            IQueryable<CustomerInteraction> query = queueKey.ToLowerInvariant() switch
            {
                "overdue" or "geciken" => openBase.Where(i =>
                    (i.SlaDueAtUtc != null && i.SlaDueAtUtc < nowUtc) ||
                    (i.RequiresFollowUp && i.FollowUpDate != null && i.FollowUpDate < nowUtc)),
                "duetoday" or "today" or "bugün" => openBase.Where(i =>
                    (i.FollowUpDate != null && i.FollowUpDate >= todayStartUtc && i.FollowUpDate < tomorrowStartUtc) ||
                    (i.SlaDueAtUtc != null && i.SlaDueAtUtc >= todayStartUtc && i.SlaDueAtUtc < tomorrowStartUtc)),
                "unassigned" or "sahipsiz" => openBase.Where(i => i.AssignedToUserId == null),
                "mine" or "bana atanan" => filter.CurrentUserId.HasValue && filter.CurrentUserId.Value > 0
                    ? openBase.Where(i => i.AssignedToUserId == filter.CurrentUserId.Value)
                    : openBase.Where(i => false),
                "open" or "açık" => openBase,
                "closed" or "kapandı" => activeBase.Where(i =>
                    i.Status == InteractionStatus.Completed || i.Status == InteractionStatus.Cancelled),
                _ => activeBase
            };

            if (filter.StartUtc.HasValue)
                query = query.Where(i => i.CreatedDate >= filter.StartUtc.Value);
            if (filter.EndUtc.HasValue)
                query = query.Where(i => i.CreatedDate <= filter.EndUtc.Value);

            if (!string.IsNullOrWhiteSpace(filter.Search))
            {
                var term = filter.Search.Trim().ToLowerInvariant();
                query = query.Where(i =>
                    i.CallerName.ToLower().Contains(term) ||
                    i.CallerPhone.ToLower().Contains(term) ||
                    i.CustomerName.ToLower().Contains(term) ||
                    i.Subject.ToLower().Contains(term) ||
                    i.Summary.ToLower().Contains(term) ||
                    i.InteractionNumber.ToLower().Contains(term));
            }

            var totalMatched = await query.CountAsync(cancellationToken);
            var rows = await query
                .OrderByDescending(i => i.CreatedDate)
                .Take(maxExportCap)
                .Select(i => new
                {
                    i.Id,
                    i.InteractionNumber,
                    i.CustomerId,
                    i.CustomerName,
                    i.CallerName,
                    i.CallerPhone,
                    i.Channel,
                    i.RequestType,
                    i.Subject,
                    i.Summary,
                    i.Priority,
                    i.Status,
                    i.AssignedToUserId,
                    i.AssignedToUsername,
                    i.SlaDueAtUtc,
                    i.FollowUpDate,
                    i.CreatedDate,
                    ConvertedType = i.ConvertedEntityType ?? i.RelatedEntityType,
                    ConvertedId = i.ConvertedEntityId ?? i.RelatedEntityId,
                    ConvertedNo = i.ConvertedEntityNumber ?? i.RelatedEntityNumber
                })
                .ToListAsync(cancellationToken);

            var items = rows.Select(r =>
            {
                var isClosed = r.Status == InteractionStatus.Completed || r.Status == InteractionStatus.Cancelled;
                var targetDueUtc = r.FollowUpDate ?? r.SlaDueAtUtc;
                var isOverdue = !isClosed && targetDueUtc.HasValue && targetDueUtc.Value < nowUtc;
                return new SmartQueueItemDto(
                    r.Id, r.InteractionNumber, r.CustomerId, r.CustomerName, r.CallerName, r.CallerPhone,
                    r.Channel, r.RequestType, r.Subject, r.Summary, r.Priority, r.Status,
                    r.AssignedToUserId, r.AssignedToUsername, r.SlaDueAtUtc, r.FollowUpDate, r.CreatedDate,
                    isOverdue, FormatSlaRemainingLabel(targetDueUtc, nowUtc, isClosed),
                    !r.AssignedToUserId.HasValue, r.ConvertedId.HasValue, r.ConvertedType, r.ConvertedNo);
            }).ToList();

            return Result.Success(new InteractionExportResultDto(items, totalMatched > maxExportCap, totalMatched));
        }
    }
}
