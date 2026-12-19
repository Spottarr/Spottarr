using Microsoft.EntityFrameworkCore;
using Spottarr.Data.Entities;

namespace Spottarr.Services.Spots;

internal static class SpotQueryExtensions
{
    /// <summary>
    /// Loads the categories of the resulting page as a second query, so that a spot's description is
    /// not sent once per category it carries.
    /// </summary>
    public static IQueryable<Spot> IncludeNewznabCategories(this IQueryable<Spot> query) =>
        query.Include(s => s.NewznabCategories).AsSplitQuery();
}
