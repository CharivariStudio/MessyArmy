using System.Runtime.CompilerServices;
using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

/// <summary>
/// What the design relies on (see "Stats from data are pairs"): per-entity state on a prefab is
/// copied into each instance at spawn, shared data stays on the prefab and is read through
/// <c>IsA</c>, along the whole <c>is</c> chain, for a single spawn and a bulk one alike.
/// </summary>
public class PrefabTests
{
    private struct Hunger { public long Value; }                 // per entity: copied at spawn
    private struct HungerLimits { public long Min, Max; }        // shared: stays on the prefab
    private struct Speed { public int Value; }

    private static World NewWorld()
    {
        var world = new World();
        world.Register<Hunger>(ComponentKind.State);
        world.Register<HungerLimits>(ComponentKind.SharedTrait);
        world.Register<Speed>(ComponentKind.State);
        return world;
    }

    [Fact]
    public void An_entity_is_its_id_and_nothing_more()
    {
        Assert.Equal(sizeof(ulong), Unsafe.SizeOf<Entity>());   // Spawn writes ids straight into a Span<Entity>
    }

    [Fact]
    public void A_spawn_copies_state_and_shares_limits()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Hunger { Value = 10_000 });
        world.Set(goblin, new HungerLimits { Min = 0, Max = 10_000 });

        var unit = world.Spawn(goblin);

        Assert.Equal(10_000, world.Get<Hunger>(unit).Value);
        Assert.Equal(10_000, world.Get<HungerLimits>(unit).Max);
    }

    [Fact]
    public void Each_instance_owns_its_state()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Hunger { Value = 10_000 });
        var a = world.Spawn(goblin);
        var b = world.Spawn(goblin);

        world.Set(a, new Hunger { Value = 4_000 });

        Assert.Equal(4_000, world.Get<Hunger>(a).Value);
        Assert.Equal(10_000, world.Get<Hunger>(b).Value);
        Assert.Equal(10_000, world.Get<Hunger>(goblin).Value);
    }

    [Fact]
    public void Shared_data_is_read_from_the_prefab_not_copied()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Hunger { Value = 10_000 });
        world.Set(goblin, new HungerLimits { Min = 0, Max = 10_000 });
        var unit = world.Spawn(goblin);

        world.Set(goblin, new HungerLimits { Min = 0, Max = 8_000 });   // a later change to the prefab...
        world.Set(goblin, new Hunger { Value = 1 });

        Assert.Equal(8_000, world.Get<HungerLimits>(unit).Max);        // ...reaches shared data
        Assert.Equal(10_000, world.Get<Hunger>(unit).Value);            // ...but not copied state
    }

    [Fact]
    public void The_is_chain_reaches_every_level()
    {
        using var world = NewWorld();
        var goblins = world.CreatePrefab("factions::goblins");
        world.Set(goblins, new HungerLimits { Min = 0, Max = 10_000 });   // on the faction
        world.Set(goblins, new Speed { Value = 3 });
        var goblin = world.CreatePrefab("units::goblin", goblins);
        world.Set(goblin, new Hunger { Value = 9_000 });                  // on the unit

        var unit = world.Spawn(goblin);

        Assert.Equal(10_000, world.Get<HungerLimits>(unit).Max);
        Assert.Equal(3, world.Get<Speed>(unit).Value);
        Assert.Equal(9_000, world.Get<Hunger>(unit).Value);

        world.Set(unit, new Speed { Value = 5 });                         // copied from the faction too
        Assert.Equal(3, world.Get<Speed>(goblins).Value);
    }

    [Fact]
    public void A_bulk_spawn_is_the_same_as_single_spawns()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Hunger { Value = 10_000 });
        world.Set(goblin, new HungerLimits { Min = 0, Max = 10_000 });

        Span<Entity> wave = stackalloc Entity[200];
        world.Spawn(goblin, wave);
        world.Set(wave[0], new Hunger { Value = 1 });

        Assert.Equal(200, new HashSet<Entity>(wave.ToArray()).Count);
        Assert.Equal(1, world.Get<Hunger>(wave[0]).Value);
        foreach (var unit in wave[1..])
        {
            Assert.True(world.IsAlive(unit));
            Assert.Equal(10_000, world.Get<Hunger>(unit).Value);
            Assert.Equal(10_000, world.Get<HungerLimits>(unit).Max);
        }
    }

    [Fact]
    public void Only_a_prefab_can_be_spawned_or_be_a_base()
    {
        using var world = NewWorld();
        var plain = world.CreateEntity();

        var error = Assert.Throws<LoumNativeException>(() => world.Spawn(plain));
        Assert.Contains("not a prefab", error.Message);
        Assert.Throws<LoumNativeException>(() => world.CreatePrefab("units::odd", plain));
    }

    [Fact]
    public unsafe void A_spawn_needs_room_for_every_id()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        var ids = stackalloc ulong[2];

        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 3, ids, 2));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 0, ids, 2));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 2, ids, 2));
    }
}
