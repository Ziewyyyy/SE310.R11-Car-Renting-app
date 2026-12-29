using System;
using CarRentalAPI.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CarRentalAPI.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261229110000_AddPickupAppointment")]
public partial class AddPickupAppointment : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<DateTime>("PickupAppointmentAt", "Bookings", type: "timestamp with time zone", nullable: true);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn("PickupAppointmentAt", "Bookings");
}
