using Loum.Presentation;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// How a unit is drawn between the sim's ticks (#171), its heading and how far along its track it is drawn: Godot's
/// <c>UnitsView</c> keeps one a unit and draws it, a test runs it alone (Messy.Tests compiles this file).
/// </summary>
internal struct DrawnUnit
{
    /// <summary>The sim's moment it's drawn at, in ticks: a point of its track, never ahead of the last tick drawn.</summary>
    public double Time;

    /// <summary>
    /// Walking, how far its ease in has gone, 0 standing to 1 eased in, over <see cref="Rise"/> of the ease: its pace
    /// is <see cref="DrawnMotion.Smoothstep"/> of it times <see cref="Catch"/>. Stopping, how much of its ease out is
    /// left, 1 to 0 at rest.
    /// </summary>
    public double Pace;

    /// <summary>
    /// Walking, its pace once eased in, in the sim's ticks a tick: 1 at the sim's, up to 1.5 while it wins back a lag
    /// beyond half the ease, down to 0.5 while it rebuilds one below it; turned toward that at a bounded rate.
    /// </summary>
    public double Catch;

    /// <summary>The tick of the stop it's easing out to, +∞ while it walks or stands.</summary>
    public double Stop;

    /// <summary>Stopping: its pace as its ease out began, in the sim's ticks a tick.</summary>
    public double Amplitude;

    /// <summary>Stopping: how long its ease out takes, in ticks.</summary>
    public double Duration;

    /// <summary>
    /// How long its ease in takes, in lengths of the ease: 1 setting off from a stand, at most half setting off from a
    /// turnaround, the walk turned back or aside with no stand, less when the ease leaves less room (#181).
    /// </summary>
    public double Rise;

    /// <summary>Where it heads on screen, in radians clockwise from east, the screen's y pointing down.</summary>
    public double Heading;

    /// <summary>
    /// The tick of the piece of its track it's drawn on, whose shape is held while it's drawn on it (#187): −∞ for
    /// none. Its shape is <see cref="Leave"/>, <see cref="Reach"/> and <see cref="Curved"/>.
    /// </summary>
    public double PieceTick;

    /// <summary>The held piece's tangent where it leaves its first tick, in tiles over the piece.</summary>
    public (double X, double Y) Leave;

    /// <summary>The held piece's tangent where it reaches its second tick, in tiles over the piece.</summary>
    public (double X, double Y) Reach;

    /// <summary>Whether the held piece is drawn as a curve, or straight along its chord.</summary>
    public bool Curved;

    /// <summary>A unit standing at <paramref name="time"/>, heading <paramref name="heading"/>.</summary>
    public static DrawnUnit Standing(double time, double heading) =>
        new()
        {
            Time = time,
            Catch = 1,
            Stop = double.PositiveInfinity,
            Rise = 1,
            Heading = heading,
            PieceTick = double.NegativeInfinity,
        };
}

/// <summary>
/// The pure part of drawing a unit between ticks (#171), on its track, its position at each of the last few ticks:
/// the drawn point stays on a curve through the sim's positions (#187,
/// <see cref="At(ReadOnlySpan{Position}, double)"/>), at a moment of the sim that eases off the sim's pace as it sets
/// off and eases back to rest as it stops, never ahead of the sim and never more than the ease behind.
/// <list type="bullet">
/// <item>Setting off, its pace eases in by a smoothstep over the ease: it then walks half the ease behind the sim, the
/// room it needs to ease out before a stop it sees coming.</item>
/// <item>Walking, its pace leans toward that lag of half the ease, up to 1.5 times the sim's to win back more, down to
/// half of it to rebuild less, so a stop soon after a start or a stand still has its room.</item>
/// <item>Stopping, it eases out by a smoothstep from the pace it has, timed to rest on the sim's own position at most
/// the ease after the sim, shorter when it sees the stop late.</item>
/// <item>A stand of a single tick between two walks the same way (less than a right angle apart), its set-off already
/// in the track (a waypoint's leg shorter than the search's delay for the next, say), isn't drawn as a stop: the unit
/// eases toward it, then walks on through it, the stand costing no motion. One where the walk turns back or aside is a
/// stop.</item>
/// <item>A turnaround, a tick where the sim turns the walk back or aside, a right angle or more, with no stand between
/// (an order behind a walker, its way on taken at once, #181), is a stop of no ticks: the unit eases out onto the
/// corner and back in along the new way over half the ease each, less when the ease leaves less room, so it turns
/// without swinging round at pace and stays within the ease behind the sim. One it meets the ease behind already (after
/// a hitch, or a set-off soon after a stop) leaves no room, and is walked through as the sim walks it.</item>
/// </list>
/// Its heading turns toward the way it walks at a bounded rate, and is kept while it stands.
/// </summary>
internal static class DrawnMotion
{
    /// <summary>The heading of a unit before its first move: south, toward the viewer, as its marker faces.</summary>
    public const double South = Math.PI / 2;

