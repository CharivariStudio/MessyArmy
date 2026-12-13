using Loum.Authoring;
using Loum.Values;

namespace Loum.Presentation;

/// <summary>
/// The presenter's copy of the game's map, as of the last snapshot: each tile's terrain, the objects placed on it and
/// the parts of tiles their footprints block, and the route kinds units move by. Every view reads the map here, never
/// in the sim: get it from the session's <see cref="SimSession.Map"/>, which keeps it up to date after each step, and
/// watch <see cref="Edits"/> to know when to draw it again. It holds nothing of an engine or a game, so a Unity
/// presenter, or a session fed over a network, keeps the same. Empty, 0 tiles a side, while the game shows no map.
/// </summary>
/// <remarks>
/// Decision 506, "How the map gets there" in Docs/Architecture.md: made from the snapshot holding the whole map, then
/// updated from each later snapshot's changes (<see cref="SnapshotMap"/>) by its session, right after it builds the
/// snapshot. The sub-tiles a footprint blocks are worked out here from its kind's shapes, by the sim's own rule
/// (<see cref="Footprints.Of(int, Shapes, ValueTuple{int, int})"/>).
/// </remarks>
/// <example>
/// A tile's terrain, named by the bake's handle:
/// <code source="Docs/Presenter/Snippets/Map.cs" region="Terrain" lang="csharp"/>
/// A view drawing the map again where a frame's ticks edited it:
/// <code source="Docs/Presenter/Snippets/Map.cs" region="Changes" lang="csharp"/>
/// </example>
public sealed class ClientMap
{
    private string[] _terrains = [];
    private byte[] _tiles = [];
    private string[] _kinds = [];
    private Shapes?[] _shapes = [];
    private MapPlacement[] _placed = []; // the first _count, in the order they came
    private Footprint?[] _footprints = []; // each one's, beside it: what a removal masks the map again from
    private int _count;
    private readonly Dictionary<int, ulong> _masks = []; // each tile a footprint cuts, by y × Width + x; looked up only
    private MapRouteKind[] _routeKinds = [];

    /// <summary>Only a session makes one.</summary>
    internal ClientMap() { }

    /// <summary>The map's tiles along x: 0 while the game shows no map.</summary>
    public int Width { get; private set; }

    /// <summary>The map's tiles along y: 0 while the game shows no map.</summary>
    public int Height { get; private set; }

    /// <summary>
    /// How many sub-tiles a side a tile is cut into where an object's footprint stands, so that an object can block
    /// part of a tile: the side of the grid <see cref="Mask(int, int)"/>'s bits cover.
    /// </summary>
    /// <remarks>Decision 445.</remarks>
    public int SubTiles { get; private set; }

    /// <summary>
    /// How many changes the map has taken since the session started, the whole map counting one. A view that drew the
    /// map keeps the count it drew at, and draws again when this isn't it any more. A view that draws again only a
    /// snapshot's <see cref="SnapshotMap.Changes"/> checks first that its count plus theirs is this: when two snapshots
    /// were built before its frame (a step at once, then the frame's), the first's changes are gone, and it draws
    /// everything again.
    /// </summary>
    public long Edits { get; private set; }

    /// <summary>
    /// Each terrain's name, by its place, as the data names it (<c>terrains.grass</c>): what a tile holds.
    /// </summary>
    public IReadOnlyList<string> Terrains => _terrains;

    /// <summary>
    /// Each tile's terrain, by its place in <see cref="Terrains"/>, row by row: tile <c>(x, y)</c> at
    /// <c>y × Width + x</c>.
    /// </summary>
    public ReadOnlySpan<byte> Tiles => _tiles;

    /// <summary>Each kind of object's name, by its place, as the data names it (<c>map_objects.tree</c>).</summary>
    public IReadOnlyList<string> Kinds => _kinds;

    /// <summary>
    /// The objects placed on the map: those of the whole map in the order the game kept them, then each placed since
    /// after them, as they came.
    /// </summary>
    public ReadOnlySpan<MapPlacement> Placed => _placed.AsSpan(0, _count);

    /// <summary>
    /// Each route kind the map's routes are searched for, a kind of movement and a body's size, by its place: a unit's
    /// <c>Mobile</c> names its own by that place.
    /// </summary>
    /// <remarks>Decision 474.</remarks>
    public IReadOnlyList<MapRouteKind> RouteKinds => _routeKinds;

    /// <summary>
    /// The place of the route kind a walker with no body takes: what a view shows with no unit picked; -1 when no unit
    /// walks so.
    /// </summary>
    public int Walker { get; private set; } = -1;

