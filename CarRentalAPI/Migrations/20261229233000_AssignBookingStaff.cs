using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarRentalAPI.Migrations
{
    public partial class AssignBookingStaff : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AssignedStaffId", table: "Bookings", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(
                name: "BookingId", table: "SupportRequests", type: "uuid", nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_AssignedStaffId", table: "Bookings", column: "AssignedStaffId");
            migrationBuilder.CreateIndex(
                name: "IX_SupportRequests_BookingId", table: "SupportRequests", column: "BookingId");

            migrationBuilder.AddForeignKey(
                name: "FK_Bookings_Users_AssignedStaffId",
                table: "Bookings", column: "AssignedStaffId",
                principalTable: "Users", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(
                name: "FK_SupportRequests_Bookings_BookingId",
                table: "SupportRequests", column: "BookingId",
                principalTable: "Bookings", principalColumn: "Id", onDelete: ReferentialAction.Restrict);

            // Old versions did not store who confirmed a booking. Do not infer
            // responsibility from the last person who handled a payment or inspection.
            // Admin assigns these legacy bookings explicitly. Link old open tickets
            // only when they have exactly one unambiguous ongoing booking.
            migrationBuilder.Sql("""
                WITH ongoing AS (
                    SELECT "Id", "CustomerId", count(*) OVER (PARTITION BY "CustomerId") AS total
                    FROM "Bookings"
                    WHERE "Status" IN ('Pending', 'Confirmed', 'Active', 'InProgress', 'ReturnRequested')
                )
                UPDATE "SupportRequests" s
                SET "BookingId" = b."Id"
                FROM ongoing b
                WHERE s."CustomerId" = b."CustomerId" AND b.total = 1
                  AND s."Status" <> 'Closed' AND s."BookingId" IS NULL;
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(name: "FK_SupportRequests_Bookings_BookingId", table: "SupportRequests");
            migrationBuilder.DropForeignKey(name: "FK_Bookings_Users_AssignedStaffId", table: "Bookings");
            migrationBuilder.DropIndex(name: "IX_SupportRequests_BookingId", table: "SupportRequests");
            migrationBuilder.DropIndex(name: "IX_Bookings_AssignedStaffId", table: "Bookings");
            migrationBuilder.DropColumn(name: "BookingId", table: "SupportRequests");
            migrationBuilder.DropColumn(name: "AssignedStaffId", table: "Bookings");
        }
    }
}
