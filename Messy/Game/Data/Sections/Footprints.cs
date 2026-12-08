using Loum.Authoring;
using Loum.Values;

namespace Messy.Game;

/// <summary>
/// What a map object blocks (<c>footprints:</c>, decisions 441 and 444), keyed by the map object's id: its shapes, rings
/// of whole milli-tiles from its origin, the point it stands on, which the map moves to wherever it stands; and beside
/// them, for a readable diff, the rows of sub-tiles they block standing at a tile's centre, a tile cut into the map's
/// <c>sub_tiles</c> a side. Generated whole by the engine's editor tool from the artist's collision shapes into
/// <c>Generated/footprints.yaml</c> (<c>Loum.Values.Footprints</c>, decision 437): never typed by hand.
/// </summary>
[SectionData("footprints")]
public partial struct FootprintEntry
{
    /// <summary>
    /// Its shapes, each a list of rings, each a list of <c>[x, y]</c>, whole milli-tiles from the map object's origin:
    /// a sub-tile is blocked where one covers its centre.
    /// </summary>
    public Shapes Shapes;

    /// <summary>The tile its rows start from, from the one it stands at the centre of; <c>[0, 0]</c>, that one, when not written.</summary>
    public TileOffset? From;

    /// <summary>
    /// The sub-tiles its shapes block standing at a tile's centre, row by row from the lowest y, the map's
    /// <c>sub_tiles</c> a tile along a row and as many rows a tile, each <c>x</c> blocked or <c>.</c> free.
    /// </summary>
    public TileRows Rows;

    private static void Check(in FootprintEntry footprint, Id<FootprintEntry> self, DataCheck check)
    {
        var key = check.Data.Key(self);
        if (!check.Data.TryFind<MapObjectEntry>(key, out _))
        {
            check.Error(
                nameof(Rows),
                $"`{key}` names no map object: a footprint is keyed by its map object's id. Run Write footprints again: it removes the footprints of map objects that are gone."
            );
        }
        if (footprint.Shapes is not { } shapes || footprint.Rows is not { } rows)
            return; // not read: said where it's written
        // Decision 445: the rows are read at the map's sub-tiles; the map says it's none of those allowed itself.
        var n = (int)check.Data.Settings<MapSettings>().SubTiles;
        if (!TileMasks.IsSide(n))
            return;
        Footprint? rest;
        try
        {
            rest = Footprints.Of(n, shapes, Footprints.TileCentre);
        }
        catch (ArgumentException)
        {
            // Decision 437's limit, held wherever it stands: the reader holds every vertex within reach, so only the
            // span is left.
            check.Error(
                nameof(Shapes),
                $"`{key}`'s shapes span {Footprints.MaxSpan / Footprints.PerTile} tiles or more a side, so they could touch more than {TileMasks.MaxSide} where the map places it: cut the map object in parts, each with its own."
            );
            return;
        }
        // A footprint blocking nothing is a mistake: a map object that blocks nothing has none. Measured at the tile's
        // centre only, where its rows are (#156), the message saying so. One that cuts a tile by its centre alone
        // (decision 465) blocks nothing there either.
        if (rest is null || rest.Masks.Empty)
        {
            // At an even size the centre is four sub-tiles' corner: a small shape round it can miss all their centres.
            var corner =
                n % 2 == 0
                    ? $" at {n} sub-tiles a tile, an even number, that centre is the corner of four, their centres half a sub-tile off it along both axes, so a small shape round its origin can miss them all, though placed off it it may block one. Draw it to cover a sub-tile's centre there;"
                    : "";
            check.Error(
                nameof(Shapes),
                $"`{key}`'s shapes block no sub-tile standing at a tile's centre, where they're measured:{corner} a map object that blocks nothing has none."
            );
            return;
        }
        // Decision 444: the rows are what the shapes give, kept for a diff; written by hand or left from another
        // `sub_tiles`, they'd say one thing and the map do another.
        var from = footprint.From ?? default;
        if (from != rest.From || !rows.Equals(TileRows.Of(rest.Masks)))
        {
            var said = rest.From == default ? "" : $"`from: [{rest.From.X}, {rest.From.Y}]` and ";
            check.Error(
                nameof(Rows),
                $"`{key}`'s rows aren't what its shapes block standing at a tile's centre at {n} sub-tiles a tile, {said}`{TileRows.Of(rest.Masks)}`: run Write footprints again (decision 444)."
            );
        }
    }
}
