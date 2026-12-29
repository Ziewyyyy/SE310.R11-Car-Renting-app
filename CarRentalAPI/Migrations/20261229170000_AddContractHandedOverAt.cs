using CarRentalAPI.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CarRentalAPI.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261229170000_AddContractHandedOverAt")]
public partial class AddContractHandedOverAt : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "HandedOverAt", table: "Contracts",
            type: "timestamp with time zone", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "HandedOverAt", table: "Contracts");
    }
}
