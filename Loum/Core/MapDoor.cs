using Loum.Values;

namespace Loum.Core;

/// <summary>
/// A game's map as a presenter sees it (decision 506, "How the map gets there"): what a session's door asks for the
/// map's whole state when it's opened, and what records each change of the map into that door from then on. The map
/// pushes its own data; nothing of the sim's reaches the door but what it pushes. Made known to the sim by its
/// system's setup (<see cref="SystemSetup.ShowMap"/>).
/// </summary>
public interface IShownMap
{
    /// <summary>
    /// Pushes the map's whole state, as it is now, into <paramref name="door"/> (<see cref="MapDoor.Whole"/>), then
    /// records each change of the map into it as it happens, in order (<see cref="MapDoor.Set"/>,
    /// <see cref="MapDoor.Place"/>, <see cref="MapDoor.Remove"/>), until another door is opened. On the sim's thread,
    /// between two ticks.
    /// </summary>
    void Open(MapDoor door);
}

/// <summary>
/// The door a session's snapshot takes the game's map through (decision 506, "How the map gets there"): opened by the
/// session's first snapshot, the game's map (<see cref="IShownMap"/>) pushes its whole state into it, then records each
/// change, in order, which the next snapshot takes. It holds no copy of the map and never reads the sim's objects: only
/// what was pushed and not yet taken. It isn't sim state: the sim never reads it and no save holds it. A map that
/// isn't opened records nothing, so a run with no session pays nothing; a closed door, its session gone, takes
/// nothing more. Recording never throws into a tick: a change it can't take breaks it, which its session says. On the
/// sim's thread.
/// </summary>
public sealed class MapDoor
{
    private MapEdit[] _edits = new MapEdit[16];
    private int _count;
    private MapWhole? _whole; // pushed by the map as it's opened, taken by the snapshot at once
    private int _width; // the map's, in tiles, as its whole state said: what a change is checked against
    private int _height;
    private int _terrains;
    private int _kinds;

    /// <summary>A door no map was opened on yet: the session's snapshot's.</summary>
    internal MapDoor() { }

    /// <summary>Whether the map pushed its whole state into it.</summary>
    internal bool Opened { get; private set; }

    /// <summary>Whether its session is gone: what the map records is dropped.</summary>
    internal bool Closed { get; private set; }

