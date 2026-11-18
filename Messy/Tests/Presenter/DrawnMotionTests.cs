using Loum.Presentation;
using Messy.Game;
using Messy.Presenter;

namespace Messy.Tests.Presenter;

/// <summary>
/// How the Godot presenter draws a unit between ticks (#171, <see cref="DrawnMotion"/> and <see cref="DrawnTrack"/>):
/// on the sim's line, eased in as it sets off and out as it stops, never more than the ease behind the sim, on the
/// sim's own position once it stands; its heading turning toward the way it walks at a bounded rate.
/// </summary>
public sealed class DrawnMotionTests
{
    private const double Ease = 2; // ticks, the view's default
    private const double Smooth = 0.01; // ticks a frame: a hundred frames a tick
    private const double Coarse = 1.0 / 3; // ticks a frame: 60 frames a second at the sim's 20 ticks

    // A track along x, 100 milli-tiles a tick: 3 ticks standing at x = 1000, then each leg in turn, walking (a
    // positive count of ticks) or standing (a negative one), then 12 ticks standing.
    private static Position[] Legs(params ReadOnlySpan<int> legs)
    {
        var track = new List<Position> { new(1000, 1000), new(1000, 1000), new(1000, 1000) };
        var x = 1000;
        foreach (var leg in legs)
        {
            for (var tick = 0; tick < Math.Abs(leg); tick++)
            {
                x += leg > 0 ? 100 : 0;
                track.Add(new Position(x, 1000));
            }
        }
        for (var tick = 0; tick < 12; tick++)
            track.Add(new Position(x, 1000));
        return [.. track];
    }

    // The drawn moment at each frame of `frame` ticks (at most a tick), the sim drawn up to `now`, from rest at 0:
    // driven as UnitsView drives it, the track recorded a tick at a time into a ring of DrawnTrack.Length ticks, which
    // is all Advance sees, its times relative to the ring's first tick.
    private static List<(double Now, double Time)> Draw(Position[] track, double ease, double frame = Smooth)
    {
        const int Offset = DrawnTrack.Length; // the ring's tick of the track's tick 0, so it never reads before 0
        var ring = new Position[DrawnTrack.Length];
        ring.AsSpan().Fill(track[0]);
        var ordered = new Position[DrawnTrack.Length];
        var recorded = (long)Offset;
        var unit = DrawnUnit.Standing(Offset, DrawnMotion.South);
        var drawn = new List<(double, double)>();
        for (var step = 0; step <= (track.Length - 2) / frame; step++)
        {
            var now = step * frame;
            var known = Math.Min((int)Math.Floor(now) + 1, track.Length - 1); // the tick after `now` has run
            while (recorded - Offset < known)
            {
                var tick = (int)(recorded - Offset) + 1;
                _ = DrawnTrack.Record(
                    ring,
                    ref unit,
                    ref recorded,
                    recorded,
                    recorded + 1,
                    track[tick - 1],
                    track[tick]
                );
            }
            DrawnTrack.Order(ring, recorded, ordered);
            var first = recorded - DrawnTrack.Length + 1;
            var relative = unit with { Time = unit.Time - first, Stop = unit.Stop - first };
            DrawnMotion.Advance(ref relative, ordered, now + Offset - first, step == 0 ? 0 : frame, ease);
            unit = relative with { Time = relative.Time + first, Stop = relative.Stop + first };
            drawn.Add((now, unit.Time - Offset));
        }
        return drawn;
    }

    // The drawn pace at each frame of `frame` ticks of a walk along x, 1 at the sim's 100 milli-tiles a tick: as far
    // as it's drawn going.
    private static double[] Paces(Position[] track, List<(double Now, double Time)> drawn, double frame = Smooth)
    {
        var paces = new double[drawn.Count - 1];
        for (var at = 1; at < drawn.Count; at++)
        {
            var went = DrawnMotion.At(track, drawn[at].Time).X - DrawnMotion.At(track, drawn[at - 1].Time).X;
            paces[at - 1] = went / 0.1 / frame;
        }
        return paces;
    }

    // The most a frame's pace changes from the frame before's, either way.
    private static double Change(double[] paces)
    {
        var most = 0.0;
        for (var at = 1; at < paces.Length; at++)
            most = Math.Max(most, Math.Abs(paces[at] - paces[at - 1]));
        return most;
    }

