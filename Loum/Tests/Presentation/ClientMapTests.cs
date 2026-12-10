using Loum.Core;
using Loum.Presentation;
using Loum.Tests.Core;
using Loum.Tests.Support;
using Loum.Values;

namespace Loum.Tests.Presentation;

/// <summary>
/// The map through the session (decision 506, "How the map gets there"): a game's map, shown by its system, pushes its
/// whole state into the door its session's first snapshot opens, then records each change there; the snapshot holds
/// the whole map first, then each frame's changes in order; the session's copy, <see cref="ClientMap"/>, is the map as
/// the last snapshot has it, its masks worked out from its objects' shapes. Nothing is recorded before a door is
/// opened, nor once it's closed; a frame with no change allocates nothing.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class ClientMapTests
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
            door.Whole(
                Size,
                Size,
                5,
                ["terrains.grass", "terrains.rock"],
                Tiles,
                [("map_objects.trunk", TrunkShapes), ("map_objects.flag", null)],
                Placed.ToArray(),
                [("walk", 0), ("walk with large", 400)],
                0,
                ReadOnly
            );
            _door = door;
            Opened++;
        }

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

    // The session's copy against the game's own map: every tile's terrain, and the objects placed in order.
    private static void AssertMirrors(ShownMap map, ClientMap copy)
    {
        Assert.Equal((Size, Size), (copy.Width, copy.Height));
        Assert.Equal(map.Tiles, copy.Tiles.ToArray());
        Assert.Equal(
            map.Placed.AsValueEnumerable().Select(static o => new MapPlacement(o.At.X, o.At.Y, o.Kind)).ToArray(),
            copy.Placed.ToArray()
        );
    }

    // What the trunks the map holds block, each tile's mask joined, as the sim masks its map.
    private static ulong MaskOf(ShownMap map, int x, int y)
    {
        ulong mask = 0;
        foreach (var placed in map.Placed)
        {
            if (placed.Kind != Trunk || Footprints.Of(5, TrunkShapes, (placed.At.X, placed.At.Y)) is not { } footprint)
                continue;
            if (footprint.Cuts(x, y))
                mask |= footprint.Mask(x, y);
        }
        return mask;
    }

    [Fact]
    public void The_first_snapshot_holds_the_whole_map_and_the_session_s_copy_is_it()
    {
        var (sim, map, _) = New();
        using var session = new SimSession(sim);

        var whole = session.Snapshot.Map;
        Assert.True(whole.Whole);
        Assert.Equal((Size, Size, 5), (whole.Width, whole.Height, whole.SubTiles));
        Assert.Equal(["terrains.grass", "terrains.rock"], whole.Terrains);
        Assert.Equal(["map_objects.trunk", "map_objects.flag"], whole.Kinds);
        Assert.Equal(TrunkShapes, whole.Shapes(Trunk));
        Assert.Null(whole.Shapes(Flag));
        Assert.Null(whole.Shapes(2));
        Assert.Equal(map.Tiles, whole.Tiles.ToArray());
        Assert.Equal([new MapRouteKind("walk", 0), new MapRouteKind("walk with large", 400)], whole.RouteKinds);
        Assert.Equal(0, whole.Walker);
        Assert.True(whole.Changes.IsEmpty);

        var copy = session.Map;
        AssertMirrors(map, copy);
        Assert.Equal(5, copy.SubTiles);
        Assert.Equal(["terrains.grass", "terrains.rock"], copy.Terrains);
        Assert.Equal(["map_objects.trunk", "map_objects.flag"], copy.Kinds);
        Assert.Equal((Rock, Grass), (copy.At(3, 0), copy.At(3, 1)));
        Assert.Equal((400, 0, 0), (copy.Radius(1), copy.Radius(0), copy.Radius(2)));
        Assert.Equal(("walk with large", ""), (copy.RouteName(1), copy.RouteName(-1)));
        Assert.Equal(0, copy.Walker);
        Assert.Equal(1L, copy.Edits);
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
                Assert.Equal(MaskOf(map, x, y), copy.Mask(x, y));
        }
        Assert.NotEqual(0UL, copy.Mask(2, 2)); // the trunk's tile
        Assert.Null(copy.Footprint(copy.Placed[1])); // a flag has no footprint
    }

    [Fact]
    public void A_later_snapshot_holds_its_frame_s_changes_in_order_and_the_copy_takes_them()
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
        Assert.False(session.Snapshot.Map.Whole);
        Assert.Equal(0, session.Snapshot.Map.Width);
        Assert.True(session.Snapshot.Map.Tiles.IsEmpty);
        Assert.True(session.Snapshot.Map.Placed.IsEmpty);
        Assert.Empty(session.Snapshot.Map.RouteKinds);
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
        AssertMirrors(map, session.Map);
        Assert.Equal((Rock, Grass, Rock), (session.Map.At(1, 1), session.Map.At(2, 1), session.Map.At(3, 2)));
        Assert.Equal(5L, session.Map.Edits);
        // The removed trunk's masks gone, the placed one's there.
        Assert.Equal(0UL, session.Map.Mask(2, 2));
        Assert.Equal(MaskOf(map, 5, 5), session.Map.Mask(5, 5));
        Assert.NotEqual(0UL, session.Map.Mask(5, 5));
    }

    [Fact]
    public void A_frame_with_no_change_or_no_tick_gives_none()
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
        Assert.Equal(2L, session.Map.Edits);
        AssertMirrors(map, session.Map);
    }

    [Fact]
    public void Nothing_is_recorded_before_a_door_is_opened_and_a_late_session_gets_the_map_as_it_is()
    {
        var (sim, map, editing) = New();
        editing.Edits.Enqueue(m => m.Set(0, 3, Size, 1, Rock));
        editing.Edits.Enqueue(m => m.Place(new MapObject(new MapPoint(4500, 6500), Trunk)));
        sim.Step();
        sim.Step();
        Assert.Equal(0, map.Opened);

        using var session = new SimSession(sim); // opened late: a spectator, a client after a reconnect

        Assert.Equal(1, map.Opened);
        Assert.True(session.Snapshot.Map.Whole);
        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        AssertMirrors(map, session.Map);
        Assert.Equal(Rock, session.Map.At(5, 3));
        Assert.Equal(MaskOf(map, 4, 6), session.Map.Mask(4, 6));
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

        // A second door would take the map's changes from the first, whose copy would stop following it unawares.
        var refused = Assert.Throws<InvalidOperationException>(() => new SimSession(sim));
        Assert.Throws<InvalidOperationException>(() => sim.OpenMap(new MapDoor()));

        Assert.Contains("one session", refused.Message, StringComparison.Ordinal);
        editing.Edits.Enqueue(m => m.Set(0, 0, 2, 2, Rock)); // the sim left to the first, which goes on following it
        session.Step(1);
        AssertMirrors(map, session.Map);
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

    [Fact]
    public void A_read_only_map_reaches_the_session_s_copy_and_stays_so_after_its_snapshot()
    {
        var (sim, _, _) = New(readOnly: true);
        using var session = new SimSession(sim);

        Assert.True(session.Snapshot.Map.ReadOnly);
        Assert.True(session.Map.ReadOnly);

        session.Step(1); // a snapshot that holds no whole map: its flag false, the copy's kept

        Assert.False(session.Snapshot.Map.ReadOnly);
        Assert.True(session.Map.ReadOnly);
    }

    [Fact]
    public void A_map_that_takes_edits_reaches_the_session_s_copy_so()
    {
        var (sim, _, _) = New();
        using var session = new SimSession(sim);

        Assert.False(session.Snapshot.Map.ReadOnly);
        Assert.False(session.Map.ReadOnly);
    }

    [Fact]
    public void A_sim_showing_no_map_gives_an_empty_one()
    {
        using var session = new SimSession(new Sim(1, TestSims.Minimal, SimStart.Empty));

        session.Step(2);

        Assert.False(session.Snapshot.Map.Whole);
        Assert.True(session.Snapshot.Map.Changes.IsEmpty);
        Assert.Equal((0, 0, 0L, -1), (session.Map.Width, session.Map.Height, session.Map.Edits, session.Map.Walker));
        Assert.Equal(-1, session.Snapshot.Map.Walker);
        Assert.False(session.Map.ReadOnly || session.Snapshot.Map.ReadOnly);
        Assert.Equal((0, 0), (session.Snapshot.Map.Height, session.Snapshot.Map.SubTiles));
        Assert.Empty(session.Snapshot.Map.Terrains);
        Assert.Empty(session.Snapshot.Map.Kinds);
        Assert.Null(session.Snapshot.Map.Shapes(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Map.At(0, 0));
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

        Assert.Contains("door.Whole", refused.Message, StringComparison.Ordinal);
    }

    // A system whose map opens a door and pushes nothing into it.
    private sealed class Silent : ISystem, IShownMap
    {
        public Silent(SystemSetup setup) => setup.ShowMap(this);

        public void Open(MapDoor door) { }

        public void Run(in Tick tick) { }
    }

    // A door opened on a 4 by 2 map of two terrains and one kind of object.
    private static MapDoor Opened()
    {
        var door = new MapDoor();
        door.Whole(
            4,
            2,
            5,
            ["terrains.grass", "terrains.rock"],
            new byte[8],
            [("map_objects.trunk", TrunkShapes)],
            [],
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
        Assert.Throws<InvalidOperationException>(() =>
            door.Whole(4, 2, 5, ["terrains.grass"], new byte[8], [], [], [], -1, false)
        );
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
    public void A_change_before_the_whole_map_breaks_the_door()
    {
        var door = new MapDoor();

        door.Place(new MapObject(new MapPoint(500, 500), Trunk));

        Assert.Contains("before the map pushed its whole state", door.Broken, StringComparison.Ordinal);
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
        Assert.Null(door.TakeWhole());
    }

    [Theory]
    [InlineData(0, 2, 5, 8)] // a side of no tile
    [InlineData(4, 0, 5, 8)]
    [InlineData(4, 2, 3, 8)] // no sub-tiles a side of TileMasks.Sides
    [InlineData(4, 2, 5, 7)] // not a tile each
    public void A_whole_map_that_isn_t_one_is_refused(int width, int height, int subTiles, int tiles)
    {
        var door = new MapDoor();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            door.Whole(width, height, subTiles, ["terrains.grass"], new byte[tiles], [], [], [], -1, false)
        );
        Assert.False(door.Opened);
    }

    [Fact]
    public void A_whole_map_s_parts_are_checked()
    {
        var door = new MapDoor();
        var tiles = new byte[4];
        (string, Shapes?)[] kinds = [("map_objects.trunk", TrunkShapes)];

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            door.Whole(2, 2, 5, ["terrains.grass"], [0, 0, 1, 0], [], [], [], -1, false)
        );
        Assert.Throws<ArgumentNullException>(() => door.Whole(2, 2, 5, [null!], tiles, [], [], [], -1, false));
        Assert.Throws<ArgumentNullException>(() =>
            door.Whole(2, 2, 5, ["terrains.grass"], tiles, [(null!, null)], [], [], -1, false)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            door.Whole(
                2,
                2,
                5,
                ["terrains.grass"],
                tiles,
                kinds,
                [new MapObject(new MapPoint(2000, 0), 0)],
                [],
                -1,
                false
            )
        );
        Assert.Throws<ArgumentNullException>(() =>
            door.Whole(2, 2, 5, ["terrains.grass"], tiles, kinds, [], [(null!, 0)], -1, false)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            door.Whole(2, 2, 5, ["terrains.grass"], tiles, kinds, [], [("walk", -1)], -1, false)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            door.Whole(2, 2, 5, ["terrains.grass"], tiles, kinds, [], [("walk", 0)], 1, false)
        );
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            door.Whole(2, 2, 5, new string[257], tiles, kinds, [], [("walk", 0)], 0, false)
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
}
