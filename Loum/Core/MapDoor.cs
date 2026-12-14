using Loum.Values;

namespace Loum.Core;

/// <summary>
/// A game's map as a presenter sees it (decision 506, "How the map gets there", amended by decision 517): what a
/// session's door asks for the map's fixed facts when it's opened, what records each change of the map into that door
/// from then on, and what the session's map queries read, the grid and the objects placed. Made known to the sim by its
/// system's setup (<see cref="SystemSetup.ShowMap"/>).
/// </summary>
public interface IShownMap
{
    /// <summary>
    /// Pushes the map's fixed facts into <paramref name="door"/> (<see cref="MapDoor.Facts"/>), what can't change while
    /// the sim runs, then records each change of the map into it as it happens, in order (<see cref="MapDoor.Set"/>,
    /// <see cref="MapDoor.Place"/>, <see cref="MapDoor.Remove"/>), until another door is opened. On the sim's thread,
    /// between two ticks.
    /// </summary>
    void Open(MapDoor door);

    /// <summary>
    /// Each tile's terrain, by its place among the terrains its facts name, row by row: tile <c>(x, y)</c> at
    /// <c>y × width + x</c>. Read between two ticks, never kept.
    /// </summary>
    ReadOnlySpan<byte> Tiles { get; }

    /// <summary>How many objects stand on the map now.</summary>
    int PlacedCount { get; }

    /// <summary>
    /// The object at <paramref name="index"/> among those standing on the map, in the order the map keeps them: its
    /// point, in milli-tiles, and its kind's place among the kinds its facts name.
    /// </summary>
    /// <param name="index">From 0 below <see cref="PlacedCount"/>.</param>
    MapObject Placed(int index);
}

/// <summary>
/// The door a session's snapshot takes the game's map through (decision 506, "How the map gets there", amended by
/// decision 517): opened by the session's first snapshot, the game's map (<see cref="IShownMap"/>) pushes its fixed
/// facts into it, then records each change, in order, which the next snapshot takes as its moments. It holds no copy of
/// the map and never reads the sim's objects: only what was pushed and not yet taken. It isn't sim state: the sim never
/// reads it and no save holds it. A map that isn't opened records nothing, so a run with no session pays nothing; a
/// closed door, its session gone, takes nothing more. Recording never throws into a tick: a change it can't take breaks
/// it, which its session says. On the sim's thread.
/// </summary>
public sealed class MapDoor
{
    private MapEdit[] _edits = new MapEdit[16];
    private int _count;
    private DoorFacts? _facts; // pushed by the map as it's opened, taken by the snapshot at once
    private int _width; // the map's, in tiles, as its facts said: what a change is checked against
    private int _height;
    private int _terrains;
    private int _kinds;

    /// <summary>A door no map was opened on yet: the session's snapshot's.</summary>
    internal MapDoor() { }

    /// <summary>Whether the map pushed its facts into it.</summary>
    internal bool Opened { get; private set; }

    /// <summary>Whether its session is gone: what the map records is dropped.</summary>
    internal bool Closed { get; private set; }

