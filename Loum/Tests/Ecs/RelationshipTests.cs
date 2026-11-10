using Loum.Ecs;
using Loum.Interop;
using Loum.Tests.Support;

namespace Loum.Tests.Ecs;

/// <summary>
/// Relationships (decisions 255 and 256): a prefab's pair (relationship, target) copied to each
/// instance at spawn; a query term reading a component up it, one value a chunk, following the
/// target; a query grouped by it, each chunk saying its group, one group visited alone; the
/// chains its pairs make, never looping and never longer than <see cref="Native.MaxChain"/>; and
/// every misuse refused.
/// </summary>
public sealed unsafe class RelationshipTests
{
    private struct View
    {
        public long Bits;
    }

    private struct Health
    {
        public int Value;
    }

    // orc's grunts and elf's scouts, each faction a target of the relationship; a wolf with none.
    private sealed class Fixture : IDisposable
    {
        public readonly World World;
        public readonly Relationship Faction;
        public readonly Entity Orc,
            Elf;
        public readonly Entity[] Grunts = new Entity[3];
        public readonly Entity[] Scouts = new Entity[2];
        public readonly Entity Wolf;
        public readonly WordsComponent Live;

        public Fixture(int maxLoops = Native.DefaultLoops)
        {
            World = new World(maxLoops);
            World.Register<View>(ComponentKind.State);
            World.Register<Health>(ComponentKind.State);
            Live = World.RegisterWords("Tests::Live", 2, ComponentKind.State);
            Faction = World.CreateRelationship("Tests::Faction");
            Orc = World.CreateEntity();
            Elf = World.CreateEntity();
            World.Set(Orc, new View { Bits = 0b01 });
            World.Set(Elf, new View { Bits = 0b10 });
            World.SetWords(Orc, Live, [1, 2]);
            World.SetWords(Elf, Live, [3, 4]);
            var grunt = World.CreatePrefab("units::grunt");
            World.Set(grunt, new Health { Value = 30 });
            World.Add(grunt, Faction, Orc);
            var scout = World.CreatePrefab("units::scout");
            World.Set(scout, new Health { Value = 20 });
            World.Add(scout, Faction, Elf);
            var wolf = World.CreatePrefab("units::wolf");
            World.Set(wolf, new Health { Value = 40 });
            World.Spawn(grunt, Grunts);
            World.Spawn(scout, Scouts);
            Wolf = World.Spawn(wolf);
        }

        public void Dispose() => World.Dispose();
    }

    [Fact]
    public void An_instance_has_its_prefabs_pair_from_its_spawn()
    {
        using var f = new Fixture();

        Assert.True(f.World.Has(f.Grunts[0], f.Faction, f.Orc));
        Assert.False(f.World.Has(f.Grunts[0], f.Faction, f.Elf));
        Assert.False(f.World.Has(f.Wolf, f.Faction, f.Orc));
    }