    // The longest stand drawn through rather than stopped at, in ticks: the user's choice for #171 (2026-11-18, option
    // B), a one-tick stand mid-walk (a waypoint's leg shorter than the search's delay) passed through with a slight
    // slowdown when the walk goes on the same way, less than a right angle from the way it came (Passes), every longer
    // one, and every one where it turns back or aside, a full eased stop. 0 (option A) would draw every stand as a
    // stop, at the cost of a harder stop after a short leg.
    private const int Passed = 1;

    // The most a frame moves a unit in one step of its integration, in ticks: its pace and its lag change little in it.
    private const double Substep = 0.05;

    // The bounds of a walker's pace once eased in, in the sim's ticks a tick.
    private const double Slowest = 0.5;
    private const double Fastest = 1.5;

    /// <summary>The smoothstep, <c>3x² − 2x³</c> on 0 to 1, 0 before and 1 after: the drawn pace from the ease's place.</summary>
    public static double Smoothstep(double x) =>
        x <= 0 ? 0
        : x >= 1 ? 1
        : x * x * (3 - (2 * x));

    /// <summary>The inverse of <see cref="Smoothstep"/> on 0 to 1, found by halving, the smoothstep rising there.</summary>
    public static double Unsmoothstep(double pace)
    {
        if (pace <= 0)
            return 0;
        if (pace >= 1)
            return 1;
        var (low, high) = (0.0, 1.0);
        for (var halving = 0; halving < 52; halving++) // a double's precision
        {
            var middle = (low + high) / 2;
            if (Smoothstep(middle) < pace)
                low = middle;
            else
                high = middle;
        }
        return high;
    }

    /// <summary>
    /// The smoothstep's integral, <c>x³ − x⁴/2</c> on 0 to 1: how far, in lengths of its ease, a unit easing out from
    /// pace 1 still goes when <paramref name="left"/> of its ease is left.
    /// </summary>
    public static double Covered(double left) =>
        left <= 0 ? 0
        : left >= 1 ? 0.5
        : left * left * left * (1 - (left / 2));

    /// <summary>
    /// Moves <paramref name="unit"/> on along <paramref name="track"/> (its position at ticks 0, 1, ... in order) by a
    /// frame of <paramref name="frame"/> ticks, the last tick drawn now <paramref name="now"/> (between the track's
    /// last two), easing over <paramref name="ease"/> ticks as the class says. Standing, it's drawn at
    /// <paramref name="now"/>, on the sim's position. An ease of 0 draws it at <paramref name="now"/>, the sim's
    /// moment, on the curve through its positions.
    /// </summary>
    public static void Advance(ref DrawnUnit unit, ReadOnlySpan<Position> track, double now, double frame, double ease)
    {
        Move(ref unit, track, now, frame, ease);
        Hold(ref unit, track);
    }