    /// <summary>
    /// The map's fixed facts, what can't change while the sim runs: once, as the map is opened
    /// (<see cref="IShownMap.Open"/>), before any change. Never its grid nor its objects, which a session asks for
    /// (<see cref="IShownMap.Tiles"/>, <see cref="IShownMap.Placed"/>). Copied: the map keeps its own.
    /// </summary>
    /// <param name="width">Tiles along x, 1 to <see cref="Map.MaxSide"/>.</param>
    /// <param name="height">Tiles along y, 1 to <see cref="Map.MaxSide"/>.</param>
    /// <param name="subTiles">The sub-tiles a side a tile is cut into where a footprint stands (decision 445).</param>
    /// <param name="terrains">Each terrain's name, by its place, as the data names it, its section and key (<c>terrains.grass</c>), as a presenter's handle prints: what a tile holds.</param>
    /// <param name="kinds">Each kind of object, by its place: its name as the data names it (<c>map_objects.tree</c>), and its shapes, none for one without a footprint.</param>
    /// <param name="routeKinds">Each route kind the map's routes are searched for, by its place: its name as a designer reads it, and its body's radius in milli-tiles, 0 for a point.</param>
    /// <param name="walker">The place of the route kind a walker with no body takes, what a view shows with no unit picked; -1 for none.</param>
    /// <param name="readOnly">True when the map takes no edit, as one read from a file (decision 490): the game refuses every edit of it.</param>
    /// <exception cref="ArgumentNullException">A list, a key or a name is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="Map.MaxSide"/>, the sub-tiles aren't a side of <see cref="TileMasks.Sides"/>, there are more than 256 terrains, a radius is negative, or <paramref name="walker"/> is no route kind's.</exception>
    /// <exception cref="InvalidOperationException">The door was opened already.</exception>
    public void Facts(
        int width,
        int height,
        int subTiles,
        IReadOnlyList<string> terrains,
        IReadOnlyList<(string Name, Shapes? Shapes)> kinds,
        IReadOnlyList<(string Name, int Radius)> routeKinds,
        int walker,
        bool readOnly
    )
    {
        if (Opened)
            throw new InvalidOperationException("A map pushes its facts once a door: record its changes since.");
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, Map.MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, Map.MaxSide);
        TileMasks.ThrowIfNoSide(subTiles, nameof(subTiles));
        ArgumentNullException.ThrowIfNull(terrains);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(terrains.Count, byte.MaxValue + 1, nameof(terrains));
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(routeKinds);
        ArgumentOutOfRangeException.ThrowIfLessThan(walker, -1);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(walker, routeKinds.Count);
        var names = new string[terrains.Count];
        for (var terrain = 0; terrain < names.Length; terrain++)
        {
            names[terrain] = terrains[terrain];
            ArgumentNullException.ThrowIfNull(names[terrain], nameof(terrains));
        }
        var kindNames = new string[kinds.Count];
        var shapes = new Shapes?[kinds.Count];
        for (var kind = 0; kind < kindNames.Length; kind++)
        {
            (kindNames[kind], shapes[kind]) = kinds[kind];
            ArgumentNullException.ThrowIfNull(kindNames[kind], nameof(kinds));
        }
        var named = new (string Name, int Radius)[routeKinds.Count];
        for (var kind = 0; kind < named.Length; kind++)
        {
            named[kind] = routeKinds[kind];
            ArgumentNullException.ThrowIfNull(named[kind].Name, nameof(routeKinds));
            ArgumentOutOfRangeException.ThrowIfNegative(named[kind].Radius, nameof(routeKinds));
        }
        (_width, _height, _terrains, _kinds) = (width, height, terrains.Count, kinds.Count);
        _facts = new DoorFacts(width, height, subTiles, names, kindNames, shapes, named, walker, readOnly);
        Opened = true;
    }

    /// <summary>
    /// Records that every tile of the rectangle <paramref name="width"/> by <paramref name="height"/> whose first tile
    /// is (<paramref name="left"/>, <paramref name="top"/>) was given the terrain at place <paramref name="terrain"/>.
    /// Never throws: it's called in a tick, and the sim runs the same with a presenter or without. A change the map's
    /// facts can't hold, or one before they were pushed, breaks the door, the change dropped; its session says why when
    /// it next takes the changes. Nothing once the door is closed.
    /// </summary>
    [ChangesSim]
    public void Set(int left, int top, int width, int height, int terrain)
    {
        if (!Recording())
            return;
        if (left < 0 || top < 0 || width < 1 || height < 1 || width > _width - left || height > _height - top)
        {
            Break($"a terrain edit of {width} by {height} tiles from ({left}, {top}) isn't whole on the map");
            return;
        }
        if ((uint)terrain >= (uint)_terrains)
        {
            Break($"a terrain edit gave its tiles terrain {terrain}, of the map's {_terrains}");
            return;
        }
        Add(new MapEdit(MapEditKind.Terrain, left, top, width, height, terrain));
    }

    /// <summary>
    /// Records that <paramref name="placed"/> was placed on the map. Never throws, as <see cref="Set"/>: one off the map
    /// or of no kind of the map's breaks the door. Nothing once the door is closed.
    /// </summary>
    [ChangesSim]
    public void Place(MapObject placed) => Record(MapEditKind.Placed, placed);

    /// <summary>
    /// Records that <paramref name="removed"/> was taken off the map. Never throws, as <see cref="Set"/>: one off the
    /// map or of no kind of the map's breaks the door. Nothing once the door is closed.
    /// </summary>
    [ChangesSim]
    public void Remove(MapObject removed) => Record(MapEditKind.Removed, removed);

    /// <summary>
    /// Why the door broke: the first change it was given that the map's facts can't hold; null while none was. What a
    /// session says when it takes the changes.
    /// </summary>
    internal string? Broken { get; private set; }

    /// <summary>How many tiles the map's facts say it has: what an answer of its grid is checked against.</summary>
    internal long TileCount => (long)_width * _height;

    /// <summary>How many terrains the map's facts name: a tile's terrain is below it.</summary>
    internal int TerrainCount => _terrains;

    /// <summary>Whether <paramref name="placed"/> stands on the map, of one of its kinds, as its facts say.</summary>
    internal bool Stands(MapObject placed) => Holds(placed);

    private void Record(MapEditKind kind, MapObject placed)
    {
        if (!Recording())
            return;
        if (!Holds(placed))
        {
            Break($"an object of kind {placed.Kind} at {placed.At} isn't one of the map's kinds standing on the map");
            return;
        }
        Add(new MapEdit(kind, placed.At.X, placed.At.Y, 0, 0, placed.Kind));
    }

    // Whether a change is taken: the door open, not closed, not broken.
    private bool Recording()
    {
        if (Closed || Broken is not null)
            return false;
        if (!Opened)
            Break("a change was recorded before the map pushed its facts (MapDoor.Facts, in IShownMap.Open)");
        return Opened;
    }

    private void Break(string why)
    {
        Broken = why;
        _count = 0;
    }

    // Whether an object stands on the map, of one of its kinds: what the routes and the presenter's views take.
    private bool Holds(MapObject placed) =>
        placed.At.X >= 0
        && placed.At.Y >= 0
        && placed.At.X < (long)_width * Map.PerTile
        && placed.At.Y < (long)_height * Map.PerTile
        && (uint)placed.Kind < (uint)_kinds;

    private void Add(in MapEdit edit)
    {
        if (_count == _edits.Length)
            Array.Resize(ref _edits, _count * 2); // grown to the most a frame's ticks change, then reused
        _edits[_count++] = edit;
    }

    /// <summary>The map's facts as it pushed them on opening, once: null after, and for a door not opened.</summary>
    internal DoorFacts? TakeFacts()
    {
        var facts = _facts;
        _facts = null;
        return facts;
    }

    /// <summary>The changes recorded since they were last taken, in order: read, then <see cref="Clear"/>.</summary>
    internal ReadOnlySpan<MapEdit> Edits => _edits.AsSpan(0, _count);

    /// <summary>Forgets the changes taken.</summary>
    internal void Clear() => _count = 0;

    /// <summary>Its session is gone: what the map records from now on is dropped.</summary>
    internal void Close()
    {
        Closed = true;
        _facts = null;
        _count = 0;
    }
}

