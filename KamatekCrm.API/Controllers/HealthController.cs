using System.Diagnostics;
using System.Reflection;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.API.Controllers
{
    /// <summary>
    /// Salt-okunur sistem sağlığı uç noktası (P2-2A / AY3).
    /// Bağlantı dizesi veya gizli bilgi ASLA döndürmez.
    /// </summary>
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class HealthController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IApplicationAuthorizationService _authorization;

        public HealthController(AppDbContext context, IApplicationAuthorizationService authorization)
        {
            _context = context;
            _authorization = authorization;
        }

        [HttpGet]
        public async Task<IActionResult> GetHealth(CancellationToken ct)
        {
            var auth = _authorization.Authorize(ApplicationPermission.AccessSettings);
            if (auth.IsFailure)
                return StatusCode(403, ApiResponse<object>.Fail(auth.Error));

            var sw = Stopwatch.StartNew();
            bool dbReachable;
            try
            {
                dbReachable = await _context.Database.CanConnectAsync(ct);
            }
            catch
            {
                dbReachable = false;
            }
            sw.Stop();

            var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0";

            return Ok(ApiResponse<object>.Ok(new
            {
                DbReachable = dbReachable,
                DatabasePingMs = sw.ElapsedMilliseconds,
                AppVersion = version,
                ServerUtc = DateTime.UtcNow
            }));
        }
    }
}
