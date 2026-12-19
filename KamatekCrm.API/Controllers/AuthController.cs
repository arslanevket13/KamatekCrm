using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.DTOs;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AuthController : ControllerBase
    {
        private const int MaxFailedAccessAttempts = 5;
        private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);

        private readonly AppDbContext _context;
        private readonly IConfiguration _configuration;
        private readonly ILogger<AuthController> _logger;
        private readonly IUserManagementCommandService _userCommandService;

        public AuthController(
            AppDbContext context,
            IConfiguration configuration,
            ILogger<AuthController> logger,
            IUserManagementCommandService userCommandService)
        {
            _context = context;
            _configuration = configuration;
            _logger = logger;
            _userCommandService = userCommandService;
        }

        /// <summary>
        /// Kullanıcı girişi - DB lockout, PBKDF2->BCrypt rehash, MustChangePassword kontrolü ve oturum kayıtlı JWT üretir.
        /// </summary>
        [HttpPost("login")]
        [AllowAnonymous]
        public async Task<ActionResult<ApiResponse<LoginResponseDto>>> Login([FromBody] LoginRequestDto request)
        {
            try
            {
                if (!ModelState.IsValid || string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
                {
                    return BadRequest(ApiResponse<LoginResponseDto>.Fail("Geçersiz istek. Kullanıcı adı ve şifre gereklidir."));
                }

                var normalizedUsername = request.Username.Trim().ToLowerInvariant();
                var nowUtc = DateTime.UtcNow;

                var user = await _context.Users
                    .FirstOrDefaultAsync(u => !u.IsDeleted && u.Username.ToLower() == normalizedUsername);

                if (user is null)
                {
                    _logger.LogWarning("API Login başarısız: Kullanıcı bulunamadı - {Username}", request.Username);
                    return Unauthorized(ApiResponse<LoginResponseDto>.Fail("Kullanıcı adı veya şifre hatalı."));
                }

                if (!user.IsActive)
                {
                    return StatusCode(StatusCodes.Status403Forbidden, ApiResponse<LoginResponseDto>.Fail("Hesabınız pasif duruma alınmıştır."));
                }

                // 1. DB Kalıcı Brute-Force Lockout Kontrolü (WPF ile birebir)
                if (user.LockoutEndUtc.HasValue)
                {
                    if (nowUtc < user.LockoutEndUtc.Value)
                    {
                        var remainingMinutes = Math.Max(1, (int)Math.Ceiling((user.LockoutEndUtc.Value - nowUtc).TotalMinutes));
                        _logger.LogWarning("API kilitli hesap giriş denemesi: {Username} (Kalan: {Min} dk)", user.Username, remainingMinutes);
                        return StatusCode(StatusCodes.Status429TooManyRequests,
                            ApiResponse<LoginResponseDto>.Fail($"Çok sayıda başarısız giriş denemesi nedeniyle hesabınız geçici olarak kilitlendi. Lütfen {remainingMinutes} dakika sonra tekrar deneyiniz."));
                    }

                    user.FailedLoginCount = 0;
                    user.LockoutEndUtc = null;
                }

                // 2. Parola Doğrulama (BCrypt + şeffaf PBKDF2 geçişi)
                var (isValid, needsRehash) = VerifyPassword(request.Password, user.PasswordHash);
                if (!isValid)
                {
                    user.FailedLoginCount++;
                    if (user.FailedLoginCount >= MaxFailedAccessAttempts)
                    {
                        user.LockoutEndUtc = nowUtc.Add(LockoutDuration);
                        await _context.SaveChangesAsync();
                        _logger.LogWarning("API hesap 5 başarısız deneme ile kilitlendi: {Username}", user.Username);
                        return StatusCode(StatusCodes.Status429TooManyRequests,
                            ApiResponse<LoginResponseDto>.Fail("Çok sayıda başarısız giriş denemesi nedeniyle hesabınız 15 dakika boyunca geçici olarak kilitlendi."));
                    }

                    await _context.SaveChangesAsync();
                    _logger.LogWarning("API hatalı şifre: {Username} ({Attempts}/{Max})", user.Username, user.FailedLoginCount, MaxFailedAccessAttempts);
                    return Unauthorized(ApiResponse<LoginResponseDto>.Fail("Kullanıcı adı veya şifre hatalı."));
                }

                // 3. Başarılı doğrulama - Lockout sıfırla, SecurityStamp ve BCrypt rehash uygula
                user.FailedLoginCount = 0;
                user.LockoutEndUtc = null;
                if (string.IsNullOrWhiteSpace(user.SecurityStamp))
                {
                    user.SecurityStamp = Guid.NewGuid().ToString("N");
                }
                if (needsRehash)
                {
                    user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password);
                    _logger.LogInformation("API kullanıcı parolası şeffaf olarak BCrypt formatına yükseltildi: {Username}", user.Username);
                }

                // 4. MustChangePassword zorunluluğu (tam erişim token'ı verilmez)
                if (user.MustChangePassword)
                {
                    await _context.SaveChangesAsync();
                    var mustChangeDto = new LoginResponseDto
                    {
                        Success = false,
                        MustChangePassword = true,
                        Username = user.Username,
                        FullName = user.AdSoyad,
                        Role = user.Role,
                        UserId = user.Id,
                        Message = "İlk girişte geçici parolanızı değiştirmeniz gerekmektedir."
                    };
                    return StatusCode(StatusCodes.Status403Forbidden,
                        new ApiResponse<LoginResponseDto> { Success = false, Message = mustChangeDto.Message, Data = mustChangeDto });
                }

                user.LastLoginDate = nowUtc;
                await _context.SaveChangesAsync();

                // 5. UserSession kaydı + sstamp/sid claim'li JWT üretimi
                var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
                var userAgent = Request.Headers.UserAgent.ToString();
                if (userAgent.Length > 120) userAgent = userAgent[..120];
                var tokenHash = Convert.ToHexString(SHA256.HashData(Guid.NewGuid().ToByteArray())).ToLowerInvariant();

                var sessionResult = await _userCommandService.RecordSessionLoginAsync(
                    user.Id, "API", string.IsNullOrWhiteSpace(userAgent) ? "API Client" : userAgent, ipAddress, tokenHash);
                long? sessionId = sessionResult.IsSuccess ? sessionResult.Value : null;

                var token = GenerateJwtToken(user, sessionId);

                _logger.LogInformation("API Login başarılı: {Username} (UserId: {UserId}, SessionId: {SessionId})", user.Username, user.Id, sessionId);

                var responseDto = new LoginResponseDto
                {
                    Success = true,
                    MustChangePassword = false,
                    Token = token,
                    Username = user.Username,
                    FullName = user.AdSoyad,
                    Role = user.Role,
                    UserId = user.Id,
                    Message = "Giriş başarılı."
                };

                return Ok(ApiResponse<LoginResponseDto>.Ok(responseDto, "Giriş başarılı."));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Login işlemi sırasında hata oluştu: {Username}", request.Username);
                return StatusCode(500, ApiResponse<LoginResponseDto>.Fail("Sunucu hatası oluştu."));
            }
        }

        /// <summary>
        /// Aktif API oturumunu sonlandırır (UserSession.RevokedAtUtc).
        /// </summary>
        [HttpPost("logout")]
        [Authorize]
        public async Task<IActionResult> Logout()
        {
            var rawSessionId = User.FindFirstValue("sid");
            var actor = User.Identity?.Name ?? "API";

            if (long.TryParse(rawSessionId, out var sessionId) && sessionId > 0)
            {
                await _userCommandService.RevokeSessionAsync(sessionId, actor);
            }

            return Ok(new { Message = "Oturum güvenli şekilde sonlandırıldı." });
        }

        private string GenerateJwtToken(User user, long? sessionId)
        {
            var jwtKey = _configuration["Jwt:Key"]!;
            var jwtIssuer = _configuration["Jwt:Issuer"] ?? "KamatekCRM";
            var jwtAudience = _configuration["Jwt:Audience"] ?? "KamatekCRM-Users";
            var expireDays = _configuration.GetValue<int>("Jwt:ExpireDays", 7);

            var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
            var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

            var claims = new List<Claim>
            {
                new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
                new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
                new(ClaimTypes.Name, user.Username),
                new(ClaimTypes.Role, user.Role),
                new("FullName", user.AdSoyad),
                new("sstamp", user.SecurityStamp ?? string.Empty)
            };

            if (sessionId.HasValue && sessionId.Value > 0)
            {
                claims.Add(new Claim("sid", sessionId.Value.ToString()));
            }

            var token = new JwtSecurityToken(
                issuer: jwtIssuer,
                audience: jwtAudience,
                claims: claims,
                expires: DateTime.UtcNow.AddDays(expireDays),
                signingCredentials: credentials);

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        private static (bool IsValid, bool NeedsRehash) VerifyPassword(string password, string? storedHash)
        {
            if (string.IsNullOrWhiteSpace(storedHash))
                return (false, false);

            if (storedHash.StartsWith("$2a$", StringComparison.Ordinal) ||
                storedHash.StartsWith("$2b$", StringComparison.Ordinal) ||
                storedHash.StartsWith("$2y$", StringComparison.Ordinal))
            {
                try
                {
                    return (BCrypt.Net.BCrypt.Verify(password, storedHash), false);
                }
                catch
                {
                    return (false, false);
                }
            }

            try
            {
                var hashBytes = Convert.FromBase64String(storedHash);
                if (hashBytes.Length != 48)
                    return (false, false);

                var salt = new byte[16];
                Array.Copy(hashBytes, 0, salt, 0, 16);
                using var pbkdf2 = new Rfc2898DeriveBytes(password, salt, 100000, HashAlgorithmName.SHA256);
                var computed = pbkdf2.GetBytes(32);
                var matches = CryptographicOperations.FixedTimeEquals(computed, hashBytes.AsSpan(16, 32));
                return (matches, matches);
            }
            catch
            {
                return (false, false);
            }
        }
    }
}