    // Advance's move of the drawn moment, the piece it's drawn on held after.
    private static void Move(ref DrawnUnit unit, ReadOnlySpan<Position> track, double now, double frame, double ease)
    {
        if (ease <= 0)
        {
            // At the sim's moment, the piece it's drawn on kept held: drawn at once on each piece, whose next tick
            // the sim hasn't run yet, it's still drawn along one curve.
            unit = DrawnUnit.Standing(now, unit.Heading) with
            {
                PieceTick = unit.PieceTick,
                Leave = unit.Leave,
                Reach = unit.Reach,
                Curved = unit.Curved,
            };
            return;
        }
        // No further than the sim has gone since it was drawn, which a track started anew after a hitch brings forward;
        // past the track, the lag cap decides anyway.
        var left = Math.Clamp(Math.Min(frame, now - unit.Time), 0, DrawnTrack.Length);
        while (true)
        {
            if (unit.Stop == double.PositiveInfinity && !Moving(track, unit.Time))
            {
                // At rest: nothing to draw until it sets off, so it waits at the sim's moment, then sets off from rest
                // at the moment the sim did, as much of the frame left as has gone since.
                var setOff = NextMove(track, unit.Time);
                if (setOff >= now)
                {
                    unit = DrawnUnit.Standing(now, unit.Heading);
                    return;
                }
                left = Math.Min(left, now - setOff);
                unit = DrawnUnit.Standing(setOff, unit.Heading);
            }
            if (left <= 0)
                break;
            var step = Math.Min(left, Substep);
            left -= step;
            if (unit.Stop < double.PositiveInfinity && Passes(track, (int)unit.Stop))
                Resume(ref unit);
            // What's left of a step it comes to rest in goes on, so a turnaround's rest costs no lag beyond its ease.
            left +=
                unit.Stop < double.PositiveInfinity
                    ? Stopping(ref unit, step)
                    : Walking(ref unit, track, now - left - step, step, ease);
        }
        unit.Time = Math.Min(unit.Time, now);
    }

    // A unit easing out to a stop that turns out to be a stand it walks through: back to its walk, at the pace it has.
    private static void Resume(ref DrawnUnit unit)
    {
        var pace = unit.Amplitude * Smoothstep(unit.Pace);
        var paced = Math.Max(unit.Catch, pace);
        unit = unit with { Stop = double.PositiveInfinity, Catch = paced, Pace = Unsmoothstep(pace / paced) };
    }

    // A step of `step` ticks of a unit easing out to its stop: what's left of the step once it rests there.
    private static double Stopping(ref DrawnUnit unit, double step)
    {
        var rest = unit.Pace * unit.Duration; // the ticks its ease out has left
        if (step >= rest)
        {
            unit = Rested(unit, unit.Stop, unit.Rise);
            return step - rest;
        }
        unit.Pace -= step / unit.Duration;
        unit.Time = unit.Stop - (unit.Amplitude * unit.Duration * Covered(unit.Pace));
        return 0;
    }

    // The most an ease in toward `paced` (its Catch) adds to the lag, in lengths of that ease in: the lag grows while
    // its pace, `paced` times the smoothstep, is under the sim's, up to the ease's place x where the smoothstep is
    // 1 / paced, by x − paced · Covered(x); at 1 or under, the whole ease in, `1 − paced / 2`. Past x the lag falls
    // again, so budgeting the ease in's net cost alone would let the lag peak above the ease, and the cap there jerk
    // the pace (#181's review).
    private static double Rising(double paced)
    {
        var x = Unsmoothstep(1 / paced);
        return x - (paced * Covered(x));
    }

    // `unit` at rest at `stop`, setting off over `rise` of the ease: at a stand it's set off from rest anew, at a
    // turnaround it sets off at once along the new way, the pace it had won back kept for the lag its rest cost.
    private static DrawnUnit Rested(in DrawnUnit unit, double stop, double rise) =>
        DrawnUnit.Standing(stop, unit.Heading) with
        {
            Catch = unit.Catch,
            Rise = rise,
        };

