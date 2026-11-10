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
    // per entity: copied at spawn
    private struct Hunger
    {
        public long Value;
    }

    // shared: stays on the prefab
    private struct HungerLimits
    {
        public long Min;
        public long Max;
    }

    private struct Speed
    {
        public int Value;
    }

    private struct Marked;

    private struct Asleep;

    private struct Odds
    {
        public int Count;
    }

    private readonly record struct Scent(int Strength);

    private static World NewWorld()
    {
        var world = new World();
        world.Register<Hunger>(ComponentKind.State);
        world.Register<HungerLimits>(ComponentKind.SharedFixed);
        world.Register<Speed>(ComponentKind.State);
        world.Register<Marked>(ComponentKind.Tag);
        return world;
    }

    [Fact]
    public void An_entity_is_its_id_and_nothing_more()
    {
        Assert.Equal(sizeof(ulong), Unsafe.SizeOf<Entity>()); // Spawn writes ids straight into a Span<Entity>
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

        world.Set(goblin, new HungerLimits { Min = 0, Max = 8_000 }); // a later change to the prefab...
        world.Set(goblin, new Hunger { Value = 1 });

        Assert.Equal(8_000, world.Get<HungerLimits>(unit).Max); // ...reaches shared data
        Assert.Equal(10_000, world.Get<Hunger>(unit).Value); // ...but not copied state
    }

    [Fact]
    public void The_is_chain_reaches_every_level()
    {
        using var world = NewWorld();
        var goblins = world.CreatePrefab("factions::goblins");
        world.Set(goblins, new HungerLimits { Min = 0, Max = 10_000 }); // on the faction
        world.Set(goblins, new Speed { Value = 3 });
        var goblin = world.CreatePrefab("units::goblin", goblins);
        world.Set(goblin, new Hunger { Value = 9_000 }); // on the unit

        var unit = world.Spawn(goblin);

        Assert.Equal(10_000, world.Get<HungerLimits>(unit).Max);
        Assert.Equal(3, world.Get<Speed>(unit).Value);
        Assert.Equal(9_000, world.Get<Hunger>(unit).Value);

        world.Set(unit, new Speed { Value = 5 }); // copied from the faction too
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

        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 3, ids, 2, 0, 0, null, 0)
        );
        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 0, ids, 2, 0, 0, null, 0)
        );
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 2, ids, 2, 0, 0, null, 0));
    }

    [Fact]
    public void A_spawn_with_values_gives_each_instance_its_own_in_order()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Hunger { Value = 10_000 });
        world.Set(goblin, new HungerLimits { Min = 0, Max = 10_000 });
        var units = new Entity[3];

        world.Spawn(goblin, units, [new Speed { Value = 1 }, new Speed { Value = 2 }, new Speed { Value = 3 }]);

        Assert.Equal([1, 2, 3], units.AsValueEnumerable().Select(unit => world.Get<Speed>(unit).Value).ToArray());
        Assert.All(units, unit => Assert.Equal(10_000, world.Get<Hunger>(unit).Value)); // the chain's copies still made
        Assert.All(units, unit => Assert.Equal(10_000, world.Get<HungerLimits>(unit).Max)); // and the shared read
        Assert.False(world.Has<Speed>(goblin)); // the values are the instances', never the prefab's
    }

    [Fact]
    public void A_value_given_at_spawn_replaces_the_prefabs_copy()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Hunger { Value = 10_000 });
        var units = new Entity[2];

        world.Spawn(goblin, units, [new Hunger { Value = 1 }, new Hunger { Value = 2 }]);

        Assert.Equal(1, world.Get<Hunger>(units[0]).Value);
        Assert.Equal(2, world.Get<Hunger>(units[1]).Value);
        Assert.Equal(10_000, world.Get<Hunger>(goblin).Value);
    }

    [Fact]
    public void A_spawn_takes_one_value_per_instance_and_only_a_per_unit_component()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        var units = new Entity[2];

        var count = Assert.Throws<ArgumentException>(() => world.Spawn(goblin, units, [new Speed { Value = 1 }]));
        var shared = Assert.Throws<InvalidOperationException>(() =>
            world.Spawn(goblin, units, [new HungerLimits(), new HungerLimits()])
        );
        var tag = Assert.Throws<InvalidOperationException>(() =>
            world.Spawn(goblin, units, [new Marked(), new Marked()])
        );

        Assert.StartsWith("2 instances need 2 values of Speed, not 1", count.Message);
        Assert.Contains("isn't a [State], a [Derived] or a [Fixed]", shared.Message);
        Assert.Contains("isn't a [State], a [Derived] or a [Fixed]", tag.Message);
        Assert.Equal(units, new Entity[2]); // nothing spawned
    }

    [Fact]
    public void A_spawn_gives_each_instance_its_own_value_of_a_derived_component()
    {
        using var world = new World();
        Loum.LoumComponents.Register(world); // only the engine marks one (LOUM1006)
        var goblin = world.CreatePrefab("units::goblin");
        var units = new Entity[2];

        world.Spawn(goblin, units, [new StatQ { Value = 3 }, new StatQ { Value = 4 }]);

        Assert.Equal(ComponentKind.Derived, world.KindOf<StatQ>());
        Assert.Equal(3, world.Get<StatQ>(units[0]).Value);
        Assert.Equal(4, world.Get<StatQ>(units[1]).Value);
    }

    // A prefab giving each instance Hunger and Marked, and Speed from its base; HungerLimits shared.
    private static Entity Shaped(World world)
    {
        var goblins = world.CreatePrefab("factions::goblins");
        world.Set(goblins, new Speed { Value = 3 });
        world.Set(goblins, new HungerLimits { Min = 0, Max = 10_000 });
        var goblin = world.CreatePrefab("units::goblin", goblins);
        world.Set(goblin, new Hunger { Value = 10_000 });
        world.Add<Marked>(goblin);
        return goblin;
    }

    [Fact]
    public void A_shaped_spawn_holds_what_a_spawn_then_removes_and_adds_give_moving_none()
    {
        using var world = NewWorld();
        world.Register<Odds>(ComponentKind.State);
        world.Register<Asleep>(ComponentKind.Tag);
        var goblin = Shaped(world);
        var plain = new Entity[3];
        world.Spawn(goblin, plain, [new Odds { Count = 1 }, new Odds { Count = 2 }, new Odds { Count = 3 }]);
        foreach (var unit in plain)
        {
            world.Remove<Marked>(unit);
            world.Remove<Hunger>(unit);
            world.Add<Asleep>(unit);
        }
        var shaped = new Entity[3];

        Assert.True(
            world.TrySpawnShaped(
                goblin,
                shaped,
                [new Odds { Count = 1 }, new Odds { Count = 2 }, new Odds { Count = 3 }],
                [world.Id<Marked>(), world.Id<Hunger>()],
                [world.Id<Asleep>()]
            )
        );

        Assert.Equal(world.TypeOf(plain[0]), world.TypeOf(shaped[0])); // one table: no row moved to get there
        for (var i = 0; i < shaped.Length; i++)
        {
            Assert.Equal(i + 1, world.Get<Odds>(shaped[i]).Count); // each its value, in order
            Assert.Equal(3, world.Get<Speed>(shaped[i]).Value); // the base's copy still made
            Assert.Equal(10_000, world.Get<HungerLimits>(shaped[i]).Max); // the shared one still read
            Assert.False(world.Has<Marked>(shaped[i]));
            Assert.True(world.Has<Asleep>(shaped[i]));
        }
        Assert.Equal(6, world.Spawned);
    }

    [Fact]
    public void A_shape_the_native_side_refuses_is_false_with_nothing_spawned()
    {
        using var world = NewWorld();
        world.Register<Asleep>(ComponentKind.Tag);
        var goblin = Shaped(world);
        var units = new Entity[2];

        var spawned = world.TrySpawnShaped<Hunger>(goblin, units, new Hunger[2], [world.Id<Asleep>()], []); // not held

        Assert.False(spawned);
        Assert.Equal(new Entity[2], units);
        Assert.Equal(0, world.Spawned);
    }

    [Fact]
    public void A_shaped_spawn_refused_for_another_reason_than_its_shape_throws()
    {
        using var world = NewWorld();
        var units = new Entity[2];

        var error = Assert.Throws<LoumNativeException>(() =>
            world.TrySpawnShaped<Hunger>(world.CreateEntity(), units, new Hunger[2], [], [])
        );

        Assert.Contains("not a prefab", error.Message);
    }

    [Fact]
    public void A_column_a_shaped_spawn_adds_holds_zeros_whatever_the_table_held_before()
    {
        using var world = NewWorld();
        world.Register<Odds>(ComponentKind.State);
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Hunger { Value = 10_000 });
        var first = new Entity[4];
        Assert.True(world.TrySpawnShaped<Hunger>(goblin, first, new Hunger[4], [], [world.Id<Speed>()]));
        foreach (var unit in first)
        {
            world.Set(unit, new Speed { Value = 7 });
            world.Delete(unit); // its row freed, the column's bytes left where the next row goes
        }
        var again = new Entity[4];

        Assert.True(world.TrySpawnShaped<Hunger>(goblin, again, new Hunger[4], [], [world.Id<Speed>()]));

        Assert.All(again, unit => Assert.Equal(0, world.Get<Speed>(unit).Value)); // a set of zeros' value
    }

    [Fact]
    public unsafe void The_native_shaped_spawn_checks_what_it_removes_and_adds()
    {
        using var world = NewWorld();
        world.Register<Asleep>(ComponentKind.Tag);
        world.Register<Scent>(ComponentKind.Sparse);
        var goblin = Shaped(world);
        var ids = stackalloc ulong[2];
        var values = stackalloc long[2];
        var hunger = world.Id<Hunger>();
        var marked = world.Id<Marked>();
        var asleep = world.Id<Asleep>();
        var speed = world.Id<Speed>();
        LoumStatus Shape(ulong[] removes, ulong[] adds)
        {
            fixed (ulong* removed = removes)
            fixed (ulong* added = adds)
            {
                return RawNative.loum_ecs_spawn_shaped(
                    world.Handle,
                    goblin.Id,
                    2,
                    ids,
                    2,
                    hunger,
                    sizeof(long),
                    values,
                    2 * sizeof(long),
                    removed,
                    removes.Length,
                    added,
                    adds.Length
                );
            }
        }

        Assert.Equal(LoumStatus.BadArgument, Shape([asleep], [])); // not an instance's
        Assert.Equal(LoumStatus.BadArgument, Shape([hunger], [])); // the column given
        Assert.Equal(LoumStatus.BadArgument, Shape([marked, marked], [])); // twice
        Assert.Equal(LoumStatus.BadArgument, Shape([world.Id<HungerLimits>()], [])); // shared: on the prefab only
        Assert.Equal(LoumStatus.UnknownComponent, Shape([world.CreateEntity().Id | (1UL << 60)], []));
        Assert.Equal(LoumStatus.BadArgument, Shape([], [marked])); // held
        Assert.Equal(LoumStatus.BadArgument, Shape([], [hunger])); // the column given, held
        Assert.Equal(LoumStatus.BadArgument, Shape([], [asleep, asleep])); // twice
        Assert.Equal(LoumStatus.BadArgument, Shape([], [world.Id<HungerLimits>()])); // shared
        Assert.Equal(LoumStatus.BadArgument, Shape([], [world.Id<Scent>()])); // sparse: in no table
        Assert.Equal(LoumStatus.BadArgument, Shape([], [world.CreateEntity().Id])); // no component, tag or relationship
        Assert.Equal(LoumStatus.UnknownComponent, Shape([], [world.CreateEntity().Id | (1UL << 60)]));
        Assert.Equal(
            LoumStatus.BadArgument, // a count past its list
            RawNative.loum_ecs_spawn_shaped(world.Handle, goblin.Id, 2, ids, 2, 0, 0, null, 0, null, 1, null, 0)
        );
        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn_shaped(world.Handle, goblin.Id, 2, ids, 2, 0, 0, null, 0, null, 0, null, 1)
        );
        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn_shaped(world.Handle, goblin.Id, 2, ids, 2, 0, 0, null, 0, null, -1, null, 0)
        );
        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn_shaped(world.Handle, goblin.Id, 0, ids, 2, 0, 0, null, 0, null, 0, null, 0)
        );
        Assert.Equal(
            LoumStatus.NotAPrefab,
            RawNative.loum_ecs_spawn_shaped(
                world.Handle,
                world.CreateEntity().Id,
                2,
                ids,
                2,
                0,
                0,
                null,
                0,
                null,
                0,
                null,
                0
            )
        );
        Assert.Equal(
            LoumStatus.BadArgument, // the column checked as a plain spawn's
            RawNative.loum_ecs_spawn_shaped(
                world.Handle,
                goblin.Id,
                2,
                ids,
                2,
                hunger,
                sizeof(long),
                null,
                0,
                null,
                0,
                null,
                0
            )
        );
        Assert.Equal(0, Units(world)); // nothing spawned by any of them

        values[0] = 7;
        values[1] = 8;
        Assert.Equal(LoumStatus.Ok, Shape([marked, speed], [asleep])); // a base's column too
        Assert.Equal(8, world.Get<Hunger>(new Entity(ids[1])).Value);
        Assert.False(world.Has<Speed>(new Entity(ids[1])));
        Assert.True(world.Has<Asleep>(new Entity(ids[1])));
        Assert.Equal(LoumStatus.Ok, Shape([marked], [marked])); // removed, then given back
        Assert.True(world.Has<Marked>(new Entity(ids[0])));
        Assert.Equal(
            LoumStatus.WrongSize, // the column checked as a set's
            RawNative.loum_ecs_spawn_shaped(
                world.Handle,
                goblin.Id,
                2,
                ids,
                2,
                hunger,
                sizeof(int),
                values,
                2 * sizeof(long),
                null,
                0,
                null,
                0
            )
        );
        var during = LoumStatus.Ok;
        using (var running = world.Query().With<Hunger>(Access.Read).Build())
        {
            foreach (var _ in running)
                during = Shape([], []); // Flecs' bulk spawn can't wait for the loop's end
        }
        Assert.Equal(LoumStatus.Iterating, during);
    }

    [Fact]
    public unsafe void A_shaped_spawn_in_a_freed_world_is_refused()
    {
        var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        var handle = world.Handle;
        world.Dispose();
        ulong unit;

        Assert.Equal(
            LoumStatus.BadWorld,
            RawNative.loum_ecs_spawn_shaped(handle, goblin.Id, 1, &unit, 1, 0, 0, null, 0, null, 0, null, 0)
        );
    }

    // How many instances hold their own Hunger: prefabs aside, as every query sets them.
    private static int Units(World world)
    {
        var count = 0;
        using var query = world.Query().With<Hunger>(Access.Read, Source.Self).BuildTransient();
        foreach (var chunk in query)
            count += chunk.Count;
        return count;
    }

    [Fact]
    public unsafe void The_native_spawn_checks_its_values_as_a_set_does()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        var ids = stackalloc ulong[2];
        var values = stackalloc long[4];
        var hunger = world.Id<Hunger>();

        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 2, ids, 2, hunger, sizeof(long), null, 0)
        );
        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 2, ids, 2, 0, 0, values, 2 * sizeof(long))
        );
        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 2, ids, 2, 0, sizeof(long), null, 0)
        );
        Assert.Equal(
            LoumStatus.WrongSize,
            RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 2, ids, 2, hunger, sizeof(int), values, 2 * sizeof(long))
        );
        Assert.Equal(
            LoumStatus.BadArgument, // a shared component lives on the prefab
            RawNative.loum_ecs_spawn(
                world.Handle,
                goblin.Id,
                2,
                ids,
                2,
                world.Id<HungerLimits>(),
                2 * sizeof(long),
                values,
                4 * sizeof(long) // two limits of two longs each: the whole buffer
            )
        );
        Assert.Equal(
            LoumStatus.UnknownComponent,
            RawNative.loum_ecs_spawn(
                world.Handle,
                goblin.Id,
                2,
                ids,
                2,
                world.Id<Marked>(),
                0,
                values,
                2 * sizeof(long)
            )
        );
        values[0] = 7;
        values[1] = 8;
        Assert.Equal( // one value short: the native side reads `count * size` bytes, so it refuses
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 2, ids, 2, hunger, sizeof(long), values, sizeof(long))
        );
        Assert.Equal( // no column, yet a length
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 2, ids, 2, 0, 0, null, sizeof(long))
        );
        Assert.Equal(
            LoumStatus.Ok,
            RawNative.loum_ecs_spawn(world.Handle, goblin.Id, 2, ids, 2, hunger, sizeof(long), values, 2 * sizeof(long))
        );
        Assert.Equal(8, world.Get<Hunger>(new Entity(ids[1])).Value);
    }
}
