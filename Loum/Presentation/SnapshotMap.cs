using Loum.Core;
using Loum.Values;

namespace Loum.Presentation;

/// <summary>
/// What a <see cref="MapChange"/> is: a rectangle of tiles given a terrain, or an object placed on the map or taken off
/// it.
/// </summary>
/// <remarks>Decision 506.</remarks>
public enum MapChangeKind
{
    /// <summary>
    /// Every tile of a rectangle given a terrain: <see cref="MapChange.X"/> and <see cref="MapChange.Y"/> its first
    /// tile, <see cref="MapChange.Width"/> and <see cref="MapChange.Height"/> its size in tiles, and
    /// <see cref="MapChange.Value"/> the terrain's place.
    /// </summary>
    Terrain,

    /// <summary>An object placed on the map: <see cref="MapChange.Placement"/>.</summary>
    Placed,

    /// <summary>An object taken off the map: <see cref="MapChange.Placement"/>.</summary>
    Removed,
}

/// <summary>
/// One change of the game's map, as <see cref="SnapshotMap.Changes"/> lists them: <see cref="Kind"/> says what changed,
/// and so what the other numbers hold. The session's <see cref="SimSession.Map"/> has every change applied already; a
/// view reads them to know what to draw again.
/// </summary>
/// <remarks>Decision 506: plain numbers, as a network could carry them.</remarks>
/// <param name="Kind">What changed.</param>
/// <param name="X">A terrain's rectangle's first tile along x; an object's point along x, in milli-tiles.</param>
/// <param name="Y">A terrain's rectangle's first tile along y; an object's point along y, in milli-tiles.</param>
/// <param name="Width">A terrain's rectangle's width in tiles; 0 for an object.</param>
/// <param name="Height">A terrain's rectangle's height in tiles; 0 for an object.</param>
/// <param name="Value">The terrain's place among the map's terrains; the object's kind's place among its kinds.</param>
public readonly record struct MapChange(MapChangeKind Kind, int X, int Y, int Width, int Height, int Value)
{
    /// <summary>
    /// The object placed or taken off, for a change of kind <see cref="MapChangeKind.Placed"/> or
    /// <see cref="MapChangeKind.Removed"/>; nothing that means anything for a change of terrain.
    /// </summary>
    public MapPlacement Placement => new(X, Y, Value);
}

/// <summary>
/// An object the game placed on its map, a tree, a boulder or a building, say: the point it stands on and its kind.
/// <see cref="ClientMap.Placed"/> lists them, and <see cref="ClientMap.Footprint"/> gives what one blocks.
/// </summary>
/// <remarks>Decisions 437 and 506.</remarks>
/// <param name="X">
/// Where it stands along x, in milli-tiles: its origin, where its art is drawn and its shapes moved to.
/// </param>
/// <param name="Y">Where it stands along y, in milli-tiles.</param>
/// <param name="Kind">Its kind's place among the map's kinds of object, <see cref="ClientMap.Kinds"/>.</param>
public readonly record struct MapPlacement(int X, int Y, int Kind);

/// <summary>
/// A route kind: a kind of movement together with the size of the body that moves, which the map's routes are
/// searched for apart. A unit's <c>Mobile</c> names its route kind by its place in <see cref="ClientMap.RouteKinds"/>;
/// a debug view asks the session for one kind's costs or pieces by that place.
/// </summary>
/// <remarks>Decision 474.</remarks>
/// <param name="Name">
/// How a designer reads it: <c>walk</c> for a point, <c>walk with large</c> for one with a body.
/// </param>
/// <param name="Radius">Its body's radius, in milli-tiles: 0 for a point.</param>
public readonly record struct MapRouteKind(string Name, int Radius);

/// <summary>
/// The game's map as one snapshot carries it: the whole map in the first snapshot, if the game shows one, then in each
/// later snapshot the changes since the snapshot before. A presenter seldom reads it whole: the session keeps its own
/// copy up to date from it, <see cref="SimSession.Map"/>, which every view reads. A view reads <see cref="Changes"/>
/// to know what to draw again.
/// </summary>
/// <remarks>
/// Decision 506, "How the map gets there" in Docs/Architecture.md. The changes of a snapshot are those of every tick
/// it covers, in order. Taking no change allocates nothing.
/// </remarks>
public sealed class SnapshotMap
{
    private readonly MapDoor _door = new();
    private MapWhole? _whole; // the first snapshot's, the game's if it shows a map; forgotten by the next
    private MapPlacement[] _placed = [];
    private MapRouteKind[] _routeKinds = [];
    private MapChange[] _changes = new MapChange[16];
    private int _count;

    /// <summary>Only a snapshot makes one.</summary>
    internal SnapshotMap() { }

    /// <summary>
    /// True when this snapshot holds the whole map: the first snapshot, if the game shows a map. Every member but
    /// <see cref="Changes"/> holds the map then; in every other snapshot each holds nothing, as its own summary says.
    /// </summary>
    /// <remarks>The whole map is what the game's map pushed when the session's first snapshot opened it.</remarks>
    public bool Whole => _whole is not null;

    /// <summary>The map's tiles along x; 0 unless <see cref="Whole"/>.</summary>
    public int Width => _whole?.Width ?? 0;

    /// <summary>The map's tiles along y; 0 unless <see cref="Whole"/>.</summary>
    public int Height => _whole?.Height ?? 0;

