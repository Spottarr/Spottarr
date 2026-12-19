using Microsoft.EntityFrameworkCore;
using Spottarr.Configuration.Options;
using Spottarr.Data;
using Spottarr.Data.Entities;
using Spottarr.Data.Helpers;
using Spottarr.Services.Contracts;
using Spottarr.Services.Models;
using Spottarr.Services.Parsers;

namespace Spottarr.Services.Spots;

internal sealed class SpotSearchService : ISpotSearchService
{
    private readonly SpottarrDbContext _dbContext;

    public SpotSearchService(SpottarrDbContext dbContext) => _dbContext = dbContext;

    public async Task<SpotSearchResponse> Search(
        SpotSearchFilter filter,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(filter);

        // If year / episode / season is not explicitly set, try to extract it from the query.
        // Derive effective sets locally instead of mutating the caller's filter.
        var (parsedYears, parsedSeasons, parsedEpisodes) = YearEpisodeSeasonParser.Parse(
            filter.Query ?? string.Empty,
            string.Empty
        );
        var years = filter.Years.Count > 0 ? filter.Years : parsedYears;
        var seasons = filter.Seasons.Count > 0 ? filter.Seasons : parsedSeasons;
        var episodes = filter.Episodes.Count > 0 ? filter.Episodes : parsedEpisodes;

        var query = _dbContext.Spots.AsQueryable();

        if (filter.Id > 0)
            query = query.Where(s => s.Id == filter.Id);

        if (filter.Categories.Count > 0)
            query = query.Where(s =>
                s.NewznabCategories.Any(c => filter.Categories.Contains(c.Category))
            );

        if (filter.Types.Count > 0)
            query = query.Where(s => filter.Types.Contains(s.Type));

        if (filter.ImageTypes.Count > 0)
            query = query.Where(s => s.ImageTypes.Any(y => filter.ImageTypes.Contains(y)));

        if (filter.AudioTypes.Count > 0)
            query = query.Where(s => s.AudioTypes.Any(y => filter.AudioTypes.Contains(y)));

        if (filter.ApplicationTypes.Count > 0)
            query = query.Where(s =>
                s.ApplicationTypes.Any(y => filter.ApplicationTypes.Contains(y))
            );

        if (filter.GameTypes.Count > 0)
            query = query.Where(s => s.GameTypes.Any(y => filter.GameTypes.Contains(y)));

        if (years.Count > 0)
            query = query.Where(s => s.Years.Any(y => years.Contains(y)));

        if (seasons.Count > 0)
            query = query.Where(s => s.Seasons.Any(y => seasons.Contains(y)));

        if (episodes.Count > 0)
            query = query.Where(s => s.Episodes.Any(y => episodes.Contains(y)));

        if (!string.IsNullOrEmpty(filter.ImdbId))
            query = query.Where(s => s.ImdbId == filter.ImdbId);

        var (spots, totalCount) = !string.IsNullOrEmpty(filter.Query)
            ? await ExecuteFullTextSearch(query, filter, cancellationToken)
            : await ExecuteSearch(query, filter, cancellationToken);

        return new SpotSearchResponse { Spots = spots, TotalCount = totalCount };
    }

    public Task<int> Count(CancellationToken cancellationToken) =>
        _dbContext.Spots.CountAsync(cancellationToken);

    private async Task<(IList<Spot>, int)> ExecuteSearch(
        IQueryable<Spot> query,
        SpotSearchFilter filter,
        CancellationToken cancellationToken
    )
    {
        var count = await CountMatches(query, filter, cancellationToken);
        if (count == 0)
            return ([], count);

        var spots = await query
            .OrderByDescending(s => s.SpottedAt)
            .ThenBy(s => s.Id)
            .Skip(filter.Offset)
            .Take(filter.Limit)
            .IncludeNewznabCategories()
            .ToListAsync(cancellationToken);

        return (spots, count);
    }

