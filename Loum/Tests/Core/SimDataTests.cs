using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;
using Loum.Tests.Ecs;

namespace Loum.Tests.Core;

/// <summary>
/// A sim made from the data and its start (decisions 69, 73, 104 to 112): prefabs in <c>is</c>
/// chains, each trait declared in C# baked on its entry's prefab, one entity per need, the start spawned.
/// </summary>
public sealed class SimDataTests
{
    internal const string Units = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { mobile: { speed: 2 } } }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          types:
            grunt:
              is: orc
              traits:
                needs:
                  hunger: { start: 80 }
                  thirst: { start: 100 }
            shaman: { is: orc, traits: { needs: { hunger: { start: 50 } } } }
        """;

    private readonly GameData _data = TestSims.Load(Units);

    private Id<UnitEntry> Unit(string key) => _data.Find<UnitEntry>(key);

    private TraitKey<NeedData> Need(string key)
    {
        foreach (var unit in _data.Entries<UnitEntry>())
        {
            foreach (var (need, _) in unit.Traits.Keyed<NeedData>())
            {
                if (_data.Key(need) == key)
                    return need;
            }
        }

        throw new InvalidOperationException($"No unit has the need {key}.");
    }

    // The spawned units, each with its speed: every unit has one, through its family.
    private static List<Entity> Instances(Sim sim)
    {
        var builder = sim.World.Query();
        using var query = builder.With<Speed>(Access.Read).Build();
        var found = new List<Entity>();
        foreach (var chunk in query)
            found.AddRange(chunk.Entities);
        return found;
    }

    // Each unit's SimId, with whether it's a grunt (only grunts have thirst), sorted by SimId.
    private static (long Id, bool Grunt)[] SimIds(Sim sim, TraitKey<NeedData> thirst)
    {
        var key = sim.Content.KeyOf(thirst);
        var found = new List<(long, bool)>();
        foreach (var unit in Instances(sim))
            found.Add((sim.World.Get<SimId>(unit).Value, sim.World.Has<Hunger>(unit, key)));
        return found.AsValueEnumerable().OrderBy(static pair => pair.Item1).ToArray();
    }

    [Fact]
    public void Each_spawned_unit_gets_the_next_SimId_in_the_starts_order()
    {
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 3).Spawn(Unit("shaman"), 2));

        Assert.Equal([(1L, true), (2L, true), (3L, true), (4L, false), (5L, false)], SimIds(sim, Need("thirst")));
        Assert.False(sim.World.Has<SimId>(sim.Content.PrefabOf(Unit("grunt")))); // a prefab is data: no id
    }

    [Fact]
    public void SimIds_run_on_across_the_spawns_batches()
    {
        // More grunts than one batch of the spawn holds (4,096), then shamans after them.
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 5_000).Spawn(Unit("shaman"), 2));

        var ids = SimIds(sim, Need("thirst"));

        Assert.Equal(
            ValueEnumerable.Range(1, 5_002).Select(static id => (long)id).ToArray(),
            ids.AsValueEnumerable().Select(static pair => pair.Id).ToArray()
        );
        Assert.All(ids.AsSpan(0, 5_000).ToArray(), static pair => Assert.True(pair.Grunt));
        Assert.All(ids.AsSpan(5_000).ToArray(), static pair => Assert.False(pair.Grunt));
    }

    [Fact]
    public void SimIds_rise_in_spawn_order_within_each_batch()
    {
        // One prefab, one table: its rows are the units in the order they were made.
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 5_000));

        var ids = Instances(sim).AsValueEnumerable().Select(unit => sim.World.Get<SimId>(unit).Value).ToArray();

        Assert.Equal(ValueEnumerable.Range(1, 5_000).Select(static id => (long)id).ToArray(), ids); // unsorted
    }

    [Fact]
    public void SimIds_dont_depend_on_the_seed()
    {
        using var one = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 3).Spawn(Unit("shaman"), 2));
        using var other = new Sim(2, _data, SimStart.Empty.Spawn(Unit("grunt"), 3).Spawn(Unit("shaman"), 2));

        // Each unit, in the world's order, with its id: the same entities get the same ids.
        static (Entity, long)[] Pairs(Sim sim) =>
            Instances(sim).AsValueEnumerable().Select(unit => (unit, sim.World.Get<SimId>(unit).Value)).ToArray();

        Assert.Equal(Pairs(one), Pairs(other));
    }

    [Fact]
    public void A_SimId_orders_by_spawn()
    {
        var first = new SimId(1);
        var second = new SimId(2);
        var again = new SimId(1);

        Assert.True(first < second && second > first && first <= again && again >= first);
        Assert.False(second < first || first > second || second <= first || first >= second);
        Assert.True(first.CompareTo(second) < 0);
        Assert.True(second.CompareTo(first) > 0);
        Assert.Equal(0, first.CompareTo(again));
    }

    [Fact]
    public void The_start_is_spawned_from_the_prefabs_of_its_entries()
    {
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 3).Spawn(Unit("shaman"), 2));
        var thirst = sim.Content.KeyOf(Need("thirst"));

        var units = Instances(sim);

        Assert.Equal(5, units.Count);
        Assert.Equal(3, units.AsValueEnumerable().Count(unit => sim.World.Has<Hunger>(unit, thirst)));
    }

    [Fact]
    public void Each_unit_gets_its_own_copy_of_a_need_value_from_the_data()
    {
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 2));
        var hunger = sim.Content.KeyOf(Need("hunger"));
        var units = Instances(sim);

        sim.World.Set(units[0], hunger, new Hunger { Value = 1 });

        Assert.Equal(8_000, sim.World.Get<Hunger>(units[1], hunger).Value); // 80 %, in basis points
        Assert.Equal(10_000, sim.World.Get<HungerLimits>(units[1], hunger).Max);
    }

    [Fact]
    public void A_trait_on_a_family_reaches_every_unit_below_it_through_IsA()
    {
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("shaman"), 1));

        var shaman = Assert.Single(Instances(sim));

        Assert.Equal(2, sim.World.Get<Speed>(shaman).MilliTilesPerTick); // brute → orc → shaman → the unit
        Assert.True(sim.World.Has<Speed>(sim.Content.PrefabOf(_data.Find<FactionEntry>("orc"))));
    }

    [Fact]
    public void Each_need_key_is_one_entity_shared_by_every_unit()
    {
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 1).Spawn(Unit("shaman"), 1));
        var hunger = sim.Content.KeyOf(Need("hunger"));

        Assert.All(Instances(sim), unit => Assert.True(sim.World.Has<Hunger>(unit, hunger)));
        Assert.NotEqual(hunger, sim.Content.KeyOf(Need("thirst")));
    }

    [Fact]
    public void An_empty_start_spawns_nothing()
    {
        using var sim = new Sim(1, _data, SimStart.Empty);

        Assert.Empty(Instances(sim));
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(int.MaxValue + 1L)]
    public void A_start_spawns_at_least_one_and_at_most_int_max(long count)
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => SimStart.Empty.Spawn(Unit("grunt"), count));

        Assert.StartsWith($"A start spawns 1 to {int.MaxValue} of a `units` entry.", error.Message);
    }

    [Fact]
    public void A_start_from_another_load_of_the_data_is_refused()
    {
        var other = TestSims.Load(Units).Find<UnitEntry>("grunt");

        var error = Assert.Throws<ArgumentException>(() => new Sim(1, _data, SimStart.Empty.Spawn(other, 1)));

        Assert.StartsWith("The start names a `units` entry from another load of the data", error.Message);
    }

    [Fact]
    public void A_key_from_another_load_of_the_data_is_refused()
    {
        var other = TestSims.Load(Units);
        TraitKey<NeedData>? hunger = null;
        foreach (var (need, _) in other.Entry(other.Find<UnitEntry>("grunt")).Traits.Keyed<NeedData>())
        {
            if (other.Key(need) == "hunger")
                hunger = need;
        }

        Assert.NotNull(hunger);
        using var sim = new Sim(1, _data, SimStart.Empty);

        Assert.Throws<InvalidOperationException>(() => sim.Content.KeyOf(hunger));
        Assert.Throws<InvalidOperationException>(() => _data.Key(hunger));
    }

    [Fact]
    public void A_TraitBake_writes_only_during_its_Bake()
    {
        using var sim = TestSims.New();
        var bake = new TraitBake(sim.World, TestSims.Minimal);

        var error = Assert.Throws<InvalidOperationException>(() => bake.Set(new Speed()));

        Assert.StartsWith("A TraitBake writes only during the Bake call", error.Message);
    }

    // Decision 508's bakes: `mobile` and `banner`, two traits, each setting `Speed` to `speed`.
    private static void Mobile(TraitBake bake, long speed) =>
        bake.Run(
            (in MobileData _, TraitBake b) => b.Set(new Speed { MilliTilesPerTick = speed }),
            default,
            Entity.None
        );

    private static void Banner(TraitBake bake, long speed) =>
        bake.Run(
            (in BannerData _, TraitBake b) => b.Set(new Speed { MilliTilesPerTick = speed }),
            default,
            Entity.None
        );

    // Decision 508: one trait owns a component on a prefab. A second trait baking it is refused, naming both, before
    // it would have overwritten the first, the last baked winning.
    [Fact]
    public void Two_traits_baking_one_component_on_a_prefab_are_refused_naming_both()
    {
        using var sim = TestSims.New();
        var bake = new TraitBake(sim.World, TestSims.Minimal);
        var prefab = sim.World.CreatePrefab("tests::both");
        bake.Target(prefab);
        Mobile(bake, 1);

        var error = Assert.Throws<InvalidOperationException>(() => Banner(bake, 2));

        Assert.StartsWith(
            "`mobile` and `banner` both bake Speed on one prefab",
            error.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(1, sim.World.Get<Speed>(prefab).MilliTilesPerTick);
    }

    // The same trait setting it again is its own: its section's block and its entry's, merged, or another key's pair.
    [Fact]
    public void The_same_trait_baking_a_component_again_on_a_prefab_sets_it()
    {
        using var sim = TestSims.New();
        var bake = new TraitBake(sim.World, TestSims.Minimal);
        var prefab = sim.World.CreatePrefab("tests::again");
        bake.Target(prefab);
        Mobile(bake, 1);

        Mobile(bake, 3);

        Assert.Equal(3, sim.World.Get<Speed>(prefab).MilliTilesPerTick);
    }

    // Along an `is` chain, the trait that owns a component on the base owns it on the child too: another one there
    // would override it for every child unit, as unseen as on one prefab.
    [Fact]
    public void Another_trait_on_a_child_type_baking_its_bases_component_is_refused()
    {
        using var sim = TestSims.New();
        var bake = new TraitBake(sim.World, TestSims.Minimal);
        var @base = sim.World.CreatePrefab("tests::base");
        bake.Target(@base);
        Mobile(bake, 1);
        var middle = sim.World.CreatePrefab("tests::middle", @base);
        bake.Target(middle, @base); // a level giving no trait still passes its base's owners on
        var child = sim.World.CreatePrefab("tests::child", middle);

        bake.Target(child, middle);
        var error = Assert.Throws<InvalidOperationException>(() => Banner(bake, 2));

        Assert.StartsWith("`mobile` and `banner` both bake Speed", error.Message, StringComparison.Ordinal);
    }

    // The same trait on a child type sets it there, its base keeping its own.
    [Fact]
    public void The_same_trait_on_a_child_type_overrides_its_bases_component()
    {
        using var sim = TestSims.New();
        var bake = new TraitBake(sim.World, TestSims.Minimal);
        var @base = sim.World.CreatePrefab("tests::base");
        bake.Target(@base);
        Mobile(bake, 1);
        var child = sim.World.CreatePrefab("tests::child", @base);

        bake.Target(child, @base);
        Mobile(bake, 2);

        Assert.Equal(
            (1L, 2L),
            (sim.World.Get<Speed>(@base).MilliTilesPerTick, sim.World.Get<Speed>(child).MilliTilesPerTick)
        );
    }

    // Decision 508 through the sim's own build: `brute` (a family) bakes `Speed` by `mobile`, `orc` (a faction) gives
    // no trait of its own, and a unit of orc baking it by `pace` is refused, the level between passing its base's
    // owners on. (Every entry writes `traits:`, so no level has none.)
    [Fact]
    public void A_unit_whose_trait_bakes_a_component_its_familys_trait_bakes_is_refused_building_the_sim()
    {
        var load = LoadWith("    runner: { is: orc, traits: { pace: { speed: 3 } } }\n");
        var data = load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));

        var error = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.StartsWith("`mobile` and `pace` both bake Speed", error.Message, StringComparison.Ordinal);
    }

    // A type's companion (decision 289) is no prefab of the type's chain: what its traits bake there is its own.
    [Fact]
    public void A_types_companion_has_owners_of_its_own()
    {
        using var sim = TestSims.New();
        var bake = new TraitBake(sim.World, TestSims.Minimal);
        bake.Target(sim.World.CreatePrefab("tests::type"));
        Mobile(bake, 1);
        var companion = sim.World.CreatePrefab("tests::companion");

        bake.TargetType(companion, []);
        Banner(bake, 2);

        Assert.Equal(2, sim.World.Get<Speed>(companion).MilliTilesPerTick);
    }

    private static DataLoad LoadWith(string units) =>
        GameData.Load([("data.yaml", Units + "\n" + units)], LoumGame.Definition, Path.GetTempPath());

    [Fact]
    public void A_trait_without_Bake_is_reported_as_new()
    {
        var load = LoadWith("    drafter: { is: orc, traits: { drafts: { lines: 3 } } }\n");

        var item = Assert.Single(load.Diagnostics);
        Assert.Equal(Severity.New, item.Severity);
        Assert.Equal("`drafts` has no Bake yet: it's read and checked, and not in the sim", item.Message);
        Assert.NotNull(load.Data);
    }

    [Fact]
    public void A_trait_without_Bake_is_still_checked()
    {
        var load = LoadWith("    drafter: { is: orc, traits: { drafts: { lines: -1 } } }\n");

        Assert.Contains(
            load.Diagnostics,
            d => d.Severity == Severity.Error && d.Message.StartsWith("`lines` is -1", StringComparison.Ordinal)
        );
        Assert.Null(load.Data);
    }

    [Fact]
    public void A_prefab_is_baked_before_one_derives_from_it_whatever_the_order()
    {
        // `a` comes first but derives from `b`: building in plain order would derive from a prefab
        // not yet made, and baking `b` after `a` derived would be refused (decision 45).
        var data = TestSims.Load(
            "sim: { ticks_per_second: 20 }\ntemplates:\n  types:\n    a: { is: b }\n    b: { traits: { mobile: { speed: 3 } } }\n"
        );
        using var sim = new Sim(1, data, SimStart.Empty);

        Assert.Equal(3, sim.World.Get<Speed>(sim.Content.PrefabOf(data.Find<TemplateEntry>("a"))).MilliTilesPerTick);
    }

    [Fact]
    public void An_entry_keyed_as_Flecs_this_still_builds()
    {
        // snake_case (decision 131), and still no plain Flecs name: `this` is Flecs' own.
        var data = TestSims.Load(Units + "\n    this: { is: orc, traits: {} }\n");

        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("this"), 1));

        Assert.Single(Instances(sim));
    }

    [Fact]
    public void A_one_block_section_has_no_prefab()
    {
        using var sim = new Sim(1, _data, SimStart.Empty);

        var error = Assert.Throws<InvalidOperationException>(() =>
            sim.Content.PrefabOf(_data.Find<SimSettings>("sim"))
        );

        Assert.Equal("`sim` is a one-block section: it has no prefab.", error.Message);
    }

    [Fact]
    public void A_Bake_cant_set_a_tag()
    {
        var data = TestSims.Load(Units + "\n    sleeper: { is: orc, traits: { faults: { code: 0 } } }\n");

        var error = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.StartsWith("Asleep is a [Tag], with no value", error.Message);
    }

    [Fact]
    public void A_start_beyond_one_batch_is_spawned_whole()
    {
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 10_000).Spawn(Unit("shaman"), 3));

        Assert.Equal(10_003, Instances(sim).Count);
    }

    [Fact]
    public void Ids_and_keys_hash_to_their_place()
    {
        Assert.Equal(Unit("grunt").Index, Unit("grunt").GetHashCode()); // no runtime hash in it: the same on every run
        Assert.Equal(Need("thirst").Index, Need("thirst").GetHashCode());
    }

    [Fact]
    public void An_id_equals_only_itself()
    {
        var again = TestSims.Load(Units).Find<UnitEntry>("grunt"); // the same key, another load

        Assert.False(Unit("grunt").Equals(again));
        Assert.Contains(Unit("grunt"), new HashSet<Id<UnitEntry>> { Unit("grunt") });
    }

    // The same content as Units and more, written backwards: sections, entries, keys, recruits, and
    // a section spread over files given in another order (decision 70).
    private const string Forwards = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { mobile: { speed: 2 } } }
            worker: { traits: { mobile: { speed: 1 } } }
        factions:
          types:
            goblin: { is: worker, traits: {}, recruits: { picker: 1, scout: 2 } }
            orc: { is: brute, traits: {}, recruits: { grunt: 2, shaman: 1 } }
        units:
          types:
            grunt: { is: orc, traits: { needs: { hunger: { start: 80 }, thirst: { start: 100 } } } }
            picker: { is: goblin, traits: { needs: { hunger: { start: 30 } } } }
            scout: { is: goblin, traits: { needs: { thirst: { start: 40 } } } }
            shaman: { is: orc, traits: { needs: { hunger: { start: 50 } } } }
        """;

    private static readonly (string File, string Text)[] Backwards =
    [
        (
            "b.yaml",
            """
            units:
              types:
                shaman: { is: orc, traits: { needs: { hunger: { start: 50 } } } }
                grunt: { is: orc, traits: { needs: { thirst: { start: 100 }, hunger: { start: 80 } } } }
            factions:
              types:
                goblin: { is: worker, traits: {}, recruits: { scout: 2, picker: 1 } }
            """
        ),
        (
            "a.yaml",
            """
            units:
              types:
                scout: { traits: { needs: { thirst: { start: 40 } } }, is: goblin }
                picker: { is: goblin, traits: { needs: { hunger: { start: 30 } } } }
            factions:
              types:
                orc: { recruits: { shaman: 1, grunt: 2 }, traits: {}, is: brute }
            """
        ),
        (
            "z/c.yaml",
            """
            families:
              types:
                worker: { traits: { mobile: { speed: 1 } } }
                brute: { traits: { mobile: { speed: 2 } } }
            sim: { ticks_per_second: 20 }
            """
        ),
    ];

    // The units in the world's order, and each one's need values: a start spawns each recruit of
    // each faction, both in the order of the data's ids, as a game's own start does.
    private static (List<Entity> Units, List<string> Needs) UnitsAndNeeds(GameData data)
    {
        var start = SimStart.Empty;
        foreach (var faction in data.Ids<FactionEntry>())
        {
            foreach (var (unit, count) in data.Entry(faction).Recruits!) // !: every faction here recruits
                start = start.Spawn(unit, count);
        }

        using var sim = new Sim(1, data, start);
        var needs = new SortedDictionary<string, Entity>(StringComparer.Ordinal);
        foreach (var unit in data.Entries<UnitEntry>())
        {
            foreach (var (need, _) in unit.Traits.Keyed<NeedData>())
                needs[data.Key(need)] = sim.Content.KeyOf(need);
        }

        var units = Instances(sim);
        var values = new List<string>();
        foreach (var unit in units)
        {
            values.Add(
                needs
                    .AsValueEnumerable()
                    .Select(need =>
                        $"{need.Key}={(sim.World.Has<Hunger>(unit, need.Value) ? sim.World.Get<Hunger>(unit, need.Value).Value : "-")}"
                    )
                    .JoinToString(", ")
            );
        }

        return (units, values);
    }

    [Fact]
    public void The_order_content_is_written_in_and_the_files_it_is_in_change_nothing()
    {
        var forwards = TestSims.Load(Forwards);
        var backwards = TestSims.Load(Backwards);

        Assert.Equal(forwards.Dump(), backwards.Dump());
        var (units, needs) = UnitsAndNeeds(forwards);
        var (unitsBackwards, needsBackwards) = UnitsAndNeeds(backwards);
        Assert.Equal(needs, needsBackwards);
        Assert.Equal(units, unitsBackwards);
    }
}

/// <summary>
/// A sim whose build fails frees its world: run alone, since the GC-free region this test
/// holds counts every thread's allocations, and tests running beside it (a bake compiled with
/// Roslyn) would end the region and fail it for nothing of its own.
/// </summary>
[Collection(Support.AllocationGuardCollection.Name)]
public sealed class SimCleanupTests
{
    [Fact]
    public void A_Bake_that_throws_leaves_no_world_behind()
    {
        // More failures than the native side has world slots (1024): a leaked world would run them out.
        // With no GC meanwhile: a leaked World's finalizer would free its slot and hide the leak, so
        // a GC during the loop fails the test (EndNoGCRegion throws) rather than passing it.
        var data = TestSims.Load(SimDataTests.Units + "\n    broken: { is: orc, traits: { faults: { code: 1 } } }\n");
        Assert.True(GC.TryStartNoGCRegion(200_000_000));
        try
        {
            for (var i = 0; i < 1_100; i++)
                Assert.Throws<TimeoutException>(() => new Sim(1, data, SimStart.Empty));
            using var sim = TestSims.New(); // a slot is still free
        }
        finally
        {
            GC.EndNoGCRegion();
        }
    }
}
