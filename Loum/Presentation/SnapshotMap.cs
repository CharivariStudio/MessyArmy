using Loum.Core;
using Loum.Values;

namespace Loum.Presentation;

/// <summary>What changed of a map (decision 506): a rectangle of tiles given a terrain, or an object placed or taken off.</summary>
public enum MapChangeKind
{
    /// <summary>
    /// Every tile of a rectangle given a terrain: <see cref="MapChange.X"/> and <see cref="MapChange.Y"/> its first
    /// tile, <see cref="MapChange.Width"/> and <see cref="MapChange.Height"/> its size in tiles, and
    /// <see cref="MapChange.Value"/> the terrain's place.
    /// </summary>
    Terrain,

    /// <summary>An object placed: <see cref="MapChange.Placement"/>.</summary>
    Placed,

    /// <summary>An object taken off: <see cref="MapChange.Placement"/>.</summary>
    Removed,
}

/// <summary>
/// One change of a map since the snapshot before (decision 506), as a network could carry it: plain numbers.
/// </summary>
/// <param name="Kind">What changed.</param>
/// <param name="X">A terrain's rectangle's first tile along x; an object's point along x, in milli-tiles.</param>
/// <param name="Y">A terrain's rectangle's first tile along y; an object's point along y, in milli-tiles.</param>
/// <param name="Width">A terrain's rectangle's width in tiles; 0 for an object.</param>
/// <param name="Height">A terrain's rectangle's height in tiles; 0 for an object.</param>
/// <param name="Value">The terrain's place among the map's terrains; the object's kind's place among its kinds.</param>
public readonly record struct MapChange(MapChangeKind Kind, int X, int Y, int Width, int Height, int Value)
{
    /// <summary>The object placed or taken off, for a change of kind <see cref="MapChangeKind.Placed"/> or <see cref="MapChangeKind.Removed"/>.</summary>
    public MapPlacement Placement => new(X, Y, Value);
}

/// <summary>An object placed on a map (decisions 437 and 506): the point it stands on and its kind.</summary>
/// <param name="X">Where it stands along x, in milli-tiles: its origin, where its art is drawn and its shapes moved to.</param>
/// <param name="Y">Where it stands along y, in milli-tiles.</param>
/// <param name="Kind">Its kind's place among the map's kinds of object.</param>
public readonly record struct MapPlacement(int X, int Y, int Kind);

/// <summary>
/// A route kind a map's routes are searched for (decision 474): a kind of movement and a body, as a unit's
/// <c>Mobile</c> names it by its place.
/// </summary>
/// <param name="Name">How a designer reads it: <c>walk</c> for a point, <c>walk with large</c> for one with a body.</param>
/// <param name="Radius">Its body's radius, in milli-tiles: 0 for a point.</param>
public readonly record struct MapRouteKind(string Name, int Radius);

/// <summary>
/// The map in a snapshot (decision 506, "How the map gets there"): the first snapshot holds the whole map, if the game
/// shows one; each later one the map's changes since the snapshot before, in order, those of every tick it covers. A
/// presenter keeps its own copy (<see cref="ClientMap"/>, its session's), which every view reads; a view reads the
/// changes for what to draw again. Taking no change allocates nothing.
/// </summary>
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
    /// True when this snapshot holds the whole map, as the game's map pushed it on opening: the first, if the game shows
    /// a map. Its parts below are the map's then, and empty in every other snapshot.
    /// </summary>
    public bool Whole => _whole is not null;

    /// <summary>The map's tiles along x; 0 unless <see cref="Whole"/>.</summary>
    public int Width => _whole?.Width ?? 0;

    /// <summary>The map's tiles along y; 0 unless <see cref="Whole"/>.</summary>
    public int Height => _whole?.Height ?? 0;

    /// <summary>The sub-tiles a side a tile is cut into where a footprint stands (decision 445); 0 unless <see cref="Whole"/>.</summary>
    public int SubTiles => _whole?.SubTiles ?? 0;

    /// <summary>Each terrain's name, by its place, as the data names it (<c>terrains.grass</c>): what a tile holds.</summary>
    public IReadOnlyList<string> Terrains => _whole?.Terrains ?? [];

    /// <summary>Each tile's terrain, by its place in <see cref="Terrains"/>, row by row: tile <c>(x, y)</c> at <c>y × Width + x</c>.</summary>
    public ReadOnlySpan<byte> Tiles => _whole is { } whole ? whole.Tiles : [];

    /// <summary>Each kind of object's name, by its place, as the data names it (<c>map_objects.tree</c>).</summary>
    public IReadOnlyList<string> Kinds => _whole?.Kinds ?? [];

    /// <summary>The shapes of the kind of object at <paramref name="kind"/>; null when it has no footprint, or isn't one.</summary>
    public Shapes? Shapes(int kind) =>
        _whole is { } whole && (uint)kind < (uint)whole.Shapes.Length ? whole.Shapes[kind] : null;

    /// <summary>Each object placed on the map, in the order the game keeps them.</summary>
    public ReadOnlySpan<MapPlacement> Placed => _placed;

    /// <summary>Each route kind the map's routes are searched for, by its place (decision 474).</summary>
    public IReadOnlyList<MapRouteKind> RouteKinds => _routeKinds;

    /// <summary>The place of the route kind a walker with no body takes; -1 for none, and unless <see cref="Whole"/>.</summary>
    public int Walker => _whole?.Walker ?? -1;

    /// <summary>True when the map takes no edit (a map read from a file, decision 490); false unless <see cref="Whole"/>.</summary>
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