    // A step of `step` ticks of a walking unit from the moment `then` on: its pace eased in and leaning toward a lag of
    // half the ease or, the stop it sees close enough, its ease out begun; what's left of the step if it rests in it,
    // the stop reached or its ease out over.
    private static double Walking(
        ref DrawnUnit unit,
        ReadOnlySpan<Position> track,
        double then,
        double step,
        double ease
    )
    {
        var lag = then - unit.Time;
        var pace = Smoothstep(unit.Pace) * unit.Catch;
        var stop = NextStop(track, unit.Time);
        // Its ease out from this pace takes `room` at most, so it rests no later than the ease after the sim, losing
        // `1 − pace / 2` of it to the lag; at a turnaround the ease in after it as long, losing up to Rising's share
        // more, each half the ease at most.
        var turning = stop < double.PositiveInfinity && Turns(track, (int)stop);
        var room = turning
            ? Math.Min(ease / 2, Math.Max((ease - lag) / (1 - (pace / 2) + Rising(unit.Catch)), 0))
            : Math.Min(ease, Math.Max((ease - lag) / (1 - (pace / 2)), 0));
        var rise = turning ? room / ease : 1;
        if (stop < double.PositiveInfinity && pace > 0)
        {
            // It covers half its ease out at this pace, so it begins once the stop is that close.
            var remaining = stop - unit.Time;
            if (remaining <= pace * room / 2)
            {
                unit = unit with
                {
                    Stop = stop,
                    Amplitude = pace,
                    Duration = 2 * remaining / pace,
                    Pace = 1,
                    Rise = rise,
                };
                return Stopping(ref unit, step); // its stop after its tick, so a Duration above 0
            }
        }
        var lean = Math.Clamp(1 + ((lag - (ease / 2)) / ease), Slowest, Fastest);
        unit.Catch += Math.Clamp(lean - unit.Catch, -step / ease, step / ease);
        unit.Pace = unit.Rise > 0 ? Math.Min(unit.Pace + (step / (ease * unit.Rise)), 1) : 1;
        if (unit.Pace >= 1)
            unit.Rise = 1; // eased in: a stand passed later eases back in over the whole ease
        var time = unit.Time + ((pace + (Smoothstep(unit.Pace) * unit.Catch)) / 2 * step);
        var tick = (int)Math.Floor(time);
        if (tick >= 0 && tick < track.Length - 1 && track[tick] == track[tick + 1] && Passes(track, tick))
            time = NextMove(track, tick) + (time - tick); // through the stand, which costs no motion
        time = Math.Max(time, then + step - ease); // never more than the ease behind, after a hitch
        if (time < stop)
        {
            unit.Time = time;
            return 0;
        }
        // At the stop, what's left of the step goes on from it: at a turnaround with no room left, a rise of 0, at once
        // at its pace, as the sim walks it, and as far as the ease's cap drew it.
        var past = (time - stop) / (time - unit.Time); // the share of the step it would have walked past the stop
        unit = Rested(unit, stop, rise);
        return step * past;
    }

    /// <summary>
    /// The point of <paramref name="track"/> at <paramref name="time"/>, in fractional tiles, in the sim's space
    /// (#187): on a centripetal Catmull-Rom curve through the track's positions, each tick's on it, so a cut turn is
    /// drawn as the curve it stands for, not its facets. A piece between two ticks is a cubic Hermite curve; at each
    /// end its tangent is the Catmull-Rom one through the ticks either side, or its own chord's, the mirrored point's,
    /// where that end is a stand, a turnaround, or the track's last tick known (its next not run yet), so the unit
    /// eases straight onto a corner and off it. A piece that would stray more than <see cref="Stray"/> from its chord's
    /// line is drawn straight, so a curve never visibly enters what the sim walked round.
    /// </summary>
    public static (double X, double Y) At(ReadOnlySpan<Position> track, double time)
    {
        var last = track.Length - 1;
        var tick = (int)Math.Clamp(Math.Floor(time), 0, last);
        if (tick == last)
            return (Space.Tiles(track[last].X), Space.Tiles(track[last].Y));
        return Piece.Of(track, tick, null).Point(time - tick);
    }

    /// <summary>
    /// Where <paramref name="unit"/> is drawn on <paramref name="track"/>, at its moment: on the piece of the curve it
    /// holds (<see cref="Hold"/>), as <see cref="At(ReadOnlySpan{Position}, double)"/> draws it otherwise.
    /// </summary>
    public static (double X, double Y) At(ReadOnlySpan<Position> track, in DrawnUnit unit)
    {
        var tick = Math.Floor(unit.Time);
        return tick == unit.PieceTick && tick >= 0 && tick < track.Length - 1
            ? Piece.Held(track, unit).Point(unit.Time - tick)
            : At(track, unit.Time);
    }

    /// <summary>
    /// The heading on screen of the step of <paramref name="track"/> at <paramref name="time"/>, in radians clockwise
    /// from east, as <see cref="Isometric.Facing"/> turns a move: the tangent of the curve
    /// <see cref="At(ReadOnlySpan{Position}, double)"/> draws (#187); none for a unit standing then.
    /// </summary>
    public static double? Travel(ReadOnlySpan<Position> track, double time)
    {
        if (!Moving(track, time))
            return null;
        var tick = (int)Math.Floor(time);
        return Piece.Of(track, tick, null).Heading(time - tick);
    }

