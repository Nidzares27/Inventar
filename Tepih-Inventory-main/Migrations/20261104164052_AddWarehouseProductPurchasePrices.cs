using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehouseProductPurchasePrices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "WarehouseProductPurchasePrices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Warehouse = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ProductNumber = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ProductName = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    PurchasePrice = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarehouseProductPurchasePrices", x => x.Id);
                    table.CheckConstraint("CK_WarehouseProductPurchasePrices_Warehouse", "[Warehouse] IN (N'Kašmir', N'Nagrada')");
                });

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseProductPurchasePrices_Warehouse_ProductNumber_ProductName",
                table: "WarehouseProductPurchasePrices",
                columns: new[] { "Warehouse", "ProductNumber", "ProductName" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WarehouseProductPurchasePrices");
        }
    }
}
