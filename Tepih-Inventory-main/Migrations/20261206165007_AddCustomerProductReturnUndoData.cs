using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerProductReturnUndoData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CustomerProductRefundId",
                table: "CustomerProductReturns",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsUndone",
                table: "CustomerProductReturns",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReturnedDzakAllocationsJson",
                table: "CustomerProductReturns",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceSaleSnapshotJson",
                table: "CustomerProductReturns",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UndoneAt",
                table: "CustomerProductReturns",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UndoneBy",
                table: "CustomerProductReturns",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerProductReturns_CustomerProductRefundId",
                table: "CustomerProductReturns",
                column: "CustomerProductRefundId");

            migrationBuilder.AddForeignKey(
                name: "FK_CustomerProductReturns_CustomerProductRefunds_CustomerProductRefundId",
                table: "CustomerProductReturns",
                column: "CustomerProductRefundId",
                principalTable: "CustomerProductRefunds",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CustomerProductReturns_CustomerProductRefunds_CustomerProductRefundId",
                table: "CustomerProductReturns");

            migrationBuilder.DropIndex(
                name: "IX_CustomerProductReturns_CustomerProductRefundId",
                table: "CustomerProductReturns");

            migrationBuilder.DropColumn(
                name: "CustomerProductRefundId",
                table: "CustomerProductReturns");

            migrationBuilder.DropColumn(
                name: "IsUndone",
                table: "CustomerProductReturns");

            migrationBuilder.DropColumn(
                name: "ReturnedDzakAllocationsJson",
                table: "CustomerProductReturns");

            migrationBuilder.DropColumn(
                name: "SourceSaleSnapshotJson",
                table: "CustomerProductReturns");

            migrationBuilder.DropColumn(
                name: "UndoneAt",
                table: "CustomerProductReturns");

            migrationBuilder.DropColumn(
                name: "UndoneBy",
                table: "CustomerProductReturns");
        }
    }
}
