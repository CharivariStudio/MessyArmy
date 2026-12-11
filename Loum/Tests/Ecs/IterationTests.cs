using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

/// <summary>
/// Iterating a query, one chunk per native call: spans on Flecs' memory for owned terms, one value
/// for shared ones, a variable's value per chunk. One loop per query at a time, and while a loop
/// runs the world's structural changes wait for it to end.
/// </summary>
public class IterationTests
{
    private struct NeedValue
    {
        public long Value;
    }

    private struct NeedLimits
    {
        public long Min;
        public long Max;
    }

    private struct Asleep
    {
        public int Since;
    }

    private static World NewWorld(out Entity hunger, out Entity thirst)
    {
        var world = new World();
        world.Register<NeedValue>(ComponentKind.State);
        world.Register<NeedLimits>(ComponentKind.SharedFixed);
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

        Assert.Equal(2, seen.Count); // one table, once per need
        var hungry = Assert.Single(seen, s => s.Need == hunger);
        var thirsty = Assert.Single(seen, s => s.Need == thirst);
        Assert.Equal((100L, 1_000L), (hungry.Value, hungry.Max));
        Assert.Equal((200L, 2_000L), (thirsty.Value, thirsty.Max));
        Assert.Equal(
            goblins.AsValueEnumerable().Order(EntityOrder.Instance).ToArray(),
            hungry.Rows.AsValueEnumerable().Order(EntityOrder.Instance).ToArray()
        );
    }

    [Fact]
    public void Writes_through_a_span_land_on_the_entities()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var goblins = Goblins(world, hunger, thirst, 4);
        using var query = world.Query().With<NeedValue>(hunger, Access.Write).Build();

        foreach (var chunk in query)
        {
            foreach (ref var value in chunk.Field<NeedValue>(0))
                value.Value -= 1;
        }

        Assert.All(goblins, goblin => Assert.Equal(99, world.Get<NeedValue>(goblin, hunger).Value));
        Assert.Equal(200, world.Get<NeedValue>(goblins[0], thirst).Value); // the other need untouched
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
    private static Query.Chunk Current(Query query) => new(query, query.RunningLoop);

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
            if (chunk.IsSet(1))
            {
                asleep.AddRange(chunk.Field<Asleep>(1).AsValueEnumerable().Select(a => a.Since).ToArray());
            }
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
            foreach (var chunk in other)
                inner += chunk.Count;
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
        world.Register<NeedLimits>(ComponentKind.SharedFixed);
        var hunger = world.CreateEntity();
        var thirst = world.CreateEntity();
        Goblins(world, hunger, thirst, 1);
        using var first = world.Query().With<NeedValue>(hunger).Build();
        using var second = world.Query().With<NeedValue>(thirst).Build();
        using var third = NeedsQuery(world, out _);

        var reached = 0;
        foreach (var _ in first)
        {
            foreach (var __ in second)
            {
                var error = Assert.Throws<LoumNativeException>(() => Loop(third));
                Assert.Contains("too many query loops", error.Message);
                reached++;
            }
        }

        Assert.Equal(1, reached);
        foreach (var _ in first)
        {
            foreach (var __ in third)
                reached++; // the slots were freed
        }

