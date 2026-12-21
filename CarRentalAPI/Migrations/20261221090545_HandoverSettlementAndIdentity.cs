using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarRentalAPI.Migrations
{
    /// <inheritdoc />
    public partial class HandoverSettlementAndIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProtectedCitizenId",
                table: "Users",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResolutionEvidence",
                table: "Refunds",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VnPayCreatedDate",
                table: "Payments",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VnPayTransactionNo",
                table: "Payments",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DamageFee",
                table: "CarHandoverRecords",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "LateFee",
                table: "CarHandoverRecords",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "HandoverPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    HandoverId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<string>(type: "text", nullable: false),
                    ContentType = table.Column<string>(type: "text", nullable: false),
                    Content = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HandoverPhotos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_HandoverPhotos_CarHandoverRecords_HandoverId",
                        column: x => x.HandoverId,
                        principalTable: "CarHandoverRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_HandoverPhotos_HandoverId_Position",
                table: "HandoverPhotos",
                columns: new[] { "HandoverId", "Position" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HandoverPhotos");

            migrationBuilder.DropColumn(
                name: "ProtectedCitizenId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ResolutionEvidence",
                table: "Refunds");

            migrationBuilder.DropColumn(
                name: "VnPayCreatedDate",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "VnPayTransactionNo",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "DamageFee",
                table: "CarHandoverRecords");

            migrationBuilder.DropColumn(
                name: "LateFee",
                table: "CarHandoverRecords");
        }
    }
}
