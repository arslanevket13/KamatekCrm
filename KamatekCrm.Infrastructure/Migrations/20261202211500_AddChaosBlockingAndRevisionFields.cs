using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KamatekCrm.Infrastructure.Migrations
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261202211500_AddChaosBlockingAndRevisionFields")]
    public partial class AddChaosBlockingAndRevisionFields : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                ALTER TABLE ""ServiceJobs"" ADD COLUMN IF NOT EXISTS ""BlockReason"" character varying(500) NULL;
                ALTER TABLE ""ServiceJobs"" ADD COLUMN IF NOT EXISTS ""BlockedStateCode"" character varying(80) NULL;
                ALTER TABLE ""ServiceJobs"" ADD COLUMN IF NOT EXISTS ""BlockedSupplierId"" integer NULL;
                ALTER TABLE ""ServiceJobs"" ADD COLUMN IF NOT EXISTS ""BlockedProductId"" integer NULL;

                CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_BlockedProductId""
                    ON ""ServiceJobs"" (""BlockedProductId"")
                    WHERE ""BlockedProductId"" IS NOT NULL;

                CREATE INDEX IF NOT EXISTS ""IX_ServiceJobs_BlockedStateCode""
                    ON ""ServiceJobs"" (""BlockedStateCode"")
                    WHERE ""BlockedStateCode"" IS NOT NULL;

                ALTER TABLE ""Quotes"" ADD COLUMN IF NOT EXISTS ""RevisionNumber"" integer NOT NULL DEFAULT 1;
                ALTER TABLE ""Quotes"" ADD COLUMN IF NOT EXISTS ""ParentQuoteId"" integer NULL;

                CREATE INDEX IF NOT EXISTS ""IX_Quotes_ParentQuoteId""
                    ON ""Quotes"" (""ParentQuoteId"")
                    WHERE ""ParentQuoteId"" IS NOT NULL;
            ");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                DROP INDEX IF EXISTS ""IX_Quotes_ParentQuoteId"";
                ALTER TABLE ""Quotes"" DROP COLUMN IF EXISTS ""ParentQuoteId"";
                ALTER TABLE ""Quotes"" DROP COLUMN IF EXISTS ""RevisionNumber"";

                DROP INDEX IF EXISTS ""IX_ServiceJobs_BlockedStateCode"";
                DROP INDEX IF EXISTS ""IX_ServiceJobs_BlockedProductId"";
                ALTER TABLE ""ServiceJobs"" DROP COLUMN IF EXISTS ""BlockedProductId"";
                ALTER TABLE ""ServiceJobs"" DROP COLUMN IF EXISTS ""BlockedSupplierId"";
                ALTER TABLE ""ServiceJobs"" DROP COLUMN IF EXISTS ""BlockedStateCode"";
                ALTER TABLE ""ServiceJobs"" DROP COLUMN IF EXISTS ""BlockReason"";
            ");
        }
    }
}
