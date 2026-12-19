using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Repositories;
using KamatekCrm.ApplicationCore.Security;

namespace KamatekCrm.ApplicationCore.Services
{
    /// <summary>
    /// Kullanıcı yönetimi Application servisi.
    /// BCrypt şifre hashleme, RBAC izin yönetimi ve kullanıcı CRUD işlemlerini yönetir.
    /// </summary>
    public class UserAppService : IUserAppService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IApplicationAuthorizationService _authorizationService;
        private readonly ICurrentUserContext? _currentUserContext;

        public UserAppService(
            IUnitOfWork unitOfWork,
            IApplicationAuthorizationService authorizationService,
            ICurrentUserContext? currentUserContext = null)
        {
            _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
            _authorizationService = authorizationService;
            _currentUserContext = currentUserContext;
        }

        public async Task<Result<List<UserListItemDto>>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            var authorization = AuthorizeUserManagement<List<UserListItemDto>>();
            if (authorization is not null) return authorization;

            try
            {
                var users = await _unitOfWork.Repository<User>()
                    .GetAllAsync(cancellationToken);

                var dtos = users
                    .Select(u => u.ToListItemDto())
                    .ToList();

                return Result.Success(dtos);
            }
            catch (Exception ex)
            {
                return Result.Failure<List<UserListItemDto>>($"Kullanıcılar yüklenirken hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result<UserListItemDto>> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        {
            var authorization = AuthorizeUserManagement<UserListItemDto>();
            if (authorization is not null) return authorization;

            try
            {
                var user = await _unitOfWork.Repository<User>()
                    .GetByIdAsync(id, cancellationToken);

                if (user is null)
                    return Result.Failure<UserListItemDto>($"Kullanıcı bulunamadı (ID: {id})");

                return Result.Success(user.ToListItemDto());
            }
            catch (Exception ex)
            {
                return Result.Failure<UserListItemDto>($"Kullanıcı detayı yüklenirken hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result<int>> CreateAsync(UserCreateUpdateDto dto, CancellationToken cancellationToken = default)
        {
            var authorization = AuthorizeUserManagement<int>();
            if (authorization is not null) return authorization;

            try
            {
                // İş kuralı: Kullanıcı adı benzersiz olmalı
                var existingUsers = await _unitOfWork.Repository<User>()
                    .FindAsync(u => u.Username == dto.Username, cancellationToken);

                if (existingUsers.Any())
                    return Result.Failure<int>($"'{dto.Username}' kullanıcı adı zaten kullanımda.");

                // İş kuralı: Şifre zorunlu (yeni kullanıcı)
                if (string.IsNullOrWhiteSpace(dto.Password))
                    return Result.Failure<int>("Yeni kullanıcı için şifre zorunludur.");

                var passwordError = UserPasswordPolicy.Validate(dto.Password);
                if (passwordError is not null)
                    return Result.Failure<int>(passwordError);

                var entity = new User
                {
                    IsOnDuty = false,
                    TotalJobsCompleted = 0,
                    IsDeleted = false,
                    CreatedBy = "System"
                };
                dto.ApplyToEntity(entity);
                entity.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password);
                entity.MustChangePassword = true;
                entity.CreatedDate = DateTime.UtcNow;

                await _unitOfWork.Repository<User>().AddAsync(entity, cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                return Result.Success(entity.Id);
            }
            catch (Exception ex)
            {
                return Result.Failure<int>($"Kullanıcı oluşturulurken hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result> UpdateAsync(UserCreateUpdateDto dto, CancellationToken cancellationToken = default)
        {
            var authorization = _authorizationService.Authorize(ApplicationPermission.ManageUsers);
            if (authorization.IsFailure) return authorization;

            try
            {
                var entity = await _unitOfWork.Repository<User>()
                    .GetByIdAsync(dto.Id, cancellationToken);

                if (entity is null)
                    return Result.Failure($"Güncellenecek kullanıcı bulunamadı (ID: {dto.Id})");

                // İş kuralı: Kullanıcı adı değiştiyse benzersizliğini kontrol et
                if (entity.Username != dto.Username)
                {
                    var usernameConflict = await _unitOfWork.Repository<User>()
                        .FindAsync(u => u.Username == dto.Username && u.Id != dto.Id, cancellationToken);

                    if (usernameConflict.Any())
                        return Result.Failure($"'{dto.Username}' kullanıcı adı başka bir kullanıcı tarafından kullanılıyor.");
                }

                var wasActiveAdmin = entity.IsActive && string.Equals(entity.Role, "Admin", StringComparison.OrdinalIgnoreCase);
                var willBeActiveAdmin = dto.IsActive && string.Equals(dto.Role, "Admin", StringComparison.OrdinalIgnoreCase);

                if (_currentUserContext?.UserId is int actorId && actorId == entity.Id && wasActiveAdmin && !willBeActiveAdmin)
                    return Result.Failure("Kendi yönetici yetkinizi düşüremez veya kendi hesabınızı pasife alamazsınız.");

                if (wasActiveAdmin && !willBeActiveAdmin)
                {
                    var activeAdmins = await _unitOfWork.Repository<User>()
                        .FindAsync(u => !u.IsDeleted && u.IsActive && u.Id != entity.Id && u.Role.ToLower() == "admin", cancellationToken);
                    if (!activeAdmins.Any())
                        return Result.Failure("Sistemdeki son aktif yönetici (Admin) hesabı pasife alınamaz veya rolü düşürülemez.");
                }

                dto.ApplyToEntity(entity);

                // Şifre sadece doluysa güncelle (boş bırakılırsa mevcut hash korunur)
                if (!string.IsNullOrWhiteSpace(dto.Password))
                {
                    var passwordError = UserPasswordPolicy.Validate(dto.Password);
                    if (passwordError is not null)
                        return Result.Failure(passwordError);

                    entity.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password);
                    entity.MustChangePassword = true;
                    entity.SecurityStamp = Guid.NewGuid().ToString("N");
                    entity.FailedLoginCount = 0;
                    entity.LockoutEndUtc = null;
                }
                else if (!willBeActiveAdmin && wasActiveAdmin)
                {
                    entity.SecurityStamp = Guid.NewGuid().ToString("N");
                }

                entity.ModifiedDate = DateTime.UtcNow;
                _unitOfWork.Repository<User>().Update(entity);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                return Result.Success();
            }
            catch (Exception ex)
            {
                return Result.Failure($"Kullanıcı güncellenirken hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result> DeactivateAsync(int id, CancellationToken cancellationToken = default)
        {
            var authorization = _authorizationService.Authorize(ApplicationPermission.ManageUsers);
            if (authorization.IsFailure) return authorization;

            try
            {
                var entity = await _unitOfWork.Repository<User>()
                    .GetByIdAsync(id, cancellationToken);

                if (entity is null)
                    return Result.Failure($"Deaktive edilecek kullanıcı bulunamadı (ID: {id})");

                if (_currentUserContext?.UserId is int actorId && actorId == entity.Id)
                    return Result.Failure("Kendi hesabınızı pasife alamazsınız.");

                if (entity.IsActive && string.Equals(entity.Role, "Admin", StringComparison.OrdinalIgnoreCase))
                {
                    var otherActiveAdmins = await _unitOfWork.Repository<User>()
                        .FindAsync(u => !u.IsDeleted && u.IsActive && u.Id != entity.Id && u.Role.ToLower() == "admin", cancellationToken);
                    if (!otherActiveAdmins.Any())
                        return Result.Failure("Sistemdeki son aktif yönetici (Admin) hesabı pasife alınamaz.");
                }

                entity.IsActive = false;
                entity.SecurityStamp = Guid.NewGuid().ToString("N");
                entity.ModifiedDate = DateTime.UtcNow;

                _unitOfWork.Repository<User>().Update(entity);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                return Result.Success();
            }
            catch (Exception ex)
            {
                return Result.Failure($"Kullanıcı deaktive edilirken hata oluştu: {ex.Message}");
            }
        }

        private Result<T>? AuthorizeUserManagement<T>()
        {
            var authorization = _authorizationService.Authorize(ApplicationPermission.ManageUsers);
            return authorization.IsFailure ? Result.Failure<T>(authorization.Error) : null;
        }
    }
}
