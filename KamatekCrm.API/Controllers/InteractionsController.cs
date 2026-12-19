using System;
using System.ComponentModel.DataAnnotations;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Shared.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KamatekCrm.API.Controllers;

[ApiController]
[Route("api/interactions")]
[Authorize]
public sealed class InteractionsController : ControllerBase
{
    private readonly ICustomerInteractionReadService _readService;
    private readonly ICustomerInteractionCommandService _commandService;
    private readonly IApplicationAuthorizationService _authorization;
    private readonly ICurrentUserContext _currentUser;

    public InteractionsController(
        ICustomerInteractionReadService readService,
        ICustomerInteractionCommandService commandService,
        IApplicationAuthorizationService authorization,
        ICurrentUserContext currentUser)
    {
        _readService = readService;
        _commandService = commandService;
        _authorization = authorization;
        _currentUser = currentUser;
    }

    [HttpGet]
    public async Task<IActionResult> GetQueue(
        [FromQuery] string? queueFilter = "Open",
        [FromQuery] string? search = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 40,
        CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var res = await _readService.GetSmartPriorityQueueAsync(queueFilter, search, _currentUser.UserId, safePage, safeSize, ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });

        return Ok(res.Value);
    }

    [HttpGet("pulse")]
    public async Task<IActionResult> GetPulse([FromQuery] int top = 8, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        var res = await _readService.GetInteractionPulseForAgendaAsync(_currentUser.UserId, Math.Clamp(top, 1, 20), ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });

        return Ok(res.Value);
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        var detailRes = await _readService.GetByIdAsync(id, ct);
        if (!detailRes.IsSuccess || detailRes.Value is null)
            return NotFound(new { Message = detailRes.Error });

        var attRes = await _readService.GetAttachmentsAsync(id, ct);
        return Ok(new
        {
            Interaction = detailRes.Value,
            Attachments = attRes.IsSuccess ? attRes.Value : Array.Empty<InteractionAttachmentDto>()
        });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateInteractionApiDto request, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var dto = new CreateCustomerInteractionDto
        {
            IdempotencyKey = request.IdempotencyKey == Guid.Empty ? Guid.NewGuid() : request.IdempotencyKey,
            CustomerId = request.CustomerId,
            CustomerName = string.IsNullOrWhiteSpace(request.CustomerName) ? request.CallerName.Trim() : request.CustomerName.Trim(),
            CallerName = request.CallerName.Trim(),
            CallerPhone = request.CallerPhone.Trim(),
            Channel = request.Channel,
            RequestType = request.RequestType,
            Priority = request.Priority,
            Subject = request.Subject.Trim(),
            Summary = string.IsNullOrWhiteSpace(request.Summary) ? request.Subject.Trim() : request.Summary.Trim(),
            DetailedNotes = request.DetailedNotes?.Trim(),
            RequiresFollowUp = request.FollowUpDateUtc.HasValue,
            FollowUpDate = request.FollowUpDateUtc,
            Direction = InteractionDirection.InboundRequest,
            BallInCourt = BallInCourtStatus.Us
        };

        var res = await _commandService.CreateAsync(dto, ct);
        if (!res.IsSuccess || res.Value is null)
            return BadRequest(new { Message = res.Error });

        return CreatedAtAction(nameof(GetById), new { id = res.Value.Id }, res.Value);
    }

    [HttpPost("{id:int}/entries")]
    public async Task<IActionResult> AddEntry(int id, [FromBody] AddInteractionEntryApiDto request, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var res = await _commandService.AddQuickInteractionLogAsync(
            id,
            request.Channel,
            request.Outcome,
            request.Content,
            _currentUser.Username,
            ct);

        if (!res.IsSuccess)
            return BadRequest(new { Message = res.Error });

        return Ok(res.Value);
    }

    [HttpPatch("{id:int}/stage")]
    public async Task<IActionResult> UpdateStage(int id, [FromBody] UpdateInteractionStageApiDto request, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        var res = await _commandService.UpdateStatusAsync(new UpdateCustomerInteractionStatusDto
        {
            InteractionId = id,
            NewStatus = request.NewStatus,
            Reason = request.Reason,
            ResolutionNotes = request.ResolutionNotes
        }, ct);

        if (!res.IsSuccess)
            return BadRequest(new { Message = res.Error });

        return NoContent();
    }

    // @anchor: api-interaction-lifecycle-endpoints
    [HttpGet("{id:int}/attachments")]
    public async Task<IActionResult> GetAttachments(int id, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        var res = await _readService.GetAttachmentsAsync(id, ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });
        return Ok(res.Value);
    }

    [HttpDelete("{id:int}/attachments/{attachmentId:long}")]
    public async Task<IActionResult> RemoveAttachment(int id, long attachmentId, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        var res = await _commandService.SoftDeleteAttachmentAsync(attachmentId, _currentUser.Username, ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });
        return NoContent();
    }

    [HttpPatch("{id:int}/assign")]
    public async Task<IActionResult> Assign(int id, [FromBody] AssignInteractionApiDto request, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var res = await _commandService.AssignUserAsync(id, request.UserId, request.Username.Trim(), ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });
        return NoContent();
    }

    [HttpPatch("{id:int}/reschedule")]
    public async Task<IActionResult> Reschedule(int id, [FromBody] RescheduleInteractionApiDto request, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var res = await _commandService.RescheduleAsync(id, request.FollowUpDateUtc, request.Notes, ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });
        return NoContent();
    }

    [HttpPost("{id:int}/snooze")]
    public async Task<IActionResult> Snooze(int id, [FromBody] SnoozeInteractionApiDto request, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var res = await _commandService.SnoozeInteractionAsync(id, request.UntilUtc, request.Reason, ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });
        return NoContent();
    }

    [HttpPost("{id:int}/checklist")]
    public async Task<IActionResult> AddChecklistItem(int id, [FromBody] AddChecklistItemApiDto request, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var res = await _commandService.AddChecklistItemAsync(id, request.Title, ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });
        return NoContent();
    }

    [HttpPatch("{id:int}/checklist/{itemId:guid}/toggle")]
    public async Task<IActionResult> ToggleChecklistItem(int id, Guid itemId, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        var res = await _commandService.ToggleChecklistItemAsync(id, itemId, ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });
        return NoContent();
    }

    [HttpDelete("{id:int}/checklist/{itemId:guid}")]
    public async Task<IActionResult> DeleteChecklistItem(int id, Guid itemId, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        var res = await _commandService.DeleteChecklistItemAsync(id, itemId, ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });
        return NoContent();
    }

    [HttpPost("{id:int}/convert/lead")]
    public async Task<IActionResult> ConvertLeadToCustomer(int id, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();

        var res = await _commandService.ConvertLeadToCustomerAsync(id, _currentUser.Username, ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });
        return Ok(res.Value);
    }

    [HttpPost("{id:int}/convert/link")]
    public async Task<IActionResult> RegisterConversionLink(int id, [FromBody] RegisterConversionLinkApiDto request, CancellationToken ct = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
        if (!auth.IsSuccess) return Forbid();
        if (!ModelState.IsValid) return BadRequest(ModelState);

        var res = await _commandService.RegisterConversionLinkAsync(
            id, request.EntityType, request.EntityId, request.EntityNumber, _currentUser.Username, ct);
        if (!res.IsSuccess) return BadRequest(new { Message = res.Error });
        return NoContent();
    }
}

