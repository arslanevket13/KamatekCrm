using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services
{
    public class CustomerInteractionCommandService : ICustomerInteractionCommandService
    {
        private const string AuditEntity = "CustomerInteraction";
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
                System.Diagnostics.Trace.TraceWarning($"CustomerInteraction command JSON deserialize failed for {typeof(T).Name}: {ex.Message}");
                return new List<T>();
            }
        }
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IApplicationAuthorizationService _authorization;
        private readonly ICurrentUserContext _currentUser;
        private readonly IInteractionEventNotifier? _eventNotifier;
        private readonly IInteractionDraftStore _draftStore;
        private readonly IWorkstationDataChangeNotifier? _workstationNotifier;

        public CustomerInteractionCommandService(
            IDbContextFactory<AppDbContext> dbContextFactory,
            IApplicationAuthorizationService authorization,
            ICurrentUserContext currentUser,
            IInteractionEventNotifier? eventNotifier = null,
            IInteractionDraftStore? draftStore = null,
            IWorkstationDataChangeNotifier? workstationNotifier = null)
        {
            _dbContextFactory = dbContextFactory;
            _authorization = authorization;
            _currentUser = currentUser;
            _eventNotifier = eventNotifier;
            _draftStore = draftStore ?? new LocalFileInteractionDraftStore();
            _workstationNotifier = workstationNotifier;
        }

        public async Task<Result<CustomerInteractionDto>> CreateAsync(
            CreateCustomerInteractionDto dto,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return Result.Failure<CustomerInteractionDto>(auth.Error);

            if (dto.IdempotencyKey == Guid.Empty)
                return Result.Failure<CustomerInteractionDto>("İşlem anahtarı geçerli değil.");
            if (string.IsNullOrWhiteSpace(dto.CallerName))
                return Result.Failure<CustomerInteractionDto>("Arayan kişi adı gereklidir.");
            if (string.IsNullOrWhiteSpace(dto.CallerPhone))
                return Result.Failure<CustomerInteractionDto>("Arayan telefon numarası gereklidir.");
            if (string.IsNullOrWhiteSpace(dto.Subject))
                return Result.Failure<CustomerInteractionDto>("Görüşme konusu gereklidir.");
            if (string.IsNullOrWhiteSpace(dto.Summary))
                return Result.Failure<CustomerInteractionDto>("Görüşme özeti gereklidir.");

            if (dto.RequiresFollowUp && !dto.FollowUpDate.HasValue)
                return Result.Failure<CustomerInteractionDto>("Takip gerektiren görüşmelerde takip tarihi seçilmelidir.");

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            try
            {
            return await context.ExecuteInTransactionAsync(async transaction =>
            {
                // @anchor: interaction-create-idempotency
                // 1) Kalıcı idempotency anahtarı ile hızlı tekrar kontrolü (DB unique index destekli).
                var byKey = await context.CustomerInteractions.AsNoTracking()
                    .FirstOrDefaultAsync(i => i.IdempotencyKey == dto.IdempotencyKey, cancellationToken);
                if (byKey is not null)
                    return Result.Success(MapToDto(byKey));

                // 2) Eski kayıtlar için ActivityLog referansı fallback'i.
                var reference = $"INTERACTION-CREATE:{dto.IdempotencyKey:N}";
                var previousLog = await context.ActivityLogs.AsNoTracking()
                    .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == reference, cancellationToken);

                if (previousLog is not null && int.TryParse(previousLog.RecordId, out var previousId))
                {
                    var existing = await context.CustomerInteractions
                        .AsNoTracking()
                        .Include(i => i.Customer)
                        .Include(i => i.AssignedToUser)
                        .SingleOrDefaultAsync(i => i.Id == previousId, cancellationToken);

                    if (existing is not null)
                    {
                        return Result.Success(MapToDto(existing));
                    }
                }

                var normalizedPhone = PhoneNormalizationHelper.NormalizePhoneNumber(dto.CallerPhone);
                var interactionNumber = $"TALEP-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid():N}"[..24].ToUpper();

                var initialEntries = new List<InteractionThreadEntry>();
                var initialNoteText = !string.IsNullOrWhiteSpace(dto.InitialThreadNote)
                    ? dto.InitialThreadNote.Trim()
                    : dto.DetailedNotes?.Trim();
                if (!string.IsNullOrWhiteSpace(initialNoteText))
                {
                    initialEntries.Add(new InteractionThreadEntry
                    {
                        Id = Guid.NewGuid(),
                        CreatedAtUtc = DateTime.UtcNow,
                        AuthorName = !string.IsNullOrWhiteSpace(_currentUser.Username) ? _currentUser.Username : "Sistem",
                        AuthorRole = !string.IsNullOrWhiteSpace(_currentUser.Role) ? _currentUser.Role : "Personel",
                        EntryType = ThreadEntryType.Note,
                        Content = initialNoteText
                    });
                }

                var initialChecklist = new List<InteractionChecklistItem>();
                if (dto.InitialChecklist != null && dto.InitialChecklist.Count > 0)
                {
                    foreach (var chk in dto.InitialChecklist.Where(x => !string.IsNullOrWhiteSpace(x)))
                    {
                        initialChecklist.Add(new InteractionChecklistItem
                        {
                            Id = Guid.NewGuid(),
                            Title = chk.Trim(),
                            IsCompleted = false
                        });
                    }
                }

                var interaction = new CustomerInteraction
                {
                    InteractionNumber = interactionNumber,
                    IdempotencyKey = dto.IdempotencyKey,
                    CustomerId = dto.CustomerId,
                    CustomerName = string.IsNullOrWhiteSpace(dto.CustomerName) ? dto.CallerName : dto.CustomerName.Trim(),
                    CallerName = dto.CallerName.Trim(),
                    CallerPhone = dto.CallerPhone.Trim(),
                    NormalizedPhone = normalizedPhone,
                    Channel = dto.Channel,
                    RequestType = dto.RequestType,
                    Subject = dto.Subject.Trim(),
                    Summary = dto.Summary.Trim(),
                    DetailedNotes = dto.DetailedNotes?.Trim(),
                    Priority = dto.Priority,
                    Status = dto.RequiresFollowUp ? InteractionStatus.Scheduled : InteractionStatus.New,
                    InteractionDate = DateTime.UtcNow,
                    CreatedByUserId = _currentUser.UserId.ToString() ?? string.Empty,
                    CreatedByUsername = _currentUser.Username,
                    AssignedToUserId = dto.AssignedToUserId,
                    AssignedToUsername = dto.AssignedToUsername,
                    RequiresFollowUp = dto.RequiresFollowUp,
                    FollowUpDate = dto.FollowUpDate.HasValue ? NormalizeToUtc(dto.FollowUpDate.Value) : null,
                    RequiresManagerAttention = dto.RequiresManagerAttention,
                    ManagerNotes = dto.ManagerNotes?.Trim(),
                    RelatedEntityType = dto.RelatedEntityType,
                    RelatedEntityId = dto.RelatedEntityId,
                    RelatedEntityNumber = dto.RelatedEntityNumber,
                    Direction = dto.Direction,
                    BallInCourt = dto.BallInCourt,
                    SnoozedUntilUtc = dto.SnoozedUntilUtc.HasValue ? NormalizeToUtc(dto.SnoozedUntilUtc.Value) : null,
                    ConvertedEntityType = dto.RelatedEntityType,
                    ConvertedEntityId = dto.RelatedEntityId,
                    ConvertedEntityNumber = dto.RelatedEntityNumber,
                    LinkedEntityType = dto.LinkedEntityType ?? dto.RelatedEntityType,
                    LinkedEntityId = dto.LinkedEntityId ?? dto.RelatedEntityId,
                    SlaDueAtUtc = ComputeDefaultSlaDueUtc(DateTime.UtcNow, dto.Priority),
                    EntriesJson = JsonSerializer.Serialize(initialEntries),
                    ChecklistJson = JsonSerializer.Serialize(initialChecklist),
                    CreatedDate = DateTime.UtcNow,
                    IsActive = true
                };

                context.CustomerInteractions.Add(interaction);
                await context.SaveChangesAsync(cancellationToken);

                // Initial history entry
                context.CustomerInteractionHistories.Add(new CustomerInteractionHistory
                {
                    CustomerInteractionId = interaction.Id,
                    PreviousStatus = InteractionStatus.New,
                    NewStatus = interaction.Status,
                    NewAssignedToUsername = dto.AssignedToUsername,
                    ChangedByUsername = _currentUser.Username,
                    ChangedAt = DateTime.UtcNow,
                    Reason = "Görüşme kaydı oluşturuldu."
                });

                // Customer Activity Timeline entry if customer exists
                if (dto.CustomerId.HasValue && dto.CustomerId > 0)
                {
                    context.CustomerActivities.Add(new CustomerActivity
                    {
                        CustomerId = dto.CustomerId,
                        Type = ActivityType.CallMade,
                        Description = $"Görüşme Kaydedildi ({interaction.Subject}): {interaction.Summary}",
                        RelatedId = interaction.Id,
                        RelatedType = AuditEntity,
                        CreatedBy = _currentUser.Username,
                        CreatedDate = DateTime.UtcNow
                    });
                }

                // Audit Log
                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = _currentUser.UserId,
                    Username = _currentUser.Username,
                    Action = "CustomerInteractionCreated",
                    ActionType = "Create",
                    EntityName = AuditEntity,
                    RecordId = interaction.Id.ToString(),
                    ReferenceId = reference,
                    Description = $"{interaction.InteractionNumber} numaralı görüşme kaydı oluşturuldu ({interaction.CallerName}).",
                    Timestamp = DateTime.UtcNow,
                    UserAgent = "WPF Client"
                });

                await context.SaveChangesAsync(cancellationToken);

                _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Created");
                _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);

                return Result.Success(MapToDto(interaction));
            }, cancellationToken: cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Eşzamanlı aynı IdempotencyKey yarışında unique index'i tetiklenirse mevcut kaydı döndür.
                await using var verifyContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
                var existing = await verifyContext.CustomerInteractions.AsNoTracking()
                    .FirstOrDefaultAsync(i => i.IdempotencyKey == dto.IdempotencyKey, cancellationToken);
                if (existing is not null)
                    return Result.Success(MapToDto(existing));
                throw;
            }
        }

        // @anchor: interaction-status-lifecycle
        public async Task<Result> UpdateStatusAsync(
            UpdateCustomerInteractionStatusDto dto,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return auth;

            if (dto.InteractionId <= 0)
                return Result.Failure("Geçersiz görüşme kimliği.");
            if (!Enum.IsDefined(typeof(InteractionStatus), dto.NewStatus))
                return Result.Failure("Geçersiz talep durumu.");

            var nowUtc = DateTime.UtcNow;
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await context.ExecuteInTransactionAsync(async transaction =>
            {
                var interaction = await context.CustomerInteractions
                    .SingleOrDefaultAsync(i => i.Id == dto.InteractionId, cancellationToken);

                if (interaction is null)
                    return Result.Failure($"Görüşme kaydı bulunamadı (ID: {dto.InteractionId}).");

                var oldStatus = interaction.Status;
                var oldAssigned = interaction.AssignedToUsername;
                var isClosing = dto.NewStatus == InteractionStatus.Completed || dto.NewStatus == InteractionStatus.Cancelled;
                var wasClosed = oldStatus == InteractionStatus.Completed || oldStatus == InteractionStatus.Cancelled;
                var reason = string.IsNullOrWhiteSpace(dto.Reason) ? "Durum güncellendi." : dto.Reason.Trim();

                interaction.Status = dto.NewStatus;
                if (dto.NewAssignedToUserId.HasValue)
                {
                    interaction.AssignedToUserId = dto.NewAssignedToUserId;
                    interaction.AssignedToUsername = dto.NewAssignedToUsername;
                }
                if (!string.IsNullOrWhiteSpace(dto.ResolutionNotes))
                {
                    interaction.ResolutionNotes = dto.ResolutionNotes.Trim();
                }

                if (isClosing)
                {
                    interaction.CompletedDate ??= nowUtc;
                    interaction.RequiresFollowUp = false;
                    interaction.SnoozedUntilUtc = null;
                }
                else if (wasClosed)
                {
                    interaction.CompletedDate = null;
                }

                interaction.ModifiedDate = nowUtc;

                context.CustomerInteractionHistories.Add(new CustomerInteractionHistory
                {
                    CustomerInteractionId = interaction.Id,
                    PreviousStatus = oldStatus,
                    NewStatus = dto.NewStatus,
                    PreviousAssignedToUsername = oldAssigned,
                    NewAssignedToUsername = interaction.AssignedToUsername,
                    ChangedByUsername = _currentUser.Username,
                    ChangedAt = nowUtc,
                    Reason = reason,
                    Notes = dto.ResolutionNotes
                });

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = _currentUser.UserId,
                    Username = _currentUser.Username ?? "Sistem",
                    Action = "UpdateStatus",
                    ActionType = "Update",
                    EntityName = AuditEntity,
                    RecordId = interaction.Id.ToString(),
                    ReferenceId = interaction.InteractionNumber,
                    Description = $"Talep #{interaction.InteractionNumber} durumu {oldStatus} -> {dto.NewStatus} olarak güncellendi. Gerekçe: {reason}",
                    Timestamp = nowUtc,
                    UserAgent = "Application"
                });

                await context.SaveChangesAsync(cancellationToken);
                _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "StatusChanged");
                _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);
                return Result.Success();
            }, cancellationToken: cancellationToken);
        }

        public async Task<Result> RescheduleAsync(
            int interactionId,
            DateTime newFollowUpDateUtc,
            string? notes = null,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return auth;

            if (interactionId <= 0)
                return Result.Failure("Geçersiz görüşme kimliği.");

            var targetUtc = NormalizeToUtc(newFollowUpDateUtc);
            var nowUtc = DateTime.UtcNow;
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await context.ExecuteInTransactionAsync(async transaction =>
            {
                var interaction = await context.CustomerInteractions
                    .SingleOrDefaultAsync(i => i.Id == interactionId, cancellationToken);

                if (interaction is null)
                    return Result.Failure($"Görüşme kaydı bulunamadı (ID: {interactionId}).");

                if (interaction.Status == InteractionStatus.Completed || interaction.Status == InteractionStatus.Cancelled)
                    return Result.Failure("Tamamlanmış veya iptal edilmiş talep yeniden planlanamaz. Önce durumu yeniden açın.");

                var oldStatus = interaction.Status;
                var oldFollowUp = interaction.FollowUpDate;
                interaction.RequiresFollowUp = true;
                interaction.FollowUpDate = targetUtc;
                interaction.SnoozedUntilUtc = null;
                interaction.Status = InteractionStatus.Scheduled;
                interaction.ModifiedDate = nowUtc;

                context.CustomerInteractionHistories.Add(new CustomerInteractionHistory
                {
                    CustomerInteractionId = interaction.Id,
                    PreviousStatus = oldStatus,
                    NewStatus = InteractionStatus.Scheduled,
                    PreviousAssignedToUsername = interaction.AssignedToUsername,
                    NewAssignedToUsername = interaction.AssignedToUsername,
                    ChangedByUsername = _currentUser.Username,
                    ChangedAt = nowUtc,
                    Reason = notes ?? $"Takip tarihi ertelendi: {targetUtc:dd.MM.yyyy HH:mm} (Önceki: {oldFollowUp:dd.MM.yyyy HH:mm})",
                    Notes = notes
                });

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = _currentUser.UserId,
                    Username = _currentUser.Username ?? "Sistem",
                    Action = "Reschedule",
                    ActionType = "Update",
                    EntityName = AuditEntity,
                    RecordId = interaction.Id.ToString(),
                    ReferenceId = interaction.InteractionNumber,
                    Description = $"Talep #{interaction.InteractionNumber} yeniden planlandı: {targetUtc:dd.MM.yyyy HH:mm}.",
                    Timestamp = nowUtc,
                    UserAgent = "Application"
                });

                await context.SaveChangesAsync(cancellationToken);
                _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Rescheduled");
                _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);
                return Result.Success();
            }, cancellationToken: cancellationToken);
        }

        public async Task<Result> AssignUserAsync(
            int interactionId,
            int userId,
            string username,
            CancellationToken cancellationToken = default)
        {
            return await UpdateStatusAsync(new UpdateCustomerInteractionStatusDto
            {
                InteractionId = interactionId,
                NewStatus = InteractionStatus.Assigned,
                NewAssignedToUserId = userId,
                NewAssignedToUsername = username,
                Reason = $"Sorumlu personel atandı: {username}"
            }, cancellationToken);
        }

        private static void ApplyConversionLink(CustomerInteraction interaction, string entityType, int entityId, string labelNo)
        {
            interaction.ConvertedEntityType = entityType;
            interaction.ConvertedEntityId = entityId;
            interaction.ConvertedEntityNumber = labelNo;
            interaction.RelatedEntityType = entityType;
            interaction.RelatedEntityId = entityId;
            interaction.RelatedEntityNumber = labelNo;
            interaction.LinkedEntityType = entityType;
            interaction.LinkedEntityId = entityId;
        }

        // @anchor: interaction-convert-quote-rbac-and-duplicate-lock
        public async Task<Result> ConvertToQuoteAsync(
            int interactionId,
            int quoteId,
            string quoteNumber,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ManageQuotes);
            if (auth.IsFailure) return auth;

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var interaction = await context.CustomerInteractions.FindAsync(new object[] { interactionId }, cancellationToken);
            if (interaction is null) return Result.Failure("Görüşme kaydı bulunamadı.");

            if (interaction.ConvertedEntityId.HasValue || interaction.RelatedEntityId.HasValue)
            {
                var existingType = interaction.ConvertedEntityType ?? interaction.RelatedEntityType ?? "Kayıt";
                var existingNo = interaction.ConvertedEntityNumber ?? interaction.RelatedEntityNumber ?? $"#{interaction.ConvertedEntityId ?? interaction.RelatedEntityId}";
                return Result.Failure($"Bu talep zaten dönüştürülmüş ({existingType}: {existingNo}). Mükerrer dönüşüm engellendi.");
            }

            var nowUtc = DateTime.UtcNow;
            var labelNo = string.IsNullOrWhiteSpace(quoteNumber) ? $"#{quoteId}" : quoteNumber.Trim();
            ApplyConversionLink(interaction, "Quote", quoteId, labelNo);
            interaction.Status = InteractionStatus.Completed;
            interaction.CompletedDate = nowUtc;
            interaction.RequiresFollowUp = false;
            interaction.SnoozedUntilUtc = null;
            interaction.ResolutionNotes = $"Standart/Proje teklifine dönüştürüldü ({labelNo}).";
            interaction.ModifiedDate = nowUtc;

            AppendConversionThreadEntry(interaction, nowUtc, $"ERP kaydına dönüştürüldü (Quote: {labelNo}).");

            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = _currentUser.UserId,
                Username = _currentUser.Username ?? "Sistem",
                Action = "ConvertToQuote",
                ActionType = "Update",
                EntityName = AuditEntity,
                RecordId = interaction.Id.ToString(),
                ReferenceId = labelNo,
                Description = $"Talep #{interaction.InteractionNumber} -> Quote ({labelNo}).",
                Timestamp = nowUtc,
                UserAgent = "Application"
            });

            await context.SaveChangesAsync(cancellationToken);
            _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Converted");
            _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);
            return Result.Success();
        }

        // @anchor: interaction-convert-job-rbac-and-duplicate-lock
        public async Task<Result> ConvertToServiceJobAsync(
            int interactionId,
            int serviceJobId,
            string jobNo,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ManageServiceJobs);
            if (auth.IsFailure) return auth;

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var interaction = await context.CustomerInteractions.FindAsync(new object[] { interactionId }, cancellationToken);
            if (interaction is null) return Result.Failure("Görüşme kaydı bulunamadı.");

            if (interaction.ConvertedEntityId.HasValue || interaction.RelatedEntityId.HasValue)
            {
                var existingType = interaction.ConvertedEntityType ?? interaction.RelatedEntityType ?? "Kayıt";
                var existingNo = interaction.ConvertedEntityNumber ?? interaction.RelatedEntityNumber ?? $"#{interaction.ConvertedEntityId ?? interaction.RelatedEntityId}";
                return Result.Failure($"Bu talep zaten dönüştürülmüş ({existingType}: {existingNo}). Mükerrer dönüşüm engellendi.");
            }

            var nowUtc = DateTime.UtcNow;
            var labelNo = string.IsNullOrWhiteSpace(jobNo) ? $"#{serviceJobId}" : jobNo.Trim();
            ApplyConversionLink(interaction, "ServiceJob", serviceJobId, labelNo);
            interaction.Status = InteractionStatus.Completed;
            interaction.CompletedDate = nowUtc;
            interaction.RequiresFollowUp = false;
            interaction.SnoozedUntilUtc = null;
            interaction.ResolutionNotes = $"Servis iş emrine dönüştürüldü ({labelNo}).";
            interaction.ModifiedDate = nowUtc;

            AppendConversionThreadEntry(interaction, nowUtc, $"ERP kaydına dönüştürüldü (ServiceJob: {labelNo}).");

            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = _currentUser.UserId,
                Username = _currentUser.Username ?? "Sistem",
                Action = "ConvertToServiceJob",
                ActionType = "Update",
                EntityName = AuditEntity,
                RecordId = interaction.Id.ToString(),
                ReferenceId = labelNo,
                Description = $"Talep #{interaction.InteractionNumber} -> ServiceJob ({labelNo}).",
                Timestamp = nowUtc,
                UserAgent = "Application"
            });

            await context.SaveChangesAsync(cancellationToken);
            _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Converted");
            _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);
            return Result.Success();
        }

        private void AppendConversionThreadEntry(CustomerInteraction interaction, DateTime nowUtc, string content)
        {
            var entries = SafeDeserializeList<InteractionThreadEntry>(interaction.EntriesJson);
            entries.Add(new InteractionThreadEntry
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = nowUtc,
                AuthorName = string.IsNullOrWhiteSpace(_currentUser.Username) ? "Sistem" : _currentUser.Username,
                AuthorRole = string.IsNullOrWhiteSpace(_currentUser.Role) ? "Personel" : _currentUser.Role,
                EntryType = ThreadEntryType.SystemConversion,
                Content = content
            });
            interaction.EntriesJson = JsonSerializer.Serialize(entries);
        }

        public async Task<Result> SaveDraftAsync(string draftJson, CancellationToken cancellationToken = default)
        {
            await _draftStore.SaveDraftAsync(_currentUser.UserId, draftJson, cancellationToken);
            return Result.Success();
        }

        public async Task<Result<string>> GetDraftAsync(CancellationToken cancellationToken = default)
        {
            var draft = await _draftStore.GetDraftAsync(_currentUser.UserId, cancellationToken);
            return Result.Success(draft);
        }

        public async Task<Result> ClearDraftAsync(CancellationToken cancellationToken = default)
        {
            await _draftStore.ClearDraftAsync(_currentUser.UserId, cancellationToken);
            return Result.Success();
        }

        /// <summary>
        /// G14 tuzağı: UI'dan gelen "Unspecified" tarihler yerel saat kabul edilir ve UTC'ye çevrilir.
        /// Aksi halde takip/erteleme tarihleri 3 saat kayar.
        /// </summary>
        private static DateTime NormalizeToUtc(DateTime value) => WorkingHoursHelper.NormalizeToUtc(value);

        /// <summary>
        /// Öncelik kademesine göre mesai saatlerine (Pzt-Cmt 09:00-18:00, Pazar ve sabit resmi tatiller hariç)
        /// düşen hedef SLA tarihini hesaplar. Örn. Cuma 17:00'de açılan Normal talep (24 mesai saati):
        /// Cuma 1s + Cumartesi 9s + Pazartesi 9s = 19s, kalan 5s Salı 14:00'e düşer.
        /// </summary>
        private static DateTime ComputeDefaultSlaDueUtc(DateTime nowUtc, InteractionPriority priority)
        {
            var hours = priority switch
            {
                InteractionPriority.Critical => 2,
                InteractionPriority.High => 4,
                InteractionPriority.Normal => 24,
                InteractionPriority.Low => 72,
                _ => 24
            };
            return WorkingHoursHelper.AddWorkingTime(nowUtc, TimeSpan.FromHours(hours));
        }

        public async Task<Result<CustomerInteractionDto>> AddThreadEntryAsync(
            int interactionId,
            AddThreadEntryDto dto,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return Result.Failure<CustomerInteractionDto>(auth.Error);

            if (interactionId <= 0)
                return Result.Failure<CustomerInteractionDto>("Geçersiz görüşme kimliği.");
            if (string.IsNullOrWhiteSpace(dto.Content))
                return Result.Failure<CustomerInteractionDto>("Kayıt içeriği boş olamaz.");

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await context.ExecuteInTransactionAsync(async transaction =>
            {
                var interaction = await context.CustomerInteractions
                    .FirstOrDefaultAsync(i => i.Id == interactionId, cancellationToken);
                if (interaction == null)
                    return Result.Failure<CustomerInteractionDto>("Görüşme kaydı bulunamadı.");

                var entries = SafeDeserializeList<InteractionThreadEntry>(interaction.EntriesJson);

                var entry = new InteractionThreadEntry
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = DateTime.UtcNow,
                    AuthorName = !string.IsNullOrWhiteSpace(_currentUser.Username) ? _currentUser.Username : "Sistem",
                    AuthorRole = !string.IsNullOrWhiteSpace(_currentUser.Role) ? _currentUser.Role : "Personel",
                    EntryType = dto.EntryType,
                    Content = dto.Content.Trim(),
                    CallOutcome = dto.CallOutcome?.Trim()
                };
                entries.Add(entry);
                interaction.EntriesJson = JsonSerializer.Serialize(entries);

                if (dto.UpdateBallInCourt.HasValue)
                {
                    interaction.BallInCourt = dto.UpdateBallInCourt.Value;
                }
                if (dto.UpdateSnoozedUntilUtc.HasValue)
                {
                    interaction.SnoozedUntilUtc = DateTime.SpecifyKind(dto.UpdateSnoozedUntilUtc.Value, DateTimeKind.Utc);
                }
                if (dto.UpdateAssignedToUserId.HasValue)
                {
                    interaction.AssignedToUserId = dto.UpdateAssignedToUserId.Value;
                    interaction.AssignedToUsername = dto.UpdateAssignedToUsername;
                }
                interaction.ModifiedDate = DateTime.UtcNow;

                // Add audit history
                context.CustomerInteractionHistories.Add(new CustomerInteractionHistory
                {
                    CustomerInteractionId = interaction.Id,
                    PreviousStatus = interaction.Status,
                    NewStatus = interaction.Status,
                    NewAssignedToUsername = interaction.AssignedToUsername,
                    ChangedByUsername = _currentUser.Username,
                    ChangedAt = DateTime.UtcNow,
                    Reason = $"Zaman çizelgesi öğesi eklendi: {dto.EntryType}"
                });

                await context.SaveChangesAsync(cancellationToken);

                _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Updated");
                _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);

                return Result.Success(MapToDto(interaction));
            });
        }

        public async Task<Result> ToggleChecklistItemAsync(
            int interactionId,
            Guid itemId,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return auth;

            if (interactionId <= 0) return Result.Failure("Geçersiz görüşme kimliği.");

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await context.ExecuteInTransactionAsync(async transaction =>
            {
                var interaction = await context.CustomerInteractions
                    .FirstOrDefaultAsync(i => i.Id == interactionId, cancellationToken);
                if (interaction == null)
                    return Result.Failure("Görüşme kaydı bulunamadı.");

                var checklist = SafeDeserializeList<InteractionChecklistItem>(interaction.ChecklistJson);

                var target = checklist.FirstOrDefault(x => x.Id == itemId);
                if (target == null)
                    return Result.Failure("Kontrol listesi maddesi bulunamadı.");

                target.IsCompleted = !target.IsCompleted;
                target.CompletedAtUtc = target.IsCompleted ? DateTime.UtcNow : null;
                target.CompletedBy = target.IsCompleted ? (_currentUser.Username ?? "Personel") : null;

                interaction.ChecklistJson = JsonSerializer.Serialize(checklist);
                interaction.ModifiedDate = DateTime.UtcNow;

                await context.SaveChangesAsync(cancellationToken);
                _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Updated");
                _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);

                return Result.Success();
            });
        }

        public async Task<Result> AddChecklistItemAsync(
            int interactionId,
            string title,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return auth;

            if (interactionId <= 0) return Result.Failure("Geçersiz görüşme kimliği.");
            if (string.IsNullOrWhiteSpace(title)) return Result.Failure("Madde başlığı boş olamaz.");

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await context.ExecuteInTransactionAsync(async transaction =>
            {
                var interaction = await context.CustomerInteractions
                    .FirstOrDefaultAsync(i => i.Id == interactionId, cancellationToken);
                if (interaction == null)
                    return Result.Failure("Görüşme kaydı bulunamadı.");

                var checklist = SafeDeserializeList<InteractionChecklistItem>(interaction.ChecklistJson);

                checklist.Add(new InteractionChecklistItem
                {
                    Id = Guid.NewGuid(),
                    Title = title.Trim(),
                    IsCompleted = false
                });

                interaction.ChecklistJson = JsonSerializer.Serialize(checklist);
                interaction.ModifiedDate = DateTime.UtcNow;

                await context.SaveChangesAsync(cancellationToken);
                _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Updated");
                _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);

                return Result.Success();
            });
        }

        public async Task<Result> DeleteChecklistItemAsync(
            int interactionId,
            Guid itemId,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return auth;

            if (interactionId <= 0) return Result.Failure("Geçersiz görüşme kimliği.");

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await context.ExecuteInTransactionAsync(async transaction =>
            {
                var interaction = await context.CustomerInteractions
                    .FirstOrDefaultAsync(i => i.Id == interactionId, cancellationToken);
                if (interaction == null)
                    return Result.Failure("Görüşme kaydı bulunamadı.");

                var checklist = SafeDeserializeList<InteractionChecklistItem>(interaction.ChecklistJson);

                int removed = checklist.RemoveAll(x => x.Id == itemId);
                if (removed == 0) return Result.Failure("Silinecek madde bulunamadı.");

                interaction.ChecklistJson = JsonSerializer.Serialize(checklist);
                interaction.ModifiedDate = DateTime.UtcNow;

                await context.SaveChangesAsync(cancellationToken);
                _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Updated");
                _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);

                return Result.Success();
            });
        }

        public async Task<Result> SnoozeInteractionAsync(
            int interactionId,
            DateTime untilUtc,
            string? reason = null,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return auth;

            if (interactionId <= 0) return Result.Failure("Geçersiz görüşme kimliği.");
            var utcTime = NormalizeToUtc(untilUtc);
            if (utcTime <= DateTime.UtcNow) return Result.Failure("Erteleme tarihi gelecekte bir zaman olmalıdır.");

            var nowUtc = DateTime.UtcNow;
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            return await context.ExecuteInTransactionAsync(async transaction =>
            {
                var interaction = await context.CustomerInteractions
                    .FirstOrDefaultAsync(i => i.Id == interactionId, cancellationToken);
                if (interaction == null)
                    return Result.Failure("Görüşme kaydı bulunamadı.");

                if (interaction.Status == InteractionStatus.Completed || interaction.Status == InteractionStatus.Cancelled)
                    return Result.Failure("Tamamlanmış veya iptal edilmiş talep ertelenemez. Önce durumu yeniden açın.");

                interaction.SnoozedUntilUtc = utcTime;
                interaction.FollowUpDate = utcTime;
                interaction.RequiresFollowUp = true;
                interaction.ModifiedDate = nowUtc;

                var entries = SafeDeserializeList<InteractionThreadEntry>(interaction.EntriesJson);

                entries.Add(new InteractionThreadEntry
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = nowUtc,
                    AuthorName = !string.IsNullOrWhiteSpace(_currentUser.Username) ? _currentUser.Username : "Sistem",
                    AuthorRole = !string.IsNullOrWhiteSpace(_currentUser.Role) ? _currentUser.Role : "Personel",
                    EntryType = ThreadEntryType.Snooze,
                    Content = string.IsNullOrWhiteSpace(reason)
                        ? $"Kayıt {utcTime:dd.MM.yyyy HH:mm} tarihine kadar ertelendi."
                        : $"Kayıt {utcTime:dd.MM.yyyy HH:mm} tarihine kadar ertelendi. Neden: {reason.Trim()}"
                });

                interaction.EntriesJson = JsonSerializer.Serialize(entries);

                context.CustomerInteractionHistories.Add(new CustomerInteractionHistory
                {
                    CustomerInteractionId = interaction.Id,
                    PreviousStatus = interaction.Status,
                    NewStatus = interaction.Status,
                    NewAssignedToUsername = interaction.AssignedToUsername,
                    ChangedByUsername = _currentUser.Username,
                    ChangedAt = nowUtc,
                    Reason = $"Erteleme: {utcTime:dd.MM.yyyy HH:mm}"
                });

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = _currentUser.UserId,
                    Username = _currentUser.Username ?? "Sistem",
                    Action = "Snooze",
                    ActionType = "Update",
                    EntityName = AuditEntity,
                    RecordId = interaction.Id.ToString(),
                    ReferenceId = interaction.InteractionNumber,
                    Description = $"Talep #{interaction.InteractionNumber} {utcTime:dd.MM.yyyy HH:mm} tarihine ertelendi.",
                    Timestamp = nowUtc,
                    UserAgent = "Application"
                });

                await context.SaveChangesAsync(cancellationToken);
                _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Snoozed");
                _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);

                return Result.Success();
            });
        }

        private static CustomerInteractionDto MapToDto(CustomerInteraction entity)
        {
            var threadEntries = SafeDeserializeList<InteractionThreadEntry>(entity.EntriesJson);
            var checklist = SafeDeserializeList<InteractionChecklistItem>(entity.ChecklistJson);

            return new CustomerInteractionDto
            {
                Id = entity.Id,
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
                Status = entity.Status,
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

        private static readonly HashSet<string> AllowedAttachmentExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".webp", ".pdf", ".docx", ".xlsx", ".txt"
        };

        // @anchor: interaction-attachment-add-sha256
        public async Task<Result<InteractionAttachmentDto>> AddAttachmentAsync(
            int interactionId,
            string sourceFilePath,
            string actorName,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return Result.Failure<InteractionAttachmentDto>(auth.Error);

            if (interactionId <= 0)
                return Result.Failure<InteractionAttachmentDto>("Geçerli bir talep kimliği gereklidir.");

            if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
                return Result.Failure<InteractionAttachmentDto>("Eklenecek dosya bulunamadı.");

            var ext = Path.GetExtension(sourceFilePath);
            if (string.IsNullOrWhiteSpace(ext) || !AllowedAttachmentExtensions.Contains(ext))
                return Result.Failure<InteractionAttachmentDto>("Desteklenmeyen dosya türü (.png, .jpg, .jpeg, .webp, .pdf, .docx, .xlsx, .txt).");

            var info = new FileInfo(sourceFilePath);
            if (info.Length <= 0 || info.Length > 15L * 1024L * 1024L)
                return Result.Failure<InteractionAttachmentDto>("Dosya boyutu 0 bayttan büyük ve en fazla 15 MB olmalıdır.");

            var bytes = await File.ReadAllBytesAsync(sourceFilePath, cancellationToken);
            var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var exists = await context.CustomerInteractions.AsNoTracking()
                .AnyAsync(i => i.Id == interactionId && i.IsActive, cancellationToken);
            if (!exists)
                return Result.Failure<InteractionAttachmentDto>("Talep kaydı bulunamadı.");

            var duplicate = await context.CustomerInteractionAttachments.AsNoTracking()
                .FirstOrDefaultAsync(a => a.InteractionId == interactionId && !a.IsDeleted && a.Sha256 == sha256, cancellationToken);
            if (duplicate is not null)
            {
                return Result.Success(new InteractionAttachmentDto(
                    duplicate.Id, duplicate.InteractionId, duplicate.FileName, duplicate.RelativePath,
                    duplicate.MimeType, duplicate.SizeBytes, duplicate.Sha256, duplicate.UploadedBy, duplicate.UploadedAtUtc));
            }

            var mediaRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "KamatekCRM");
            var targetDir = Path.Combine(mediaRoot, "Media", "Interactions", interactionId.ToString());
            Directory.CreateDirectory(targetDir);

            var originalName = Path.GetFileName(sourceFilePath);
            var safeName = string.Concat(originalName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            var storedFileName = $"{Guid.NewGuid():N}_{safeName}";
            var fullPath = Path.Combine(targetDir, storedFileName);
            await File.WriteAllBytesAsync(fullPath, bytes, cancellationToken);

            var nowUtc = DateTime.UtcNow;
            var safeActor = string.IsNullOrWhiteSpace(actorName) ? _currentUser.Username : actorName.Trim();
            var relPath = $"Media/Interactions/{interactionId}/{storedFileName}";

            var entity = new CustomerInteractionAttachment
            {
                InteractionId = interactionId,
                FileName = originalName,
                RelativePath = relPath,
                MimeType = ResolveMimeType(ext),
                SizeBytes = bytes.LongLength,
                Sha256 = sha256,
                UploadedBy = safeActor,
                UploadedAtUtc = nowUtc,
                IsDeleted = false
            };

            context.CustomerInteractionAttachments.Add(entity);
            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = _currentUser.UserId,
                Username = safeActor,
                Action = "AddAttachment",
                ActionType = "Create",
                EntityName = AuditEntity,
                RecordId = interactionId.ToString(),
                ReferenceId = originalName,
                Description = $"Talep #{interactionId} kaydına dosya eklendi: {originalName} ({bytes.LongLength} B).",
                Timestamp = nowUtc
            });

            await context.SaveChangesAsync(cancellationToken);
            _workstationNotifier?.NotifyChanged("Interactions", interactionId);

            return Result.Success(new InteractionAttachmentDto(
                entity.Id, entity.InteractionId, entity.FileName, entity.RelativePath,
                entity.MimeType, entity.SizeBytes, entity.Sha256, entity.UploadedBy, entity.UploadedAtUtc));
        }

        public async Task<Result> SoftDeleteAttachmentAsync(
            long attachmentId,
            string actorName,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return auth;

            if (attachmentId <= 0)
                return Result.Failure("Geçerli ek kimliği gereklidir.");

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var att = await context.CustomerInteractionAttachments
                .FirstOrDefaultAsync(a => a.Id == attachmentId && !a.IsDeleted, cancellationToken);
            if (att is null)
                return Result.Failure("Dosya eki bulunamadı.");

            var nowUtc = DateTime.UtcNow;
            var safeActor = string.IsNullOrWhiteSpace(actorName) ? _currentUser.Username : actorName.Trim();

            att.IsDeleted = true;
            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = _currentUser.UserId,
                Username = safeActor,
                Action = "RemoveAttachment",
                ActionType = "Update",
                EntityName = AuditEntity,
                RecordId = att.InteractionId.ToString(),
                ReferenceId = att.FileName,
                Description = $"Talep #{att.InteractionId} dosya eki pasife alındı: {att.FileName}.",
                Timestamp = nowUtc
            });

            await context.SaveChangesAsync(cancellationToken);
            _workstationNotifier?.NotifyChanged("Interactions", att.InteractionId);
            return Result.Success();
        }

        public async Task<Result<CustomerInteractionDto>> AddQuickInteractionLogAsync(
            int interactionId,
            string channel,
            string outcome,
            string text,
            string actorName,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return Result.Failure<CustomerInteractionDto>(auth.Error);

            var cleanText = string.IsNullOrWhiteSpace(text) ? $"{channel} — {outcome}" : text.Trim();
            var entryType = channel?.Trim().ToLowerInvariant() switch
            {
                "phone" or "telefon" => ThreadEntryType.CallAttempt,
                "whatsapp" or "email" or "e-posta" => ThreadEntryType.CustomerReply,
                _ => ThreadEntryType.Note
            };

            return await AddThreadEntryAsync(interactionId, new AddThreadEntryDto
            {
                EntryType = entryType,
                CallOutcome = string.IsNullOrWhiteSpace(outcome) ? null : $"{channel}: {outcome}",
                Content = cleanText
            }, cancellationToken);
        }

        // @anchor: interaction-convert-lead-to-customer
        public async Task<Result<LeadConversionResultDto>> ConvertLeadToCustomerAsync(
            int interactionId,
            string actorName,
            CancellationToken cancellationToken = default)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
            if (auth.IsFailure) return Result.Failure<LeadConversionResultDto>(auth.Error);

            if (interactionId <= 0)
                return Result.Failure<LeadConversionResultDto>("Geçerli talep kimliği gereklidir.");

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var interaction = await context.CustomerInteractions
                .FirstOrDefaultAsync(i => i.Id == interactionId && i.IsActive, cancellationToken);
            if (interaction is null)
                return Result.Failure<LeadConversionResultDto>("Talep kaydı bulunamadı.");

            if (interaction.CustomerId.HasValue && interaction.CustomerId.Value > 0)
            {
                var existing = await context.Customers.AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == interaction.CustomerId.Value, cancellationToken);
                if (existing is not null)
                    return Result.Success(new LeadConversionResultDto(existing.Id, existing.CustomerCode, existing.FullName, WasExistingCustomer: true));
            }

            var digits = new string((interaction.CallerPhone ?? string.Empty).Where(char.IsDigit).ToArray());
            var normalized = PhoneNormalizationHelper.NormalizePhoneNumber(interaction.CallerPhone);
            Customer? matched = null;
            if (digits.Length >= 10)
            {
                // @anchor: lead-conversion-exact-phone-match
                matched = await context.Customers
                    .FirstOrDefaultAsync(c => !c.IsDeleted && c.PhoneDigits == digits, cancellationToken);

                if (matched is null)
                {
                    var lastTen = digits[^10..];
                    var candidates = await context.Customers
                        .Where(c => !c.IsDeleted && c.PhoneDigits.EndsWith(lastTen))
                        .Take(2)
                        .ToListAsync(cancellationToken);
                    // Birden fazla aday varsa yanlış birleştirme yerine yeni kart açılır.
                    matched = candidates.Count == 1 ? candidates[0] : null;
                }
            }

            var nowUtc = DateTime.UtcNow;
            var safeActor = string.IsNullOrWhiteSpace(actorName) ? _currentUser.Username : actorName.Trim();
            bool wasExisting = matched is not null;

            if (matched is null)
            {
                var fullName = string.IsNullOrWhiteSpace(interaction.CallerName) ? "Yeni Müşteri" : interaction.CallerName.Trim();
                var codePrefix = $"MUS-{nowUtc:yyyyMMdd}-";
                var sequence = await context.Customers.CountAsync(c => c.CustomerCode.StartsWith(codePrefix), cancellationToken);
                string code;
                do
                {
                    sequence++;
                    code = $"{codePrefix}{sequence:0000}";
                }
                while (await context.Customers.AnyAsync(c => c.CustomerCode == code, cancellationToken));
                matched = new Customer
                {
                    Type = CustomerType.Individual,
                    CustomerCode = code,
                    FullName = fullName,
                    PhoneNumber = interaction.CallerPhone?.Trim() ?? string.Empty,
                    PhoneDigits = digits,
                    SearchText = $"{fullName} {digits} {code}".ToLowerInvariant(),
                    Notes = $"Talep #{interaction.InteractionNumber} üzerinden oluşturuldu.",
                    CreatedDate = nowUtc,
                    CreatedBy = safeActor,
                    IsDeleted = false
                };
                context.Customers.Add(matched);
                await context.SaveChangesAsync(cancellationToken);
            }

            interaction.CustomerId = matched.Id;
            interaction.CustomerName = matched.FullName;
            interaction.ModifiedDate = nowUtc;

            var entries = SafeDeserializeList<InteractionThreadEntry>(interaction.EntriesJson);
            entries.Add(new InteractionThreadEntry
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = nowUtc,
                AuthorName = safeActor,
                AuthorRole = _currentUser.Role,
                EntryType = ThreadEntryType.SystemConversion,
                Content = wasExisting
                    ? $"Mevcut müşteri kaydıyla eşleştirildi: {matched.FullName} ({matched.CustomerCode})."
                    : $"Aday (Lead) yeni müşteri kartına dönüştürüldü: {matched.FullName} ({matched.CustomerCode})."
            });
            interaction.EntriesJson = JsonSerializer.Serialize(entries, SafeJsonOptions);

            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = _currentUser.UserId,
                Username = safeActor,
                Action = "ConvertLeadToCustomer",
                ActionType = "Create",
                EntityName = AuditEntity,
                RecordId = interaction.Id.ToString(),
                ReferenceId = matched.CustomerCode,
                Description = $"Talep #{interaction.InteractionNumber} müşteri kartına bağlandı: {matched.FullName} (ID: {matched.Id}).",
                Timestamp = nowUtc
            });

            await context.SaveChangesAsync(cancellationToken);
            _workstationNotifier?.NotifyChanged("Customers", matched.Id);
            _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);
            _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "LeadConverted");

            return Result.Success(new LeadConversionResultDto(matched.Id, matched.CustomerCode, matched.FullName, wasExisting));
        }

        // @anchor: interaction-register-conversion-link
        public async Task<Result> RegisterConversionLinkAsync(
            int interactionId,
            string entityType,
            int entityId,
            string? entityNumber,
            string actorName,
            CancellationToken cancellationToken = default)
        {
            var requiredPerm = string.Equals(entityType, "Repair", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(entityType, "ServiceJob", StringComparison.OrdinalIgnoreCase)
                ? ApplicationPermission.ManageServiceJobs
                : ApplicationPermission.ManageQuotes;

            var auth = _authorization.Authorize(requiredPerm);
            if (auth.IsFailure) return auth;

            if (interactionId <= 0 || entityId <= 0 || string.IsNullOrWhiteSpace(entityType))
                return Result.Failure("Geçerli talep ve hedef kayıt bilgisi gereklidir.");

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var interaction = await context.CustomerInteractions
                .FirstOrDefaultAsync(i => i.Id == interactionId && i.IsActive, cancellationToken);
            if (interaction is null)
                return Result.Failure("Talep kaydı bulunamadı.");

            if (interaction.ConvertedEntityId.HasValue)
            {
                // @anchor: interaction-conversion-idempotent-lock
                // Aynı hedefe tekrar bağlama idempotent başarı sayılır; farklı hedef/kayda ikinci dönüşüm engellenir.
                if (string.Equals(interaction.ConvertedEntityType, entityType, StringComparison.OrdinalIgnoreCase) &&
                    interaction.ConvertedEntityId.Value == entityId)
                    return Result.Success();

                var existingType = interaction.ConvertedEntityType ?? interaction.RelatedEntityType ?? "Kayıt";
                var no = interaction.ConvertedEntityNumber ?? interaction.RelatedEntityNumber ?? $"#{interaction.ConvertedEntityId}";
                return Result.Failure($"Bu talep zaten '{existingType}' kaydına dönüştürülmüş ({no}). Mükerrer kayıt engellendi.");
            }

            var nowUtc = DateTime.UtcNow;
            var safeActor = string.IsNullOrWhiteSpace(actorName) ? _currentUser.Username : actorName.Trim();
            var labelNo = string.IsNullOrWhiteSpace(entityNumber) ? $"#{entityId}" : entityNumber.Trim();

            interaction.ConvertedEntityType = entityType.Trim();
            interaction.ConvertedEntityId = entityId;
            interaction.ConvertedEntityNumber = labelNo;
            interaction.RelatedEntityType = entityType.Trim();
            interaction.RelatedEntityId = entityId;
            interaction.RelatedEntityNumber = labelNo;
            interaction.LinkedEntityType = entityType.Trim();
            interaction.LinkedEntityId = entityId;
            interaction.Status = interaction.Status == InteractionStatus.Completed
                ? InteractionStatus.Completed
                : InteractionStatus.InProgress;
            interaction.RequiresFollowUp = false;
            interaction.SnoozedUntilUtc = null;
            interaction.ModifiedDate = nowUtc;

            var entries = SafeDeserializeList<InteractionThreadEntry>(interaction.EntriesJson);
            entries.Add(new InteractionThreadEntry
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = nowUtc,
                AuthorName = safeActor,
                AuthorRole = _currentUser.Role,
                EntryType = ThreadEntryType.SystemConversion,
                Content = $"ERP kaydına dönüştürüldü ({entityType}: {labelNo})."
            });
            interaction.EntriesJson = JsonSerializer.Serialize(entries, SafeJsonOptions);

            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = _currentUser.UserId,
                Username = safeActor,
                Action = "RegisterConversion",
                ActionType = "Update",
                EntityName = AuditEntity,
                RecordId = interaction.Id.ToString(),
                ReferenceId = labelNo,
                Description = $"Talep #{interaction.InteractionNumber} -> {entityType} ({labelNo}) bağlantısı kaydedildi.",
                Timestamp = nowUtc
            });

            context.CustomerInteractionHistories.Add(new CustomerInteractionHistory
            {
                CustomerInteractionId = interaction.Id,
                PreviousStatus = interaction.Status,
                NewStatus = interaction.Status,
                PreviousAssignedToUsername = interaction.AssignedToUsername,
                NewAssignedToUsername = interaction.AssignedToUsername,
                ChangedByUsername = _currentUser.Username,
                ChangedAt = nowUtc,
                Reason = $"ERP dönüşümü: {entityType} {labelNo}"
            });

            await context.SaveChangesAsync(cancellationToken);
            _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Converted");
            _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);
            return Result.Success();
        }

        private static string ResolveMimeType(string ext) => ext.ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".pdf" => "application/pdf",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".txt" => "text/plain",
            _ => "application/octet-stream"
        };
    }
}
