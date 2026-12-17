using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerProductRefunds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CustomerProductRefunds",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    TepihId = table.Column<int>(type: "int", nullable: false),
                    CustomerFullName = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ReturnedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Quantity = table.Column<int>(type: "int", nullable: false),
                    RefundAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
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
                    table.PrimaryKey("PK_CustomerProductRefunds", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CustomerProductRefunds_Tepisi_TepihId",
                        column: x => x.TepihId,
                        principalTable: "Tepisi",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerProductRefunds_CustomerFullName_ReturnedAt",
                table: "CustomerProductRefunds",
                columns: new[] { "CustomerFullName", "ReturnedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CustomerProductRefunds_TepihId_ReturnedAt",
                table: "CustomerProductRefunds",
                columns: new[] { "TepihId", "ReturnedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustomerProductRefunds");
        }
    }
}