    /// <summary>
    /// The heading on screen <paramref name="unit"/> walks at its moment on <paramref name="track"/>, the tangent of
    /// the piece it holds (<see cref="Hold"/>), as <see cref="Travel(ReadOnlySpan{Position}, double)"/> gives it
    /// otherwise; none standing.
    /// </summary>
    public static double? Travel(ReadOnlySpan<Position> track, in DrawnUnit unit)
    {
        if (!Moving(track, unit.Time))
            return null;
        var tick = Math.Floor(unit.Time);
        return tick == unit.PieceTick ? Piece.Held(track, unit).Heading(unit.Time - tick) : Travel(track, unit.Time);
    }

    // Holds the shape of the piece `unit` is drawn on, from the first frame drawn on it until it leaves it (#187), so
    // a tick the sim runs meanwhile never moves the point drawn: its far end along its chord, the mirrored point's,
    // while the tick after it isn't known, and still once it is. A piece following the one held leaves its tick along
    // the tangent that one reached it with, so the curve turns on smoothly, but at a stand or a turnaround (Sharp).
    private static void Hold(ref DrawnUnit unit, ReadOnlySpan<Position> track)
    {
        var tick = Math.Floor(unit.Time);
        if (tick == unit.PieceTick)
            return;
        if (tick < 0 || tick >= track.Length - 1 || track[(int)tick] == track[(int)tick + 1])
        {
            unit.PieceTick = double.NegativeInfinity; // on a stand or past the track: nothing to hold
            return;
        }
        var at = (int)tick;
        (double X, double Y)? lean = null;
        if (unit.PieceTick == tick - 1 && !Piece.Sharp(track, at, leaving: true))
        {
            // The tangent the held piece reached this tick with, per unit of the curve's parameter.
            var (dx, dy) = (Space.Tiles(track[at].X - track[at - 1].X), Space.Tiles(track[at].Y - track[at - 1].Y));
            var span = Math.Sqrt(Math.Sqrt((dx * dx) + (dy * dy)));
            var (x, y) = unit.Curved ? unit.Reach : (dx, dy);
            lean = (x / span, y / span);
        }
        var piece = Piece.Of(track, at, lean);
        (unit.PieceTick, unit.Leave, unit.Reach, unit.Curved) = (tick, piece.Leave, piece.Reach, piece.Curved);
    }

    /// <summary>
    /// The most a piece of the drawn curve may stray from its chord, the straight line between its two ticks, in
    /// tiles, its chord <paramref name="length"/> long: an eighth of it, at most 40 milli-tiles (#187, Q2).
    /// </summary>
    public static double Stray(double length) => Math.Min(length / 8, 0.04);

