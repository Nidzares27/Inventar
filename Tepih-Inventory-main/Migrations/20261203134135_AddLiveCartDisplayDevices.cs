using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddLiveCartDisplayDevices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LiveCartDisplayDevices",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    DeviceToken = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: false),
                    PairingToken = table.Column<string>(type: "nvarchar(96)", maxLength: 96, nullable: true),
                    DisplayName = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    PairedUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LiveCartDisplayDevices", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_LiveCartDisplayDevices_DeviceToken",
                table: "LiveCartDisplayDevices",
                column: "DeviceToken",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LiveCartDisplayDevices_PairedUtc_LastSeenUtc",
                table: "LiveCartDisplayDevices",
                columns: new[] { "PairedUtc", "LastSeenUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_LiveCartDisplayDevices_PairingToken",
                table: "LiveCartDisplayDevices",
                column: "PairingToken",
                unique: true,
                filter: "[PairingToken] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "LiveCartDisplayDevices");
        }
    }
}
