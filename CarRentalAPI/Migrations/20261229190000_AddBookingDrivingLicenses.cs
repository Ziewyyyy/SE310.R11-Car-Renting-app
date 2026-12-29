using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarRentalAPI.Migrations;

public partial class AddBookingDrivingLicenses : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BookingDrivingLicenses",
            columns: table => new
            {
                BookingId = table.Column<Guid>(type: "uuid", nullable: false),
                FileName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                ContentType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Content = table.Column<byte[]>(type: "bytea", nullable: false),
                UploadedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BookingDrivingLicenses", x => x.BookingId);
                table.ForeignKey("FK_BookingDrivingLicenses_Bookings_BookingId",
                    x => x.BookingId, "Bookings", "Id", onDelete: ReferentialAction.Cascade);
            });

        // Supabase can expose public tables through PostgREST. Keep this table
        // accessible only to the trusted backend DB role (normally the table owner).
        // Role checks also make the migration usable on local PostgreSQL.
        migrationBuilder.Sql("""
            ALTER TABLE public."BookingDrivingLicenses" ENABLE ROW LEVEL SECURITY;
            REVOKE ALL ON TABLE public."BookingDrivingLicenses" FROM PUBLIC;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'anon') THEN
                    REVOKE ALL ON TABLE public."BookingDrivingLicenses" FROM anon;
                END IF;
                IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'authenticated') THEN
                    REVOKE ALL ON TABLE public."BookingDrivingLicenses" FROM authenticated;
                END IF;
                IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'service_role') THEN
                    REVOKE ALL ON TABLE public."BookingDrivingLicenses" FROM service_role;
                END IF;
            END; $$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("BookingDrivingLicenses");
    }
}
