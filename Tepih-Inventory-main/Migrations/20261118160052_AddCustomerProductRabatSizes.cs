using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerProductRabatSizes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CustomerProductRabats_CustomerFullName_ProductNumber_ProductName",
                table: "CustomerProductRabats");

            migrationBuilder.AddColumn<string>(
                name: "ProductSize",
                table: "CustomerProductRabats",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerProductRabats_CustomerFullName_ProductNumber_ProductName_ProductSize",
                table: "CustomerProductRabats",
                columns: new[] { "CustomerFullName", "ProductNumber", "ProductName", "ProductSize" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CustomerProductRabats_CustomerFullName_ProductNumber_ProductName_ProductSize",
                table: "CustomerProductRabats");

            migrationBuilder.DropColumn(
                name: "ProductSize",
                table: "CustomerProductRabats");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerProductRabats_CustomerFullName_ProductNumber_ProductName",
                table: "CustomerProductRabats",
                columns: new[] { "CustomerFullName", "ProductNumber", "ProductName" },
                unique: true);
        }
    }
}
