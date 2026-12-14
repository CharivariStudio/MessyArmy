using Loum.Core;
using Loum.Presentation;
using Loum.Tests.Core;
using Loum.Tests.Support;
using Loum.Values;

namespace Loum.Tests.Presentation;

/// <summary>
/// The map through the session (decision 517, amended, #383): a game's map, shown by its system, pushes its fixed facts
/// into the door its session's first snapshot opens, read once into the session's <see cref="MapFacts"/>, then records
/// each change there, which each snapshot holds in order as its moments; its grid and its objects are asked,
/// <see cref="TilesOf"/> and <see cref="PlacedOf"/>, and what an object blocks is worked out from the facts' shapes.
/// Nothing is recorded before a door is opened, nor once it's closed; a frame with no change allocates nothing.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class MapFactsTests
{
    private const int Size = 8;
    private const int Grass = 0,
        Rock = 1;
    private const int Trunk = 0,
        Flag = 1;

    // A trunk 400 milli-tiles a side round its point: a tile's centre covered where it stands on it.
    private static readonly Shapes TrunkShapes = new([
        [
            [(-200, -200), (200, -200), (200, 200), (-200, 200)],
        ],
    ]);

    // A game's map, as a system holds it: it records each edit in the door opened on it, if one is.
    private sealed class ShownMap : IShownMap
    {
        public byte[] Tiles { get; } = new byte[Size * Size];

        public List<MapObject> Placed { get; } = [];

        public bool ReadOnly { get; init; }

        public int Opened { get; private set; }

        private MapDoor? _door;

        public void Open(MapDoor door)
        {
            door.Facts(
                Size,
                Size,
                5,
                ["terrains.grass", "terrains.rock"],
                [("map_objects.trunk", TrunkShapes), ("map_objects.flag", null)],
                [("walk", 0), ("walk with large", 400)],
                0,
                ReadOnly
            );
            _door = door;
            Opened++;
        }

        ReadOnlySpan<byte> IShownMap.Tiles => Tiles;

        int IShownMap.PlacedCount => Placed.Count;

        MapObject IShownMap.Placed(int index) => Placed[index];

        public void Set(int left, int top, int width, int height, int terrain)
        {
            for (var y = top; y < top + height; y++)
                Tiles.AsSpan((y * Size) + left, width).Fill((byte)terrain);
            _door?.Set(left, top, width, height, terrain);
        }

        public void Place(MapObject placed)
        {
            Placed.Add(placed);
            _door?.Place(placed);
        }

        public void Remove(MapObject removed)
        {
            Placed.Remove(removed);
            _door?.Remove(removed);
        }
    }

    // The system that shows the map and edits it in a tick: each tick runs the next edit queued, if any.
    private sealed class Editing : ISystem
    {
        private readonly ShownMap _map;

        public Editing(SystemSetup setup, ShownMap map)
        {
            _map = map;
            setup.ShowMap(map);
        }

        public Queue<Action<ShownMap>> Edits { get; } = [];

        public void Run(in Tick tick)
        {
            if (Edits.TryDequeue(out var edit))
                edit(_map);
        }
    }

    // Another system showing a map.
    private sealed class Showing : ISystem
    {
        public Showing(SystemSetup setup) => setup.ShowMap(new ShownMap());

        public void Run(in Tick tick) { }
    }

    private static (Sim Sim, ShownMap Map, Editing Editing) New(bool readOnly = false)
    {
        var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);
        var map = new ShownMap { ReadOnly = readOnly };
        map.Tiles.AsSpan(0, Size).Fill(Rock); // the first row rock
        map.Placed.Add(new MapObject(new MapPoint(2500, 2500), Trunk));
        map.Placed.Add(new MapObject(new MapPoint(6000, 1000), Flag));
        Editing? editing = null;
        sim.Add(setup => editing = new Editing(setup, map));
        return (sim, map, editing!); // !: Add ran the factory
    }

    // The map's grid and objects, as the session's queries answer them now.
    private static (byte[] Tiles, MapPlacement[] Placed) Asked(SimSession session)
    {
        Assert.True(session.TilesOf().TryGet(out var tiles));
        Assert.True(session.PlacedOf().TryGet(out var placed));
        return (tiles.Items.ToArray(), placed.Items.ToArray());
    }

    // The session's answers against the game's own map: every tile's terrain, and the objects placed in order.
    private static void AssertAnswers(ShownMap map, SimSession session)
    {
        var (tiles, placed) = Asked(session);
        Assert.Equal((Size, Size), (session.Map.Width, session.Map.Height));
        Assert.Equal(map.Tiles, tiles);
        Assert.Equal(
            map.Placed.AsValueEnumerable().Select(static o => new MapPlacement(o.At.X, o.At.Y, o.Kind)).ToArray(),
            placed
        );
    }

    [Fact]
    public void The_session_reads_the_map_s_fixed_facts_once_and_asks_its_grid_and_objects()
    {
        var (sim, map, _) = New();
        using var session = new SimSession(sim);

        var facts = session.Map;
        Assert.Equal((Size, Size, 5), (facts.Width, facts.Height, facts.SubTiles));
        Assert.Equal(["terrains.grass", "terrains.rock"], facts.Terrains);
        Assert.Equal(["map_objects.trunk", "map_objects.flag"], facts.Kinds);
        Assert.Equal(TrunkShapes, facts.Shapes(Trunk));
        Assert.Null(facts.Shapes(Flag));
        Assert.Null(facts.Shapes(2));
        Assert.Equal([new MapRouteKind("walk", 0), new MapRouteKind("walk with large", 400)], facts.RouteKinds);
        Assert.Equal((400, 0, 0), (facts.Radius(1), facts.Radius(0), facts.Radius(2)));
        Assert.Equal(("walk with large", ""), (facts.RouteName(1), facts.RouteName(-1)));
        Assert.Equal(0, facts.Walker);
        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        Assert.Equal(0L, session.Snapshot.Map.Edits);

        AssertAnswers(map, session);
        var (tiles, placed) = Asked(session);
        Assert.Equal((Rock, Grass), (tiles[3], tiles[Size + 3]));
        // An object's footprint is the sim's rule over the facts' shapes; a flag has none.
        Assert.Equal(Footprints.Of(5, TrunkShapes, (2500, 2500)), facts.Footprint(placed[0]));
        Assert.Null(facts.Footprint(placed[1]));
        Assert.Same(facts, session.Map); // read once, never again
    }

    [Fact]
    public void The_facts_can_t_be_changed_through_what_they_give()
    {
        var (sim, _, _) = New();
        using var session = new SimSession(sim);
        var facts = session.Map;

        // Read-only views, not the arrays behind them: a cast back to one finds none to write.
        Assert.False(facts.Terrains is string[]);
        Assert.False(facts.Kinds is string[]);
        Assert.False(facts.RouteKinds is MapRouteKind[]);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)facts.Terrains)[0] = "terrains.lava");
        Assert.Throws<NotSupportedException>(() => ((IList<MapRouteKind>)facts.RouteKinds).Clear());
        Assert.DoesNotContain(
            typeof(MapFacts).GetProperties(),
            static property => property.SetMethod is { IsPublic: true }
        );
    }

    [Fact]
    public void A_later_snapshot_holds_its_frame_s_changes_in_order_and_the_queries_answer_the_map_after_them()
    {
        var (sim, map, editing) = New();
        using var session = new SimSession(sim);
        var moved = new MapObject(new MapPoint(5500, 5500), Trunk);
        editing.Edits.Enqueue(m => m.Set(1, 1, 3, 2, Rock));
        editing.Edits.Enqueue(m =>
        {
            m.Set(2, 1, 1, 1, Grass); // a later edit of the same tile wins
            m.Place(moved);
        });
        editing.Edits.Enqueue(m => m.Remove(m.Placed[0]));

        session.Step(3);

        var changes = session.Snapshot.Map.Changes.ToArray();
        Assert.Equal(
            [
                new MapChange(MapChangeKind.Terrain, 1, 1, 3, 2, Rock),
                new MapChange(MapChangeKind.Terrain, 2, 1, 1, 1, Grass),
                new MapChange(MapChangeKind.Placed, 5500, 5500, 0, 0, Trunk),
                new MapChange(MapChangeKind.Removed, 2500, 2500, 0, 0, Trunk),
            ],
            changes
        );
        Assert.Equal(new MapPlacement(5500, 5500, Trunk), changes[2].Placement);
        Assert.Equal(4L, session.Snapshot.Map.Edits);
        AssertAnswers(map, session);
        var (tiles, _) = Asked(session);
        Assert.Equal((Rock, Grass, Rock), (tiles[Size + 1], tiles[Size + 2], tiles[(2 * Size) + 3]));
    }

    [Fact]
    public void A_frame_with_no_change_or_no_tick_gives_none_and_the_count_counts_every_change()
    {
        var (sim, map, editing) = New();
        using var session = new SimSession(sim);
        editing.Edits.Enqueue(m => m.Set(0, 0, 1, 1, Grass));
        session.Step(1);
        Assert.Equal(1, session.Snapshot.Map.Changes.Length);

        session.Step(1);
        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        session.Step(0);
        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        Assert.Equal(1L, session.Snapshot.Map.Edits);
        AssertAnswers(map, session);

        // Two steps before a view reads: the first's changes are gone, but the count says they happened.
        editing.Edits.Enqueue(m => m.Set(0, 0, 1, 1, Rock));
        session.Step(1);
        session.Step(1);
        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        Assert.Equal(2L, session.Snapshot.Map.Edits);
    }

    [Fact]
    public void Nothing_is_recorded_before_a_door_is_opened_and_a_late_session_asks_the_map_as_it_is()
    {
        var (sim, map, editing) = New();
        editing.Edits.Enqueue(m => m.Set(0, 3, Size, 1, Rock));
        editing.Edits.Enqueue(m => m.Place(new MapObject(new MapPoint(4500, 6500), Trunk)));
        sim.Step();
        sim.Step();
        Assert.Equal(0, map.Opened);

        using var session = new SimSession(sim); // opened late: a spectator, a client after a reconnect

        Assert.Equal(1, map.Opened);
        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        AssertAnswers(map, session);
        Assert.Equal(Rock, Asked(session).Tiles[(3 * Size) + 5]);
    }

    [Fact]
    public void A_closed_door_records_nothing_more()
    {
        var (sim, map, editing) = New();
        var session = new SimSession(sim);
        editing.Edits.Enqueue(m => m.Set(0, 0, 1, 1, Grass));
        session.Step(1);
        session.Dispose();

        // The game's map edited on, its door closed: dropped, unchecked, where an open door would break on them.
        map.Set(4, 4, 1, 1, 7); // no such terrain
        map.Place(new MapObject(new MapPoint(-5, -5), 7)); // off the map, of no kind

        session.Snapshot.Map.Take(); // throws had the door broken: had it been left open
        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
    }

    [Fact]
    public void A_second_session_is_refused_while_the_first_sees_the_map()
    {
        var (sim, map, editing) = New();
        using var session = new SimSession(sim);

        // A second door would take the map's changes from the first, whose views would stop following it unawares.
        var refused = Assert.Throws<InvalidOperationException>(() => new SimSession(sim));
        Assert.Throws<InvalidOperationException>(() => sim.OpenMap(new MapDoor()));

        Assert.Contains("one session", refused.Message, StringComparison.Ordinal);
        editing.Edits.Enqueue(m => m.Set(0, 0, 2, 2, Rock)); // the sim left to the first, which goes on following it
        session.Step(1);
        Assert.Equal(1, session.Snapshot.Map.Changes.Length);
        AssertAnswers(map, session);
    }

    [Fact]
    public void A_change_the_map_can_t_hold_breaks_its_door_not_the_sim()
    {
        var (sim, _, editing) = New();
        using var session = new SimSession(sim);
        editing.Edits.Enqueue(m => m.Set(Size - 1, 0, 2, 1, Rock)); // past the map's edge: a bug of the game's map

        // The tick runs as it would with no presenter; the session says what broke when it takes the changes.
        var refused = Assert.Throws<InvalidOperationException>(() => session.Step(1));

        Assert.Equal(1, sim.Tick);
        Assert.Contains("isn't whole on the map", refused.Message, StringComparison.Ordinal);
    }

    // A game's map whose grid or objects its own facts can't hold: the answer is refused saying what it got wrong, as
    // a change it can't hold breaks the door, rather than a view drawing nothing.
    [Fact]
    public void An_answer_the_map_s_facts_can_t_hold_is_refused()
    {
        var (sim, map, _) = New();
        using var session = new SimSession(sim);

        map.Tiles[5] = 7; // no such terrain, behind the door's back
        var terrain = Assert.Throws<InvalidOperationException>(() => session.TilesOf());
        map.Tiles[5] = Grass;
        map.Placed.Add(new MapObject(new MapPoint(-1, 500), Trunk)); // off the map
        var placed = Assert.Throws<InvalidOperationException>(() => session.PlacedOf());

        Assert.Contains("terrain 7", terrain.Message, StringComparison.Ordinal);
        Assert.Contains("off the map", placed.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Whether_the_map_takes_edits_is_a_fact_kept_for_the_session(bool readOnly)
    {
        var (sim, _, _) = New(readOnly);
        using var session = new SimSession(sim);

        Assert.Equal(readOnly, session.Map.ReadOnly);
        session.Step(1);
        Assert.Equal(readOnly, session.Map.ReadOnly);
    }

    [Fact]
    public void A_sim_showing_no_map_gives_empty_facts_and_empty_answers()
    {
        using var session = new SimSession(new Sim(1, TestSims.Minimal, SimStart.Empty));

        session.Step(2);

        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        Assert.Equal(0L, session.Snapshot.Map.Edits);
        Assert.Equal((0, 0, 0, -1), (session.Map.Width, session.Map.Height, session.Map.SubTiles, session.Map.Walker));
        Assert.False(session.Map.ReadOnly);
        Assert.Empty(session.Map.Terrains);
        Assert.Empty(session.Map.Kinds);
        Assert.Empty(session.Map.RouteKinds);
        Assert.Null(session.Map.Shapes(0));
        var (tiles, placed) = Asked(session);
        Assert.Empty(tiles);
        Assert.Empty(placed);
    }

    [Fact]
    public void A_sim_shows_one_map()
    {
        var (sim, _, _) = New();
        using var _ = sim;

        var refused = Assert.Throws<InvalidOperationException>(() => sim.Add(setup => new Showing(setup)));

        Assert.Contains("one map", refused.Message, StringComparison.Ordinal);
        sim.Step(); // the refused system was never added
    }

    [Fact]
    public void A_system_shows_one_map()
    {
        using var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);

        Assert.Throws<InvalidOperationException>(() =>
            sim.Add(setup =>
            {
                setup.ShowMap(new ShownMap());
                return new Showing(setup);
            })
        );
    }

    [Fact]
    public void A_map_that_pushes_nothing_on_opening_is_refused()
    {
        using var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);
        sim.Add(setup => new Silent(setup));

        var refused = Assert.Throws<InvalidOperationException>(() => new SimSession(sim));

        Assert.Contains("door.Facts", refused.Message, StringComparison.Ordinal);
    }

    // A system whose map opens a door and pushes nothing into it.
    private sealed class Silent : ISystem, IShownMap
    {
        public Silent(SystemSetup setup) => setup.ShowMap(this);

        public void Open(MapDoor door) { }

        public ReadOnlySpan<byte> Tiles => [];

        public int PlacedCount => 0;

        public MapObject Placed(int index) => throw new ArgumentOutOfRangeException(nameof(index));

        public void Run(in Tick tick) { }
    }

    // A door opened on a 4 by 2 map of two terrains and one kind of object.
    private static MapDoor Opened()
    {
        var door = new MapDoor();
        door.Facts(
            4,
            2,
            5,
            ["terrains.grass", "terrains.rock"],
            [("map_objects.trunk", TrunkShapes)],
            [("walk", 0)],
            -1,
            false
        );
        return door;
    }

    [Fact]
    public void A_door_takes_what_the_map_holds()
    {
        var door = Opened();
        var trunk = new MapObject(new MapPoint(500, 500), Trunk);

        door.Set(0, 0, 4, 2, Rock);
        door.Place(trunk);
        door.Remove(trunk);

        Assert.Equal(3, door.Edits.Length);
        Assert.Null(door.Broken);
        Assert.Throws<InvalidOperationException>(() => door.Facts(4, 2, 5, ["terrains.grass"], [], [], -1, false));
    }

    public static TheoryData<string, Action<MapDoor>> Refused =>
        new()
        {
            { "isn't whole on the map", door => door.Set(3, 0, 2, 1, Grass) }, // past the edge
            { "isn't whole on the map", door => door.Set(0, 1, 1, 2, Grass) },
            { "isn't whole on the map", door => door.Set(0, 0, 0, 1, Grass) },
            { "isn't whole on the map", door => door.Set(-1, 0, 1, 1, Grass) },
            { "of the map's 2", door => door.Set(0, 0, 1, 1, 2) }, // no such terrain
            { "isn't one of the map's kinds", door => door.Place(new MapObject(new MapPoint(4000, 0), Trunk)) },
            { "isn't one of the map's kinds", door => door.Remove(new MapObject(new MapPoint(0, -1), Trunk)) },
            { "isn't one of the map's kinds", door => door.Place(new MapObject(new MapPoint(0, 0), 1)) },
        };

    [Theory]
    [MemberData(nameof(Refused))]
    public void A_change_the_map_can_t_hold_breaks_the_door_and_none_is_taken_after(string why, Action<MapDoor> change)
    {
        var door = Opened();
        door.Set(0, 0, 1, 1, Rock);

        change(door); // never throws: it's called in a tick
        door.Set(1, 1, 1, 1, Rock);

        Assert.Contains(why, door.Broken, StringComparison.Ordinal);
        Assert.True(door.Edits.IsEmpty);
    }

    [Fact]
    public void A_change_before_the_facts_breaks_the_door()
    {
        var door = new MapDoor();

        door.Place(new MapObject(new MapPoint(500, 500), Trunk));

        Assert.Contains("before the map pushed its facts", door.Broken, StringComparison.Ordinal);
        Assert.True(door.Edits.IsEmpty);
    }

    [Fact]
    public void A_closed_door_drops_every_change_unchecked()
    {
        var door = Opened();
        door.Set(0, 0, 1, 1, Rock);

        door.Close();
        door.Set(9, 9, 9, 9, 9);
        door.Place(new MapObject(new MapPoint(-5, -5), 7));

        Assert.True(door.Edits.IsEmpty);
        Assert.Null(door.Broken);
        Assert.Null(door.TakeFacts());
    }

    [Theory]
    [InlineData(0, 2, 5)] // a side of no tile
    [InlineData(4, 0, 5)]
    [InlineData(4, 2, 3)] // no sub-tiles a side of TileMasks.Sides
    public void A_map_s_size_that_isn_t_one_is_refused(int width, int height, int subTiles)
    {
        var door = new MapDoor();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            door.Facts(width, height, subTiles, ["terrains.grass"], [], [], -1, false)
        );
        Assert.False(door.Opened);
    }

    [Fact]
    public void The_facts_parts_are_checked()
    {
        var door = new MapDoor();
        (string, Shapes?)[] kinds = [("map_objects.trunk", TrunkShapes)];

        Assert.Throws<ArgumentNullException>(() => door.Facts(2, 2, 5, [null!], [], [], -1, false));
        Assert.Throws<ArgumentNullException>(() =>
            door.Facts(2, 2, 5, ["terrains.grass"], [(null!, null)], [], -1, false)
        );
        Assert.Throws<ArgumentNullException>(() =>
            door.Facts(2, 2, 5, ["terrains.grass"], kinds, [(null!, 0)], -1, false)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            door.Facts(2, 2, 5, ["terrains.grass"], kinds, [("walk", -1)], -1, false)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            door.Facts(2, 2, 5, ["terrains.grass"], kinds, [("walk", 0)], 1, false)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            door.Facts(2, 2, 5, new string[257], kinds, [("walk", 0)], 0, false)
        );
        Assert.False(door.Opened);
    }

    [Fact]
    public void A_frame_with_no_change_allocates_nothing()
    {
        var (sim, _, editing) = New();
        using var session = new SimSession(sim);
        editing.Edits.Enqueue(m => m.Set(0, 0, 2, 2, Grass)); // the changes' lists grown once
        session.Step(1);

        AllocationGuard.AssertNone(() => session.Step(1), times: 100);
        AllocationGuard.AssertNone(() => session.Step(0), times: 100);
        AllocationGuard.AssertNone(() => session.Step(3), times: 30);
    }

    [Fact]
    public void A_frame_with_edits_of_terrain_allocates_nothing()
    {
        var (sim, _, editing) = New();
        using var session = new SimSession(sim);
        var turn = 0;
        Action<ShownMap> edit = m => m.Set(0, 0, 2, 2, ++turn % 2 == 0 ? Grass : Rock);
        for (var i = 0; i < 300; i++)
            editing.Edits.Enqueue(edit); // one each tick, the queue grown before
        session.Step(3); // the changes' lists grown once to a frame's three

        AllocationGuard.AssertNone(() => session.Step(1), times: 100);
        AllocationGuard.AssertNone(() => session.Step(3), times: 30);
        Assert.Equal(3, session.Snapshot.Map.Changes.Length);
    }

    [Fact]
    public void Asking_the_map_s_grid_and_objects_allocates_nothing_once_grown()
    {
        var (sim, _, editing) = New();
        using var session = new SimSession(sim);
        editing.Edits.Enqueue(m => m.Set(0, 0, 2, 2, Grass));
        _ = (session.TilesOf(), session.PlacedOf()); // their buffers grown once
        session.Step(1);

        AllocationGuard.AssertNone(
            () =>
            {
                session.Step(0);
                _ = session.TilesOf().TryGet(out _);
                _ = session.PlacedOf().TryGet(out _);
            },
            times: 100
        );
    }
}
