using Loum.Authoring;
using Loum.Core;
using Loum.Values;
using Messy.Game.TraitData;

namespace Messy.Game;

/// <summary>A family (<c>families:</c>): the root of a faction's chain, shared by everything below it.</summary>
[SectionData("families", Scope = "family")]
public partial struct FamilyEntry
{
    /// <summary>The traits that apply to every faction of the family and their units.</summary>
    public TraitBlock Traits;

    /// <summary>The family's own side, one for the whole family (decisions 271 and 327): its averages.</summary>
    public TraitBlock? Shared;
}

/// <summary>A faction (<c>factions:</c>): a family's member, the player recruits whole factions.</summary>
[SectionData("factions", Scope = "faction")]
public partial struct FactionEntry
{
    /// <summary>The family it belongs to.</summary>
    public Id<FamilyEntry> Is;

    /// <summary>The traits every unit of the faction gets.</summary>
    public TraitBlock Traits;

    /// <summary>The faction's own side, one for the whole faction (decisions 271 and 327): its averages.</summary>
    public TraitBlock? Shared;

    /// <summary>The units recruiting it brings, each a whole number of at least 1 (decision 74), at most what one spawn holds.</summary>
    [Count(Min = 1, Max = int.MaxValue)]
    public IdMap<UnitEntry, long> Recruits;

    // Decision 74: a faction brings its own units, so each one's chain reaches it.
    private static void Check(in FactionEntry faction, Id<FactionEntry> self, DataCheck check)
    {
        foreach (var (unit, _) in faction.Recruits)
        {
            if (!check.Data.Chain(unit).Contains(self))
            {
                check.Error(
                    nameof(Recruits),
                    unit,
                    $"`{check.Data.Key(unit)}` isn't a `{check.Data.Key(self)}`: its `is` chain doesn't reach this faction."
                );
            }
        }
    }
}

/// <summary>How a game starts (<c>start:</c>, decision 120): Messy's own, read by <see cref="MessyStart"/>.</summary>
[SectionData("start", Single = true)]
public partial struct StartSettings
{
    /// <summary>How many factions the player picks, at least 1: each brings its recruits.</summary>
    [Count(Min = 1, Max = int.MaxValue)]
    public long Factions;
}

/// <summary>A unit (<c>units:</c>): what's spawned, one of a faction.</summary>
[SectionData("units", Spawns = true)]
public partial struct UnitEntry
{
    /// <summary>The faction it belongs to.</summary>
    public Id<FactionEntry> Is;

    /// <summary>The unit's own traits, the named traits it includes, its needs among them (decision 277).</summary>
    public TraitBlock Traits;

    // Decision 425: a unit moves by a kind of movement some terrain lists, or it could cross nothing. And decision
    // 474, said once at the first unit: the route kinds the units use, at most what a map holds routes for.
    private static void Check(in UnitEntry unit, Id<UnitEntry> self, DataCheck check)
    {
        if (ReferenceEquals(check.Data.Ids<UnitEntry>()[0], self))
            CheckRouteKinds(check);
        if (!unit.Traits.TryGet<MobileData>(out var mobile))
            return;
        var moves = mobile.Moves ?? MessyTerrains.Walk;
        if (MessyTerrains.KindIn(check.Data, moves, mobile.Body is { } body ? check.Data.Key(body) : null) >= 0)
            return;
        var said = mobile.Moves is null ? ", as a `mobile` unit that doesn't say `moves`" : "";
        check.Error(
            nameof(Traits),
            $"`{check.Data.Key(self)}` moves by `{moves}`{said}, which no terrain lists in its `cost`: it could cross nothing. List `{moves}` in the `cost` of the terrains it crosses, or write another `moves`."
        );
    }

    // Decision 474: each pair of a kind of movement and a body the units use is a set of the map's routes, reported to
    // the designer, at most `Map.MaxKinds` of them.
    private static void CheckRouteKinds(DataCheck check)
    {
        var terrains = MessyTerrains.Of(check.Data);
        if (terrains.Kinds == 0)
            return;
        var names = new string[terrains.Kinds];
        for (var kind = 0; kind < names.Length; kind++)
            names[kind] = terrains.Body(kind) is null ? $"{terrains.Name(kind)} (point)" : terrains.Name(kind);
        var listed = names.AsValueEnumerable().JoinToString(", ");
        var count = names.Length == 1 ? "1 kind" : $"{names.Length} kinds";
        check.Note($"{count} of movement for routes: {listed}.");
        if (terrains.Kinds > Map.MaxKinds)
        {
            check.Error(
                nameof(Traits),
                $"The units move by {terrains.Kinds} pairs of a kind of movement and a body ({listed}): a map holds routes for at most {Map.MaxKinds}, each pair a set of them. Give the units of a `moves` fewer bodies."
            );
        }
    }
}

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