    // A piece of the drawn curve, from tick `tick` of a track to the next, in tiles: a cubic Hermite curve from From to
    // To over 0 to 1, leaving From along Leave and reaching To along Reach, each scaled to that parameter.
    private readonly record struct Piece(
        (double X, double Y) From,
        (double X, double Y) To,
        (double X, double Y) Leave,
        (double X, double Y) Reach,
        bool Curved
    )
    {
        public (double X, double Y) Chord => (To.X - From.X, To.Y - From.Y);

        // The piece from the track's tick `tick`, leaving it along `lean` (a tangent per unit of the curve's
        // parameter) where there's one, else as the class says, reaching the next as the class says; straight where
        // it would stray past the bound.
        public static Piece Of(ReadOnlySpan<Position> track, int tick, (double X, double Y)? lean)
        {
            var (from, to) = (Tiles(track[tick]), Tiles(track[tick + 1]));
            var chord = (X: to.X - from.X, Y: to.Y - from.Y);
            if (track[tick] == track[tick + 1])
                return new Piece(from, to, chord, chord, Curved: false); // a stand: its position throughout
            var length = Math.Sqrt((chord.X * chord.X) + (chord.Y * chord.Y));
            var (leaveSharp, reachSharp) = (
                lean is null && Sharp(track, tick, leaving: true),
                Sharp(track, tick + 1, leaving: false)
            );
            var leave = leaveSharp ? chord : Capped(Scaled(lean ?? Tangent(track, tick), length), chord, length);
            var reach = reachSharp ? chord : Capped(Scaled(Tangent(track, tick + 1), length), chord, length);
            var piece = new Piece(from, to, leave, reach, Curved: !leaveSharp || !reachSharp);
            return piece.Curved && piece.Strays(length) ? piece with { Curved = false } : piece;
        }

        // The piece `unit` holds, from its tick of `track`.
        public static Piece Held(ReadOnlySpan<Position> track, in DrawnUnit unit)
        {
            var tick = (int)unit.PieceTick;
            return new Piece(Tiles(track[tick]), Tiles(track[tick + 1]), unit.Leave, unit.Reach, unit.Curved);
        }

        // The point at `u`, 0 to 1, of the piece: on its curve, or its chord where it's straight.
        public (double X, double Y) Point(double u)
        {
            u = Math.Clamp(u, 0, 1);
            return Curved ? At(u) : (From.X + ((To.X - From.X) * u), From.Y + ((To.Y - From.Y) * u));
        }

        // The heading on screen at `u`, 0 to 1, of the piece, its tangent's, or its chord's where it's straight.
        public double Heading(double u)
        {
            var (x, y) = Curved ? Tangent(Math.Clamp(u, 0, 1)) : Chord;
            return Math.Atan2(x + y, 2.0 * (x - y)); // the move's direction on screen, (2(x − y), x + y)
        }

        // The point at `u` of the curve: the cubic Hermite basis on its ends and tangents.
        private (double X, double Y) At(double u)
        {
            var (u2, u3) = (u * u, u * u * u);
            var (from, leave, to, reach) = ((2 * u3) - (3 * u2) + 1, u3 - (2 * u2) + u, (3 * u2) - (2 * u3), u3 - u2);
            return (
                (from * From.X) + (leave * Leave.X) + (to * To.X) + (reach * Reach.X),
                (from * From.Y) + (leave * Leave.Y) + (to * To.Y) + (reach * Reach.Y)
            );
        }

        // The curve's derivative at `u`, the way it goes there.
        private (double X, double Y) Tangent(double u)
        {
            var u2 = u * u;
            var (from, leave, to, reach) = (
                (6 * u2) - (6 * u),
                (3 * u2) - (4 * u) + 1,
                (6 * u) - (6 * u2),
                (3 * u2) - (2 * u)
            );
            return (
                (from * From.X) + (leave * Leave.X) + (to * To.X) + (reach * Reach.X),
                (from * From.Y) + (leave * Leave.Y) + (to * To.Y) + (reach * Reach.Y)
            );
        }

        // Whether the curve strays further from the line of its chord, `length` long, than Stray allows, at its
        // furthest. Across the chord, the curve is f(u) = u(1 − u)((1 − u)a − ub), a and b its tangents' parts across
        // it: a cubic, at its furthest where its derivative, a quadratic, is 0, so it's measured there exactly.
        private bool Strays(double length)
        {
            var (dx, dy) = (Chord.X / length, Chord.Y / length);
            var (a, b) = ((Leave.X * dy) - (Leave.Y * dx), (Reach.X * dy) - (Reach.Y * dx));
            // f(u) = au − (2a + b)u² + (a + b)u³, f′(u) = a − 2(2a + b)u + 3(a + b)u².
            var (square, linear, constant) = (3 * (a + b), -2 * ((2 * a) + b), a);
            var bound = Stray(length);
            if (Math.Abs(square) < 1e-12)
                return linear != 0 && Off(-constant / linear) > bound;
            var discriminant = (linear * linear) - (4 * square * constant);
            if (discriminant < 0)
                return false; // f′ never 0: f rises or falls from 0 at u = 0 to 0 at u = 1, so it's 0 throughout
            var root = Math.Sqrt(discriminant);
            return Off((-linear - root) / (2 * square)) > bound || Off((-linear + root) / (2 * square)) > bound;

            // How far the curve is from its chord's line at `u`, 0 off the piece.
            double Off(double u) => u is > 0 and < 1 ? Math.Abs(u * (1 - u) * (((1 - u) * a) - (u * b))) : 0;
        }

        // Whether the curve, at the track's tick `tick`, goes along its own chord there, `leaving` it or reaching it:
        // where the tick on its other side is a stand's or not known yet, and at a turnaround (#181).
        public static bool Sharp(ReadOnlySpan<Position> track, int tick, bool leaving)
        {
            var other = leaving ? tick - 1 : tick + 1;
            return other < 0 || other >= track.Length || track[other] == track[tick] || Turns(track, tick);
        }

        // The centripetal Catmull-Rom tangent at the track's tick `tick`, through the ticks either side of it, which
        // differ from it (Sharp), each piece's parameter its chord's length to the power ½ (alpha 0.5: no cusp nor
        // loop, even with uneven ticks), per unit of that parameter.
        private static (double X, double Y) Tangent(ReadOnlySpan<Position> track, int tick)
        {
            var (before, at, after) = (Tiles(track[tick - 1]), Tiles(track[tick]), Tiles(track[tick + 1]));
            var (inX, inY, outX, outY) = (at.X - before.X, at.Y - before.Y, after.X - at.X, after.Y - at.Y);
            var came = Math.Sqrt(Math.Sqrt((inX * inX) + (inY * inY)));
            var goes = Math.Sqrt(Math.Sqrt((outX * outX) + (outY * outY)));
            var both = came + goes;
            return (
                (inX / came) - ((inX + outX) / both) + (outX / goes),
                (inY / came) - ((inY + outY) / both) + (outY / goes)
            );
        }

        // `tangent`, over a piece whose chord is `chord`, `length` long, shortened where it goes further along the
        // chord than twice its length, its way kept. No Catmull-Rom tangent does, but one a held piece hands on (Hold)
        // does where the piece after it is far shorter, an arrival's remainder after a whole step: its curve would then
        // go past its tick along the chord and back, its travel swinging round as it comes to rest. With both its
        // tangents within twice the chord along it, a Hermite curve never goes back along it (Fritsch and Carlson's
        // bound, α² + β² ≤ 9).
        private static (double X, double Y) Capped(
            (double X, double Y) tangent,
            (double X, double Y) chord,
            double length
        )
        {
            var along = ((tangent.X * chord.X) + (tangent.Y * chord.Y)) / length;
            var most = 2 * length;
            return along <= most ? tangent : (tangent.X * most / along, tangent.Y * most / along);
        }

        // A tangent per unit of a piece's parameter as a tangent over the piece's 0 to 1, its chord `length` long.
        private static (double X, double Y) Scaled((double X, double Y) tangent, double length)
        {
            var span = Math.Sqrt(length);
            return (tangent.X * span, tangent.Y * span);
        }

        private static (double X, double Y) Tiles(Position at) => (Space.Tiles(at.X), Space.Tiles(at.Y));
    }