    /// <summary>
    /// How many sub-tiles a side a tile is cut into where an object's footprint stands, so that an object can block
    /// part of a tile; 0 unless <see cref="Whole"/>.
    /// </summary>
    /// <remarks>Decision 445.</remarks>
    public int SubTiles => _whole?.SubTiles ?? 0;

    /// <summary>
    /// Each terrain's name, by its place, as the data names it (<c>terrains.grass</c>): what a tile holds. Empty unless
    /// <see cref="Whole"/>.
    /// </summary>
    public IReadOnlyList<string> Terrains => _whole?.Terrains ?? [];

    /// <summary>
    /// Each tile's terrain, by its place in <see cref="Terrains"/>, row by row: tile <c>(x, y)</c> at
    /// <c>y × Width + x</c>. Empty unless <see cref="Whole"/>.
    /// </summary>
    public ReadOnlySpan<byte> Tiles => _whole is { } whole ? whole.Tiles : [];

    /// <summary>
    /// Each kind of object's name, by its place, as the data names it (<c>map_objects.tree</c>). Empty unless
    /// <see cref="Whole"/>.
    /// </summary>
    public IReadOnlyList<string> Kinds => _whole?.Kinds ?? [];

    /// <summary>The collision shapes of a kind of object: what its footprint is cut from.</summary>
    /// <param name="kind">The kind, by its place in <see cref="Kinds"/>.</param>
    /// <returns>
    /// Null when the kind has no footprint, when no kind has that place, and unless <see cref="Whole"/>.
    /// </returns>
    public Shapes? Shapes(int kind) =>
        _whole is { } whole && (uint)kind < (uint)whole.Shapes.Length ? whole.Shapes[kind] : null;

    /// <summary>
    /// Each object placed on the map, in the order the game keeps them. Empty unless <see cref="Whole"/>.
    /// </summary>
    public ReadOnlySpan<MapPlacement> Placed => _placed;

    /// <summary>
    /// Each route kind the map's routes are searched for, by its place: what a unit's <c>Mobile</c> names. Empty unless
    /// <see cref="Whole"/>.
    /// </summary>
    /// <remarks>Decision 474.</remarks>
    public IReadOnlyList<MapRouteKind> RouteKinds => _routeKinds;

    /// <summary>
    /// The place in <see cref="RouteKinds"/> of the route kind a walker with no body takes; -1 when no unit walks so,
    /// and unless <see cref="Whole"/>.
    /// </summary>
    public int Walker => _whole?.Walker ?? -1;

    /// <summary>
    /// True when the game refuses every edit of its map: a map read from a file, in a dev build. False unless
    /// <see cref="Whole"/>.
    /// </summary>
    /// <remarks><c>run --map</c>, decision 490.</remarks>
    public bool ReadOnly => _whole?.ReadOnly ?? false;

    /// <summary>
    /// The map's changes since the snapshot before, in the order they happened, across every tick the snapshot covers;
    /// empty in the snapshot holding the whole map, and after a frame that ran no tick.
    /// </summary>
    public ReadOnlySpan<MapChange> Changes => _changes.AsSpan(0, _count);

    /// <summary>Opens the door on the game's map, if it shows one: the first snapshot holds its whole state.</summary>
    internal void Open(Sim sim)
    {
        _count = 0;
        if (!sim.OpenMap(_door))
            return;
        var whole = _door.TakeWhole()!; // !: OpenMap checked the map pushed it
        _placed = new MapPlacement[whole.Placed.Length];
        for (var i = 0; i < _placed.Length; i++)
            _placed[i] = new MapPlacement(whole.Placed[i].At.X, whole.Placed[i].At.Y, whole.Placed[i].Kind);
        _routeKinds = new MapRouteKind[whole.RouteKinds.Length];
        for (var kind = 0; kind < _routeKinds.Length; kind++)
            _routeKinds[kind] = new MapRouteKind(whole.RouteKinds[kind].Name, whole.RouteKinds[kind].Radius);
        _whole = whole;
    }

    /// <summary>
    /// Takes the changes the map recorded since the snapshot before, in order; the whole map, if this held it, forgotten.
    /// Nothing allocated, but for the list growing past the most changes a snapshot took so far.
    /// </summary>
    /// <exception cref="InvalidOperationException">The game's map recorded a change its door couldn't take: the copy would drift from it.</exception>
    internal void Take()
    {
        if (_door.Broken is { } why)
        {
            throw new InvalidOperationException(
                $"The game's map recorded a change its state as pushed can't hold: {why}. Its IShownMap records what it changed, as it changed it (decision 506)."
            );
        }
        if (_whole is not null)
            (_whole, _placed, _routeKinds) = (null, [], []); // the presenter's map has it: not held twice
        var edits = _door.Edits;
        if (_changes.Length < edits.Length)
            _changes = new MapChange[Math.Max(edits.Length, _changes.Length * 2)];
        for (var i = 0; i < edits.Length; i++)
        {
            var (kind, x, y, width, height, value) = edits[i];
            var what = kind switch
            {
                MapEditKind.Terrain => MapChangeKind.Terrain,
                MapEditKind.Placed => MapChangeKind.Placed,
                _ => MapChangeKind.Removed,
            };
            _changes[i] = new MapChange(what, x, y, width, height, value);
        }
        _count = edits.Length;
        _door.Clear();
    }

    /// <summary>Closes the door: its session is gone, and the map records nothing more there.</summary>
    internal void Close() => _door.Close();
}
