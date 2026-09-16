using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Inventar.Migrations
{
    /// <inheritdoc />
    public partial class AddDzakSaleAllocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "SackCapacity",
                table: "Dzaks",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql("UPDATE [Dzaks] SET [SackCapacity] = [Quantity] WHERE [SackCapacity] = 0");

            migrationBuilder.CreateTable(
                name: "ProdajaDzakAllocations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ProdajaId = table.Column<int>(type: "int", nullable: false),
                    SourceDzakId = table.Column<int>(type: "int", nullable: false),
                    Amount = table.Column<int>(type: "int", nullable: false),
                    SackCapacity = table.Column<int>(type: "int", nullable: false),
                    Warehouse = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProdajaDzakAllocations", x => x.Id);
                    table.CheckConstraint("CK_ProdajaDzakAllocations_Warehouse", "[Warehouse] IS NULL OR [Warehouse] IN (N'Kašmir', N'Nagrada')");
                    table.ForeignKey(
                        name: "FK_ProdajaDzakAllocations_Prodaje_ProdajaId",
                        column: x => x.ProdajaId,
                        principalTable: "Prodaje",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProdajaDzakAllocations_ProdajaId",
                table: "ProdajaDzakAllocations",
                column: "ProdajaId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProdajaDzakAllocations");

            migrationBuilder.DropColumn(
                name: "SackCapacity",
                table: "Dzaks");
        }
    }
}
