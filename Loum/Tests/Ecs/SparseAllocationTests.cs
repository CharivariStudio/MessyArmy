using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

/// <summary>
/// What a first stack takes (decisions 49 and 404), with no warm-up, which <see cref="AllocationGuard"/>
/// would hide: Flecs makes a page of a pair the first time a unit in its range gets it, and its list of a pair's
/// holders doubles as it fills; nothing else, and nothing of ours in a tick. The counts are process-wide, so these run alone.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class SparseAllocationTests
{
    private const int PageIds = 64; // Flecs' sparse pages hold this many ids (FLECS_SPARSE_PAGE_SIZE)

    private static (long Flecs, long Own) Counts() => (Allocations.Flecs, Allocations.OwnNative);

    private static long PageOf(Entity unit) => (uint)unit.Id / PageIds;

    // The units of the first page they fill whole, a spawn's ids running on: not its first's or its last's.
    private static Entity[] Page(Entity[] units)
    {
        var page = PageOf(units[0]) + 1;
        Assert.NotEqual(page, PageOf(units[^1]));
        return [.. units.AsValueEnumerable().Where(u => PageOf(u) == page)];
    }

    // A pair with room in Flecs' list of its holders, which keeps what it grew to past a remove: so what's counted
    // after this is a page or nothing. The first page's units held it and lost it; those of `made` hold it: its page is made.
    private static (World World, Entity[] Units, Entity Target, Entity[] Made) WithRoom()
    {
        var world = new World();
        world.Register<SparseCount>(ComponentKind.Sparse);
        var prefab = world.CreatePrefab("units::base");
        var units = new Entity[8 * PageIds];
        world.Spawn(prefab, units);
        var target = world.CreateEntity();
        world.NoteSparseTarget<SparseCount>(target);
        foreach (var unit in units.AsSpan(0, 2 * PageIds))
            world.Set(unit, target, new SparseCount { Value = 1 });
        foreach (var unit in units.AsSpan(0, 2 * PageIds))
            world.Remove<SparseCount>(unit, target);
        var made = Page(units.AsSpan(2 * PageIds).ToArray());
        world.Set(made[0], target, new SparseCount { Value = 1 });
        return (world, units, target, made);
    }

    private struct SparseCount
    {
        public int Value;
    }

    [Fact]
    public void A_first_stack_in_a_new_page_allocates_in_flecs_and_nothing_of_ours()
    {
        var (world, units, target, made) = WithRoom();
        using (world)
        {
            var fresh = units[^1];
            Assert.NotEqual(PageOf(made[0]), PageOf(fresh));
            var (flecs, own) = Counts();

            world.Set(fresh, target, new SparseCount { Value = 2 });

            Assert.True(Allocations.Flecs > flecs, "A new page took nothing of Flecs': is it pages still?");
            Assert.Equal(own, Allocations.OwnNative);
        }
    }

    [Fact]
    public void A_first_stack_in_a_page_already_made_allocates_nothing()
    {
        var (world, _, target, made) = WithRoom();
        using (world)
        {
            var (flecs, own) = Counts();

            world.Set(made[1], target, new SparseCount { Value = 2 }); // never held it, beside one that does

            Assert.Equal((flecs, own), Counts());
        }
    }

    [Fact]
    public void The_same_stack_again_allocates_nothing()
    {
        var (world, _, target, made) = WithRoom();
        using (world)
        {
            var (flecs, own) = Counts();

            world.Set(made[0], target, new SparseCount { Value = 2 });

            Assert.Equal((flecs, own), Counts());
        }
    }

    [Fact]
    public void A_remove_and_a_set_allocate_nothing()
    {
        var (world, _, target, made) = WithRoom();
        using (world)
        {
            var (flecs, own) = Counts();

            world.Remove<SparseCount>(made[0], target);
            world.Set(made[0], target, new SparseCount { Value = 2 });

            Assert.Equal((flecs, own), Counts());
        }
    }

    [Fact]
    public void First_stacks_in_a_page_made_allocate_only_as_flecs_list_of_holders_doubles()
    {
        using var world = new World();
        world.Register<SparseCount>(ComponentKind.Sparse);
        var units = new Entity[4 * PageIds];
        world.Spawn(world.CreatePrefab("units::base"), units);
        var target = world.CreateEntity();
        world.NoteSparseTarget<SparseCount>(target);
        var page = Page(units);
        world.Set(page[0], target, new SparseCount { Value = 1 }); // the pair's record and the page

        var allocating = 0;
        foreach (var unit in page.AsSpan(1))
        {
            var (flecs, own) = Counts();
            world.Set(unit, target, new SparseCount { Value = 2 });
            allocating += Allocations.Flecs > flecs ? 1 : 0;
            Assert.Equal(own, Allocations.OwnNative);
        }

        Assert.True(allocating is > 0 and < 8, $"{allocating} of {page.Length - 1} sets in a page made allocated.");
    }

    [Fact]
    public void A_first_stack_takes_no_memory_of_ours_in_a_tick()
    {
        // No warm-up: a source noted when the sim is built (SimContent's NoteSparseTarget) is what makes this hold.
        var data = GameData
            .Load(
                [("beasts.yaml", Beasts.Text)],
                Loum.TestGame.LoumGame.Definition,
                Path.Combine(Path.GetTempPath(), "loum-no-assets")
            )
            .Data!; // !: the game's data has no error
        using var sim = Beasts.New(data);
        var (_, own) = Counts();

        for (var tick = 0; tick < 100; tick++)
            sim.Step();

        var after = Allocations.OwnNative;
        var stacks = sim.World.Id<Stacks>();
        Assert.True(
            sim.World.SparseTargets(stacks)
                .AsValueEnumerable()
                .Any(source => sim.World.SparseHolders(stacks, source, sizeof(int)).Holders.Length > 0),
            "No first stack in the ticks run: this proves nothing."
        );
        Assert.Equal(own, after);
    }

    [Fact]
    public void Pairing_on_what_dies_keeps_nothing_for_the_dead()
    {
        using var world = new World();
        world.Register<SparseCount>(ComponentKind.Sparse);
        var holder = world.CreateEntity();

        void Cycle()
        {
            var target = world.CreateEntity(); // the id just freed, its next generation
            world.Set(holder, target, new SparseCount { Value = 1 });
            world.Delete(target);
        }

        Cycle();
        var own = Allocations.OwnNative;
        for (var cycle = 0; cycle < 10_000; cycle++)
            Cycle();

        Assert.Equal(own, Allocations.OwnNative);
    }
}
