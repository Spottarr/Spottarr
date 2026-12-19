using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Spottarr.Data.PostgreSql.Migrations;

/// <summary>
/// Drops the column the categories were backfilled from. Metadata only on postgres: the array data
/// stays behind as dead space until the next vacuum full or table rewrite. Kept separate from the
/// backfill so both providers apply the same two steps.
/// </summary>
public partial class DropSpotNewznabCategoryArray : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "NewznabCategories", table: "Spots");

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int[]>(
            name: "NewznabCategories",
            table: "Spots",
            type: "integer[]",
            nullable: false,
            defaultValue: Array.Empty<int>()
        );

        migrationBuilder.Sql(
            """
            UPDATE "Spots" s
            SET "NewznabCategories" = c."Categories"
            FROM (
                SELECT "SpotId", array_agg("Category") AS "Categories"
                FROM "SpotNewznabCategories"
                GROUP BY "SpotId"
            ) c
            WHERE c."SpotId" = s."Id";
            """
        );
    }
}
