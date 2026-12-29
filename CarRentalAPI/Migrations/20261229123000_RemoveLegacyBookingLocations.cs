using CarRentalAPI.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CarRentalAPI.Migrations;

/// <summary>
/// Removes legacy per-booking pickup and return location columns.
/// Uses IF EXISTS so it is safe when applied to databases where the
/// legacy columns were already removed or never existed.
/// </summary>
[DbContext(typeof(AppDbContext))]
[Migration("20261229123000_RemoveLegacyBookingLocations")]
public sealed class RemoveLegacyBookingLocations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE public."Bookings"
                DROP COLUMN IF EXISTS "PickupLocation",
                DROP COLUMN IF EXISTS "ReturnLocation";
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Previous location values cannot be restored after Up.
        // Add nullable columns on rollback without inventing values.
        migrationBuilder.Sql("""
            ALTER TABLE public."Bookings"
                ADD COLUMN IF NOT EXISTS "PickupLocation" text NULL,
                ADD COLUMN IF NOT EXISTS "ReturnLocation" text NULL;
            """);
    }
}
