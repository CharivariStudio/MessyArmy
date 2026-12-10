using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// Where a unit is, in milli-tiles ("Space and the map"): integers only, its tile <c>(X / 1000, Y / 1000)</c>. Every
/// <c>mobile</c> unit has one. A presenter reads it through a watcher's query, with the unit's <see cref="SimId"/>.
/// </summary>
/// <param name="X">Milli-tiles along the map's x.</param>
/// <param name="Y">Milli-tiles along the map's y.</param>
[State]
public record struct Position(int X, int Y)
{
    /// <summary>
    /// Where a <c>mobile</c> unit is before it's placed (#108): off every map, so never where a placed unit stands.
    /// Messy's start places the units it begins with (decision 412); the walk's pass places one spawned in play on its
    /// first tick, as a starting unit is placed, on one of the two tiles any unit can stand on nearest the centre, drawn
    /// by its id and the tick; on a map with no such tile it stays here, and its orders are refused.
    /// </summary>
    public static Position Nowhere => new(-1, -1);
}

/// <summary>
/// Where a unit walks (decision 416): its goal, and its next waypoint, the furthest turn of the cheapest route there
/// it can walk straight to at no more effort (string pulling, decision 420's note), which it asks for again as it
/// comes to each one, a few ticks ahead (decision 415); and the step it's on, a stretch of that line within one
/// tile, with the effort it costs (decision 425); and, where its walk cuts a turn's corner (decision 468), the cut's
/// points after its waypoint. A unit standing still has every point where it stands, no effort and nothing asked. One
/// plain value with no route to go stale: 80 bytes, the 16 decision 416 counts, the step's two ends, its effort and
/// what's left of it, the tick its next answer is due, and the cut's points left with how many (decision 469).
/// </summary>
/// <remarks>
/// <para>
/// Effort is what a step costs to walk: its length in milli-tiles times four times what the tile it's in costs the
/// unit's kind (#114's rule: a unit's pace is the tile under it, changing at the tile's edge). So a straight step
/// from one tile's centre to the next's on terrain costing 1 is 4,000, twice what the search counts it (decision 420)
/// to keep whole numbers; a diagonal through the corner between two such tiles, 707 milli-tiles in each, 5,656; and
/// a unit of speed <c>s</c> has <c>4 s</c> a tick. Along rows and columns the cheapest route is exactly the fastest;
/// across a corner the search counts the two tiles beside it too, so where they cost otherwise than the two the
/// diagonal joins, the fastest route can differ from the cheapest by a few ticks a step.
/// </para>
/// <para>
/// A search in flight is this value and nothing else (decision 415): the unit asked the way on from
/// <see cref="Next"/> to <see cref="Goal"/>, and takes the answer on tick <see cref="Due"/>. So a save holds it, and a
/// load asks again and takes the same answer on the same tick, of the map the save holds (decision 449): one asked
/// before an edit of the map (<see cref="SetTerrain"/>) and due after it is the edited map's, the edit asking it again
/// (decision 450). Where a turn is cut (decision 468), or wrapped round the obstacle corners it bends at (decisions 470
/// and 471), the way on is asked from the cut's or the wrap's last point instead, the points before it being walked
/// through with no search (decision 469).
/// </para>
/// </remarks>
[State(Version = 5)] // decision 421: `Left` was milli-tiles before m3a; #112 adds the step's start and its effort (3); m3b adds `Due`, `Next` is also where it waits (4, its branch's only, never on master), and a step is a stretch within one tile, priced by that tile (5, #114); decision 469 adds the cut's points and `CutsLeft`, fields added with no meaning changed, so still 5, a save from before loading with no cut
public struct Walk
{
    /// <summary>Where it's sent, in milli-tiles.</summary>
    public Position Goal;

    /// <summary>
    /// Where it walks straight to now, in milli-tiles: the centre of the furthest tile its route turns at that the
    /// straight line reaches at no more effort than the route, or the goal itself; or, off its tile's centre with no
    /// open line to the route's first turn, that centre; or, where its walk wraps that turn round the obstacle corners
    /// it bends at (decisions 470 and 471), a bend a milli-tile off one, or a point of a corner's arc; or, where its walk
    /// cuts that turn (decision 468), a point of the cut; <see cref="CutsLeft"/> more to come. While <see cref="Due"/>
    /// says an answer is coming and none is left, also where the way on was asked from, and where it waits for it: after
    /// an order, the end of the step it was on, or where it stood.
    /// </summary>
    public Position Next;

    /// <summary>
    /// Where the step it's on began, in milli-tiles: where its line entered the step's tile, or the point it set off
    /// from.
    /// </summary>
    public Position StepStart;

