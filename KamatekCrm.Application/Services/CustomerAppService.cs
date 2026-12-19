using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Customers;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Repositories;

namespace KamatekCrm.ApplicationCore.Services
{
    /// <summary>
    /// Müşteri iş süreçlerinin somut Application servisi.
    /// IUnitOfWork ve IRepository üzerinden veri erişimi sağlar;
    /// doğrudan DbContext veya EF Core tiplerine erişmez.
    /// </summary>
    public class CustomerAppService : ICustomerAppService
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly ICustomerCodeGenerator? _codeGenerator;

        public CustomerAppService(IUnitOfWork unitOfWork, ICustomerCodeGenerator? codeGenerator = null)
        {
            _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
            _codeGenerator = codeGenerator;
        }

        public async Task<Result<List<CustomerListItemDto>>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                var customers = await _unitOfWork.Repository<Customer>()
                    .GetAllAsync(cancellationToken);

                var dtos = customers
                    .Where(c => !c.IsDeleted)
                    .Select(c => c.ToListItemDto())
                    .ToList();

                return Result.Success(dtos);
            }
            catch (Exception ex)
            {
                return Result.Failure<List<CustomerListItemDto>>($"Müşteriler yüklenirken hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result<CustomerDetailDto>> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        {
            try
            {
                var customer = await _unitOfWork.Repository<Customer>()
                    .GetByIdAsync(id, cancellationToken);

                if (customer is null || customer.IsDeleted)
                    return Result.Failure<CustomerDetailDto>($"Müşteri bulunamadı (ID: {id})");

                var detail = customer.ToDetailDto();
                detail.RowVersion = await _unitOfWork.GetCustomerRowVersionAsync(id, cancellationToken);
                return Result.Success(detail);
            }
            catch (Exception ex)
            {
                return Result.Failure<CustomerDetailDto>($"Müşteri detayı yüklenirken hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result<List<CustomerListItemDto>>> SearchAsync(string searchTerm, CancellationToken cancellationToken = default)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(searchTerm))
                    return await GetAllAsync(cancellationToken);

                var term = searchTerm.Trim().ToLowerInvariant();

                var customers = await _unitOfWork.Repository<Customer>()
                    .FindAsync(c =>
                        !c.IsDeleted &&
                        (c.FullName.ToLower().Contains(term) ||
                         c.CustomerCode.ToLower().Contains(term) ||
                         c.PhoneNumber.Contains(term) ||
                         (c.Email != null && c.Email.ToLower().Contains(term)) ||
                         c.City.ToLower().Contains(term)),
                        cancellationToken);

                var dtos = customers.Select(c => c.ToListItemDto()).ToList();
                return Result.Success(dtos);
            }
            catch (Exception ex)
            {
                return Result.Failure<List<CustomerListItemDto>>($"Müşteri araması sırasında hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result<CustomerDuplicateDto?>> FindDuplicateAsync(
            int? excludeCustomerId,
            string? phone,
            string? tcKimlikNo,
            string? taxNumber,
            string? email,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var found = await _unitOfWork.FindDuplicateCustomerAsync(
                    excludeCustomerId,
                    phone,
                    tcKimlikNo,
                    taxNumber,
                    email,
                    cancellationToken);

                if (found is null)
                    return Result.Success<CustomerDuplicateDto?>(null);

                return Result.Success<CustomerDuplicateDto?>(new CustomerDuplicateDto
                {
                    Id = found.Value.Id,
                    CustomerCode = found.Value.CustomerCode,
                    FullName = found.Value.FullName,
                    PhoneNumber = found.Value.PhoneNumber,
                    MatchReason = found.Value.MatchReason
                });
            }
            catch (Exception ex)
            {
                return Result.Failure<CustomerDuplicateDto?>($"Mükerrer kontrolü sırasında hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result<int>> CreateAsync(CustomerCreateUpdateDto dto, CancellationToken cancellationToken = default)
        {
            try
            {
                var dupResult = await FindDuplicateAsync(
                    null,
                    dto.PhoneNumber,
                    dto.TcKimlikNo,
                    dto.TaxNumber,
                    dto.Email,
                    cancellationToken);
                if (dupResult.IsFailure)
                    return Result.Failure<int>(dupResult.Error);
                if (dupResult.Value is not null)
                    return Result.Failure<int>($"Bu müşteri zaten sistemde kayıtlıdır ({dupResult.Value.MatchReason}): {dupResult.Value.FullName} ({dupResult.Value.CustomerCode}).");

                if (string.IsNullOrWhiteSpace(dto.CustomerCode))
                {
                    dto.CustomerCode = _codeGenerator != null
                        ? await _codeGenerator.GenerateNextCodeAsync(cancellationToken)
                        : $"MŞ-{DateTime.UtcNow.Year}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
                }
                else
                {
                    var existing = await _unitOfWork.Repository<Customer>()
                        .FindAsync(c => c.CustomerCode == dto.CustomerCode && !c.IsDeleted, cancellationToken);
                    if (existing.Any())
                        return Result.Failure<int>($"'{dto.CustomerCode}' müşteri kodu zaten kullanımda.");
                }

                return await _unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    var nowUtc = DateTime.UtcNow;
                    var actor = string.IsNullOrWhiteSpace(dto.PerformedBy) ? "Sistem" : dto.PerformedBy.Trim();

                    var entity = new Customer();
                    dto.ApplyToEntity(entity);
                    entity.CreatedDate = nowUtc;
                    entity.CreatedBy = actor;

                    await _unitOfWork.Repository<Customer>().AddAsync(entity, cancellationToken);
                    await _unitOfWork.SaveChangesAsync(cancellationToken);

                    var activity = new CustomerActivity
                    {
                        CustomerId = entity.Id,
                        Type = ActivityType.Created,
                        Description = $"Yeni müşteri kartı oluşturuldu: {entity.FullName} ({entity.CustomerCode})",
                        RelatedId = entity.Id,
                        RelatedType = "Customer",
                        CreatedDate = nowUtc,
                        CreatedBy = actor
                    };
                    await _unitOfWork.Repository<CustomerActivity>().AddAsync(activity, cancellationToken);
                    await _unitOfWork.SaveChangesAsync(cancellationToken);

                    return Result.Success(entity.Id);
                }, cancellationToken);
            }
            catch (Exception ex)
            {
                return Result.Failure<int>($"Müşteri oluşturulurken hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result<uint>> UpdateAsync(CustomerCreateUpdateDto dto, CancellationToken cancellationToken = default)
        {
            try
            {
                var dupResult = await FindDuplicateAsync(
                    dto.Id,
                    dto.PhoneNumber,
                    dto.TcKimlikNo,
                    dto.TaxNumber,
                    dto.Email,
                    cancellationToken);
                if (dupResult.IsFailure)
                    return Result.Failure<uint>(dupResult.Error);
                if (dupResult.Value is not null)
                    return Result.Failure<uint>($"Bu {dupResult.Value.MatchReason} bilgisi başka bir müşteride ({dupResult.Value.FullName} - {dupResult.Value.CustomerCode}) kayıtlıdır!");

                var entity = await _unitOfWork.Repository<Customer>()
                    .GetByIdAsync(dto.Id, cancellationToken);

                if (entity is null || entity.IsDeleted)
                    return Result.Failure<uint>($"Güncellenecek müşteri bulunamadı (ID: {dto.Id})");

                // İş kuralı: Müşteri kodu değiştiyse benzersizliğini kontrol et
                if (!string.IsNullOrWhiteSpace(dto.CustomerCode) && entity.CustomerCode != dto.CustomerCode)
                {
                    var codeConflict = await _unitOfWork.Repository<Customer>()
                        .FindAsync(c => c.CustomerCode == dto.CustomerCode && c.Id != dto.Id && !c.IsDeleted, cancellationToken);

                    if (codeConflict.Any())
                        return Result.Failure<uint>($"'{dto.CustomerCode}' müşteri kodu başka bir müşteri tarafından kullanılıyor.");
                }
                else if (string.IsNullOrWhiteSpace(dto.CustomerCode))
                {
                    dto.CustomerCode = entity.CustomerCode;
                }

                dto.ApplyToEntity(entity);
                entity.ModifiedDate = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(dto.PerformedBy))
                    entity.ModifiedBy = dto.PerformedBy.Trim();

                if (dto.ExpectedRowVersion > 0)
                {
                    _unitOfWork.SetOriginalConcurrencyToken(entity, dto.ExpectedRowVersion);
                }

                _unitOfWork.Repository<Customer>().Update(entity);
                var (_, conflict) = await _unitOfWork.TrySaveChangesAsync(cancellationToken);
                if (conflict)
                {
                    return Result.Failure<uint>("Bu müşteri başka bir oturumda güncellendi. Değişiklikleriniz korundu; güncel veriyi yenileyip tekrar deneyin.");
                }

                var refreshedRowVersion = await _unitOfWork.GetCustomerRowVersionAsync(entity.Id, cancellationToken);
                if (refreshedRowVersion == 0)
                {
                    refreshedRowVersion = _unitOfWork.GetCurrentConcurrencyToken(entity);
                }

                return Result.Success(refreshedRowVersion);
            }
            catch (Exception ex)
            {
                return Result.Failure<uint>($"Müşteri güncellenirken hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result> DeleteAsync(int id, CancellationToken cancellationToken = default)
        {
            try
            {
                var entity = await _unitOfWork.Repository<Customer>()
                    .GetByIdAsync(id, cancellationToken);

                if (entity is null || entity.IsDeleted)
                    return Result.Failure($"Silinecek müşteri bulunamadı (ID: {id})");

                // İlişkili kayıt kontrolü: Geçmiş iş emri, satış, cari hareket veya varlık varsa
                // fiziksel silme yapmayıp veritabanı bütünlüğünü korumak için güvenli soft-delete uygulanır.
                entity.IsDeleted = true;
                entity.DeletedAt = DateTime.UtcNow;
                entity.ModifiedDate = DateTime.UtcNow;

                _unitOfWork.Repository<Customer>().Update(entity);
                await _unitOfWork.SaveChangesAsync(cancellationToken);

                return Result.Success();
            }
            catch (Exception ex)
            {
                return Result.Failure($"Müşteri silinirken hata oluştu: {ex.Message}");
            }
        }

        public async Task<Result> MergeCustomersAsync(int sourceCustomerId, int targetCustomerId, CancellationToken cancellationToken = default)
        {
            if (sourceCustomerId == targetCustomerId)
                return Result.Failure("Kaynak ve hedef müşteri aynı olamaz.");

            try
            {
                return await _unitOfWork.ExecuteInTransactionAsync(async () =>
                {
                    var sourceCustomer = await _unitOfWork.Repository<Customer>().GetByIdAsync(sourceCustomerId, cancellationToken);
                    if (sourceCustomer is null || sourceCustomer.IsDeleted)
                        return Result.Failure($"Kaynak müşteri bulunamadı veya silinmiş (ID: {sourceCustomerId})");

                    var targetCustomer = await _unitOfWork.Repository<Customer>().GetByIdAsync(targetCustomerId, cancellationToken);
                    if (targetCustomer is null || targetCustomer.IsDeleted)
                        return Result.Failure($"Hedef müşteri bulunamadı veya silinmiş (ID: {targetCustomerId})");

                    // 1. İş Emirlerini Aktar
                    var jobs = await _unitOfWork.Repository<ServiceJob>().FindAsync(j => j.CustomerId == sourceCustomerId, cancellationToken);
                    foreach (var job in jobs)
                    {
                        job.CustomerId = targetCustomerId;
                        _unitOfWork.Repository<ServiceJob>().Update(job);
                    }

                    // 2. Finansal Hareketleri (Transactions) Aktar
                    var transactions = await _unitOfWork.Repository<Transaction>().FindAsync(t => t.CustomerId == sourceCustomerId, cancellationToken);
                    foreach (var tr in transactions)
                    {
                        tr.CustomerId = targetCustomerId;
                        _unitOfWork.Repository<Transaction>().Update(tr);
                    }

                    // 3. Satış Emirlerini (SalesOrders) Aktar
                    var sales = await _unitOfWork.Repository<SalesOrder>().FindAsync(s => s.CustomerId == sourceCustomerId, cancellationToken);
                    foreach (var s in sales)
                    {
                        s.CustomerId = targetCustomerId;
                        _unitOfWork.Repository<SalesOrder>().Update(s);
                    }

                    // 4. Teklifleri (Quotes) Aktar
                    var quotes = await _unitOfWork.Repository<Quote>().FindAsync(q => q.CustomerId == sourceCustomerId, cancellationToken);
                    foreach (var q in quotes)
                    {
                        q.CustomerId = targetCustomerId;
                        _unitOfWork.Repository<Quote>().Update(q);
                    }

                    // 5. Müşteri Cihazlarını/Varlıklarını (Assets) Aktar
                    var assets = await _unitOfWork.Repository<CustomerAsset>().FindAsync(a => a.CustomerId == sourceCustomerId, cancellationToken);
                    foreach (var a in assets)
                    {
                        a.CustomerId = targetCustomerId;
                        _unitOfWork.Repository<CustomerAsset>().Update(a);
                    }

                    // 6. Müşteri Etkileşimlerini (Interactions) Aktar
                    var interactions = await _unitOfWork.Repository<CustomerInteraction>().FindAsync(i => i.CustomerId == sourceCustomerId, cancellationToken);
                    foreach (var i in interactions)
                    {
                        i.CustomerId = targetCustomerId;
                        _unitOfWork.Repository<CustomerInteraction>().Update(i);
                    }

                    // 7. Müşteri Aktivitelerini (Activities) Aktar
                    var activities = await _unitOfWork.Repository<CustomerActivity>().FindAsync(a => a.CustomerId == sourceCustomerId, cancellationToken);
                    foreach (var a in activities)
                    {
                        a.CustomerId = targetCustomerId;
                        _unitOfWork.Repository<CustomerActivity>().Update(a);
                    }

                    // 8. Hedef Müşteri Toplamlarını ve Birleştirme Notunu Güncelle
                    targetCustomer.TotalSpent += sourceCustomer.TotalSpent;
                    targetCustomer.TotalPurchaseCount += sourceCustomer.TotalPurchaseCount;
                    targetCustomer.LoyaltyPoints += sourceCustomer.LoyaltyPoints;
                    string mergeNote = $"[BİRLEŞTİRME: {DateTime.UtcNow:dd.MM.yyyy HH:mm}] {sourceCustomer.FullName} ({sourceCustomer.CustomerCode}) kartı bu hesaba aktarıldı.";
                    targetCustomer.Notes = string.IsNullOrWhiteSpace(targetCustomer.Notes) ? mergeNote : $"{targetCustomer.Notes}\n{mergeNote}";
                    targetCustomer.ModifiedDate = DateTime.UtcNow;
                    _unitOfWork.Repository<Customer>().Update(targetCustomer);

                    // 9. Kaynak Müşteriyi Arşivle (Soft Delete)
                    sourceCustomer.IsDeleted = true;
                    sourceCustomer.DeletedAt = DateTime.UtcNow;
                    sourceCustomer.ModifiedDate = DateTime.UtcNow;
                    string sourceNote = $"[BİRLEŞTİRİLDİ: {DateTime.UtcNow:dd.MM.yyyy HH:mm}] Bu kart {targetCustomer.FullName} ({targetCustomer.CustomerCode}) ile birleştirilerek arşivlendi.";
                    sourceCustomer.Notes = string.IsNullOrWhiteSpace(sourceCustomer.Notes) ? sourceNote : $"{sourceCustomer.Notes}\n{sourceNote}";
                    _unitOfWork.Repository<Customer>().Update(sourceCustomer);

                    return Result.Success();
                }, cancellationToken);
            }
            catch (Exception ex)
            {
                return Result.Failure($"Müşteri birleştirme işlemi başarısız: {ex.Message}");
            }
        }
    }
}
