using Loum.Authoring;
using Messy.Game.Tables;

namespace Messy.Game.Commands;

/// <summary>
/// What one tile a building would cover says of the placement: free, or why the building may not cover it. A ghost
/// colours each tile by it.
/// </summary>
/// <remarks>
/// Decision 497. Each but <see cref="Free"/> is the <see cref="PlaceRefusal"/> of the same number, a smaller one the
/// worse: keep them in step.
/// </remarks>
public enum TileStatus : byte
{
    /// <summary>
    /// On the map, buildable, and no tree, boulder or building blocks any part of it: the building may cover it, the
    /// units on it moved off.
    /// </summary>
    Free = 0,

    /// <summary>Off the map.</summary>
    OffMap = 1,

    /// <summary>Not buildable: its terrain isn't <c>buildable</c> in the data.</summary>
    NotBuildable = 2,

    /// <summary>Partly or wholly taken: a tree, a boulder or another building stands on it.</summary>
    Blocked = 3,
}

/// <summary>
/// A tile a building would cover, where it is on the map, and what it says of the placement: an item of
/// <see cref="CanPlace"/>'s answer.
/// </summary>
/// <param name="X">Its column on the map.</param>
/// <param name="Y">Its row.</param>
/// <param name="Status">Free, or why not.</param>
public readonly record struct PlaceTile(int X, int Y, TileStatus Status)
{
    /// <summary>The tile and its status, <c>30,31 Blocked</c>, for a log or the console.</summary>
    public override string ToString() =>
        // D7: the console's line for an answer, never read by the sim, in the invariant culture.
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{X},{Y} {Status}");
}

/// <summary>
/// The answer to whether a building may stand on a tile: its refusal, none when it may, and every tile it would cover
/// with its own status, which <see cref="CanPlace"/> gives a presenter's ghost to show which tile is wrong. Make one
/// once, sized for the largest building, and have
/// <see cref="Placement.Check(IPlacementGround, PlacementRules, Ref{BuildingEntry}, int, int, PlaceAnswer)"/> fill it
/// again each time: it allocates nothing after it's made.
/// </summary>
/// <remarks>Decision 497; the tiles are #281's.</remarks>
internal sealed class PlaceAnswer
{
    private readonly PlaceTile[] _tiles;
    private int _count;

    /// <summary>
    /// An answer holding as many tiles as the largest building of <paramref name="rules"/> covers: what a test checking
    /// a map of its own makes once, and fills again each check.
    /// </summary>
    /// <remarks>Decision 517, amended: a presenter's ghost asks the sim, <see cref="CanPlace"/>.</remarks>
    /// <param name="rules">The rules it's checked against, the same every frame.</param>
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

    /// <summary>
    /// The tiles the building would cover, in its footprint's order, each with its status; none when the map can't be
    /// edited or the building is no constructible one.
    /// </summary>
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
/// The map a placement is checked on, as <see cref="Placement"/> reads it: the sim's map, on a command's tick and when
/// it answers <see cref="CanPlace"/>, or a test's own, its terrains turned into the rules' places by
/// <see cref="PlacementRules.TerrainPlace"/>.
/// </summary>
/// <remarks>
/// #280; decision 517, amended, has the sim answer the ghost (#383). A tile's terrain is by its place in the
/// <see cref="PlacementRules"/>' table: the sim's map's own; another map matches its terrains to the data's by key.
/// </remarks>
internal interface IPlacementGround
{
    /// <summary>True when the map can't be edited (a map read from a file): every placement on it is refused.</summary>
    /// <remarks>Decision 490.</remarks>
    bool IsReadOnly { get; }

    /// <summary>True when tile (<paramref name="x"/>, <paramref name="y"/>) is on the map.</summary>
    /// <param name="x">The tile's column.</param>
    /// <param name="y">Its row.</param>
    bool Holds(int x, int y);

    /// <summary>
    /// The terrain of tile (<paramref name="x"/>, <paramref name="y"/>), a tile on the map, by its place in the
    /// <see cref="PlacementRules"/>: <see cref="PlacementRules.TerrainPlace"/> of its name.
    /// </summary>
    /// <param name="x">The tile's column.</param>
    /// <param name="y">Its row.</param>
    int Terrain(int x, int y);

    /// <summary>
    /// The sub-tiles of tile (<paramref name="x"/>, <paramref name="y"/>), a tile on the map, that the trees, boulders
    /// and buildings standing there block, a bit each; 0 for none.
    /// </summary>
    /// <param name="x">The tile's column.</param>
    /// <param name="y">Its row.</param>
    ulong Mask(int x, int y);
}

/// <summary>
/// Whether a building may stand on a tile: the one rule <see cref="PlaceBuilding"/> runs on its tick over the sim's
/// map, and the sim runs between two ticks to answer <see cref="CanPlace"/>, which shows the player a ghost of the
/// building, each tile coloured by whether it may be covered. A map that can't be edited refuses every placement first.
/// </summary>
/// <remarks>
/// Decisions 497 and 503; the ghost is answered by the sim, decision 517 amended (#383): never worked out a second
/// time. The map that can't be edited is <see cref="PlaceRefusal.ReadOnlyMap"/>.
/// </remarks>
internal static class Placement
{
    /// <summary>
    /// Fills <paramref name="into"/> with whether <paramref name="building"/> may stand on the centre of tile
    /// (<paramref name="x"/>, <paramref name="y"/>) of <paramref name="ground"/>: <see cref="PlaceRefusal.ReadOnlyMap"/>
    /// for a ground that can't be edited, whatever the building; then <see cref="PlaceRefusal.NoSuchBuilding"/> for a
    /// value that's no constructible building of <paramref name="rules"/>, either with no tile; otherwise every tile it
    /// would cover, each with its status, and the worst of them as the answer's refusal: off the map, then not
    /// buildable, then blocked. Every tile is looked at, past the first refused, so each shows its own. Allocates
    /// nothing: call it every frame.
    /// </summary>
    /// <remarks>A tile past <c>int</c>'s range is off the map.</remarks>
    /// <param name="ground">The map: the sim's, or a test's own.</param>
    /// <param name="rules">The data's rules, <see cref="PlacementRules.Of"/>.</param>
    /// <param name="building">
    /// The building, an entry of the data's <c>buildings:</c>: <c>data.Id(Buildings.Warehouse).AsRef</c>.
    /// </param>
    /// <param name="x">
    /// The column of the tile its footprint's centre tile stands on, as <see cref="PlaceBuilding"/> takes it.
    /// </param>
    /// <param name="y">The row of that tile.</param>
    /// <param name="into">
    /// The answer, filled anew: made once, with <see cref="PlaceAnswer.PlaceAnswer(PlacementRules)"/>.
    /// </param>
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