    // The least of `paces`.
    private static double Least(ReadOnlySpan<double> paces)
    {
        var least = double.PositiveInfinity;
        foreach (var pace in paces)
            least = Math.Min(least, pace);
        return least;
    }

    // The most a frame of `frame` ticks may change the drawn pace, either way, easing over `ease`: the smoothstep's
    // steepest, 1.5 an ease, the lean's 1 an ease, with room for a stop seen late or after a short leg; at 3 frames a
    // tick, about what a plain stop takes at an ease of 2 (0.26) with a margin: never from full pace to rest.
    private static double Jolt(double frame, double ease) => frame < 0.1 ? 4 * frame / ease : 0.35;

    // Tracks the motion theories run on: a walk of 1, 2 or 10 ticks; a one-tick stand mid-walk, then a walk of 1, 2 or
    // 6 ticks, then a stop; a two-tick stand, then a walk of 1 or 2 ticks, then a stop; several stops in a row.
    private static Position[] Named(string name) =>
        name switch
        {
            "walk 1" => Legs(1),
            "walk 2" => Legs(2),
            "walk 10" => Legs(10),
            "stand, 1" => Legs(10, -1, 1),
            "stand, 2" => Legs(10, -1, 2),
            "stand, 6" => Legs(10, -1, 6),
            "stand 2, 1" => Legs(10, -2, 1),
            "stand 2, 2" => Legs(10, -2, 2),
            "stops" => Legs(5, -3, 4, -2, 6, -1, 3, -4, 1, -1, 2),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such track."),
        };

    public static TheoryData<string, double> Smoothed()
    {
        var data = new TheoryData<string, double>();
        foreach (
            var name in (ReadOnlySpan<string>)
                ["walk 1", "walk 2", "walk 10", "stand, 1", "stand, 2", "stand, 6", "stand 2, 1", "stand 2, 2", "stops"]
        )
        {
            foreach (var ease in (ReadOnlySpan<double>)[1, 2, 3])
                data.Add(name, ease);
        }
        return data;
    }

    public static TheoryData<string, double, double> Framed()
    {
        var data = new TheoryData<string, double, double>();
        foreach (var name in (ReadOnlySpan<string>)["walk 1", "walk 10", "stand, 1", "stand, 6", "stand 2, 1", "stops"])
        {
            foreach (var ease in (ReadOnlySpan<double>)[0.5, 1, 2, 3])
            {
                foreach (var frame in (ReadOnlySpan<double>)[Smooth, Coarse, 0.5])
                    data.Add(name, ease, frame);
            }
        }
        return data;
    }

