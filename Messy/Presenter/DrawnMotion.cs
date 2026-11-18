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

    /// <summary>A unit standing at <paramref name="time"/>, heading <paramref name="heading"/>.</summary>
    public static DrawnUnit Standing(double time, double heading) =>
        new()
        {
            Time = time,
            Catch = 1,
            Stop = double.PositiveInfinity,
            Rise = 1,
            Heading = heading,
        };
}

/// <summary>
/// The pure part of drawing a unit between ticks (#171), on its track, its position at each of the last few ticks:
/// the drawn point stays on the sim's line, linear between two ticks, at a moment of the sim that eases off the sim's
/// pace as it sets off and eases back to rest as it stops, never ahead of the sim and never more than the ease behind.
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
    /// <paramref name="now"/>, on the sim's position. An ease of 0 draws it at <paramref name="now"/>, linear as the
    /// sim.
    /// </summary>
    public static void Advance(ref DrawnUnit unit, ReadOnlySpan<Position> track, double now, double frame, double ease)
    {
        if (ease <= 0)
        {
            unit = DrawnUnit.Standing(now, unit.Heading);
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
    /// The point of <paramref name="track"/> at <paramref name="time"/>, in fractional tiles: linear between the two
    /// ticks round it, in the sim's space, as the sim's interpolation draws it.
    /// </summary>
    public static (double X, double Y) At(ReadOnlySpan<Position> track, double time)
    {
        var last = track.Length - 1;
        var tick = (int)Math.Clamp(Math.Floor(time), 0, last);
        if (tick == last)
            return (Space.Tiles(track[last].X), Space.Tiles(track[last].Y));
        var alpha = (float)(time - tick);
        var (from, to) = (track[tick], track[tick + 1]);
        return (Space.Tiles(from.X, to.X, alpha), Space.Tiles(from.Y, to.Y, alpha));
    }

    /// <summary>
    /// The heading on screen of the step of <paramref name="track"/> at <paramref name="time"/>, in radians clockwise
    /// from east, as <see cref="Isometric.Facing"/> turns a move; none for a unit standing then.
    /// </summary>
    public static double? Travel(ReadOnlySpan<Position> track, double time)
    {
        if (!Moving(track, time))
            return null;
        var tick = (int)Math.Floor(time);
        var (x, y) = ((long)track[tick + 1].X - track[tick].X, (long)track[tick + 1].Y - track[tick].Y);
        return Math.Atan2(x + y, 2.0 * (x - y)); // the move's direction on screen, (2(x − y), x + y)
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
