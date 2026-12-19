using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Spottarr.Data.Migrations;

/// <summary>
/// Drops the column the categories were backfilled from. SQLite has no in-place drop, so this
/// rebuilds the spots table, which also reclaims the space the arrays took up. The rebuild disables
/// foreign keys, which forces the whole migration out of its transaction, so it is the only
/// operation here: a failure leaves the backfill applied and retries this step alone.
/// </summary>
public partial class DropSpotNewznabCategoryArray : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "NewznabCategories", table: "Spots");

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "NewznabCategories",
            table: "Spots",
            type: "TEXT",
            nullable: false,
            defaultValue: "[]"
        );

        migrationBuilder.Sql(
            """
            UPDATE Spots
            SET NewznabCategories = COALESCE(
                (
                    SELECT json_group_array(c.Category)
                    FROM SpotNewznabCategories c
                    WHERE c.SpotId = Spots.Id
                ),
                '[]'
            );
            """
        );
    }
}
