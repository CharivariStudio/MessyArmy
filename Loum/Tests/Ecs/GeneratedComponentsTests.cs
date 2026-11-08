using Loum.Ecs;
using Loum.Interop;

namespace Loum.Tests.Ecs;

// Marked components of the test assembly, one of each of decision 42's kinds plus a record struct and a nested one:
// Loum.Generators registers them in Loum.Tests.LoumComponents.Register (decisions 42 and 43).
[Fixed]
public struct Speed
{
    public long MilliTilesPerTick;
}

[State]
public struct Hunger
{
    public long Value;

    [Tag]
    public struct Starving; // nested in a component: named Hunger::Starving, a flat name (decision 44)
}

[SharedFixed]
public struct HungerLimits
{
    public long Min;
    public long Max;
}

[SharedState]
public struct FactionMorale
{
    public long Bonus;
}

[Tag]
public struct Asleep;

[State]
public readonly record struct Facing(long X, long Y);

// A field whose name reflection refuses, a word of the game's language: registered as any other,
// left out of the descriptions (decision 360).
[State]
public struct Accented
{
    public int Santé;
}

/// <summary>Holds a component, to test a nested one.</summary>
public static class Wrapper
{
    [State]
    internal struct NestedTimer // nested, internal: reachable
    {
        public int Ticks = 0;

        public NestedTimer() { }
    }
}

/// <summary>
/// The generated registration, end to end: every marked struct is registered with its kind, and
/// each kind behaves as decision 42 says on a real world.
/// </summary>
public class GeneratedComponentsTests
{
#if LOUM_EXPLORER
    [Fact]
    public void A_field_whose_name_reflection_refuses_leaves_the_world_describable_and_able_to_serve()
    {
        using var world = NewWorld();

        LoumComponents.Describe(world); // threw for the whole world, so no sim of this game could serve

        var entity = world.CreateEntity();
        world.Set(entity, new Accented { Santé = 3 });
        Assert.Equal(3, world.Get<Accented>(entity).Santé);
    }
#endif

    private static World NewWorld()
    {
        var world = new World();
        Loum.Tests.LoumComponents.Register(world);
        return world;
    }

    [Fact]
    public void Every_marked_struct_is_registered_with_its_kind()
    {
        using var world = NewWorld();

        Assert.Equal(ComponentKind.Fixed, world.KindOf<Speed>());
        Assert.Equal(ComponentKind.State, world.KindOf<Hunger>());
        Assert.Equal(ComponentKind.SharedFixed, world.KindOf<HungerLimits>());
        Assert.Equal(ComponentKind.SharedState, world.KindOf<FactionMorale>());
        Assert.Equal(ComponentKind.Tag, world.KindOf<Asleep>());
        Assert.Equal(ComponentKind.State, world.KindOf<Wrapper.NestedTimer>());
        Assert.Equal(ComponentKind.State, world.KindOf<Facing>());
        Assert.Equal(ComponentKind.Tag, world.KindOf<Hunger.Starving>()); // in dev builds too: no scope
    }

    [Fact]
    public void A_record_struct_component_holds_its_value()
    {
        using var world = NewWorld();
        var unit = world.CreateEntity();

        world.Set(unit, new Facing(3, -4));

        Assert.Equal(new Facing(3, -4), world.Get<Facing>(unit));
    }

    [Fact]
    public void A_spawned_prefab_keeps_its_list_of_per_unit_components()
    {
        // Flecs keeps building instances with the list a prefab had at its first spawn: a per-unit
        // component added later would never reach them, so it's refused (decision 45).
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Speed { MilliTilesPerTick = 3 });
        world.Spawn(goblin);

