using Loum.Core;
using Loum.Presentation;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Game;

namespace Messy.Tests.Presenter;

/// <summary>
/// Messy through a presenter's session (#104): the position channel at the tick before and at the last, its change
/// list after one step and after several, a <see cref="MoveUnit"/> sent through the envelope running on the next tick,
/// and nothing allocated per tick, as the Godot presenter reads them.
/// </summary>
[Collection(MovementAllocations.Name)]
public sealed class SessionTests
{
    private static (SimSession Session, Channel<Position> Positions, MessyMap Map) New()
    {
        var game = MessyGame.New(BakedContent.Data, 1, Factions.Goblin, Factions.Orc);
        CommandLogKit.Reserve(game.Sim, 1_000); // decision 414: the log grows by doubling, all logging allocates
        var session = new SimSession(game.Sim);
        return (session, session.Snapshot.Component<Position>(), game.Map);
    }

    // The centre of a tile at least 4 tiles from `from` each way, that a route leads to from there: by the terrains'
    // costs under walk, a small body's and a large one's alike (decision 474), the data's units each having one.
    internal static Position Away(MessyMap map, Position from)
    {
        var reference = new PathReference(
            map.Size,
            map.Size,
            map.Costs(map.Terrains.Kind(MessyTerrains.Walk, "small"))
        );
        for (var y = 0; y < map.Size; y++)
        {
            for (var x = 0; x < map.Size; x++)
            {
                var far =
                    Math.Abs(x - (from.X / MessyMap.TileSize)) >= 4 && Math.Abs(y - (from.Y / MessyMap.TileSize)) >= 4;
                if (far && reference.Cost(MovementTests.TileOf(map, from), (y * map.Size) + x) > 0)
                    return MessyMap.Centre(x, y);
            }
        }
        throw new InvalidOperationException("No tile far enough has a route.");
    }

    [Fact]
    public void The_start_s_units_have_their_positions_at_once_and_still_none_has_moved()
    {
        var (session, positions, _) = New();
        using var _ = session;

        Assert.Equal(6, session.Snapshot.Count);
        Assert.Equal(6, positions.Changed.Length); // the channel's first copy: each unit new
        Assert.Equal(positions.Current(3), positions.Previous(3));

        session.Step(5);

        Assert.Equal(0, positions.Changed.Length); // nobody sent anywhere: nobody moves
    }

    [Fact]
    public void A_move_sent_through_the_session_runs_on_the_next_tick_and_the_unit_walks_to_the_point()
    {
        var (session, positions, map) = New();
        using var _ = session;
        var from = positions.Current(0);
        var to = Away(map, from);

        session.Send(new MoveUnit(session.Snapshot.IdOf(0), to));

        Assert.Equal(from, positions.Current(0)); // nothing runs before the next tick
        session.Step(MovementTests.Delay);
        Assert.Equal(from, positions.Current(0)); // the order ran, and its first waypoint is still to come (decision 415)
        session.Step(1);
        Assert.Equal(from, positions.Previous(0));
        Assert.NotEqual(from, positions.Current(0)); // its waypoint came first in the tick, then the walk
        Assert.Equal([0], positions.Changed.ToArray()); // only it moved
        var walked = 1;
        while (positions.Current(0) != to && walked < 1_000)
        {
            session.Step(1);
            walked++;
        }
        Assert.Equal(to, positions.Current(0));
    }

    [Fact]
    public void A_move_sent_with_an_input_delay_runs_that_many_ticks_later()
    {
        // Decision 517, #384: the move above, run on tick 4 rather than 1, its first waypoint `Delay` ticks on.
        var game = MessyGame.New(BakedContent.Data, 1, Factions.Goblin, Factions.Orc);
        using var session = new SimSession(game.Sim, inputDelay: 3);
        var positions = session.Snapshot.Component<Position>();
        var from = positions.Current(0);

        session.Send(new MoveUnit(session.Snapshot.IdOf(0), Away(game.Map, from)));

        Assert.Equal(3, session.InputDelay);
        session.Step(MovementTests.Delay + 3);
        Assert.Equal(from, positions.Current(0));
        session.Step(1);
        Assert.NotEqual(from, positions.Current(0));
    }

    [Fact]
    public void A_session_s_input_delay_is_never_negative()
    {
        var game = MessyGame.New(BakedContent.Data, 1, Factions.Goblin, Factions.Orc);

        Assert.Throws<ArgumentOutOfRangeException>(() => new SimSession(game.Sim, inputDelay: -1));
        Assert.Throws<ObjectDisposedException>(() => game.Sim.Tick); // the session owned it, and freed it
    }

