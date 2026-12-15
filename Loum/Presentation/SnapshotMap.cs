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
/// those of every tick it covers, on the sim's thread, and this reads them as the frame's buffer holds them (decision
/// 517, amended, #401). Taking no change allocates nothing.
/// </remarks>
/// <example>
/// A view drawing the map again once the frame's ticks changed it:
/// <code source="Docs/Presenter/Snippets/Queries/TilesOf.cs" region="Ask" lang="csharp"/>
/// </example>
public sealed class SnapshotMap
{
    private readonly MapChanges _changes;
    private SnapshotBuffer _shown;

    /// <summary>
    /// Only a snapshot makes one, reading <paramref name="shown"/> until it's shown another, the changes taken from
    /// <paramref name="changes"/>, the sim's side's door.
    /// </summary>
    internal SnapshotMap(SnapshotBuffer shown, MapChanges changes)
    {
        _shown = shown;
        _changes = changes;
    }

    /// <summary>
    /// The map's changes since the snapshot before, in the order they happened, across every tick the snapshot covers;
    /// empty after a frame that ran no tick, and in the session's first snapshot.
    /// </summary>
    public ReadOnlySpan<MapChange> Changes => _shown.MapChanges.Values;

    /// <summary>
    /// How many changes the map has taken since the session started, these included. A view keeps the count it asked
    /// the map at, and asks again when this isn't it any more: a count that moved by more than
    /// <see cref="Changes"/> holds means changes it never saw, two snapshots built before its frame (a step run at once,
    /// then the frame's), so it asks for the whole map rather than draw only these.
    /// </summary>
    public long Edits => _shown.Edits;

    /// <summary>The map's fixed facts the door was opened with: none while the game shows no map.</summary>
    internal MapFacts Facts { get; set; } = MapFacts.None;

    /// <summary>Reads <paramref name="shown"/> from now on.</summary>
    internal void Show(SnapshotBuffer shown) => _shown = shown;

    /// <summary>
    /// Mode A, on the sim's thread: the changes the map recorded since the snapshot before become the frame's, in
    /// order, what a build does.
    /// </summary>
    /// <exception cref="InvalidOperationException">The game's map recorded a change its door couldn't take: its moments would lie.</exception>
    internal void Take()
    {
        _shown.MapChanges.Clear();
        _changes.Take(_shown.MapChanges, _shown.Tick);
        _shown.Edits = _changes.Edits;
    }
}

/// <summary>
/// The sim's side of <see cref="SnapshotMap"/> (decisions 506 and 517): the door the game's map records its changes
/// into, opened by the session's first snapshot, its changes taken on the sim's thread.
/// </summary>
internal sealed class MapChanges
{
    private MapDoor _door = new(); // a new one for each game a restart starts (#403)

    /// <summary>
    /// How many changes the map has taken since the session started, the maps of the games before a restart's
    /// included, and one more for each restart: a view comparing it sees the map changed by more than a frame's list.
    /// </summary>
    public long Edits { get; private set; }

    /// <summary>
    /// Opens the door on the game's map, if it shows one, and reads its fixed facts; <see cref="MapFacts.None"/> when
    /// it shows none.
    /// </summary>
    public MapFacts Open(Sim sim)
    {
        if (!sim.OpenMap(_door))
            return MapFacts.None;
        return new MapFacts(_door.TakeFacts()!); // !: OpenMap checked the map pushed them
    }

    /// <summary>
    /// A restart (#403): opens a new door on <paramref name="sim"/>'s map, as <see cref="Open"/>, and reads its facts.
    /// The door before stays open until <see cref="Close"/>, so a refusal here leaves the game running untouched.
    /// </summary>
    /// <returns>The new door, to give <see cref="Restart"/> once the restart goes on; and the map's facts.</returns>
    public static (MapDoor Door, MapFacts Facts) OpenOn(Sim sim)
    {
        var door = new MapDoor();
        if (!sim.OpenMap(door))
            return (door, MapFacts.None);
        return (door, new MapFacts(door.TakeFacts()!)); // !: OpenMap checked the map pushed them
    }

    /// <summary>
    /// A restart (#403), the door before closed: changes taken through <paramref name="door"/> from now on, the count
    /// moved by one, a change no frame's list holds, so every view asks the new map.
    /// </summary>
    public void Restart(MapDoor door)
    {
        _door = door;
        Edits++;
    }

    /// <summary>
    /// Adds the changes the map recorded since the last take to <paramref name="into"/>, in order, stamped with
    /// <paramref name="tick"/>, the one built after. Nothing allocated, but for the list growing past the most it held.
    /// </summary>
    /// <exception cref="InvalidOperationException">The game's map recorded a change its door couldn't take: its moments would lie.</exception>
    public void Take(Moments<MapChange> into, long tick)
    {
        if (_door.Broken is { } why)
        {
            throw new InvalidOperationException(
                $"The game's map recorded a change its facts as pushed can't hold: {why}. Its IShownMap records what it changed, as it changed it (decision 506)."
            );
        }
        var edits = _door.Edits;
        foreach (var (kind, x, y, width, height, value) in edits)
        {
            var what = kind switch
            {
                MapEditKind.Terrain => MapChangeKind.Terrain,
                MapEditKind.Placed => MapChangeKind.Placed,
                _ => MapChangeKind.Removed,
            };
            into.Add(new MapChange(what, x, y, width, height, value), tick);
        }
        Edits += edits.Length;
        _door.Clear();
    }

    /// <summary>Closes the door: its session is gone, and the map records nothing more there.</summary>
    public void Close() => _door.Close();
}
