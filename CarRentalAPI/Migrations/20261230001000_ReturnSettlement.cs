using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarRentalAPI.Migrations
{
    public partial class ReturnSettlement : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(name: "ReturnCarStatus", table: "CarHandoverRecords", type: "text", nullable: true);
            migrationBuilder.AddColumn<DateTime>(name: "SettlementCompletedAt", table: "CarHandoverRecords", type: "timestamp with time zone", nullable: true);
            migrationBuilder.AddColumn<decimal>(name: "SettlementRefundAmount", table: "CarHandoverRecords", type: "numeric(18,2)", precision: 18, scale: 2, nullable: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "ReturnCarStatus", table: "CarHandoverRecords");
            migrationBuilder.DropColumn(name: "SettlementCompletedAt", table: "CarHandoverRecords");
            migrationBuilder.DropColumn(name: "SettlementRefundAmount", table: "CarHandoverRecords");
        }
    }
}