public sealed class AssignInteractionApiDto
{
    [Range(1, int.MaxValue)] public int UserId { get; set; }
    [Required, MaxLength(150)] public string Username { get; set; } = string.Empty;
}

public sealed class RescheduleInteractionApiDto
{
    public DateTime FollowUpDateUtc { get; set; }
    [MaxLength(500)] public string? Notes { get; set; }
}

public sealed class SnoozeInteractionApiDto
{
    public DateTime UntilUtc { get; set; }
    [MaxLength(500)] public string? Reason { get; set; }
}

public sealed class AddChecklistItemApiDto
{
    [Required, MaxLength(250)] public string Title { get; set; } = string.Empty;
}

public sealed class RegisterConversionLinkApiDto
{
    [Required, MaxLength(48)] public string EntityType { get; set; } = string.Empty;
    [Range(1, int.MaxValue)] public int EntityId { get; set; }
    [MaxLength(80)] public string? EntityNumber { get; set; }
}

public sealed class CreateInteractionApiDto
{
    public Guid IdempotencyKey { get; set; }
    public int? CustomerId { get; set; }
    [MaxLength(200)] public string? CustomerName { get; set; }
    [Required, MaxLength(150)] public string CallerName { get; set; } = string.Empty;
    [Required, MaxLength(30)] public string CallerPhone { get; set; } = string.Empty;
    public InteractionChannel Channel { get; set; } = InteractionChannel.Phone;
    public InteractionRequestType RequestType { get; set; } = InteractionRequestType.PriceQuote;
    public InteractionPriority Priority { get; set; } = InteractionPriority.Normal;
    [Required, MaxLength(250)] public string Subject { get; set; } = string.Empty;
    [MaxLength(1000)] public string? Summary { get; set; }
    [MaxLength(4000)] public string? DetailedNotes { get; set; }
    public DateTime? FollowUpDateUtc { get; set; }
}

public sealed class AddInteractionEntryApiDto
{
    [MaxLength(32)] public string Channel { get; set; } = "Phone";
    [MaxLength(64)] public string Outcome { get; set; } = "Info";
    [Required, MaxLength(2000)] public string Content { get; set; } = string.Empty;
}

public sealed class UpdateInteractionStageApiDto
{
    public InteractionStatus NewStatus { get; set; } = InteractionStatus.InProgress;
    [MaxLength(500)] public string? Reason { get; set; }
    [MaxLength(2000)] public string? ResolutionNotes { get; set; }
}
