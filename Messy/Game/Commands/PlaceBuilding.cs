using Loum.Authoring;
using Loum.Core;
using Messy.Game.Tables;

namespace Messy.Game.Commands;

/// <summary>
/// A building placed on the map (decisions 497, 498 and 503), a site from the tick it runs: it stands on the centre of
/// tile (<paramref name="X"/>, <paramref name="Y"/>), its footprint's center tile, the lower middle for an even size,
/// and every tile its footprint covers must be on the map, buildable and free, or it's rejected with a
/// <see cref="PlaceRefusal"/>.
/// </summary>
/// <param name="Building">The building, an entry of the data's <c>buildings:</c>: <c>data.Id(Buildings.Warehouse).AsRef</c>.</param>
/// <param name="X">The column of the tile it stands on.</param>
/// <param name="Y">The row of that tile.</param>
[Refusals(typeof(PlaceRefusal))]
public readonly record struct PlaceBuilding(Ref<BuildingEntry> Building, int X, int Y)
{
    /// <summary>The command for a building named by its handle (decision 117), <c>PlaceBuilding.Of(data, Buildings.Warehouse, 30, 30)</c>.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The data has no such building.</exception>
    public static PlaceBuilding Of(GameData data, EntryKey<BuildingEntry> building, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new PlaceBuilding(data.Id(building).AsRef, x, y);
    }
}

/// <summary>
/// Why a <see cref="PlaceBuilding"/> was rejected: a <see cref="CommandRejected.Reason"/>, as an int. The first three
/// are a tile's <see cref="TileStatus"/> of the same number, in the order the worst is told: keep them in step.
/// </summary>
public enum PlaceRefusal
{
    /// <summary>A tile the building would cover is off the map.</summary>
    OffMap = 1,

    /// <summary>A tile the building would cover isn't <c>buildable</c>.</summary>
    NotBuildable = 2,

    /// <summary>
    /// A tile the building would cover has a sub-tile blocked, by a map object or another building.
    /// </summary>
    Blocked = 3,

    /// <summary>
    /// The value names no constructible building of the data: none at all, or one without <c>constructible</c>.
    /// </summary>
    NoSuchBuilding = 4,

    /// <summary>
    /// The map was read from a file (<c>run --map</c>, decision 490): it takes no edit.
    /// </summary>
    ReadOnlyMap = 5,
}

/// <summary>
/// What one tile a building would cover says of the placement (decision 497): free, or why not. Each but
/// <see cref="Free"/> is the <see cref="PlaceRefusal"/> of the same number, a smaller one the worse: keep them in step.
/// </summary>
public enum TileStatus : byte
{
    /// <summary>On the map, buildable and with no sub-tile blocked: the building may cover it.</summary>
    Free = 0,

    /// <summary>Off the map.</summary>
    OffMap = 1,

    /// <summary>Its terrain isn't <c>buildable</c>.</summary>
    NotBuildable = 2,

    /// <summary>A sub-tile of it is blocked, by a map object or another building.</summary>
    Blocked = 3,
}

/// <summary>A tile a building would cover, a tile of the map, and what it says of the placement.</summary>
/// <param name="X">Its column on the map.</param>
/// <param name="Y">Its row.</param>
/// <param name="Status">Free, or why not.</param>
public readonly record struct PlaceTile(int X, int Y, TileStatus Status);

/// <summary>
/// The answer to whether a building may stand there (decision 497): its refusal, none when it may, and every tile it
/// would cover with its own status, so a presenter shows which tile is wrong (#281). Made once by whoever asks, sized
/// to the largest footprint, and filled again by each check: no allocation after it's made.
/// </summary>
public sealed class PlaceAnswer
{
    private readonly PlaceTile[] _tiles;
    private int _count;

    /// <summary>
    /// An answer holding as many tiles as the largest footprint of <paramref name="rules"/>: what a presenter makes once
    /// for its ghost (decision 506, amended), and fills again each frame.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="rules"/> is null.</exception>
    public PlaceAnswer(PlacementRules rules)
        : this((rules ?? throw new ArgumentNullException(nameof(rules))).MostTiles) { }

    /// <summary>An answer holding up to <paramref name="most"/> tiles: <see cref="BuildingIndices.MostTiles"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="most"/> is less than 1.</exception>
    internal PlaceAnswer(int most)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(most, 1);
        _tiles = new PlaceTile[most];
    }

    /// <summary>How many tiles it holds at most.</summary>
    internal int Capacity => _tiles.Length;

    /// <summary>Why the building may not stand there; null when it may.</summary>
    public PlaceRefusal? Refusal { get; private set; }

    /// <summary>The tiles it would cover, in its footprint's order, each with its status; none when the building is no constructible one.</summary>
    public ReadOnlySpan<PlaceTile> Tiles => _tiles.AsSpan(0, _count);

    /// <summary>Empties it for a new check.</summary>
    internal void Start()
    {
        _count = 0;
        Refusal = null;
    }

    /// <summary>Adds a tile the building would cover.</summary>
    /// <exception cref="InvalidOperationException">It holds as many as it was made for: make it with <see cref="BuildingIndices.MostTiles"/>.</exception>
    internal void Add(PlaceTile tile)
    {
        if (_count == _tiles.Length)
        {
            throw new InvalidOperationException(
                $"The answer holds {_tiles.Length} tiles: make it with BuildingIndices.MostTiles, the largest footprint."
            );
        }
        _tiles[_count++] = tile;
    }

    /// <summary>Says why the building may not stand there.</summary>
    internal void Refuse(PlaceRefusal refusal) => Refusal = refusal;
}

