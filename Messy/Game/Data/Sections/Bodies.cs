using Loum.Authoring;

namespace Messy.Game;

/// <summary>
/// A body (<c>bodies:</c>, decision 474), named by a unit's <c>mobile: { body: large }</c>: how much room the unit
/// takes, a disc of <see cref="Radius"/> it keeps clear of every map object's shape and every tile it can't cross. Each
/// pair of a kind of movement and a body the units use is one more set of the map's routes.
/// </summary>
[SectionData("bodies")]
public partial struct BodyEntry
{
    /// <summary>The largest radius a body has, in milli-tiles: half a tile, so a unit still fits a corridor a tile wide.</summary>
    internal const long MaxRadius = 500;

    /// <summary>
    /// The disc's radius, in tiles: 0 to 0.5, so the unit still fits a corridor one tile wide. A unit with this body
    /// keeps its centre at least this far from every tile it can't cross and the map's edge, and further than this
    /// from a map object's shape.
    /// </summary>
    [Tiles(Min = 0)]
    public long Radius;

    private static void Check(in BodyEntry body, Id<BodyEntry> self, DataCheck check)
    {
        if (body.Radius <= MaxRadius)
            return;
        check.Error(
            nameof(Radius),
            $"`{check.Data.Key(self)}`'s radius is {MessyTerrains.Tiles(body.Radius)} tiles: a body's is 0 to 0.5 tile, so a unit still fits a corridor one tile wide."
        );
    }
}
