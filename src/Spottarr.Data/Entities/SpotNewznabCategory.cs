using Spottarr.Data.Entities.Enums;

namespace Spottarr.Data.Entities;

/// <summary>
/// The assignment of a newznab category to a spot. Categories live in their own table because they
/// are the one spot attribute that every *Arr client filters on, and a collection column cannot be
/// indexed on either provider.
/// </summary>
public sealed class SpotNewznabCategory
{
    public int SpotId { get; set; }
    public NewznabCategory Category { get; set; }
    public Spot? Spot { get; set; }
}
