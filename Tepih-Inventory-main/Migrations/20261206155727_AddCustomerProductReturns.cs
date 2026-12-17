using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerProductReturns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CustomerProductReturns",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ReturnBatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TepihId = table.Column<int>(type: "int", nullable: true),
                    SourceSaleId = table.Column<int>(type: "int", nullable: true),
                    SourceSaleTime = table.Column<DateTime>(type: "datetime2", nullable: true),
                    IsIndependentRefund = table.Column<bool>(type: "bit", nullable: false),
                    CustomerFullName = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ReturnedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReturnedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    ReturnedValue = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    Price = table.Column<decimal>(type: "decimal(18,4)", nullable: false),
                    Rabat = table.Column<decimal>(type: "decimal(5,2)", precision: 5, scale: 2, nullable: false),
                    Warehouse = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    ProductNumber = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ProductName = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ProductModel = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    ProductColor = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    PerM2 = table.Column<bool>(type: "bit", nullable: false),
                    PoMjeri = table.Column<bool>(type: "bit", nullable: false),
                    Width = table.Column<int>(type: "int", nullable: true),
                    Length = table.Column<int>(type: "int", nullable: true),
                    ConsumedLength = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerProductReturns", x => x.Id);
                });

            // Independent refunds predate the return-history table. Preserve those existing
            // records so the new admin view starts with the refund history already in the app.
            migrationBuilder.Sql("""
                INSERT INTO [CustomerProductReturns]
                    ([ReturnBatchId], [TepihId], [SourceSaleId], [SourceSaleTime], [IsIndependentRefund],
                     [CustomerFullName], [ReturnedAt], [ReturnedBy], [Quantity], [ReturnedValue],
                     [Price], [Rabat], [Warehouse], [ProductNumber], [ProductName], [ProductModel],
                     [ProductColor], [PerM2], [PoMjeri], [Width], [Length], [ConsumedLength])
                SELECT NEWID(), [TepihId], NULL, NULL, CAST(1 AS bit),
                       [CustomerFullName], [ReturnedAt], NULL, [Quantity], [RefundAmount],
                       [Price], [Rabat], [Warehouse], [ProductNumber], [ProductName], [ProductModel],
                       [ProductColor], [PerM2], [PoMjeri], [Width], [Length], [ConsumedLength]
                FROM [CustomerProductRefunds];
                """);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerProductReturns_ReturnBatchId",
                table: "CustomerProductReturns",
                column: "ReturnBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerProductReturns_ReturnedAt_CustomerFullName",
                table: "CustomerProductReturns",
                columns: new[] { "ReturnedAt", "CustomerFullName" });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerProductReturns_SourceSaleId",
                table: "CustomerProductReturns",
                column: "SourceSaleId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustomerProductReturns");
        }
    }
}