        Assert.Equal(3, reached);
    }

    [Fact]
    public unsafe void Max_loops_is_checked()
    {
        ulong handle;
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_world_new(-1, 0, &handle));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_world_new(Native.MaxLoops + 1, 0, &handle));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_world_new(Native.MaxLoops, 0, &handle));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_world_free(handle));
    }

    [Fact]
    public void Leaving_a_loop_early_ends_it()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        using var query = NeedsQuery(world, out _);

        foreach (var _ in query)
            break;
        Assert.Throws<InvalidCastException>(() => Throwing(query));

        var chunks = 0;
        foreach (var _ in query)
            chunks++; // neither left it running
        Assert.Equal(2, chunks);
        world.CreatePrefab("units::orc"); // nor the world deferred
    }

    private static void Throwing(Query query)
    {
        foreach (var _ in query)
            throw new InvalidCastException();
    }

    [Fact]
    public void Structural_changes_wait_for_the_loop_to_end_and_values_do_not()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var goblins = Goblins(world, hunger, thirst, 3);
        using var query = world.Query().With<NeedValue>(hunger).Build();

        foreach (var _ in query)
        {
            world.Set(goblins[0], hunger, new NeedValue { Value = 42 }); // already there: at once
            Assert.Equal(42, world.Get<NeedValue>(goblins[0], hunger).Value);

            world.Set(goblins[0], new Asleep { Since = 3 }); // a new component: queued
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
            AssertIterating(() => world.CreateRelationship("Tests::Owner"));
            AssertIterating(() => world.Query().With<NeedValue>().Build());
            AssertIterating(() => world.Register<long>(ComponentKind.State));
        }

        world.Spawn(prefab); // fine after it
    }

    private static void AssertIterating(Action action)
    {
        var error = Assert.Throws<LoumNativeException>(action);
        Assert.Contains("being iterated", error.Message);
    }

    [Fact]
    public void Disposing_the_query_inside_its_loop_is_refused()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        var goblins = Goblins(world, hunger, thirst, 1);
        var query = world.Query().With<NeedValue>(hunger).Build();

        foreach (var _ in query)
        {
            world.Delete(goblins[0]);
            var error = Assert.Throws<InvalidOperationException>(query.Dispose);
            Assert.Contains("after the loop", error.Message);
        }

        Assert.False(world.IsAlive(goblins[0])); // the loop ended normally: the queued delete applied
        query.Dispose(); // after the loop: fine
    }

    [Fact]
    public void Disposing_the_world_inside_a_loop_is_refused()
    {
        var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        var query = world.Query().With<NeedValue>(hunger).Build();

        var chunks = 0;
        foreach (var _ in query)
        {
            var error = Assert.Throws<InvalidOperationException>(world.Dispose);
            Assert.Contains("after the loop", error.Message);
            chunks++;
        }

        Assert.Equal(1, chunks); // the refusal was really tried
        world.Dispose(); // after the loop: fine
        Assert.True(world.IsDisposed);
    }

    [Fact]
    public void A_loop_left_by_break_no_longer_holds_the_world()
    {
        var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 2);
        var query = world.Query().With<NeedValue>(hunger).Build();

        foreach (var _ in query)
            break;

        query.Dispose();
        world.Dispose();
        Assert.True(world.IsDisposed);
    }

    [Fact]
    public void A_loop_left_by_an_exception_no_longer_holds_the_world()
    {
        var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 2);
        var query = world.Query().With<NeedValue>(hunger).Build();

        Assert.Throws<TimeoutException>(() =>
        {
            foreach (var _ in query)
                throw new TimeoutException();
        });

        query.Dispose();
        world.Dispose();
        Assert.True(world.IsDisposed);
    }

    [Fact]
    public void A_stale_copy_of_an_enumerator_cant_touch_a_later_loop()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        var query = world.Query().With<NeedValue>(hunger).Build();
        var first = query.GetEnumerator();
        Assert.True(first.MoveNext());
        var copy = first; // a ref struct: copied with its loop number
        first.Dispose(); // the first loop ends

        var chunks = 0;
        foreach (var _ in query)
        {
            Assert.False(TryMoveNext(ref copy)); // a stale copy can't advance this loop
            copy.Dispose(); // nor end it
            Assert.Throws<InvalidOperationException>(query.Dispose); // this loop still holds the query
            chunks++;
        }

        Assert.Equal(1, chunks);
        query.Dispose();
    }

    // A ref struct can't go into Assert.Throws' lambda: false when MoveNext refuses.
    private static bool TryMoveNext(ref Query.Enumerator enumerator)
    {
        try
        {
            enumerator.MoveNext();
            return true;
        }
        catch (InvalidOperationException error) when (error.Message.Contains("loop has ended"))
        {
            return false;
        }
    }

    [Fact]
    public void A_chunk_kept_past_its_loop_refuses_to_be_read()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        using var query = world.Query().With<NeedValue>(hunger).Build();

        Query.Chunk kept = default;
        foreach (var chunk in query)
            kept = chunk; // what LOUM2001 refuses in game code

        Assert.True(Refuses(kept));
        var later = query.GetEnumerator();
        Assert.True(later.MoveNext()); // a later loop of the same query
        Assert.True(Refuses(kept)); // still not the chunk's loop
        later.Dispose();
    }

    [Fact]
    public void Current_before_MoveNext_is_refused()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        using var query = world.Query().With<NeedValue>(hunger).Build();
        var loop = query.GetEnumerator();

        var error = Assert.Throws<InvalidOperationException>(() => CurrentOf(query));
        Assert.Contains("after MoveNext", error.Message);
        loop.Dispose();
    }

    private static int CurrentOf(Query query) => query.GetEnumerator().Current.Count;

    // A ref struct can't go into Assert.Throws' lambda: true when reading the chunk is refused.
    private static bool Refuses(Query.Chunk chunk)
    {
        try
        {
            _ = chunk.Count;
            return false;
        }
        catch (InvalidOperationException error) when (error.Message.Contains("only read inside its loop"))
        {
            return true;
        }
    }

    [Fact]
    public unsafe void Natively_freeing_the_query_or_its_world_still_ends_its_loop()
    {
        // C# refuses both during a loop (decision 55); the C ABI still ends the loop on its own.
        var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        var query = world.Query().With<NeedValue>(hunger).Build();
        var other = world.Query().With<NeedValue>(thirst).Build();
        var handle = world.Handle;

        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_begin(handle, query.Id));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_query_free(handle, query.Id));
        Assert.Equal(LoumStatus.NotAQuery, RawNative.loum_ecs_iter_end(handle, query.Id));

        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_begin(handle, other.Id));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_world_free(handle));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_iter_end(handle, other.Id));