    [Fact]
    public void A_move_no_route_answers_is_rejected_in_its_own_tick_s_snapshot_by_its_number_typed()
    {
        // An island of grass walled in by water, east of the centre (MovementTests' own): no route leads there.
        var map = MovementTests.Map(
            64,
            static (x, y) =>
                x is >= 44 and <= 50 && y is >= 28 and <= 34 && (x is 44 or 50 || y is 28 or 34) ? "water" : "grass"
        );
        using var session = new SimSession(MovementTests.New(map: map));
        var positions = session.Snapshot.Component<Position>();
        var unit = session.Snapshot.IdOf(0);
        var west = positions.Current(0) with { X = positions.Current(0).X - 6_000 };
        session.Send(new MoveUnit(unit, west));
        session.Step(1);

        // Sent while it walks: refused on the order's tick all the same.
        var order = session.Send(new MoveUnit(unit, new Position(47_300, 31_800)));
        var refused = new List<(int Frame, long Sequence, MoveRefusal Why, string Name)>();
        for (var frame = 1; frame <= 60; frame++)
        {
            session.Step(1);
            foreach (var rejection in session.Snapshot.Rejections)
            {
                _ = rejection.Is(out MoveRefusal why);
                refused.Add((frame, rejection.Sequence, why, rejection.Name));
            }
        }

        var (at, sequence, reason, name) = Assert.Single(refused);
        Assert.Equal((order, MoveRefusal.Unreachable, "Unreachable"), (sequence, reason, name));
        Assert.Equal(1, at); // whether a route leads there is known at once: never a later frame
    }

    [Fact]
    public void Several_steps_give_the_tick_before_the_last_and_the_moves_of_them_all()
    {
        // A first unit sent across the map walks every tick once its first waypoint has come, `Delay` ticks after
        // the order ran (decision 415); a second sent a tenth of a tile arrives in the first tick it walks.
        var (session, positions, map) = New();
        using var _ = session;
        Send(session, positions, map);
        session.Step(MovementTests.Delay + 2);
        var second = (positions.Current(0), positions.Current(1));
        session.Step(1);
        Assert.Equal([0], positions.Changed.ToArray()); // one tick alone: only the far one moved in it
        var third = (positions.Current(0), positions.Current(1));
        var (other, otherPositions, _) = New();
        using var __ = other;
        Send(other, otherPositions, map);

        other.Step(MovementTests.Delay + 3);

        Assert.Equal(second, (otherPositions.Previous(0), otherPositions.Previous(1)));
        Assert.Equal(third, (otherPositions.Current(0), otherPositions.Current(1)));
        Assert.Equal([0, 1], Sorted(otherPositions.Changed)); // the near one moved in the tick its waypoint came
    }

    private static void Send(SimSession session, Channel<Position> positions, MessyMap map)
    {
        session.Send(new MoveUnit(session.Snapshot.IdOf(0), Away(map, positions.Current(0))));
        var near = positions.Current(1);
        session.Send(new MoveUnit(session.Snapshot.IdOf(1), near with { X = near.X + 100 })); // its own tile
    }

    private static int[] Sorted(ReadOnlySpan<int> slots)
    {
        var sorted = slots.ToArray();
        Array.Sort(sorted);
        return sorted;
    }

    [Fact]
    public void A_command_no_system_handles_is_refused()
    {
        var (session, _, _) = New();
        using var _ = session;

        Assert.Throws<InvalidOperationException>(() => session.Send(42L));
    }

    [Fact]
    public void A_disposed_session_refuses_a_command()
    {
        var (session, _, _) = New();
        session.Dispose();

        Assert.Throws<ObjectDisposedException>(() => session.Send(new MoveUnit(default(SimId), MessyMap.Centre(0, 0))));
    }

    [Fact]
    public void A_session_s_player_is_never_negative()
    {
        var game = MessyGame.New(BakedContent.Data, 1, Factions.Goblin, Factions.Orc);

        Assert.Throws<ArgumentOutOfRangeException>(() => new SimSession(game.Sim, player: -1));
        Assert.Throws<ObjectDisposedException>(() => game.Sim.Tick); // the session owned it, and freed it
    }

    [Fact]
    public void A_component_asked_twice_is_one_channel()
    {
        var (session, positions, _) = New();
        using var _ = session;

        Assert.Same(positions, session.Snapshot.Component<Position>());
    }

    [Fact]
    public void A_presenter_frame_with_walkers_and_a_move_allocates_nothing()
    {
        var (session, positions, map) = New();
        using var _ = session;
        var to = Away(map, positions.Current(0));
        var back = positions.Current(0);
        session.Send(new MoveUnit(session.Snapshot.IdOf(0), to)); // the queue grown once
        session.Step(1);
        var turn = 0;

        var stepped = Allocated.By(() => session.Step(1), times: 50);
        var ordered = Allocated.By(
            () =>
            {
                session.Send(new MoveUnit(session.Snapshot.IdOf(0), ++turn % 2 == 0 ? to : back));
                session.Step(2);
            },
            times: 50
        );

        Assert.Equal((0L, 0L, 0L), stepped);
        Assert.Equal((0L, 0L, 0L), ordered);
    }
}
