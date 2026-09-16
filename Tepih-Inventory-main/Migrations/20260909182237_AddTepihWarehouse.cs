using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddTepihWarehouse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Warehouse",
                table: "Tepisi",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Tepisi_Warehouse",
                table: "Tepisi",
                sql: "[Warehouse] IS NULL OR [Warehouse] IN (N'Kašmir', N'Nagrada')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Tepisi_Warehouse",
                table: "Tepisi");

            migrationBuilder.DropColumn(
                name: "Warehouse",
                table: "Tepisi");
        }
    }
}
