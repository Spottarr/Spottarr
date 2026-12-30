using Spottarr.Data.Entities;
using Spottarr.Data.Entities.Enums;
using Spottarr.Services.Spots;

namespace Spottarr.Tests;

internal sealed class SpotPersistenceExtensionsTests
{
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AcceptsSpotsWithoutCategories(bool replaceExisting)
    {
        using var database = await TestDatabase.Create();
        await database.Add(TestDatabase.CreateSpot(1), TestDatabase.CreateSpot(2));

        await Upsert(database, replaceExisting, [], []);

        var spots = await database.GetSpots();
        await Assert.That(spots.SelectMany(s => s.NewznabCategories)).IsEmpty();
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AcceptsNoSpots(bool replaceExisting)
    {
        using var database = await TestDatabase.Create();
        await database.Add(TestDatabase.CreateSpot(1, NewznabCategory.Movies));

        await using var dbContext = database.CreateDbContext();
        await dbContext.UpsertSpotNewznabCategoriesAsync([], replaceExisting, default);

        var spots = await database.GetSpots();
        await Assert.That(Categories(spots[0])).IsEquivalentTo([NewznabCategory.Movies]);
    }

    [Test]
    public async Task StoresCategories()
    {
        using var database = await TestDatabase.Create();
        await database.Add(TestDatabase.CreateSpot(1), TestDatabase.CreateSpot(2));

        await Upsert(
            database,
            replaceExisting: false,
            [NewznabCategory.Movies, NewznabCategory.MoviesHd],
            [NewznabCategory.Tv]
        );

        var spots = await database.GetSpots();
        await Assert
            .That(Categories(spots[0]))
            .IsEquivalentTo([NewznabCategory.Movies, NewznabCategory.MoviesHd]);
        await Assert.That(Categories(spots[1])).IsEquivalentTo([NewznabCategory.Tv]);
    }

    [Test]
    public async Task StoresCategoriesOfMixedBatch()
    {
        using var database = await TestDatabase.Create();
        await database.Add(TestDatabase.CreateSpot(1), TestDatabase.CreateSpot(2));

        await Upsert(database, replaceExisting: false, [], [NewznabCategory.Tv]);

        var spots = await database.GetSpots();
        await Assert.That(Categories(spots[0])).IsEmpty();
        await Assert.That(Categories(spots[1])).IsEquivalentTo([NewznabCategory.Tv]);
    }

    [Test]
    public async Task RemovesExistingCategoriesWithoutReplacements()
    {
        using var database = await TestDatabase.Create();
        await database.Add(
            TestDatabase.CreateSpot(1, NewznabCategory.Movies, NewznabCategory.MoviesHd),
            TestDatabase.CreateSpot(2, NewznabCategory.Tv)
        );

        // Only the first spot is part of the batch.
        await Upsert(
            database,
            replaceExisting: true,
            [
                [],
            ]
        );

        var spots = await database.GetSpots();
        await Assert.That(Categories(spots[0])).IsEmpty();
        await Assert.That(Categories(spots[1])).IsEquivalentTo([NewznabCategory.Tv]);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task AcceptsNoSpotsForSearchIndex(bool replaceExisting)
    {
        using var database = await TestDatabase.Create();

        await using var dbContext = database.CreateDbContext();
        await dbContext.UpsertFtsSpotsAsync([], replaceExisting, default);

        await Assert.That(dbContext.FtsSpots.Count()).IsEqualTo(0);
    }

    private static async Task Upsert(
        TestDatabase database,
        bool replaceExisting,
        params NewznabCategory[][] categories
    )
    {
        var stored = await database.GetSpots();
        var spots = categories
            .Select(
                (c, i) =>
                {
                    var spot = TestDatabase.CreateSpot(stored[i].MessageNumber, c);
                    spot.Id = stored[i].Id;
                    return spot;
                }
            )
            .ToList();

        await using var dbContext = database.CreateDbContext();
        await dbContext.UpsertSpotNewznabCategoriesAsync(spots, replaceExisting, default);
    }

    private static IEnumerable<NewznabCategory> Categories(Spot spot) =>
        spot.NewznabCategories.Select(c => c.Category);
}