#pragma warning disable CA1816   // another object's finalizer, on purpose: the test freed its world natively
        GC.SuppressFinalize(world); // its handle is already freed
#pragma warning restore CA1816
    }

    [Fact]
    public unsafe void A_chunks_columns_beside_its_terms_come_from_its_table_its_prefab_or_its_types_companion()
    {
        // Decision 511: the goblins' thirst isn't a term, read from their table; their limits from their prefab; a
        // relationship's target's value when they hold neither; nothing for what nobody holds.
        using var world = NewWorld(out var hunger, out var thirst);
        var type = world.CreateRelationship("Test::Type");
        world.Register<Scored>(ComponentKind.Sparse);
        world.Register<Marker>(ComponentKind.Tag);
        var goblins = Goblins(world, hunger, thirst, 3);
        var companion = world.CreateEntity();
        var other = world.CreateEntity();
        var doomed = world.CreateEntity();
        var doomedPair = world.Pair<NeedValue>(doomed);
        world.Set(companion, other, new NeedValue { Value = 7 });
        foreach (var goblin in goblins)
            world.Add(goblin, type, companion);
        using var query = world.Query().With<NeedValue>(hunger).Build();
        var handle = world.Handle;
        ulong[] ids =
        [
            world.Pair<NeedValue>(thirst),
            world.Pair<NeedLimits>(thirst),
            world.Pair<NeedValue>(other),
            world.Pair<NeedLimits>(other),
        ];
        var columns = stackalloc void*[ids.Length];
        var self = stackalloc byte[ids.Length];
        LoumChunk chunk;
        byte more;

        fixed (ulong* id = ids)
        {
            Assert.Equal(
                LoumStatus.NotIterating,
                RawNative.loum_ecs_iter_columns(handle, query.Id, id, ids.Length, 0, columns, self)
            );
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_begin(handle, query.Id));
            Assert.Equal(
                LoumStatus.NotIterating, // no chunk yet
                RawNative.loum_ecs_iter_columns(handle, query.Id, id, ids.Length, 0, columns, self)
            );
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_next(handle, query.Id, &chunk, &more));
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_iter_columns(handle, query.Id, id, -1, 0, columns, self)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_iter_columns(handle, query.Id, id, Native.MaxColumns + 1, 0, columns, self)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_iter_columns(handle, query.Id, null, ids.Length, 0, columns, self)
            );
            Assert.Equal(
                LoumStatus.NotAQuery,
                RawNative.loum_ecs_iter_columns(handle, hunger.Id, id, ids.Length, 0, columns, self)
            );
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_columns(handle, query.Id, null, 0, 0, null, null));
            Assert.Equal(
                LoumStatus.BadArgument, // an entity that isn't a relationship
                RawNative.loum_ecs_iter_columns(handle, query.Id, id, ids.Length, companion.Id, columns, self)
            );
            Refused(LoumStatus.BadArgument, world.Pair(type, companion)); // a relationship's pair: no data
            Refused(LoumStatus.BadArgument, world.Pair<Scored>(other)); // sparse: a value a row, in no table
            Refused(LoumStatus.UnknownComponent, 0);
            Refused(LoumStatus.BadArgument, world.PairOf(world.Id<Marker>(), world.Id<Scored>())); // a tag's pair over a sparse one
            Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_entity_delete(handle, doomed.Id)); // queued: the loop runs
            Refused(LoumStatus.DeadEntity, doomedPair);
            Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_iter_columns(0, query.Id, null, 0, 0, null, null));
            Assert.Equal(
                LoumStatus.Ok,
                RawNative.loum_ecs_iter_columns(handle, query.Id, id, ids.Length, type.Entity.Id, columns, self)
            );
        }

        Assert.Equal((1, 0, 0, 0), (self[0], self[1], self[2], self[3]));
        Assert.Equal(200, ((NeedValue*)columns[0])[2].Value); // the third goblin's own
        Assert.Equal(2_000, ((NeedLimits*)columns[1])->Max); // the prefab's
        Assert.Equal(7, ((NeedValue*)columns[2])->Value); // the companion's
        Assert.True(columns[3] == null); // nobody's
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_next(handle, query.Id, &chunk, &more));
        Assert.Equal(0, more);
        fixed (ulong* id = ids)
        {
            Assert.Equal(
                LoumStatus.NotIterating, // past its last chunk
                RawNative.loum_ecs_iter_columns(handle, query.Id, id, ids.Length, 0, columns, self)
            );
        }
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_end(handle, query.Id));

        // One id, while the loop's chunk is there: refused with `expected`.
        void Refused(LoumStatus expected, ulong bad)
        {
            void* column;
            byte held;
            Assert.Equal(expected, RawNative.loum_ecs_iter_columns(handle, query.Id, &bad, 1, 0, &column, &held));
        }
    }

    // A sparse component (decision 259): a value a row, never one a chunk's columns give.
    private readonly record struct Scored(int Value);

    // A tag, whose pair over a sparse component takes the sparse one's storage.
    private readonly record struct Marker;

    [Fact]
    public unsafe void The_native_loop_is_checked()
    {
        using var world = NewWorld(out var hunger, out var thirst);
        Goblins(world, hunger, thirst, 1);
        using var query = world.Query().With<NeedValue>(hunger).Build();
        LoumChunk chunk;
        byte more;
        var handle = world.Handle;

        Assert.Equal(224, sizeof(LoumChunk));
        Assert.Equal(LoumStatus.NotIterating, RawNative.loum_ecs_iter_next(handle, query.Id, &chunk, &more));
        Assert.Equal(LoumStatus.NotIterating, RawNative.loum_ecs_iter_end(handle, query.Id));
        Assert.Equal(LoumStatus.NotAQuery, RawNative.loum_ecs_iter_begin(handle, hunger.Id));

        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_begin(handle, query.Id));
        Assert.Equal(LoumStatus.QueryBusy, RawNative.loum_ecs_iter_begin(handle, query.Id));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_iter_next(handle, query.Id, null, &more));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_next(handle, query.Id, &chunk, &more));
        Assert.Equal((1, 1u, 1u), (chunk.Count, chunk.SetMask, chunk.SelfMask));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_next(handle, query.Id, &chunk, &more));
        Assert.Equal(0, more);
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_next(handle, query.Id, &chunk, &more)); // still done
        Assert.Equal((0, (byte)0), (chunk.Count, more));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_end(handle, query.Id));
        Assert.Equal(LoumStatus.NotIterating, RawNative.loum_ecs_iter_end(handle, query.Id));
    }

    // Entities have no order of their own (by design); tests sort by id to compare sets.
    private sealed class EntityOrder : IComparer<Entity>
    {
        internal static readonly EntityOrder Instance = new();

        public int Compare(Entity a, Entity b) => a.Id.CompareTo(b.Id);
    }
}
