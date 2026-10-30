using System.Runtime.CompilerServices;
using System.Text;
using Loum.Ecs;
using Loum.Interop;

namespace Loum.Tests.Ecs;

/// <summary>
/// Calls that used to reach Flecs and crash it or corrupt the world (found by the cpp-reviewer):
/// made-up ids, Flecs' own entities, names that resolve to existing entities, and deleting what
/// a query still uses. Each now comes back as a status, in every build.
/// <para>
/// Two statuses have no test, because no call can provoke them: <c>LOUM_OUT_OF_MEMORY</c>, and
/// <c>LOUM_FAILED</c>, which only guards Flecs refusing something our checks let through (no
/// query that passes them is refused: a variable only in a Not term, an Optional one, a Self
/// source, all accepted).
/// </para>
/// </summary>
public unsafe class NativeGuardsTests
{
    private struct NeedValue { public long Value; }

    private const ulong Pair = 1UL << 63;          // Flecs' id flags, high bits of an id
    private const ulong AutoOverride = 1UL << 62;
    private const ulong Toggle = 1UL << 61;

    [Fact]
    public void Made_up_component_ids_are_refused_not_aborted()
    {
        using var world = new World();
        world.Register<NeedValue>(shared: false);
        var unit = world.CreateEntity();
        var value = world.Id<NeedValue>();
        NeedValue data = default;
        byte has;

        // Flecs aborts the process on a flag bit over a dead entity, in every build.
        ulong[] ids = [Toggle | 999_999, AutoOverride | 999_999, Toggle | value, Pair | (999_999UL << 32) | 999_998, 0];
        foreach (var id in ids)
        {
            Assert.Equal(LoumStatus.UnknownComponent, Native.loum_ecs_set(world.Handle, unit.Id, id, sizeof(NeedValue), &data));
            Assert.Equal(LoumStatus.UnknownComponent, Native.loum_ecs_get(world.Handle, unit.Id, id, sizeof(NeedValue), &data));
            Assert.Equal(LoumStatus.UnknownComponent, Native.loum_ecs_has(world.Handle, unit.Id, id, &has));
            Assert.Equal(LoumStatus.UnknownComponent, Native.loum_ecs_remove(world.Handle, unit.Id, id));
        }
        Assert.Equal(LoumStatus.DeadEntity, Native.loum_ecs_set(world.Handle, Toggle | unit.Id, value, sizeof(NeedValue), &data));
    }

    [Fact]
    public void Flecs_own_entities_are_never_reached()
    {
        using var world = new World();
        byte alive;

        // A fresh world holds only Flecs' entities (its tags, components, wildcards): none is ours.
        const ulong Builtins = 2_000;
        for (ulong id = 1; id < Builtins; id++)
        {
            Assert.Equal(LoumStatus.Ok, Native.loum_ecs_is_alive(world.Handle, id, &alive));
            Assert.Equal(0, alive);
            Assert.Equal(LoumStatus.DeadEntity, Native.loum_ecs_entity_delete(world.Handle, id));
        }

        world.Register<NeedValue>(shared: false);   // and the world still works
        var unit = world.CreateEntity();
        for (ulong id = 1; id < Builtins; id++)
        {
            // Ours (the component, the unit, and in dev builds the scopes its name made) may get
            // low ids too; everything else is Flecs'.
            Assert.Equal(LoumStatus.Ok, Native.loum_ecs_is_alive(world.Handle, id, &alive));
            if (alive != 0) continue;
            Assert.Equal(LoumStatus.UnknownComponent, Native.loum_ecs_remove(world.Handle, unit.Id, id));
        }
        world.Set(unit, new NeedValue { Value = 3 });
        Assert.Equal(3, world.Get<NeedValue>(unit).Value);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("_")]
    [InlineData("$")]
    [InlineData("this")]
    [InlineData("#1")]
    [InlineData("units::#1")]
    [InlineData("units.goblin")]
    [InlineData("units:goblin")]
    [InlineData("::goblin")]
    [InlineData("units::")]
    [InlineData("units::::goblin")]
    [InlineData("units::\0x")]
    [InlineData("flecs::Hp")]
    [InlineData("flecs::core::Hp")]
    [InlineData("\\#1")]
    [InlineData("units::\\#1")]
    [InlineData("\\*")]
    [InlineData("a<b>")]
    [InlineData("units goblin")]
    [InlineData("créature")]
    public void Names_that_flecs_would_resolve_are_refused(string name)
    {
        using var world = new World();

        Assert.Equal(LoumStatus.BadArgument, NewPrefab(world, name, 0, out _));
        Assert.Equal(LoumStatus.BadArgument, NewComponent(world, name, out _));
    }

