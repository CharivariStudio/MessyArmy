using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;
using Loum.Tests.Ecs;

namespace Loum.Tests.Core;

/// <summary>
/// A sim made from the data and its start (decisions 69, 73, 104 to 112): prefabs in <c>is</c>
/// chains, each word baked on its entry's prefab, one entity per need, the start spawned.
/// </summary>
public sealed class SimDataTests
{
    internal const string Units = """
        sim: { ticks_per_second: 20 }
        families:
          brute: { traits: { mobile: { speed: 2 } } }
        factions:
          orc: { is: brute, traits: {} }
        units:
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

    private WordKey<NeedData> Need(string key)
    {
        foreach (var unit in _data.Entries<UnitEntry>())
            foreach (var (need, _) in unit.Traits.Keyed<NeedData>())
                if (_data.Key(need) == key) return need;
        throw new InvalidOperationException($"No unit has the need {key}.");
    }

    // The spawned units, each with its speed: every unit has one, through its family.
    private static List<Entity> Instances(Sim sim)
    {
        var builder = sim.World.Query();
        using var query = builder.With<Speed>(Access.Read).Build();
        var found = new List<Entity>();
        foreach (var chunk in query) found.AddRange(chunk.Entities);
        return found;
    }

    [Fact]
    public void The_start_is_spawned_from_the_prefabs_of_its_entries()
    {
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 3).Spawn(Unit("shaman"), 2));
        var thirst = sim.Content.KeyOf(Need("thirst"));

        var units = Instances(sim);

        Assert.Equal(5, units.Count);
        Assert.Equal(3, units.Count(unit => sim.World.Has<Hunger>(unit, thirst)));
    }

    [Fact]
    public void Each_unit_gets_its_own_copy_of_a_need_value_from_the_data()
    {
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 2));
        var hunger = sim.Content.KeyOf(Need("hunger"));
        var units = Instances(sim);

        sim.World.Set(units[0], hunger, new Hunger { Value = 1 });

        Assert.Equal(8_000, sim.World.Get<Hunger>(units[1], hunger).Value);   // 80 %, in basis points
        Assert.Equal(10_000, sim.World.Get<HungerLimits>(units[1], hunger).Max);
    }

    [Fact]
    public void A_word_on_a_family_reaches_every_unit_below_it_through_IsA()
    {
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("shaman"), 1));

        var shaman = Assert.Single(Instances(sim));

        Assert.Equal(2, sim.World.Get<Speed>(shaman).MilliTilesPerTick);   // brute → orc → shaman → the unit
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
        WordKey<NeedData>? hunger = null;
        foreach (var (need, _) in other.Entry(other.Find<UnitEntry>("grunt")).Traits.Keyed<NeedData>())
            if (other.Key(need) == "hunger") hunger = need;
        Assert.NotNull(hunger);
        using var sim = new Sim(1, _data, SimStart.Empty);

        Assert.Throws<InvalidOperationException>(() => sim.Content.KeyOf(hunger));
        Assert.Throws<InvalidOperationException>(() => _data.Key(hunger));
    }

    [Fact]
    public void A_WordBake_writes_only_during_its_Bake()
    {
        using var sim = TestSims.New();
        var bake = new WordBake(sim.World);

        var error = Assert.Throws<InvalidOperationException>(() => bake.Set(new Speed()));

        Assert.StartsWith("A WordBake writes only during the Bake call", error.Message);
    }

    private static DataLoad LoadWith(string units) =>
        GameData.Load([("data.yaml", Units + "\n" + units)], LoumGame.Definition, Path.GetTempPath());

    [Fact]
    public void A_word_without_Bake_is_reported_as_new()
    {
        var load = LoadWith("  drafter: { is: orc, traits: { drafts: { lines: 3 } } }\n");

        var item = Assert.Single(load.Diagnostics);
        Assert.Equal(Severity.New, item.Severity);
        Assert.Equal("`drafts` has no Bake yet: it's read and checked, and not in the sim", item.Message);
        Assert.NotNull(load.Data);
    }

    [Fact]
    public void A_word_without_Bake_is_still_checked()
    {
        var load = LoadWith("  drafter: { is: orc, traits: { drafts: { lines: -1 } } }\n");

        Assert.Contains(load.Diagnostics, d => d.Severity == Severity.Error && d.Message.StartsWith("`lines` is -1", StringComparison.Ordinal));
        Assert.Null(load.Data);
    }

    [Fact]
    public void A_prefab_is_baked_before_one_derives_from_it_whatever_the_order()
    {
        // `a` comes first but derives from `b`: building in plain order would derive from a prefab
        // not yet made, and baking `b` after `a` derived would be refused (decision 45).
        var data = TestSims.Load("sim: { ticks_per_second: 20 }\ntemplates:\n  a: { is: b }\n  b: { traits: { mobile: { speed: 3 } } }\n");
        using var sim = new Sim(1, data, SimStart.Empty);

        Assert.Equal(3, sim.World.Get<Speed>(sim.Content.PrefabOf(data.Find<TemplateEntry>("a"))).MilliTilesPerTick);
    }

    [Theory]
    [InlineData("this")]
    [InlineData("_")]
    [InlineData("goblin.shaman")]
    public void An_entry_whose_key_is_no_plain_Flecs_name_still_builds(string key)
    {
        var data = TestSims.Load(Units + $"\n  \"{key}\": {{ is: orc, traits: {{}} }}\n");

        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>(key), 1));

        Assert.Single(Instances(sim));
    }

    [Fact]
    public void A_one_block_section_has_no_prefab()
    {
        using var sim = new Sim(1, _data, SimStart.Empty);

        var error = Assert.Throws<InvalidOperationException>(() => sim.Content.PrefabOf(_data.Find<SimSettings>("sim")));

        Assert.Equal("`sim` is a one-block section: it has no prefab.", error.Message);
    }

    [Fact]
    public void A_Bake_cant_set_a_tag()
    {
        var data = TestSims.Load(Units + "\n  sleeper: { is: orc, traits: { faults: { code: 0 } } }\n");

        var error = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.StartsWith("Asleep is a [Tag], with no value", error.Message);
    }

    [Fact]
    public void A_Bake_that_throws_leaves_no_world_behind()
    {
        // More failures than the native side has world slots (1024): a leaked world would run them out.
        // With no GC meanwhile: a leaked World's finalizer would free its slot and hide the leak, so
        // a GC during the loop fails the test (EndNoGCRegion throws) rather than passing it.
        var data = TestSims.Load(Units + "\n  broken: { is: orc, traits: { faults: { code: 1 } } }\n");
        Assert.True(GC.TryStartNoGCRegion(200_000_000));
        try
        {
            for (var i = 0; i < 1_100; i++)
                Assert.Throws<TimeoutException>(() => new Sim(1, data, SimStart.Empty));
            using var sim = TestSims.New();   // a slot is still free
        }
        finally
        {
            GC.EndNoGCRegion();
        }
    }

    [Fact]
    public void A_start_beyond_one_batch_is_spawned_whole()
    {
        using var sim = new Sim(1, _data, SimStart.Empty.Spawn(Unit("grunt"), 10_000).Spawn(Unit("shaman"), 3));

        Assert.Equal(10_003, Instances(sim).Count);
    }
}
