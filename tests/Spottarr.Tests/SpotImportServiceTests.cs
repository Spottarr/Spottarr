using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Spottarr.Configuration.Options;
using Spottarr.Data.Entities;
using Spottarr.Data.Entities.Enums;
using Spottarr.Services.Contracts;
using Spottarr.Services.Spots;
using Usenet.Nntp.Client;
using Usenet.Nntp.Client.Pooling;

namespace Spottarr.Tests;

internal sealed class SpotImportServiceTests
{
    [Test]
    public async Task ContinuesAfterBatchWithoutCategories()
    {
        using var database = await TestDatabase.Create();

        // With a batch size of one the first spot is a batch of its own.
        await Import(database, batchSize: 1, CreateSpot(1), CreateSpot(2, ImageType.Movie));

        await AssertCategories(database, [], [NewznabCategory.Movies]);
    }

    [Test]
    public async Task StoresMixedBatch()
    {
        using var database = await TestDatabase.Create();

        await Import(database, batchSize: 100, CreateSpot(1), CreateSpot(2, ImageType.Movie));

        await AssertCategories(database, [], [NewznabCategory.Movies]);
    }

    [Test]
    public async Task StoresCategorizedBatch()
    {
        using var database = await TestDatabase.Create();

        await Import(
            database,
            batchSize: 100,
            CreateSpot(1, ImageType.Series),
            CreateSpot(2, ImageType.Movie)
        );

        await AssertCategories(database, [NewznabCategory.Tv], [NewznabCategory.Movies]);
    }

    [Test]
    public async Task ResumesAfterRestartWithoutDuplicates()
    {
        using var database = await TestDatabase.Create();
        await Import(database, batchSize: 1, CreateSpot(1), CreateSpot(2));

        await Import(
            database,
            batchSize: 1,
            CreateSpot(1),
            CreateSpot(2),
            CreateSpot(3, ImageType.Movie)
        );

        await AssertCategories(database, [], [], [NewznabCategory.Movies]);
    }

    [Test]
    public async Task ContinuesAfterEmptyBatch()
    {
        using var database = await TestDatabase.Create();

        // Nothing was posted under the second article number, which is a batch of its own.
        await Import(
            database,
            batchSize: 1,
            CreateSpot(1, ImageType.Series),
            CreateSpot(3, ImageType.Movie)
        );

        await AssertCategories(database, [NewznabCategory.Tv], [NewznabCategory.Movies]);
    }

    [Test]
    public async Task ContinuesAfterBatchOfStoredSpots()
    {
        using var database = await TestDatabase.Create();
        await StoreUnderOlderArticleNumber(database, CreateSpot(1, ImageType.Series));

        // With a batch size of one the stored spot is a batch of its own.
        await Import(
            database,
            batchSize: 1,
            CreateSpot(1, ImageType.Series),
            CreateSpot(2, ImageType.Movie)
        );

        await AssertCategories(database, [NewznabCategory.Tv], [NewznabCategory.Movies]);
    }

    [Test]
    public async Task StoresOnlyNewSpotsOfBatch()
    {
        using var database = await TestDatabase.Create();
        await StoreUnderOlderArticleNumber(database, CreateSpot(1, ImageType.Series));

        await Import(
            database,
            batchSize: 100,
            CreateSpot(1, ImageType.Series),
            CreateSpot(2, ImageType.Movie)
        );

        await AssertCategories(database, [NewznabCategory.Tv], [NewznabCategory.Movies]);
    }

    [Test]
    public async Task ResumesAfterBatchOfStoredSpots()
    {
        using var database = await TestDatabase.Create();
        await StoreUnderOlderArticleNumber(database, CreateSpot(1, ImageType.Series));
        await Import(database, batchSize: 100, CreateSpot(1, ImageType.Series));

        await Import(
            database,
            batchSize: 100,
            CreateSpot(1, ImageType.Series),
            CreateSpot(2, ImageType.Movie)
        );

        await AssertCategories(database, [NewznabCategory.Tv], [NewznabCategory.Movies]);
        var spots = await database.GetSpots();
        await Assert.That(spots.Max(s => s.MessageNumber)).IsEqualTo(2);
    }

    /// <summary>
    /// Stores a spot the way an earlier import would have, so that reading it again under its current
    /// article number is not skipped by the import.
    /// </summary>
    private static async Task StoreUnderOlderArticleNumber(TestDatabase database, Spot spot)
    {
        await Import(database, batchSize: 100, spot);

        await using var dbContext = database.CreateDbContext();
        await dbContext.Spots.ExecuteUpdateAsync(s => s.SetProperty(x => x.MessageNumber, 0));
    }

    private static Spot CreateSpot(long messageNumber, params ImageType[] imageTypes)
    {
        var spot = TestDatabase.CreateSpot(messageNumber);
        foreach (var imageType in imageTypes)
            spot.ImageTypes.Add(imageType);
        return spot;
    }

    private static async Task AssertCategories(
        TestDatabase database,
        params NewznabCategory[][] expected
    )
    {
        var spots = await database.GetSpots();
        await Assert.That(spots).Count().IsEqualTo(expected.Length);

        for (var i = 0; i < expected.Length; i++)
            await Assert
                .That(spots[i].NewznabCategories.Select(c => c.Category))
                .IsEquivalentTo(expected[i]);

        await using var dbContext = database.CreateDbContext();
        await Assert.That(dbContext.FtsSpots.Count()).IsEqualTo(expected.Length);
    }

    private static async Task Import(TestDatabase database, int batchSize, params Spot[] spots)
    {
        // One past the last spot, because the last range always spans two article numbers.
        await using var server = new NntpGroupServer(spots.Max(s => s.MessageNumber) + 1);
        using var pool = new NntpClientPool(
            new NntpPoolOptions
            {
                Connection = new NntpConnectionOptions
                {
                    Host = "127.0.0.1",
                    Port = server.Port,
                    UseSsl = false,
                    Compression = NntpCompression.None,
                },
                MaxPoolSize = 1,
                Username = "user",
                Password = "password",
            }
        );

        var service = new SpotImportService(
            NullLogger<SpotImportService>.Instance,
            Options.Create(
                new UsenetOptions
                {
                    Hostname = "127.0.0.1",
                    Username = "user",
                    Password = "password",
                    Port = server.Port,
                    UseTls = false,
                    MaxConnections = 1,
                    Compression = UsenetCompression.None,
                }
            ),
            Options.Create(
                new SpotnetOptions { SpotGroup = "free.pt", ImportBatchSize = batchSize }
            ),
            pool,
            database,
            new StubSpotnetSpotService(spots),
            new StubArticleNumberService()
        );

        await service.Import(default);
    }

    private sealed class StubArticleNumberService : ISpotnetArticleNumberService
    {
        public Task<long> GetArticleNumberByDate(CancellationToken cancellationToken) =>
            Task.FromResult(1L);
    }
}