    [Fact]
    public void A_name_already_in_use_is_refused()
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "units::goblin", 0, out var goblin));

        Assert.Equal(LoumStatus.AlreadyExists, NewPrefab(world, "units::goblin", goblin, out _));   // no IsA cycle
        Assert.Equal(LoumStatus.AlreadyExists, NewComponent(world, "units::goblin", out _));       // not made a component
        Assert.Equal(LoumStatus.AlreadyExists, NewPrefab(world, "units", 0, out _));               // the scope the path made
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "units::orc", goblin, out _));
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "", 0, out _));                                // no name: always new
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "", 0, out _));
    }

    [Fact]
    public void Nothing_is_named_under_a_prefab_or_a_component()
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "units::goblin", 0, out _));
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "game::Hp", out _));

        Assert.Equal(LoumStatus.BadArgument, NewPrefab(world, "units::goblin::sword", 0, out _));   // a prefab child
        Assert.Equal(LoumStatus.BadArgument, NewComponent(world, "units::goblin::Hp", out _));
        Assert.Equal(LoumStatus.BadArgument, NewPrefab(world, "game::Hp::max", 0, out _));
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "game::Mana", out _));                       // a plain scope is fine
    }

    [Fact]
    public void Deleting_a_scope_cannot_delete_what_a_query_uses()
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "units::Hp", out var hp));
        var query = NewQuery(world, hp);

        // The only other entity of ours is the scope `units`, which a delete would cascade from.
        var scopes = OurEntities(world).Where(id => id != hp && id != query).ToArray();
        var units = Assert.Single(scopes);
        Assert.Equal(LoumStatus.InUse, Native.loum_ecs_entity_delete(world.Handle, units));

        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_query_free(world.Handle, query));
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_entity_delete(world.Handle, units));
        Assert.DoesNotContain(hp, OurEntities(world));   // gone with its scope
    }

    private static LoumStatus PairOf(World world, ulong first, ulong second)
    {
        ulong pair;
        return Native.loum_ecs_pair(world.Handle, first, second, &pair);
    }

    private static ulong NewQuery(World world, ulong component)
    {
        var term = new LoumTerm { First = component, SecondVar = Native.NoVar };
        ulong query;
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_query_new(world.Handle, &term, 1, &query));
        return query;
    }

    [Fact]
    public void A_component_s_scopes_are_ours_and_flecs_observers_under_them_are_not()
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "game::units::Hp", out var hp));

        // `game`, `game::units` and the component; in debug builds Flecs also puts two observers
        // of its own under `game::units`, which must stay out of reach.
        var ours = OurEntities(world);
        Assert.Equal(3, ours.Count);
        Assert.Contains(hp, ours);

        // Flecs makes the component's scope a Singleton: as a term it would match only itself.
        var refused = ours.Where(id => id != hp).Count(scope =>
        {
            var term = new LoumTerm { First = scope, SecondVar = Native.NoVar };
            ulong query;
            return Native.loum_ecs_query_new(world.Handle, &term, 1, &query) == LoumStatus.BadArgument;
        });
        Assert.True(refused >= 1);
    }

    [Fact]
    public void A_query_needs_a_term_that_must_match()
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "Hp", out var hp));
        var without = new LoumTerm { First = hp, SecondVar = Native.NoVar, Oper = 2 };
        var optional = new LoumTerm { First = hp, SecondVar = Native.NoVar, Oper = 1 };
        var both = stackalloc LoumTerm[] { without, optional };
        ulong query;

        // Either would match every entity with no component, Flecs' own included, in the table
        // entity_new grows at once, even during a loop.
        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_query_new(world.Handle, &without, 1, &query));
        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_query_new(world.Handle, &optional, 1, &query));
        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_query_new(world.Handle, both, 2, &query));
        world.Register<NeedValue>(shared: false);
        Assert.Throws<LoumNativeException>(() => world.Query().Without<NeedValue>().Build());
    }

    [Fact]
    public void A_prefab_is_a_term_s_target_never_its_component()
    {
        using var world = new World();
        world.Register<NeedValue>(shared: false);
        var goblin = world.CreatePrefab("units::goblin");
        var term = new LoumTerm { First = goblin.Id, SecondVar = Native.NoVar };
        ulong query;

        // Flecs locks a queried id, and the next spawn of the prefab would abort (debug builds).
        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_query_new(world.Handle, &term, 1, &query));
        using var byTarget = world.Query().With<NeedValue>(goblin).Build();
        world.Spawn(goblin);
        world.CreatePrefab("units::goblin_chief", goblin);
    }

    [Fact]
    public void A_query_is_never_another_query_s_term()
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "Hp", out var hp));
        var first = NewQuery(world, hp);
        var term = new LoumTerm { First = first, SecondVar = Native.NoVar };
        var paired = new LoumTerm { First = hp, Second = first, SecondVar = Native.NoVar };
        ulong query;

        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_query_new(world.Handle, &term, 1, &query));
        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_query_new(world.Handle, &paired, 1, &query));
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_query_free(world.Handle, first));
    }

    // Every entity of ours in a small world: C# has no lookup by name, so tests scan the low ids.
    private static List<ulong> OurEntities(World world)
    {
        var ours = new List<ulong>();
        for (ulong id = 1; id < 2_000; id++)
        {
            byte alive;
            Assert.Equal(LoumStatus.Ok, Native.loum_ecs_is_alive(world.Handle, id, &alive));
            if (alive != 0) ours.Add(id);
        }
        return ours;
    }

    [Fact]
    public void What_a_query_uses_cannot_be_deleted_until_it_is_freed()
    {
        using var world = new World();
        world.Register<NeedValue>(shared: false);
        var hunger = world.CreateEntity();
        var component = new Entity(world.Id<NeedValue>());
        var first = world.Query().With<NeedValue>(hunger).Build();
        var second = world.Query().With<NeedValue>(hunger).Build();

        AssertInUse(() => world.Delete(hunger));
        AssertInUse(() => world.Delete(component));
        first.Dispose();
        AssertInUse(() => world.Delete(hunger));      // the second still uses it
        world.Delete(new Entity(second.Id));          // deleting a query's entity frees the query
        world.Delete(hunger);
        world.Delete(component);

        Assert.False(world.IsAlive(hunger));
    }

    [Fact]
    public void A_query_freed_inside_a_loop_lets_its_uses_go_once()
    {
        using var world = new World();
        world.Register<NeedValue>(shared: false);
        var hunger = world.CreateEntity();
        world.Set(world.CreateEntity(), hunger, new NeedValue());
        var query = world.Query().With<NeedValue>(hunger).Build();
        using var other = world.Query().With<NeedValue>(hunger).Build();
        var id = query.Id;

        foreach (var _ in other)
        {
            query.Dispose();                                                            // its delete is deferred
            Assert.Equal(LoumStatus.NotAQuery, Native.loum_ecs_query_free(world.Handle, id));   // freed, if not yet deleted
        }

        AssertInUse(() => world.Delete(hunger));   // `other` still counts: the double free didn't uncount it
    }

    private static void AssertInUse(Action action)
    {
        var error = Assert.Throws<LoumNativeException>(action);
        Assert.Contains("a live query uses this entity", error.Message);
    }

    [Fact]
    public void What_a_loop_deleted_is_no_component_or_target_until_the_loop_ends()
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "units::Hp", out var hp));   // not used by any query
        var units = OurEntities(world).Single(id => id != hp);                       // its scope: all else is Flecs'
        world.Register<NeedValue>(shared: false);
        var hunger = world.CreateEntity();
        var unit = world.CreateEntity();
        world.Set(unit, new NeedValue());
        using var query = world.Query().With<NeedValue>().Build();
        long value = 1;

        foreach (var _ in query)
        {
            world.Delete(hunger);
            Assert.Equal(LoumStatus.Ok, Native.loum_ecs_entity_delete(world.Handle, units));   // and Hp under it
            Assert.True(world.IsAlive(hunger));                                                 // decision 29: until the loop ends

            // Flecs would queue these adds after the deletes, and crash applying them.
            ulong pair;
            Assert.Equal(LoumStatus.DeadEntity, Native.loum_ecs_pair(world.Handle, world.Id<NeedValue>(), hunger.Id, &pair));
            Assert.Equal(LoumStatus.DeadEntity, Native.loum_ecs_set(world.Handle, unit.Id, hp, sizeof(long), &value));
            Assert.Equal(LoumStatus.DeadEntity, Native.loum_ecs_remove(world.Handle, unit.Id, hp));
        }

        Assert.False(world.IsAlive(hunger));
        Assert.Equal(LoumStatus.UnknownComponent, Native.loum_ecs_set(world.Handle, unit.Id, hp, sizeof(long), &value));
        var thirst = world.CreateEntity();
        world.Set(unit, thirst, new NeedValue { Value = 2 });   // the list was emptied with the loop
        Assert.Equal(2, world.Get<NeedValue>(unit, thirst).Value);
    }

    [Fact]
    public void A_query_is_never_a_component_or_a_pair_target_even_once_freed()
    {
        using var world = new World();
        world.Register<NeedValue>(shared: false);
        var unit = world.CreateEntity();
        world.Set(unit, new NeedValue());
        var value = world.Id<NeedValue>();
        using var running = world.Query().With<NeedValue>().Build();
        var freed = world.Query().With<NeedValue>().Build();
        var id = freed.Id;
        long data = 1;
        ulong pair;

        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_pair(world.Handle, value, id, &pair));
        foreach (var _ in running)
        {
            freed.Dispose();   // its entity lingers until the loop ends
            Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_pair(world.Handle, value, id, &pair));
            var forged = (1UL << 63) | ((value & 0xFFFF_FFFF) << 32) | (id & 0xFFFF_FFFF);   // Flecs' pair layout
            Assert.Equal(LoumStatus.UnknownComponent, Native.loum_ecs_set(world.Handle, unit.Id, forged, sizeof(long), &data));
            Assert.Equal(LoumStatus.UnknownComponent, Native.loum_ecs_set(world.Handle, unit.Id, id, sizeof(long), &data));
        }

        byte alive;
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_is_alive(world.Handle, id, &alive));
        Assert.Equal(0, alive);   // deleted for good, not brought back
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(48)]
    [InlineData(256)]
    public void Chunk_fields_have_the_component_s_alignment(int size)
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "", size, Native.MaxComponentAlignment, out var component));
        var value = new byte[size];
        for (var i = 0; i < 37; i++)
        {
            ulong entity;
            Assert.Equal(LoumStatus.Ok, Native.loum_ecs_entity_new(world.Handle, &entity));
            fixed (byte* data = value) Assert.Equal(LoumStatus.Ok, Native.loum_ecs_set(world.Handle, entity, component, size, data));
        }
        var query = NewQuery(world, component);

        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_iter_begin(world.Handle, query));
        LoumChunk chunk;
        byte more;
        var chunks = 0;
        while (Native.loum_ecs_iter_next(world.Handle, query, &chunk, &more) == LoumStatus.Ok && more != 0)
        {
            Assert.Equal(0, chunk.Fields[0] % Native.MaxComponentAlignment);
            chunks++;
        }
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_iter_end(world.Handle, query));
        Assert.True(chunks > 0);
    }

    [Fact]
    public void Every_delete_of_a_loop_is_remembered_whatever_their_order()
    {
        using var world = new World();
        world.Register<NeedValue>(shared: false);
        var unit = world.CreateEntity();
        world.Set(unit, new NeedValue());
        var targets = Enumerable.Range(0, 40).Select(_ => world.CreateEntity()).ToArray();
        using var query = world.Query().With<NeedValue>().Build();
        var value = world.Id<NeedValue>();

        foreach (var _ in query)
        {
            // Descending, then the odd ones again: each insert lands before the ones already kept.
            foreach (var target in targets.Reverse()) world.Delete(target);
            foreach (var target in targets.Where((_, i) => i % 2 == 1)) world.Delete(target);
            foreach (var target in targets) Assert.Equal(LoumStatus.DeadEntity, PairOf(world, value, target.Id));
        }

        Assert.All(targets, target => Assert.False(world.IsAlive(target)));
    }

    [Fact]
    public void A_loop_deletes_at_most_the_world_s_max_pending_deletes()
    {
        using var world = new World(maxPendingDeletes: 2);
        world.Register<NeedValue>(shared: false);
        var units = new[] { world.CreateEntity(), world.CreateEntity(), world.CreateEntity() };
        foreach (var unit in units) world.Set(unit, new NeedValue());
        using var query = world.Query().With<NeedValue>().Build();

        foreach (var _ in query)
        {
            world.Delete(units[0]);
            world.Delete(units[0]);   // the same one again doesn't take a second place
            world.Delete(units[1]);
            var error = Assert.Throws<LoumNativeException>(() => world.Delete(units[2]));
            Assert.Contains("after the loop", error.Message);
        }

        world.Delete(units[2]);   // fine once the loop ended
        Assert.All(units, unit => Assert.False(world.IsAlive(unit)));
    }

    [Fact]
    public void World_and_component_limits_are_checked()
    {
        ulong handle;
        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_world_new(0, -1, &handle));
        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_world_new(0, Native.MaxPendingDeletes + 1, &handle));

        using var world = new World();
        ulong component;
        Assert.Equal(LoumStatus.BadArgument, NewComponent(world, "", Native.MaxComponentSize + 64, 64, out component));
        Assert.Equal(LoumStatus.BadArgument, NewComponent(world, "", 256, Native.MaxComponentAlignment * 2, out component));
        Assert.Equal(LoumStatus.BadArgument, NewComponent(world, "", 256, 0, out component));
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "", Native.MaxComponentSize, Native.MaxComponentAlignment, out component));
    }

    [Fact]
    public void Term_and_chunk_have_the_layout_the_native_side_asserts()
    {
        Assert.Equal(32, sizeof(LoumTerm));
        Assert.Equal(216, sizeof(LoumChunk));
        Assert.Equal(8, Unsafe.SizeOf<Entity>());
    }

    private static LoumStatus NewPrefab(World world, string name, ulong @base, out ulong prefab)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        fixed (byte* text = bytes)
        fixed (ulong* result = &prefab)
            return Native.loum_ecs_prefab_new(world.Handle, bytes.Length == 0 ? null : text, bytes.Length, @base, result);
    }

    private static LoumStatus NewComponent(World world, string name, out ulong component) =>
        NewComponent(world, name, 8, 8, out component);

    private static LoumStatus NewComponent(World world, string name, int size, int alignment, out ulong component)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        fixed (byte* text = bytes)
        fixed (ulong* result = &component)
            return Native.loum_ecs_component_new(world.Handle, bytes.Length == 0 ? null : text, bytes.Length, size,
                alignment, Native.InstantiateOverride, result);
    }
}

/// <summary>
/// Filling every world slot. Alone in its collection, so no other test is creating worlds at the
/// same time.
/// </summary>
[Collection(nameof(AllWorldSlots))]
public unsafe class AllWorldSlots
{
    [Fact]
    public void The_registry_refuses_a_world_past_its_capacity()
    {
        var handles = new List<ulong>();
        try
        {
            ulong handle;
            LoumStatus status;
            while ((status = Native.loum_ecs_world_new(1, 0, &handle)) == LoumStatus.Ok) handles.Add(handle);

            Assert.Equal(LoumStatus.TooManyWorlds, status);
            Assert.InRange(handles.Count, 1, 1024);   // fewer if a world another test leaked is still alive
        }
        finally
        {
            foreach (var handle in handles) Assert.Equal(LoumStatus.Ok, Native.loum_ecs_world_free(handle));
        }
    }
}

[CollectionDefinition(nameof(AllWorldSlots), DisableParallelization = true)]
public sealed class AllWorldSlotsCollection;