/// <summary>What changed of a map, as a door records it.</summary>
internal enum MapEditKind
{
    /// <summary>A rectangle of tiles given a terrain.</summary>
    Terrain,

    /// <summary>An object placed.</summary>
    Placed,

    /// <summary>An object taken off.</summary>
    Removed,
}

/// <summary>
/// One change of a map, as a door records it: a rectangle of tiles from (<paramref name="X"/>, <paramref name="Y"/>)
/// given the terrain at place <paramref name="Value"/>, or an object of the kind at place <paramref name="Value"/>
/// standing at the point (<paramref name="X"/>, <paramref name="Y"/>) in milli-tiles, placed or taken off.
/// </summary>
internal readonly record struct MapEdit(MapEditKind Kind, int X, int Y, int Width, int Height, int Value);

/// <summary>A map's fixed facts as it pushed them into a door, copied: the session's to keep.</summary>
internal sealed record DoorFacts(
    int Width,
    int Height,
    int SubTiles,
    string[] Terrains,
    string[] Kinds,
    Shapes?[] Shapes,
    (string Name, int Radius)[] RouteKinds,
    int Walker,
    bool ReadOnly
);

public sealed partial class Sim
{
    private MapDoor? _opened; // decision 506: the door its map records into, one session's at a time

    /// <summary>
    /// True while a session's door is open on the map a system showed: what a second session is refused by, before it
    /// takes the sim (decision 506).
    /// </summary>
    internal bool MapOpen => _opened is { Closed: false };

    /// <summary>
    /// The map a system showed presenters (<see cref="SystemSetup.ShowMap"/>), which a session's map queries read
    /// (decision 517); null when none did.
    /// </summary>
    internal IShownMap? ShownMap => _shown;

    /// <summary>
    /// The door a session opened on that map, its facts what the map's answers are checked against; null while none is
    /// open.
    /// </summary>
    internal MapDoor? OpenedDoor => MapOpen ? _opened : null;

    /// <summary>
    /// Opens <paramref name="door"/> on the map a system showed (decision 506, <see cref="SystemSetup.ShowMap"/>): the
    /// map pushes its fixed facts into it, and records each change there from then on. A session's first snapshot's,
    /// between two ticks, on the sim's thread, as <see cref="Send{T}"/> is: never during one. One door at a time: the
    /// map records into one, so a second open would leave the first's session drawing a map that no longer changes.
    /// </summary>
    /// <returns>False when no system shows a map: the door stays shut.</returns>
    /// <exception cref="InvalidOperationException">Another session's door is open on the map; the map pushed no facts; or the sim is stepping, faulted, or on another thread.</exception>
    /// <exception cref="ObjectDisposedException">The sim is disposed.</exception>
    internal bool OpenMap(MapDoor door)
    {
        Claim();
        try
        {
            if (_shown is null)
                return false;
            if (MapOpen) // refused by a session before it takes the sim: never here but by another way in
            {
                throw new InvalidOperationException(
                    "The sim's map is open to another session already: one session sees it at a time (decision 506)."
                );
            }
            _shown.Open(door);
            if (!door.Opened)
            {
                throw new InvalidOperationException(
                    $"{_shown.GetType().Name} opened a door without pushing its facts: call door.Facts(...) in its Open."
                );
            }
            _opened = door;
            return true;
        }
        finally
        {
            Release();
        }
    }
}