    /// <summary>
    /// True when the game refuses every edit of its map: a map read from a file, in a dev build. Set with the whole
    /// map, never by a change; false while the game shows no map.
    /// </summary>
    /// <remarks><c>run --map</c>, decision 490.</remarks>
    public bool ReadOnly { get; private set; }

    /// <summary>A tile's terrain, by its place in <see cref="Terrains"/>.</summary>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public int At(int x, int y) => _tiles[Index(x, y)];

    /// <summary>
    /// The sub-tiles of a tile that the footprints of the objects standing on it block, as a mask of
    /// <see cref="SubTiles"/> squared bits: the bit <c>N × sy + sx</c>, N being <see cref="SubTiles"/>, is the sub-tile
    /// <c>sx</c> along x and <c>sy</c> along y (<see cref="TileMasks.Bit"/>).
    /// </summary>
    /// <remarks>Decisions 437 and 445.</remarks>
    /// <param name="x">The tile's column, from 0.</param>
    /// <param name="y">The tile's row, from 0.</param>
    /// <returns>The mask; 0 when nothing blocks any of the tile.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public ulong Mask(int x, int y) => _masks.TryGetValue(Index(x, y), out var mask) ? mask : 0;

    /// <summary>The collision shapes of a kind of object: what its footprint is cut from.</summary>
    /// <param name="kind">The kind, by its place in <see cref="Kinds"/>.</param>
    /// <returns>Null when the kind has no footprint, or no kind has that place.</returns>
    public Shapes? Shapes(int kind) => (uint)kind < (uint)_shapes.Length ? _shapes[kind] : null;

    /// <summary>
    /// What an object placed on the map blocks where it stands: its kind's shapes moved to its point, as the masks of
    /// the tiles they cut from <see cref="Footprint.From"/>, a tile of the map.
    /// </summary>
    /// <remarks>Decision 444.</remarks>
    /// <param name="placed">The object, one of <see cref="Placed"/> or of a change's.</param>
    /// <returns>Null when it cuts no tile, or its kind has no footprint.</returns>
    public Footprint? Footprint(MapPlacement placed) =>
        Shapes(placed.Kind) is { } shapes ? Footprints.Of(SubTiles, shapes, (placed.X, placed.Y)) : null;

