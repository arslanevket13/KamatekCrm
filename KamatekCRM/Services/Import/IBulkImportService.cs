using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.Services.Import
{
    public enum BulkImportTarget
    {
        Customers,
        Suppliers,
        Products,
        OpeningStock
    }

    public enum BulkImportDuplicatePolicy
    {
        Skip,
        Update
    }

    public sealed record BulkImportRowError(int RowNumber, string Field, string Message, string RawValue);

    public sealed record BulkImportPreviewRow(
        int RowNumber,
        string Status, // New | Update | Skip | Error
        string KeyValue,
        string PrimaryLabel,
        string SecondaryLabel,
        string? Message = null);

    public sealed record BulkImportPreviewResult(
        BulkImportTarget Target,
        IReadOnlyList<string> DetectedColumns,
        IReadOnlyDictionary<string, string> SuggestedMapping,
        int TotalRows,
        int ValidNewCount,
        int ValidUpdateCount,
        int SkippedDuplicateCount,
        int ErrorCount,
        IReadOnlyList<BulkImportPreviewRow> PreviewRows,
        IReadOnlyList<BulkImportRowError> Errors);

    public sealed record BulkImportCommitResult(
        BulkImportTarget Target,
        int InsertedCount,
        int UpdatedCount,
        int SkippedCount,
        int ErrorCount,
        IReadOnlyList<BulkImportRowError> Errors);

    public interface IBulkImportService
    {
        IReadOnlyList<string> GetExpectedFields(BulkImportTarget target);

        Task<Result<string>> GenerateSampleTemplateAsync(
            BulkImportTarget target,
            string outputPath,
            CancellationToken ct = default);

        Task<Result<BulkImportPreviewResult>> PreviewAsync(
            BulkImportTarget target,
            string filePath,
            IReadOnlyDictionary<string, string>? customMapping = null,
            BulkImportDuplicatePolicy duplicatePolicy = BulkImportDuplicatePolicy.Skip,
            CancellationToken ct = default);

        Task<Result<BulkImportCommitResult>> CommitAsync(
            BulkImportTarget target,
            string filePath,
            IReadOnlyDictionary<string, string> mapping,
            BulkImportDuplicatePolicy duplicatePolicy,
            string actorName,
            CancellationToken ct = default);

        Task<Result<string>> ExportErrorsCsvAsync(
            IReadOnlyList<BulkImportRowError> errors,
            string outputPath,
            CancellationToken ct = default);
    }
}
