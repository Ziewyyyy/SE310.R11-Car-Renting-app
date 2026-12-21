using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarRentalAPI.Migrations
{
    public partial class UpgradeCarReviews : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // PostgreSQL: do not fail if a column was already created manually.
            migrationBuilder.Sql("""
                ALTER TABLE "Reviews"
                    ADD COLUMN IF NOT EXISTS "AdminReply" text NOT NULL DEFAULT '',
                    ADD COLUMN IF NOT EXISTS "BookingId" uuid NULL,
                    ADD COLUMN IF NOT EXISTS "RepliedAt" timestamp with time zone NULL,
                    ADD COLUMN IF NOT EXISTS "Status" text NOT NULL DEFAULT '';
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Intentionally non-destructive: some columns may have existed before
            // this migration. Dropping them could destroy existing review data.
            // If rollback is required, inspect the schema and remove only columns
            // known to have been created by this migration.
        }
    }
}
