using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CarRentalAPI.Migrations;

public partial class AddBookingContractDocuments : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BookingContractDocuments",
            columns: table => new
            {
                BookingId = table.Column<Guid>(type: "uuid", nullable: false),
                ContractId = table.Column<Guid>(type: "uuid", nullable: false),
                ExportedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ExportedBy = table.Column<Guid>(type: "uuid", nullable: false),
                Draft = table.Column<byte[]>(type: "bytea", nullable: false),
                SignedPdf = table.Column<byte[]>(type: "bytea", nullable: true),
                UploadedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UploadedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BookingContractDocuments", x => x.BookingId);
                table.ForeignKey("FK_BookingContractDocuments_Bookings_BookingId",
                    x => x.BookingId, "Bookings", "Id", onDelete: ReferentialAction.Cascade);
            });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable("BookingContractDocuments");
    }
}
