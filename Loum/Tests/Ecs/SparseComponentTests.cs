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
    public void Every_holder_of_a_sparse_component_is_listed_with_its_value()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var (a, b, c) = (world.CreateEntity(), world.CreateEntity(), world.CreateEntity());
        world.Set(a, new Tally { Count = 1 });
        world.Set(c, new Tally { Count = 3 });
        world.Set(b, b, new Tally { Count = 9 }); // a pair isn't the component itself

        var (holders, values) = world.SparseHolders(world.Id<Tally>(), Entity.None, sizeof(int));

        Assert.Equal(2, holders.Length);
        Assert.Equal(1, ValueOf(holders, values, a));
        Assert.Equal(3, ValueOf(holders, values, c));
    }

    [Fact]
    public void Every_holder_of_a_sparse_pair_is_listed_with_its_value()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var (a, b) = (world.CreateEntity(), world.CreateEntity());
        var (left, right) = (world.CreateEntity(), world.CreateEntity());
        world.Set(a, left, new Tally { Count = 1 });
        world.Set(a, right, new Tally { Count = 2 });
        world.Set(b, right, new Tally { Count = 3 });
        world.Set(b, new Tally { Count = 9 }); // the component itself isn't a pair

        var (holders, values) = world.SparseHolders(world.Id<Tally>(), right, sizeof(int));

        Assert.Equal(2, holders.Length);
        Assert.Equal(2, ValueOf(holders, values, a));
        Assert.Equal(3, ValueOf(holders, values, b));
        Assert.Equal([a.Id], world.SparseHolders(world.Id<Tally>(), left, sizeof(int)).Holders);
    }

    [Fact]
    public void Every_target_a_sparse_pair_was_given_is_known_once()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        world.Register<Plain>(ComponentKind.State);
        var a = world.CreateEntity();
        var (first, second, noted, other) = (
            world.CreateEntity(),
            world.CreateEntity(),
            world.CreateEntity(),
            world.CreateEntity()
        );
        world.Set(a, first, new Tally { Count = 1 });
        world.Set(a, second, new Tally { Count = 2 });
        world.Set(a, first, new Tally { Count = 3 });
        world.NoteSparseTarget<Tally>(noted);
        world.Set(a, other, new Plain { Value = 4 }); // not sparse: not kept

        var targets = world.SparseTargets(world.Id<Tally>());
        Assert.Equal(3, targets.Length);
        Assert.Contains(first, targets);
        Assert.Contains(second, targets);
        Assert.Contains(noted, targets);
        Assert.Throws<LoumNativeException>(() => world.SparseTargets(world.Id<Plain>()));
    }

    [Fact]
    public void A_pair_emptied_leaves_the_holders_of_every_other_listed()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var a = world.CreateEntity();
        var (older, newer) = (world.CreateEntity(), world.CreateEntity());
        world.Set(a, older, new Tally { Count = 1 });
        world.Set(a, newer, new Tally { Count = 2 });

        world.Remove<Tally>(a, newer); // its record stays, empty: Flecs' wildcard walk would stop there

        Assert.Empty(world.SparseHolders(world.Id<Tally>(), newer, sizeof(int)).Holders);
        Assert.Equal([a.Id], world.SparseHolders(world.Id<Tally>(), older, sizeof(int)).Holders);
    }

    [Fact]
    public void A_sparse_component_nothing_holds_has_no_holders()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);

        Assert.Empty(world.SparseHolders(world.Id<Tally>(), Entity.None, sizeof(int)).Holders);
    }

    [Fact]
    public void A_holder_a_remove_took_or_a_delete_took_is_no_more_listed()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var (a, b, c) = (world.CreateEntity(), world.CreateEntity(), world.CreateEntity());
        world.Set(a, new Tally { Count = 1 });
        world.Set(b, new Tally { Count = 2 });
        world.Set(c, new Tally { Count = 3 });

        world.Remove<Tally>(a);
        world.Delete(b);

        Assert.Equal([c.Id], world.SparseHolders(world.Id<Tally>(), Entity.None, sizeof(int)).Holders);
    }

    [Fact]
    public void A_prefab_holding_a_sparse_component_is_a_holder()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var prefab = world.CreatePrefab("Test::Holder");
        world.Set(prefab, new Tally { Count = 5 });

        var (holders, values) = world.SparseHolders(world.Id<Tally>(), Entity.None, sizeof(int));

        Assert.Equal(5, ValueOf(holders, values, prefab));
    }

    [Fact]
    public void A_short_list_says_how_many_there_are_and_writes_no_more()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        world.Set(world.CreateEntity(), new Tally { Count = 1 });
        world.Set(world.CreateEntity(), new Tally { Count = 2 });
        ulong[] holders = [9, 0, 9];
        byte[] values = [9, 9, 9, 9, 0, 0, 0, 0, 9, 9, 9, 9];

        var status = Native.SparseHolders(
            world.Handle,
            world.Id<Tally>(),
            holders.AsSpan(1, 1),
            values.AsSpan(sizeof(int), sizeof(int)),
            sizeof(int),
            out var count
        );

        Assert.Equal((LoumStatus.Ok, 2), (status, count));
        Assert.NotEqual(0UL, holders[1]);
        Assert.True(BitConverter.ToInt32(values, sizeof(int)) is 1 or 2);
        Assert.Equal((9UL, 9UL), (holders[0], holders[2]));
        Assert.Equal([9, 9, 9, 9], values[..sizeof(int)]);
        Assert.Equal([9, 9, 9, 9], values[(2 * sizeof(int))..]);
    }

    private static int ValueOf(ulong[] holders, byte[] values, Entity entity) =>
        BitConverter.ToInt32(values, Array.IndexOf(holders, entity.Id) * sizeof(int));

    [Fact]
    public void Listing_holders_is_refused_what_it_cant_read()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        world.Register<Plain>(ComponentKind.State);
        var tally = world.Id<Tally>();
        unsafe
        {
            int count;
            ulong row;
            var value = 0;
            var handle = world.Handle;
            Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_sparse_holders(0, tally, null, null, 0, 4, 0, &count));
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_sparse_holders(handle, tally, null, null, 0, 4, 0, null)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_sparse_holders(handle, tally, null, null, 0, 4, -1, &count)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_sparse_holders(handle, tally, null, null, -1, 4, 0, &count)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_sparse_holders(handle, tally, null, null, 4, 4, 0, &count)
            ); // a length with no memory behind it
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_sparse_holders(handle, tally, null, &value, 4, 4, 1, &count)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_sparse_holders(handle, tally, &row, null, 4, 4, 1, &count)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_sparse_holders(handle, tally, &row, &value, 3, 4, 1, &count)
            ); // too short for the capacity
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_sparse_holders(handle, tally, null, null, 0, 0, 0, &count)
            );
            Assert.Equal(
                LoumStatus.WrongSize,
                RawNative.loum_ecs_sparse_holders(handle, tally, null, null, 0, 8, 0, &count)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_sparse_holders(handle, world.Id<Plain>(), null, null, 0, 4, 0, &count)
            ); // not sparse
            Assert.Equal(
                LoumStatus.UnknownComponent,
                RawNative.loum_ecs_sparse_holders(handle, ulong.MaxValue, null, null, 0, 4, 0, &count)
            );
            Assert.Equal(
                LoumStatus.UnknownComponent,
                RawNative.loum_ecs_sparse_holders(handle, world.CreateEntity().Id, null, null, 0, 4, 0, &count)
            );
        }
    }

    [Fact]
    public void Listing_holders_is_refused_during_a_loop()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        world.Register<Plain>(ComponentKind.State);
        world.Set(world.CreateEntity(), new Plain());
        using var query = world.Query().With<Plain>().Build();
        var status = LoumStatus.Ok;

        foreach (var _ in query)
        {
            unsafe
            {
                int count;
                status = RawNative.loum_ecs_sparse_holders(
                    world.Handle,
                    world.Id<Tally>(),
                    null,
                    null,
                    0,
                    sizeof(int),
                    0,
                    &count
                );
            }
        }

        Assert.Equal(LoumStatus.Iterating, status);
    }

    private const ulong PairFlag = 1UL << 63;

    private static ulong RawPair(ulong first, ulong second) =>
        PairFlag | ((first & uint.MaxValue) << 32) | (second & uint.MaxValue);

    [Fact]
    public unsafe void Listing_holders_refuses_anything_but_one_sparse_id_of_ours()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        world.Register<Plain>(ComponentKind.State);
        world.Register<Mark>(ComponentKind.Tag);
        var tally = world.Id<Tally>();
        var target = world.CreateEntity();
        var dead = world.CreateEntity();
        var link = world.CreateRelationship("Test::Link");
        world.Set(world.CreateEntity(), dead, new Tally { Count = 1 });
        world.Delete(dead);
        const ulong Wildcard = 270; // Flecs' `*`: alive, and its own
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_is_gone(world.Handle, Wildcard, out var gone));
        Assert.False(gone);
        Assert.False(world.IsAlive(new Entity(Wildcard)));
        LoumStatus Holders(ulong id)
        {
            int count;
            return RawNative.loum_ecs_sparse_holders(world.Handle, id, null, null, 0, sizeof(int), 0, &count);
        }

        Assert.Equal(LoumStatus.Ok, Holders(tally));
        Assert.Equal(LoumStatus.Ok, Holders(RawPair(tally, target.Id)));
        foreach (
            var id in (ulong[])
                [
                    RawPair(tally, Wildcard),
                    RawPair(Wildcard, tally),
                    RawPair(Wildcard, Wildcard),
                    Wildcard,
                    RawPair(tally, 0),
                    RawPair(0, tally),
                    RawPair(world.Id<Mark>(), target.Id), // a tag's pair holds no data
                    RawPair(link.Entity.Id, target.Id), // nor a relationship's
                    RawPair(tally, dead.Id),
                ]
        )
        {
            Assert.Equal(LoumStatus.UnknownComponent, Holders(id));
        }
        Assert.Equal(LoumStatus.BadArgument, Holders(RawPair(world.Id<Plain>(), target.Id))); // not sparse
    }

    [Fact]
    public unsafe void Listing_targets_refuses_what_a_list_cant_be_of_and_a_loop()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        world.Register<Plain>(ComponentKind.State);
        var tally = world.Id<Tally>();
        int count;
        ulong row;
        var entity = world.CreateEntity();
        world.Set(entity, new Plain());

        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_sparse_targets(world.Handle, tally, null, 0, null));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_sparse_targets(world.Handle, tally, null, -1, &count));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_sparse_targets(world.Handle, tally, null, 1, &count));
        Assert.Equal(LoumStatus.UnknownComponent, RawNative.loum_ecs_sparse_targets(world.Handle, 0, &row, 1, &count));
        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_sparse_targets(world.Handle, world.Id<Plain>(), &row, 1, &count)
        );
        using var query = world.Query().With<Plain>().Build();
        var status = LoumStatus.Ok;
        foreach (var _ in query)
            status = RawNative.loum_ecs_sparse_targets(world.Handle, tally, &row, 1, &count);
        Assert.Equal(LoumStatus.Iterating, status);
    }

    [Fact]
    public void Noting_a_target_refuses_what_no_pair_can_be_and_notes_each_once()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        world.Register<Plain>(ComponentKind.State);
        var tally = world.Id<Tally>();
        var target = world.CreateEntity();
        var dead = world.CreateEntity();
        world.Delete(dead);

        Assert.Equal(LoumStatus.UnknownComponent, Native.loum_ecs_sparse_target_note(world.Handle, 0, target.Id));
        Assert.Equal(
            LoumStatus.BadArgument,
            Native.loum_ecs_sparse_target_note(world.Handle, world.Id<Plain>(), target.Id)
        );
        Assert.Equal(LoumStatus.DeadEntity, Native.loum_ecs_sparse_target_note(world.Handle, tally, dead.Id));
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_sparse_target_note(world.Handle, tally, target.Id));
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_sparse_target_note(world.Handle, tally, target.Id));
        Assert.Equal([target], world.SparseTargets(tally));
    }

    [Fact]
    public unsafe void A_component_held_as_a_tags_pairs_target_isnt_made_sparse()
    {
        using var world = new World();
        world.Register<Plain>(ComponentKind.State);
        world.Register<Mark>(ComponentKind.Tag);
        Assert.Equal(
            LoumStatus.Ok,
            Native.loum_ecs_pair(world.Handle, world.Id<Mark>(), world.Id<Plain>(), out var pair)
        );
        var value = 7;
        Assert.Equal(
            LoumStatus.Ok,
            RawNative.loum_ecs_set(world.Handle, world.CreateEntity().Id, pair, sizeof(int), &value)
        );

        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_component_sparse(world.Handle, world.Id<Plain>()));
    }

    [Fact]
    public unsafe void A_tags_pair_over_a_sparse_target_is_refused_since_no_list_would_find_it()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        world.Register<Mark>(ComponentKind.Tag);
        var entity = world.CreateEntity();
        var prefab = world.CreatePrefab("Test::Base");
        Assert.Equal(
            LoumStatus.Ok,
            Native.loum_ecs_pair(world.Handle, world.Id<Mark>(), world.Id<Tally>(), out var pair)
        );
        var value = 7;
        var units = stackalloc ulong[1];

        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_set(world.Handle, entity.Id, pair, sizeof(int), &value)
        );
        Assert.Equal(
            LoumStatus.BadArgument,
            RawNative.loum_ecs_spawn(world.Handle, prefab.Id, 1, units, 1, pair, sizeof(int), &value, sizeof(int))
        );
    }

    [Fact]
    public unsafe void Every_call_a_save_walks_with_refuses_a_world_that_isnt_one()
    {
        var term = default(LoumTerm);
        ulong handle;
        ulong target;
        int count;
        byte gone;

        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_is_gone(0, 1, &gone));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_sparse_targets(0, 1, &target, 1, &count));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_sparse_target_note(0, 1, 2));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_query_new_transient(0, &term, 1, &handle));
        Assert.Equal(LoumStatus.BadWorld, RawNative.loum_ecs_entity_type(0, 1, null, null, null, 0, &count));
    }

    [Fact]
    public void A_target_gone_leaves_the_list()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var target = world.CreateEntity();
        var other = world.CreateEntity();
        world.Set(world.CreateEntity(), target, new Tally { Count = 1 });
        world.Set(world.CreateEntity(), other, new Tally { Count = 2 });

        world.Delete(target);

        Assert.Equal([other], world.SparseTargets(world.Id<Tally>()));
    }

    [Fact]
    public void What_takes_a_dead_targets_index_is_listed_with_no_holders()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var tally = world.Id<Tally>();
        var target = world.CreateEntity();
        var holder = world.CreateEntity();
        world.Set(holder, target, new Tally { Count = 1 });
        world.Delete(target);

        var again = world.CreateEntity();

        Assert.Equal((uint)target.Id, (uint)again.Id); // the same index, its next generation
        Assert.Equal([again], world.SparseTargets(tally));
        Assert.Empty(world.SparseHolders(tally, again, sizeof(int)).Holders);
    }

    [Fact]
    public void A_query_taking_a_dead_targets_index_is_no_target_and_noting_the_index_again_speaks_for_it()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        world.Register<Plain>(ComponentKind.State);
        var tally = world.Id<Tally>();
        var target = world.CreateEntity();
        world.Set(world.CreateEntity(), target, new Tally { Count = 1 });
        world.Delete(target);

        var query = world.Query().With<Plain>().Build(); // its own entity takes the id at the head of the free list
        Assert.Equal((uint)target.Id, (uint)query.Id);
        Assert.Empty(world.SparseTargets(tally)); // a pair can't name a query

        query.Dispose();
        var again = world.CreateEntity();
        Assert.Equal((uint)target.Id, (uint)again.Id);
        Assert.Empty(world.SparseTargets(tally)); // its bit was forgotten with the query
        world.NoteSparseTarget<Tally>(again);
        Assert.Equal([again], world.SparseTargets(tally));
    }

    [Fact]
    public void Targets_across_many_words_are_each_listed_once()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var tally = world.Id<Tally>();
        var targets = new Entity[300];
        for (var i = 0; i < targets.Length; i++)
        {
            targets[i] = world.CreateEntity();
            world.NoteSparseTarget<Tally>(targets[i]);
        }

        var listed = world.SparseTargets(tally);

        Assert.Equal(targets.Length, listed.Length);
        Assert.Equal(targets.Length, new HashSet<Entity>(listed).Count);
        Assert.All(targets, target => Assert.Contains(target, listed));
    }

    [Fact]
    public void Listing_targets_writes_what_fits_and_says_how_many_there_are()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var tally = world.Id<Tally>();
        world.NoteSparseTarget<Tally>(world.CreateEntity());
        world.NoteSparseTarget<Tally>(world.CreateEntity());
        world.NoteSparseTarget<Tally>(world.CreateEntity());
        var room = new ulong[3];

        Assert.Equal(LoumStatus.Ok, Native.SparseTargets(world.Handle, tally, room.AsSpan(0, 2), out var count));

        Assert.Equal(3, count);
        Assert.NotEqual(0UL, room[1]);
        Assert.Equal(0UL, room[2]);
    }

    [Fact]
    public void A_set_of_a_pair_it_owns_keeps_its_target_and_its_value()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var tally = world.Id<Tally>();
        var (holder, target) = (world.CreateEntity(), world.CreateEntity());
        world.Set(holder, target, new Tally { Count = 1 });

        world.Set(holder, target, new Tally { Count = 2 });

        Assert.Equal([target], world.SparseTargets(tally));
        Assert.Equal(2, world.Get<Tally>(holder, target).Count);
    }

    [Fact]
    public unsafe void A_spawns_column_of_a_sparse_pair_notes_its_target()
    {
        using var world = new World();
        world.Register<Tally>(ComponentKind.Sparse);
        var tally = world.Id<Tally>();
        var target = world.CreateEntity();
        var prefab = world.CreatePrefab("Test::Base");
        Assert.Equal(LoumStatus.Ok, Native.loum_ecs_pair(world.Handle, tally, target.Id, out var pair));
        var units = stackalloc ulong[2];
        var values = stackalloc int[2] { 5, 6 };

        var status = RawNative.loum_ecs_spawn(
            world.Handle,
            prefab.Id,
            2,
            units,
            2,
            pair,
            sizeof(int),
            values,
            2 * sizeof(int)
        );

        Assert.Equal(LoumStatus.Ok, status);
        Assert.Equal([target], world.SparseTargets(tally));
        Assert.Equal(2, world.SparseHolders(tally, target, sizeof(int)).Holders.Length);
    }

    [Fact]
    public void An_entitys_type_is_what_it_holds_itself_by_component_pair_and_tag()
    {
        using var world = new World();
        world.Register<Plain>(ComponentKind.State);
        world.Register<Mark>(ComponentKind.Tag);
        world.Register<Tally>(ComponentKind.Sparse);
        var relationship = world.CreateRelationship("Test::Link");
        var target = world.CreateEntity();
        var entity = world.CreateEntity();
        world.Set(entity, new Plain { Value = 1 });
        world.Set(entity, target, new Plain { Value = 2 });
        world.Add<Mark>(entity);
        world.Add(entity, relationship, target);
        world.Set(entity, new Tally { Count = 3 }); // sparse: in no table

        var type = world.TypeOf(entity);

        Assert.Equal(4, type.Length);
        Assert.Contains((world.Id<Plain>(), 0UL, sizeof(int)), type);
        Assert.Contains((world.Id<Plain>(), target.Id, sizeof(int)), type);
        Assert.Contains((world.Id<Mark>(), 0UL, 0), type);
        Assert.Contains((relationship.Entity.Id, target.Id, 0), type);
    }

    [Fact]
    public void An_instances_type_leaves_out_what_it_reads_from_its_prefab_and_flecs_own()
    {
        using var world = new World();
        world.Register<Plain>(ComponentKind.State);
        world.Register<Held>(ComponentKind.SharedFixed);
        var prefab = world.CreatePrefab("Test::Prefab");
        world.Set(prefab, new Plain { Value = 1 });
        world.Set(prefab, new Held { Value = 2 });

        var unit = world.Spawn(prefab);

        Assert.Equal([(world.Id<Plain>(), 0UL, sizeof(int))], world.TypeOf(unit));
        Assert.Contains((world.Id<Held>(), 0UL, sizeof(int)), world.TypeOf(prefab));
    }

    [Fact]
    public void An_entitys_type_is_refused_on_a_dead_entity_and_a_bad_call()
    {
        using var world = new World();
        var entity = world.CreateEntity();
        unsafe
        {
            int count;
            ulong row;
            var size = 0;
            Assert.Equal(
                LoumStatus.BadWorld,
                RawNative.loum_ecs_entity_type(0, entity.Id, null, null, null, 0, &count)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_entity_type(world.Handle, entity.Id, null, null, null, 0, null)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_entity_type(world.Handle, entity.Id, null, null, null, -1, &count)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_entity_type(world.Handle, entity.Id, null, &row, &size, 1, &count)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_entity_type(world.Handle, entity.Id, &row, null, &size, 1, &count)
            );
            Assert.Equal(
                LoumStatus.BadArgument,
                RawNative.loum_ecs_entity_type(world.Handle, entity.Id, &row, &row, null, 1, &count)
            );
            Assert.Equal(
                LoumStatus.Ok,
                RawNative.loum_ecs_entity_type(world.Handle, entity.Id, null, null, null, 0, &count)
            );
            world.Delete(entity);
            Assert.Equal(
                LoumStatus.DeadEntity,
                RawNative.loum_ecs_entity_type(world.Handle, entity.Id, null, null, null, 0, &count)
            );
        }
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
    public void A_sparse_pair_is_read_when_there_and_refused_on_a_dead_entity()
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

    [Fact]
    public unsafe void An_entitys_type_is_refused_during_a_loop()
    {
        using var world = new World();
        world.Register<Plain>(ComponentKind.State);
        var entity = world.CreateEntity();
        world.Set(entity, new Plain());
        using var query = world.Query().With<Plain>().Build();
        var chunks = 0;
        var status = LoumStatus.Ok;

        foreach (var _ in query)
        {
            chunks++;
            int count;
            status = RawNative.loum_ecs_entity_type(world.Handle, entity.Id, null, null, null, 0, &count);
        }

        Assert.Equal(1, chunks);
        Assert.Equal(LoumStatus.Iterating, status);
    }

    [Fact]
    public void An_entitys_type_refuses_spans_of_different_lengths()
    {
        using var world = new World();

        Assert.Throws<ArgumentException>(() =>
            Native.EntityType(world.Handle, 0, new ulong[1], new ulong[2], new int[1], out _)
        );
        Assert.Throws<ArgumentException>(() =>
            Native.EntityType(world.Handle, 0, new ulong[1], new ulong[1], new int[2], out _)
        );
    }

    [Fact]
    public void An_entitys_type_in_too_short_a_list_says_how_many_there_are_and_writes_no_more()
    {
        using var world = new World();
        world.Register<Plain>(ComponentKind.State);
        world.Register<Mark>(ComponentKind.Tag);
        var entity = world.CreateEntity();
        world.Set(entity, new Plain());
        world.Add<Mark>(entity);
        ulong[] firsts = [9, 0, 9];
        ulong[] seconds = [9, 0, 9];
        int[] sizes = [9, 0, 9];

        var status = Native.EntityType(
            world.Handle,
            entity.Id,
            firsts.AsSpan(1, 1),
            seconds.AsSpan(1, 1),
            sizes.AsSpan(1, 1),
            out var count
        );

        Assert.Equal((LoumStatus.Ok, 2), (status, count));
        Assert.NotEqual(0UL, firsts[1]);
        Assert.Equal((9UL, 9UL), (firsts[0], firsts[2]));
        Assert.Equal((9UL, 9UL), (seconds[0], seconds[2]));
        Assert.Equal((9, 9), (sizes[0], sizes[2]));
    }

    [Fact]
    public void Asking_if_an_id_is_gone_tells_a_dead_one_from_what_was_never_one()
    {
        using var world = new World();
        var alive = world.CreateEntity();
        var dead = world.CreateEntity();
        world.Delete(dead);

        Assert.True(Gone(dead.Id));
        Assert.False(Gone(alive.Id));
        Assert.False(Gone(0));
        Assert.False(Gone(1)); // one of Flecs' own, alive
        Assert.False(Gone(0x7FFF_FF00)); // an index never issued: no entity ever had it
        Assert.False(Gone(PairFlag));
        unsafe
        {
            Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_is_gone(world.Handle, alive.Id, null));
        }

        bool Gone(ulong id)
        {
            Assert.Equal(LoumStatus.Ok, Native.loum_ecs_is_gone(world.Handle, id, out var gone));
            return gone;
        }
    }

    [Fact]
    public void An_id_with_a_bit_past_its_index_and_generation_is_never_gone()
    {
        using var world = new World();
        var alive = world.CreateEntity();
        var dead = world.CreateEntity();
        world.Delete(dead);
        const ulong Between = 1UL << 50; // past the generation's 16 bits, under the flags' 8

        Assert.False(Gone(dead.Id | Between));
        Assert.False(Gone(alive.Id | Between));
        // Flecs keeps an index's current generation only, so one it never reached reads as gone: no handle holds one.
        Assert.True(Gone(dead.Id + (5UL << 32)));

        bool Gone(ulong id)
        {
            Assert.Equal(LoumStatus.Ok, Native.loum_ecs_is_gone(world.Handle, id, out var gone));
            return gone;
        }
    }
}