/// <summary>
/// What a placement reads of a map (#280, decision 506 amended): the sim's map on the command's tick, a presenter's copy
/// for its ghost, so both run the one rule. A tile's terrain is by its place in the <see cref="PlacementRules"/>' table:
/// the sim's map's own; a presenter's copy matches its terrains to the data's by key, a map read from a file numbering
/// them in its own order.
/// </summary>
public interface IPlacementGround
{
    /// <summary>True when the map takes no edit (a map read from a file, decision 490): every placement on it is refused.</summary>
    bool IsReadOnly { get; }

    /// <summary>True when tile (<paramref name="x"/>, <paramref name="y"/>) is on the map.</summary>
    bool Holds(int x, int y);

    /// <summary>The terrain of tile (<paramref name="x"/>, <paramref name="y"/>), on the map, by its place.</summary>
    int Terrain(int x, int y);

    /// <summary>The sub-tiles the footprints standing there block on tile (<paramref name="x"/>, <paramref name="y"/>), on the map; 0 for none.</summary>
    ulong Mask(int x, int y);
}

/// <summary>
/// Whether a building may stand on a tile (decisions 497 and 503): the one rule <see cref="PlaceBuilding"/> runs on its
/// tick over the sim's map, and a presenter runs each frame over its own copy for its ghost (decision 506, amended),
/// never worked out a second time. A map that takes no edit refuses it first (<see cref="PlaceRefusal.ReadOnlyMap"/>),
/// on either side.
/// </summary>
public static class Placement
{
    /// <summary>
    /// Fills <paramref name="into"/> with whether <paramref name="building"/> may stand on the centre of tile
    /// (<paramref name="x"/>, <paramref name="y"/>) of <paramref name="ground"/>: <see cref="PlaceRefusal.ReadOnlyMap"/>
    /// for a ground that takes no edit, whatever the building; then <see cref="PlaceRefusal.NoSuchBuilding"/> for a value
    /// that's no constructible building of <paramref name="rules"/>, either with no tile; otherwise every tile it would cover, each
    /// with its status. The answer's refusal is the worst of its tiles': off the map, then not buildable, then blocked.
    /// Every tile is looked at, past the first refused, so each shows its own; a tile past <c>int</c>'s range is off the
    /// map. Allocates nothing.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="into"/> holds fewer tiles than the building covers.</exception>
    public static void Check(
        IPlacementGround ground,
        PlacementRules rules,
        Ref<BuildingEntry> building,
        int x,
        int y,
        PlaceAnswer into
    )
    {
        ArgumentNullException.ThrowIfNull(rules);
        Check(ground, rules, rules.Buildings.Index.NumberOf(building), x, y, into);
    }

    /// <summary>
    /// As <see cref="Check(IPlacementGround, PlacementRules, Ref{BuildingEntry}, int, int, PlaceAnswer)"/>, the building
    /// by its number in <paramref name="rules"/>' buildings: what a test's own table, which names no entry of the data,
    /// is asked by.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="into"/> holds fewer tiles than the building covers.</exception>
    internal static void Check(
        IPlacementGround ground,
        PlacementRules rules,
        int number,
        int x,
        int y,
        PlaceAnswer into
    )
    {
        ArgumentNullException.ThrowIfNull(ground);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(into);
        var buildings = rules.Buildings;
        // Before Start, so an answer made for another table (one kept across a hot reload) is refused as it was, never
        // left half filled and refused by none, which would read as a place it may stand.
        if (buildings.Constructible(number) && buildings.Tiles(number).Length > into.Capacity)
        {
            throw new InvalidOperationException(
                $"The answer holds {into.Capacity} tiles and the building covers {buildings.Tiles(number).Length}: make it with this table's MostTiles."
            );
        }
        into.Start();
        // The map's before the building's, as SetTerrain's: a map that takes no edit has no tile to show wrong.
        if (ground.IsReadOnly)
        {
            into.Refuse(PlaceRefusal.ReadOnlyMap);
            return;
        }
        if (!buildings.Constructible(number))
        {
            into.Refuse(PlaceRefusal.NoSuchBuilding);
            return;
        }
        var worst = TileStatus.Free;
        foreach (var (dx, dy) in buildings.Tiles(number))
        {
            int tx = x + dx,
                ty = y + dy;
            var status = StatusOf(ground, rules, tx, ty);
            into.Add(new PlaceTile(tx, ty, status));
            if (status != TileStatus.Free && (worst == TileStatus.Free || status < worst))
                worst = status;
        }
        // The point it stands on, its center tile's centre, is on the map too, covered or not (decision 500 lets a grid leave
        // it free): the map holds no object off it.
        if (!ground.Holds(x, y))
            worst = TileStatus.OffMap;
        if (worst != TileStatus.Free)
            into.Refuse((PlaceRefusal)worst);
    }

    // One tile, in the order its refusals are told. Off the map, its terrain and masks aren't asked: they throw there.
    // A tile a shape cuts by its centre alone, its mask 0, is free: decision 497 refuses a blocked sub-tile.
    private static TileStatus StatusOf(IPlacementGround ground, PlacementRules rules, int x, int y)
    {
        if (!ground.Holds(x, y))
            return TileStatus.OffMap;
        if (!rules.Buildable(ground.Terrain(x, y)))
            return TileStatus.NotBuildable;
        return ground.Mask(x, y) != 0 ? TileStatus.Blocked : TileStatus.Free;
    }
}