    [Fact]
    public void A_term_up_a_relationship_reads_the_targets_value_one_a_chunk()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).With<View>(f.Faction).Build();
        var seen = new Dictionary<Entity, long>();

        foreach (var chunk in query)
        {
            var bits = chunk.Shared<View>(1).Bits; // the faction's, not a row's
            foreach (var unit in chunk.Entities)
                seen[unit] = bits;
        }

        Assert.Equal(5, seen.Count); // the wolf has no faction: not matched
        Assert.All(f.Grunts, g => Assert.Equal(0b01, seen[g]));
        Assert.All(f.Scouts, s => Assert.Equal(0b10, seen[s]));
    }

    [Fact]
    public void A_term_up_a_relationship_follows_the_target_when_it_changes()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).With<View>(f.Faction).Build();
        Assert.Equal(0b01, OrcView(query, f));

        f.World.Set(f.Orc, new View { Bits = 0b111 });

        Assert.Equal(0b111, OrcView(query, f)); // the same cached query, the target's new value
    }

    // What the grunts' chunk reads up the faction relationship.
    private static long OrcView(Query query, Fixture f)
    {
        var orc = 0L;
        foreach (var chunk in query)
        {
            if (chunk.Entities.Contains(f.Grunts[0]))
                orc = chunk.Shared<View>(1).Bits;
        }
        return orc;
    }

    [Fact]
    public void A_term_up_a_relationship_only_reads()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Write).With<View>(f.Faction).Build();

        // [out] Health($this), [in] View($this|up Faction): names in dev builds, ids otherwise
        Assert.Matches(@"^\[out\] [^,]+, \[in\] [^,]+\|up [^,]+\)$", query.ToString());
    }

    [Fact]
    public void A_component_of_words_is_read_up_a_relationship()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).With(f.Live, f.Faction).Build();
        var seen = new Dictionary<Entity, ulong[]>();

        foreach (var chunk in query)
        {
            var live = chunk.SharedWords(1, f.Live).ToArray();
            foreach (var unit in chunk.Entities)
                seen[unit] = live;
        }

        Assert.Equal([1UL, 2], seen[f.Grunts[1]]);
        Assert.Equal([3UL, 4], seen[f.Scouts[1]]);
    }

    [Fact]
    public void An_optional_term_up_a_relationship_matches_entities_without_the_pair_too()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).Optional(f.Live, f.Faction).Build();
        var seen = new Dictionary<Entity, ulong[]?>();

        foreach (var chunk in query)
        {
            var live = chunk.IsSet(1) ? chunk.SharedWords(1, f.Live).ToArray() : null;
            foreach (var unit in chunk.Entities)
                seen[unit] = live;
        }

        Assert.Equal(6, seen.Count); // the wolf too
        Assert.Null(seen[f.Wolf]);
        Assert.Equal([1UL, 2], seen[f.Grunts[0]]);
        Assert.Equal([3UL, 4], seen[f.Scouts[0]]);
    }

    [Fact]
    public void An_exclusive_relationship_keeps_one_target_an_entity()
    {
        using var world = new World();
        var faction = world.CreateRelationship("Tests::Faction", RelationshipTraits.Exclusive);
        var friends = world.CreateRelationship("Tests::Friends");
        Entity unit = world.CreateEntity(),
            orc = world.CreateEntity(),
            elf = world.CreateEntity();

        world.Add(unit, faction, orc);
        world.Add(unit, faction, elf); // replaces orc
        world.Add(unit, friends, orc);
        world.Add(unit, friends, elf); // beside orc

        Assert.False(world.Has(unit, faction, orc));
        Assert.True(world.Has(unit, faction, elf));
        Assert.True(world.Has(unit, friends, orc));
        Assert.True(world.Has(unit, friends, elf));
    }

    [Fact]
    public void A_derived_prefabs_own_pair_replaces_its_bases_when_exclusive()
    {
        // Decision 266: a derived prefab gets its base's pair; its own replaces it, and its units
        // copy its own only.
        using var world = new World();
        var type = world.CreateRelationship("Tests::Type", RelationshipTraits.Exclusive);
        var kind = world.CreateRelationship("Tests::Kind");
        Entity orc = world.CreateEntity(),
            grunt = world.CreateEntity();
        var @base = world.CreatePrefab("units::orc");
        world.Add(@base, type, orc);
        world.Add(@base, kind, orc);
        var derived = world.CreatePrefab("units::grunt", @base);
        Assert.True(world.Has(derived, type, orc)); // copied from its base

        world.Add(derived, type, grunt);
        world.Add(derived, kind, grunt);
        var unit = world.Spawn(derived);

        Assert.False(world.Has(derived, type, orc));
        Assert.True(world.Has(derived, type, grunt));
        Assert.False(world.Has(unit, type, orc));
        Assert.True(world.Has(unit, type, grunt));
        Assert.True(world.Has(unit, kind, orc)); // not exclusive: both
        Assert.True(world.Has(unit, kind, grunt));
    }

    [Fact]
    public void An_exclusive_retarget_that_would_loop_back_is_refused_keeping_the_old_target()
    {
        using var world = new World();
        var follows = world.CreateRelationship("Tests::Follows", RelationshipTraits.Exclusive);
        var chain = Chain(world, follows, 2); // chain[2] → chain[1] → chain[0]

        Assert.Equal(LoumStatus.BadArgument, AddLink(world, chain[1], follows, chain[2]));
        Assert.True(world.Has(chain[1], follows, chain[0])); // not removed for the refused one
        Assert.False(world.Has(chain[1], follows, chain[2]));
    }

    [Fact]
    public void A_trait_loum_doesnt_know_is_refused()
    {
        using var world = new World();

        Assert.Throws<ArgumentException>(() => world.CreateRelationship("Tests::Odd", (RelationshipTraits)2));
    }

    [Fact]
    public void A_grouped_querys_chunks_say_their_group()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).GroupBy(f.Faction).Build();
        var groups = new Dictionary<Entity, Entity>();

        foreach (var chunk in query)
        {
            foreach (var unit in chunk.Entities)
                groups[unit] = chunk.Group;
        }

        Assert.All(f.Grunts, g => Assert.Equal(f.Orc, groups[g]));
        Assert.All(f.Scouts, s => Assert.Equal(f.Elf, groups[s]));
        Assert.Equal(Entity.None, groups[f.Wolf]); // no faction: group 0
    }

    [Fact]
    public void One_group_is_visited_alone()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).GroupBy(f.Faction).Build();

        Assert.Equal(Sorted(f.Grunts), Sorted(Units(query, f.Orc)));
        Assert.Equal(Sorted(f.Scouts), Sorted(Units(query, f.Elf)));
    }

    [Fact]
    public void The_group_of_no_target_holds_the_entities_without_a_pair()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).GroupBy(f.Faction).Build();

        Assert.Equal([f.Wolf], Units(query, Entity.None));
    }

    [Fact]
    public void A_group_no_table_is_in_gives_no_chunk()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).GroupBy(f.Faction).Build();

        Assert.Empty(Units(query, f.World.CreateEntity()));
    }

    private static ulong[] Sorted(IEnumerable<Entity> entities) =>
        [.. entities.AsValueEnumerable().Select(static e => e.Id).OrderBy(static id => id)];

    private static List<Entity> Units(Query query, Entity group)
    {
        var units = new List<Entity>();
        foreach (var chunk in query.InGroup(group))
            units.AddRange(chunk.Entities.ToArray());
        return units;
    }

    [Fact]
    public void An_ungrouped_query_has_no_group_to_visit()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).Build();

        Assert.Throws<InvalidOperationException>(() => query.InGroup(f.Orc));
        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_iter_begin_group(f.World.Handle, query.Id, f.Orc.Id));
    }

    [Fact]
    public void A_query_is_grouped_by_one_relationship()
    {
        using var f = new Fixture();
        var other = f.World.CreateRelationship("Tests::Home");

        Assert.Throws<InvalidOperationException>(() =>
            f.World.Query().With<Health>().GroupBy(f.Faction).GroupBy(other)
        );
    }

    [Fact]
    public void A_term_reads_up_a_relationship_only()
    {
        using var f = new Fixture();
        var plain = f.World.CreateEntity();
        var view = f.World.Id<View>();

        Assert.Equal(LoumStatus.BadArgument, NewQuery(f.World, view, Native.SourceUp, trav: 0)); // up, but up what?
        Assert.Equal(LoumStatus.BadArgument, NewQuery(f.World, view, Native.SourceUp, plain.Id)); // not a relationship
        Assert.Equal(LoumStatus.BadArgument, NewQuery(f.World, view, Native.SourceDefault, f.Faction.Entity.Id)); // a relationship, not read up
        Assert.Equal(LoumStatus.Ok, NewQuery(f.World, view, Native.SourceUp, f.Faction.Entity.Id));
    }

    [Fact]
    public void A_query_is_grouped_by_a_relationship_only()
    {
        using var f = new Fixture();
        var health = f.World.Id<Health>();

        Assert.Equal(
            LoumStatus.BadArgument,
            NewQuery(f.World, health, Native.SourceDefault, 0, f.World.CreateEntity().Id)
        );
        Assert.Equal(LoumStatus.Ok, NewQuery(f.World, health, Native.SourceDefault, 0, f.Faction.Entity.Id));
    }

    [Fact]
    public void A_default_relationship_is_refused_before_it_reaches_the_native_side()
    {
        using var f = new Fixture();

        Assert.Throws<ArgumentException>(() => f.World.Query().With<Health>().GroupBy(default));
        Assert.Throws<ArgumentException>(() => f.World.Query().With<Health>().With<View>(default(Relationship)));
    }

    private static LoumStatus NewQuery(World world, ulong first, int source, ulong trav, ulong groupBy = 0) =>
        NewQuery(
            world,
            new LoumTerm
            {
                First = first,
                SecondVar = Native.NoVar,
                Source = source,
                Trav = trav,
            },
            groupBy
        );

    private static LoumStatus NewQuery(World world, LoumTerm term, ulong groupBy)
    {
        ulong query;
        return RawNative.loum_ecs_query_new(world.Handle, &term, 1, groupBy, &query);
    }

    [Fact]
    public void A_grouped_query_has_no_variable()
    {
        using var f = new Fixture();
        var anyFaction = new LoumTerm { First = f.Faction.Entity.Id, SecondVar = 0 }; // (Faction, $v0)

        Assert.Equal(LoumStatus.Ok, NewQuery(f.World, anyFaction, groupBy: 0));
        Assert.Equal(LoumStatus.BadArgument, NewQuery(f.World, anyFaction, f.Faction.Entity.Id)); // Flecs can't group it
    }

    [Fact]
    public void A_grouped_query_with_a_variable_is_refused_before_it_reaches_the_native_side()
    {
        using var f = new Fixture();
        var builder = f.World.Query().With<Health>(Access.Read).GroupBy(f.Faction);
        var need = builder.Var();

        var error = Assert.Throws<InvalidOperationException>(() => builder.With<View>(need, Access.Read).Build());
        Assert.Contains("grouped query has no variable", error.Message);
    }

    [Fact]
    public void Counting_follows_a_target_losing_the_value_read_up()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).With<View>(f.Faction).Build();
        Assert.Equal(5, query.Count());

        f.World.Remove<View>(f.Elf);

        Assert.Equal(3, query.Count()); // no loop in between to rematch the query's tables
    }

    [Fact]
    public void Visiting_one_group_is_refused_as_any_loop()
    {
        using var f = new Fixture(maxLoops: 1);
        using var first = f.World.Query().With<Health>(Access.Read).GroupBy(f.Faction).Build();
        using var second = f.World.Query().With<View>(Access.Read).GroupBy(f.Faction).Build();
        var handle = f.World.Handle;

        Assert.Equal(LoumStatus.NotAQuery, RawNative.loum_ecs_iter_begin_group(handle, f.Orc.Id, f.Orc.Id));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_begin_group(handle, first.Id, f.Orc.Id));
        Assert.Equal(LoumStatus.QueryBusy, RawNative.loum_ecs_iter_begin_group(handle, first.Id, f.Elf.Id));
        Assert.Equal(LoumStatus.TooManyLoops, RawNative.loum_ecs_iter_begin_group(handle, second.Id, f.Orc.Id));
        Assert.Equal(LoumStatus.Ok, RawNative.loum_ecs_iter_end(handle, first.Id));
    }

    [Fact]
    public void A_link_that_would_loop_back_is_refused()
    {
        using var world = new World();
        var follows = world.CreateRelationship("Tests::Follows");
        var chain = Chain(world, follows, 2); // chain[2] → chain[1] → chain[0]

        Assert.Equal(LoumStatus.BadArgument, AddLink(world, chain[0], follows, chain[2]));
        Assert.Equal(LoumStatus.BadArgument, AddLink(world, chain[1], follows, chain[1])); // to itself
        var error = Assert.Throws<LoumNativeException>(() => world.Add(chain[0], follows, chain[2]));
        Assert.Contains("loop back to the entity", error.Message);
        Assert.False(world.Has(chain[0], follows, chain[2]));
        Assert.Equal(LoumStatus.Ok, AddLink(world, chain[2], follows, chain[0])); // a second way up, no loop
    }

    [Fact]
    public void A_relationships_pair_holds_no_data_so_only_add_makes_a_link()
    {
        // Flecs gives a pair whose first isn't a component its target's type: set, or spawn's
        // column, would have made the link unchecked.
        using var f = new Fixture();
        var health = new Entity(f.World.Id<Health>());
        var unit = f.World.CreateEntity();
        var prefab = f.World.CreatePrefab("units::linked");
        var link = f.World.Pair(f.Faction, health);
        var value = new Health { Value = 1 };
        var handle = f.World.Handle;
        ulong spawned;
        f.World.Add(health, f.Faction, unit); // health → unit

        Assert.Equal(LoumStatus.BadArgument, AddLink(f.World, unit, f.Faction, health)); // unit → health → unit
        Assert.Equal(
            LoumStatus.UnknownComponent,
            RawNative.loum_ecs_set(handle, unit.Id, link, sizeof(Health), &value)
        );
        Assert.Equal(
            LoumStatus.UnknownComponent,
            RawNative.loum_ecs_spawn(handle, prefab.Id, 1, &spawned, 1, link, sizeof(Health), &value, sizeof(Health))
        );
        Assert.False(f.World.Has(unit, f.Faction, health));
    }

    [Fact]
    public void A_link_that_would_loop_back_through_a_derived_prefab_is_refused()
    {
        using var world = new World();
        var follows = world.CreateRelationship("Tests::Follows");
        var leader = world.CreateEntity();
        var @base = world.CreatePrefab("units::base");
        world.Add(@base, follows, leader);
        var derived = world.CreatePrefab("units::derived", @base);

        // leader → derived → its base → leader: Flecs walks prefabs' bases with every relationship
        Assert.Equal(LoumStatus.BadArgument, AddLink(world, leader, follows, derived));
    }

    [Fact]
    public void A_chain_is_at_most_max_chain_links_long()
    {
        using var world = new World();
        var follows = world.CreateRelationship("Tests::Follows");
        var chain = Chain(world, follows, Native.MaxChain);

        Assert.Equal(LoumStatus.BadArgument, AddLink(world, world.CreateEntity(), follows, chain[^1])); // one below
        Assert.Equal(LoumStatus.BadArgument, AddLink(world, chain[0], follows, world.CreateEntity())); // one above
    }

    [Fact]
    public void A_pair_a_shaped_spawn_adds_is_a_link_checked_as_an_adds_is()
    {
        using var world = new World();
        var follows = world.CreateRelationship("Tests::Follows");
        var chain = Chain(world, follows, Native.MaxChain);
        var prefab = world.CreatePrefab("units::p");
        LoumStatus SpawnBelow(Entity target)
        {
            ulong unit;
            var pair = world.Pair(follows, target);
            return RawNative.loum_ecs_spawn_shaped(
                world.Handle,
                prefab.Id,
                1,
                &unit,
                1,
                0,
                0,
                null,
                0,
                null,
                0,
                &pair,
                1
            );
        }

        Assert.Equal(LoumStatus.BadArgument, SpawnBelow(chain[^1])); // MaxChain + 1 links
        Assert.Equal(LoumStatus.Ok, SpawnBelow(chain[^2])); // MaxChain
    }

    [Fact]
    public void Joining_two_chains_counts_the_links_above_and_below()
    {
        using var world = new World();
        var follows = world.CreateRelationship("Tests::Follows");
        var lower = Chain(world, follows, 32);
        var upper = Chain(world, follows, Native.MaxChain - 33);
        var higher = Chain(world, follows, Native.MaxChain - 32);

        Assert.Equal(LoumStatus.BadArgument, AddLink(world, lower[0], follows, higher[^1])); // 32 + 1 + 31
        Assert.Equal(LoumStatus.Ok, AddLink(world, lower[0], follows, upper[^1])); // 32 + 1 + 30
    }

    [Fact]
    public void A_link_counts_the_prefabs_bases_and_units_below_the_entity()
    {
        // A template's companion with its units already pointing to it (decision 255's shape).
        using var world = new World();
        var type = world.CreateRelationship("Tests::Type");
        var companion = world.CreateEntity();
        var prefab = world.CreatePrefab("units::p");
        world.Add(prefab, type, companion);
        world.Spawn(Derived(world, prefab, Native.MaxChain - 3)); // 1 + (MaxChain - 3) + 1 links below the companion
        var above = world.CreateEntity();

        Assert.Equal(LoumStatus.Ok, AddLink(world, companion, type, above)); // MaxChain links
        Assert.Equal(LoumStatus.BadArgument, AddLink(world, above, type, world.CreateEntity())); // one more
    }

    [Fact]
    public void A_prefab_has_at_most_max_chain_bases()
    {
        using var world = new World();
        var prefab = Derived(world, world.CreatePrefab("units::p0"), Native.MaxChain);
        ulong next;

        Assert.Equal(LoumStatus.BadArgument, RawNative.loum_ecs_prefab_new(world.Handle, null, 0, prefab.Id, &next));
        var error = Assert.Throws<LoumNativeException>(() => world.CreatePrefab("units::one_too_many", prefab));
        Assert.Contains($"{Native.MaxChain} bases above it", error.Message);
    }

    [Fact]
    public void The_longest_chains_c_sharp_can_make_are_read_up()
    {
        // MaxChain links to a prefab, MaxChain bases below it and the unit: what Flecs must walk.
        using var f = new Fixture();
        var top = Chain(f.World, f.Faction, Native.MaxChain - 1);
        f.World.Set(top[0], new View { Bits = 0b101 });
        var root = f.World.CreatePrefab("units::root");
        f.World.Set(root, new Health { Value = 1 });
        f.World.Add(root, f.Faction, top[^1]);
        var unit = f.World.Spawn(Derived(f.World, root, Native.MaxChain)); // 2 * MaxChain + 1 links above it
        using var query = f.World.Query().With<Health>(Access.Read).With<View>(f.Faction).Build();
        var bits = 0L;

        foreach (var chunk in query)
        {
            if (chunk.Entities.Contains(unit))
                bits = chunk.Shared<View>(1).Bits;
        }

        Assert.Equal(0b101, bits);
    }

    // links + 1 entities, each linked to the one before: [0] the top, [^1] the bottom.
    private static Entity[] Chain(World world, Relationship relationship, int links)
    {
        var chain = new Entity[links + 1];
        chain[0] = world.CreateEntity();
        for (var i = 1; i < chain.Length; i++)
        {
            chain[i] = world.CreateEntity();
            world.Add(chain[i], relationship, chain[i - 1]);
        }
        return chain;
    }

    // A prefab `bases` derivations below `root`.
    private static Entity Derived(World world, Entity root, int bases)
    {
        var prefab = root;
        for (var i = 1; i <= bases; i++)
            prefab = world.CreatePrefab($"units::derived{i}", prefab);
        return prefab;
    }

    private static LoumStatus AddLink(World world, Entity entity, Relationship relationship, Entity target) =>
        RawNative.loum_ecs_add(world.Handle, entity.Id, world.Pair(relationship, target));

    [Fact]
    public void A_link_added_during_a_loop_is_refused_not_deferred()
    {
        using var f = new Fixture();
        using var query = f.World.Query().With<Health>(Access.Read).Build();
        var loner = f.World.CreateEntity();

        foreach (var _ in query)
            Assert.Equal(LoumStatus.Iterating, AddLink(f.World, loner, f.Faction, f.Orc));

        Assert.Equal(LoumStatus.Ok, AddLink(f.World, loner, f.Faction, f.Orc)); // fine after it
    }

    [Fact]
    public void A_relationship_a_query_uses_isnt_deleted()
    {
        using var f = new Fixture();
        var reader = f.World.CreateRelationship("Tests::Reader");
        var grouper = f.World.CreateRelationship("Tests::Grouper");
        using var up = f.World.Query().With<Health>(Access.Read).With<View>(reader).Build();
        using var grouped = f.World.Query().With<Health>(Access.Read).GroupBy(grouper).Build();

        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_entity_delete(f.World.Handle, reader.Entity.Id));
        Assert.Equal(LoumStatus.InUse, RawNative.loum_ecs_entity_delete(f.World.Handle, grouper.Entity.Id));
    }
}