    /// <summary>
    /// Counting the spots that carry one of the requested categories reads nothing but the category
    /// index, where counting the same spots on the spots table costs a scan of it. The spots table
    /// is only counted when the search narrows on something the category index does not hold.
    /// </summary>
    private Task<int> CountMatches(
        IQueryable<Spot> query,
        SpotSearchFilter filter,
        CancellationToken cancellationToken
    ) =>
        filter.FiltersOnlyByCategory
            ? _dbContext
                .SpotNewznabCategories.Where(c => filter.Categories.Contains(c.Category))
                .Select(c => c.SpotId)
                .Distinct()
                .CountAsync(cancellationToken)
            : query.CountAsync(cancellationToken);

    private Task<(IList<Spot> Spots, int Count)> ExecuteFullTextSearch(
        IQueryable<Spot> query,
        SpotSearchFilter filter,
        CancellationToken cancellationToken
    )
    {
        var keywords =
            QueryExclusionParser.Parse(filter.Query, _dbContext.Provider) ?? string.Empty;

        return _dbContext.Provider switch
        {
            DatabaseProvider.Sqlite => ExecuteFullTextSearchSqlite(
                query,
                filter,
                keywords,
                cancellationToken
            ),
            DatabaseProvider.Postgres => ExecuteFullTextSearchPostgres(
                query,
                filter,
                keywords,
                cancellationToken
            ),
            _ => throw new InvalidOperationException(
                $"Database provider '{_dbContext.Provider}' is not supported for full-text search."
            ),
        };
    }

    private async Task<(IList<Spot> Spots, int Count)> ExecuteFullTextSearchSqlite(
        IQueryable<Spot> query,
        SpotSearchFilter filter,
        string keywords,
        CancellationToken cancellationToken
    )
    {
        // Force inner join on FTS table
        var ftsQuery = query
            .Join(
                _dbContext.FtsSpots,
                spot => spot.Id,
                fts => fts.SpotId,
                (spot, fts) => new SpotWithFts { Spot = spot, Fts = fts }
            )
            .Where(x => x.Fts.Match == keywords);

        var count = await ftsQuery.CountAsync(cancellationToken);
        if (count == 0)
            return ([], count);

        var spots = await ftsQuery
            .OrderBy(x => x.Fts.Rank)
            .ThenByDescending(x => x.Spot.SpottedAt)
            .ThenBy(x => x.Spot.Id)
            .Select(x => x.Spot)
            .Skip(filter.Offset)
            .Take(filter.Limit)
            .IncludeNewznabCategories()
            .ToListAsync(cancellationToken);

        return (spots, count);
    }

    private async Task<(IList<Spot> Spots, int Count)> ExecuteFullTextSearchPostgres(
        IQueryable<Spot> query,
        SpotSearchFilter filter,
        string keywords,
        CancellationToken cancellationToken
    )
    {
        // Force inner join on FTS table
        var ftsQuery = query
            .Join(
                _dbContext.FtsSpots,
                spot => spot.Id,
                fts => fts.SpotId,
                (spot, fts) => new SpotWithFts { Spot = spot, Fts = fts }
            )
            .Where(x =>
                x.Fts.SearchVector.Matches(
                    EF.Functions.ToTsQuery(SpottarrDataConstants.FullTextSearchLanguage, keywords)
                )
            );

        var count = await ftsQuery.CountAsync(cancellationToken);
        if (count == 0)
            return ([], count);

        var spots = await ftsQuery
            .OrderByDescending(x =>
                x.Fts.SearchVector.Rank(
                    EF.Functions.ToTsQuery(SpottarrDataConstants.FullTextSearchLanguage, keywords)
                )
            )
            .ThenByDescending(x => x.Spot.SpottedAt)
            .ThenBy(x => x.Spot.Id)
            .Select(x => x.Spot)
            .Skip(filter.Offset)
            .Take(filter.Limit)
            .IncludeNewznabCategories()
            .ToListAsync(cancellationToken);

        return (spots, count);
    }

    private sealed record SpotWithFts
    {
        public required Spot Spot { get; init; }
        public required FtsSpot Fts { get; init; }
    }
}
