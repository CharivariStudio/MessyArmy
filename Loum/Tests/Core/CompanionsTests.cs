using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// The templates' companions and the link to them (decisions 228, 238, 241 and 244): one per entry
/// units spawn from or inherit, made when the sim is built in the data's order; on each prefab,
/// shared by its units, the companions up its chain, then the nearest of each scope's section.
/// </summary>
public sealed class CompanionsTests
{
    // A unit's chain is three deep (grunt, orc, brute); a template's goes through templates only,
    // so it reaches no scope's section.
    private const string Data = """
        sim: { ticks_per_second: 20 }
        families:
          brute: { traits: {} }
          elf: { traits: {} }
        factions:
          orc: { is: brute, traits: {} }
        units:
          grunt: { is: orc, traits: { moods: { calm: { start: 50 } } } }
        templates:
          a: { is: b }
          b: { is: c }
          c: {}
        gauges:
          moods:
            calm: { zones: { low: { from: 0 } } }
        """;

    private static readonly GameData Loaded = TestSims.Load(Data);

    private static Sim New() => new(1, Loaded, SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("grunt"), 2));

    private static Entity Companion<T>(Sim sim, string key)
        where T : struct, ISectionData<T> => sim.Content.CompanionOf(Loaded.Find<T>(key));

    private static Entity[] Links(Sim sim, Entity entity)
    {
        var words = new ulong[sim.Content.Companions.Links.Words];
        sim.World.GetWords(entity, sim.Content.Companions.Links, words);
        return [.. words.AsValueEnumerable().Select(static w => new Entity(w))];
    }

    private static Entity[] Chain<T>(Sim sim, string key)
        where T : struct, ISectionData<T> =>
        Links(sim, sim.Content.PrefabOf(Loaded.Find<T>(key)))[..sim.Content.Companions.Depth];

    private static Entity Scoped<T, TScope>(Sim sim, string key)
        where T : struct, ISectionData<T>
        where TScope : struct, ISectionData<TScope> =>
        Links(sim, sim.Content.PrefabOf(Loaded.Find<T>(key)))[sim.Content.Companions.ScopeWord(typeof(TScope))];

    [Fact]
    public void A_prefabs_chain_holds_the_companions_up_its_is_chain_its_own_first()
    {
        using var sim = New();

        Assert.Equal(3, sim.Content.Companions.Depth);
        Assert.Equal(
            [
                Companion<UnitEntry>(sim, "grunt"),
                Companion<FactionEntry>(sim, "orc"),
                Companion<FamilyEntry>(sim, "brute"),
            ],
            Chain<UnitEntry>(sim, "grunt")
        );
        Assert.Equal(
            [Companion<FactionEntry>(sim, "orc"), Companion<FamilyEntry>(sim, "brute"), Entity.None],
            Chain<FactionEntry>(sim, "orc")
        ); // none past its top
        Assert.Equal(
            [
                Companion<TemplateEntry>(sim, "a"),
                Companion<TemplateEntry>(sim, "b"),
                Companion<TemplateEntry>(sim, "c"),
            ],
            Chain<TemplateEntry>(sim, "a")
        );
    }

    [Fact]
    public void Each_scope_holds_the_nearest_entry_of_its_section_and_none_where_the_chain_has_none()
    {
        using var sim = New();

        Assert.Equal([typeof(FactionEntry), typeof(FamilyEntry)], sim.Content.Companions.Scopes); // the sections' order
        Assert.Equal(Companion<FactionEntry>(sim, "orc"), Scoped<UnitEntry, FactionEntry>(sim, "grunt"));
        Assert.Equal(Companion<FamilyEntry>(sim, "brute"), Scoped<UnitEntry, FamilyEntry>(sim, "grunt"));
        Assert.Equal(Companion<FactionEntry>(sim, "orc"), Scoped<FactionEntry, FactionEntry>(sim, "orc")); // its own
        Assert.Equal(Entity.None, Scoped<FamilyEntry, FactionEntry>(sim, "elf")); // decision 241: no faction up a family
        Assert.Equal(Entity.None, Scoped<TemplateEntry, FamilyEntry>(sim, "a"));
    }

    [Fact]
    public void Every_entry_units_spawn_from_or_inherit_has_its_own_empty_companion()
    {
        using var sim = New();
        Entity[] all =
        [
            Companion<FamilyEntry>(sim, "brute"),
            Companion<FamilyEntry>(sim, "elf"),
            Companion<FactionEntry>(sim, "orc"),
            Companion<UnitEntry>(sim, "grunt"),
            Companion<TemplateEntry>(sim, "a"),
            Companion<TemplateEntry>(sim, "b"),
            Companion<TemplateEntry>(sim, "c"),
        ];

        Assert.Equal(all.Length, all.AsValueEnumerable().Distinct().Count());
        foreach (var companion in all)
        {
            Assert.True(sim.World.IsAlive(companion));
            var live = new ulong[sim.Content.Companions.Live.Words];
            sim.World.GetWords(companion, sim.Content.Companions.Live, live);
            Assert.All(live, static word => Assert.Equal(0UL, word));
        }
    }

    [Fact]
    public void A_companion_is_never_a_unit_to_the_passes()
    {
        // The unit passes query Own, Seen and Holds, and spawns carry a SimId: a companion has none of them.
        using var sim = New();
        var bits = sim.Content.Bits;
        var companion = Companion<UnitEntry>(sim, "grunt");

        Assert.False(sim.World.HasWords(companion, bits.Own));
        Assert.False(sim.World.HasWords(companion, bits.Seen));
        Assert.False(sim.World.HasWords(companion, bits.Holds));
        Assert.False(sim.World.Has<SimId>(companion));
        Assert.False(sim.World.HasWords(companion, sim.Content.Companions.Links));

        sim.Step(); // the passes leave it as it was: nothing added, nothing written

        Assert.False(sim.World.HasWords(companion, bits.Own));
        var live = new ulong[sim.Content.Companions.Live.Words];
        sim.World.GetWords(companion, sim.Content.Companions.Live, live);
        Assert.All(live, static word => Assert.Equal(0UL, word));
    }

    [Fact]
    public void A_units_chunk_reads_its_prefabs_link_shared()
    {
        // Decision 238: read once a chunk, as the `while` service will; SharedWords throws on a copied component.
        using var sim = New();
        var links = sim.Content.Companions.Links;
        var expected = Links(sim, sim.Content.PrefabOf(Loaded.Find<UnitEntry>("grunt")));
        using var query = sim.World.Query().With(sim.Content.Bits.Own, Access.Read).With(links, Access.Read).Build();
        var chunks = 0;

        foreach (var chunk in query)
        {
            chunks++;
            Assert.Equal(
                expected,
                chunk.SharedWords(1, links).ToArray().AsValueEnumerable().Select(static w => new Entity(w)).ToArray()
            );
        }

        Assert.Equal(1, chunks); // the two grunts
    }

    [Fact]
    public void The_same_data_gives_the_same_companions_on_two_builds()
    {
        using var first = New();
        using var second = New();

        Assert.Equal(Companion<UnitEntry>(first, "grunt"), Companion<UnitEntry>(second, "grunt"));
        Assert.Equal(Companion<TemplateEntry>(first, "c"), Companion<TemplateEntry>(second, "c"));
        Assert.Equal(
            Links(first, first.Content.PrefabOf(Loaded.Find<UnitEntry>("grunt"))),
            Links(second, second.Content.PrefabOf(Loaded.Find<UnitEntry>("grunt")))
        );
    }

    [Fact]
    public void A_gauge_has_no_companion()
    {
        using var sim = New();

        Assert.Contains(
            "decision 244",
            Assert
                .Throws<InvalidOperationException>(() => sim.Content.CompanionOf(Loaded.Find<GaugeEntry>("moods.calm")))
                .Message
        );
    }

    [Fact]
    public void An_id_from_another_load_is_refused()
    {
        using var sim = New();

        Assert.Contains(
            "another load",
            Assert
                .Throws<InvalidOperationException>(() =>
                    sim.Content.CompanionOf(TestSims.Load(Data).Find<UnitEntry>("grunt"))
                )
                .Message
        );
    }

    [Fact]
    public void Companions_registered_for_other_data_are_refused()
    {
        using var world = new World();
        LoumComponents.Register(world);
        var bits = SimContent.RegisterBits(world, Loaded);
        var others = SimContent.RegisterCompanions(world, TestSims.Minimal, bits); // no chain, no scope
        world.SealComponents();

        Assert.Contains(
            "RegisterCompanions on this data",
            Assert.Throws<ArgumentException>(() => SimContent.Build(world, Loaded, bits, others)).Message
        );
    }

    [Fact]
    public void A_scope_no_section_declares_has_no_word()
    {
        using var sim = New();

        Assert.Throws<ArgumentException>(() => sim.Content.Companions.ScopeWord(typeof(UnitEntry)));
    }
}
