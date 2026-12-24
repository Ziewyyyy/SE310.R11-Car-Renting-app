using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarRentalAPI.Migrations;

public partial class ReturnAppointmentAndVnPayExpiry : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(name: "ReturnAppointmentAt", table: "Bookings",
            type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<DateTime>(name: "VnPayExpiresAt", table: "Payments",
            type: "timestamp with time zone", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ReturnAppointmentAt", table: "Bookings");
        migrationBuilder.DropColumn(name: "VnPayExpiresAt", table: "Payments");
    }
}
