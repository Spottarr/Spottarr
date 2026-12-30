using Spottarr.Data.Entities;
using Spottarr.Services.Contracts;
using Spottarr.Services.Spotnet;
using Spottarr.Services.Spots;
using Usenet.Nntp.Models;

namespace Spottarr.Tests;

/// <summary>
/// Serves the given spots as if they were read from usenet. Spots listed as unreadable have no usable
/// spot XML and are left unenriched.
/// </summary>
internal sealed class StubSpotnetSpotService(
    IReadOnlyList<Spot> spots,
    params long[] unreadableMessageNumbers
) : ISpotnetSpotService
{
    public Task<IReadOnlyList<Spot>> FetchSpotHeaders(
        NntpArticleRange batch,
        CancellationToken cancellationToken
    ) =>
        Task.FromResult<IReadOnlyList<Spot>>([
            .. spots.Where(s => s.MessageNumber >= batch.From && s.MessageNumber <= batch.To),
        ]);

    public async Task FetchSpotDetails(
        IReadOnlyList<Spot> spots,
        int maxDegreeOfParallelism,
        CancellationToken cancellationToken
    )
    {
        foreach (var spot in spots)
            await RereadSpot(spot, cancellationToken);
    }

    public Task<SpotReadOutcome> RereadSpot(Spot spot, CancellationToken cancellationToken)
    {
        if (unreadableMessageNumbers.Contains(spot.MessageNumber))
            spot.IndexedAt = null;
        else
            SpotEnricher.Enrich(spot, DateTime.UtcNow);

        return Task.FromResult(SpotReadOutcome.Read);
    }
}
