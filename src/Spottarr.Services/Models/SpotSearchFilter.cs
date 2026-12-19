using Spottarr.Data.Entities.Enums;

namespace Spottarr.Services.Models;

public sealed class SpotSearchFilter
{
    public int Id { get; init; }
    public int Offset { get; init; }
    public int Limit { get; init; }
    public string? Query { get; init; }
    public HashSet<NewznabCategory> Categories { get; init; } = [];
    public HashSet<SpotType> Types { get; init; } = [];
    public HashSet<ImageType> ImageTypes { get; init; } = [];
    public HashSet<AudioType> AudioTypes { get; init; } = [];
    public HashSet<ApplicationType> ApplicationTypes { get; init; } = [];
    public HashSet<GameType> GameTypes { get; init; } = [];
    public HashSet<int> Years { get; init; } = [];
    public HashSet<int> Seasons { get; init; } = [];
    public HashSet<int> Episodes { get; init; } = [];
    public string? ImdbId { get; init; }

    /// <summary>
    /// True when categories are the only thing this search narrows on, which is what the *Arr rss
    /// syncs send. Such a search matches a set of spots the category index can answer by itself.
    /// </summary>
    public bool FiltersOnlyByCategory =>
        Categories.Count > 0
        && Id == 0
        && string.IsNullOrEmpty(Query)
        && string.IsNullOrEmpty(ImdbId)
        && Types.Count == 0
        && ImageTypes.Count == 0
        && AudioTypes.Count == 0
        && ApplicationTypes.Count == 0
        && GameTypes.Count == 0
        && Years.Count == 0
        && Seasons.Count == 0
        && Episodes.Count == 0;
}
