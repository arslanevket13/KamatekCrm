using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KamatekCrm.Infrastructure.Migrations
{
    [DbContext(typeof(AppDbContext))]
    [Migration("20261129164500_AddPhase11CRichDebtLedger")]
    public partial class AddPhase11CRichDebtLedger : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                ALTER TABLE ""Transactions"" ADD COLUMN IF NOT EXISTS ""ServiceJobId"" integer NULL;
                ALTER TABLE ""Transactions"" ADD COLUMN IF NOT EXISTS ""QuoteId"" integer NULL;
                ALTER TABLE ""Transactions"" ADD COLUMN IF NOT EXISTS ""InvoiceNo"" character varying(64) NULL;
                ALTER TABLE ""Transactions"" ADD COLUMN IF NOT EXISTS ""DueDateUtc"" timestamp with time zone NULL;
                ALTER TABLE ""Transactions"" ADD COLUMN IF NOT EXISTS ""PaymentMethod"" integer NULL;
                ALTER TABLE ""Transactions"" ADD COLUMN IF NOT EXISTS ""RemainingAmount"" numeric(18,2) NOT NULL DEFAULT 0;
                ALTER TABLE ""Transactions"" ADD COLUMN IF NOT EXISTS ""RecordedByUser"" character varying(128) NULL;
                ALTER TABLE ""Transactions"" ADD COLUMN IF NOT EXISTS ""DetailedNote"" text NULL;

                CREATE INDEX IF NOT EXISTS ""IX_Transactions_ServiceJobId"" ON ""Transactions"" (""ServiceJobId"");
                CREATE INDEX IF NOT EXISTS ""IX_Transactions_DueDateUtc"" ON ""Transactions"" (""DueDateUtc"");

                DO $$
                BEGIN
                    IF NOT EXISTS (
                        SELECT 1 FROM pg_constraint WHERE conname = 'FK_Transactions_ServiceJobs_ServiceJobId'
                    ) THEN
                        ALTER TABLE ""Transactions""
                            ADD CONSTRAINT ""FK_Transactions_ServiceJobs_ServiceJobId""
                            FOREIGN KEY (""ServiceJobId"") REFERENCES ""ServiceJobs"" (""Id"") ON DELETE SET NULL;
                    END IF;
                END $$;
            ");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(@"
                ALTER TABLE ""Transactions"" DROP CONSTRAINT IF EXISTS ""FK_Transactions_ServiceJobs_ServiceJobId"";
                DROP INDEX IF EXISTS ""IX_Transactions_DueDateUtc"";
                DROP INDEX IF EXISTS ""IX_Transactions_ServiceJobId"";

                ALTER TABLE ""Transactions"" DROP COLUMN IF EXISTS ""DetailedNote"";
                ALTER TABLE ""Transactions"" DROP COLUMN IF EXISTS ""RecordedByUser"";
                ALTER TABLE ""Transactions"" DROP COLUMN IF EXISTS ""RemainingAmount"";
                ALTER TABLE ""Transactions"" DROP COLUMN IF EXISTS ""PaymentMethod"";
                ALTER TABLE ""Transactions"" DROP COLUMN IF EXISTS ""DueDateUtc"";
                ALTER TABLE ""Transactions"" DROP COLUMN IF EXISTS ""InvoiceNo"";
                ALTER TABLE ""Transactions"" DROP COLUMN IF EXISTS ""QuoteId"";
                ALTER TABLE ""Transactions"" DROP COLUMN IF EXISTS ""ServiceJobId"";
            ");
        }
    }
}
