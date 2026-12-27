using Microsoft.EntityFrameworkCore.Migrations;

namespace CarRentalAPI.Migrations;

public partial class AddCarUsagePurposes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string[]>(name: "UsagePurposes", table: "Cars", type: "text[]", nullable: false, defaultValue: System.Array.Empty<string>());
    }
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "UsagePurposes", table: "Cars");
    }
}