    /// <summary>
    /// The place in <see cref="Terrains"/> of the terrain a bake's handle names: <c>map.TerrainOf(Terrains.Grass)</c>.
    /// Name a terrain this way, never by its key, so that one renamed in the data stops the presenter's build.
    /// </summary>
    /// <remarks>Decision 117.</remarks>
    /// <typeparam name="T">The section the handle is of.</typeparam>
    /// <param name="terrain">The terrain's handle.</param>
    /// <returns>The terrain's place; -1 when the map hasn't that terrain, or there's no map.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="terrain"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The handle is of a section no terrain is of: no terrain's handle.
    /// </exception>
    public int TerrainOf<T>(EntryKey<T> terrain)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(terrain);
        return PlaceOf(_terrains, terrain.ToString(), "terrain", nameof(terrain));
    }

    /// <summary>
    /// The place in <see cref="Kinds"/> of the kind of object a bake's handle names:
    /// <c>map.KindOf(MapObjects.Tree)</c>. Name a kind this way, never by its key, so that one renamed in the data
    /// stops the presenter's build.
    /// </summary>
    /// <remarks>Decision 117.</remarks>
    /// <typeparam name="T">The section the handle is of.</typeparam>
    /// <param name="kind">The kind's handle.</param>
    /// <returns>The kind's place; -1 when the map hasn't that kind, or there's no map.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="kind"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// The handle is of a section no kind of object is of: no object's handle.
    /// </exception>
    public int KindOf<T>(EntryKey<T> kind)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(kind);
        return PlaceOf(_kinds, kind.ToString(), "kind of object", nameof(kind));
    }

    // The place of the entry named `name`, `section.key`, among `names`; -1 for none. A name of a section none of them is
    // of is a handle of another section's, which the presenter can't have meant: refused, not -1.
    private static int PlaceOf(string[] names, string name, string what, string parameter)
    {
        var place = Array.IndexOf(names, name);
        if (place >= 0 || names.Length == 0)
            return place;
        var section = name.AsSpan(0, name.IndexOf('.', StringComparison.Ordinal) + 1); // its section and the dot
        foreach (var each in names)
        {
            if (each.AsSpan().StartsWith(section, StringComparison.Ordinal))
                return -1;
        }
        throw new ArgumentException($"`{name}` is no {what}'s handle: name one of its section's.", parameter);
    }

    /// <summary>The radius of a route kind's body, in milli-tiles: 0 for a point, and for no route kind.</summary>
    /// <param name="routeKind">The route kind, by its place in <see cref="RouteKinds"/>.</param>
    public int Radius(int routeKind) => (uint)routeKind < (uint)_routeKinds.Length ? _routeKinds[routeKind].Radius : 0;

    /// <summary>
    /// A route kind's name as a designer reads it, <c>walk with large</c>, say; empty for no route kind.
    /// </summary>
    /// <param name="routeKind">The route kind, by its place in <see cref="RouteKinds"/>.</param>
    public string RouteName(int routeKind) =>
        (uint)routeKind < (uint)_routeKinds.Length ? _routeKinds[routeKind].Name : "";

    // Tile (x, y)'s place row by row.
    private int Index(int x, int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
        return (y * Width) + x;
    }

    /// <summary>
    /// The map as <paramref name="map"/> leaves it: made anew from the whole map it holds, if it does, then each of its
    /// changes in order. Nothing allocated for a snapshot with no change, nor for a change of terrain.
    /// </summary>
    internal void Apply(SnapshotMap map)
    {
        if (map.Whole)
        {
            Width = map.Width;
            Height = map.Height;
            SubTiles = map.SubTiles;
            _terrains = [.. map.Terrains];
            _tiles = map.Tiles.ToArray();
            _kinds = [.. map.Kinds];
            _shapes = new Shapes?[_kinds.Length];
            for (var kind = 0; kind < _shapes.Length; kind++)
                _shapes[kind] = map.Shapes(kind);
            _placed = map.Placed.ToArray();
            _footprints = new Footprint?[_placed.Length];
            _count = _placed.Length;
            for (var i = 0; i < _count; i++)
                _footprints[i] = Footprint(_placed[i]);
            _routeKinds = [.. map.RouteKinds];
            Walker = map.Walker;
            ReadOnly = map.ReadOnly;
            Mask();
            Edits++;
        }
        foreach (var change in map.Changes)
        {
            switch (change.Kind)
            {
                case MapChangeKind.Terrain:
                    for (var y = change.Y; y < change.Y + change.Height; y++)
                        _tiles.AsSpan((y * Width) + change.X, change.Width).Fill((byte)change.Value);
                    break;
                case MapChangeKind.Placed:
                    Add(change.Placement);
                    Mask(_footprints[_count - 1]);
                    break;
                default:
                    // A mask joins every footprint on its tile, which nothing takes apart: each joined again.
                    if (Remove(change.Placement))
                        Mask();
                    break;
            }
            Edits++;
        }
    }

    // Every tile's mask made again from the objects placed: their footprints as made when they came, nothing allocated.
    private void Mask()
    {
        _masks.Clear();
        for (var i = 0; i < _count; i++)
            Mask(_footprints[i]);
    }

    // `placed` after the others, with its footprint, the arrays doubled when they're full.
    private void Add(MapPlacement placed)
    {
        if (_count == _placed.Length)
        {
            Array.Resize(ref _placed, Math.Max(16, _count * 2));
            Array.Resize(ref _footprints, _placed.Length);
        }
        _placed[_count] = placed;
        _footprints[_count++] = Footprint(placed);
    }

    // The first object placed as `removed` is taken off, those after it moved up: false when there's none.
    private bool Remove(MapPlacement removed)
    {
        var at = Array.IndexOf(_placed, removed, 0, _count);
        if (at < 0)
            return false;
        Array.Copy(_placed, at + 1, _placed, at, _count - at - 1);
        Array.Copy(_footprints, at + 1, _footprints, at, _count - at - 1);
        _footprints[--_count] = null;
        return true;
    }

    // The tiles `footprint` cuts, its mask joined to theirs (decision 444), what lies past the map's edge left out: as
    // the sim masks its map, a tile cut by its centre alone kept with a mask of 0 (decision 465). None for no footprint.
    private void Mask(Footprint? footprint)
    {
        if (footprint is null)
            return;
        for (var y = 0; y < footprint.Masks.Height; y++)
        {
            for (var x = 0; x < footprint.Masks.Width; x++)
            {
                int tileX = footprint.From.X + x,
                    tileY = footprint.From.Y + y;
                if (!footprint.Cuts(tileX, tileY) || tileX < 0 || tileY < 0 || tileX >= Width || tileY >= Height)
                    continue;
                var tile = (tileY * Width) + tileX;
                _masks[tile] = (_masks.TryGetValue(tile, out var mask) ? mask : 0) | footprint.Masks[x, y];
            }
        }
    }
}
