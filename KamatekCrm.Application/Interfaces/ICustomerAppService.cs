using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Customers;

namespace KamatekCrm.ApplicationCore.Interfaces
{
    /// <summary>
    /// Müşteri iş süreçleri Application servis kontratı.
    /// UI katmanı bu arayüz üzerinden müşteri CRUD ve sorgulama işlemlerini gerçekleştirir.
    /// </summary>
    public interface ICustomerAppService
    {
        /// <summary>
        /// Tüm aktif müşterileri hafifletilmiş DTO listesi olarak döndürür.
        /// </summary>
        Task<Result<List<CustomerListItemDto>>> GetAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Belirli bir müşterinin tam detay bilgilerini döndürür.
        /// </summary>
        Task<Result<CustomerDetailDto>> GetByIdAsync(int id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Arama terimini müşteri adı, kodu, telefon veya şehirle eşleştirir.
        /// </summary>
        Task<Result<List<CustomerListItemDto>>> SearchAsync(string searchTerm, CancellationToken cancellationToken = default);

        /// <summary>
        /// Telefon (son 10 hane), TC, VKN veya E-posta üzerinden aktif mükerrer müşteri arar.
        /// </summary>
        Task<Result<CustomerDuplicateDto?>> FindDuplicateAsync(
            int? excludeCustomerId,
            string? phone,
            string? tcKimlikNo,
            string? taxNumber,
            string? email,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Yeni müşteri oluşturur (atomik kod üretimi + CustomerActivity(Created) tek transaction'da).
        /// </summary>
        Task<Result<int>> CreateAsync(CustomerCreateUpdateDto dto, CancellationToken cancellationToken = default);

        /// <summary>
        /// Mevcut müşteri bilgilerini iyimser eşzamanlılık (xmin) korumasıyla günceller ve güncel RowVersion döndürür.
        /// </summary>
        Task<Result<uint>> UpdateAsync(CustomerCreateUpdateDto dto, CancellationToken cancellationToken = default);

        /// <summary>
        /// Müşteriyi mantıksal olarak siler (Soft Delete).
        /// </summary>
        Task<Result> DeleteAsync(int id, CancellationToken cancellationToken = default);

        /// <summary>
        /// Mükerrer açılmış bir müşteri kartını (kaynak) ana müşteri kartına (hedef) aktarır.
        /// Tüm bağlı iş emirleri, satışlar, teklifler, cihazlar ve finansal hareketler aktarılır;
        /// ardından kaynak kart soft-delete ile arşivlenir.
        /// </summary>
        Task<Result> MergeCustomersAsync(int sourceCustomerId, int targetCustomerId, CancellationToken cancellationToken = default);
    }
}
