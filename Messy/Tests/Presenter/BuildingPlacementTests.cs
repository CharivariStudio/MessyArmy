using Loum.Authoring;
using Loum.Presentation;
using Loum.Presentation.Console;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Presenter;
using Messy.Tests.Data;
using GameCommands = Messy.Game.LoumCommands; // the game's catalogue, not this assembly's own

namespace Messy.Tests.Presenter;

/// <summary>
/// Whether a building may stand on a tile, as the presenter sees it (#280, decision 506 amended): the placement rule
/// over the session's copy of the map, what the ghost reads (<see cref="BuildingPlacement.CanPlace"/> and its answer)
/// and the console's <c>can_place</c>, each refusal said by the name a rejection of <c>place_building</c> gives it.
/// </summary>
public sealed class BuildingPlacementTests
{
    private static Ref<BuildingEntry> Warehouse => BakedContent.Data.Id(Buildings.Warehouse).AsRef;

    // The session's placements on the baked data, and a console holding its can_place.
    private static (BuildingPlacement Placement, CommandConsole Console) Placing(SimSession session, GameData data)
    {
        var placement = new BuildingPlacement(session.Map, PlacementRules.Of(data));
        var console = new CommandConsole();
        console.Context.Data = data;
        console.Add(placement);
        return (placement, console);
    }

    // What the console said of `line`: its status and its last line.
    private static async Task<(ConsoleStatus Status, string Text)> Said(CommandConsole console, string line)
    {
        var status = await console.Submit(line);
        return (status, console.Log.Last?.Text ?? "");
    }

    [Fact]
    public async Task On_a_free_place_a_building_may_stand_and_the_console_says_yes()
    {
        var (session, map) = ClientMapTests.New();
        using var _ = session;
        var (placement, console) = Placing(session, BakedContent.Data);
        var (x, y) = ClientMapTests.FreeForWarehouse(map);

        Assert.True(placement.CanPlace(Warehouse, x, y));
        Assert.Null(placement.Answer.Refusal);
        Assert.NotEqual(0, placement.Answer.Tiles.Length);
        Assert.Equal((ConsoleStatus.Done, "yes"), await Said(console, $"can_place warehouse {x} {y}"));
    }

    // A building the sim placed reaches the session's map: the same place is then blocked, on the ghost and the console.
    [Fact]
    public async Task Where_a_building_stands_a_second_may_not_and_the_console_says_why()
    {
        var (session, map) = ClientMapTests.New();
        using var _ = session;
        var (placement, console) = Placing(session, BakedContent.Data);
        var (x, y) = ClientMapTests.FreeForWarehouse(map);
        var kind = map.Objects.BuildingKind(map.Objects.Buildings.Index.NumberOf(Buildings.Warehouse));
        map.Add(new PlacedObject(MessyMap.Centre(x, y), kind)); // the map's own door call, as the handler makes it
        session.Step(1);

        Assert.False(placement.CanPlace(Warehouse, x, y));
        Assert.Equal(PlaceRefusal.Blocked, placement.Answer.Refusal);
        Assert.Equal((ConsoleStatus.Done, "no: Blocked"), await Said(console, $"can_place warehouse {x} {y}"));
    }

    [Fact]
    public async Task Off_the_map_the_console_says_off_map()
    {
        using var session = ClientMapTests.New().Session;
        var console = Placing(session, BakedContent.Data).Console;

        Assert.Equal((ConsoleStatus.Done, "no: OffMap"), await Said(console, "can_place warehouse -5 0"));
    }

    // Decision 490: on a `--map` game every placement is refused read-only, as the sim rejects it.
    [Fact]
    public async Task On_a_map_read_from_a_file_the_console_says_read_only()
    {
        var data = GameDataFileTests.Points;
        using var session = ClientMapTests.FileSession(data, static (_, _) => 1);
        var console = Placing(session, data).Console;

        Assert.Equal((ConsoleStatus.Done, "no: ReadOnlyMap"), await Said(console, "can_place warehouse 5 5"));
    }

    // A key that's no building is the parser's to refuse, before any check: never a refusal of the rule's.
    [Fact]
    public async Task A_key_that_is_no_building_is_refused_by_the_console()
    {
        using var session = ClientMapTests.New().Session;
        var console = Placing(session, BakedContent.Data).Console;

        var (status, text) = await Said(console, "can_place castle 5 5");

        Assert.Equal(ConsoleStatus.Failed, status);
        Assert.DoesNotContain("no:", text, StringComparison.Ordinal);
    }

    // One spelling: each refusal can_place says is the name the catalogue gives place_building's rejection of it.
    [Fact]
    public void Each_refusal_is_said_as_a_rejection_of_place_building_says_it()
    {
        var place = GameCommands
            .Catalogue.Commands.ToArray()
            .AsValueEnumerable()
            .Single(static command => command.Name == "place_building");

        foreach (var refusal in Enum.GetValues<PlaceRefusal>())
            Assert.Equal(place.Reason((int)refusal), refusal.ToString());
    }

    // The ghost asks each frame: once its table of terrains is made, a check allocates nothing.
    [Fact]
    public void A_check_allocates_nothing()
    {
        var (session, map) = ClientMapTests.New();
        using var _ = session;
        var placement = Placing(session, BakedContent.Data).Placement;
        var (x, y) = ClientMapTests.FreeForWarehouse(map);
        var warehouse = Warehouse;
        Assert.True(placement.CanPlace(warehouse, x, y)); // warmed: its table made

        var before = GC.GetAllocatedBytesForCurrentThread();
        var free = placement.CanPlace(warehouse, x, y);
        var blocked = placement.CanPlace(warehouse, -5, 0);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, after - before);
        Assert.True(free && !blocked);
    }
}
