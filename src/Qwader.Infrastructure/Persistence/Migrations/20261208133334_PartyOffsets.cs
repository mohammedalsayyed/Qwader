using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qwader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PartyOffsets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CustomerId",
                table: "Suppliers",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PartyOffsets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Number = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    Date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CustomerId = table.Column<int>(type: "int", nullable: false),
                    SupplierId = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    VoidedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    VoidedById = table.Column<int>(type: "int", nullable: true),
                    VoidReason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedById = table.Column<int>(type: "int", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedById = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PartyOffsets", x => x.Id);
                    table.CheckConstraint("CK_PartyOffsets_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_PartyOffsets_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PartyOffsets_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OffsetAllocations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    PartyOffsetId = table.Column<int>(type: "int", nullable: false),
                    CustomerId = table.Column<int>(type: "int", nullable: false),
                    SaleInvoiceId = table.Column<int>(type: "int", nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OffsetAllocations", x => x.Id);
                    table.CheckConstraint("CK_OffsetAllocations_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_OffsetAllocations_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OffsetAllocations_PartyOffsets_PartyOffsetId",
                        column: x => x.PartyOffsetId,
                        principalTable: "PartyOffsets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OffsetAllocations_SaleInvoices_SaleInvoiceId",
                        column: x => x.SaleInvoiceId,
                        principalTable: "SaleInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Suppliers_CustomerId",
                table: "Suppliers",
                column: "CustomerId",
                unique: true,
                filter: "[CustomerId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OffsetAllocations_CustomerId",
                table: "OffsetAllocations",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_OffsetAllocations_PartyOffsetId",
                table: "OffsetAllocations",
                column: "PartyOffsetId");

            migrationBuilder.CreateIndex(
                name: "IX_OffsetAllocations_SaleInvoiceId",
                table: "OffsetAllocations",
                column: "SaleInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_PartyOffsets_CustomerId",
                table: "PartyOffsets",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_PartyOffsets_Date",
                table: "PartyOffsets",
                column: "Date");

            migrationBuilder.CreateIndex(
                name: "IX_PartyOffsets_Number",
                table: "PartyOffsets",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PartyOffsets_SupplierId",
                table: "PartyOffsets",
                column: "SupplierId");

            migrationBuilder.AddForeignKey(
                name: "FK_Suppliers_Customers_CustomerId",
                table: "Suppliers",
                column: "CustomerId",
                principalTable: "Customers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Suppliers_Customers_CustomerId",
                table: "Suppliers");

            migrationBuilder.DropTable(
                name: "OffsetAllocations");

            migrationBuilder.DropTable(
                name: "PartyOffsets");

            migrationBuilder.DropIndex(
                name: "IX_Suppliers_CustomerId",
                table: "Suppliers");

            migrationBuilder.DropColumn(
                name: "CustomerId",
                table: "Suppliers");
        }
    }
}
