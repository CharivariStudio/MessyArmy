using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

/// <summary>
/// A sparse component (decisions 253 and 259): its values and its pairs kept apart from the
/// tables, so an entity taking or losing one moves no row; looked up on its entity, never queried;
/// made sparse once, before anything holds it.
/// </summary>
public sealed class SparseComponentTests
{
    private struct Plain
    {
        public int Value;
    }

    private struct Tally
    {
        public int Count;
    }

    private struct Mark;

    private struct Held
    {
        public int Value;
    }

    private struct Paired
    {
        public int Value;
    }

    private static World NewWorld()
    {
        var world = new World();
        world.Register<Plain>(ComponentKind.State);
        world.Register<Tally>(ComponentKind.Sparse);
        world.Register<Mark>(ComponentKind.Tag);
        world.Register<Held>(ComponentKind.State);
        world.Register<Paired>(ComponentKind.State);
        return world;
    }

    [Fact]
    public void A_sparse_pair_is_set_read_and_removed_and_moves_no_row()
    {
        using var world = NewWorld();
        world.SealComponents();
        var source = world.CreateEntity();
        var a = world.CreateEntity();
        var b = world.CreateEntity();
        world.Set(a, new Plain { Value = 1 });
        world.Set(b, new Plain { Value = 2 });

        world.Set(a, source, new Tally { Count = 3 });

        using var query = world.Query().With<Plain>(Access.Read).Build();
        var chunks = 0;
        foreach (var chunk in query)
            chunks += chunk.Count > 0 ? 1 : 0;
        Assert.Equal(1, chunks); // `a` and `b` still share their table
        Assert.True(world.Has<Tally>(a, source));
        Assert.False(world.Has<Tally>(b, source));
        Assert.Equal(3, world.Get<Tally>(a, source).Count);
        world.Remove<Tally>(a, source);
        Assert.False(world.Has<Tally>(a, source));
    }

    [Fact]
    public void A_sparse_pair_is_read_in_one_call_when_there_and_refused_on_a_dead_entity()
    {
        using var world = NewWorld();
        var source = world.CreateEntity();
        var entity = world.CreateEntity();

        Assert.False(world.TryGet<Tally>(entity, source, out var none));
        Assert.Equal(default, none);

        world.Set(entity, source, new Tally { Count = 3 });
        Assert.True(world.TryGet<Tally>(entity, source, out var tally));
        Assert.Equal(3, tally.Count);

        world.Delete(entity);
        Assert.Throws<LoumNativeException>(() => world.TryGet<Tally>(entity, source, out _));
    }

    [Fact]
    public void A_query_never_names_a_sparse_component()
    {
        using var world = NewWorld();
        world.SealComponents();
        var source = world.CreateEntity();

        Assert.Throws<InvalidOperationException>(() => world.Query().With<Tally>(Access.Read));
        Assert.Throws<InvalidOperationException>(() => world.Query().Optional<Tally>(source, Access.Read));
    }

    [Fact]
    public void The_native_side_makes_a_component_sparse_once_before_anything_holds_it()
    {
        using var world = NewWorld();
        world.SealComponents();
        var holder = world.CreateEntity();
        world.Set(holder, new Plain { Value = 1 });

        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_component_sparse(world.Handle, world.Id<Tally>())); // again: fine
        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_component_sparse(world.Handle, world.Id<Plain>()));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_component_sparse(world.Handle, world.Id<Mark>()));
        Assert.Equal(LoumStatus.UnknownComponent, RawNative.loum_ecs_component_sparse(world.Handle, holder.Id));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_component_sparse(0, world.Id<Tally>()));
    }

    [Fact]
    public void A_component_once_held_stays_in_the_tables_even_with_no_holder_left()
    {
        // Flecs' rule: a table that held it, emptied by a remove, still counts, as for a pair.
        using var world = NewWorld();
        world.SealComponents();
        var entity = world.CreateEntity();
        var target = world.CreateEntity();
        world.Set(entity, new Held { Value = 1 });
        world.Remove<Held>(entity);
        world.Set(entity, target, new Paired { Value = 1 });
        world.Remove<Paired>(entity, target);

        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_component_sparse(world.Handle, world.Id<Held>()));
        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_component_sparse(world.Handle, world.Id<Paired>()));
    }

    [Fact]
    public void A_component_a_live_query_names_stays_in_the_tables()
    {
        using var world = NewWorld();
        world.SealComponents();
        using var query = world.Query().With<Held>(Access.Read).Build();

        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_component_sparse(world.Handle, world.Id<Held>()));
    }

    [Fact]
    public void No_component_is_made_sparse_while_a_loop_runs()
    {
        using var world = NewWorld();
        world.SealComponents();
        world.Set(world.CreateEntity(), new Plain { Value = 1 });
        using var query = world.Query().With<Plain>(Access.Read).Build();
        var status = LoumStatus.Ok;

        foreach (var _ in query)
            status = RawNative.loum_ecs_component_sparse(world.Handle, world.Id<Paired>()); // held by nothing yet

        Assert.Equal(LoumStatus.Iterating, status);
    }

    [Fact]
    public unsafe void The_native_side_refuses_a_sparse_component_as_a_term_or_a_pairs_target()
    {
        using var world = NewWorld();
        world.SealComponents();
        var source = world.CreateEntity();
        LoumStatus New(LoumTerm term)
        {
            ulong query;
            return RawNative.loum_ecs_query_new(world.Handle, &term, 1, 0, &query);
        }

        Assert.Equal(LoumStatus.BadArgument, New(new LoumTerm { First = world.Id<Tally>(), SecondVar = Native.NoVar }));
        Assert.Equal(
            LoumStatus.BadArgument,
            New(
                new LoumTerm
                {
                    First = world.Id<Tally>(),
                    Second = source.Id,
                    SecondVar = Native.NoVar,
                }
            )
        );
        Assert.Equal(
            LoumStatus.BadArgument,
            New(
                new LoumTerm
                {
                    First = world.Id<Mark>(),
                    Second = world.Id<Tally>(),
                    SecondVar = Native.NoVar,
                }
            )
        );
    }
}
