using System;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.Events;

public interface IDomainEvent
{
    DateTime OccurredAtUtc { get; }
}

public sealed record StockReceivedEvent(
    int PurchaseOrderId,
    int SupplierId,
    int ProductId,
    int ReceivedQuantity,
    int OrderedQuantity,
    string Actor,
    DateTime OccurredAtUtc) : IDomainEvent;

public sealed record QuoteRevisedEvent(
    int QuoteId,
    int? ServiceJobId,
    int NewRevisionNumber,
    decimal NewTotalAmount,
    string Reason,
    string Actor,
    DateTime OccurredAtUtc) : IDomainEvent;

public sealed record AppointmentRescheduledEvent(
    int ServiceJobId,
    int? TechnicianId,
    string? TechnicianName,
    DateTime? OldScheduledUtc,
    DateTime NewScheduledUtc,
    string Reason,
    string Actor,
    DateTime OccurredAtUtc) : IDomainEvent;

public sealed record WorkOrderHandoverEvent(
    int FromUserId,
    string FromUserName,
    int ToUserId,
    string ToUserName,
    int TransferredJobsCount,
    int TransferredInteractionsCount,
    int TransferredInstallationsCount,
    string Reason,
    string Actor,
    DateTime OccurredAtUtc) : IDomainEvent;

public sealed record DataScopeChangedEvent(
    IReadOnlyList<string> Scopes,
    int? EntityId,
    string Actor,
    DateTime OccurredAtUtc) : IDomainEvent;
