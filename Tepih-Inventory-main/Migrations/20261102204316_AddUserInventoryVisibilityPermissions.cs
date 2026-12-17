using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddUserInventoryVisibilityPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CanViewKasmirWarehouse",
                table: "AspNetUsers",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "CanViewM2Products",
                table: "AspNetUsers",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "CanViewNagradaWarehouse",
                table: "AspNetUsers",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "CanViewUnitProducts",
                table: "AspNetUsers",
                type: "bit",
                nullable: false,
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CanViewKasmirWarehouse",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "CanViewM2Products",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "CanViewNagradaWarehouse",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "CanViewUnitProducts",
                table: "AspNetUsers");
        }
    }
}
