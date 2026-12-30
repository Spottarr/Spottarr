using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Spottarr.Configuration.Options;
using Spottarr.Data;
using Spottarr.Data.Entities;
using Spottarr.Data.Entities.Enums;

namespace Spottarr.Tests;

/// <summary>
/// A migrated SQLite database in a temporary directory that is deleted on disposal.
/// </summary>
internal sealed class TestDatabase : IDbContextFactory<SpottarrDbContext>, IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("spottarr-tests-");

    private TestDatabase() { }

    public static async Task<TestDatabase> Create()
    {
        var database = new TestDatabase();
        await using var dbContext = database.CreateDbContext();
        await dbContext.Database.MigrateAsync();
        return database;
    }

    public SpottarrDbContext CreateDbContext()
    {
        var dbContext = new SpottarrDbContext(
            Host.CreateEmptyApplicationBuilder(null).Environment,
            NullLoggerFactory.Instance,
            Options.Create(
                new DatabaseOptions
                {
                    Provider = DatabaseProvider.Sqlite,
                    ConnectionString = string.Empty,
                }
            )
        );

        // The context always configures the path of the real database, so it has to be replaced
        // before the first connection is opened. Pooled connections would keep the file locked.
        var path = Path.Join(_directory.FullName, "spottarr.db");
        dbContext.Database.SetConnectionString($"Data Source={path};Pooling=False");
        return dbContext;
    }

    public async Task Add(params Spot[] spots)
    {
        await using var dbContext = CreateDbContext();
        dbContext.Spots.AddRange(spots);
        await dbContext.SaveChangesAsync();
    }

    public async Task<IReadOnlyList<Spot>> GetSpots()
    {
        await using var dbContext = CreateDbContext();
        return await dbContext
            .Spots.AsNoTracking()
            .Include(s => s.NewznabCategories)
            .OrderBy(s => s.MessageNumber)
            .ToListAsync();
    }

    public async Task MarkForReindex()
    {
        await using var dbContext = CreateDbContext();
        await dbContext.Spots.ExecuteUpdateAsync(s =>
            s.SetProperty(x => x.IndexedAt, (DateTime?)null)
        );
    }

    public static Spot CreateSpot(long messageNumber, params NewznabCategory[] categories) =>
        new()
        {
            Title = $"Spot {messageNumber}",
            Spotter = "spotter",
            MessageId = $"{messageNumber}@spottarr.test",
            MessageNumber = messageNumber,
            Type = SpotType.Image,
            SpottedAt = DateTime.UtcNow,
            NewznabCategories =
            [
                .. categories.Select(c => new SpotNewznabCategory { Category = c }),
            ],
        };

    public void Dispose() => _directory.Delete(recursive: true);
}
