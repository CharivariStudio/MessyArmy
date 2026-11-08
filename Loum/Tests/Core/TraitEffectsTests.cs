using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// Named traits added and removed by effects (decisions 249, 250 and 346 to 348): a unit's own
/// until removed, whatever else gives them; at a type its own, every unit below holding them, its
/// <c>shared</c> includes removable, never its units' data; counted once the pass's last hook ran.
/// </summary>
public sealed class TraitEffectsTests
{
    // Grunts and brawlers are orcs at 30 calm (raging), scouts elves at 70 (serene); everyone's grit
    // starts at 20. `bold` adds 10 grit, `loud` includes it. Tokens are each test's changes.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families: { types: { brute: { traits: {} } } }
        factions:
          types:
            orc: { is: brute, traits: {}, shared: { average: [ calm.value ] ORC } }
            elf: { is: brute, traits: {} }
        units:
          types:
            grunt: { is: orc, traits: { include: [ calm, grit INCLUDE ], calm: { stats: { value: { start: 30 } } } GRUNT } }
            brawler: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 30 } } } } }
            scout: { is: elf, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70 } } } } }
        traits:
          types:
            calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
            grit: { stats: { value: { start: 20, max: 100 } } }
            bold: { modifiers: [ { stat: grit.value, flat: 10 } ] }
            loud: { include: [ bold ] }
            proud: { stats: { value: { start: 10, max: 100 } } }
            TRAITS
        """;

    private static string Written(params (string Token, string Written)[] changes)
    {
        var text = Text;
        foreach (var (token, written) in changes)
        {
            Assert.Contains(token, text, StringComparison.Ordinal);
            text = text.Replace(token, written, StringComparison.Ordinal);
        }
        foreach (var token in new[] { " ORC ", " INCLUDE ", " GRUNT " })
            text = text.Replace(token, " ", StringComparison.Ordinal);
        return text.Replace("TRAITS", "", StringComparison.Ordinal);
    }

    private static GameData Load(params (string Token, string Written)[] changes) => TestSims.Load(Written(changes));

    private static Sim New(GameData data, int grunts = 2, int brawlers = 0, int scouts = 0, int threads = 1)
    {
        var start = SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), grunts);
        if (brawlers > 0)
            start = start.Spawn(data.Find<UnitEntry>("brawler"), brawlers);
        if (scouts > 0)
            start = start.Spawn(data.Find<UnitEntry>("scout"), scouts);
        return new Sim(1, data, start, threads, rowsPerWorker: 1);
    }

    private static List<Entity> Units(Sim sim, GameData data, string unit)
    {
        var prefab = sim.Content.PrefabOf(data.Find<UnitEntry>(unit));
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

    // Each unit's grit as read, its modifiers counted, in sim units: 30 is 3_000.
    private static int[] Grits(Sim sim, GameData data, string unit) =>
        [
            .. Units(sim, data, unit)
                .AsValueEnumerable()
                .Select(u => sim.World.GetStat(u, Stat(sim, data, "grit")).Value),
        ];

    // Whether the unit holds the named trait in play: its own bits.
    private static bool Holds(Sim sim, GameData data, Entity unit, string trait)
    {
        var words = new ulong[sim.Content.Bits.Own.Words];
        sim.World.GetWords(unit, sim.Content.Bits.Own, words);
        return TraitBits.Test(words, data.Find<TraitEntry>(trait).Index);
    }

    private static void Calm(Sim sim, GameData data, string unit, int value)
    {
        foreach (var u in Units(sim, data, unit))
            sim.World.Set(u, Stat(sim, data, "calm"), new StatValue { Value = value });
    }

    private static void Steps(Sim sim, int count)
    {
        for (var i = 0; i < count; i++)
            sim.Step();
    }

    // Pokes its target once, on the next tick's pass: a game's system raising a declared event.
    private sealed class Poker(SystemSetup setup) : ISystem
    {
        private readonly EventPublisher<Poked> _publisher = setup.Publisher<Poked>();

        public Entity Target { get; set; }

        public void Run(in Tick tick)
        {
            if (Target.IsNone)
                return;
            _publisher.Publish(new Poked(Target));
            Target = Entity.None;
        }
    }

    private static Poker Poking(Sim sim)
    {
        Poker? poker = null;
        sim.Add(setup => poker = new Poker(setup));
        return poker!; // !: Add ran the factory
    }

    [Fact]
    public void An_add_gives_a_unit_the_trait_with_what_it_includes_and_a_remove_takes_it_back()
    {
        var data = Load(
            (" GRUNT ", ", on_poke: [ add: { traits: [ loud ] } ], on_enter_tense: [ remove: { traits: [ loud ] } ] ")
        );
        using var sim = New(data, grunts: 1);
        var poker = Poking(sim);
        var grunt = Units(sim, data, "grunt")[0];

        poker.Target = grunt;
        sim.Step();
        var given = (Holds(sim, data, grunt, "loud"), Holds(sim, data, grunt, "bold"), Grits(sim, data, "grunt")[0]);
        Calm(sim, data, "grunt", 5_000);
        sim.Step();

        Assert.Equal((true, true, 3_000), given); // `bold` through `loud`: +10
        Assert.Equal(
            (false, false, 2_000),
            (Holds(sim, data, grunt, "loud"), Holds(sim, data, grunt, "bold"), Grits(sim, data, "grunt")[0])
        );
    }

    [Fact]
    public void What_effects_add_counts_once_the_passs_last_hook_has_run()
    {
        // Decision 347: on tick 1 the grunt enters raging and is poked; `famished`, added by the
        // enter, doesn't hear that poke, only the next tick's.
        var data = Load(
            (" GRUNT ", ", on_enter_raging: [ add: { traits: [ famished ] } ] "),
            ("TRAITS", "famished: { on_poke: [ add: { stat: grit.value, amount: -5 } ] }")
        );
        using var sim = New(data, grunts: 1);
        var poker = Poking(sim);
        var grunt = Units(sim, data, "grunt")[0];

        poker.Target = grunt;
        sim.Step();
        var first = Grits(sim, data, "grunt")[0];
        poker.Target = grunt;
        sim.Step();

        Assert.Equal(2_000, first);
        Assert.Equal([1_500], Grits(sim, data, "grunt"));
    }

    [Fact]
    public void An_effects_add_is_a_source_of_its_own_and_a_remove_never_beats_a_condition()
    {
        // Decision 348: tense grants `bold`; a poke while tense adds it too, so leaving tense keeps
        // it. Decision 250: the serene grant's `bold` stays through the poke's remove.
        var data = Load(
            (
                " GRUNT ",
                ", while: [ { when: { has: tense }, grants: { include: [ bold ] } } ], on_poke: [ add: { traits: [ bold ] } ] "
            )
        );
        using var sim = New(data, grunts: 1);
        var poker = Poking(sim);
        var grunt = Units(sim, data, "grunt")[0];

        sim.Step();
        Calm(sim, data, "grunt", 5_000); // tense: granted
        sim.Step();
        poker.Target = grunt; // added while granted
        sim.Step();
        Calm(sim, data, "grunt", 3_000); // raging: the grant stops
        Steps(sim, 2);

        Assert.True(Holds(sim, data, grunt, "bold"));
        Assert.Equal([3_000], Grits(sim, data, "grunt"));
    }

    [Fact]
    public void A_remove_takes_only_what_effects_gave_a_unit_never_a_conditions()
    {
        // Decision 250: raging grants `bold`; the poke's remove leaves it, the `while` holding.
        var data = Load(
            (
                " GRUNT ",
                ", while: [ { when: { has: raging }, grants: { include: [ bold ] } } ], on_poke: [ remove: { traits: [ bold ] } ], on_enter_serene: [ add: { traits: [ bold ] } ] "
            )
        );
        using var sim = New(data, grunts: 1);
        var poker = Poking(sim);
        var grunt = Units(sim, data, "grunt")[0];

        sim.Step();
        poker.Target = grunt;
        Steps(sim, 2);

        Assert.True(Holds(sim, data, grunt, "bold"));
        Assert.Equal([3_000], Grits(sim, data, "grunt"));
    }

    [Fact]
    public void An_add_at_a_type_passes_down_to_every_unit_below_and_a_remove_takes_it_back()
    {
        // Decisions 272 and 346: orc's average raging gives orc `bold`, every grunt holding it; tense, it goes.
        var data = Load(
            (
                " ORC ",
                ", on_enter_raging: [ add: { traits: [ bold ] } ], on_exit_raging: [ remove: { traits: [ bold ] } ] "
            )
        );
        using var sim = New(data, grunts: 2, scouts: 1);

        Steps(sim, 2);
        var raging = Grits(sim, data, "grunt");
        Calm(sim, data, "grunt", 5_000);
        Steps(sim, 2);

        Assert.Equal([3_000, 3_000], raging);
        Assert.Equal([2_000, 2_000], Grits(sim, data, "grunt"));
        Assert.Equal([2_000], Grits(sim, data, "scout")); // an elf: nothing of orc's
    }

    [Fact]
    public void A_remove_at_a_type_takes_its_shared_include_never_its_units_data_and_an_add_gives_it_back()
    {
        // Decision 346: orc's `shared` includes `bold`; the grunts' data does too, the brawlers'
        // doesn't. Taken from orc on a grunt's poke, the brawlers lose it, the grunts keep theirs;
        // given back in tense with a stack: `shared`'s once and the add's (decision 351).
        var data = Load(
            (" ORC ", ", include: [ bold ] "),
            (" INCLUDE ", ", bold "),
            (
                " GRUNT ",
                ", on_poke: [ remove: { traits: [ bold ], scope: faction } ], on_enter_tense: [ add: { traits: [ bold ], scope: faction } ] "
            )
        );
        using var sim = New(data, grunts: 1, brawlers: 1);
        var poker = Poking(sim);
        var grunt = Units(sim, data, "grunt")[0];

        sim.Step();
        var before = (Grits(sim, data, "grunt")[0], Grits(sim, data, "brawler")[0]);
        poker.Target = grunt;
        Steps(sim, 2);
        var removed = (Grits(sim, data, "grunt")[0], Grits(sim, data, "brawler")[0]);
        Calm(sim, data, "grunt", 5_000);
        Steps(sim, 2);

        Assert.Equal((3_000, 3_000), before);
        Assert.Equal((3_000, 2_000), removed);
        Assert.Equal((4_000, 4_000), (Grits(sim, data, "grunt")[0], Grits(sim, data, "brawler")[0]));
    }

    [Fact]
    public void An_added_traits_whiles_run_the_tick_it_comes()
    {
        // Decision 252: `rally` carries a `while`; the while service evaluates it the tick it's added.
        var data = Load(
            (" GRUNT ", ", on_poke: [ add: { traits: [ rally ] } ] "),
            ("TRAITS", "rally: { while: [ { when: { has: raging }, grants: { include: [ bold ] } } ] }")
        );
        using var sim = New(data, grunts: 1);
        var poker = Poking(sim);
        var grunt = Units(sim, data, "grunt")[0];

        sim.Step();
        poker.Target = grunt;
        sim.Step();

        Assert.True(Holds(sim, data, grunt, "rally"));
        Assert.True(Holds(sim, data, grunt, "bold"));
        Assert.Equal([3_000], Grits(sim, data, "grunt"));
    }

    [Fact]
    public void A_linked_stat_starts_when_an_effect_adds_its_trait()
    {
        // Decision 305: `proud.value` sleeps until `proud` comes, then starts at 10.
        var data = Load((" GRUNT ", ", on_poke: [ add: { traits: [ proud ] } ] "));
        using var sim = New(data, grunts: 1);
        var poker = Poking(sim);
        var grunt = Units(sim, data, "grunt")[0];

        sim.Step();
        poker.Target = grunt;
        sim.Step();

        Assert.True(Holds(sim, data, grunt, "proud"));
        Assert.Equal(1_000, sim.World.Get<StatValue>(grunt, Stat(sim, data, "proud")).Value);
    }

    [Fact]
    public void Traits_effects_give_the_same_on_one_thread_and_four()
    {
        var data = Load(
            (
                " ORC ",
                ", on_enter_raging: [ add: { traits: [ bold ] } ], on_exit_raging: [ remove: { traits: [ bold ] } ] "
            ),
            (" GRUNT ", ", on_enter_tense: [ add: { traits: [ loud ], chance: 50 } ] ")
        );
        using var one = New(data, grunts: 40, threads: 1);
        using var four = New(data, grunts: 40, threads: 4);

        foreach (var sim in new[] { one, four })
        {
            Steps(sim, 2);
            Calm(sim, data, "grunt", 5_000);
            Steps(sim, 2);
        }

        Assert.Equal(Grits(one, data, "grunt"), Grits(four, data, "grunt"));
        Assert.Contains(3_000, Grits(one, data, "grunt")); // `loud` for some, by chance
        Assert.Contains(2_000, Grits(one, data, "grunt"));
    }

    private static DataLoad Loaded(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    [Theory]
    // Decision 154's rule, as a grant's: never a zone, a trait holding what can't be gained, a tune.
    [InlineData(
        ", on_poke: [ add: { traits: [ raging ] } ] ",
        "",
        Severity.Error,
        "`raging` is a zone of `calm.value`: a unit has its trait only while in that zone (decision 180), so an effect can't add it."
    )]
    [InlineData(
        ", on_poke: [ add: { traits: [ strider ] } ] ",
        "strider: { mobile: { speed: 9 } }",
        Severity.Error,
        "`strider` holds `mobile`, which can't be gained in play yet (decision 154): an effect adds traits holding line traits (`modifiers`), and stats to its subject (decision 305), for now."
    )]
    [InlineData(
        ", on_poke: [ add: { traits: [ boaster ] } ] ",
        "boaster: { include: [ calm ], calm: { stats: { value: { start: 5 } } } }",
        Severity.Error,
        "`boaster` tunes `calm.value`, which an effect can't carry: tune it where its trait is included (decision 283)."
    )]
    // Decisions 250 and 346: what a `remove` takes.
    [InlineData(", on_poke: [ remove: { traits: [ raging ] } ] ", "", Severity.Error, "so an effect can't remove it.")]
    [InlineData(
        ", on_poke: [ remove: { traits: [ loud ] } ] ",
        "",
        Severity.Warning,
        "`remove: { traits: [loud] }`: nothing gives `loud` that a `remove` can take, an effect's `add` or a type's `shared` include (decisions 250 and 346): it can never apply. This effect is left out (decision 281)."
    )]
    [InlineData(
        ", on_poke: [ remove: { traits: [ bold, loud ] } ], on_enter_tense: [ add: { traits: [ bold ] } ] ",
        "",
        Severity.Warning,
        "nothing gives `loud` that a `remove` can take, an effect's `add` or a type's `shared` include (decisions 250 and 346): it can never apply. The rest is kept."
    )]
    // Decision 249: always a list, of traits, each once.
    [InlineData(
        ", on_poke: [ add: { traits: [] } ] ",
        "",
        Severity.Error,
        "`traits` is a list of ids in `traits`, at least one: `traits: [a, b]`."
    )]
    [InlineData(
        ", on_poke: [ add: { traits: bold } ] ",
        "",
        Severity.Error,
        "`traits` is a list of ids in `traits`, at least one"
    )]
    [InlineData(
        ", on_poke: [ add: { traits: [ bold, bold ] } ] ",
        "",
        Severity.Error,
        "`bold` is named twice in `traits`."
    )]
    [InlineData(
        ", on_poke: [ add: { traits: [ bolt ] } ] ",
        "",
        Severity.Warning,
        "`bolt` isn't in `traits`: did you mean `bold`?"
    )]
    public void A_traits_effects_mistakes_are_said_where_written(
        string grunt,
        string traits,
        Severity severity,
        string message
    )
    {
        var load = Loaded(Written((" GRUNT ", grunt), ("TRAITS", traits)));

        Assert.Contains(
            load.Diagnostics,
            d => d.Severity == severity && d.Message.Contains(message, StringComparison.Ordinal)
        );
    }

    [Fact]
    public void A_remove_at_a_type_takes_what_its_shared_block_includes_by_name_only()
    {
        // Decision 346: orc holds `bold` through `loud`, which its `shared` includes; `bold` itself
        // is no include of it, so a `remove` of it there can never apply.
        var load = Loaded(
            Written(
                (" ORC ", ", include: [ loud ] "),
                (" GRUNT ", ", on_poke: [ remove: { traits: [ bold ], scope: faction } ] ")
            )
        );

        var warning = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Warning);
        Assert.Contains("nothing gives `bold` that a `remove` can take", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_gains_a_trait_with_no_shared_block_in_the_data()
    {
        // Decision 348: the types' side is kept for effects alone.
        var text = Written((" GRUNT ", ", on_enter_raging: [ add: { traits: [ bold ], scope: faction } ] "))
            .Replace(", shared: { average: [ calm.value ] }", "", StringComparison.Ordinal);
        var data = TestSims.Load(text);
        using var sim = New(data, grunts: 1, brawlers: 1);

        Steps(sim, 2);

        Assert.Equal([3_000], Grits(sim, data, "grunt"));
        Assert.Equal([3_000], Grits(sim, data, "brawler")); // orc's, every unit below
    }

    [Fact]
    public void A_units_and_a_templates_traits_list_what_effects_gave_them()
    {
        var data = Load(
            (" ORC ", ", on_enter_raging: [ add: { traits: [ loud ] } ] "),
            (" GRUNT ", ", on_poke: [ add: { traits: [ bold ] } ] ")
        );
        using var sim = New(data, grunts: 1);
        var poker = Poking(sim);
        var grunt = Units(sim, data, "grunt")[0];

        poker.Target = grunt;
        Steps(sim, 2);

        var unit = sim.Content.TraitsOf(sim.World, grunt);
        Assert.Contains(unit, static l => l.Text == "bold" && l.Source == "on_poke ×1");
        Assert.Contains(unit, static l => l.Text == "loud" && l.Source == "on_enter_raging ×1, held by orc (factions)");
        var orc = sim.Content.TemplateTraitsOf(sim.World, "factions", "orc")!; // !: orc has a companion
        Assert.Contains(orc, static l => l.Text == "loud" && l.Source == "on_enter_raging ×1");
    }

    [Fact]
    public void Baked_content_builds_the_traits_effects_the_yaml_does()
    {
        var loaded = Load(
            (
                " ORC ",
                ", on_enter_raging: [ add: { traits: [ loud ] } ], on_exit_raging: [ remove: { traits: [ loud ], chance: 50 } ] "
            ),
            (" GRUNT ", ", on_poke: [ add: { traits: [ proud, bold ], scope: faction } ] ")
        );

        Assert.Equal(loaded.Dump(), BakeTests.Baked(loaded).Dump());
        Assert.Contains("remove.traits: [loud]", loaded.Dump(), StringComparison.Ordinal);
        Assert.Contains("add.traits: [bold, proud]", loaded.Dump(), StringComparison.Ordinal); // the ids' order
    }

    [Theory]
    // Decision 339: `on_enter_ragin` names no zone, new and left out.
    [InlineData(
        ", on_enter_ragin: [ add: { traits: [ famished ] } ]",
        " ",
        "",
        Severity.New,
        "`on_enter_ragin` isn't implemented yet"
    )]
    // Decision 343: a zone's own hook, its stat on the type alone: no unit ever hears it.
    [InlineData(
        "",
        ", include: [ pride ] ",
        "\n    pride: { stats: { value: { start: 50, max: 100, zones: { low: { from: 0, on_poke: [ add: { traits: [ famished ] } ] } } } } }",
        Severity.Warning,
        "`on_poke`: no unit holds `pride.value`"
    )]
    // Decision 345: `riot` comes only from a `while` needing `raging`, its hook on entering it never fires.
    [InlineData(
        ", while: [ { when: { has: raging }, grants: { include: [ riot ] } } ]",
        " ",
        "\n    riot: { on_enter_raging: [ add: { traits: [ famished ] } ] }",
        Severity.Warning,
        "`on_enter_raging`: `riot` comes only from `while`s needing `raging`"
    )]
    public void A_hook_left_out_gives_nothing_and_the_bake_builds_the_same_data(
        string grunt,
        string orc,
        string traits,
        Severity severity,
        string message
    )
    {
        // Nothing else gives `famished`: the modifier on its stat is on no unit (decision 307), as
        // the builder finds, given the data without the hook.
        var load = Loaded(
            Written(
                (" GRUNT ", $"{grunt}, modifiers: [ {{ stat: famished.value, flat: 1 }} ] "),
                (" ORC ", orc),
                ("TRAITS", $"famished: {{ stats: {{ value: {{ start: 0, max: 10 }} }} }}{traits}")
            )
        );

        Assert.Contains(
            load.Diagnostics,
            d => d.Severity == severity && d.Message.StartsWith(message, StringComparison.Ordinal)
        );
        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Severity == Severity.Warning
                && d.Message.StartsWith(
                    "`modifiers: { stat: famished.value, flat: 1 }`: `famished.value` is on no unit",
                    StringComparison.Ordinal
                )
        );
        Assert.NotNull(load.Data);
        Assert.Equal(load.Data.Dump(), BakeTests.Baked(load.Data).Dump());
    }

    [Fact]
    public void A_hook_left_out_with_only_a_scoped_modifier_gives_the_types_nothing()
    {
        // Decision 345: `riot` comes only from a `while` needing `raging`, so its hook on entering it never
        // fires: left out, so nothing gives a type anything, and a type side built for it would have the
        // loaded data run differently from the baked.
        var load = Loaded(
            Written(
                (" GRUNT ", ", while: [ { when: { has: raging }, grants: { include: [ riot ] } } ] "),
                ("TRAITS", "riot: { on_enter_raging: [ add: { stat: grit.value, flat: 10, scope: faction } ] }")
            )
        );

        Assert.NotNull(load.Data);
        Assert.False(load.Data.TypesGain);
    }

    [Fact]
    public void A_shared_hooks_scoped_add_gives_that_level_what_runs_there()
    {
        // Decision 348: orc's average raging gives brute `rally`, whose `while` runs on brute: every
        // brute's unit, an elf's scout as orc's grunt, gets `bold`.
        var data = Load(
            (" ORC ", ", on_enter_raging: [ add: { traits: [ rally ], scope: family } ] "),
            ("TRAITS", "rally: { while: [ { when: { is: families.brute }, grants: { include: [ bold ] } } ] }")
        );
        using var sim = New(data, grunts: 1, scouts: 1);

        Steps(sim, 3);

        Assert.Equal([3_000], Grits(sim, data, "grunt"));
        Assert.Equal([3_000], Grits(sim, data, "scout"));
    }

    [Fact]
    public void A_named_traits_scoped_add_reaches_the_levels_of_the_units_that_can_hold_it_only()
    {
        // `rioter` comes only to grunts, orcs: its scoped add can give orc `proud`, never elf.
        var data = Load(
            (" GRUNT ", ", while: [ { when: { has: raging }, grants: { include: [ rioter ] } } ] "),
            ("TRAITS", "rioter: { on_enter_tense: [ add: { traits: [ proud ], scope: faction } ] }")
        );
        var proud = data.Find<TraitEntry>("proud").Index;

        Assert.True(data.TypeSharedOf(typeof(FactionEntry), data.Find<FactionEntry>("orc").Index)?.Holds(proud));
        Assert.NotEqual(
            true,
            data.TypeSharedOf(typeof(FactionEntry), data.Find<FactionEntry>("elf").Index)?.Holds(proud)
        );
    }

    [Fact]
    public void An_added_traits_whiles_run_the_tick_it_comes_on_a_unit_holding_no_stat()
    {
        // Decision 348: a stone holds no stat, so no mark finds it: the while service visits every
        // unit that tick instead.
        var text = Written(
                (
                    "TRAITS",
                    "rally: { while: [ { when: { is: units.stone }, grants: { include: [ mark ] } } ] }\n    mark: {}"
                )
            )
            .Replace(
                "    scout:",
                "    stone: { is: orc, traits: { on_poke: [ add: { traits: [ rally ] } ] } }\n    scout:",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("stone"), 1).Spawn(data.Find<UnitEntry>("grunt"), 1),
            threads: 1,
            rowsPerWorker: 1
        );
        var poker = Poking(sim);
        var stone = Units(sim, data, "stone")[0];

        Steps(sim, 2);
        poker.Target = stone;
        sim.Step();

        Assert.True(Holds(sim, data, stone, "rally"));
        Assert.True(Holds(sim, data, stone, "mark"));
    }

    [Fact]
    public void A_linked_stat_starts_when_a_trait_an_effect_gave_adds_its_trait()
    {
        // Decision 305 through two effects: the poke gives `herald`, whose own hook gives `proud`
        // in tense: the grunts' prefab carries `proud.value` for it.
        var data = Load(
            (" GRUNT ", ", on_poke: [ add: { traits: [ herald ] } ] "),
            ("TRAITS", "herald: { on_enter_tense: [ add: { traits: [ proud ] } ] }")
        );
        using var sim = New(data, grunts: 1);
        var poker = Poking(sim);
        var grunt = Units(sim, data, "grunt")[0];

        poker.Target = grunt;
        sim.Step();
        Calm(sim, data, "grunt", 5_000);
        Steps(sim, 2);

        Assert.True(Holds(sim, data, grunt, "proud"));
        Assert.Equal(1_000, sim.World.Get<StatValue>(grunt, Stat(sim, data, "proud")).Value);
    }

    [Fact]
    public void A_scoped_add_gives_the_type_its_own_stat_never_its_units()
    {
        // Decisions 334 and 348: `proud` given to orc is orc's own stat, started at 10; the grunts
        // below hold no `proud.value` of their own.
        var data = Load((" GRUNT ", ", on_enter_tense: [ add: { traits: [ proud ], scope: faction } ] "));
        using var sim = New(data, grunts: 1);
        var grunt = Units(sim, data, "grunt")[0];
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));
        var proud = Stat(sim, data, "proud");

        sim.Step();
        Calm(sim, data, "grunt", 5_000);
        Steps(sim, 3);

        Assert.False(sim.World.Has<StatValue>(grunt, proud));
        Assert.Equal(1_000, sim.World.GetStat(orc, proud).Value);
    }

    [Fact]
    public void A_zones_scoped_add_reaches_the_level_of_the_units_holding_its_stat()
    {
        // Decisions 343 and 348: tense's own hook, on each grunt entering it, gives orc `bold`,
        // every grunt below then holding it, once a stack: two grunts, two (decision 351).
        var text = Written()
            .Replace(
                "tense: { from: 40 }",
                "tense: { from: 40, on_enter_tense: [ add: { traits: [ bold ], scope: faction } ] }",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        using var sim = New(data, grunts: 2);

        sim.Step();
        Calm(sim, data, "grunt", 5_000);
        Steps(sim, 2);

        Assert.Equal([4_000, 4_000], Grits(sim, data, "grunt"));
    }

    [Fact]
    public void A_remove_that_can_never_apply_is_left_out()
    {
        // Decision 281: said, and gone from its hook.
        var load = Loaded(Written((" GRUNT ", ", on_poke: [ remove: { traits: [ loud ] } ] ")));

        var grunt = load.Data!.Find<UnitEntry>("grunt").Index; // !: a warning, no error
        var block = Assert
            .Single(load.Data.HookBlocks(), b => b.Section == typeof(UnitEntry) && b.Index == grunt)
            .Block;
        Assert.Empty(Assert.Single(block.Hooks).Effects);
    }

    [Fact]
    public void An_effect_naming_one_trait_that_isnt_is_left_out_whole()
    {
        // Decision 306: `bolt` leads nowhere, so `bold` isn't given either.
        var load = Loaded(Written((" GRUNT ", ", on_poke: [ add: { traits: [ bold, bolt ] } ] ")));

        var grunt = load.Data!.Find<UnitEntry>("grunt").Index; // !: a warning, no error
        var block = Assert
            .Single(load.Data.HookBlocks(), b => b.Section == typeof(UnitEntry) && b.Index == grunt)
            .Block;
        Assert.Empty(Assert.Single(block.Hooks).Effects);
    }

    [Fact]
    public void A_scoped_add_gives_a_unit_nothing_of_its_own()
    {
        // Decision 348: `proud` given to orc is never a grunt's own, so a grunt's modifier on
        // `proud.value` can never apply (decision 307).
        var load = Loaded(
            Written(
                (
                    " GRUNT ",
                    ", modifiers: [ { stat: proud.value, flat: 1 } ], on_enter_tense: [ add: { traits: [ proud ], scope: faction } ] "
                )
            )
        );

        Assert.Contains(
            load.Diagnostics,
            static d => d.Severity == Severity.Warning && d.Message.Contains("proud.value", StringComparison.Ordinal)
        );
    }
}
