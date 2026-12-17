using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AllowCompletionSlices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DailySalesCompletions_SaleDate_CustomerFullName_CompletedThroughSaleId",
                table: "DailySalesCompletions");

            migrationBuilder.CreateIndex(
                name: "IX_DailySalesCompletions_SaleDate_CustomerFullName_CompletedThroughSaleId",
                table: "DailySalesCompletions",
                columns: new[] { "SaleDate", "CustomerFullName", "CompletedThroughSaleId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DailySalesCompletions_SaleDate_CustomerFullName_CompletedThroughSaleId",
                table: "DailySalesCompletions");

            migrationBuilder.CreateIndex(
                name: "IX_DailySalesCompletions_SaleDate_CustomerFullName_CompletedThroughSaleId",
                table: "DailySalesCompletions",
                columns: new[] { "SaleDate", "CustomerFullName", "CompletedThroughSaleId" },
                unique: true);
        }
    }
}
