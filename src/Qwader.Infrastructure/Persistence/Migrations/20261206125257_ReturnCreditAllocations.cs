using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Qwader.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReturnCreditAllocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReturnCreditAllocations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CustomerId = table.Column<int>(type: "int", nullable: false),
                    SourceSaleInvoiceId = table.Column<int>(type: "int", nullable: false),
                    SaleInvoiceId = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReturnCreditAllocations", x => x.Id);
                    table.CheckConstraint("CK_ReturnCreditAllocations_Amount", "[Amount] > 0");
                    table.ForeignKey(
                        name: "FK_ReturnCreditAllocations_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnCreditAllocations_SaleInvoices_SaleInvoiceId",
                        column: x => x.SaleInvoiceId,
                        principalTable: "SaleInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReturnCreditAllocations_SaleInvoices_SourceSaleInvoiceId",
                        column: x => x.SourceSaleInvoiceId,
                        principalTable: "SaleInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReturnCreditAllocations_CustomerId",
                table: "ReturnCreditAllocations",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnCreditAllocations_SaleInvoiceId",
                table: "ReturnCreditAllocations",
                column: "SaleInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_ReturnCreditAllocations_SourceSaleInvoiceId",
                table: "ReturnCreditAllocations",
                column: "SourceSaleInvoiceId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReturnCreditAllocations");
        }
    }
}
