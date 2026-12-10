using Loum.Authoring;
using Loum.Core;
using Loum.Values;

namespace Messy.Game;

/// <summary>
/// The map (<c>map:</c>, decision 412): how big it is, in tiles a side. A throwaway generator gives each tile its terrain
/// from the sim's seed until the camp's own generator replaces it (<see cref="MessyMap"/>).
/// </summary>
[SectionData("map", Single = true)]
public partial struct MapSettings
{
    /// <summary>
    /// Tiles a side, the map being square: at most 2048, so the map's routes fit in memory under either search
    /// (decision 433, <see cref="MessyMap.MaxDataSize"/>): JPSW's grids are the bound, about 35 bytes a tile for
    /// each kind of movement and 60 more for each search of it at once, the sim's path workers and one more for its
    /// own thread (decision 415); at 2048, about 650 MB a kind at the default of one path worker and 1.1 GB at three.
    /// </summary>
    [Count(Min = 1, Max = MessyMap.MaxDataSize)]
    public long Size;

    /// <summary>
    /// The sub-tiles a side a tile is cut into where a map object's shapes block it (decision 445): 2, 4, 5 or 8, so a
    /// sub-tile is a whole number of milli-tiles and a tile's mask fits 64 bits. Changing it changes every footprint's
    /// rows: Write footprints writes them again.
    /// </summary>
    [Count(Min = 2, Max = 8)]
    public long SubTiles;

    /// <summary>
    /// How far back along each of a walked turn's two legs its cut starts (decision 468), in % of the shorter leg: 0 to
    /// 50, so two turns' cuts along one leg never cross; 0 for no cut, every turn sharp. 25 unless said (decision 469).
    /// A walker crosses a turn's corner in a few short straight pieces, each about a tick or two of walking, where
    /// they're clear and cost it no more than the sharp turn.
    /// </summary>
    [Percent(Min = 0, Max = 50)]
    public long? TurnCut;

    /// <summary>
    /// The most a walked turn's cut starts back along a leg, in tiles (decision 468): 0 to 16, 0 for no cut. 0.4
    /// unless said (decision 469).
    /// </summary>
    [Tiles(Min = 0, Max = 16)]
    public long? TurnCutMost;

    /// <summary>The walk's turn cuts this map's settings say (decision 469): Loum's defaults where they say none.</summary>
    internal readonly TurnCuts Cuts =>
        new((int)(TurnCut ?? TurnCuts.DefaultShare), (int)(TurnCutMost ?? TurnCuts.DefaultMost));

    private static void Check(in MapSettings map, DataCheck check)
    {
        // Decision 445: a sub-tile a whole number of milli-tiles, a tile's mask within 64 bits. Its reader holds it
        // from 2 to 8; said at `map:`, as a one-block section's check is (#156).
        if (!TileMasks.IsSide(map.SubTiles))
        {
            check.Error(
                nameof(SubTiles),
                $"`map.sub_tiles` is {map.SubTiles}: a tile is cut into {TileMasks.SidesSaid} sub-tiles a side (decision 445), so a sub-tile is a whole number of milli-tiles and a tile's mask fits 64 bits. Write one of those."
            );
        }
    }
}