    /// <summary>
    /// The map's whole state, as it is now: once, as the map is opened (<see cref="IShownMap.Open"/>), before any
    /// change. Copied: the map keeps its own.
    /// </summary>
    /// <param name="width">Tiles along x, 1 to <see cref="Map.MaxSide"/>.</param>
    /// <param name="height">Tiles along y, 1 to <see cref="Map.MaxSide"/>.</param>
    /// <param name="subTiles">The sub-tiles a side a tile is cut into where a footprint stands (decision 445).</param>
    /// <param name="terrains">Each terrain's name, by its place, as the data names it, its section and key (<c>terrains.grass</c>), as a presenter's handle prints: what a tile holds.</param>
    /// <param name="tiles">Each tile's terrain, by its place in <paramref name="terrains"/>, row by row: tile <c>(x, y)</c> at <c>y × width + x</c>.</param>
    /// <param name="kinds">Each kind of object, by its place: its name as the data names it (<c>map_objects.tree</c>), and its shapes, none for one without a footprint.</param>
    /// <param name="placed">Each object placed on the map: its point, in milli-tiles, and its kind's place.</param>
    /// <param name="routeKinds">Each route kind the map's routes are searched for, by its place: its name as a designer reads it, and its body's radius in milli-tiles, 0 for a point.</param>
    /// <param name="walker">The place of the route kind a walker with no body takes, what a view shows with no unit picked; -1 for none.</param>
    /// <param name="readOnly">True when the map takes no edit, as one read from a file (decision 490): the game refuses every edit of it.</param>
    /// <exception cref="ArgumentNullException">A list, a key or a name is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A side isn't 1 to <see cref="Map.MaxSide"/>, the sub-tiles aren't a side of <see cref="TileMasks.Sides"/>, there are more than 256 terrains, the tiles aren't one a tile or one names no terrain, an object stands off the map or is of no kind, a radius is negative, or <paramref name="walker"/> is no route kind's.</exception>
    /// <exception cref="InvalidOperationException">The door was opened already.</exception>
    public void Whole(
        int width,
        int height,
        int subTiles,
        IReadOnlyList<string> terrains,
        ReadOnlySpan<byte> tiles,
        IReadOnlyList<(string Name, Shapes? Shapes)> kinds,
        ReadOnlySpan<MapObject> placed,
        IReadOnlyList<(string Name, int Radius)> routeKinds,
        int walker,
        bool readOnly
    )
    {
        if (Opened)
            throw new InvalidOperationException("A map pushes its whole state once a door: record its changes since.");
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, Map.MaxSide);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, Map.MaxSide);
        TileMasks.ThrowIfNoSide(subTiles, nameof(subTiles));
        ArgumentNullException.ThrowIfNull(terrains);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(terrains.Count, byte.MaxValue + 1, nameof(terrains));
        ArgumentOutOfRangeException.ThrowIfNotEqual(tiles.Length, (long)width * height, nameof(tiles));
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(routeKinds);
        ArgumentOutOfRangeException.ThrowIfLessThan(walker, -1);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(walker, routeKinds.Count);
        (_width, _height, _terrains, _kinds) = (width, height, terrains.Count, kinds.Count);
        foreach (var tile in tiles)
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(tile, terrains.Count, nameof(tiles));
        foreach (var each in placed)
        {
            if (!Holds(each))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(placed),
                    each,
                    "An object stands off the map, or is of no kind of its."
                );
            }
        }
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
        _whole = new MapWhole(
            width,
            height,
            subTiles,
            names,
            tiles.ToArray(),
            kindNames,
            shapes,
            placed.ToArray(),
            named,
            walker,
            readOnly
        );
        Opened = true;
    }

    /// <summary>
    /// Records that every tile of the rectangle <paramref name="width"/> by <paramref name="height"/> whose first tile
    /// is (<paramref name="left"/>, <paramref name="top"/>) was given the terrain at place <paramref name="terrain"/>.
    /// Never throws: it's called in a tick, and the sim runs the same with a presenter or without. A change the map's
    /// state as pushed can't hold, or one before it was pushed, breaks the door, the change dropped; its session says
    /// why when it next takes the changes. Nothing once the door is closed.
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
    /// Why the door broke: the first change it was given that the map's state as pushed can't hold; null while none
    /// was. What a session says when it takes the changes.
    /// </summary>
    internal string? Broken { get; private set; }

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
            Break("a change was recorded before the map pushed its whole state (MapDoor.Whole, in IShownMap.Open)");
        return Opened;
    }

    private void Break(string why)
    {
        Broken = why;
        _count = 0;
    }

    // Whether an object stands on the map, of one of its kinds: what the routes and the presenter's map take.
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

    /// <summary>The map's whole state as it pushed it on opening, once: null after, and for a door not opened.</summary>
    internal MapWhole? TakeWhole()
    {
        var whole = _whole;
        _whole = null;
        return whole;
    }

    /// <summary>The changes recorded since they were last taken, in order: read, then <see cref="Clear"/>.</summary>
    internal ReadOnlySpan<MapEdit> Edits => _edits.AsSpan(0, _count);

    /// <summary>Forgets the changes taken.</summary>
    internal void Clear() => _count = 0;

    /// <summary>Its session is gone: what the map records from now on is dropped.</summary>
    internal void Close()
    {
        Closed = true;
        _whole = null;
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

/// <summary>A map's whole state as it pushed it into a door, copied: the snapshot's to keep.</summary>
internal sealed record MapWhole(
    int Width,
    int Height,
    int SubTiles,
    string[] Terrains,
    byte[] Tiles,
    string[] Kinds,
    Shapes?[] Shapes,
    MapObject[] Placed,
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
    /// Opens <paramref name="door"/> on the map a system showed (decision 506, <see cref="SystemSetup.ShowMap"/>): the
    /// map pushes its whole state into it, as it is now, and records each change there from then on. A session's first
    /// snapshot's, between two ticks, on the sim's thread, as <see cref="Send{T}"/> is: never during one. One door at a
    /// time: the map records into one, so a second open would leave the first's session drawing a map that no longer
    /// changes.
    /// </summary>
    /// <returns>False when no system shows a map: the door stays shut.</returns>
    /// <exception cref="InvalidOperationException">Another session's door is open on the map; the map pushed no whole state; or the sim is stepping, faulted, or on another thread.</exception>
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
                    $"{_shown.GetType().Name} opened a door without pushing its whole state: call door.Whole(...) in its Open."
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
