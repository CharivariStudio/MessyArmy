using Loum.Core;
using Loum.Presentation;
using Messy.Game;
#if LOUM_NAMES
using Loum;
using Messy.Tests.Game;
#endif

namespace Messy.Tests.Presenter;

/// <summary>
/// A unit's route for the presenter's debug view (#111): the dev-only <c>RouteOf</c> query (decision 517, #381), the
/// waypoints the walk will ask, asked now, the same as those it then walks, changing nothing in the sim; and none of it
/// in a release build.
/// </summary>
public sealed class RouteTests
{
    [Fact]
    public void The_route_query_is_in_dev_builds_only()
    {
        var query = typeof(SimSession).Assembly.GetType("Loum.Presentation.RouteOf");
        var source = typeof(Sim).Assembly.GetType("Loum.Core.IRouteSource");
        var walking = typeof(MessyMap).Assembly.GetType("Messy.Game.Systems.MovementSystem", throwOnError: true)!; // !: thrown if not
        Assert.Null(typeof(SimSession).GetMethod("Route")); // the session's special call it was
#if LOUM_NAMES
        Assert.NotNull(query);
        Assert.NotNull(source);
        Assert.Contains(walking.GetInterfaces(), static type => type.Name == "IRouteSource");
#else
        Assert.Null(query);
        Assert.Null(source);
        Assert.DoesNotContain(walking.GetInterfaces(), static type => type.Name == "IRouteSource");
#endif
    }

#if LOUM_NAMES
    // A session on a sim on `map`, its first unit's id, and what a watcher reads of the walkers.
    private static (SimSession Session, Sim Sim, MovementTests.Look Look) New(MessyMap map)
    {
        var sim = MovementTests.New(map: map);
        var look = MovementTests.Look.On(sim);
        return (new SimSession(sim), sim, look);
    }

    // Unit 1 sent 10 tiles south, through the zigzag's walls, and the tick run that gives it the order.
    private static (SimId Unit, Position Goal) SendSouth(SimSession session, MovementTests.Look look)
    {
        var (unit, start, _) = look.Units()[0];
        var goal = start with { Y = start.Y + 10_000 };
        session.Send(new MoveUnit(unit, goal));
        session.Step(1);
        return (unit, goal);
    }

    // Steps until the unit stands on `goal`, calling `each` after every tick; the waypoints it walked to, in order.
    private static List<Position> Walk(SimSession session, MovementTests.Look look, Position goal, Action<int> each)
    {
        var walked = new List<Position> { look.Units()[0].Walk.Next };
        for (var tick = 0; look.Units()[0].At != goal && tick < 5_000; tick++)
        {
            session.Step(1);
            var next = look.Units()[0].Walk.Next;
            if (next != walked[^1])
                walked.Add(next);
            each(walked.Count - 1);
        }
        Assert.Equal(goal, look.Units()[0].At);
        return walked;
    }

    [Fact]
    public void A_unit_s_route_is_the_waypoints_it_then_walks_through_several_turns()
    {
        var (session, _, look) = New(MovementTests.Zigzag());
        using var _ = session;
        var (unit, goal) = SendSouth(session, look);

        var route = Asked.Route(session, unit);

        Assert.Equal(Walk(session, look, goal, static _ => { }), route);
        Assert.True(route.Count >= 4, $"{route.Count} waypoints"); // it turned at least once for each wall
        Assert.Equal(goal, route[^1]);
    }

    [Fact]
    public void A_unit_waiting_for_its_first_waypoint_shows_where_it_waits_then_the_way_it_will_be_given()
    {
        // Between the order and its answer (decision 415): the point it stands on, then the way from there.
        var (session, _, look) = New(MovementTests.Grid(64));
        using var _ = session;
        var unit = look.Units()[0].Id;
        var origin = look.Units()[0].At;
        var goal = new Position(origin.X + 10_000, origin.Y + 3_000);
        session.Send(new MoveUnit(unit, goal));
        session.Step(1);

        var route = Asked.Route(session, unit);

        Assert.Equal(origin, look.Units()[0].At);
        Assert.Equal([origin, goal], route); // pulled to the one line (decision 420's note)
    }

    [Fact]
    public void A_route_asked_on_the_way_is_what_is_left_of_the_first()
    {
        var (session, _, look) = New(MovementTests.Zigzag());
        using var _ = session;
        var (unit, goal) = SendSouth(session, look);
        var route = Asked.Route(session, unit);
        var asked = 0;

        Walk(
            session,
            look,
            goal,
            next =>
            {
                var now = Asked.Route(session, unit);
                if (look.Units()[0].At == goal)
                    return; // arrived: it stands, with no route
                Assert.Equal(route[next..], now); // from the waypoint it walks to, to the goal
                asked++;
            }
        );

        Assert.True(asked > 10, $"asked {asked} times on the way");
    }

    [Fact]
    public void Asking_a_route_changes_nothing_in_the_sim()
    {
        var map = MovementTests.Zigzag();
        var (asked, askedSim, askedLook) = New(map);
        using var _ = asked;
        var (twin, twinSim, twinLook) = New(map);
        using var __ = twin;
        var (unit, _) = SendSouth(asked, askedLook);
        SendSouth(twin, twinLook);
        var before = askedSim.Checksum();

        for (var i = 0; i < 3; i++)
            Assert.NotEmpty(Asked.Route(asked, unit));

        Assert.Equal(before, askedSim.Checksum());
        asked.Step(20);
        twin.Step(20);
        Assert.Equal(twinSim.Checksum(), askedSim.Checksum());
        Assert.Equal(twinLook.Units(), askedLook.Units());
    }

    [Fact]
    public void A_unit_standing_still_has_no_route()
    {
        var (session, _, look) = New(MovementTests.Grid(64));
        using var _ = session;

        Assert.Empty(Asked.Route(session, look.Units()[0].Id));
    }

    [Fact]
    public void A_unit_the_walk_doesn_t_know_has_no_route()
    {
        var (session, _, _) = New(MovementTests.Grid(64));
        using var _ = session;

        Assert.Empty(Asked.Route(session, default));
    }

    [Fact]
    public void A_route_asked_with_answers_delayed_comes_by_the_next_step()
    {
        // Decision 517's dev delay, as a sim on a worker thread answers: waiting first, then the same route.
        var (session, _, look) = New(MovementTests.Zigzag());
        using var _ = session;
        var (unit, _) = SendSouth(session, look);
        var now = Asked.Route(session, unit);
        session.DelayAnswers = true;

        var asked = session.RouteOf(unit);

        Assert.True(asked.Waiting);
        Assert.False(asked.TryGet(out var none) || !none.IsEmpty);
        session.Step(0);
        Assert.Equal(now, Asked.Items(asked).AsValueEnumerable().Select(static p => new Position(p.X, p.Y)).ToArray());
    }

    [Fact]
    public void A_disposed_session_refuses_a_route()
    {
        var (session, _, look) = New(MovementTests.Grid(64));
        var unit = look.Units()[0].Id;
        session.Dispose();

        var refused = Assert.Throws<ObjectDisposedException>(() => session.RouteOf(unit));

        Assert.Equal(typeof(SimSession).FullName, refused.ObjectName); // the session's own check, not its sim's
    }
#endif
}