        AssertSpawned(() => world.Set(goblin, new Hunger { Value = 5 }));
        AssertSpawned(() => world.Add<Asleep>(goblin));
        AssertSpawned(() => world.Remove<Speed>(goblin));
    }

    [Fact]
    public void A_spawned_prefab_s_values_still_change_for_later_units()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Hunger { Value = 100 });
        var first = world.Spawn(goblin);

        world.Set(goblin, new Hunger { Value = 5 });
        var second = world.Spawn(goblin);

        Assert.Equal(100, world.Get<Hunger>(first).Value); // its own copy
        Assert.Equal(5, world.Get<Hunger>(second).Value); // the prefab's value at its spawn
    }

    [Fact]
    public void A_spawned_prefab_s_shared_components_still_change()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new FactionMorale { Bonus = 1 });
        var unit = world.Spawn(goblin);

        world.SetShared(goblin, new FactionMorale { Bonus = 2 });
        world.Set(goblin, new HungerLimits { Max = 9 }); // a new shared one: read through the prefab

        Assert.Equal(2, world.Get<FactionMorale>(unit).Bonus);
        Assert.Equal(9, world.Get<HungerLimits>(unit).Max);
    }

    [Fact]
    public void A_new_per_unit_pair_on_a_spawned_prefab_is_refused()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        var hunger = world.CreateEntity();
        world.Set(goblin, hunger, new Hunger { Value = 1 });
        world.Spawn(goblin);

        world.Set(goblin, hunger, new Hunger { Value = 2 }); // its value: fine
        AssertSpawned(() => world.Set(goblin, world.CreateEntity(), new Hunger())); // a new pair: refused
    }

    [Fact]
    public void A_base_is_fixed_once_a_prefab_below_it_has_spawned()
    {
        using var world = NewWorld();
        var creature = world.CreatePrefab("units::creature");
        var goblin = world.CreatePrefab("units::goblin", creature);
        world.Spawn(goblin);

        AssertSpawned(() => world.Set(creature, new Speed { MilliTilesPerTick = 1 }));
        world.Set(world.CreatePrefab("units::orc", creature), new Speed { MilliTilesPerTick = 2 }); // a new prefab is open
    }

    [Fact]
    public void A_base_is_fixed_once_a_prefab_is_derived_from_it()
    {
        // Flecs caches a derived prefab's list as it does an instance's: a component added to the
        // base afterwards would reach some derived prefabs and not others, by history.
        using var world = NewWorld();
        var creature = world.CreatePrefab("units::creature");
        world.CreatePrefab("units::goblin", creature);

        AssertSpawned(() => world.Set(creature, new Hunger { Value = 1 }));
    }

    [Fact]
    public void Adding_what_a_spawned_prefab_has_or_removing_what_it_lacks_changes_nothing()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Add<Asleep>(goblin);
        world.Spawn(goblin);

        world.Add<Asleep>(goblin); // already there
        world.Remove<Speed>(goblin); // never there

        Assert.True(world.Has<Asleep>(goblin));
    }

    private static void AssertSpawned(Action action)
    {
        var error = Assert.Throws<LoumNativeException>(action);
        Assert.Contains("has spawned", error.Message);
    }

    [Fact]
    public void The_engine_s_registration_is_internal_and_a_game_s_public()
    {
        // Only Loum.Core calls the engine's own (decision 43); a game's is called by its startup.
        var engine = typeof(World).Assembly.GetType("Loum.LoumComponents");
        Assert.NotNull(engine);
        Assert.False(engine.IsPublic);
        Assert.True(typeof(Loum.Tests.LoumComponents).IsPublic);
    }

    [Fact]
    public void Registering_twice_is_refused()
    {
        using var world = NewWorld();
        Assert.Throws<InvalidOperationException>(() => Loum.Tests.LoumComponents.Register(world));
    }

    [Fact]
    public void Per_unit_kinds_are_copied_and_shared_kinds_inherited()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new Hunger { Value = 100 });
        world.Set(goblin, new HungerLimits { Max = 1_000 });
        var unit = world.Spawn(goblin);

        world.Set(unit, new Hunger { Value = 7 }); // the unit's own copy
        Assert.Equal(100, world.Get<Hunger>(goblin).Value);
        Assert.Equal(1_000, world.Get<HungerLimits>(unit).Max); // read from the prefab
    }

    [Fact]
    public void A_shared_state_changes_on_the_prefab_for_every_unit()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new FactionMorale { Bonus = 0 });
        Span<Entity> units = stackalloc Entity[3];
        world.Spawn(goblin, units);

        world.SetShared(goblin, new FactionMorale { Bonus = 5 });

        foreach (var unit in units)
            Assert.Equal(5, world.Get<FactionMorale>(unit).Bonus);
    }

    [Fact]
    public void Only_a_shared_state_changes_through_SetShared()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");

        var error = Assert.Throws<InvalidOperationException>(() =>
            world.SetShared(goblin, new HungerLimits { Max = 1 })
        );
        Assert.Contains("isn't [SharedState]", error.Message);
        Assert.Throws<InvalidOperationException>(() => world.SetShared(goblin, new Hunger()));
    }

    [Fact]
    public void A_tag_is_added_then_removed()
    {
        using var world = NewWorld();
        var unit = world.CreateEntity();

        world.Add<Asleep>(unit);
        Assert.True(world.Has<Asleep>(unit));
        world.Remove<Asleep>(unit);
        Assert.False(world.Has<Asleep>(unit));
    }

    [Fact]
    public void A_tag_has_no_value_to_set()
    {
        using var world = NewWorld();
        var unit = world.CreateEntity();

        Assert.Throws<LoumNativeException>(() => world.Set(unit, new Asleep()));
    }

    [Fact]
    public void A_component_with_data_is_set_not_added()
    {
        using var world = NewWorld();
        var unit = world.CreateEntity();

        var error = Assert.Throws<InvalidOperationException>(() => world.Add<Hunger>(unit));
        Assert.Contains("set it with its value", error.Message);
    }

    [Fact]
    public void A_shared_state_is_set_on_prefabs_only()
    {
        using var world = NewWorld();
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, new FactionMorale { Bonus = 1 });
        var unit = world.Spawn(goblin);

        // On a unit it would become the unit's own copy, deaf to the prefab's next change.
        var error = Assert.Throws<LoumNativeException>(() => world.SetShared(unit, new FactionMorale { Bonus = 9 }));
        Assert.Contains("not a prefab", error.Message);
    }

    [Fact]
    public void A_tag_matches_in_a_query_like_any_term()
    {
        using var world = NewWorld();
        var awake = world.CreateEntity();
        world.Set(awake, new Hunger());
        var asleep = world.CreateEntity();
        world.Set(asleep, new Hunger());
        world.Add<Asleep>(asleep);

        using var sleepers = world.Query().With<Hunger>().With<Asleep>().Build();
        using var awakeOnes = world.Query().With<Hunger>().Without<Asleep>().Build();

        Assert.Equal(1, sleepers.Count());
        Assert.Equal(1, awakeOnes.Count());
        foreach (var chunk in sleepers)
            Assert.True(chunk.IsSet(1)); // a tag term is set, with no field
    }
}
