using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// Stacks of named traits (decisions 264, 350 and 351): each <c>add</c> one more, counted per line
/// and trait, up to the trait's <c>stacks</c>; its modifiers once for every source but effects,
/// then once per stack; a <c>remove</c> taking every stack.
/// </summary>
public sealed class StacksTests
{
    // Grunts are orcs at 30 calm (raging); grit starts at 20. `scarred` adds 10 grit, `famished` 5,
    // `itchy` 1. Tokens are each test's changes.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families: { types: { brute: { traits: {} } } }
        factions:
          types:
            orc: { is: brute, traits: {}, shared: { average: [ calm.value ] ORC } }
        units:
          types:
            grunt: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 30 } } } GRUNT } }
        traits:
          types:
            calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
            grit: { stats: { value: { start: 20, max: 1000 } } }
            scarred: { SCARRED modifiers: [ { stat: grit.value, flat: 10 } ] }
            famished: { modifiers: [ { stat: grit.value, flat: 5 } ] }
            itchy: { modifiers: [ { stat: grit.value, flat: 1 } ] }
        """;

    private static string Written(params (string Token, string Written)[] changes)
    {
        var text = Text;
        foreach (var (token, written) in changes)
        {
            Assert.Contains(token, text, StringComparison.Ordinal);
            text = text.Replace(token, written, StringComparison.Ordinal);
        }
        foreach (var token in new[] { " ORC ", " GRUNT " })
            text = text.Replace(token, " ", StringComparison.Ordinal);
        return text.Replace("SCARRED ", "", StringComparison.Ordinal);
    }

    private static GameData Load(params (string Token, string Written)[] changes) => TestSims.Load(Written(changes));

    private static Sim New(GameData data, int grunts = 1, int threads = 1) =>
        new(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), grunts), threads, rowsPerWorker: 1);

    private static List<Entity> Grunts(Sim sim, GameData data)
    {
        var prefab = sim.Content.PrefabOf(data.Find<UnitEntry>("grunt"));
        var units = new List<Entity>();
        using var query = sim.World.Query().With<SimId>(Access.Read).With<OwnPrefab>(Access.Read).Build();
        foreach (var chunk in query)
        {
            if (chunk.Shared<OwnPrefab>(1).Prefab == prefab)
                units.AddRange(chunk.Entities.ToArray());
        }
        units.Sort((a, b) => sim.World.Get<SimId>(a).CompareTo(sim.World.Get<SimId>(b)));
        return units;
    }

    private static Entity Stat(Sim sim, GameData data, string trait) =>
        sim.Content.KeyOf(data.Stat(new StatKey(trait, "value")));

    // Each grunt's grit as read, its modifiers counted, in sim units: 30 is 3_000.
    private static int[] Grits(Sim sim, GameData data) =>
        [.. Grunts(sim, data).AsValueEnumerable().Select(u => sim.World.GetStat(u, Stat(sim, data, "grit")).Value)];

    private static void Calm(Sim sim, GameData data, int value)
    {
        foreach (var u in Grunts(sim, data))
            sim.World.Set(u, Stat(sim, data, "calm"), new StatValue { Value = value });
    }

    // Pokes its targets once each, on the next tick's pass: a game's system raising a declared event.
    private sealed class Poker(SystemSetup setup) : ISystem
    {
        private readonly EventPublisher<Poked> _publisher = setup.Publisher<Poked>();

        public List<Entity> Targets { get; } = [];

        public void Run(in Tick tick)
        {
            foreach (var target in Targets)
                _publisher.Publish(new Poked(target));
            Targets.Clear();
        }
    }

    private static Poker Poking(Sim sim)
    {
        Poker? poker = null;
        sim.Add(setup => poker = new Poker(setup));
        return poker!; // !: Add ran the factory
    }

    private static void Poke(Sim sim, Poker poker, Entity target, int times)
    {
        for (var i = 0; i < times; i++)
        {
            poker.Targets.Add(target);
            sim.Step();
        }
    }

    [Fact]
    public void Each_add_is_one_stack_and_a_remove_takes_its_traits_stacks_only()
    {
        // Decision 350: one line gives two traits; feeding takes `famished`, `scarred` keeps its 3.
        var data = Load(
            (
                " GRUNT ",
                ", on_poke: [ add: { traits: [ famished, scarred ] } ], on_enter_tense: [ remove: { traits: [ famished ] } ] "
            )
        );
        using var sim = New(data);
        var poker = Poking(sim);
        var grunt = Grunts(sim, data)[0];

        Poke(sim, poker, grunt, 3);
        var poked = Grits(sim, data)[0];
        Calm(sim, data, 5_000);
        sim.Step();

        Assert.Equal(2_000 + (3 * 500) + (3 * 1_000), poked);
        Assert.Equal([2_000 + (3 * 1_000)], Grits(sim, data));
        Assert.Contains(
            sim.Content.TraitsOf(sim.World, grunt),
            static l => l.Text == "scarred ×3" && l.Source == "on_poke ×3"
        );
    }

    [Fact]
    public void A_traits_modifiers_count_once_for_its_other_sources_then_once_per_stack()
    {
        // Decision 351's example: tense gives `famished` (+5); two pokes, +10; leaving tense, the
        // stacks alone: 25, 30, 35, then 30.
        var data = Load(
            (
                " GRUNT ",
                ", while: [ { when: { has: tense }, grants: { include: [ famished ] } } ], on_poke: [ add: { traits: [ famished ] } ] "
            )
        );
        using var sim = New(data);
        var poker = Poking(sim);
        var grunt = Grunts(sim, data)[0];
        var grits = new List<int>();

        sim.Step();
        Calm(sim, data, 5_000);
        sim.Step();
        grits.Add(Grits(sim, data)[0]);
        Poke(sim, poker, grunt, 1);
        grits.Add(Grits(sim, data)[0]);
        Poke(sim, poker, grunt, 1);
        grits.Add(Grits(sim, data)[0]);
        Calm(sim, data, 3_000);
        sim.Step();
        grits.Add(Grits(sim, data)[0]);

        Assert.Equal([2_500, 3_000, 3_500, 3_000], grits);
    }

    [Theory]
    // Decision 264: `stacks: 2` bounds the whole, the `while`'s one among it.
    [InlineData("", 4, 2_000 + (2 * 1_000))]
    [InlineData(", while: [ { when: { has: raging }, grants: { include: [ scarred ] } } ]", 4, 2_000 + (2 * 1_000))]
    public void A_traits_stacks_stop_at_its_cap(string grunt, int pokes, int grit)
    {
        var data = Load(
            (" GRUNT ", $"{grunt}, on_poke: [ add: {{ traits: [ scarred ] }} ] "),
            ("SCARRED ", "stacks: 2, ")
        );
        using var sim = New(data);
        var poker = Poking(sim);

        sim.Step();
        Poke(sim, poker, Grunts(sim, data)[0], pokes);

        Assert.Equal([grit], Grits(sim, data));
    }

    [Fact]
    public void A_types_stacks_reach_every_unit_below_and_a_remove_takes_them_all()
    {
        // Decisions 272 and 351: orc poked three times holds `scarred` ×3, every grunt +30; a
        // grunt's remove at its faction takes the three.
        var data = Load(
            (" ORC ", ", on_poke: [ add: { traits: [ scarred ] } ] "),
            (" GRUNT ", ", on_enter_tense: [ remove: { traits: [ scarred ], scope: faction } ] ")
        );
        using var sim = New(data, grunts: 2);
        var poker = Poking(sim);
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));

        sim.Step();
        Poke(sim, poker, orc, 3);
        var poked = Grits(sim, data);
        Calm(sim, data, 5_000);
        Steps(sim, 2);

        Assert.Equal([5_000, 5_000], poked);
        Assert.Equal([2_000, 2_000], Grits(sim, data));
    }

    [Fact]
    public void A_types_own_stat_counts_its_stacks()
    {
        // Decisions 334 and 351: orc owns grit; poked three times, its own +30, its grunts' none
        // (decision 332: the lines act on the owner).
        var data = Load((" ORC ", ", include: [ grit ], on_poke: [ add: { traits: [ scarred ] } ] "));
        using var sim = New(data);
        var poker = Poking(sim);
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));

        sim.Step();
        Poke(sim, poker, orc, 3);

        Assert.Equal(5_000, sim.World.GetStat(orc, Stat(sim, data, "grit")).Value);
        Assert.Equal([2_000], Grits(sim, data));
    }

    [Fact]
    public void A_unit_counts_what_its_type_passes_only_where_it_reaches_the_stat()
    {
        // Decisions 332 and 351: orc owns grit and holds `scarred`, which so never reaches a grunt's
        // grit; a grunt's two stacks are then its only source there: twice, +20.
        var data = Load(
            (" ORC ", ", include: [ grit, scarred ] "),
            (" GRUNT ", ", on_poke: [ add: { traits: [ scarred ] } ] ")
        );
        using var sim = New(data);
        var poker = Poking(sim);

        sim.Step();
        Poke(sim, poker, Grunts(sim, data)[0], 2);

        Assert.Equal([4_000], Grits(sim, data));
    }

    [Fact]
    public void A_stack_on_a_trait_a_unit_holds_from_its_data_counts_on_top_of_it()
    {
        // Decision 351: the data's `scarred` once, then each poke once more.
        var data = TestSims.Load(
            Written((" GRUNT ", ", on_poke: [ add: { traits: [ scarred ] } ] "))
                .Replace("include: [ calm, grit ]", "include: [ calm, grit, scarred ]", StringComparison.Ordinal)
        );
        using var sim = New(data);
        var poker = Poking(sim);

        sim.Step();
        var before = Grits(sim, data)[0];
        Poke(sim, poker, Grunts(sim, data)[0], 2);

        Assert.Equal(3_000, before);
        Assert.Equal([5_000], Grits(sim, data));
    }

    [Fact]
    public void Stacks_give_the_same_on_one_thread_and_four()
    {
        var data = Load(
            (" GRUNT ", ", on_poke: [ add: { traits: [ itchy ], chance: 50 }, add: { traits: [ scarred ] } ] ")
        );
        using var one = New(data, grunts: 40, threads: 1);
        using var four = New(data, grunts: 40, threads: 4);

        foreach (var sim in new[] { one, four })
        {
            var poker = Poking(sim);
            sim.Step();
            for (var round = 0; round < 3; round++)
            {
                poker.Targets.AddRange(Grunts(sim, data));
                sim.Step();
            }
        }

        Assert.Equal(Grits(one, data), Grits(four, data));
        Assert.True(Grits(one, data).AsValueEnumerable().Distinct().Count() > 1); // the chance's draws differ
    }

    [Fact]
    public void A_types_stack_counts_on_top_of_a_trait_its_unit_holds_otherwise()
    {
        // Decisions 351 and 353: orc poked once holds `scarred` ×1 from effects alone; a grunt's
        // `while` gives it too: its once, 30, then the orc's stack, 40.
        var data = Load(
            (" ORC ", ", on_poke: [ add: { traits: [ scarred ] } ] "),
            (" GRUNT ", ", while: [ { when: { has: raging }, grants: { include: [ scarred ] } } ] ")
        );
        using var sim = New(data);
        var poker = Poking(sim);
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));

        sim.Step();
        var held = Grits(sim, data)[0];
        Poke(sim, poker, orc, 1);
        Steps(sim, 2);

        Assert.Equal((3_000, 4_000), (held, Grits(sim, data)[0]));
    }

    [Fact]
    public void Stacks_held_from_a_stats_owner_up_act_on_the_owner_only()
    {
        // Decisions 332 and 351: brute owns grit and stacks `scarred` thrice; orc, below it, holds it
        // too. A grunt's grit counts the orc's once, never the brute's stacks: they act on its own.
        var data = Brutes(
            ", include: [ grit ], on_poke: [ add: { traits: [ scarred ] } ] ",
            (" ORC ", ", include: [ scarred ] ")
        );
        using var sim = New(data);
        var poker = Poking(sim);
        var brute = sim.Content.CompanionOf(data.Find<FamilyEntry>("brute"));

        sim.Step();
        Poke(sim, poker, brute, 3);
        Steps(sim, 2);

        Assert.Equal((3_000, 5_000), (Grits(sim, data)[0], sim.World.GetStat(brute, Stat(sim, data, "grit")).Value));
    }

    // The data with brute's `shared` block holding `block`, then the other changes.
    private static GameData Brutes(string block, params (string Token, string Written)[] changes) =>
        TestSims.Load(
            Written(changes)
                .Replace(
                    "brute: { traits: {} }",
                    $"brute: {{ traits: {{}}, shared: {{ {block[2..]}}} }}",
                    StringComparison.Ordinal
                )
        );

    private const string Tense = ", while: [ { when: { has: tense }, grants: { include: [ scarred ] } } ]";

    [Theory]
    // Decision 353: a trait's cap bounds a unit's whole count, its types' stacks with its own and
    // what holds it otherwise, whichever came first.
    [InlineData(0, 2, 2, "", 3, 2_000 + (3 * 1_000))] // the orc's 2 and its own 2: 3
    [InlineData(0, 0, 2, Tense, 2, 2_000 + (2 * 1_000))] // its 2, then a `while`: still 2
    [InlineData(0, 2, 0, Tense, 2, 2_000 + (2 * 1_000))] // the orc's 2 alone, then its own `while`'s once: still 2
    [InlineData(2, 2, 0, "", 3, 2_000 + (3 * 1_000))] // the brute's 2 and the orc's 2: 3
    [InlineData(2, 2, 2, Tense, 0, 2_000 + (7 * 1_000))] // no cap: every one
    public void A_traits_cap_bounds_a_units_whole_its_types_stacks_included(
        int brutes,
        int orcs,
        int grunts,
        string grunt,
        int cap,
        int grit
    )
    {
        var poke = ", on_poke: [ add: { traits: [ scarred ] } ] ";
        var data = Brutes(
            poke,
            (" ORC ", poke),
            (" GRUNT ", $"{grunt}{poke}"),
            ("SCARRED ", cap > 0 ? $"stacks: {cap}, " : "")
        );
        using var sim = New(data);
        var poker = Poking(sim);

        sim.Step();
        Poke(sim, poker, sim.Content.CompanionOf(data.Find<FamilyEntry>("brute")), brutes);
        Poke(sim, poker, sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), orcs);
        Poke(sim, poker, Grunts(sim, data)[0], grunts);
        Calm(sim, data, 5_000);
        Steps(sim, 2);

        Assert.Equal([grit], Grits(sim, data));
    }

    [Fact]
    public void A_traits_cap_counts_what_a_units_template_holds_with_its_types_stacks()
    {
        // Decision 353: the grunt's data holds `scarred`, orc stacks it twice: 3, at most 2.
        var data = TestSims.Load(
            Written((" ORC ", ", on_poke: [ add: { traits: [ scarred ] } ] "), ("SCARRED ", "stacks: 2, "))
                .Replace("include: [ calm, grit ]", "include: [ calm, grit, scarred ]", StringComparison.Ordinal)
        );
        using var sim = New(data);
        var poker = Poking(sim);

        sim.Step();
        Poke(sim, poker, sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), 2);
        Steps(sim, 2);

        Assert.Equal([4_000], Grits(sim, data));
    }

    [Fact]
    public void A_units_capped_count_follows_its_types_stacks()
    {
        // Decision 353, `stacks: 3`: the grunt's 2, then the orc's 1 and 2 more, then the orc's
        // taken: a grunt counted again whenever its type's count changes, its own kept.
        var data = Load(
            (" ORC ", ", on_poke: [ add: { traits: [ scarred ] } ] "),
            (
                " GRUNT ",
                ", on_poke: [ add: { traits: [ scarred ] } ], on_enter_tense: [ remove: { traits: [ scarred ], scope: faction } ] "
            ),
            ("SCARRED ", "stacks: 3, ")
        );
        using var sim = New(data);
        var poker = Poking(sim);
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));
        var grits = new List<int>();

        sim.Step();
        Poke(sim, poker, Grunts(sim, data)[0], 2);
        grits.Add(Grits(sim, data)[0]);
        for (var i = 0; i < 2; i++)
        {
            Poke(sim, poker, orc, 1);
            Steps(sim, 1);
            grits.Add(Grits(sim, data)[0]);
        }
        Calm(sim, data, 5_000);
        Steps(sim, 2);
        grits.Add(Grits(sim, data)[0]);

        Assert.Equal([4_000, 5_000, 5_000, 4_000], grits);
    }

    [Fact]
    public void A_types_own_stat_counts_its_chains_stacks_at_most_its_cap()
    {
        // Decision 353: orc owns grit; the brute's 2 stacks and its own 2 reach it: 4, at most 3.
        var poke = ", on_poke: [ add: { traits: [ scarred ] } ] ";
        var data = Brutes(poke, (" ORC ", $", include: [ grit ]{poke}"), ("SCARRED ", "stacks: 3, "));
        using var sim = New(data);
        var poker = Poking(sim);
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));

        sim.Step();
        Poke(sim, poker, sim.Content.CompanionOf(data.Find<FamilyEntry>("brute")), 2);
        Poke(sim, poker, orc, 2);
        Steps(sim, 2);

        Assert.Equal(5_000, sim.World.GetStat(orc, Stat(sim, data, "grit")).Value);
        Assert.Contains(
            sim.Content.TemplateTraitsOf(sim.World, "factions", "orc")!, // !: orc has a companion
            static l => l.Text == "scarred ×2 (at most 3)"
        );
    }

    [Fact]
    public void A_types_own_zone_holding_a_trait_counts_its_once_with_its_stacks()
    {
        // Decisions 288 and 351: orc owns calm and grit; its own calm, 0, is raging, whose zone
        // includes `scarred`; poked twice, its own grit counts the zone's once and both stacks.
        var data = TestSims.Load(
            Written((" ORC ", ", include: [ calm, grit ], on_poke: [ add: { traits: [ scarred ] } ] "))
                .Replace("raging: { from: 0 }", "raging: { from: 0, include: [ scarred ] }", StringComparison.Ordinal)
        );
        using var sim = New(data);
        var poker = Poking(sim);
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));

        sim.Step();
        var zoned = sim.World.GetStat(orc, Stat(sim, data, "grit")).Value;
        Poke(sim, poker, orc, 2);
        Steps(sim, 2);

        Assert.Equal((3_000, 5_000), (zoned, sim.World.GetStat(orc, Stat(sim, data, "grit")).Value));
    }

    [Fact]
    public void An_add_keeps_its_stack_up_to_the_cap_of_its_own_whatever_else_holds_it()
    {
        // Decision 354, its example: `stacks: 5`, orc holding 3; a grunt poked four times keeps 4,
        // 5 counting, its list saying so; the orc's taken, its own 4 count.
        var data = Load(
            (" ORC ", ", on_poke: [ add: { traits: [ scarred ] } ] "),
            (
                " GRUNT ",
                ", on_poke: [ add: { traits: [ scarred ] } ], on_enter_tense: [ remove: { traits: [ scarred ], scope: faction } ] "
            ),
            ("SCARRED ", "stacks: 5, ")
        );
        using var sim = New(data);
        var poker = Poking(sim);
        var grunt = Grunts(sim, data)[0];

        sim.Step();
        Poke(sim, poker, sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), 3);
        Poke(sim, poker, grunt, 4);
        Steps(sim, 1);
        var capped = Grits(sim, data)[0];
        var listed = sim.Content.TraitsOf(sim.World, grunt);
        Calm(sim, data, 5_000);
        Steps(sim, 2);

        Assert.Equal((7_000, 6_000), (capped, Grits(sim, data)[0]));
        Assert.Contains(listed, static l => l.Text == "scarred ×4 (at most 5)" && l.Source == "on_poke ×4");
        Assert.Contains(
            listed,
            static l =>
                l.Text == "scarred ×3 (at most 5)"
                && l.Source.StartsWith("on_poke ×3, held by orc", StringComparison.Ordinal)
        );
        Assert.Contains(sim.Content.TraitsOf(sim.World, grunt), static l => l.Text == "scarred ×4");
    }

    [Fact]
    public void A_stack_added_while_another_source_holds_the_trait_at_the_cap_counts_once_it_goes()
    {
        // Decision 354, `stacks: 3`: tense gives `scarred`, poked thrice: 2, 3, 3, its 3 kept; out of
        // tense, its 3 alone: 3; poked again at its cap, still 3.
        var data = Load(
            (" GRUNT ", $"{Tense}, on_poke: [ add: {{ traits: [ scarred ] }} ] "),
            ("SCARRED ", "stacks: 3, ")
        );
        using var sim = New(data);
        var poker = Poking(sim);
        var grunt = Grunts(sim, data)[0];
        var grits = new List<int>();

        sim.Step();
        Calm(sim, data, 5_000);
        sim.Step();
        for (var i = 0; i < 3; i++)
        {
            Poke(sim, poker, grunt, 1);
            grits.Add(Grits(sim, data)[0]);
        }
        Calm(sim, data, 3_000);
        sim.Step();
        grits.Add(Grits(sim, data)[0]);
        Poke(sim, poker, grunt, 1);
        grits.Add(Grits(sim, data)[0]);

        Assert.Equal([4_000, 5_000, 5_000, 5_000, 5_000], grits);
        Assert.Contains(sim.Content.TraitsOf(sim.World, grunt), static l => l.Text == "scarred ×3 (at most 3)");
    }

    [Fact]
    public void A_units_stacks_count_on_top_of_its_types_once_and_stacks()
    {
        // Decisions 331 and 351: orc's `shared` includes `scarred`, its once for every grunt; a grunt
        // poked twice, 1 + 2; orc poked once more, 1 + 1 + 2.
        var data = Load(
            (" ORC ", ", include: [ scarred ], on_poke: [ add: { traits: [ scarred ] } ] "),
            (" GRUNT ", ", on_poke: [ add: { traits: [ scarred ] } ] ")
        );
        using var sim = New(data);
        var poker = Poking(sim);

        sim.Step();
        Poke(sim, poker, Grunts(sim, data)[0], 2);
        Steps(sim, 1);
        var own = Grits(sim, data)[0];
        Poke(sim, poker, sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), 1);
        Steps(sim, 2);

        Assert.Equal((5_000, 6_000), (own, Grits(sim, data)[0]));
        Assert.Contains(
            sim.Content.TemplateTraitsOf(sim.World, "factions", "orc")!, // !: orc has a companion
            static l => l.Text == "scarred" && l.Source == "on_poke ×1"
        );
    }

    [Fact]
    public void Once_its_units_read_a_types_stacks_nothing_reads_as_flipped()
    {
        // Decision 353: a change of what orc counts flips the trait for its units once, not every tick.
        var data = Load((" ORC ", ", on_poke: [ add: { traits: [ scarred ] } ] "));
        using var sim = New(data);
        var poker = Poking(sim);
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));
        var passed = new ulong[sim.Content.Companions.Passed.Words];
        var own = sim.Content.Companions.Live.Words;

        sim.Step();
        Poke(sim, poker, orc, 1);
        Steps(sim, 3);
        sim.World.GetWords(orc, sim.Content.Companions.Passed, passed);

        Assert.Equal([3_000], Grits(sim, data));
        Assert.All(passed.AsSpan(own, own).ToArray(), static word => Assert.Equal(0UL, word));
    }

    private static void Steps(Sim sim, int count)
    {
        for (var i = 0; i < count; i++)
            sim.Step();
    }

    private static DataLoad Loaded(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    [Theory]
    [InlineData("0")]
    // What the sim's caps hold, an int: 2^32 + 1 would be a cap of 1, 2^31 a negative one.
    [InlineData("2147483648")]
    [InlineData("4294967297")]
    public void A_traits_cap_is_a_whole_number_of_at_least_one_and_at_most_an_ints(string cap)
    {
        var load = Loaded(Written(("SCARRED ", $"stacks: {cap}, ")));

        Assert.Contains(
            load.Diagnostics,
            static d => d.Severity == Severity.Error && d.Message.Contains("stacks", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void The_largest_cap_an_int_holds_is_kept()
    {
        var loaded = Load(
            ("SCARRED ", "stacks: 2147483647, "),
            (" GRUNT ", ", on_poke: [ add: { traits: [ scarred ] } ] ")
        );

        Assert.Equal(int.MaxValue, loaded.TraitCap(loaded.Find<TraitEntry>("scarred").Index));
    }

    [Fact]
    public void Baked_content_builds_a_traits_cap_as_the_yaml_does()
    {
        var loaded = Load(("SCARRED ", "stacks: 3, "), (" GRUNT ", ", on_poke: [ add: { traits: [ scarred ] } ] "));

        Assert.Equal(loaded.Dump(), BakeTests.Baked(loaded).Dump());
        Assert.Contains("traits.scarred.stacks: 3", loaded.Dump(), StringComparison.Ordinal);
    }
}
