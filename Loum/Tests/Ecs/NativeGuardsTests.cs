using System.Runtime.CompilerServices;
using System.Text;
using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

/// <summary>
/// Calls that used to reach Flecs and crash it or corrupt the world (found by the cpp-reviewer):
/// made-up ids, Flecs' own entities, names that resolve to existing entities, and deleting what
/// a query still uses. Each now comes back as a status, in every build.
/// <para>
/// One status has no test, because no call can provoke it: <c>LOUM_FAILED</c>, which only guards
/// Flecs refusing something our checks let through (no query that passes them is refused: a
/// variable only in a Not term, an Optional one, a Self source, all accepted) and Blosc2 failing
/// otherwise than by running out of memory. <c>LOUM_OUT_OF_MEMORY</c> only a save buffer can
/// provoke (SaveBlockTests): the others asking for it, as a set or a spawn growing the list of a sparse
/// component's targets, ask for what any machine running them has.
/// </para>
/// </summary>
public unsafe class NativeGuardsTests
{
    private struct NeedValue
    {
        public long Value;
    }

    private const ulong Pair = 1UL << 63; // Flecs' id flags, high bits of an id
    private const ulong AutoOverride = 1UL << 62;
    private const ulong Toggle = 1UL << 61;

    [Fact]
    public void Made_up_component_ids_are_refused_not_aborted()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var unit = world.CreateEntity();
        var value = world.Id<NeedValue>();
        NeedValue data = default;
        byte has;

