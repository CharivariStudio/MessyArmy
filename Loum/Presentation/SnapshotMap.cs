using Loum.Core;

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
/// and so what the other numbers hold. A view reads them to know when to ask the map again, and what to draw again.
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
/// <see cref="PlacedOf"/> answers them, and <see cref="MapFacts.Footprint"/> gives what one blocks.
/// </summary>
/// <remarks>Decisions 437 and 506.</remarks>
/// <param name="X">
/// Where it stands along x, in milli-tiles: its origin, where its art is drawn and its shapes moved to.
/// </param>
/// <param name="Y">Where it stands along y, in milli-tiles.</param>
/// <param name="Kind">
/// Its kind's place among the map's kinds of object, <see cref="MapFacts.Kinds"/>: a tree, a boulder or a building,
/// told apart by it.
/// </param>
public readonly record struct MapPlacement(int X, int Y, int Kind);

/// <summary>
/// A route kind: a kind of movement together with the size of the body that moves, which the map's routes are
/// searched for apart. A unit's <c>Mobile</c> names its route kind by its place in <see cref="MapFacts.RouteKinds"/>;
/// a debug view asks for one kind's costs or pieces by that place.
/// </summary>
/// <remarks>Decision 474.</remarks>
/// <param name="Name">
/// How a designer reads it: <c>walk</c> for a point, <c>walk with large</c> for one with a body.
/// </param>
/// <param name="Radius">Its body's radius, in milli-tiles: 0 for a point.</param>
public readonly record struct MapRouteKind(string Name, int Radius);

/// <summary>
/// The game's map's changes in one snapshot, its moments: each change since the snapshot before, a terrain edited, an
/// object placed or taken off, in the order the ticks made them. A view that drew the map asks it again when they say
/// it changed (<see cref="Edits"/>), with <see cref="TilesOf"/> and <see cref="PlacedOf"/>; what can't change about the
/// map is the session's <see cref="SimSession.Map"/>.
/// </summary>
/// <remarks>
/// Decisions 506 and 517: the game's map records each change into the session's door as it happens; a snapshot takes
/// those of every tick it covers. Taking no change allocates nothing.
/// </remarks>
/// <example>
/// A view drawing the map again once the frame's ticks changed it:
/// <code source="Docs/Presenter/Snippets/Queries/TilesOf.cs" region="Ask" lang="csharp"/>
/// </example>
public sealed class SnapshotMap
{
    private readonly MapDoor _door = new();
    private MapChange[] _changes = new MapChange[16];
    private int _count;

    /// <summary>Only a snapshot makes one.</summary>
    internal SnapshotMap() { }

    /// <summary>
    /// The map's changes since the snapshot before, in the order they happened, across every tick the snapshot covers;
    /// empty after a frame that ran no tick, and in the session's first snapshot.
    /// </summary>
    public ReadOnlySpan<MapChange> Changes => _changes.AsSpan(0, _count);

    /// <summary>
    /// How many changes the map has taken since the session started, these included. A view keeps the count it asked
    /// the map at, and asks again when this isn't it any more: a count that moved by more than
    /// <see cref="Changes"/> holds means changes it never saw, two snapshots built before its frame (a step run at once,
    /// then the frame's), so it asks for the whole map rather than draw only these.
    /// </summary>
    public long Edits { get; private set; }

    /// <summary>The map's fixed facts the door was opened with: none while the game shows no map.</summary>
    internal MapFacts Facts { get; private set; } = MapFacts.None;

    /// <summary>Opens the door on the game's map, if it shows one, and reads its fixed facts.</summary>
    internal void Open(Sim sim)
    {
        _count = 0;
        if (!sim.OpenMap(_door))
            return;
        Facts = new MapFacts(_door.TakeFacts()!); // !: OpenMap checked the map pushed them
    }

    /// <summary>
    /// Takes the changes the map recorded since the snapshot before, in order. Nothing allocated, but for the list
    /// growing past the most changes a snapshot took so far.
    /// </summary>
    /// <exception cref="InvalidOperationException">The game's map recorded a change its door couldn't take: its moments would lie.</exception>
    internal void Take()
    {
        if (_door.Broken is { } why)
        {
            throw new InvalidOperationException(
                $"The game's map recorded a change its facts as pushed can't hold: {why}. Its IShownMap records what it changed, as it changed it (decision 506)."
            );
        }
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
        Edits += _count;
        _door.Clear();
    }

    /// <summary>Closes the door: its session is gone, and the map records nothing more there.</summary>
    internal void Close() => _door.Close();
}