/// <summary>
/// A terrain (<c>terrains:</c>, decision 425): what a tile of the map is, by its key, and what crossing it costs each
/// kind of movement, and whether a building may stand on it (decision 497). A unit moving by a kind the terrain doesn't
/// list can't cross it, so <c>cost: {}</c> is a terrain nothing crosses. What it looks like is the presenter's, by its
/// key: no look color here.
/// </summary>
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
    /// The tile is buildable
    /// </summary>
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

/// <summary>
/// A thing placed on the map (<c>map_objects:</c>): by the level, the map's generator or a producer, never built. A
/// tree or a boulder; what it blocks is its entry in <c>footprints:</c> (decisions 437 and 441).
/// </summary>
[SectionData("map_objects")]
public partial struct MapObjectEntry
{
    /// <summary>Its traits: what it holds to harvest, what it does when emptied.</summary>
    public TraitBlock Traits;

    private static void Check(in MapObjectEntry entry, Id<MapObjectEntry> self, DataCheck check)
    {
        // Each map object the map's generator places (decision 437, MessyMap.Placing) has a footprint: said at it.
        var key = check.Data.Key(self);
        foreach (var (placed, _) in MessyMap.Placing)
        {
            if (placed == key && !check.Data.TryFind<FootprintEntry>(key, out _))
            {
                check.Error(
                    nameof(Traits),
                    $"The map's generator places `{key}` (decision 437), which has no entry in `footprints:`: draw its collision shape and run Write footprints (decision 441)."
                );
            }
        }
        // What's of the whole section is said once, at its first entry: the map objects the generator places exist.
        if (!ReferenceEquals(check.Data.Ids<MapObjectEntry>()[0], self))
            return;
        foreach (var (placed, _) in MessyMap.Placing)
        {
            if (!check.Data.TryFind<MapObjectEntry>(placed, out _))
            {
                check.Error(
                    nameof(Traits),
                    $"The map's generator places `{placed}` (decision 437), which `map_objects:` doesn't have: add `{placed}`, and its footprint."
                );
            }
        }
    }
}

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

/// <summary>
/// A unit that walks (<c>mobile: { speed: 2.5, moves: walk, body: large }</c>, decisions 374, 411, 425 and 474): it
/// gets a <see cref="Position"/>, a <see cref="Walk"/>, and its speed and its route kind, its kind of movement and its
/// body, as a <see cref="Mobile"/>.
/// </summary>
[TraitData("mobile", On = [typeof(UnitEntry)], Sharing = Sharing.Never)]
public partial struct MobileData
{
    /// <summary>
    /// Tiles per second on a terrain costing 1, more than 0 and less than 1000: whole milli-tiles per tick (2.5 at 20
    /// ticks a second is 125). On a terrain costing more it's divided by the cost.
    /// </summary>
    [Speed(Min = 0, Max = 1000, Exclusive = true)]
    public long Speed;

    /// <summary>
    /// How it moves (decision 425): a kind of movement, one the terrains' <c>cost</c> list, <c>walk</c> when it
    /// doesn't say. It crosses the terrains that list its kind, at the cost they give it.
    /// </summary>
    public string? Moves;

    /// <summary>
    /// Its body (decision 474), one of <c>bodies:</c>: a disc it keeps clear of map objects and of the tiles it can't
    /// cross. None, a point of radius 0. Each pair of a kind of movement and a body units use is a set of the map's
    /// routes.
    /// </summary>
    public Id<BodyEntry>? Body;

    // It's nowhere until placed: its position and its walk are placed by Messy's start (Mapping), or by the walk's
    // first pass over a unit spawned in play (#108), its goal where it stands. Its kind of movement is one the
    // terrains list, or `check` refused the data; were none to list it, its route kind's place is -1, one that
    // crosses nothing and is never searched for.
    private static void Bake(in MobileData mobile, TraitBake bake)
    {
        var body = mobile.Body is { } named ? bake.Data.Key(named) : null;
        var kind = MessyTerrains.KindIn(bake.Data, mobile.Moves ?? MessyTerrains.Walk, body);
        bake.Set(new Mobile { Speed = (int)mobile.Speed, Kind = kind });
        bake.Set(Position.Nowhere);
        bake.Set(new Walk());
    }
}
