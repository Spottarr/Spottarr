using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PhenX.EntityFrameworkCore.BulkInsert.Extensions;
using PhenX.EntityFrameworkCore.BulkInsert.Options;
using Spottarr.Configuration.Options;
using Spottarr.Data;
using Spottarr.Data.Entities;
using Spottarr.Services.Contracts;
using Spottarr.Services.Logging;
using Spottarr.Services.Nntp;
using Usenet.Exceptions;
using Usenet.Nntp.Contracts;
using Usenet.Nntp.Models;

namespace Spottarr.Services.Spots;

/// <summary>
/// Imports spot headers and articles from spotnet usenet groups
/// </summary>
internal sealed class SpotImportService : ISpotImportService
{
    private readonly ILogger<SpotImportService> _logger;
    private readonly IOptions<UsenetOptions> _usenetOptions;
    private readonly IOptions<SpotnetOptions> _spotnetOptions;
    private readonly INntpClientPool _nntpClientPool;
    private readonly IDbContextFactory<SpottarrDbContext> _dbContextFactory;
    private readonly ISpotnetSpotService _spotnetSpotService;
    private readonly ISpotnetArticleNumberService _spotnetArticleNumberService;

    public SpotImportService(
        ILogger<SpotImportService> logger,
        IOptions<UsenetOptions> usenetOptions,
        IOptions<SpotnetOptions> spotnetOptions,
        INntpClientPool nntpClientPool,
        IDbContextFactory<SpottarrDbContext> dbContextFactory,
        ISpotnetSpotService spotnetSpotService,
        ISpotnetArticleNumberService spotnetArticleNumberService
    )
    {
        _logger = logger;
        _usenetOptions = usenetOptions;
        _spotnetOptions = spotnetOptions;
        _nntpClientPool = nntpClientPool;
        _dbContextFactory = dbContextFactory;
        _spotnetSpotService = spotnetSpotService;
        _spotnetArticleNumberService = spotnetArticleNumberService;
    }

    public async Task Import(CancellationToken cancellationToken)
    {
        _logger.SpotImportStarted(DateTimeOffset.Now);

        var spotnetOptions = _spotnetOptions.Value;

        var group = await GetGroup(spotnetOptions.SpotGroup, cancellationToken);
        if (group == null)
            return;

        var articleRanges = await GetArticleRangesToImport(
            spotnetOptions,
            group,
            cancellationToken
        );
        await Import(articleRanges, cancellationToken);

        _logger.SpotImportFinished(DateTimeOffset.Now);
    }

    private async Task Import(
        IReadOnlyList<NntpArticleRange> articleRanges,
        CancellationToken cancellationToken
    )
    {
        // The ranges only contains the article numbers to fetch, but no dates.
        // This means that within each batch we need to check if we reached the maximum age (retrieve after date).
        // We will stop fetching articles when we reach the retrieve after date or an error occurs.
        // For each batch of articles we will fetch the spot details and save it to the database.
        var options = _usenetOptions.Value;
        for (var i = 0; i < articleRanges.Count; i++)
        {
            _logger.SpotImportBatchStarted(i + 1, articleRanges.Count, DateTimeOffset.Now);

            var spots = await _spotnetSpotService.FetchSpotHeaders(
                articleRanges[i],
                cancellationToken
            );
            await _spotnetSpotService.FetchSpotDetails(
                spots,
                options.MaxConnections,
                cancellationToken
            );

            if (spots.Count > 0)
                await SaveSpots(spots, cancellationToken);

            _logger.SpotImportBatchFinished(
                i + 1,
                articleRanges.Count,
                DateTimeOffset.Now,
                spots.Count
            );
        }
    }

    private async Task<NntpGroup?> GetGroup(string group, CancellationToken cancellationToken)
    {
        try
        {
            using var lease = await _nntpClientPool.GetLease(cancellationToken);

            // Switch to the configured usenet group to verify that it exists.
            var groupResponse = await lease.Client.GroupAsync(group, cancellationToken);
            if (groupResponse.Success)
                return groupResponse.Group;

            _logger.CouldNotRetrieveSpotGroup(group, groupResponse.Code, groupResponse.Message);
        }
        catch (NntpException ex)
        {
            _logger.CouldNotRetrieveSpotGroup(ex, group);
        }

        return null;
    }

    private async Task SaveSpots(IReadOnlyList<Spot> spots, CancellationToken cancellationToken)
    {
        await using var dbContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        await dbContext.SaveSpotsAsync(
            _logger,
            async (db, ct) =>
            {
                // Only the generated ids are new information: the rows come back out of the
                // database, so they do not carry the categories, which never were a column.
                var createdIds = (
                    await db.ExecuteBulkInsertReturnEntitiesAsync(
                        spots,
                        new OnConflictOptions<Spot> { Match = spot => spot.MessageId },
                        ct
                    )
                ).ToDictionary(row => row.MessageId, row => row.Id);

                // A spot that was already stored conflicts and is not returned. It needs no
                // further work: its search vector and categories are already there. A batch can
                // carry the same message id twice, which stores a single row, so only one of the
                // parsed spots may claim its id.
                var createdSpots = spots
                    .DistinctBy(s => s.MessageId)
                    .Where(s => createdIds.ContainsKey(s.MessageId))
                    .ToList();
                foreach (var spot in createdSpots)
                    spot.Id = createdIds[spot.MessageId];

                await db.UpsertFtsSpotsAsync(createdSpots, replaceExisting: false, ct);
                await db.UpsertSpotNewznabCategoriesAsync(createdSpots, replaceExisting: false, ct);
            },
            cancellationToken
        );
    }

    /// <summary>
    /// Get the ranges of article sequence numbers added since the last import.
    /// If this is the first import, the range of the entire group is returned
    /// </summary>
    private async Task<IReadOnlyList<NntpArticleRange>> GetArticleRangesToImport(
        SpotnetOptions spotnetOptions,
        NntpGroup group,
        CancellationToken cancellationToken
    )
    {
        await using var dbContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        // Only fetch records after the last known record in the DB
        var lastImportedMessage = await dbContext.Spots.MaxAsync(
            s => (long?)s.MessageNumber,
            cancellationToken
        ) ?? 0L;

        // No imports yet, determine the article number closest to the given retrieve after date
        var lowWaterMark =
            lastImportedMessage == 0
                ? await _spotnetArticleNumberService.GetArticleNumberByDate(cancellationToken)
                : Math.Max(lastImportedMessage + 1, group.LowWaterMark);

        return lowWaterMark <= group.HighWaterMark
            ? NntpArticleRangeFactory.GetBatches(
                lowWaterMark,
                group.HighWaterMark,
                spotnetOptions.ImportBatchSize
            )
            : [];
    }
}
