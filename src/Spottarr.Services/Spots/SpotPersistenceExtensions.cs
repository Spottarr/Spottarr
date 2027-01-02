using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PhenX.EntityFrameworkCore.BulkInsert.Extensions;
using PhenX.EntityFrameworkCore.BulkInsert.Options;
using Spottarr.Configuration.Options;
using Spottarr.Data;
using Spottarr.Data.Entities;
using Spottarr.Data.Helpers;
using Spottarr.Services.Logging;

namespace Spottarr.Services.Spots;

internal static class SpotPersistenceExtensions
{
    /// <summary>
    /// Writes spots and their full text search entries as a single unit of work.
    /// </summary>
    public static async Task SaveSpotsAsync(
        this SpottarrDbContext dbContext,
        ILogger logger,
        Func<SpottarrDbContext, CancellationToken, Task> save,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(
                cancellationToken
            );

            await save(dbContext, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbException ex)
        {
            logger.FailedToSaveSpots(ex);
        }
    }

    /// <summary>
    /// Writes spots that are already stored, matched on their primary key. Copying the generated
    /// columns is what puts the ids on the wire; without them every spot arrives with id zero and is
    /// inserted as a new row instead of updating the one it came from.
    /// </summary>
    public static Task UpsertSpotsAsync(
        this SpottarrDbContext dbContext,
        IReadOnlyList<Spot> spots,
        Expression<Func<Spot, Spot, object>> update,
        CancellationToken cancellationToken
    ) =>
        dbContext.ExecuteBulkInsertAsync(
            spots,
            o => o.CopyGeneratedColumns = true,
            new OnConflictOptions<Spot> { Match = spot => new { spot.Id }, Update = update },
            cancellationToken
        );

    /// <summary>
    /// Writes the category rows of the given spots, which are already stored and carry their
    /// generated ids. Unlike the search vector, a category row is the same on both providers, so
    /// there is nothing to dispatch on.
    /// </summary>
    public static async Task UpsertSpotNewznabCategoriesAsync(
        this SpottarrDbContext dbContext,
        IReadOnlyList<Spot> spots,
        bool replaceExisting,
        CancellationToken cancellationToken
    )
    {
        if (replaceExisting)
        {
            var spotIds = spots.Select(s => s.Id).ToHashSet();
            await dbContext
                .SpotNewznabCategories.Where(c => spotIds.Contains(c.SpotId))
                .ExecuteDeleteAsync(cancellationToken);
        }

        var categories = spots
            .SelectMany(s =>
                s.NewznabCategories.Select(c => new SpotNewznabCategory
                {
                    SpotId = s.Id,
                    Category = c.Category,
                })
            )
            .ToList();

        await dbContext.BulkInsertAsync(categories, cancellationToken);
    }

    public static Task UpsertFtsSpotsAsync(
        this SpottarrDbContext dbContext,
        IReadOnlyList<Spot> spots,
        bool replaceExisting,
        CancellationToken cancellationToken
    ) =>
        dbContext.Provider switch
        {
            DatabaseProvider.Postgres => dbContext.UpsertPostgreSqlFtsSpotsAsync(
                spots,
                cancellationToken
            ),
            DatabaseProvider.Sqlite => dbContext.UpsertSqliteFtsSpotsAsync(
                spots,
                replaceExisting,
                cancellationToken
            ),
            _ => Task.CompletedTask,
        };

    /// <summary>
    /// Derives the search vectors in the database, because the text search configuration only exists
    /// there. Spots are already stored at this point, so the vectors are read back off their rows.
    /// </summary>
    /// <remarks>
    /// Runs of non-alphanumeric characters are replaced by spaces first, because the default text
    /// search parser folds a dotted release title into a single host token
    /// (<c>Show.Name.S01E01.1080p.WEB</c>), which no keyword can match. This is the rule the SQLite
    /// tokenizer and the query parser already apply.
    /// </remarks>
    private static async Task UpsertPostgreSqlFtsSpotsAsync(
        this SpottarrDbContext dbContext,
        IReadOnlyList<Spot> spots,
        CancellationToken cancellationToken
    )
    {
        var spotIds = spots.Select(s => s.Id).ToArray();

        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "FtsSpots" ("SpotId", "SearchVector")
            SELECT s."Id",
                   to_tsvector(
                       {SpottarrDataConstants.FullTextSearchLanguage}::regconfig,
                       regexp_replace(
                           COALESCE(s."Title", '') || ' ' || COALESCE(s."Description", ''),
                           '[^[:alnum:]]+', ' ', 'g'
                       )
                   )
            FROM "Spots" s
            WHERE s."Id" = ANY({spotIds})
            ON CONFLICT ("SpotId") DO UPDATE SET "SearchVector" = EXCLUDED."SearchVector";
            """,
            cancellationToken
        );
    }

    private static async Task UpsertSqliteFtsSpotsAsync(
        this SpottarrDbContext dbContext,
        IReadOnlyList<Spot> spots,
        bool replaceExisting,
        CancellationToken cancellationToken
    )
    {
        if (replaceExisting)
        {
            var spotIds = spots.Select(s => s.Id).ToHashSet();
            await dbContext
                .FtsSpots.Where(f => spotIds.Contains(f.SpotId))
                .ExecuteDeleteAsync(cancellationToken);
        }

        var ftsSpots = spots
            .Select(s => new FtsSpot
            {
                SpotId = s.Id,
                Title = s.Title,
                Description = s.Description ?? string.Empty,
            })
            .ToList();

        await dbContext.BulkInsertAsync(ftsSpots, cancellationToken);
    }

    /// <summary>
    /// The bulk insert throws when it is given no entities.
    /// </summary>
    private static Task BulkInsertAsync<T>(
        this SpottarrDbContext dbContext,
        IReadOnlyCollection<T> entities,
        CancellationToken cancellationToken
    )
        where T : class =>
        entities.Count == 0
            ? Task.CompletedTask
            : dbContext.ExecuteBulkInsertAsync(entities, cancellationToken: cancellationToken);
}
