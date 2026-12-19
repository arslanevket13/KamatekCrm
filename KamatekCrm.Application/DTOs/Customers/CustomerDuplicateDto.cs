namespace KamatekCrm.ApplicationCore.DTOs.Customers;

/// <summary>
/// Tek mükerrer müşteri kalkanı için hafifletilmiş projeksiyon DTO'su.
/// </summary>
public sealed class CustomerDuplicateDto
{
    public int Id { get; set; }
    public string CustomerCode { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string MatchReason { get; set; } = string.Empty;
}
