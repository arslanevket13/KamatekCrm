using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services;

public sealed class DatabaseInitializationService : IDatabaseInitializationService
{
    private const long MigrationAdvisoryLockKey = 741852963;
    private static readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<DatabaseInitializationService>? _logger;

    public DatabaseInitializationService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<DatabaseInitializationService>? logger = null)
    {
        _dbContextFactory = dbContextFactory;
        _logger = logger;
    }

    public async Task<DatabaseInitializationResult> InitializeAsync(
        CancellationToken cancellationToken = default,
        bool seedDefaultAdminIfEmpty = true)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool semaphoreAcquired = false;
        bool advisoryLockAcquired = false;
        AppDbContext? dbContext = null;

        try
        {
            await _initLock.WaitAsync(cancellationToken);
            semaphoreAcquired = true;

            dbContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var isNpgsql = dbContext.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

            if (isNpgsql)
            {
                try
                {
                    await dbContext.Database.OpenConnectionAsync(cancellationToken);
                    await using var lockCmd = dbContext.Database.GetDbConnection().CreateCommand();
                    lockCmd.CommandText = $"SELECT pg_advisory_lock({MigrationAdvisoryLockKey});";
                    await lockCmd.ExecuteScalarAsync(cancellationToken);
                    advisoryLockAcquired = true;
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "PostgreSQL advisory migration kilidi alınamadı; normal migration ile devam ediliyor.");
                }
            }

            _logger?.LogInformation("Veritabanı şema uyumluluğu kontrol ediliyor...");
            await dbContext.Database.MigrateAsync(cancellationToken);

            if (isNpgsql)
            {
                await EnsureRepairWorkbenchSchemaAsync(dbContext, cancellationToken);
                await EnsureCustomerSequenceAndIndexesAsync(dbContext, cancellationToken);
                await EnsureCustomerSearchSchemaAndBackfillAsync(dbContext, cancellationToken);
                await EnsureCustomerDocumentsSchemaAndLegacySyncAsync(dbContext, cancellationToken);
                await EnsureCustomerNotesSchemaAndLegacyMigrationAsync(dbContext, cancellationToken);
                await EnsureCustomerLedgerSchemaAsync(dbContext, cancellationToken);
                await EnsurePurchasingAndSupplierLedgerSchemaAsync(dbContext, cancellationToken);
                await EnsureRepairTaxonomySchemaAndSeedAsync(dbContext, cancellationToken);
            }
            _logger?.LogInformation("Veritabanı şeması güncel.");

            var userCount = await dbContext.Users.CountAsync(cancellationToken);
            if (userCount == 0)
            {
                if (!seedDefaultAdminIfEmpty)
                {
                    return new DatabaseInitializationResult(false, null, HasAnyUsers: false, UserCount: 0);
                }

                var temporaryPassword = GenerateTemporaryPassword();
                DbSeeder.SeedDemoData(dbContext, temporaryPassword);
                return new DatabaseInitializationResult(true, temporaryPassword, HasAnyUsers: true, UserCount: 1);
            }

            return new DatabaseInitializationResult(false, null, HasAnyUsers: true, UserCount: userCount);
        }
        catch (OperationCanceledException)
        {
            _logger?.LogWarning("Veritabanı kurulum/şema kontrolü iptal edildi veya zaman aşımına uğradı.");
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Veritabanı otomatik kurulum veya şema güncelleme hatası.");
            throw new Exception("Veritabanı güncellenirken bir sorun oluştu. Sistem bakım modunda. Lütfen sistem yöneticinizle iletişime geçin.", ex);
        }
        finally
        {
            if (advisoryLockAcquired && dbContext is not null)
            {
                try
                {
                    await using var unlockCmd = dbContext.Database.GetDbConnection().CreateCommand();
                    unlockCmd.CommandText = $"SELECT pg_advisory_unlock({MigrationAdvisoryLockKey});";
                    await unlockCmd.ExecuteScalarAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger?.LogDebug(ex, "PostgreSQL advisory migration kilidi serbest bırakılırken önemsiz hata.");
                }
            }

            if (dbContext is not null)
            {
                await dbContext.DisposeAsync();
            }

            if (semaphoreAcquired)
            {
                _initLock.Release();
            }
        }
    }

    private static async Task EnsureRepairWorkbenchSchemaAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        const string sql = @"

            ALTER TABLE ""ServiceJobs""

              ADD COLUMN IF NOT EXISTS ""BenchLocation"" varchar(80),

              ADD COLUMN IF NOT EXISTS ""BenchCheckpointNote"" varchar(500),

              ADD COLUMN IF NOT EXISTS ""BenchPausedAtUtc"" timestamptz,

              ADD COLUMN IF NOT EXISTS ""DeviceProfileJson"" text,

              ADD COLUMN IF NOT EXISTS ""PartWarrantyMonths"" integer,

              ADD COLUMN IF NOT EXISTS ""WarrantyScopeNote"" varchar(300),

              ADD COLUMN IF NOT EXISTS ""WarrantyEndDateUtc"" timestamptz,

              ADD COLUMN IF NOT EXISTS ""IsRepeatRepair"" boolean NOT NULL DEFAULT false,

              ADD COLUMN IF NOT EXISTS ""PreviousRelatedJobId"" integer,

              ADD COLUMN IF NOT EXISTS ""DiagnosisSummary"" varchar(1000) NULL,

              ADD COLUMN IF NOT EXISTS ""QuotedPrice"" numeric(18,2) NULL,

              ADD COLUMN IF NOT EXISTS ""QuoteApprovedAtUtc"" timestamptz NULL,

              ADD COLUMN IF NOT EXISTS ""QuoteApprovedAmount"" numeric(18,2) NULL,

              ADD COLUMN IF NOT EXISTS ""QuoteApprovalChannel"" varchar(40) NULL,

              ADD COLUMN IF NOT EXISTS ""BurnInStartedAtUtc"" timestamptz NULL,

              ADD COLUMN IF NOT EXISTS ""BurnInTargetEndUtc"" timestamptz NULL;



            CREATE TABLE IF NOT EXISTS ""ServiceJobEvidence"" (

              ""Id"" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,

              ""ServiceJobId"" integer NOT NULL REFERENCES ""ServiceJobs""(""Id"") ON DELETE CASCADE,

              ""Kind"" varchar(32) NOT NULL,

              ""RelativePath"" varchar(500) NOT NULL,

              ""Sha256"" char(64) NOT NULL,

              ""CapturedAtUtc"" timestamptz NOT NULL DEFAULT now(),

              ""CapturedBy"" varchar(100) NOT NULL DEFAULT '',

              ""Width"" integer NULL,

              ""Height"" integer NULL,

              ""Notes"" varchar(500) NULL,

              ""IsDeleted"" boolean NOT NULL DEFAULT false

            );



            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_ServiceJobEvidence_Job_Sha256""

              ON ""ServiceJobEvidence"" (""ServiceJobId"", ""Sha256"") WHERE ""IsDeleted"" = false;



            CREATE INDEX IF NOT EXISTS ""IX_ServiceJobEvidence_Job_CapturedAt""

              ON ""ServiceJobEvidence"" (""ServiceJobId"", ""CapturedAtUtc"" DESC);



            CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_WorkOrderType_CreatedDate""

              ON ""ServiceJobs"" (""WorkOrderType"", ""CreatedDate"" DESC);



            CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_SerialNumber""

              ON ""ServiceJobs"" (""SerialNumber"") WHERE ""SerialNumber"" IS NOT NULL AND ""SerialNumber"" <> '';";
        await dbContext.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }

    private static async Task EnsureRepairTaxonomySchemaAndSeedAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        const string sql = @"
            CREATE TABLE IF NOT EXISTS ""RepairDeviceCategories"" (
              ""Id"" serial PRIMARY KEY,
              ""Name"" varchar(120) NOT NULL,
              ""SectorPack"" varchar(60) NOT NULL DEFAULT 'Ozel',
              ""IconKey"" varchar(60) NOT NULL DEFAULT 'Wrench24',
              ""SortOrder"" integer NOT NULL DEFAULT 0,
              ""IsActive"" boolean NOT NULL DEFAULT true,
              ""IsSystem"" boolean NOT NULL DEFAULT false,
              ""CustomFieldsJson"" text NOT NULL DEFAULT '[]',
              ""CommonFaultsJson"" text NOT NULL DEFAULT '[]',
              ""DefaultAccessoriesJson"" text NOT NULL DEFAULT '[]',
              ""CreatedAtUtc"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_RepairDeviceCategories_Name""
              ON ""RepairDeviceCategories"" (""Name"");
            CREATE INDEX IF NOT EXISTS ""IX_RepairDeviceCategories_Pack_Active""
              ON ""RepairDeviceCategories"" (""SectorPack"", ""IsActive"", ""SortOrder"");

            CREATE TABLE IF NOT EXISTS ""RepairDeviceTypes"" (
              ""Id"" serial PRIMARY KEY,
              ""CategoryId"" integer NOT NULL REFERENCES ""RepairDeviceCategories""(""Id"") ON DELETE CASCADE,
              ""Name"" varchar(120) NOT NULL,
              ""SortOrder"" integer NOT NULL DEFAULT 0,
              ""IsActive"" boolean NOT NULL DEFAULT true,
              ""IsSystem"" boolean NOT NULL DEFAULT false,
              ""ExtraFieldsJson"" text NOT NULL DEFAULT '[]',
              ""CommonFaultsJson"" text NOT NULL DEFAULT '[]',
              ""CreatedAtUtc"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_RepairDeviceTypes_Category_Name""
              ON ""RepairDeviceTypes"" (""CategoryId"", ""Name"");

            ALTER TABLE ""ServiceJobs""
              ADD COLUMN IF NOT EXISTS ""RepairDeviceCategoryId"" integer NULL,
              ADD COLUMN IF NOT EXISTS ""RepairDeviceTypeId"" integer NULL,
              ADD COLUMN IF NOT EXISTS ""CustomCategoryName"" varchar(120) NULL,
              ADD COLUMN IF NOT EXISTS ""CustomDeviceTypeName"" varchar(120) NULL,
              ADD COLUMN IF NOT EXISTS ""DynamicSpecsJson"" text NULL,
              ADD COLUMN IF NOT EXISTS ""ReceivedAccessoriesJson"" text NULL;
            CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_RepairDeviceCategoryId""
              ON ""ServiceJobs"" (""RepairDeviceCategoryId"");";

        await dbContext.Database.ExecuteSqlRawAsync(sql, cancellationToken);
        await RepairTaxonomySeeder.SeedIfEmptyAsync(dbContext, cancellationToken);
    }

    private static async Task EnsureCustomerSequenceAndIndexesAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        const string sql = @"

            CREATE SEQUENCE IF NOT EXISTS ""customer_code_seq"" START WITH 1 INCREMENT BY 1;



            WITH ranked AS (

                SELECT ""Id"",

                       ROW_NUMBER() OVER (PARTITION BY ""CustomerCode"" ORDER BY ""Id"") AS rn

                FROM ""Customers""

                WHERE ""IsDeleted"" = false

                  AND ""CustomerCode"" IS NOT NULL

                  AND ""CustomerCode"" <> ''

            )

            UPDATE ""Customers"" c

            SET ""CustomerCode"" = c.""CustomerCode"" || '-DUP' || c.""Id""

            FROM ranked r

            WHERE c.""Id"" = r.""Id"" AND r.rn > 1;



            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_Customers_CustomerCode_Active""

              ON ""Customers"" (""CustomerCode"")

              WHERE ""IsDeleted"" = false AND ""CustomerCode"" IS NOT NULL AND ""CustomerCode"" <> '';



            DO $$

            DECLARE

                max_val bigint;

            BEGIN

                SELECT COALESCE(MAX(

                    CASE

                        WHEN ""CustomerCode"" ~ '([0-9]+)$'

                        THEN substring(""CustomerCode"" FROM '([0-9]+)$')::bigint

                        ELSE 0

                    END

                ), 0)

                INTO max_val

                FROM ""Customers"";



                PERFORM setval('customer_code_seq', GREATEST(max_val, 1), max_val > 0);

            END $$;";
        await dbContext.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }

    private static async Task EnsureCustomerSearchSchemaAndBackfillAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        const string sql = @"

            ALTER TABLE ""Customers""

              ADD COLUMN IF NOT EXISTS ""SearchText"" text NOT NULL DEFAULT '',

              ADD COLUMN IF NOT EXISTS ""PhoneDigits"" varchar(32) NOT NULL DEFAULT '';



            CREATE INDEX IF NOT EXISTS ""IX_Customers_Type_Id_Desc""

              ON ""Customers"" (""Type"", ""Id"" DESC);



            CREATE INDEX IF NOT EXISTS ""IX_Customers_Segment_Id_Desc""

              ON ""Customers"" (""Segment"", ""Id"" DESC);



            CREATE INDEX IF NOT EXISTS ""IX_Customers_CreatedDate_Id_Desc""

              ON ""Customers"" (""CreatedDate"" DESC, ""Id"" DESC);



            CREATE INDEX IF NOT EXISTS ""IX_Customers_PhoneDigits""

              ON ""Customers"" (""PhoneDigits"")

              WHERE ""IsDeleted"" = false;";
        await dbContext.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }

    private static async Task EnsureCustomerDocumentsSchemaAndLegacySyncAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        const string sql = @"

            CREATE TABLE IF NOT EXISTS ""CustomerDocuments"" (

                ""Id"" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,

                ""CustomerId"" integer NOT NULL REFERENCES ""Customers""(""Id"") ON DELETE CASCADE,

                ""Category"" varchar(40) NOT NULL DEFAULT 'Other',

                ""Title"" varchar(200) NOT NULL DEFAULT '',

                ""OriginalFileName"" varchar(260) NOT NULL,

                ""RelativePath"" varchar(500) NOT NULL,

                ""Sha256"" char(64) NOT NULL,

                ""MimeType"" varchar(120) NOT NULL DEFAULT 'application/octet-stream',

                ""ByteSize"" bigint NOT NULL DEFAULT 0,

                ""PageCount"" integer NULL,

                ""Tags"" varchar(500) NOT NULL DEFAULT '',

                ""SearchText"" text NOT NULL DEFAULT '',

                ""OcrText"" text NULL,

                ""CapturedAtUtc"" timestamptz NOT NULL DEFAULT now(),

                ""CapturedBy"" varchar(100) NOT NULL DEFAULT '',

                ""SourceModule"" varchar(40) NOT NULL DEFAULT 'Manual',

                ""SourceEntityType"" varchar(40) NULL,

                ""SourceEntityId"" integer NULL,

                ""IsDeleted"" boolean NOT NULL DEFAULT false,

                ""DeletedAt"" timestamptz NULL,

                ""DeletedBy"" varchar(100) NULL

            );



            ALTER TABLE ""CustomerDocuments""

                ADD COLUMN IF NOT EXISTS ""Tags"" varchar(500) NOT NULL DEFAULT '',

                ADD COLUMN IF NOT EXISTS ""SearchText"" text NOT NULL DEFAULT '';



            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_CustomerDocuments_Customer_Sha""

                ON ""CustomerDocuments"" (""CustomerId"", ""Sha256"")

                WHERE ""IsDeleted"" = false;



            CREATE INDEX IF NOT EXISTS ""IX_CustomerDocuments_Customer_Captured""

                ON ""CustomerDocuments"" (""CustomerId"", ""CapturedAtUtc"" DESC);



            CREATE INDEX IF NOT EXISTS ""IX_CustomerDocuments_Customer_Category_Captured""

                ON ""CustomerDocuments"" (""CustomerId"", ""Category"", ""CapturedAtUtc"" DESC);";
        await dbContext.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }

    private static async Task EnsureCustomerNotesSchemaAndLegacyMigrationAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        const string sql = @"

            CREATE TABLE IF NOT EXISTS ""CustomerNotes"" (

              ""Id"" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,

              ""CustomerId"" integer NOT NULL REFERENCES ""Customers""(""Id"") ON DELETE CASCADE,

              ""Category"" varchar(32) NOT NULL DEFAULT 'General',

              ""Title"" varchar(160) NULL,

              ""Content"" varchar(4000) NOT NULL DEFAULT '',

              ""Tags"" varchar(400) NOT NULL DEFAULT '',

              ""SearchText"" text NOT NULL DEFAULT '',

              ""IsPinned"" boolean NOT NULL DEFAULT false,

              ""IsPrivate"" boolean NOT NULL DEFAULT false,

              ""FollowUpAtUtc"" timestamptz NULL,

              ""IsFollowUpCompleted"" boolean NOT NULL DEFAULT false,

              ""FollowUpCompletedAtUtc"" timestamptz NULL,

              ""LinkedServiceJobId"" integer NULL,

              ""LinkedQuoteId"" integer NULL,

              ""AttachedDocumentIdsJson"" text NULL,

              ""LegacyActivityId"" integer NULL,

              ""CreatedAtUtc"" timestamptz NOT NULL DEFAULT now(),

              ""CreatedBy"" varchar(100) NOT NULL DEFAULT '',

              ""UpdatedAtUtc"" timestamptz NULL,

              ""UpdatedBy"" varchar(100) NULL,

              ""IsDeleted"" boolean NOT NULL DEFAULT false,

              ""DeletedAtUtc"" timestamptz NULL,

              ""DeletedBy"" varchar(100) NULL

            );



            CREATE INDEX IF NOT EXISTS ""IX_CustomerNotes_Customer_Pinned_Created""

              ON ""CustomerNotes"" (""CustomerId"", ""IsPinned"" DESC, ""CreatedAtUtc"" DESC)

              WHERE ""IsDeleted"" = false;



            CREATE INDEX IF NOT EXISTS ""IX_CustomerNotes_Customer_FollowUp""

              ON ""CustomerNotes"" (""CustomerId"", ""FollowUpAtUtc"")

              WHERE ""IsDeleted"" = false AND ""FollowUpAtUtc"" IS NOT NULL;



            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_CustomerNotes_LegacyActivityId""

              ON ""CustomerNotes"" (""LegacyActivityId"")

              WHERE ""LegacyActivityId"" IS NOT NULL;



            CREATE INDEX IF NOT EXISTS ""IX_CustomerNotes_OpenFollowUp""

              ON ""CustomerNotes"" (""FollowUpAtUtc"" ASC)

              WHERE ""FollowUpAtUtc"" IS NOT NULL AND ""IsFollowUpCompleted"" = false AND ""IsDeleted"" = false;";
        await dbContext.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }

    private static async Task EnsureCustomerLedgerSchemaAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        const string sql = @"

            ALTER TABLE ""Transactions""

              ADD COLUMN IF NOT EXISTS ""PaymentMethodCode"" varchar(32) NULL,

              ADD COLUMN IF NOT EXISTS ""ReferenceNo"" varchar(64) NULL,

              ADD COLUMN IF NOT EXISTS ""InstallmentGroupId"" uuid NULL,

              ADD COLUMN IF NOT EXISTS ""InstallmentIndex"" integer NULL,

              ADD COLUMN IF NOT EXISTS ""InstallmentCount"" integer NULL,

              ADD COLUMN IF NOT EXISTS ""DiscountAmount"" numeric(18,2) NOT NULL DEFAULT 0,

              ADD COLUMN IF NOT EXISTS ""ReceiptDocumentId"" bigint NULL,

              ADD COLUMN IF NOT EXISTS ""IsReversed"" boolean NOT NULL DEFAULT false,

              ADD COLUMN IF NOT EXISTS ""ReversalOfTransactionId"" integer NULL,

              ADD COLUMN IF NOT EXISTS ""ReversalReason"" varchar(300) NULL,

              ADD COLUMN IF NOT EXISTS ""ReversedAtUtc"" timestamptz NULL,

              ADD COLUMN IF NOT EXISTS ""ReversedBy"" varchar(100) NULL;



            CREATE INDEX IF NOT EXISTS ""IX_Transactions_Customer_DueDate""

              ON ""Transactions"" (""CustomerId"", ""DueDateUtc"");



            CREATE TABLE IF NOT EXISTS ""TransactionAllocations"" (

              ""Id"" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,

              ""CustomerId"" integer NOT NULL,

              ""PaymentTransactionId"" integer NOT NULL,

              ""DebtTransactionId"" integer NOT NULL,

              ""AllocatedAmount"" numeric(18,2) NOT NULL DEFAULT 0,

              ""DiscountApplied"" numeric(18,2) NOT NULL DEFAULT 0,

              ""AllocatedAtUtc"" timestamptz NOT NULL DEFAULT now(),

              ""IsReversed"" boolean NOT NULL DEFAULT false

            );



            CREATE INDEX IF NOT EXISTS ""IX_TransactionAllocations_PaymentTransactionId""

              ON ""TransactionAllocations"" (""PaymentTransactionId"");



            CREATE INDEX IF NOT EXISTS ""IX_TransactionAllocations_DebtTransactionId""

              ON ""TransactionAllocations"" (""DebtTransactionId"");



            CREATE INDEX IF NOT EXISTS ""IX_TransactionAllocations_CustomerId""

              ON ""TransactionAllocations"" (""CustomerId"");



            CREATE TABLE IF NOT EXISTS ""CustomerPaymentInstruments"" (

              ""Id"" bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,

              ""CustomerId"" integer NOT NULL REFERENCES ""Customers""(""Id"") ON DELETE CASCADE,

              ""LinkedTransactionId"" integer NULL,

              ""InstrumentType"" varchar(20) NOT NULL DEFAULT 'Check',

              ""DocumentNumber"" varchar(64) NOT NULL DEFAULT '',

              ""BankName"" varchar(120) NULL,

              ""BranchName"" varchar(120) NULL,

              ""DrawerName"" varchar(160) NULL,

              ""Amount"" numeric(18,2) NOT NULL DEFAULT 0,

              ""IssueDateUtc"" timestamptz NOT NULL DEFAULT now(),

              ""DueDateUtc"" timestamptz NOT NULL DEFAULT now(),

              ""Status"" varchar(24) NOT NULL DEFAULT 'Portfolio',

              ""StatusNote"" varchar(300) NULL,

              ""ClearedCashTransactionId"" integer NULL,

              ""ReceiptDocumentId"" bigint NULL,

              ""CreatedAtUtc"" timestamptz NOT NULL DEFAULT now(),

              ""CreatedBy"" varchar(100) NOT NULL DEFAULT '',

              ""UpdatedAtUtc"" timestamptz NULL,

              ""IsDeleted"" boolean NOT NULL DEFAULT false

            );



            CREATE INDEX IF NOT EXISTS ""IX_CustomerPaymentInstruments_Customer_DueDate""

              ON ""CustomerPaymentInstruments"" (""CustomerId"", ""DueDateUtc"")

              WHERE ""IsDeleted"" = false;



            CREATE INDEX IF NOT EXISTS ""IX_CustomerPaymentInstruments_Status_DueDate""

              ON ""CustomerPaymentInstruments"" (""Status"", ""DueDateUtc"")

              WHERE ""IsDeleted"" = false;";
        await dbContext.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }

    private static async Task EnsurePurchasingAndSupplierLedgerSchemaAsync(AppDbContext dbContext, CancellationToken cancellationToken)
    {
        const string sql = @"

            ALTER TABLE ""Suppliers""

              ADD COLUMN IF NOT EXISTS ""PaymentTermDays"" integer NOT NULL DEFAULT 0,

              ADD COLUMN IF NOT EXISTS ""CreditLimit"" numeric(18,2) NOT NULL DEFAULT 0,

              ADD COLUMN IF NOT EXISTS ""Iban"" varchar(34) NULL;



            ALTER TABLE ""PurchaseOrders""

              ADD COLUMN IF NOT EXISTS ""PaymentDueDateUtc"" timestamptz NULL,

              ADD COLUMN IF NOT EXISTS ""WaybillNumber"" varchar(64) NULL;



            ALTER TABLE ""PurchaseOrderItems""

              ADD COLUMN IF NOT EXISTS ""ReceivedQuantity"" integer NOT NULL DEFAULT 0;



            CREATE TABLE IF NOT EXISTS ""PurchaseOrderReceipts"" (

              ""Id"" serial PRIMARY KEY,

              ""PurchaseOrderId"" integer NOT NULL REFERENCES ""PurchaseOrders""(""Id"") ON DELETE CASCADE,

              ""WarehouseId"" integer NOT NULL REFERENCES ""Warehouses""(""Id""),

              ""ReceiptDateUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),

              ""WaybillNumber"" varchar(64) NULL,

              ""InvoiceNumber"" varchar(64) NULL,

              ""IdempotencyKey"" varchar(64) NOT NULL,

              ""ReceivedBy"" varchar(128) NOT NULL DEFAULT '',

              ""Notes"" varchar(500) NULL,

              ""TotalReceiptAmount"" numeric(18,2) NOT NULL DEFAULT 0

            );



            CREATE UNIQUE INDEX IF NOT EXISTS ""IX_PurchaseOrderReceipts_IdempotencyKey""

              ON ""PurchaseOrderReceipts"" (""IdempotencyKey"");



            CREATE INDEX IF NOT EXISTS ""IX_PurchaseOrderReceipts_PurchaseOrderId""

              ON ""PurchaseOrderReceipts"" (""PurchaseOrderId"");



            CREATE TABLE IF NOT EXISTS ""PurchaseOrderReceiptItems"" (

              ""Id"" serial PRIMARY KEY,

              ""PurchaseOrderReceiptId"" integer NOT NULL REFERENCES ""PurchaseOrderReceipts""(""Id"") ON DELETE CASCADE,

              ""PurchaseOrderItemId"" integer NOT NULL REFERENCES ""PurchaseOrderItems""(""Id"") ON DELETE RESTRICT,

              ""ProductId"" integer NOT NULL REFERENCES ""Products""(""Id"") ON DELETE RESTRICT,

              ""QuantityReceived"" integer NOT NULL CHECK (""QuantityReceived"" > 0),

              ""UnitCost"" numeric(18,2) NOT NULL DEFAULT 0,

              ""VatRate"" numeric(5,2) NOT NULL DEFAULT 20,

              ""PreviousAverageCost"" numeric(18,2) NOT NULL DEFAULT 0,

              ""NewAverageCost"" numeric(18,2) NOT NULL DEFAULT 0,

              ""PriceSpikePercent"" numeric(8,2) NOT NULL DEFAULT 0

            );



            CREATE INDEX IF NOT EXISTS ""IX_PurchaseOrderReceiptItems_ReceiptId""

              ON ""PurchaseOrderReceiptItems"" (""PurchaseOrderReceiptId"");



            CREATE TABLE IF NOT EXISTS ""PurchaseOrderDocuments"" (

              ""Id"" bigserial PRIMARY KEY,

              ""PurchaseOrderId"" integer NOT NULL REFERENCES ""PurchaseOrders""(""Id"") ON DELETE CASCADE,

              ""PurchaseOrderReceiptId"" integer NULL REFERENCES ""PurchaseOrderReceipts""(""Id"") ON DELETE SET NULL,

              ""FileName"" varchar(260) NOT NULL,

              ""RelativePath"" varchar(500) NOT NULL,

              ""MimeType"" varchar(100) NOT NULL DEFAULT 'application/octet-stream',

              ""SizeBytes"" bigint NOT NULL DEFAULT 0,

              ""Sha256"" varchar(64) NOT NULL DEFAULT '',

              ""UploadedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),

              ""UploadedBy"" varchar(128) NOT NULL DEFAULT '',

              ""IsDeleted"" boolean NOT NULL DEFAULT false

            );



            CREATE INDEX IF NOT EXISTS ""IX_PurchaseOrderDocuments_PurchaseOrderId""

              ON ""PurchaseOrderDocuments"" (""PurchaseOrderId"")

              WHERE ""IsDeleted"" = false;



            CREATE TABLE IF NOT EXISTS ""SupplierTransactions"" (

              ""Id"" bigserial PRIMARY KEY,

              ""SupplierId"" integer NOT NULL REFERENCES ""Suppliers""(""Id"") ON DELETE RESTRICT,

              ""PurchaseOrderId"" integer NULL REFERENCES ""PurchaseOrders""(""Id"") ON DELETE SET NULL,

              ""PurchaseOrderReceiptId"" integer NULL REFERENCES ""PurchaseOrderReceipts""(""Id"") ON DELETE SET NULL,

              ""Type"" integer NOT NULL DEFAULT 0,

              ""PaymentMethod"" integer NOT NULL DEFAULT 0,

              ""Amount"" numeric(18,2) NOT NULL DEFAULT 0,

              ""DueDateUtc"" timestamptz NULL,

              ""ReferenceNo"" varchar(100) NOT NULL DEFAULT '',

              ""Description"" varchar(500) NOT NULL DEFAULT '',

              ""CashTransactionId"" integer NULL,

              ""CreatedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),

              ""CreatedBy"" varchar(128) NOT NULL DEFAULT '',

              ""IsReversed"" boolean NOT NULL DEFAULT false

            );



            CREATE INDEX IF NOT EXISTS ""IX_SupplierTransactions_Supplier_Date""

              ON ""SupplierTransactions"" (""SupplierId"", ""CreatedAtUtc"" DESC)

              WHERE ""IsReversed"" = false;



            CREATE INDEX IF NOT EXISTS ""IX_SupplierTransactions_DueDate""

              ON ""SupplierTransactions"" (""DueDateUtc"")

              WHERE ""DueDateUtc"" IS NOT NULL AND ""IsReversed"" = false;



            ALTER TABLE ""Products""

              ADD COLUMN IF NOT EXISTS ""LeadTimeDays"" integer NOT NULL DEFAULT 3;



            ALTER TABLE ""StockTransactions""

              ADD COLUMN IF NOT EXISTS ""SerialNumber"" varchar(128) NULL;



            ALTER TABLE ""ProductSerials""

              ADD COLUMN IF NOT EXISTS ""CurrentWarehouseId"" integer NULL REFERENCES ""Warehouses""(""Id"") ON DELETE SET NULL,

              ADD COLUMN IF NOT EXISTS ""PurchaseOrderId"" integer NULL REFERENCES ""PurchaseOrders""(""Id"") ON DELETE SET NULL,

              ADD COLUMN IF NOT EXISTS ""ServiceJobId"" integer NULL REFERENCES ""ServiceJobs""(""Id"") ON DELETE SET NULL,

              ADD COLUMN IF NOT EXISTS ""WarrantyEndDateUtc"" timestamptz NULL;



            CREATE INDEX IF NOT EXISTS ""IX_ProductSerials_SerialNumber""

              ON ""ProductSerials"" (""SerialNumber"");



            CREATE INDEX IF NOT EXISTS ""IX_StockTransactions_Product_Date""

              ON ""StockTransactions"" (""ProductId"", ""Date"" DESC);



            ALTER TABLE ""SupplierTransactions""

              ADD COLUMN IF NOT EXISTS ""ReversedTransactionId"" bigint NULL,

              ADD COLUMN IF NOT EXISTS ""DocumentId"" bigint NULL,

              ADD COLUMN IF NOT EXISTS ""ReversalReason"" varchar(300) NULL,

              ADD COLUMN IF NOT EXISTS ""ReversedAtUtc"" timestamptz NULL,

              ADD COLUMN IF NOT EXISTS ""ReversedBy"" varchar(128) NULL;



            CREATE TABLE IF NOT EXISTS ""SupplierContacts"" (

              ""Id"" serial PRIMARY KEY,

              ""SupplierId"" integer NOT NULL REFERENCES ""Suppliers""(""Id"") ON DELETE CASCADE,

              ""FullName"" varchar(150) NOT NULL,

              ""RoleTitle"" varchar(80) NOT NULL DEFAULT 'Satış',

              ""Phone"" varchar(40) NOT NULL DEFAULT '',

              ""Email"" varchar(150) NOT NULL DEFAULT '',

              ""IsPrimary"" boolean NOT NULL DEFAULT false,

              ""Notes"" varchar(300) NULL,

              ""IsDeleted"" boolean NOT NULL DEFAULT false,

              ""CreatedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc')

            );

            CREATE INDEX IF NOT EXISTS ""IX_SupplierContacts_SupplierId""

              ON ""SupplierContacts"" (""SupplierId"") WHERE ""IsDeleted"" = false;



            CREATE TABLE IF NOT EXISTS ""SupplierProducts"" (

              ""Id"" serial PRIMARY KEY,

              ""SupplierId"" integer NOT NULL REFERENCES ""Suppliers""(""Id"") ON DELETE CASCADE,

              ""ProductId"" integer NOT NULL REFERENCES ""Products""(""Id"") ON DELETE CASCADE,

              ""SupplierSku"" varchar(80) NOT NULL DEFAULT '',

              ""LastUnitCost"" numeric(18,2) NOT NULL DEFAULT 0,

              ""Currency"" varchar(8) NOT NULL DEFAULT 'TRY',

              ""LeadTimeDays"" integer NOT NULL DEFAULT 3,

              ""MinOrderQty"" integer NOT NULL DEFAULT 1,

              ""LastPurchasedAtUtc"" timestamptz NULL,

              ""IsPreferred"" boolean NOT NULL DEFAULT false,

              ""UpdatedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc')

            );

            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_SupplierProducts_Supplier_Product""

              ON ""SupplierProducts"" (""SupplierId"", ""ProductId"");

            CREATE INDEX IF NOT EXISTS ""IX_SupplierProducts_ProductId""

              ON ""SupplierProducts"" (""ProductId"");



            CREATE TABLE IF NOT EXISTS ""SupplierDocuments"" (

              ""Id"" bigserial PRIMARY KEY,

              ""SupplierId"" integer NOT NULL REFERENCES ""Suppliers""(""Id"") ON DELETE CASCADE,

              ""SupplierTransactionId"" bigint NULL REFERENCES ""SupplierTransactions""(""Id"") ON DELETE SET NULL,

              ""Category"" varchar(40) NOT NULL DEFAULT 'General',

              ""FileName"" varchar(260) NOT NULL,

              ""RelativePath"" varchar(500) NOT NULL,

              ""MimeType"" varchar(100) NOT NULL DEFAULT 'application/octet-stream',

              ""SizeBytes"" bigint NOT NULL DEFAULT 0,

              ""Sha256"" varchar(64) NOT NULL DEFAULT '',

              ""UploadedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),

              ""UploadedBy"" varchar(128) NOT NULL DEFAULT '',

              ""IsDeleted"" boolean NOT NULL DEFAULT false

            );

            CREATE INDEX IF NOT EXISTS ""IX_SupplierDocuments_SupplierId""

              ON ""SupplierDocuments"" (""SupplierId"") WHERE ""IsDeleted"" = false;



            CREATE TABLE IF NOT EXISTS ""SupplierRmas"" (

              ""Id"" serial PRIMARY KEY,

              ""RmaNumber"" varchar(40) NOT NULL,

              ""SupplierId"" integer NOT NULL REFERENCES ""Suppliers""(""Id"") ON DELETE RESTRICT,

              ""ProductId"" integer NOT NULL REFERENCES ""Products""(""Id"") ON DELETE RESTRICT,

              ""PurchaseOrderId"" integer NULL REFERENCES ""PurchaseOrders""(""Id"") ON DELETE SET NULL,

              ""ServiceJobId"" integer NULL REFERENCES ""ServiceJobs""(""Id"") ON DELETE SET NULL,

              ""SerialNumber"" varchar(128) NULL,

              ""Quantity"" integer NOT NULL DEFAULT 1 CHECK (""Quantity"" > 0),

              ""UnitCost"" numeric(18,2) NOT NULL DEFAULT 0,

              ""Status"" integer NOT NULL DEFAULT 0,

              ""Reason"" varchar(500) NOT NULL DEFAULT '',

              ""ResolutionNote"" varchar(500) NULL,

              ""CreditNoteAmount"" numeric(18,2) NOT NULL DEFAULT 0,

              ""SupplierTransactionId"" bigint NULL REFERENCES ""SupplierTransactions""(""Id"") ON DELETE SET NULL,

              ""SentAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),

              ""ResolvedAtUtc"" timestamptz NULL,

              ""CreatedBy"" varchar(128) NOT NULL DEFAULT ''

            );

            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_SupplierRmas_RmaNumber""

              ON ""SupplierRmas"" (""RmaNumber"");

            CREATE INDEX IF NOT EXISTS ""IX_SupplierRmas_Supplier_Status""

              ON ""SupplierRmas"" (""SupplierId"", ""Status"");



            ALTER TABLE ""SupplierRmas""

              ADD COLUMN IF NOT EXISTS ""WarehouseId"" integer NULL REFERENCES ""Warehouses""(""Id"") ON DELETE SET NULL,

              ADD COLUMN IF NOT EXISTS ""StockDeductedOnSend"" boolean NOT NULL DEFAULT false;



            -- PQ2 / PQ3: ServiceProjects döviz/dönüşüm kolonları & QuotePackageTemplates

            ALTER TABLE ""ServiceProjects""

              ADD COLUMN IF NOT EXISTS ""CurrencyCode"" varchar(8) NOT NULL DEFAULT 'TRY',

              ADD COLUMN IF NOT EXISTS ""ExchangeRate"" numeric(18,6) NOT NULL DEFAULT 1,

              ADD COLUMN IF NOT EXISTS ""ExchangeRateDateUtc"" timestamp with time zone NULL,

              ADD COLUMN IF NOT EXISTS ""ApprovalChannel"" varchar(32) NULL,

              ADD COLUMN IF NOT EXISTS ""ConvertedJobId"" integer NULL,

              ADD COLUMN IF NOT EXISTS ""ConvertedAtUtc"" timestamp with time zone NULL,

              ADD COLUMN IF NOT EXISTS ""DepositAmount"" numeric(18,2) NOT NULL DEFAULT 0;



            CREATE INDEX IF NOT EXISTS ""IX_ServiceProjects_QuoteStatus_ValidUntil""

              ON ""ServiceProjects"" (""QuoteStatus"", ""ValidUntil"");



            -- K1A: Keşif Talebi -> Proje & Fiyat Teklifi Köprüsü

            ALTER TABLE ""ServiceProjects""

              ADD COLUMN IF NOT EXISTS ""DiscoveryJobId"" integer NULL,

              ADD COLUMN IF NOT EXISTS ""StructureType"" integer NULL,

              ADD COLUMN IF NOT EXISTS ""DiscoverySummary"" text NULL,

              ADD COLUMN IF NOT EXISTS ""EstimatedBlockCount"" integer NULL,

              ADD COLUMN IF NOT EXISTS ""EstimatedFloorCount"" integer NULL,

              ADD COLUMN IF NOT EXISTS ""EstimatedUnitCount"" integer NULL,

              ADD COLUMN IF NOT EXISTS ""UpdatedAtUtc"" timestamp with time zone NULL;



            CREATE INDEX IF NOT EXISTS ""IX_ServiceProjects_DiscoveryJobId""

              ON ""ServiceProjects"" (""DiscoveryJobId"");



            CREATE TABLE IF NOT EXISTS ""QuotePackageTemplates"" (

              ""Id"" serial PRIMARY KEY,

              ""Name"" varchar(160) NOT NULL,

              ""Category"" varchar(64) NOT NULL DEFAULT 'Genel',

              ""Description"" varchar(500) NULL,

              ""ScopeNodesJson"" text NOT NULL DEFAULT '[]',

              ""DefaultDiscountPercent"" numeric(5,2) NOT NULL DEFAULT 0,

              ""DefaultKdvRate"" numeric(5,2) NOT NULL DEFAULT 20,

              ""CreatedAtUtc"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC'),

              ""CreatedBy"" varchar(128) NOT NULL DEFAULT 'Sistem',

              ""UpdatedAtUtc"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC'),

              ""IsDeleted"" boolean NOT NULL DEFAULT false

            );

            CREATE INDEX IF NOT EXISTS ""IX_QuotePackageTemplates_Category_Active""

              ON ""QuotePackageTemplates"" (""Category"") WHERE ""IsDeleted"" = false;



            -- Q1A: Malzeme Fiyat Teklifi 360 (Quotes/QuoteLines/QuoteDeliveries + StockReservations)

            ALTER TABLE ""Quotes""

              ADD COLUMN IF NOT EXISTS ""WarehouseId"" integer NULL REFERENCES ""Warehouses""(""Id"") ON DELETE SET NULL,

              ADD COLUMN IF NOT EXISTS ""ExchangeRate"" numeric(18,6) NOT NULL DEFAULT 1,

              ADD COLUMN IF NOT EXISTS ""ExchangeRateDateUtc"" timestamp with time zone NULL,

              ADD COLUMN IF NOT EXISTS ""GlobalDiscountPercent"" numeric(5,2) NOT NULL DEFAULT 0,

              ADD COLUMN IF NOT EXISTS ""FulfillmentStatus"" integer NOT NULL DEFAULT 0,

              ADD COLUMN IF NOT EXISTS ""ReservationExpiresAtUtc"" timestamp with time zone NULL,

              ADD COLUMN IF NOT EXISTS ""ConvertedSalesOrderId"" integer NULL REFERENCES ""SalesOrders""(""Id"") ON DELETE SET NULL,

              ADD COLUMN IF NOT EXISTS ""ConvertedAtUtc"" timestamp with time zone NULL,

              ADD COLUMN IF NOT EXISTS ""UpdatedAtUtc"" timestamp with time zone NULL,

              ADD COLUMN IF NOT EXISTS ""IsDeleted"" boolean NOT NULL DEFAULT false;



            CREATE INDEX IF NOT EXISTS ""IX_Quotes_Status_Fulfillment_Active""

              ON ""Quotes"" (""Status"", ""FulfillmentStatus"", ""ReservationExpiresAtUtc"") WHERE ""IsDeleted"" = false;



            ALTER TABLE ""QuoteLines""

              ADD COLUMN IF NOT EXISTS ""DeliveredQuantity"" integer NOT NULL DEFAULT 0,

              ADD COLUMN IF NOT EXISTS ""LastCustomerSalePrice"" numeric(18,2) NULL;



            CREATE TABLE IF NOT EXISTS ""QuoteDeliveries"" (

              ""Id"" serial PRIMARY KEY,

              ""QuoteId"" integer NOT NULL REFERENCES ""Quotes""(""Id"") ON DELETE CASCADE,

              ""QuoteLineId"" integer NOT NULL REFERENCES ""QuoteLines""(""Id"") ON DELETE CASCADE,

              ""ProductId"" integer NOT NULL REFERENCES ""Products""(""Id"") ON DELETE RESTRICT,

              ""WarehouseId"" integer NOT NULL REFERENCES ""Warehouses""(""Id"") ON DELETE RESTRICT,

              ""QuantityDelivered"" integer NOT NULL,

              ""DeliveredBy"" varchar(128) NOT NULL DEFAULT 'Sistem',

              ""ReceiverName"" varchar(160) NULL,

              ""Notes"" varchar(500) NULL,

              ""DeliveredAtUtc"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')

            );

            CREATE INDEX IF NOT EXISTS ""IX_QuoteDeliveries_QuoteId""

              ON ""QuoteDeliveries"" (""QuoteId"", ""DeliveredAtUtc"" DESC);



            ALTER TABLE ""StockReservations""

              ALTER COLUMN ""ExpiresAt"" DROP NOT NULL;



            CREATE INDEX IF NOT EXISTS ""IX_StockReservations_Active_Lookup""

              ON ""StockReservations"" (""WarehouseId"", ""ProductId"", ""IsActive"", ""ExpiresAt"") WHERE ""IsActive"" = true;



            -- DS1A: Direkt Satis (POS) Kalici Sepet Parki + 500k Satis Siparis Indeksi

            CREATE TABLE IF NOT EXISTS ""ParkedPosCarts"" (

              ""Id"" serial PRIMARY KEY,

              ""WarehouseId"" integer NOT NULL REFERENCES ""Warehouses""(""Id"") ON DELETE CASCADE,

              ""CustomerId"" integer NULL REFERENCES ""Customers""(""Id"") ON DELETE SET NULL,

              ""Label"" varchar(160) NOT NULL,

              ""CashierName"" varchar(128) NOT NULL DEFAULT 'Kasiyer',

              ""GlobalDiscountPercent"" numeric(5,2) NOT NULL DEFAULT 0,

              ""ItemsJson"" text NOT NULL DEFAULT '[]',

              ""ParkedAtUtc"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC'),

              ""ExpiresAtUtc"" timestamp with time zone NULL

            );

            CREATE INDEX IF NOT EXISTS ""IX_ParkedPosCarts_Warehouse_ParkedAt""

              ON ""ParkedPosCarts"" (""WarehouseId"", ""ParkedAtUtc"" DESC);



            CREATE INDEX IF NOT EXISTS ""IX_SalesOrders_Date_Status""

              ON ""SalesOrders"" (""Date"" DESC, ""Status"");



            -- F1A: Finans & Kasa 360 (FinancialAccounts, CashDayClosings, RecurringExpenses + CashTransactions ek kolonlar)

            CREATE TABLE IF NOT EXISTS ""FinancialAccounts"" (

              ""Id"" serial PRIMARY KEY,

              ""Name"" varchar(120) NOT NULL,

              ""AccountType"" varchar(32) NOT NULL DEFAULT 'Cash',

              ""Currency"" varchar(8) NOT NULL DEFAULT 'TRY',

              ""OpeningBalance"" numeric(18,2) NOT NULL DEFAULT 0,

              ""IsDefault"" boolean NOT NULL DEFAULT false,

              ""IsActive"" boolean NOT NULL DEFAULT true,

              ""CreatedAtUtc"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')

            );



            ALTER TABLE ""CashTransactions""

              ADD COLUMN IF NOT EXISTS ""AccountId"" integer NULL REFERENCES ""FinancialAccounts""(""Id"") ON DELETE SET NULL,

              ADD COLUMN IF NOT EXISTS ""ReversalOfId"" integer NULL REFERENCES ""CashTransactions""(""Id"") ON DELETE SET NULL,

              ADD COLUMN IF NOT EXISTS ""IsReversed"" boolean NOT NULL DEFAULT false,

              ADD COLUMN IF NOT EXISTS ""SourceModule"" varchar(48) NULL,

              ADD COLUMN IF NOT EXISTS ""SourceEntityId"" integer NULL;



            CREATE INDEX IF NOT EXISTS ""IX_CashTransactions_Date_Type""

              ON ""CashTransactions"" (""Date"" DESC, ""TransactionType"");

            CREATE INDEX IF NOT EXISTS ""IX_CashTransactions_Account_Date""

              ON ""CashTransactions"" (""AccountId"", ""Date"" DESC);



            CREATE TABLE IF NOT EXISTS ""CashDayClosings"" (

              ""Id"" serial PRIMARY KEY,

              ""ClosingDateLocal"" date NOT NULL,

              ""AccountId"" integer NULL REFERENCES ""FinancialAccounts""(""Id"") ON DELETE SET NULL,

              ""OpeningBalance"" numeric(18,2) NOT NULL DEFAULT 0,

              ""ExpectedCash"" numeric(18,2) NOT NULL DEFAULT 0,

              ""CountedCash"" numeric(18,2) NOT NULL DEFAULT 0,

              ""Variance"" numeric(18,2) NOT NULL DEFAULT 0,

              ""CardTotal"" numeric(18,2) NOT NULL DEFAULT 0,

              ""BankTotal"" numeric(18,2) NOT NULL DEFAULT 0,

              ""ExpenseTotal"" numeric(18,2) NOT NULL DEFAULT 0,

              ""Notes"" varchar(500) NULL,

              ""IsLocked"" boolean NOT NULL DEFAULT true,

              ""ClosedBy"" varchar(128) NOT NULL DEFAULT 'Sistem',

              ""ClosedAtUtc"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')

            );

            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_CashDayClosings_Date_Account""

              ON ""CashDayClosings"" (""ClosingDateLocal"", COALESCE(""AccountId"", 0));



            CREATE TABLE IF NOT EXISTS ""RecurringExpenses"" (

              ""Id"" serial PRIMARY KEY,

              ""Title"" varchar(160) NOT NULL,

              ""Category"" varchar(80) NOT NULL DEFAULT 'Genel',

              ""Amount"" numeric(18,2) NOT NULL DEFAULT 0,

              ""AccountId"" integer NULL REFERENCES ""FinancialAccounts""(""Id"") ON DELETE SET NULL,

              ""DayOfMonth"" integer NOT NULL DEFAULT 1,

              ""LastPostedDateUtc"" timestamp with time zone NULL,

              ""IsActive"" boolean NOT NULL DEFAULT true,

              ""CreatedBy"" varchar(128) NOT NULL DEFAULT 'Sistem',

              ""CreatedAtUtc"" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')

            );



            -- F1A: Idempotent 3 Varsayilan Hesap Seed

            INSERT INTO ""FinancialAccounts"" (""Name"", ""AccountType"", ""Currency"", ""OpeningBalance"", ""IsDefault"", ""IsActive"")

            SELECT v.""Name"", v.""AccountType"", 'TRY', 0, v.""IsDefault"", true

            FROM (VALUES

              ('Ana Nakit Kasa', 'Cash', true),

              ('Banka Hesabı', 'Bank', false),

              ('POS Hesabı', 'Pos', false)

            ) AS v(""Name"", ""AccountType"", ""IsDefault"")

            WHERE NOT EXISTS (SELECT 1 FROM ""FinancialAccounts"");



            -- F1A: Eski CashTransactions AccountId Backfill (Card*=4,7 -> POS; Transfer*=5,8 -> Bank; digerleri -> Ana Nakit Kasa)

            UPDATE ""CashTransactions"" ct

            SET ""AccountId"" = CASE

              WHEN ct.""TransactionType"" IN (4, 7) THEN COALESCE((SELECT ""Id"" FROM ""FinancialAccounts"" WHERE ""AccountType"" = 'Pos' ORDER BY ""Id"" LIMIT 1), (SELECT ""Id"" FROM ""FinancialAccounts"" WHERE ""IsDefault"" = true ORDER BY ""Id"" LIMIT 1))

              WHEN ct.""TransactionType"" IN (5, 8) THEN COALESCE((SELECT ""Id"" FROM ""FinancialAccounts"" WHERE ""AccountType"" = 'Bank' ORDER BY ""Id"" LIMIT 1), (SELECT ""Id"" FROM ""FinancialAccounts"" WHERE ""IsDefault"" = true ORDER BY ""Id"" LIMIT 1))

              ELSE (SELECT ""Id"" FROM ""FinancialAccounts"" WHERE ""IsDefault"" = true ORDER BY ""Id"" LIMIT 1)

            END

            WHERE ct.""AccountId"" IS NULL;

            -- S360-1A: Brand/Product/Supplier Logo Engine + Supplier Category Grouping + Supplier 360 Interactions & Reminders
            ALTER TABLE ""Brands""
              ADD COLUMN IF NOT EXISTS ""LogoPath"" varchar(500) NULL,
              ADD COLUMN IF NOT EXISTS ""LogoSha256"" varchar(64) NULL,
              ADD COLUMN IF NOT EXISTS ""Website"" varchar(300) NULL,
              ADD COLUMN IF NOT EXISTS ""IsActive"" boolean NOT NULL DEFAULT true,
              ADD COLUMN IF NOT EXISTS ""CreatedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc');

            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_Brands_Name_Lower""
              ON ""Brands"" (LOWER(BTRIM(""Name"")))
              WHERE ""Name"" IS NOT NULL AND BTRIM(""Name"") <> '';

            ALTER TABLE ""Products""
              ADD COLUMN IF NOT EXISTS ""LogoPath"" varchar(500) NULL;

            ALTER TABLE ""Suppliers""
              ADD COLUMN IF NOT EXISTS ""LogoPath"" varchar(500) NULL,
              ADD COLUMN IF NOT EXISTS ""LogoSha256"" varchar(64) NULL,
              ADD COLUMN IF NOT EXISTS ""SpecialtyCategoriesJson"" text NULL;

            ALTER TABLE ""SupplierDocuments""
              ADD COLUMN IF NOT EXISTS ""RelatedEntityType"" varchar(48) NULL,
              ADD COLUMN IF NOT EXISTS ""RelatedEntityId"" integer NULL,
              ADD COLUMN IF NOT EXISTS ""DocumentDateUtc"" timestamptz NULL,
              ADD COLUMN IF NOT EXISTS ""DocumentNumber"" varchar(80) NULL;

            CREATE TABLE IF NOT EXISTS ""SupplierInteractions"" (
              ""Id"" serial PRIMARY KEY,
              ""SupplierId"" integer NOT NULL REFERENCES ""Suppliers""(""Id"") ON DELETE CASCADE,
              ""ContactId"" integer NULL REFERENCES ""SupplierContacts""(""Id"") ON DELETE SET NULL,
              ""Channel"" varchar(32) NOT NULL DEFAULT 'Phone',
              ""Direction"" varchar(16) NOT NULL DEFAULT 'Outbound',
              ""Outcome"" varchar(32) NOT NULL DEFAULT 'Info',
              ""Subject"" varchar(200) NOT NULL DEFAULT '',
              ""Summary"" varchar(2000) NOT NULL DEFAULT '',
              ""PromisedDateUtc"" timestamptz NULL,
              ""RelatedEntityType"" varchar(48) NULL,
              ""RelatedEntityId"" integer NULL,
              ""CreatedBy"" varchar(128) NOT NULL DEFAULT '',
              ""CreatedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc')
            );
            CREATE INDEX IF NOT EXISTS ""IX_SupplierInteractions_Supplier_CreatedAtUtc""
              ON ""SupplierInteractions"" (""SupplierId"", ""CreatedAtUtc"" DESC);

            CREATE TABLE IF NOT EXISTS ""SupplierReminders"" (
              ""Id"" serial PRIMARY KEY,
              ""SupplierId"" integer NOT NULL REFERENCES ""Suppliers""(""Id"") ON DELETE CASCADE,
              ""ContactId"" integer NULL REFERENCES ""SupplierContacts""(""Id"") ON DELETE SET NULL,
              ""Title"" varchar(200) NOT NULL DEFAULT '',
              ""ReminderType"" varchar(32) NOT NULL DEFAULT 'CallBack',
              ""DueAtUtc"" timestamptz NOT NULL,
              ""Priority"" varchar(16) NOT NULL DEFAULT 'Normal',
              ""Notes"" varchar(1000) NULL,
              ""IsCompleted"" boolean NOT NULL DEFAULT false,
              ""CompletedAtUtc"" timestamptz NULL,
              ""CompletedBy"" varchar(128) NULL,
              ""CreatedBy"" varchar(128) NOT NULL DEFAULT '',
              ""CreatedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc')
            );
            CREATE INDEX IF NOT EXISTS ""IX_SupplierReminders_Completed_DueAtUtc""
              ON ""SupplierReminders"" (""IsCompleted"", ""DueAtUtc"");
            CREATE INDEX IF NOT EXISTS ""IX_SupplierReminders_Supplier_DueAtUtc""
              ON ""SupplierReminders"" (""SupplierId"", ""DueAtUtc"");

            -- IAM 360 U1A: Users güvenlik/limit kolonları, UserPermissionOverrides, UserSessions & SecurityStamp backfill
            ALTER TABLE ""Users""
              ADD COLUMN IF NOT EXISTS ""SecurityStamp"" varchar(64) NOT NULL DEFAULT '',
              ADD COLUMN IF NOT EXISTS ""FailedLoginCount"" integer NOT NULL DEFAULT 0,
              ADD COLUMN IF NOT EXISTS ""LockoutEndUtc"" timestamptz NULL,
              ADD COLUMN IF NOT EXISTS ""AvatarPath"" varchar(500) NULL,
              ADD COLUMN IF NOT EXISTS ""MaxDiscountPercent"" numeric(5,2) NULL,
              ADD COLUMN IF NOT EXISTS ""CanSellBelowCost"" boolean NOT NULL DEFAULT false,
              ADD COLUMN IF NOT EXISTS ""AllowedWarehouseIdsJson"" text NULL;

            UPDATE ""Users""
            SET ""SecurityStamp"" = md5(random()::text || ""Id""::text)
            WHERE ""SecurityStamp"" = '';

            CREATE TABLE IF NOT EXISTS ""UserPermissionOverrides"" (
              ""Id"" serial PRIMARY KEY,
              ""UserId"" integer NOT NULL REFERENCES ""Users""(""Id"") ON DELETE CASCADE,
              ""Permission"" varchar(64) NOT NULL,
              ""IsAllowed"" boolean NOT NULL,
              ""UpdatedBy"" varchar(128) NOT NULL DEFAULT '',
              ""UpdatedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc')
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_UserPermissionOverrides_User_Perm""
              ON ""UserPermissionOverrides"" (""UserId"", ""Permission"");

            CREATE TABLE IF NOT EXISTS ""UserSessions"" (
              ""Id"" bigserial PRIMARY KEY,
              ""UserId"" integer NOT NULL REFERENCES ""Users""(""Id"") ON DELETE CASCADE,
              ""SessionTokenHash"" varchar(64) NOT NULL,
              ""ClientType"" varchar(16) NOT NULL DEFAULT 'WPF',
              ""DeviceName"" varchar(128) NULL,
              ""IpAddress"" varchar(64) NULL,
              ""CreatedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),
              ""LastSeenAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),
              ""RevokedAtUtc"" timestamptz NULL,
              ""RevokedBy"" varchar(128) NULL
            );
            CREATE INDEX IF NOT EXISTS ""IX_UserSessions_User_Active""
              ON ""UserSessions"" (""UserId"", ""RevokedAtUtc"");

            -- Communications & Requests C1A: SLA/Conversion columns + Attachments table + Priority Queue indexes
            ALTER TABLE ""CustomerInteractions""
              ADD COLUMN IF NOT EXISTS ""SlaDueAtUtc"" timestamptz NULL,
              ADD COLUMN IF NOT EXISTS ""SlaWarnedAtUtc"" timestamptz NULL,
              ADD COLUMN IF NOT EXISTS ""SlaEscalatedAtUtc"" timestamptz NULL,
              ADD COLUMN IF NOT EXISTS ""ConvertedEntityType"" varchar(48) NULL,
              ADD COLUMN IF NOT EXISTS ""ConvertedEntityId"" integer NULL,
              ADD COLUMN IF NOT EXISTS ""ConvertedEntityNumber"" varchar(80) NULL,
              ADD COLUMN IF NOT EXISTS ""IsArchived"" boolean NOT NULL DEFAULT false,
              ADD COLUMN IF NOT EXISTS ""IdempotencyKey"" uuid NULL;

            CREATE UNIQUE INDEX IF NOT EXISTS ""UX_CustomerInteractions_IdempotencyKey""
              ON ""CustomerInteractions"" (""IdempotencyKey"") WHERE ""IdempotencyKey"" IS NOT NULL;

            CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_NormalizedPhone""
              ON ""CustomerInteractions"" (""NormalizedPhone"");

            CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_Queue_Priority""
              ON ""CustomerInteractions"" (""IsActive"", ""IsArchived"", ""Status"", ""Priority"", ""SlaDueAtUtc"");

            CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_SlaMonitor""
              ON ""CustomerInteractions"" (""SlaDueAtUtc"")
              WHERE ""IsActive"" = true AND ""IsArchived"" = false AND ""SlaEscalatedAtUtc"" IS NULL;

            CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_Assigned_Status""
              ON ""CustomerInteractions"" (""AssignedToUserId"", ""Status"", ""FollowUpDate"");

            CREATE TABLE IF NOT EXISTS ""CustomerInteractionAttachments"" (
              ""Id"" bigserial PRIMARY KEY,
              ""InteractionId"" integer NOT NULL REFERENCES ""CustomerInteractions""(""Id"") ON DELETE CASCADE,
              ""FileName"" varchar(260) NOT NULL,
              ""RelativePath"" varchar(500) NOT NULL,
              ""MimeType"" varchar(100) NOT NULL DEFAULT 'application/octet-stream',
              ""SizeBytes"" bigint NOT NULL DEFAULT 0,
              ""Sha256"" varchar(64) NOT NULL DEFAULT '',
              ""UploadedBy"" varchar(128) NOT NULL DEFAULT '',
              ""UploadedAtUtc"" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),
              ""IsDeleted"" boolean NOT NULL DEFAULT false
            );
            CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractionAttachments_InteractionId""
              ON ""CustomerInteractionAttachments"" (""InteractionId"") WHERE ""IsDeleted"" = false;";
        await dbContext.Database.ExecuteSqlRawAsync(sql, cancellationToken);
    }

    private static string GenerateTemporaryPassword()
    {
        const string uppercase = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        const string lowercase = "abcdefghijkmnopqrstuvwxyz";
        const string digits = "23456789";
        const string symbols = "!@#$%";
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%";
        var characters = new char[16];
        for (var i = 0; i < characters.Length; i++)
            characters[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];

        characters[0] = uppercase[RandomNumberGenerator.GetInt32(uppercase.Length)];
        characters[1] = lowercase[RandomNumberGenerator.GetInt32(lowercase.Length)];
        characters[2] = digits[RandomNumberGenerator.GetInt32(digits.Length)];
        characters[3] = symbols[RandomNumberGenerator.GetInt32(symbols.Length)];
        RandomNumberGenerator.Shuffle<char>(characters.AsSpan());
        return new string(characters);
    }
}