    /// <summary>
    /// Where the step it's on ends, in milli-tiles: where its line leaves the step's tile, on the tile's edge, or
    /// <see cref="Next"/> itself on the last stretch to it.
    /// </summary>
    public Position StepEnd;

    /// <summary>
    /// The effort left to <see cref="StepEnd"/>: the step's <see cref="Effort"/>, less what the unit spent each tick
    /// since it set off. The walk counts down this, so a unit lands on each step's end at the tick the step's effort
    /// says, and stands that part of the way back from <see cref="StepEnd"/> to <see cref="StepStart"/>. 0 standing:
    /// on its goal, or on a waypoint whose way on hasn't come yet.
    /// </summary>
    public int Left;

    /// <summary>
    /// The step's effort, set when the unit set off on it (decision 425): its length in milli-tiles at its tile's
    /// pace, four times what the tile costs the unit's kind.
    /// </summary>
    public int Effort;

    /// <summary>
    /// The tick the waypoint after <see cref="Next"/>, or after the cut's last point when a cut is left, on the way to
    /// <see cref="Goal"/>, is due (decision 415): the tick it was asked on and the walk's delay more. 0 when nothing is
    /// asked: standing on its goal, on its last leg, or still further from where it asks than that many ticks.
    /// </summary>
    public long Due;

    /// <summary>
    /// The point it walks to after <see cref="Next"/>, when <see cref="CutsLeft"/> is 1 or more: a cut's (decisions 468
    /// and 469), or a wrap's, its next bend or arc's point (decisions 470 and 471); (0, 0) otherwise, as a save from
    /// before holds it.
    /// </summary>
    public Position Cut1;

    /// <summary>The point after <see cref="Cut1"/>, when <see cref="CutsLeft"/> is 2 or more; (0, 0) otherwise.</summary>
    public Position Cut2;

    /// <summary>The point after <see cref="Cut2"/>, when <see cref="CutsLeft"/> is 3; (0, 0) otherwise.</summary>
    public Position Cut3;

    /// <summary>
    /// How many points it walks through after <see cref="Next"/>, <see cref="Cut1"/> first, 0 to 3 (decision 469): a
    /// cut's, or a wrap's bends and arcs, as many corners whole as fit (decision 471); 0 where its turn is sharp, none is
    /// left, or a save from before held none. It asks the way on from the last of them, and walks to each in turn with
    /// no search.
    /// </summary>
    public int CutsLeft;
}

/// <summary>
/// A unit's speed and its route kind (<c>mobile</c>): from the data, never changed. A presenter reads it through a
/// channel (decision 474: its body's disc drawn at its radius, <see cref="MessyTerrains.Radius"/>).
/// </summary>
[Fixed]
public record struct Mobile
{
    /// <summary>Milli-tiles per tick on a terrain costing 1, more than 0.</summary>
    public int Speed;

    /// <summary>
    /// How it moves (decisions 425 and 474): the place of its route kind, its kind of movement and its body, among
    /// those the data's units use (<see cref="MessyTerrains.Used(int)"/>), what the map's routes name its tables by. A
    /// place, not a <c>Ref</c> (S1b): a route kind is no entry of the data, and this is baked again from the data on
    /// every build and load, never saved, so a load across a data edit of the bodies takes the new ones' kinds.
    /// </summary>
    public int Kind;
}

/// <summary>
/// Messy's first command (decision 374): the player sends <paramref name="Unit"/> to <paramref name="To"/>, the point
/// clicked, in milli-tiles, converted once on the clicking machine. Sent with <c>sim.Send(player, new MoveUnit(...))</c>,
/// it runs first in the next tick: a point on a tile the unit can't cross, a footprint's among them (decision 440),
/// goes to the nearest one it can, and the unit takes the cheapest route there, its first waypoint coming a few ticks
/// later (decision 415); a unit that isn't a
/// living <c>mobile</c> one, a point off the map or one no route leads to is a <see cref="CommandRejected"/> with a
/// <see cref="MoveRefusal"/>, and changes nothing.
/// </summary>
/// <param name="Unit">The unit, by its stable id.</param>
/// <param name="To">The point, in milli-tiles.</param>
[Refusals(typeof(MoveRefusal))]
public readonly record struct MoveUnit(SimId Unit, Position To);

/// <summary>Why a <see cref="MoveUnit"/> was rejected: a <see cref="CommandRejected.Reason"/>, as an int.</summary>
public enum MoveRefusal
{
    /// <summary>The point is off the map.</summary>
    OffMap = 1,

