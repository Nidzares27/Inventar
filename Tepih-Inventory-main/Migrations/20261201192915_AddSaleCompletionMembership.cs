using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddSaleCompletionMembership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "DailySalesCompletionId",
                table: "Prodaje",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Prodaje_DailySalesCompletionId",
                table: "Prodaje",
                column: "DailySalesCompletionId");

            migrationBuilder.AddForeignKey(
                name: "FK_Prodaje_DailySalesCompletions_DailySalesCompletionId",
                table: "Prodaje",
                column: "DailySalesCompletionId",
                principalTable: "DailySalesCompletions",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Prodaje_DailySalesCompletions_DailySalesCompletionId",
                table: "Prodaje");

            migrationBuilder.DropIndex(
                name: "IX_Prodaje_DailySalesCompletionId",
                table: "Prodaje");

            migrationBuilder.DropColumn(
                name: "DailySalesCompletionId",
                table: "Prodaje");
        }
    }
}