    /// <summary>
    /// <paramref name="heading"/> turned toward <paramref name="target"/> the shorter way, by
    /// <paramref name="most"/> radians at most, between −π and π.
    /// </summary>
    public static double Turn(double heading, double target, double most)
    {
        var left = Math.IEEERemainder(target - heading, Math.Tau); // −π to π
        return Math.IEEERemainder(heading + Math.Clamp(left, -most, most), Math.Tau);
    }

    /// <summary>The nearest of the eight screen directions to <paramref name="heading"/>, for a marker or a sprite's frame.</summary>
    public static ScreenDirection Facing(double heading)
    {
        var octant = (int)Math.Round(heading / (Math.PI / 4));
        return (ScreenDirection)(((octant % 8) + 8) % 8);
    }

    // Whether the sim moves the unit in the step of the track that holds `time`: one past the track's last tick, it
    // doesn't know yet.
    private static bool Moving(ReadOnlySpan<Position> track, double time)
    {
        var tick = Math.Floor(time);
        return tick >= 0 && tick < track.Length - 1 && track[(int)tick] != track[(int)tick + 1];
    }

    // The first tick from `time`'s step that a step of the track moves from, or +∞.
    private static double NextMove(ReadOnlySpan<Position> track, double time)
    {
        for (var tick = (int)Math.Max(Math.Floor(time), 0); tick < track.Length - 1; tick++)
        {
            if (track[tick] != track[tick + 1])
                return tick;
        }
        return double.PositiveInfinity;
    }

    // The first tick after `time`'s step that the track stands still from, a stand it walks through aside, or turns
    // round at, or +∞ while it walks on as far as it goes.
    private static double NextStop(ReadOnlySpan<Position> track, double time)
    {
        for (var tick = (int)Math.Max(Math.Floor(time) + 1, 0); tick < track.Length - 1; tick++)
        {
            if (track[tick] == track[tick + 1] ? !Passes(track, tick) : Turns(track, tick))
                return tick;
        }
        return double.PositiveInfinity;
    }

    // Whether the track turns round at `tick` with no stand (#181): it moves into it and out of it, a right angle or
    // more apart, a turn it can't walk through at pace, as Passes refuses a stand.
    private static bool Turns(ReadOnlySpan<Position> track, int tick)
    {
        if (tick < 1 || tick >= track.Length - 1)
            return false;
        var (came, at, goes) = (track[tick - 1], track[tick], track[tick + 1]);
        return came != at && at != goes && Dot(came, at, at, goes) <= 0;
    }

