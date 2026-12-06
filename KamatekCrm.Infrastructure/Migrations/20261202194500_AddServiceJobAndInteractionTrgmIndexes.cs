using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KamatekCrm.Infrastructure.Migrations
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261202194500_AddServiceJobAndInteractionTrgmIndexes")]
    public partial class AddServiceJobAndInteractionTrgmIndexes : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                CREATE EXTENSION IF NOT EXISTS pg_trgm;

                -- Ürün ve müşteri aramaları: önceki migration ile aynı isimler, idempotent şekilde yeniden doğrulanır
                CREATE INDEX IF NOT EXISTS ""IX_Products_ProductName_Trgm"" ON ""Products"" USING gin (""ProductName"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_Products_SKU_Trgm"" ON ""Products"" USING gin (""SKU"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_Products_Barcode_Trgm"" ON ""Products"" USING gin (""Barcode"" gin_trgm_ops);

                CREATE INDEX IF NOT EXISTS ""IX_Customers_FullName_Trgm"" ON ""Customers"" USING gin (""FullName"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_Customers_PhoneNumber_Trgm"" ON ""Customers"" USING gin (""PhoneNumber"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_Customers_CompanyName_Trgm"" ON ""Customers"" USING gin (""CompanyName"" gin_trgm_ops);

                -- Servis iş emri aramaları (GIN trigram)
                CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_Description_Trgm"" ON ""ServiceJobs"" USING gin (""Description"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_SerialNumber_Trgm"" ON ""ServiceJobs"" USING gin (""SerialNumber"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_DeviceBrand_Trgm"" ON ""ServiceJobs"" USING gin (""DeviceBrand"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_DeviceModel_Trgm"" ON ""ServiceJobs"" USING gin (""DeviceModel"" gin_trgm_ops);

                -- JobCode sütunu bazı kurulumlarda bulunmayabilir; güvenli guard
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM information_schema.columns
                        WHERE table_schema = 'public'
                          AND table_name = 'ServiceJobs'
                          AND column_name = 'JobCode'
                    ) THEN
                        CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_JobCode_Trgm"" ON ""ServiceJobs"" USING gin (""JobCode"" gin_trgm_ops);
                    END IF;
                END $$;

                -- Müşteri görüşmeleri / etkileşim aramaları (GIN trigram)
                CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_Subject_Trgm"" ON ""CustomerInteractions"" USING gin (""Subject"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_Summary_Trgm"" ON ""CustomerInteractions"" USING gin (""Summary"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_CallerName_Trgm"" ON ""CustomerInteractions"" USING gin (""CallerName"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_CallerPhone_Trgm"" ON ""CustomerInteractions"" USING gin (""CallerPhone"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_CustomerName_Trgm"" ON ""CustomerInteractions"" USING gin (""CustomerName"" gin_trgm_ops);
                CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_DetailedNotes_Trgm"" ON ""CustomerInteractions"" USING gin (""DetailedNotes"" gin_trgm_ops);

                -- Keyset pagination kompozit B-Tree indexleri (CreatedDate DESC, Id DESC)

                -- Customers: tarih sütununun tam adı (CreatedDate / CreatedAt) güvenli biçimde tespit edilir
                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_schema = 'public' AND table_name = 'Customers' AND column_name = 'CreatedDate'
                    ) THEN
                        CREATE INDEX IF NOT EXISTS ""IX_Customers_CreatedDate_Id_Keyset"" ON ""Customers"" (""CreatedDate"" DESC, ""Id"" DESC);
                    ELSIF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_schema = 'public' AND table_name = 'Customers' AND column_name = 'CreatedAt'
                    ) THEN
                        CREATE INDEX IF NOT EXISTS ""IX_Customers_CreatedAt_Id_Keyset"" ON ""Customers"" (""CreatedAt"" DESC, ""Id"" DESC);
                    END IF;
                END $$;

                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_schema = 'public' AND table_name = 'ServiceJobs' AND column_name = 'CreatedDate'
                    ) THEN
                        CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_CreatedDate_Id_Keyset"" ON ""ServiceJobs"" (""CreatedDate"" DESC, ""Id"" DESC);
                    ELSIF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_schema = 'public' AND table_name = 'ServiceJobs' AND column_name = 'CreatedAt'
                    ) THEN
                        CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_CreatedAt_Id_Keyset"" ON ""ServiceJobs"" (""CreatedAt"" DESC, ""Id"" DESC);
                    END IF;
                END $$;

                DO $$
                BEGIN
                    IF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_schema = 'public' AND table_name = 'CustomerInteractions' AND column_name = 'CreatedDate'
                    ) THEN
                        CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_CreatedDate_Id_Keyset"" ON ""CustomerInteractions"" (""CreatedDate"" DESC, ""Id"" DESC);
                    ELSIF EXISTS (
                        SELECT 1 FROM information_schema.columns
                        WHERE table_schema = 'public' AND table_name = 'CustomerInteractions' AND column_name = 'CreatedAt'
                    ) THEN
                        CREATE INDEX IF NOT EXISTS ""IX_CustomerInteractions_CreatedAt_Id_Keyset"" ON ""CustomerInteractions"" (""CreatedAt"" DESC, ""Id"" DESC);
                    END IF;
                END $$;

                CREATE INDEX IF NOT EXISTS ""IX_Products_Id_Keyset"" ON ""Products"" (""Id"" DESC);
            ");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Not: Products/Customers trigram indexleri 20261201194000_AddKeysetTrgmAndSavedViews migration'ına aittir,
            // bu migration'ın Down'ında silinmez (önceki migration state'i korunur).
            migrationBuilder.Sql(@"
                DROP INDEX IF EXISTS ""IX_Products_Id_Keyset"";

                DROP INDEX IF EXISTS ""IX_CustomerInteractions_CreatedDate_Id_Keyset"";
                DROP INDEX IF EXISTS ""IX_CustomerInteractions_CreatedAt_Id_Keyset"";
                DROP INDEX IF EXISTS ""IX_ServiceJobs_CreatedDate_Id_Keyset"";
                DROP INDEX IF EXISTS ""IX_ServiceJobs_CreatedAt_Id_Keyset"";
                DROP INDEX IF EXISTS ""IX_Customers_CreatedDate_Id_Keyset"";
                DROP INDEX IF EXISTS ""IX_Customers_CreatedAt_Id_Keyset"";

                DROP INDEX IF EXISTS ""IX_CustomerInteractions_DetailedNotes_Trgm"";
                DROP INDEX IF EXISTS ""IX_CustomerInteractions_CustomerName_Trgm"";
                DROP INDEX IF EXISTS ""IX_CustomerInteractions_CallerPhone_Trgm"";
                DROP INDEX IF EXISTS ""IX_CustomerInteractions_CallerName_Trgm"";
                DROP INDEX IF EXISTS ""IX_CustomerInteractions_Summary_Trgm"";
                DROP INDEX IF EXISTS ""IX_CustomerInteractions_Subject_Trgm"";

                DROP INDEX IF EXISTS ""IX_ServiceJobs_JobCode_Trgm"";
                DROP INDEX IF EXISTS ""IX_ServiceJobs_DeviceModel_Trgm"";
                DROP INDEX IF EXISTS ""IX_ServiceJobs_DeviceBrand_Trgm"";
                DROP INDEX IF EXISTS ""IX_ServiceJobs_SerialNumber_Trgm"";
                DROP INDEX IF EXISTS ""IX_ServiceJobs_Description_Trgm"";
            ");
        }
    }
}