    public static TheoryData<string, double> Coarsely()
    {
        var data = new TheoryData<string, double>();
        foreach (
            var name in (ReadOnlySpan<string>)
                ["walk 1", "walk 10", "stand, 1", "stand, 2", "stand, 6", "stand 2, 1", "stand 2, 2", "stops"]
        )
        {
            foreach (var ease in (ReadOnlySpan<double>)[2, 3])
                data.Add(name, ease);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Smoothed))]
    public void Easing_starts_and_ends_at_rest(string name, double ease)
    {
        var track = Named(name);
        var paces = Paces(track, Draw(track, ease));
        var moving = Array.FindIndex(paces, static pace => pace > 1e-12);
        var stopped = Array.FindLastIndex(paces, static pace => pace > 1e-12);
        Assert.InRange(paces[moving], 0, 0.01);
        Assert.InRange(paces[stopped], 0, 0.01);
    }

    // A stop, a one-tick stand mid-walk (an order's wait for its way on, say) and the stop after it, several stops in
    // a row: the drawn pace never jumps, up or down.
    [Theory]
    [MemberData(nameof(Smoothed))]
    public void The_drawn_pace_never_jumps(string name, double ease)
    {
        var track = Named(name);
        Assert.InRange(Change(Paces(track, Draw(track, ease))), 0, Jolt(Smooth, ease));
    }

    [Theory]
    [MemberData(nameof(Coarsely))]
    public void The_drawn_pace_never_jumps_at_60_frames_a_second(string name, double ease)
    {
        var track = Named(name);
        Assert.InRange(Change(Paces(track, Draw(track, ease, Coarse), Coarse)), 0, Jolt(Coarse, ease));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_long_walk_is_drawn_at_the_sims_pace_half_the_ease_behind(double ease)
    {
        var track = Legs(30);
        var drawn = Draw(track, ease);
        var middle = drawn[(int)(20 / Smooth)]; // set off at 2, eased in and settled well before 20
        Assert.InRange(middle.Now - middle.Time, (ease / 2) - 0.01, (ease / 2) + 0.01);
        Assert.InRange(Paces(track, drawn)[(int)(20 / Smooth)], 0.99, 1.01);
    }

    [Theory]
    [MemberData(nameof(Framed))]
    public void The_drawn_point_never_lags_by_more_than_the_ease_nor_leads(string name, double ease, double frame)
    {
        foreach (var (now, time) in Draw(Named(name), ease, frame))
            Assert.InRange(now - time, -1e-9, ease + 1e-9); // the ring's relative times round a little
    }

    [Theory]
    [MemberData(nameof(Framed))]
    public void The_drawn_point_is_the_sims_once_standing(string name, double ease, double frame)
    {
        var track = Named(name);
        var stood = track.Length - 13; // the last walk's last tick, Legs standing 12 more
        var rest = (Space.Tiles(track[^1].X), Space.Tiles(track[^1].Y));
        var checkedFrames = 0;
        foreach (var (now, time) in Draw(track, ease, frame))
        {
            if (now < stood + ease)
                continue; // the sim stands, and its ease out is over
            Assert.InRange(now - time, -1e-9, 1e-9);
            Assert.Equal(rest, DrawnMotion.At(track, time));
            checkedFrames++;
        }
        Assert.True(checkedFrames > 0);
    }

    // Unit tracks along `before`, then `after`, each a unit move of the eight (x and y each −1, 0 or 1), 100
    // milli-tiles a tick each way: 3 ticks standing, 6 walking `before`, one standing, 6 walking `after`, 12 standing.
    private static Position[] Turning((int X, int Y) before, (int X, int Y) after)
    {
        var track = new List<Position> { new(5000, 5000), new(5000, 5000), new(5000, 5000) };
        var (x, y) = (5000, 5000);
        foreach (
            var (way, ticks) in (ReadOnlySpan<((int X, int Y), int)>)
                [(before, 6), ((0, 0), 1), (after, 6), ((0, 0), 12)]
        )
        {
            for (var tick = 0; tick < ticks; tick++)
            {
                (x, y) = (x + (100 * way.X), y + (100 * way.Y));
                track.Add(new Position(x, y));
            }
        }
        return [.. track];
    }

    // The drawn velocity at each frame of `frame` ticks, in tiles a tick.
    private static (double X, double Y)[] Velocities(
        Position[] track,
        List<(double Now, double Time)> drawn,
        double frame
    )
    {
        var velocities = new (double X, double Y)[drawn.Count - 1];
        for (var at = 1; at < drawn.Count; at++)
        {
            var (x, y) = DrawnMotion.At(track, drawn[at].Time);
            var (fromX, fromY) = DrawnMotion.At(track, drawn[at - 1].Time);
            velocities[at - 1] = ((x - fromX) / frame, (y - fromY) / frame);
        }
        return velocities;
    }

    private static double Speed((double X, double Y) velocity) =>
        Math.Sqrt((velocity.X * velocity.X) + (velocity.Y * velocity.Y));

    public static TheoryData<int, int, string, double> Turns()
    {
        var data = new TheoryData<int, int, string, double>();
        for (var x = -1; x <= 1; x++)
        {
            for (var y = -1; y <= 1; y++)
            {
                if (x == 0 && y == 0)
                    continue;
                foreach (var turn in (ReadOnlySpan<string>)["back", "aside"])
                {
                    foreach (var frame in (ReadOnlySpan<double>)[Smooth, 0.05])
                        data.Add(x, y, turn, frame);
                }
            }
        }
        return data;
    }

    // A one-tick stand where the walk turns back (a right click behind a walking unit, say) or a right angle aside: a
    // full eased stop, the drawn velocity never swinging round from one frame to the next at any pace.
    [Theory]
    [MemberData(nameof(Turns))]
    public void A_walk_that_turns_back_or_aside_at_a_one_tick_stand_stops_there(int x, int y, string turn, double frame)
    {
        var after = turn == "back" ? (-x, -y) : (-y, x);
        var track = Turning((x, y), after);
        var velocities = Velocities(track, Draw(track, Ease, frame), frame);
        for (var at = 1; at < velocities.Length; at++)
        {
            var (from, to) = (velocities[at - 1], velocities[at]);
            if ((from.X * to.X) + (from.Y * to.Y) < 0)
                Assert.InRange(Math.Min(Speed(from), Speed(to)), 0, 0.01); // swung round at all only all but at rest
        }
        var set = Array.FindIndex(velocities, static velocity => Speed(velocity) > 0.05);
        var last = Array.FindLastIndex(velocities, static velocity => Speed(velocity) > 0.05);
        var slowest = double.PositiveInfinity;
        for (var at = set; at <= last; at++)
            slowest = Math.Min(slowest, Speed(velocities[at]));
        Assert.InRange(slowest, 0, 1e-3); // came to rest between the two walks
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(0, -1)]
    [InlineData(-1, 1)]
    public void A_walk_that_bends_less_than_a_right_angle_at_a_one_tick_stand_walks_through(int x, int y)
    {
        var track = Turning((x, y), (Math.Sign(x - y), Math.Sign(x + y))); // turned 45° clockwise
        var velocities = Velocities(track, Draw(track, Ease), Smooth);
        var set = Array.FindIndex(velocities, static velocity => Speed(velocity) > 0.05);
        var last = Array.FindLastIndex(velocities, static velocity => Speed(velocity) > 0.05);
        for (var at = set; at <= last; at++)
            Assert.True(Speed(velocities[at]) > 0.05, $"slowed to {Speed(velocities[at])} at frame {at}");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_stand_of_two_ticks_is_a_stop_drawn_at_rest(double ease)
    {
        var track = Legs(6, -2, 6);
        var paces = Paces(track, Draw(track, ease));
        var (from, to) = ((int)(8 / Smooth), (int)((10 + ease + 1) / Smooth)); // the stand at 8, eased onto by 8 + ease
        Assert.InRange(Least(paces.AsSpan(from, to - from)), 0, 1e-4); // the drawn point's float alpha, a little
    }

    // At an ease of a tick or less, the stand is over before its set-off is seen: the unit all but stops.
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void A_one_tick_stand_is_walked_through_without_coming_to_rest(double ease)
    {
        var track = Legs(6, -1, 6);
        var paces = Paces(track, Draw(track, ease));
        var set = Array.FindIndex(paces, static pace => pace > 0.5);
        var last = Array.FindLastIndex(paces, static pace => pace > 0.5);
        for (var frame = set; frame <= last; frame++)
            Assert.True(paces[frame] > 0.5, $"slowed to {paces[frame]} at frame {frame}");
    }

    [Fact]
    public void The_drawn_point_stays_on_the_sims_line()
    {
        var track = new Position[] { new(0, 0), new(0, 0), new(300, 0), new(300, 400), new(300, 400), new(300, 400) };
        foreach (var (_, time) in Draw(track, Ease))
        {
            var (x, y) = DrawnMotion.At(track, time);
            Assert.True(y == 0 || Math.Abs(x - 0.3) < 1e-12, $"({x}, {y}) is off the line at {time}");
        }
    }

    [Fact]
    public void No_ease_draws_the_sims_interpolation()
    {
        foreach (var (now, time) in Draw(Legs(10), 0))
            Assert.Equal(now, time, 9);
    }

    [Fact]
    public void A_frame_after_a_lag_beyond_the_ease_brings_the_point_back_within_it()
    {
        var track = Legs(10);
        var unit = DrawnUnit.Standing(3, 0) with { Pace = 1 };
        DrawnMotion.Advance(ref unit, track, 9.5, 0.01, Ease);
        Assert.Equal(9.5 - Ease, unit.Time, 9);
    }

    [Fact]
    public void Unsmoothstep_inverts_the_smoothstep()
    {
        foreach (var pace in (ReadOnlySpan<double>)[0, 0.1, 0.5, 0.9, 1])
            Assert.Equal(pace, DrawnMotion.Unsmoothstep(DrawnMotion.Smoothstep(pace)), 12);
        Assert.Equal((0.0, 1.0), (DrawnMotion.Unsmoothstep(-1), DrawnMotion.Unsmoothstep(2)));
    }

    [Fact]
    public void Covered_is_the_smoothsteps_integral()
    {
        Assert.Equal((0.0, 0.5, 0.5), (DrawnMotion.Covered(-1), DrawnMotion.Covered(1), DrawnMotion.Covered(2)));
        Assert.Equal(0.5 * 0.5 * 0.5 * 0.75, DrawnMotion.Covered(0.5));
    }

    [Fact]
    public void The_smoothstep_rests_at_both_ends()
    {
        Assert.Equal((0.0, 1.0), (DrawnMotion.Smoothstep(-1), DrawnMotion.Smoothstep(2)));
        Assert.Equal(0.5, DrawnMotion.Smoothstep(0.5));
    }

    [Fact]
    public void A_unit_placed_from_nowhere_starts_its_track_where_its_placed()
    {
        var ring = new Position[DrawnTrack.Length];
        var unit = DrawnUnit.Standing(DrawnTrack.Length, DrawnMotion.South);
        var recorded = 0L;
        var placed = new Position(4000, 7000);
        long tick = DrawnTrack.Length;
        Assert.False(
            DrawnTrack.Record(ring, ref unit, ref recorded, tick, tick + 1, Position.Nowhere, Position.Nowhere)
        );
        tick++;
        Assert.True(DrawnTrack.Record(ring, ref unit, ref recorded, tick, tick + 1, Position.Nowhere, placed));
        tick++;
        var track = new Position[DrawnTrack.Length];
        DrawnTrack.Order(ring, tick, track);
        Assert.All(track, position => Assert.Equal(placed, position)); // nothing to glide from
        Assert.Equal(DrawnUnit.Standing(tick - 1, DrawnMotion.South), unit);
    }

    [Fact]
    public void A_hitch_longer_than_the_track_starts_it_anew_walking_on()
    {
        var ring = new Position[DrawnTrack.Length];
        var unit = DrawnUnit.Standing(0, 1);
        var recorded = -1L; // a track not started
        _ = DrawnTrack.Record(ring, ref unit, ref recorded, 0, 10, new Position(1000, 0), new Position(1100, 0));
        unit = unit with { Time = 9.5, Pace = 1 };
        _ = DrawnTrack.Record(ring, ref unit, ref recorded, 10, 30, new Position(2900, 0), new Position(3000, 0));
        Assert.Equal(DrawnUnit.Standing(29, 1) with { Pace = 1 }, unit);
        var track = new Position[DrawnTrack.Length];
        DrawnTrack.Order(ring, 30, track);
        Assert.Equal(new Position(2900, 0), track[0]);
        var relative = unit with { Time = unit.Time - 23 }; // the ring's first tick is 23
        DrawnMotion.Advance(ref relative, track, 6.5, 20, Ease); // the whole hitch's frame
        Assert.InRange(relative.Time, 6.4, 6.5); // walked on from 6 at the pace it had, no further than the sim
        Assert.Equal(1, relative.Pace);
    }

    [Fact]
    public void A_hitch_longer_than_the_track_starts_a_stopping_unit_anew_at_rest()
    {
        var ring = new Position[DrawnTrack.Length];
        var unit = DrawnUnit.Standing(0, 1);
        var recorded = -1L; // a track not started
        _ = DrawnTrack.Record(ring, ref unit, ref recorded, 0, 10, new Position(1000, 0), new Position(1100, 0));
        unit = unit with { Time = 9.5, Stop = 9.8, Pace = 0.7, Amplitude = 1, Duration = 1 }; // easing out
        _ = DrawnTrack.Record(ring, ref unit, ref recorded, 10, 30, new Position(2900, 0), new Position(3000, 0));
        Assert.Equal(DrawnUnit.Standing(29, 1), unit); // its Pace was its ease out's, not a walk's
    }

    [Fact]
    public void A_hitch_bridges_the_ticks_it_skipped_and_keeps_the_lag()
    {
        var ring = new Position[DrawnTrack.Length];
        var unit = DrawnUnit.Standing(0, 0);
        var recorded = -1L; // a track not started
        _ = DrawnTrack.Record(ring, ref unit, ref recorded, 0, 10, new Position(1000, 0), new Position(1100, 0));
        unit = unit with { Time = 8.5, Pace = 1 }; // walking, a tick and a half behind
        _ = DrawnTrack.Record(ring, ref unit, ref recorded, 10, 14, new Position(1400, 0), new Position(1500, 0));
        var track = new Position[DrawnTrack.Length];
        DrawnTrack.Order(ring, 14, track);
        Position[] bridged = [new(1100, 0), new(1200, 0), new(1300, 0), new(1400, 0), new(1500, 0)];
        Assert.Equal(bridged, track[^5..]);
        Assert.Equal(8.5, unit.Time);
    }

    [Fact]
    public void A_unit_whose_track_missed_ticks_starts_it_anew_standing()
    {
        var ring = new Position[DrawnTrack.Length];
        var unit = DrawnUnit.Standing(0, 1) with { Time = 20, Pace = 1 };
        var recorded = 15L; // lost its position after tick 15
        _ = DrawnTrack.Record(ring, ref unit, ref recorded, 20, 21, new Position(5, 5), new Position(6, 5));
        Assert.Equal(DrawnUnit.Standing(20, 1), unit);
        Assert.Equal(21, recorded);
    }

    [Fact]
    public void The_heading_never_turns_faster_than_the_rate_and_settles_on_the_travel()
    {
        var (heading, target, most) = (0.0, 3.0, 0.1);
        for (var frame = 0; frame < 100; frame++)
        {
            var turned = DrawnMotion.Turn(heading, target, most);
            Assert.InRange(Math.Abs(Math.IEEERemainder(turned - heading, Math.Tau)), 0, most + 1e-12);
            heading = turned;
        }
        Assert.Equal(target, heading, 12);
    }

    [Fact]
    public void The_heading_turns_the_shorter_way()
    {
        var turned = DrawnMotion.Turn(3, -3, 0.1); // across π, not back through 0
        Assert.Equal(3.1, turned, 12);
    }

    [Fact]
    public void A_walk_faces_as_the_projection_faces_a_move()
    {
        for (var x = -1; x <= 1; x++)
        {
            for (var y = -1; y <= 1; y++)
            {
                if (x == 0 && y == 0)
                    continue;
                var track = new Position[] { new(5000, 5000), new(5000 + (70 * x), 5000 + (70 * y)) };
                var travel = DrawnMotion.Travel(track, 0.5);
                Assert.NotNull(travel);
                Assert.Equal(Isometric.Facing(x, y), DrawnMotion.Facing(travel.Value));
            }
        }
    }

    [Fact]
    public void A_standing_unit_has_no_travel()
    {
        var track = new Position[] { new(5000, 5000), new(5000, 5000) };
        Assert.Null(DrawnMotion.Travel(track, 0.5));
    }

    [Theory]
    [InlineData(DrawnMotion.South, ScreenDirection.South)]
    [InlineData(-0.1, ScreenDirection.East)]
    [InlineData(-Math.PI / 2, ScreenDirection.North)]
    public void A_heading_faces_its_nearest_direction(double heading, ScreenDirection facing) =>
        Assert.Equal(facing, DrawnMotion.Facing(heading));

    [Fact]
    public void Drawing_a_frame_allocates_nothing()
    {
        var track = Legs(10, -1, 4);
        var ring = new Position[DrawnTrack.Length];
        var ordered = new Position[DrawnTrack.Length];
        var unit = DrawnUnit.Standing(0, 0);
        Frames(ref unit, track, ring, ordered, 10); // warm up
        unit = DrawnUnit.Standing(0, 0);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Frames(ref unit, track, ring, ordered, 1_500);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());

        static void Frames(ref DrawnUnit unit, Position[] track, Position[] ring, Position[] ordered, int frames)
        {
            var recorded = (long)DrawnTrack.Length; // a ring never reads before tick 0
            var other = DrawnUnit.Standing(0, 0);
            for (var frame = 0; frame < frames; frame++)
            {
                var now = frame * 0.01;
                DrawnMotion.Advance(ref unit, track.AsSpan(0, (int)now + 2), now, 0.01, Ease);
                _ = DrawnMotion.At(track, unit.Time);
                if (DrawnMotion.Travel(track, unit.Time) is { } travel)
                    unit.Heading = DrawnMotion.Turn(unit.Heading, travel, 0.1);
                _ = DrawnMotion.Facing(unit.Heading);
                _ = DrawnTrack.Record(ring, ref other, ref recorded, recorded, recorded + 1, track[0], track[1]);
                DrawnTrack.Order(ring, recorded, ordered);
            }
        }
    }
}
