using Loum.Ecs;
using Loum.Interop;

namespace Loum.Tests.Ecs;

/// <summary>
/// Iterating a query, one chunk per native call: spans on Flecs' memory for owned terms, one value
/// for shared ones, a variable's value per chunk. One loop per query at a time, and while a loop
/// runs the world's structural changes wait for it to end.
/// </summary>
public class IterationTests
{
    private struct NeedValue { public long Value; }
    private struct NeedLimits { public long Min, Max; }
    private struct Asleep { public int Since; }

    private static World NewWorld(out Entity hunger, out Entity thirst)
    {
        var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        world.Register<NeedLimits>(ComponentKind.SharedTrait);
        world.Register<Asleep>(ComponentKind.State);
        hunger = world.CreateEntity();
        thirst = world.CreateEntity();
        return world;
    }

    // A goblin prefab with both needs, their limits shared, and `count` goblins.
    private static Entity[] Goblins(World world, Entity hunger, Entity thirst, int count)
    {
        var goblin = world.CreatePrefab("units::goblin");
        world.Set(goblin, hunger, new NeedValue { Value = 100 });
        world.Set(goblin, hunger, new NeedLimits { Min = 0, Max = 1_000 });
        world.Set(goblin, thirst, new NeedValue { Value = 200 });
        world.Set(goblin, thirst, new NeedLimits { Min = 0, Max = 2_000 });
        var goblins = new Entity[count];
        world.Spawn(goblin, goblins);
        return goblins;
    }

    private static Query NeedsQuery(World world, out QueryVar need)
    {
        var builder = world.Query();
        need = builder.Var();
        return builder.With<NeedValue>(need, Access.ReadWrite).With<NeedLimits>(need, Access.Read).Build();
    }

    [Fact]
    public void Every_match_comes_once_per_need_with_its_own_limits()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var goblins = Goblins(world, hunger, thirst, 3);
        using var query = NeedsQuery(world, out var need);

        var seen = new List<(Entity Need, long Value, long Max, Entity[] Rows)>();
        foreach (var chunk in query)
        {
            var values = chunk.Field<NeedValue>(0);
            ref readonly var limits = ref chunk.Shared<NeedLimits>(1);
            Assert.Equal(chunk.Count, values.Length);
            seen.Add((chunk.Var(need), values[0].Value, limits.Max, chunk.Entities.ToArray()));
        }

