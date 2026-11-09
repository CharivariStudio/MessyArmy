using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// The templates' companions and the relationships to them (decisions 228, 241, 244, 255 and 266):
/// one per entry units spawn from or inherit, made when the sim is built in the data's order; from
/// each prefab, and each of its units, one pair to its own entry's companion as its type, and one
/// per scope to the nearest entry of that section up its chain; each relationship exclusive.
/// </summary>
public sealed class CompanionsTests
{
    // A unit's chain is three deep (grunt, orc, brute); a template's goes through templates only,
    // so it reaches no scope's section.
    private const string Data = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
            elf: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          types:
            grunt: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 50 } } } } }
        templates:
          types:
            a: { is: b }
            b: { is: c }
            c: {}
        traits:
          types:
            focus: {}
            calm: { stats: { value: { start: 0, max: 100, zones: { low: { from: 0 } } } } }
        """;

    private static readonly GameData Loaded = TestSims.Load(Data);

    private static Sim New() => new(1, Loaded, SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("grunt"), 2));

    private static Entity Companion<T>(Sim sim, string key)
        where T : struct, ISectionData<T> => sim.Content.CompanionOf(Loaded.Find<T>(key));

    // Every companion an entity points to along `relationship`: one at most, the relationship exclusive.
    private static Entity[] Targets(Sim sim, Entity entity, Relationship relationship) =>
        [.. AllCompanions(sim).AsValueEnumerable().Where(companion => sim.World.Has(entity, relationship, companion))];

    private static Entity[] AllCompanions(Sim sim) =>
        [
            Companion<FamilyEntry>(sim, "brute"),
            Companion<FamilyEntry>(sim, "elf"),
            Companion<FactionEntry>(sim, "orc"),
            Companion<UnitEntry>(sim, "grunt"),
            Companion<TemplateEntry>(sim, "a"),
            Companion<TemplateEntry>(sim, "b"),
            Companion<TemplateEntry>(sim, "c"),
        ];

    private static Entity[] TypeOf<T>(Sim sim, string key)
        where T : struct, ISectionData<T> =>
        Targets(sim, sim.Content.PrefabOf(Loaded.Find<T>(key)), sim.Content.Companions.Type);

    private static Entity[] Scoped<T, TScope>(Sim sim, string key)
        where T : struct, ISectionData<T>
        where TScope : struct, ISectionData<TScope> =>
        Targets(sim, sim.Content.PrefabOf(Loaded.Find<T>(key)), sim.Content.Companions.Scope(typeof(TScope)));

    [Fact]
    public void A_prefabs_type_is_its_own_entrys_companion_not_its_bases()
    {
        // Decision 266: a derived prefab gets its base's pair, which its own replaces.
        using var sim = New();

        Assert.Equal([Companion<UnitEntry>(sim, "grunt")], TypeOf<UnitEntry>(sim, "grunt"));
        Assert.Equal([Companion<FactionEntry>(sim, "orc")], TypeOf<FactionEntry>(sim, "orc"));
        Assert.Equal([Companion<FamilyEntry>(sim, "brute")], TypeOf<FamilyEntry>(sim, "brute"));
        Assert.Equal([Companion<TemplateEntry>(sim, "a")], TypeOf<TemplateEntry>(sim, "a"));
    }

    [Fact]
    public void Each_scope_reaches_the_nearest_entry_of_its_section_and_none_where_the_chain_has_none()
    {
        using var sim = New();

        Assert.Equal([typeof(FactionEntry), typeof(FamilyEntry)], sim.Content.Companions.Scopes); // the sections' order
        Assert.Equal([Companion<FactionEntry>(sim, "orc")], Scoped<UnitEntry, FactionEntry>(sim, "grunt"));
        Assert.Equal([Companion<FamilyEntry>(sim, "brute")], Scoped<UnitEntry, FamilyEntry>(sim, "grunt"));
        Assert.Equal([Companion<FactionEntry>(sim, "orc")], Scoped<FactionEntry, FactionEntry>(sim, "orc")); // its own
        Assert.Empty(Scoped<FamilyEntry, FactionEntry>(sim, "elf")); // decision 241: no faction up a family
        Assert.Empty(Scoped<TemplateEntry, FamilyEntry>(sim, "a"));
    }

    [Fact]
    public void A_unit_owns_its_prefabs_pairs()
    {
        // Flecs' traversal reads a pair the entity owns (decision 255): copied at spawn.
        using var sim = New();
        var companions = sim.Content.Companions;
        using var query = sim.World.Query().With(sim.Content.Bits.Own, Access.Read).Build();
        var units = new List<Entity>();
        foreach (var chunk in query)
            units.AddRange(chunk.Entities.ToArray());

        Assert.Equal(2, units.Count);
        Assert.All(
            units,
            unit =>
            {
                Assert.Equal([Companion<UnitEntry>(sim, "grunt")], Targets(sim, unit, companions.Type));
                Assert.Equal(
                    [Companion<FactionEntry>(sim, "orc")],
                    Targets(sim, unit, companions.Scope(typeof(FactionEntry)))
                );
                Assert.Equal(
                    [Companion<FamilyEntry>(sim, "brute")],
                    Targets(sim, unit, companions.Scope(typeof(FamilyEntry)))
                );
            }
        );
    }

    [Fact]
    public void Every_entry_units_spawn_from_or_inherit_has_its_own_empty_companion()
    {
        using var sim = New();
        var all = AllCompanions(sim);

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
        Assert.Empty(Targets(sim, companion, sim.Content.Companions.Type)); // pairs are a prefab's and its units'

        sim.Step(); // the passes leave it as it was: nothing added, nothing written

        Assert.False(sim.World.HasWords(companion, bits.Own));
        var live = new ulong[sim.Content.Companions.Live.Words];
        sim.World.GetWords(companion, sim.Content.Companions.Live, live);
        Assert.All(live, static word => Assert.Equal(0UL, word));
    }

    [Fact]
    public void A_units_chunk_reads_its_templates_views_up_their_relationships()
    {
        // Decision 255: once a chunk, as the `while` service does, each the companion's own.
        using var sim = New();
        var companions = sim.Content.Companions;
        var marked = new ulong[companions.View.Words];
        marked[0] = 0b1011;
        sim.World.SetWords(Companion<FactionEntry>(sim, "orc"), companions.View, marked);
        var own = new ulong[companions.View.Words];
        own[0] = 0b0110;
        sim.World.SetWords(Companion<UnitEntry>(sim, "grunt"), companions.View, own);
        using var query = sim
            .World.Query()
            .With(sim.Content.Bits.Own, Access.Read)
            .Optional(companions.View, companions.Scope(typeof(FactionEntry)))
            .Optional(companions.View, companions.Type)
            .Build();
        var chunks = 0;

        foreach (var chunk in query)
        {
            chunks++;
            Assert.Equal(marked, chunk.SharedWords(1, companions.View).ToArray()); // its faction's
            Assert.Equal(own, chunk.SharedWords(2, companions.View).ToArray()); // its type's, grunt's
        }

        Assert.Equal(1, chunks); // the two grunts
    }

    [Fact]
    public void A_companions_view_is_kept_when_no_condition_reads_a_scope()
    {
        // Decision 267: for any other reader (the presenter), from the build on.
        using var sim = New(); // no `while` reads a scope here
        var companions = sim.Content.Companions;
        var words = companions.View.Words / 2;
        var expected = new ulong[words];
        sim.World.GetWords(sim.Content.PrefabOf(Loaded.Find<FactionEntry>("orc")), sim.Content.Bits.Template, expected);
        var view = new ulong[companions.View.Words];
        Assert.Equal(0, sim.Content.Views.Count);

        sim.World.GetWords(Companion<FactionEntry>(sim, "orc"), companions.View, view);
        Assert.Equal(expected, view[..words]); // before the first tick

        sim.Step();
        sim.World.GetWords(Companion<FactionEntry>(sim, "orc"), companions.View, view);
        Assert.Equal(expected, view[..words]);
        Assert.All(view[words..], static word => Assert.Equal(0UL, word));

        // Refreshed each tick all the same: brute gains a live trait, which orc's view takes up its chain.
        var focus = Loaded.Find<TraitEntry>("focus").Index;
        var live = new ulong[companions.Live.Words];
        TraitBits.Set(live, focus);
        sim.World.SetWords(Companion<FamilyEntry>(sim, "brute"), companions.Live, live);
        sim.Step();
        sim.World.GetWords(Companion<FactionEntry>(sim, "orc"), companions.View, view);
        TraitBits.Set(expected, focus);
        Assert.Equal(expected, view[..words]);
    }

    [Fact]
    public void Views_whose_View_isnt_a_view_then_its_flips_are_refused()
    {
        using var sim = New();

        Assert.Contains(
            "decision 268",
            Assert
                .Throws<ArgumentException>(() =>
                    new TemplateViews(sim.Content.Views with { Words = sim.Content.Views.Words + 1 })
                )
                .Message
        );
    }

    [Fact]
    public void The_same_data_gives_the_same_companions_on_two_builds()
    {
        using var first = New();
        using var second = New();

        Assert.Equal(Companion<UnitEntry>(first, "grunt"), Companion<UnitEntry>(second, "grunt"));
        Assert.Equal(Companion<TemplateEntry>(first, "c"), Companion<TemplateEntry>(second, "c"));
        Assert.Equal(TypeOf<UnitEntry>(first, "grunt"), TypeOf<UnitEntry>(second, "grunt"));
        Assert.Equal(Scoped<UnitEntry, FactionEntry>(first, "grunt"), Scoped<UnitEntry, FactionEntry>(second, "grunt"));
    }

    [Fact]
    public void A_named_trait_has_no_companion()
    {
        using var sim = New();

        Assert.Contains(
            "decision 244",
            Assert
                .Throws<InvalidOperationException>(() => sim.Content.CompanionOf(Loaded.Find<TraitEntry>("calm")))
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

    [Theory]
    [InlineData(false, 0)] // no scope, where the data declares two
    [InlineData(true, 1)] // a view a word too wide for the data's bits
    public void Companions_shaped_for_other_data_are_refused(bool scopes, int extraWords)
    {
        using var world = new World();
        LoumComponents.Register(world);
        var bits = SimContent.RegisterBits(world, Loaded);
        var others = new Companions(
            world,
            bits.TraitCount,
            bits.Template.Words + extraWords,
            scopes ? [(typeof(FactionEntry), "faction"), (typeof(FamilyEntry), "family")] : []
        );
        world.SealComponents();

        Assert.Contains(
            "RegisterCompanions on this data",
            Assert.Throws<ArgumentException>(() => SimContent.Build(world, Loaded, bits, others)).Message
        );
    }

    [Fact]
    public void A_scope_no_section_declares_has_no_relationship()
    {
        using var sim = New();

        Assert.Throws<ArgumentException>(() => sim.Content.Companions.Scope(typeof(UnitEntry)));
    }
}