        // Flecs aborts the process on a flag bit over a dead entity, in every build.
        ulong[] ids = [Toggle | 999_999, AutoOverride | 999_999, Toggle | value, Pair | (999_999UL << 32) | 999_998, 0];
        foreach (var id in ids)
        {
            Assert.Equal(
                LoumStatus.UnknownComponent,
                RawNative.loum_ecs_set(world.Handle, unit.Id, id, sizeof(NeedValue), &data)
            );
            Assert.Equal(
                LoumStatus.UnknownComponent,
                RawNative.loum_ecs_get(world.Handle, unit.Id, id, sizeof(NeedValue), &data)
            );
            Assert.Equal(LoumStatus.UnknownComponent, RawNative.loum_ecs_has(world.Handle, unit.Id, id, &has));
            Assert.Equal(LoumStatus.UnknownComponent, RawNative.loum_ecs_remove(world.Handle, unit.Id, id));
            Assert.Equal(LoumStatus.UnknownComponent, RawNative.loum_ecs_add(world.Handle, unit.Id, id));
        }
        Assert.Equal(
            LoumStatus.DeadEntity,
            RawNative.loum_ecs_set(world.Handle, Toggle | unit.Id, value, sizeof(NeedValue), &data)
        );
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
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_is_alive(world.Handle, id, &alive));
            Assert.Equal(0, alive);
            Assert.Equal(LoumStatus.DeadEntity, RawNative.loum_ecs_entity_delete(world.Handle, id));
        }

        world.Register<NeedValue>(ComponentKind.State); // and the world still works
        var unit = world.CreateEntity();
        var value = world.Id<NeedValue>();
        for (ulong id = 1; id < Builtins; id++)
        {
            // Ours (the component and the unit) may get low ids too; everything else is Flecs'.
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_is_alive(world.Handle, id, &alive));
            if (alive != 0)
                continue;
            Assert.Equal(LoumStatus.UnknownComponent, RawNative.loum_ecs_remove(world.Handle, unit.Id, id));
            // Flecs' own traversable relationships (IsA, ChildOf, DependsOn) are never read up nor grouped by.
            Assert.Equal(LoumStatus.BadArgument, NewUpQuery(world, value, id, 0));
            Assert.Equal(LoumStatus.BadArgument, NewUpQuery(world, value, 0, id));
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
        Assert.Equal(LoumStatus.BadArgument, NewRelationship(world, name));
        // and by C# first, in every build: release builds drop names before the native call
        Assert.Throws<ArgumentException>(() => world.CreatePrefab(name));
        Assert.Throws<ArgumentException>(() => world.CreateRelationship(name));
    }

    [Fact]
    public void A_transient_query_walks_as_any_other_and_takes_no_id()
    {
        using var used = new World();
        using var plain = new World();
        foreach (var world in (World[])[used, plain])
        {
            world.Register<NeedValue>(ComponentKind.State);
            world.Set(world.CreateEntity(), new NeedValue());
            world.Delete(world.CreateEntity()); // an id at the head of the free list, for an entity to take
        }

        using (var query = used.Query().With<NeedValue>().BuildTransient())
        {
            var rows = 0;
            foreach (var chunk in query)
                rows += chunk.Count;
            Assert.Equal(1, rows);
            Assert.Equal(1, query.Count());
            var text = query.ToString();
#if LOUM_NAMES
            Assert.Contains("NeedValue", text);
#else
            Assert.NotEmpty(text); // a release build's names are gone
#endif
        }

        Assert.Equal(plain.CreateEntity().Id, used.CreateEntity().Id);
    }

    [Fact]
    public void A_transient_query_is_refused_a_group()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var relationship = world.CreateRelationship("Test::Link");

        Assert.Throws<InvalidOperationException>(() =>
            world.Query().With<NeedValue>().GroupBy(relationship).BuildTransient()
        );
    }

    [Fact]
    public void A_transient_query_keeps_what_it_uses_alive_until_freed()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var query = world.Query().With<NeedValue>().BuildTransient();

        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_entity_delete(world.Handle, world.Id<NeedValue>()));

        query.Dispose();

        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_entity_delete(world.Handle, world.Id<NeedValue>()));
    }

    [Fact]
    public void A_transient_query_is_no_entity_and_freed_is_no_query()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var query = world.Query().With<NeedValue>().BuildTransient();
        var handle = query.Id;

        Assert.Equal(LoumStatus.DeadEntity, RawNative.loum_ecs_entity_delete(world.Handle, handle));
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_is_gone(world.Handle, handle, out var gone));
        Assert.False(gone);

        query.Dispose();

        Assert.Equal(LoumStatus.NotAQuery, RawNative.loum_ecs_query_free(world.Handle, handle));
    }

    [Fact]
    public void A_transient_query_disposed_after_its_world_has_nothing_left_to_free()
    {
        var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var query = world.Query().With<NeedValue>().BuildTransient();
        var handle = world.Handle;
        var id = query.Id;

        world.Dispose(); // it goes with its world

        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_query_free(handle, id)); // nothing a native call could free
        Assert.Null(Record.Exception(query.Dispose)); // so it asks for none, a call to a freed world being refused
    }

    [Fact]
    public void A_transient_query_is_refused_what_any_query_is_and_a_running_loop()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        world.Set(world.CreateEntity(), new NeedValue());
        var term = new LoumTerm { First = world.Id<NeedValue>(), SecondVar = Native.NoVar };
        var without = term;
        without.Oper = Native.OperNot;
        ulong query;

        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new_transient(world.Handle, null, 1, &query));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new_transient(world.Handle, &term, 1, null));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new_transient(world.Handle, &term, 0, &query));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new_transient(world.Handle, &without, 1, &query));
        var dead = term;
        dead.First = 0;
        Assert.Equal(LoumStatus.DeadEntity, RawNative.loum_ecs_query_new_transient(world.Handle, &dead, 1, &query));

        using var running = world.Query().With<NeedValue>().Build();
        var status = LoumStatus.Ok;
        foreach (var _ in running)
        {
            fixed (LoumTerm* terms = new[] { term })
                status = RawNative.loum_ecs_query_new_transient(world.Handle, terms, 1, &query);
        }
        Assert.Equal(LoumStatus.Iterating, status);
    }

    // A term read up `trav` (when not 0), the query grouped by `groupBy`: the raw call, unchecked by C#.
    private static LoumStatus NewUpQuery(World world, ulong component, ulong trav, ulong groupBy)
    {
        var term = new LoumTerm
        {
            First = component,
            SecondVar = Native.NoVar,
            Source = trav == 0 ? Native.SourceDefault : Native.SourceUp,
            Trav = trav,
        };
        ulong query;
        return RawNative.loum_ecs_query_new(world.Handle, &term, 1, groupBy, &query);
    }

    private static LoumStatus NewRelationship(World world, string name)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        ulong relationship;
        fixed (byte* text = bytes)
            return RawNative.loum_ecs_relationship_new(world.Handle, text, bytes.Length, 0, &relationship);
    }

    [Fact]
    public void A_name_already_in_use_is_refused()
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "units::goblin", 0, out var goblin));

        Assert.Equal(LoumStatus.AlreadyExists, NewPrefab(world, "units::goblin", goblin, out _)); // no IsA cycle
        Assert.Equal(LoumStatus.AlreadyExists, NewComponent(world, "units::goblin", out _)); // not made a component
        Assert.Equal(LoumStatus.AlreadyExists, NewRelationship(world, "units::goblin")); // nor a relationship
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "units", 0, out _)); // no scope was made (decision 44)
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "units::orc", goblin, out _));
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "", 0, out _)); // no name: always new
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "", 0, out _));
    }

    [Fact]
    public void A_name_makes_one_entity_and_no_scope()
    {
        // Flat names (decision 44): no entity is made for "units" or "game", so none can become a
        // module, a Singleton or a parent whose delete cascades.
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "units::goblin", 0, out var goblin));
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "game::units::Hp", out var hp));
        Assert.Equal(LoumStatus.Ok, NewPrefab(world, "units::goblin::sword", 0, out var sword)); // just another name
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "game::units::Hp::max", out var max));

        Assert.Equal([goblin, hp, sword, max], OurEntities(world).AsValueEnumerable().Order().ToArray());
    }

    [Fact]
    public void The_native_side_checks_tags_and_adds()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var unit = world.CreateEntity();
        ulong tag;

        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_component_new(world.Handle, null, 0, 0, 8, 0, &tag)); // size 0, alignment 8
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_component_new(world.Handle, null, 0, 0, 0, 0, &tag));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_add(world.Handle, unit.Id, tag));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_add(world.Handle, unit.Id, world.Id<NeedValue>())); // holds data
        Assert.Equal(LoumStatus.UnknownComponent, RawNative.loum_ecs_add(world.Handle, unit.Id, 1UL << 61 | 999));
        Assert.Equal(LoumStatus.DeadEntity, RawNative.loum_ecs_add(world.Handle, 999_999, tag));
        // Only a tag, or a pair whose first is one: not any entity that holds no data.
        var prefab = world.CreatePrefab("units::goblin");
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_add(world.Handle, unit.Id, prefab.Id));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_add(world.Handle, unit.Id, world.CreateEntity().Id));
        ulong tagOnPrefab;
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_pair(world.Handle, tag, prefab.Id, &tagOnPrefab));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_add(world.Handle, unit.Id, tagOnPrefab));
        // An inherited tag (a shared presence) goes on prefabs only, like shared data.
        ulong inherited;
        Assert.Equal(
            LoumStatus.Ok,
            RawNative.loum_ecs_component_new(world.Handle, null, 0, 0, 0, Native.InstantiateInherit, &inherited)
        );
        Assert.Equal(LoumStatus.NotAPrefab, RawNative.loum_ecs_add(world.Handle, unit.Id, inherited));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_add(world.Handle, prefab.Id, inherited));
    }

    [Fact]
    public void A_name_under_a_tag_s_name_leaves_the_tag_a_tag()
    {
        // With scopes, a data component under a tag made Flecs turn the tag into a module, a
        // Singleton, and its next use aborted (debug builds). Flat names (decision 44) end that.
        using var world = new World();
        var unit = world.CreateEntity();
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "Marked", 0, 0, out var tag));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_add(world.Handle, unit.Id, tag));

        Assert.Equal(LoumStatus.Ok, NewComponent(world, "Marked::Data", 8, 8, out _));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_add(world.Handle, world.CreateEntity().Id, tag)); // still a tag
    }

    [Fact]
    public void A_query_needs_a_term_that_must_match()
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "Hp", out var hp));
        var without = new LoumTerm
        {
            First = hp,
            SecondVar = Native.NoVar,
            Oper = 2,
        };
        var optional = new LoumTerm
        {
            First = hp,
            SecondVar = Native.NoVar,
            Oper = 1,
        };
        var both = stackalloc LoumTerm[] { without, optional };
        ulong query;

        // Either would match every entity with no component, Flecs' own included, in the table
        // entity_new grows at once, even during a loop.
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new(world.Handle, &without, 1, 0, &query));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new(world.Handle, &optional, 1, 0, &query));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new(world.Handle, both, 2, 0, &query));
        world.Register<NeedValue>(ComponentKind.State);
        Assert.Throws<LoumNativeException>(() => world.Query().Without<NeedValue>().Build());
    }

    [Fact]
    public void A_prefab_is_a_term_s_target_never_its_component()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var goblin = world.CreatePrefab("units::goblin");
        var term = new LoumTerm { First = goblin.Id, SecondVar = Native.NoVar };
        ulong query;

        // Flecs locks a queried id, and the next spawn of the prefab would abort (debug builds).
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new(world.Handle, &term, 1, 0, &query));
        using var byTarget = world.Query().With<NeedValue>(goblin).Build();
        world.Spawn(goblin);
        world.CreatePrefab("units::goblin_chief", goblin);
    }

    [Fact]
    public void A_query_s_own_entity_holds_nothing()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "", 0, 0, out var tag));
        using var query = world.Query().With<NeedValue>().Build();
        var data = new NeedValue();

        // Data or a tag on it would make the query a row of other queries.
        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_set(world.Handle, query.Id, world.Id<NeedValue>(), sizeof(NeedValue), &data)
        );
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_add(world.Handle, query.Id, tag));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_remove(world.Handle, query.Id, tag));
        Assert.Equal(0, query.Count());
    }

    [Fact]
    public void A_query_is_never_another_query_s_term()
    {
        using var world = new World();
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "Hp", out var hp));
        var first = NewQuery(world, hp);
        var term = new LoumTerm { First = first, SecondVar = Native.NoVar };
        var paired = new LoumTerm
        {
            First = hp,
            Second = first,
            SecondVar = Native.NoVar,
        };
        ulong query;

        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new(world.Handle, &term, 1, 0, &query));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_query_new(world.Handle, &paired, 1, 0, &query));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_query_free(world.Handle, first));
    }

    // Every entity of ours in a small world: C# has no lookup by name, so tests scan the low ids.
    private static List<ulong> OurEntities(World world)
    {
        var ours = new List<ulong>();
        for (ulong id = 1; id < 2_000; id++)
        {
            byte alive;
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_is_alive(world.Handle, id, &alive));
            if (alive != 0)
                ours.Add(id);
        }
        return ours;
    }

    [Fact]
    public void What_a_query_uses_cannot_be_deleted_until_it_is_freed()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var hunger = world.CreateEntity();
        var component = new Entity(world.Id<NeedValue>());
        var first = world.Query().With<NeedValue>(hunger).Build();
        var second = world.Query().With<NeedValue>(hunger).Build();

        AssertInUse(() => world.Delete(hunger));
        AssertInUse(() => world.Delete(component));
        first.Dispose();
        AssertInUse(() => world.Delete(hunger)); // the second still uses it
        world.Delete(new Entity(second.Id)); // deleting a query's entity frees the query
        world.Delete(hunger);
        world.Delete(component);

        Assert.False(world.IsAlive(hunger));
    }

    [Fact]
    public void A_query_freed_inside_a_loop_lets_its_uses_go_once()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var hunger = world.CreateEntity();
        world.Set(world.CreateEntity(), hunger, new NeedValue());
        var query = world.Query().With<NeedValue>(hunger).Build();
        using var other = world.Query().With<NeedValue>(hunger).Build();
        var id = query.Id;

        foreach (var _ in other)
        {
            query.Dispose(); // its delete is deferred
            Assert.Equal(LoumStatus.NotAQuery, RawNative.loum_ecs_query_free(world.Handle, id)); // freed, if not yet deleted
        }

        AssertInUse(() => world.Delete(hunger)); // `other` still counts: the double free didn't uncount it
    }

    private static ulong NewQuery(World world, ulong component)
    {
        var term = new LoumTerm { First = component, SecondVar = Native.NoVar };
        ulong query;
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_query_new(world.Handle, &term, 1, 0, &query));
        return query;
    }

    private static LoumStatus PairOf(World world, ulong first, ulong second)
    {
        ulong pair;
        return RawNative.loum_ecs_pair(world.Handle, first, second, &pair);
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
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "units::Hp", out var hp)); // not used by any query
        Assert.Equal(LoumStatus.Ok, NewComponent(world, "", 0, 0, out var tag)); // a tag, deleted in the loop too
        world.Register<NeedValue>(ComponentKind.State);
        var hunger = world.CreateEntity();
        var unit = world.CreateEntity();
        world.Set(unit, new NeedValue());
        using var query = world.Query().With<NeedValue>().Build();
        long value = 1;

        foreach (var _ in query)
        {
            world.Delete(hunger);
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_entity_delete(world.Handle, hp));
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_entity_delete(world.Handle, tag));
            Assert.True(world.IsAlive(hunger)); // decision 29: until the loop ends

            // Flecs would queue these adds after the deletes, and crash applying them.
            ulong pair;
            Assert.Equal(
                LoumStatus.DeadEntity,
                RawNative.loum_ecs_pair(world.Handle, world.Id<NeedValue>(), hunger.Id, &pair)
            );
            Assert.Equal(
                LoumStatus.DeadEntity,
                RawNative.loum_ecs_set(world.Handle, unit.Id, hp, sizeof(long), &value)
            );
            Assert.Equal(LoumStatus.DeadEntity, RawNative.loum_ecs_remove(world.Handle, unit.Id, hp));
            Assert.Equal(LoumStatus.DeadEntity, RawNative.loum_ecs_add(world.Handle, unit.Id, tag));
        }

        Assert.False(world.IsAlive(hunger));
        Assert.Equal(
            LoumStatus.UnknownComponent,
            RawNative.loum_ecs_set(world.Handle, unit.Id, hp, sizeof(long), &value)
        );
        var thirst = world.CreateEntity();
        world.Set(unit, thirst, new NeedValue { Value = 2 }); // the list was emptied with the loop
        Assert.Equal(2, world.Get<NeedValue>(unit, thirst).Value);
    }

    [Fact]
    public void A_query_is_never_a_component_or_a_pair_target_even_once_freed()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var unit = world.CreateEntity();
        world.Set(unit, new NeedValue());
        var value = world.Id<NeedValue>();
        using var running = world.Query().With<NeedValue>().Build();
        var freed = world.Query().With<NeedValue>().Build();
        var id = freed.Id;
        long data = 1;
        ulong pair;

        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_pair(world.Handle, value, id, &pair));
        foreach (var _ in running)
        {
            freed.Dispose(); // its entity lingers until the loop ends
            Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_pair(world.Handle, value, id, &pair));
            var forged = (1UL << 63) | ((value & 0xFFFF_FFFF) << 32) | (id & 0xFFFF_FFFF); // Flecs' pair layout
            Assert.Equal(
                LoumStatus.UnknownComponent,
                RawNative.loum_ecs_set(world.Handle, unit.Id, forged, sizeof(long), &data)
            );
            Assert.Equal(
                LoumStatus.UnknownComponent,
                RawNative.loum_ecs_set(world.Handle, unit.Id, id, sizeof(long), &data)
            );
        }

        byte alive;
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_is_alive(world.Handle, id, &alive));
        Assert.Equal(0, alive); // deleted for good, not brought back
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
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_entity_new(world.Handle, &entity));
            fixed (byte* data = value)
                Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_set(world.Handle, entity, component, size, data));
        }
        var query = NewQuery(world, component);

        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_begin(world.Handle, query));
        LoumChunk chunk;
        byte more;
        var chunks = 0;
        while (RawNative.loum_ecs_iter_next(world.Handle, query, &chunk, &more) == LoumStatus.Ok && more != 0)
        {
            Assert.Equal(0, chunk.Fields[0] % Native.MaxComponentAlignment);
            chunks++;
        }
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_end(world.Handle, query));
        Assert.True(chunks > 0);
    }

    [Fact]
    public void Every_delete_of_a_loop_is_remembered_whatever_their_order()
    {
        using var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        var unit = world.CreateEntity();
        world.Set(unit, new NeedValue());
        var targets = ValueEnumerable.Range(0, 40).Select(_ => world.CreateEntity()).ToArray();
        using var query = world.Query().With<NeedValue>().Build();
        var value = world.Id<NeedValue>();

        foreach (var _ in query)
        {
            // Descending, then the odd ones again: each insert lands before the ones already kept.
            foreach (var target in targets.AsValueEnumerable().Reverse())
                world.Delete(target);
            foreach (var target in targets.AsValueEnumerable().Where((_, i) => i % 2 == 1))
                world.Delete(target);
            foreach (var target in targets)
                Assert.Equal(LoumStatus.DeadEntity, PairOf(world, value, target.Id));
        }

        Assert.All(targets, target => Assert.False(world.IsAlive(target)));
    }

    [Fact]
    public void A_loop_deletes_at_most_the_world_s_max_pending_deletes()
    {
        using var world = new World(maxPendingDeletes: 2);
        world.Register<NeedValue>(ComponentKind.State);
        var units = new[] { world.CreateEntity(), world.CreateEntity(), world.CreateEntity() };
        foreach (var unit in units)
            world.Set(unit, new NeedValue());
        using var query = world.Query().With<NeedValue>().Build();

        foreach (var _ in query)
        {
            world.Delete(units[0]);
            world.Delete(units[0]); // the same one again doesn't take a second place
            world.Delete(units[1]);
            var error = Assert.Throws<LoumNativeException>(() => world.Delete(units[2]));
            Assert.Contains("after the loop", error.Message);
        }

        world.Delete(units[2]); // fine once the loop ended
        Assert.All(units, unit => Assert.False(world.IsAlive(unit)));
    }

    [Fact]
    public void World_and_component_limits_are_checked()
    {
        ulong handle;
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_world_new(0, -1, &handle));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_world_new(0, Native.MaxPendingDeletes + 1, &handle));

        using var world = new World();
        ulong component;
        Assert.Equal(LoumStatus.BadArgument, NewComponent(world, "", Native.MaxComponentSize + 64, 64, out component));
        Assert.Equal(
            LoumStatus.BadArgument,
            NewComponent(world, "", 256, Native.MaxComponentAlignment * 2, out component)
        );
        Assert.Equal(LoumStatus.BadArgument, NewComponent(world, "", 256, 0, out component));
        Assert.Equal(
            LoumStatus.Ok,
            NewComponent(world, "", Native.MaxComponentSize, Native.MaxComponentAlignment, out component)
        );
    }

    [Fact]
    public void Term_and_chunk_have_the_layout_the_native_side_asserts()
    {
        Assert.Equal(40, sizeof(LoumTerm));
        Assert.Equal(224, sizeof(LoumChunk));
        Assert.Equal(8, Unsafe.SizeOf<Entity>());
    }

    private static LoumStatus NewPrefab(World world, string name, ulong @base, out ulong prefab)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        fixed (byte* text = bytes)
        fixed (ulong* result = &prefab)
        {
            return RawNative.loum_ecs_prefab_new(
                world.Handle,
                bytes.Length == 0 ? null : text,
                bytes.Length,
                @base,
                result
            );
        }
    }

    private static LoumStatus NewComponent(World world, string name, out ulong component) =>
        NewComponent(world, name, 8, 8, out component);

    private static LoumStatus NewComponent(World world, string name, int size, int alignment, out ulong component)
    {
        var bytes = Encoding.UTF8.GetBytes(name);
        fixed (byte* text = bytes)
        fixed (ulong* result = &component)
        {
            return RawNative.loum_ecs_component_new(
                world.Handle,
                bytes.Length == 0 ? null : text,
                bytes.Length,
                size,
                alignment,
                Native.InstantiateOverride,
                result
            );
        }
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
            while ((status = RawNative.loum_ecs_world_new(1, 0, &handle)) == LoumStatus.Ok)
                handles.Add(handle);

            Assert.Equal(LoumStatus.TooManyWorlds, status);
            Assert.InRange(handles.Count, 1, 1024); // fewer if a world another test leaked is still alive
        }
        finally
        {
            foreach (var handle in handles)
                Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_world_free(handle));
        }
    }
}

[CollectionDefinition(nameof(AllWorldSlots), DisableParallelization = true)]
public sealed class AllWorldSlotsCollection;