        Assert.Equal(2, seen.Count);   // one table, once per need
        var hungry = Assert.Single(seen, s => s.Need == hunger);
        var thirsty = Assert.Single(seen, s => s.Need == thirst);
        Assert.Equal((100L, 1_000L), (hungry.Value, hungry.Max));
        Assert.Equal((200L, 2_000L), (thirsty.Value, thirsty.Max));
        Assert.Equal(goblins.Order(EntityOrder.Instance), hungry.Rows.Order(EntityOrder.Instance));
    }

    [Fact]
    public void Writes_through_a_span_land_on_the_entities()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var goblins = Goblins(world, hunger, thirst, 4);
        using var query = world.Query().With<NeedValue>(hunger, Access.Write).Build();

        foreach (var chunk in query)
            foreach (ref var value in chunk.Field<NeedValue>(0))
                value.Value -= 1;

        Assert.All(goblins, goblin => Assert.Equal(99, world.Get<NeedValue>(goblin, hunger).Value));
        Assert.Equal(200, world.Get<NeedValue>(goblins[0], thirst).Value);   // the other need untouched
    }

    [Fact]
    public void A_shared_term_is_one_value_from_the_prefab_never_a_field()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 2);
        using var query = world.Query().With<NeedValue>(hunger).With<NeedLimits>(hunger, Access.Read).Build();

        var rows = 0;
        foreach (var chunk in query)
        {
            Assert.Equal(1_000, chunk.Shared<NeedLimits>(1).Max);
            Assert.Throws<InvalidOperationException>(() => Current(query).Field<NeedLimits>(1));
            rows += chunk.Count;
        }

        Assert.Equal(2, rows);
    }

    [Fact]
    public void Shared_on_a_per_unit_term_is_refused()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        using var query = world.Query().With<NeedValue>(hunger).Build();

        foreach (var _ in query)
        {
            var error = Assert.Throws<InvalidOperationException>(() => Current(query).Shared<NeedValue>(0));
            Assert.Contains("owned by these rows", error.Message);
        }
    }

    [Fact]
    public void A_shared_component_is_set_on_prefabs_only()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var goblins = Goblins(world, hunger, thirst, 1);

        // On a unit it would become the unit's own copy, which stops following its prefab.
        var error = Assert.Throws<LoumNativeException>(() => world.Set(goblins[0], hunger, new NeedLimits { Max = 5 }));
        Assert.Contains("not a prefab", error.Message);
    }

    [Fact]
    public void A_term_is_read_as_its_own_type_only()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        using var query = world.Query().With<NeedValue>(hunger).Build();

        foreach (var chunk in query)
        {
            Assert.Throws<InvalidOperationException>(() => Current(query).Field<Asleep>(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => Current(query).IsSet(1));
            Assert.Equal(1, chunk.Count);
        }
    }

    // The loop's current chunk, for a lambda: a chunk is a ref struct, so no lambda can capture one.
    private static Query.Chunk Current(Query query) => new(query);

    [Fact]
    public void An_optional_term_that_did_not_match_is_empty()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var goblins = Goblins(world, hunger, thirst, 2);
        world.Set(goblins[1], new Asleep { Since = 7 });
        using var query = world.Query().With<NeedValue>(hunger).Optional<Asleep>().Build();

        var asleep = new List<int>();
        var awake = 0;
        foreach (var chunk in query)
        {
            if (chunk.IsSet(1)) asleep.AddRange(chunk.Field<Asleep>(1).ToArray().Select(a => a.Since));
            else
            {
                Assert.True(chunk.Field<Asleep>(1).IsEmpty);
                awake += chunk.Count;
            }
        }

        Assert.Equal([7], asleep);
        Assert.Equal(1, awake);
    }

    [Fact]
    public void A_query_runs_one_loop_at_a_time_but_others_may_nest()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 2);
        using var query = world.Query().With<NeedValue>(hunger).Build();
        using var other = world.Query().With<NeedValue>(thirst).Build();

        var inner = 0;
        foreach (var _ in query)
        {
            var error = Assert.Throws<LoumNativeException>(() => Loop(query));
            Assert.Contains("already being iterated", error.Message);
            foreach (var chunk in other) inner += chunk.Count;
        }

        Assert.Equal(2, inner);
    }

    private static void Loop(Query query)
    {
        foreach (var _ in query) { }
    }

    [Fact]
    public void A_world_runs_at_most_its_max_loops_at_once()
    {
        using var world = new World(maxLoops: 2);
        world.Register<NeedValue>(ComponentKind.State);
        world.Register<NeedLimits>(ComponentKind.SharedTrait);
        var hunger = world.CreateEntity();
        var thirst = world.CreateEntity();
        Goblins(world, hunger, thirst, 1);
        using var first = world.Query().With<NeedValue>(hunger).Build();
        using var second = world.Query().With<NeedValue>(thirst).Build();
        using var third = NeedsQuery(world, out _);

        var reached = 0;
        foreach (var _ in first)
            foreach (var __ in second)
            {
                var error = Assert.Throws<LoumNativeException>(() => Loop(third));
                Assert.Contains("too many query loops", error.Message);
                reached++;
            }

        Assert.Equal(1, reached);
        foreach (var _ in first)
            foreach (var __ in third) reached++;   // the slots were freed
        Assert.Equal(3, reached);
    }

    [Fact]
    public unsafe void Max_loops_is_checked()
    {
        ulong handle;
        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_world_new(-1, 0, &handle));
        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_world_new(Native.MaxLoops + 1, 0, &handle));
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_world_new(Native.MaxLoops, 0, &handle));
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_world_free(handle));
    }

    [Fact]
    public void Leaving_a_loop_early_ends_it()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        using var query = NeedsQuery(world, out _);

        foreach (var _ in query) break;
        Assert.Throws<InvalidCastException>(() => Throwing(query));

        var chunks = 0;
        foreach (var _ in query) chunks++;   // neither left it running
        Assert.Equal(2, chunks);
        world.CreatePrefab("units::orc");     // nor the world deferred
    }

    private static void Throwing(Query query)
    {
        foreach (var _ in query) throw new InvalidCastException();
    }

    [Fact]
    public void Structural_changes_wait_for_the_loop_to_end_and_values_do_not()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var goblins = Goblins(world, hunger, thirst, 3);
        using var query = world.Query().With<NeedValue>(hunger).Build();

        foreach (var _ in query)
        {
            world.Set(goblins[0], hunger, new NeedValue { Value = 42 });   // already there: at once
            Assert.Equal(42, world.Get<NeedValue>(goblins[0], hunger).Value);

            world.Set(goblins[0], new Asleep { Since = 3 });               // a new component: queued
            world.Delete(goblins[1]);
            Assert.False(world.Has<Asleep>(goblins[0]));
            Assert.True(world.IsAlive(goblins[1]));
        }

        Assert.Equal(3, world.Get<Asleep>(goblins[0]).Since);
        Assert.False(world.IsAlive(goblins[1]));
        Assert.Equal(2, query.Count());
    }

    [Fact]
    public void Spawning_and_creating_wait_for_the_loop()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        using var query = world.Query().With<NeedValue>(hunger).Build();
        var prefab = world.CreatePrefab("units::orc");

        foreach (var _ in query)
        {
            AssertIterating(() => world.Spawn(prefab));
            AssertIterating(() => world.CreatePrefab("units::troll"));
            AssertIterating(() => world.Query().With<NeedValue>().Build());
            AssertIterating(() => world.Register<long>(ComponentKind.State));
        }

        world.Spawn(prefab);   // fine after it
    }

    private static void AssertIterating(Action action)
    {
        var error = Assert.Throws<LoumNativeException>(action);
        Assert.Contains("being iterated", error.Message);
    }

    [Fact]
    public void Freeing_the_query_inside_its_loop_ends_the_loop()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var goblins = Goblins(world, hunger, thirst, 1);
        var query = world.Query().With<NeedValue>(hunger).Build();

        foreach (var _ in query)
        {
            world.Delete(goblins[0]);
            query.Dispose();
            break;
        }

        Assert.False(world.IsAlive(goblins[0]));   // the queued delete applied
        world.Spawn(world.CreatePrefab("units::orc"));
    }

    [Fact]
    public void Freeing_the_world_inside_a_loop_ends_it()
    {
        var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        var query = world.Query().With<NeedValue>(hunger).Build();

        foreach (var _ in query)
        {
            world.Dispose();
            break;
        }

        Assert.Throws<ObjectDisposedException>(() => Loop(query));
    }

    [Fact]
    public unsafe void The_native_loop_is_checked()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        using var query = world.Query().With<NeedValue>(hunger).Build();
        LoumChunk chunk;
        byte more;
        var handle = world.Handle;

        Assert.Equal(216, sizeof(LoumChunk));
        Assert.Equal(LoumStatus.NotIterating, Native.loum_ecs_iter_next(handle, query.Id, &chunk, &more));
        Assert.Equal(LoumStatus.NotIterating, Native.loum_ecs_iter_end(handle, query.Id));
        Assert.Equal(LoumStatus.NotAQuery, Native.loum_ecs_iter_begin(handle, hunger.Id));

        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_iter_begin(handle, query.Id));
        Assert.Equal(LoumStatus.QueryBusy, Native.loum_ecs_iter_begin(handle, query.Id));
        Assert.Equal(LoumStatus.BadArgument, Native.loum_ecs_iter_next(handle, query.Id, null, &more));
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_iter_next(handle, query.Id, &chunk, &more));
        Assert.Equal((1, 1u, 1u), (chunk.Count, chunk.SetMask, chunk.SelfMask));
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_iter_next(handle, query.Id, &chunk, &more));
        Assert.Equal(0, more);
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_iter_next(handle, query.Id, &chunk, &more));   // still done
        Assert.Equal((0, (byte)0), (chunk.Count, more));
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_iter_end(handle, query.Id));
        Assert.Equal(LoumStatus.NotIterating, Native.loum_ecs_iter_end(handle, query.Id));
    }

    // Entities have no order of their own (by design); tests sort by id to compare sets.
    private sealed class EntityOrder : IComparer<Entity>
    {
        internal static readonly EntityOrder Instance = new();
        public int Compare(Entity a, Entity b) => a.Id.CompareTo(b.Id);
    }
}
