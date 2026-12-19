using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Spottarr.Data.PostgreSql.Migrations;

/// <inheritdoc />
public partial class AddSpotNewznabCategories : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SpotNewznabCategories",
            columns: table => new
            {
                SpotId = table.Column<int>(type: "integer", nullable: false),
                Category = table.Column<int>(type: "integer", nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SpotNewznabCategories", x => new { x.SpotId, x.Category });
                table.ForeignKey(
                    name: "FK_SpotNewznabCategories_Spots_SpotId",
                    column: x => x.SpotId,
                    principalTable: "Spots",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade
                );
            }
        );

        // Derived from the stored arrays, so no spot has to be read from usenet or reindexed.
        migrationBuilder.Sql(
            """
            INSERT INTO "SpotNewznabCategories" ("SpotId", "Category")
            SELECT DISTINCT s."Id", c
            FROM "Spots" s, unnest(s."NewznabCategories") AS c;
            """
        );

        // Indexed after the backfill, so the rows are sorted once instead of inserted one by one.
        migrationBuilder.CreateIndex(
            name: "IX_SpotNewznabCategories_Category_SpotId",
            table: "SpotNewznabCategories",
            columns: new[] { "Category", "SpotId" }
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "SpotNewznabCategories");
}
