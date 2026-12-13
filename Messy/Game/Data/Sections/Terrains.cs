using Loum.Authoring;
using Loum.Core;
using Messy.Game.Traits;

namespace Messy.Game;

/// <summary>
/// A terrain of the game's data, an entry of its <c>terrains:</c> section: what a tile of the map is (grass, water,
/// rock), what crossing it costs each kind of movement, and whether a building may stand on it. Named in code by its
/// handle, <c>Terrains.Rock</c>, and on the session's map by its name, <c>terrains.rock</c>; a <c>SetTerrain</c> turns
/// tiles to it. A unit moving by a kind the terrain doesn't list can't cross it, so <c>cost: {}</c> is a terrain
/// nothing crosses. What it looks like is the presenter's, by its key.
/// </summary>
/// <remarks>Decision 425; whether a building may stand on it is decision 497's. No look color here.</remarks>
[SectionData("terrains")]
public partial struct TerrainEntry
{
    /// <summary>
    /// What crossing a tile of it costs, by kind of movement: a whole number from 1 to 255. A search takes the
    /// cheapest route, and a unit's speed is divided by the cost of the tile it's on: on a terrain costing 2 it takes
    /// twice as long.
    /// </summary>
    [Count(Min = 1, Max = Map.MaxCost)]
    public NameMap Cost;

    /// <summary>
    /// Whether a building may stand on a tile of it: <c>buildable: true</c> in the data; left out, it may not.
    /// </summary>
    /// <remarks>Decision 497.</remarks>
    public bool? Buildable;

    private static void Check(in TerrainEntry terrain, Id<TerrainEntry> self, DataCheck check)
    {
        var terrains = MessyTerrains.Of(check.Data);
        foreach (var (moves, _) in terrain.Cost)
        {
            // Decision 425: a kind no unit moves by crosses nothing in the map's routes, and is likely a typing mistake.
            if (!terrains.Uses(moves))
            {
                check.Warning(
                    nameof(Cost),
                    $"No unit moves by `{moves}` (a `mobile` unit's `moves`): `{check.Data.Key(self)}`'s cost for it is never read."
                );
            }
        }
        // What's of the whole section is said once, at its first terrain. The route kinds the units' kinds of movement
        // and bodies make are counted at the first unit (decision 474).
        if (!ReferenceEquals(check.Data.Ids<TerrainEntry>()[0], self))
            return;
        if (terrains.Count > MessyTerrains.MaxCount)
        {
            check.Error(
                nameof(Cost),
                $"`terrains:` has {terrains.Count} entries: a map tells at most {MessyTerrains.MaxCount} apart."
            );
        }
        foreach (var (key, _) in MessyMap.Shares)
        {
            if (terrains.Place(key) < 0)
            {
                check.Error(
                    nameof(Cost),
                    $"The map's generator gives tiles `{key}` (decision 412), which `terrains:` doesn't have: add `{key}`."
                );
            }
        }
        CheckBuildable(check);
    }

    // Decision 497: a building is placed only where every tile its footprint covers is buildable, so with no
    // buildable terrain no constructible building is ever placed.
    private static void CheckBuildable(DataCheck check)
    {
        if (AnyBuildable(check.Data))
            return;
        var (first, count) = ConstructibleBuildings(check.Data);
        if (first is null)
            return;
        var which = count switch
        {
            1 => $"`{check.Data.Key(first)}`, a constructible building,",
            2 => $"`{check.Data.Key(first)}` and 1 other constructible building",
            _ => $"`{check.Data.Key(first)}` and {count - 1} other constructible buildings",
        };
        check.Warning(
            nameof(Buildable),
            $"No terrain is `buildable: true`, so {which} can't be placed anywhere (decision 497): write `buildable: true` on the terrains a building may stand on."
        );
    }

    private static bool AnyBuildable(GameData data)
    {
        foreach (ref readonly var terrain in data.Entries<TerrainEntry>())
        {
            if (terrain.Buildable == true)
                return true;
        }
        return false;
    }

    // The first constructible building, by key, and how many there are.
    private static (Id<BuildingEntry>? First, int Count) ConstructibleBuildings(GameData data)
    {
        Id<BuildingEntry>? first = null;
        var count = 0;
        foreach (var building in data.Ids<BuildingEntry>())
        {
            if (!data.Entry(building).Traits.Has<ConstructibleData>())
                continue;
            first ??= building;
            count++;
        }
        return (first, count);
    }
}
