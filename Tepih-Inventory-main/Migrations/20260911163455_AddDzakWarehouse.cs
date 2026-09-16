using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddDzakWarehouse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Warehouse",
                table: "Dzaks",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Dzaks_Warehouse",
                table: "Dzaks",
                sql: "[Warehouse] IS NULL OR [Warehouse] IN (N'Kašmir', N'Nagrada')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Dzaks_Warehouse",
                table: "Dzaks");

            migrationBuilder.DropColumn(
                name: "Warehouse",
                table: "Dzaks");
        }
    }
}
