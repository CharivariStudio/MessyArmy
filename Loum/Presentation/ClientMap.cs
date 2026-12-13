using Loum.Authoring;
using Loum.Values;

namespace Loum.Presentation;

/// <summary>
/// A presenter's own copy of the game's map (decision 506, "How the map gets there"): made from the snapshot holding
/// the whole map, then updated from each later snapshot's changes (<see cref="SnapshotMap"/>), by its session right
/// after it builds the snapshot, so it's the map as of the last snapshot. Every view reads it, never the sim's map:
/// each tile's terrain, the objects placed and the sub-tiles their footprints block, worked out here from their kinds'
/// shapes by the sim's own rule (<see cref="Footprints.Of(int, Shapes, ValueTuple{int, int})"/>), and the route kinds.
/// Nothing in it is an engine's or a game's: a Unity presenter, or a session filled over a network, keeps the same.
/// Empty, 0 tiles a side, while the game shows no map.
/// </summary>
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

    /// <summary>The sub-tiles a side a tile is cut into where a footprint stands (decision 445).</summary>
    public int SubTiles { get; private set; }

    /// <summary>
    /// How many changes it took so far, the whole map counting one: a view that drew it draws again when this isn't
    /// what it was. A view drawing from a snapshot's changes alone counts them against it: two snapshots built before
    /// its frame (a step at once, then the frame's) leave it short of the first's, and it draws everything again.
    /// </summary>
    public long Edits { get; private set; }

    /// <summary>Each terrain's name, by its place, as the data names it (<c>terrains.grass</c>): what a tile holds.</summary>
    public IReadOnlyList<string> Terrains => _terrains;

    /// <summary>Each tile's terrain, by its place in <see cref="Terrains"/>, row by row: tile <c>(x, y)</c> at <c>y × Width + x</c>.</summary>
    public ReadOnlySpan<byte> Tiles => _tiles;

    /// <summary>Each kind of object's name, by its place, as the data names it (<c>map_objects.tree</c>).</summary>
    public IReadOnlyList<string> Kinds => _kinds;

    /// <summary>
    /// The objects placed on the map: those of the whole map in the order the game kept them, then each placed since
    /// after them, as they came.
    /// </summary>
    public ReadOnlySpan<MapPlacement> Placed => _placed.AsSpan(0, _count);

    /// <summary>Each route kind the map's routes are searched for, by its place, as a unit's <c>Mobile</c> names it (decision 474).</summary>
    public IReadOnlyList<MapRouteKind> RouteKinds => _routeKinds;

    /// <summary>
    /// The place of the route kind a walker with no body takes: what a view shows with no unit picked; -1 when no unit
    /// walks so.
    /// </summary>
    public int Walker { get; private set; } = -1;

    /// <summary>
    /// True when the game's map takes no edit (a map read from a file, <c>run --map</c>, decision 490): the game refuses
    /// every edit of it. Set by the whole map, never by its changes; false while the game shows no map.
    /// </summary>
    public bool ReadOnly { get; private set; }

    /// <summary>Tile <c>(x, y)</c>'s terrain: its place in <see cref="Terrains"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public int At(int x, int y) => _tiles[Index(x, y)];

    /// <summary>
    /// The sub-tiles of tile <c>(x, y)</c> the footprints standing on it block (decisions 437 and 445): a mask of
    /// <see cref="SubTiles"/> squared bits, the bit <c>N × sy + sx</c> the sub-tile <c>sx</c> along x and <c>sy</c>
    /// along y (<see cref="TileMasks.Bit"/>); 0 when none does.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The tile is off the map.</exception>
    public ulong Mask(int x, int y) => _masks.TryGetValue(Index(x, y), out var mask) ? mask : 0;

    /// <summary>The shapes of the kind of object at <paramref name="kind"/>; null when it has no footprint, or isn't one.</summary>
    public Shapes? Shapes(int kind) => (uint)kind < (uint)_shapes.Length ? _shapes[kind] : null;

    /// <summary>
    /// What <paramref name="placed"/> blocks where it stands (decision 444): its kind's shapes moved there, its
    /// <see cref="Footprint.From"/> a tile of the map. Null when it cuts no tile, or its kind has no footprint.
    /// </summary>
    public Footprint? Footprint(MapPlacement placed) =>
        Shapes(placed.Kind) is { } shapes ? Footprints.Of(SubTiles, shapes, (placed.X, placed.Y)) : null;

    /// <summary>
    /// The place of the terrain a handle names (decision 117), <c>map.TerrainOf(Terrains.Grass)</c>: how a presenter
    /// names one, so one renamed in the data stops its build; -1 when the map has it not, or there's no map.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="terrain"/> is null.</exception>
    /// <exception cref="ArgumentException">The handle is of a section no terrain is of: no terrain's handle.</exception>
    public int TerrainOf<T>(EntryKey<T> terrain)
        where T : struct, ISectionData<T>
    {
        ArgumentNullException.ThrowIfNull(terrain);
        return PlaceOf(_terrains, terrain.ToString(), "terrain", nameof(terrain));
    }

    /// <summary>
    /// The place of the kind of object a handle names (decision 117), <c>map.KindOf(MapObjects.Tree)</c>; -1 when the
    /// map has it not, or there's no map.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="kind"/> is null.</exception>
    /// <exception cref="ArgumentException">The handle is of a section no kind of object is of: no object's handle.</exception>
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

    /// <summary>The body's radius of the route kind at <paramref name="routeKind"/>, in milli-tiles: 0 for a point, and for no route kind.</summary>
    public int Radius(int routeKind) => (uint)routeKind < (uint)_routeKinds.Length ? _routeKinds[routeKind].Radius : 0;

    /// <summary>The name of the route kind at <paramref name="routeKind"/>, as a designer reads it; empty for no route kind.</summary>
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
