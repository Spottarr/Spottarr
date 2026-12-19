# Newznab categories are the one spot collection that gets its own table

A `Spot` carries 21 collection columns, stored as a JSON array on SQLite and an `integer[]` on
Postgres. Neither is indexable, so every category-filtered search read the whole `Spots` table: on a
1.4M-spot SQLite database the count behind the Newznab `total` attribute took 0.9s warm and 4.4s
cold, and the scan left the entire 7GB table in the page cache, which Docker reports as the
container's memory. `NewznabCategories` moves into a `SpotNewznabCategories` table keyed on
`(SpotId, Category)` with a second index on `(Category, SpotId)`. The other 20 collections stay
exactly as they are: 13 are never predicates at all, and the 7 that are only ever narrow a result set
the category index has already reduced.

The timings below were taken with a throwaway console harness against a real 1.4M-spot SQLite
database, deleted once the decisions here were settled. Re-checking any of them means writing it
again.

## Considered options

- **A GIN index on the Postgres `integer[]`.** The default provider is SQLite, which has no way to
  index a JSON array, so this fixes the experimental provider and leaves the reported problem in
  place.
- **A bitmask column.** No new table and a trivial migration, but the ~60 category values barely fit
  in 64 bits, a new category breaks the encoding, and the query still reads every row: a smaller
  constant on the same full scan.
- **Keeping the array column as the spot's own data, with the table as a pure index.** Avoids a join
  when rendering a result, at the cost of two copies of the same fact that nothing keeps in step.
- **A table per filterable collection.** Six more tables to maintain for dimensions that are only
  ever applied to a few hundred already-narrowed rows. The collection columns exist precisely to keep
  the table count down, and that reasoning still holds for everything except categories.

## Consequences

- `Spot.NewznabCategories` is a navigation instead of a collection column, so a query that renders
  spots must `Include` it. Search does, through `IncludeNewznabCategories`, as a split query so a
  spot's 32KB description is not sent once per category it carries.
- Counting is split in two. A search that only narrows on categories is counted from the category
  index (92ms); anything else is counted on `Spots`. Neither shape serves both: the `EXISTS` count
  over `Spots` measured 2.0s (2.2s after `ANALYZE`), slower than the array scan it replaced, and
  driving the page off `IN (SELECT spot ids)` instead measured 423ms against 7ms. The split is what
  the planner leaves us, not an optimization that can be dropped for simplicity.
- `SpottedAt` is deliberately *not* copied onto `SpotNewznabCategories`. Measured on real data: a broad
  category fills a page in 7ms by walking the existing `SpottedAt` index, and only a category almost
  no spot carries is slow (580ms, down from 1.1s). Fixing that tail means driving the page off the
  category table, which needs a second query shape, not just a column.
- The upgrade is two migrations. The first backfills from the stored arrays in SQL, so no spot is
  reread from Usenet or reindexed. The second drops the column, which on SQLite rebuilds the spots
  table and therefore cannot run in a transaction: it is kept alone so that a failure leaves the
  backfill applied and retries only the rebuild. Measured at 33s for 1.4M spots on an SSD.
- The SQLite file does not shrink after the rebuild. The freed pages are reused; `VACUUM` reclaims
  them.