    /// <summary>No tile of the map is walkable: none any kind of movement in use crosses, or none the unit's kind does.</summary>
    NoWalkableTile = 2,

    /// <summary>No living unit has that id.</summary>
    NoSuchUnit = 3,

    /// <summary>The unit isn't <c>mobile</c>.</summary>
    NotMobile = 4,

    /// <summary>No route leads from where the unit stands to the point (decision 425): the unit stays as it was.</summary>
    Unreachable = 5,
}

/// <summary>
/// Messy's command that edits the map (decision 432): the tiles of the rectangle <paramref name="Width"/> by
/// <paramref name="Height"/> whose first tile is (<paramref name="X"/>, <paramref name="Y"/>), in tiles, become
/// <paramref name="Terrain"/>. Sent with <c>sim.Send(player, new SetTerrain(...))</c>, it runs first in the next
/// tick, among that tick's commands in their order, before any unit takes an order: where an order of the same tick
/// leads and whether a route answers it are the edited map's, whichever was sent first; only what an order is
/// rejected for as it runs, a point off the map or a map nobody walks, is the map's as the commands before it left
/// it. The map's routes are edited with its tiles, in their turn among the searches, so a way on asked before it is
/// the old map's and one asked after the new one's. A rectangle that
/// isn't whole on the map, or a terrain that isn't one of the data's, is a <see cref="CommandRejected"/> with a
/// <see cref="TerrainRefusal"/>, and changes nothing; the terrain the tiles have already changes nothing either,
/// and is no refusal.
/// </summary>
/// <remarks>
/// A unit walking keeps the step it's on and asks its way on as it would have, of the map as it now is; where the
/// line to its waypoint is cut, it stands at the end of the last step it could take and asks from there, and stays
/// there when no route is left. A unit on a tile of the rectangle its kind can no longer cross is moved, on the
/// tick the edit runs, to the nearest place it can, by the rule a load's repair and an order's point are moved by
/// (<see cref="MessyMap.Reachable"/>, decision 442): a walker keeps its goal and asks its way on from there, a unit
/// standing stands there; where its kind crosses no tile of the map any more, it stands where it is, its orders
/// refused, until an edit gives its kind tiles to cross again, which moves it so wherever it stands. A walker whose
/// goal is on a tile of the rectangle its kind can no longer cross has its goal moved where an order onto it would go
/// (decision 440), and walks on there, as if so ordered on that tick. A tile under a footprint keeps its mask, and
/// stays crossed by nothing whatever terrain it's given (decision 437). No save holds the map yet (decision 438, its
/// own step): a load makes it again from the seed, without the edits (<see cref="MessyMap"/> says what each load then does).
/// </remarks>
/// <param name="X">The rectangle's first column, in tiles.</param>
/// <param name="Y">Its first row.</param>
/// <param name="Width">How many columns, 1 at least.</param>
/// <param name="Height">How many rows, 1 at least.</param>
/// <param name="Terrain">The terrain, an entry of the data's <c>terrains:</c>: <c>data.Id(Terrains.Rock).AsRef</c>.</param>
[Refusals(typeof(TerrainRefusal))]
public readonly record struct SetTerrain(int X, int Y, int Width, int Height, Ref<TerrainEntry> Terrain)
{
    /// <summary>The command for a terrain named by its handle (decision 117), <c>SetTerrain.Of(data, Terrains.Rock, 10, 12, 1, 20)</c>.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="InvalidOperationException">The data has no such terrain: a hot reload removed it.</exception>
    public static SetTerrain Of(GameData data, EntryKey<TerrainEntry> terrain, int x, int y, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(data);
        return new SetTerrain(x, y, width, height, data.Id(terrain).AsRef);
    }
}

/// <summary>Why a <see cref="SetTerrain"/> was rejected: a <see cref="CommandRejected.Reason"/>, as an int.</summary>
public enum TerrainRefusal
{
    /// <summary>The rectangle has no tile, or isn't whole on the map.</summary>
    OffMap = 1,

    /// <summary>The terrain is none of the data's.</summary>
    NoSuchTerrain = 2,

    /// <summary>The map was read from a file (<c>run --map</c>, decision 490): it takes no edit.</summary>
    ReadOnlyMap = 3,
}

/// <summary>Every mobile unit: where it is and where it walks.</summary>
[Read<SimId>, Write<Position>, Write<Walk>, Read<Mobile>]
internal readonly partial struct WalkerQuery;

/// <summary>Every unit that isn't mobile: what a rejected order is told apart by.</summary>
[Read<SimId>, Without<Mobile>]
internal readonly partial struct StillQuery;