    // The dot product of the moves from `a` to `b` and from `c` to `d`, in milli-tiles squared.
    private static long Dot(Position a, Position b, Position c, Position d) =>
        (((long)b.X - a.X) * ((long)d.X - c.X)) + (((long)b.Y - a.Y) * ((long)d.Y - c.Y));

    // Whether the stand from `tick` is one a unit walks through: no longer than Passed, its set-off in the track, and
    // the walk after it going on the same way as the one before, less than a right angle apart. A walk that turns back
    // or aside stops there, so the drawn point never swings round within a frame.
    private static bool Passes(ReadOnlySpan<Position> track, int tick)
    {
        var setOff = NextMove(track, tick);
        if (tick < 1 || setOff - tick > Passed)
            return false;
        var on = (int)setOff;
        return Dot(track[tick - 1], track[tick], track[on], track[on + 1]) > 0;
    }
}

/// <summary>
/// A unit's track as <c>UnitsView</c> keeps it (#171): a ring of its positions at the last <see cref="Length"/> ticks,
/// the one at tick t in place <c>t mod Length</c>, written as ticks run from the sim's channel, which holds only the
/// last two; only once the unit is placed, a unit at <see cref="Position.Nowhere"/> having no place on the map.
/// </summary>
internal static class DrawnTrack
{
    /// <summary>The ticks a track holds: the drawn moment lags the last tick by at most the ease and one tick.</summary>
    public const int Length = 8;

    /// <summary>
    /// Writes the ticks that ran since <paramref name="held"/>, the last one <paramref name="ring"/> holds, up to
    /// <paramref name="tick"/>: the unit at <paramref name="previous"/> the tick before and at
    /// <paramref name="current"/> then. Ticks a frame skipped go straight from the last held to the tick before, at an
    /// even pace, so the unit keeps the lag it eases out with: below some 10 frames a second, a chord across the ticks
    /// the sim walked. A unit just placed, or one whose track missed ticks (its position lost a while,
    /// <paramref name="recorded"/> not <paramref name="held"/>), starts its track anew at rest where it was the tick
    /// before; one a hitch longer than the track left behind starts it anew there too, walking on at the pace it had.
    /// A unit not placed is left as it is, and false returned.
    /// </summary>
    public static bool Record(
        Span<Position> ring,
        ref DrawnUnit unit,
        ref long recorded,
        long held,
        long tick,
        Position previous,
        Position current
    )
    {
        if (current == Position.Nowhere)
            return false;
        if (previous == Position.Nowhere)
            previous = current; // placed in its last tick: it stands there from the start
        if (recorded != held || unit.Time < tick - Length + 1)
        {
            // Drawn on from the tick before: a walker after a hitch at the pace it had, its ease out given up, a unit
            // whose position was lost from rest.
            var walking = recorded == held && unit.Stop == double.PositiveInfinity;
            ring.Fill(previous);
            unit = DrawnUnit.Standing(tick - 1, unit.Heading) with { Pace = walking ? unit.Pace : 0 };
        }
        else
        {
            var from = ring[(int)(held % Length)];
            var span = tick - 1 - held;
            for (var skipped = Math.Max(held + 1, tick - Length + 1); skipped < tick - 1; skipped++)
            {
                var part = skipped - held;
                ring[(int)(skipped % Length)] = new Position(
                    (int)(from.X + ((((long)previous.X - from.X) * part) / span)),
                    (int)(from.Y + ((((long)previous.Y - from.Y) * part) / span))
                );
            }
        }
        ring[(int)((tick - 1) % Length)] = previous;
        ring[(int)(tick % Length)] = current;
        recorded = tick;
        return true;
    }

    /// <summary>
    /// <paramref name="ring"/>'s positions in order, the oldest first, into <paramref name="track"/>: its last at
    /// <paramref name="tick"/>, its first at <c>tick − Length + 1</c>.
    /// </summary>
    public static void Order(ReadOnlySpan<Position> ring, long tick, Span<Position> track)
    {
        var first = tick - Length + 1;
        for (var at = 0; at < Length; at++)
            track[at] = ring[(int)((first + at) % Length)];
    }
}
