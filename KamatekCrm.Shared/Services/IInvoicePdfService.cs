using KamatekCrm.Shared.Models;

namespace KamatekCrm.Shared.Services
{
    public interface IInvoicePdfService
    {
        void GenerateInvoice(SalesOrder order, string filePath);
        void GenerateThermalPosReceipt(SalesOrder order, string filePath, decimal? cashReceived = null, decimal? changeDue = null);
        void GeneratePosReturnReceipt(SalesReturn salesReturn, SalesOrder? originalOrder, string filePath);
    }
}
