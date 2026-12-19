using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;

namespace KamatekCrm.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class UsersController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IUserManagementReadService _readService;
        private readonly IUserManagementCommandService _commandService;
        private readonly IApplicationAuthorizationService _authorizationService;
        private readonly ICurrentUserContext _currentUser;

        public UsersController(
            AppDbContext context,
            IUserManagementReadService readService,
            IUserManagementCommandService commandService,
            IApplicationAuthorizationService authorizationService,
            ICurrentUserContext currentUser)
        {
            _context = context;
            _readService = readService;
            _commandService = commandService;
            _authorizationService = authorizationService;
            _currentUser = currentUser;
        }

        /// <summary>
        /// Sayfalı kullanıcı dizini (yalnızca Admin / ManageUsers yetkisi, pageSize <= 100).
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> GetUsers(
            [FromQuery] string? search,
            [FromQuery] string? role,
            [FromQuery] string? status,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 40,
            CancellationToken ct = default)
        {
            var auth = _authorizationService.Authorize(ApplicationPermission.ManageUsers);
            if (!auth.IsSuccess)
                return Forbid();

            var clampedSize = Math.Clamp(pageSize, 1, 100);
            var res = await _readService.GetUsersPagedAsync(search, role, status, page, clampedSize, ct);
            if (!res.IsSuccess)
                return BadRequest(new { Message = res.Error });

            return Ok(res.Value);
        }

        /// <summary>
        /// Dropdown ve iş atama ekranları için hassas veri içermeyen minimal teknisyen listesi.
        /// </summary>
        [HttpGet("technicians")]
        public async Task<IActionResult> GetTechnicians(CancellationToken ct = default)
        {
            var list = await _context.Users.AsNoTracking()
                .Where(u => !u.IsDeleted && u.IsActive && (u.IsTechnician || u.Role.ToLower() == "technician"))
                .OrderBy(u => u.Ad).ThenBy(u => u.Soyad)
                .Take(200)
                .Select(u => new
                {
                    u.Id,
                    FullName = (u.Ad + " " + u.Soyad).Trim(),
                    u.IsOnDuty
                })
                .ToListAsync(ct);

            return Ok(list);
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetUser(int id, CancellationToken ct = default)
        {
            var auth = _authorizationService.Authorize(ApplicationPermission.ManageUsers);
            if (!auth.IsSuccess)
                return Forbid();

            var res = await _readService.GetUserDetailAsync(id, ct);
            if (!res.IsSuccess || res.Value is null)
                return NotFound(new { Message = res.Error });

            return Ok(res.Value);
        }

        [HttpPost]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> CreateUser([FromBody] CreateUserRequest request, CancellationToken ct = default)
        {
            var cmd = new CreateUserCommandRequest(
                request.Username,
                request.Password,
                request.Ad,
                request.Soyad,
                request.Role,
                request.IsActive,
                MustChangePassword: true,
                request.IsTechnician,
                request.Phone,
                request.ServiceArea,
                request.ExpertiseAreas,
                request.VehiclePlate,
                request.MaxDiscountPercent,
                request.CanSellBelowCost,
                request.CanViewFinance,
                request.CanViewAnalytics,
                request.CanDeleteRecords,
                request.CanApprovePurchase,
                request.CanAccessSettings,
                _currentUser.Username);

            var res = await _commandService.CreateUserAsync(cmd, ct);
            if (!res.IsSuccess)
                return BadRequest(new { Message = res.Error });

            return CreatedAtAction(nameof(GetUser), new { id = res.Value }, new { Id = res.Value, request.Username });
        }

        [HttpPut("{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> UpdateUser(int id, [FromBody] UpdateUserRequest request, CancellationToken ct = default)
        {
            var existing = await _readService.GetUserDetailAsync(id, ct);
            if (!existing.IsSuccess || existing.Value is null)
                return NotFound(new { Message = existing.Error });

            var cur = existing.Value.Profile;
            var cmd = new UpdateUserProfileRequest(
                id,
                string.IsNullOrWhiteSpace(request.Ad) ? cur.Ad : request.Ad,
                string.IsNullOrWhiteSpace(request.Soyad) ? cur.Soyad : request.Soyad,
                string.IsNullOrWhiteSpace(request.Role) ? cur.Role : request.Role,
                request.IsActive ?? cur.IsActive,
                request.IsTechnician ?? cur.IsTechnician,
                request.Phone ?? cur.Phone,
                request.ServiceArea ?? existing.Value.ServiceArea,
                request.ExpertiseAreas ?? existing.Value.ExpertiseAreas,
                request.VehiclePlate ?? existing.Value.VehiclePlate,
                request.MaxDiscountPercent ?? cur.MaxDiscountPercent,
                request.CanSellBelowCost ?? cur.CanSellBelowCost,
                request.CanViewFinance ?? cur.CanViewFinance,
                request.CanViewAnalytics ?? cur.CanViewAnalytics,
                request.CanDeleteRecords ?? cur.CanDeleteRecords,
                request.CanApprovePurchase ?? cur.CanApprovePurchase,
                request.CanAccessSettings ?? cur.CanAccessSettings,
                _currentUser.UserId,
                _currentUser.Username);

            var res = await _commandService.UpdateUserProfileAsync(cmd, ct);
            if (!res.IsSuccess)
                return BadRequest(new { Message = res.Error });

            return NoContent();
        }

        [HttpDelete("{id}")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> DeactivateUser(int id, CancellationToken ct = default)
        {
            var res = await _commandService.SetUserActiveStatusAsync(id, false, _currentUser.UserId, _currentUser.Username, ct);
            if (!res.IsSuccess)
                return BadRequest(new { Message = res.Error });

            return NoContent();
        }

        [HttpPost("{id}/change-password")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> ChangePassword(int id, [FromBody] ChangePasswordRequest request, CancellationToken ct = default)
        {
            var res = await _commandService.ResetPasswordAsync(id, request.NewPassword, mustChangePassword: true, _currentUser.Username, ct: ct);
            if (!res.IsSuccess)
                return BadRequest(new { Message = res.Error });

            return Ok(new { Message = "Şifre başarıyla güncellendi." });
        }

        [HttpPost("{id}/force-logout")]
        [Authorize(Roles = "Admin")]
        public async Task<IActionResult> ForceLogout(int id, CancellationToken ct = default)
        {
            var res = await _commandService.ForceLogoutAllSessionsAsync(id, _currentUser.Username, ct);
            if (!res.IsSuccess)
                return BadRequest(new { Message = res.Error });

            return Ok(new { Message = "Kullanıcının tüm aktif oturumları sonlandırıldı." });
        }
    }

    public class CreateUserRequest
    {
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public string Role { get; set; } = "Viewer";
        public string Ad { get; set; } = string.Empty;
        public string Soyad { get; set; } = string.Empty;
        public bool IsActive { get; set; } = true;
        public bool IsTechnician { get; set; }
        public string? Phone { get; set; }
        public string? VehiclePlate { get; set; }
        public string? ServiceArea { get; set; }
        public string? ExpertiseAreas { get; set; }
        public decimal? MaxDiscountPercent { get; set; }
        public bool CanSellBelowCost { get; set; }
        public bool CanViewFinance { get; set; }
        public bool CanViewAnalytics { get; set; }
        public bool CanDeleteRecords { get; set; }
        public bool CanApprovePurchase { get; set; }
        public bool CanAccessSettings { get; set; }
    }

    public class UpdateUserRequest
    {
        public string? Ad { get; set; }
        public string? Soyad { get; set; }
        public string? Phone { get; set; }
        public string? Role { get; set; }
        public string? ServiceArea { get; set; }
        public string? ExpertiseAreas { get; set; }
        public string? VehiclePlate { get; set; }
        public bool? IsActive { get; set; }
        public bool? IsTechnician { get; set; }
        public decimal? MaxDiscountPercent { get; set; }
        public bool? CanSellBelowCost { get; set; }
        public bool? CanViewFinance { get; set; }
        public bool? CanViewAnalytics { get; set; }
        public bool? CanDeleteRecords { get; set; }
        public bool? CanApprovePurchase { get; set; }
        public bool? CanAccessSettings { get; set; }
    }

    public class ChangePasswordRequest
    {
        public string NewPassword { get; set; } = string.Empty;
    }
}
