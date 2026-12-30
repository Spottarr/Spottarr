using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Spottarr.Configuration.Options;
using Spottarr.Data.Entities.Enums;
using Spottarr.Services.Spots;

namespace Spottarr.Tests;

internal sealed class SpotReprocessingTests
{
    [Test]
    public async Task ReindexRemovesCategoriesThatAreNoLongerDerived()
    {
        using var database = await TestDatabase.Create();
        await database.Add(TestDatabase.CreateSpot(1, NewznabCategory.Movies));

        await Reindex(database);

        var spots = await database.GetSpots();
        await Assert.That(spots[0].IndexedAt).IsNotNull();
        await Assert.That(spots[0].NewznabCategories).IsEmpty();
    }

    [Test]
    public async Task ReindexReplacesCategories()
    {
        using var database = await TestDatabase.Create();
        var spot = TestDatabase.CreateSpot(1, NewznabCategory.Movies);
        spot.ImageTypes.Add(ImageType.Series);
        await database.Add(spot, TestDatabase.CreateSpot(2, NewznabCategory.Movies));

        await Reindex(database);

        var spots = await database.GetSpots();
        await Assert
            .That(spots[0].NewznabCategories.Select(c => c.Category))
            .IsEquivalentTo([NewznabCategory.Tv]);
        await Assert.That(spots[1].NewznabCategories).IsEmpty();
    }

    [Test]
    public async Task ReindexContinuesAfterBatchWithoutCategories()
    {
        using var database = await TestDatabase.Create();
        var spot = TestDatabase.CreateSpot(2);
        spot.ImageTypes.Add(ImageType.Series);
        await database.Add(TestDatabase.CreateSpot(1), spot);

        await Reindex(database, batchSize: 1);

        var spots = await database.GetSpots();
        await Assert.That(spots.Any(s => s.IndexedAt == null)).IsFalse();
        await Assert.That(spots[0].NewznabCategories).IsEmpty();
        await Assert
            .That(spots[1].NewznabCategories.Select(c => c.Category))
            .IsEquivalentTo([NewznabCategory.Tv]);
    }

    [Test]
    public async Task ReindexUpdatesSearchIndexOfSpotsWithoutCategories()
    {
        using var database = await TestDatabase.Create();
        var spot = TestDatabase.CreateSpot(1);
        spot.Title = "OriginalTitle";
        await database.Add(spot);
        await Reindex(database);

        await using var dbContext = database.CreateDbContext();
        await Assert.That(dbContext.FtsSpots.Count(f => f.Match == "OriginalTitle")).IsEqualTo(1);

        await dbContext.Spots.ExecuteUpdateAsync(s =>
            s.SetProperty(x => x.Title, "UpdatedTitle")
                .SetProperty(x => x.IndexedAt, (DateTime?)null)
        );
        await Reindex(database);

        await Assert.That(dbContext.FtsSpots.Count(f => f.Match == "OriginalTitle")).IsEqualTo(0);
        await Assert.That(dbContext.FtsSpots.Count(f => f.Match == "UpdatedTitle")).IsEqualTo(1);
    }

    [Test]
    public async Task ReimportRemovesCategoriesThatAreNoLongerDerived()
    {
        using var database = await TestDatabase.Create();
        await database.Add(TestDatabase.CreateSpot(1, NewznabCategory.Movies));

        await Reimport(database, new StubSpotnetSpotService([]));

        var spots = await database.GetSpots();
        await Assert.That(spots[0].ImportedAt).IsNotNull();
        await Assert.That(spots[0].NewznabCategories).IsEmpty();
    }

    [Test]
    public async Task ReimportKeepsCategoriesOfSpotsWithoutUsableXml()
    {
        using var database = await TestDatabase.Create();
        await database.Add(TestDatabase.CreateSpot(1, NewznabCategory.Movies));

        await Reimport(database, new StubSpotnetSpotService([], 1));

        var spots = await database.GetSpots();
        await Assert.That(spots[0].ImportedAt).IsNotNull();
        await Assert.That(spots[0].IndexedAt).IsNull();
        await Assert
            .That(spots[0].NewznabCategories.Select(c => c.Category))
            .IsEquivalentTo([NewznabCategory.Movies]);
    }

    private static Task Reindex(TestDatabase database, int batchSize = 100) =>
        new SpotReindexService(
            NullLogger<SpotReindexService>.Instance,
            database,
            Options.Create(new SpotnetOptions { ImportBatchSize = batchSize })
        ).Reindex(default);

    private static Task Reimport(
        TestDatabase database,
        StubSpotnetSpotService spotnetSpotService
    ) =>
        new SpotReimportService(
            NullLogger<SpotReimportService>.Instance,
            database,
            Options.Create(
                new UsenetOptions
                {
                    Hostname = string.Empty,
                    Username = string.Empty,
                    Password = string.Empty,
                    Port = 0,
                    UseTls = false,
                    MaxConnections = 1,
                    Compression = UsenetCompression.None,
                }
            ),
            spotnetSpotService
        ).Reimport(default);
}
