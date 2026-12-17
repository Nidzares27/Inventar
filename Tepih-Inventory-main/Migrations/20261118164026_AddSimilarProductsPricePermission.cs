using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddSimilarProductsPricePermission : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "CanViewSimilarProductPrice",
                table: "AspNetUsers",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // Preserve the current General Prices access level for existing employee accounts.
            migrationBuilder.Sql("""
                UPDATE [users]
                SET [CanViewSimilarProductPrice] = CAST(1 AS bit)
                FROM [AspNetUsers] AS [users]
                INNER JOIN [AspNetUserRoles] AS [userRoles] ON [userRoles].[UserId] = [users].[Id]
                INNER JOIN [AspNetRoles] AS [roles] ON [roles].[Id] = [userRoles].[RoleId]
                WHERE [users].[CanViewGeneralPrices] = CAST(1 AS bit)
                  AND [roles].[NormalizedName] = N'EMPLOYEE';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CanViewSimilarProductPrice",
                table: "AspNetUsers");
        }
    }
}
