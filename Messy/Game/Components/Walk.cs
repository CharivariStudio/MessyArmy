using Loum.Ecs;

namespace Messy.Game;

/// <summary>
/// Where a unit walks (decision 416): its goal, and its next waypoint, the furthest turn of the cheapest route there
/// it can walk straight to at no more effort (string pulling, decision 420's note), which it asks for again as it
/// comes to each one, a few ticks ahead (decision 415); and the step it's on, a stretch of that line within one
/// tile, with the effort it costs (decision 425); and, where its walk cuts a turn's corner (decision 468) or its leg is
/// shorter than the delay (#311), the points it holds after its waypoint. A unit standing still has every point where
/// it stands, no effort and nothing asked. One plain value with no route to go stale: 80 bytes, the 16 decision 416
/// counts, the step's two ends, its effort and what's left of it, the tick its next answer is due, and the points it
/// holds left with how many (decision 469).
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
/// and 471), or its leg is shorter than the delay and the point the answer pulls on to is held after it (#311), the
/// way on is asked from the last point it holds instead, the points before it being walked through with no search
/// (decision 469).
/// </para>
/// </remarks>
[State(Version = 5)] // decision 421: `Left` was milli-tiles before m3a; #112 adds the step's start and its effort (3); m3b adds `Due`, `Next` is also where it waits (4, its branch's only, never on master), and a step is a stretch within one tile, priced by that tile (5, #114); decision 469 adds the cut's points and `CutsLeft`, fields added with no meaning changed, so still 5, a save from before loading with no cut; #311 holds a short leg's points in them too, walked and asked from as a cut's, so still 5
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
    /// The tick the waypoint after <see cref="Next"/>, or after the last point it holds when one is left, on the way to
    /// <see cref="Goal"/>, is due (decision 415): the tick it was asked on and the walk's delay more. 0 when nothing is
    /// asked: standing on its goal, on its last leg, or still further from where it asks than that many ticks.
    /// </summary>
    public long Due;

    /// <summary>
    /// The point it walks to after <see cref="Next"/>, when <see cref="CutsLeft"/> is 1 or more: a cut's (decisions 468
    /// and 469), a wrap's, its next bend or arc's point (decisions 470 and 471), or, where the leg to
    /// <see cref="Next"/> is shorter than the walk's delay, the point the answer that gave it pulls on to from there
    /// (decision 416 as amended, #311); (0, 0) otherwise, as a save from before holds it.
    /// </summary>
    public Position Cut1;

    /// <summary>The point after <see cref="Cut1"/>, when <see cref="CutsLeft"/> is 2 or more; (0, 0) otherwise.</summary>
    public Position Cut2;

    /// <summary>The point after <see cref="Cut2"/>, when <see cref="CutsLeft"/> is 3; (0, 0) otherwise.</summary>
    public Position Cut3;

    /// <summary>
    /// How many points it walks through after <see cref="Next"/>, <see cref="Cut1"/> first, 0 to 3 (decision 469): a
    /// cut's, a wrap's bends and arcs, as many corners whole as fit (decision 471), and a short leg's points held after
    /// them (#311); 0 where its turn is sharp and its leg no shorter than the delay, none is left, or a save from
    /// before held none. It asks the way on from the last of them, and walks to each in turn with no search.
    /// </summary>
    public int CutsLeft;
}
