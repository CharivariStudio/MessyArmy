using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// Hooks and the one-shot <c>add</c> (decisions 248, 252, 270, 271 and 337 to 342): an event fires
/// the hooks of every trait its subject holds, adding up down its chain; a zone's events fire on
/// its first zone and on each change; a <c>shared</c> hook fires once on the type, its effect where
/// the stat lives; a scope reaches a level of the subject's chain or a named template; draws depend
/// on the seed, line, subject and tick only; a declared event fires on its subject.
/// </summary>
public sealed class HooksTests
{
    // Grunts are orcs at 30 calm (raging), scouts elves at 70 (serene); everyone's grit starts at
    // 20. orc averages calm by templates: raging. Tokens are each test's changes.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families: { types: { brute: { traits: { BRUTE } } } }
        factions:
          types:
            orc: { is: brute, traits: {}, shared: { average: [ calm.value ] ORC } }
            elf: { is: brute, traits: {} }
        units:
          types:
            grunt: { is: orc, traits: { include: [ calm, grit INCLUDE ], calm: { stats: { value: { start: 30 } } } GRUNT } }
            scout: { is: elf, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70 } } } } }
        traits:
          types:
            calm: { stats: { value: { start: 0, max: 100, margin: 2, zones: { raging: { from: 0 }, tense: { from: 40 }, serene: { from: 60 } } } } }
            grit: { stats: { value: { start: 20, max: 100 } } }
            fiery: { on_enter_raging: [ add: { stat: grit.value, amount: 5 } ] }
        """;

    private static string Written(params (string Token, string Written)[] changes)
    {
        var text = Text;
        foreach (var (token, written) in changes)
        {
            Assert.Contains(token, text, StringComparison.Ordinal);
            text = text.Replace(token, written, StringComparison.Ordinal);
        }
        foreach (var token in new[] { " BRUTE ", " ORC ", " INCLUDE ", " GRUNT " })
            text = text.Replace(token, " ", StringComparison.Ordinal);
        return text;
    }

    private static GameData Load(params (string Token, string Written)[] changes) => TestSims.Load(Written(changes));

    private static Sim New(GameData data, int grunts = 2, int scouts = 2, int threads = 1, ulong seed = 1)
    {
        var start = SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), grunts);
        if (scouts > 0)
            start = start.Spawn(data.Find<UnitEntry>("scout"), scouts);
        return new Sim(seed, data, start, threads, rowsPerWorker: 1);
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

    // Each unit's grit as read, in sim units: 30 is 3_000.
    private static int[] Grits(Sim sim, GameData data, string unit) =>
        [
            .. Units(sim, data, unit)
                .AsValueEnumerable()
                .Select(u => sim.World.GetStat(u, Stat(sim, data, "grit")).Value),
        ];

    private static void Steps(Sim sim, int count)
    {
        for (var i = 0; i < count; i++)
            sim.Step();
    }

    // Each tick's applied effects, read as a system does.
    private sealed class Applied(SystemSetup setup) : ISystem
    {
        private readonly EventReader<EffectApplied> _reader = setup.Events<EffectApplied>();

        public List<(EffectApplied Applied, string Text)> Seen { get; } = [];

        public void Run(in Tick tick)
        {
            foreach (var applied in _reader.Read())
                Seen.Add((applied, setup.EffectText(applied.Effect)));
        }
    }

    // Pokes its target once, on the tick after it's set: a game's system raising a declared event.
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

    [Fact]
    public void A_units_hook_fires_on_its_first_zone_and_on_each_change()
    {
        var data = Load(
            (
                " GRUNT ",
                ", on_enter_raging: [ add: { stat: grit.value, amount: 10 } ], on_exit_raging: [ add: { stat: grit.value, amount: -3 } ], on_enter_tense: [ add: { stat: grit.value, amount: 1 } ] "
            )
        );
        using var sim = New(data);
        var first = Units(sim, data, "grunt")[0];

        sim.Step();
        var placed = Grits(sim, data, "grunt");
        sim.World.Set(first, Stat(sim, data, "calm"), new StatValue { Value = 5_000 }); // tense
        sim.Step();

        Assert.Equal([3_000, 3_000], placed); // decision 339: its first zone is entered
        Assert.Equal([2_800, 3_000], Grits(sim, data, "grunt")); // left raging (-3), entered tense (+1)
        Assert.Equal([2_000, 2_000], Grits(sim, data, "scout")); // serene: no hook
    }

    [Fact]
    public void Every_trait_a_unit_holds_fires_its_hooks_adding_up_down_its_chain()
    {
        // Decision 270: the family's, the unit's own, and a named trait's it includes.
        var data = Load(
            (" BRUTE ", " on_enter_raging: [ add: { stat: grit.value, amount: 1 } ] "),
            (" INCLUDE ", ", fiery "),
            (" GRUNT ", ", on_enter_raging: [ add: { stat: grit.value, amount: 10 } ] ")
        );
        using var sim = New(data);

        sim.Step();

        Assert.Equal([3_600, 3_600], Grits(sim, data, "grunt")); // 20 + 1 + 10 + 5
        Assert.Equal([2_000, 2_000], Grits(sim, data, "scout")); // serene: the family's hook answers raging only
    }

    [Theory]
    // Each within grit's limits, 0 to 100, from 20: the second line starts where the first stopped.
    [InlineData(500, -500, 0)]
    [InlineData(-500, 500, 10_000)]
    public void A_one_shot_stays_within_its_stats_limits(int first, int second, int grit)
    {
        var data = Load(
            (
                " GRUNT ",
                $", on_enter_raging: [ add: {{ stat: grit.value, amount: {first} }}, add: {{ stat: grit.value, amount: {second} }} ] "
            )
        );
        using var sim = New(data);

        sim.Step();

        Assert.Equal([grit, grit], Grits(sim, data, "grunt"));
    }

    [Fact]
    public void A_shared_hook_fires_once_on_the_type_its_one_shot_on_every_unit_below()
    {
        // Decisions 271 and 338: orc's average is raging; orc doesn't own grit, every grunt gets +5 once.
        var data = Load((" ORC ", ", on_enter_raging: [ add: { stat: grit.value, amount: 5 } ] "));
        using var sim = New(data, grunts: 3);
        Applied? applied = null;
        sim.Add(setup => applied = new Applied(setup));

        Steps(sim, 2);

        Assert.Equal([2_500, 2_500, 2_500], Grits(sim, data, "grunt"));
        Assert.Equal([2_000, 2_000], Grits(sim, data, "scout"));
        var (once, text) = Assert.Single(applied!.Seen); // !: Add ran the factory
        Assert.Equal(
            (sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), default(SimId), 500L),
            (once.Subject, once.Unit, once.Amount)
        );
        Assert.Equal("add: { stat: grit.value, amount: 5 }", text);
    }

    [Fact]
    public void A_shared_hook_on_a_stat_its_type_owns_changes_the_types_own()
    {
        var data = Load((" ORC ", ", include: [ grit ], on_enter_raging: [ add: { stat: grit.value, amount: 5 } ] "));
        using var sim = New(data);
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));

        Steps(sim, 2);

        Assert.Equal(2_500, sim.World.GetStat(orc, Stat(sim, data, "grit")).Value);
        Assert.Equal([2_000, 2_000], Grits(sim, data, "grunt"));
    }

    [Theory]
    // Each of 3 grunts entering raging fires once: at its faction, every grunt +2 each time.
    [InlineData("faction", 2_600, 2_000)]
    // At a named template, elf's scouts +2 each time, the grunts none.
    [InlineData("factions.elf", 2_000, 2_600)]
    // At its own type, the grunts.
    [InlineData("type", 2_600, 2_000)]
    public void A_scope_reaches_its_level_of_the_subjects_chain_or_a_named_template(string scope, int grunt, int scout)
    {
        var data = Load((" GRUNT ", $", on_enter_raging: [ add: {{ stat: grit.value, amount: 2, scope: {scope} }} ] "));
        using var sim = New(data, grunts: 3, scouts: 2);

        sim.Step();

        Assert.All(Grits(sim, data, "grunt"), g => Assert.Equal(grunt, g));
        Assert.All(Grits(sim, data, "scout"), s => Assert.Equal(scout, s));
    }

    [Fact]
    public void A_ranged_amount_is_drawn_per_subject_the_same_whatever_else_the_data_writes()
    {
        // Decision 340: each grunt its own draw, from its seed, line, id and tick.
        const string Ranged = ", on_enter_raging: [ add: { stat: grit.value, amount: { min: 1, max: 9 } } ] ";
        int[] Run(ulong seed, params (string, string)[] more)
        {
            var data = Load([(" GRUNT ", Ranged), .. more]);
            using var sim = New(data, grunts: 30, scouts: 0, seed: seed);
            sim.Step();
            return Grits(sim, data, "grunt");
        }

        var drawn = Run(1);
        Assert.All(drawn, g => Assert.InRange(g, 2_100, 2_900));
        Assert.True(drawn.AsValueEnumerable().Distinct().Count() > 3);
        Assert.Equal(drawn, Run(1));
        Assert.NotEqual(drawn, Run(2));
        // A line added before it in its own hook draws its own (decision 340): these don't move.
        var before = Load(
            (
                " GRUNT ",
                ", on_enter_raging: [ add: { stat: calm.value, amount: { min: 1, max: 9 } }, add: { stat: grit.value, amount: { min: 1, max: 9 } } ] "
            )
        );
        using (var sim = New(before, grunts: 30, scouts: 0, seed: 1))
        {
            sim.Step();
            Assert.Equal(drawn, Grits(sim, before, "grunt"));
        }
        // Another line elsewhere draws its own: these don't move.
        Assert.Equal(
            drawn,
            Run(1, (" BRUTE ", " on_enter_raging: [ add: { stat: calm.value, amount: { min: 1, max: 9 } } ] "))
        );
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 40)]
    public void A_chance_applies_that_often(int chance, int applied)
    {
        var data = Load(
            (" GRUNT ", $", on_enter_raging: [ add: {{ stat: grit.value, amount: 1, chance: {chance} }} ] ")
        );
        using var sim = New(data, grunts: 40, scouts: 0);

        sim.Step();

        Assert.Equal(applied, Grits(sim, data, "grunt").AsValueEnumerable().Count(static g => g == 2_100));
    }

    [Fact]
    public void A_middling_chance_applies_to_some_and_not_others_the_same_each_run()
    {
        var data = Load((" GRUNT ", ", on_enter_raging: [ add: { stat: grit.value, amount: 1, chance: 50 } ] "));
        int Count()
        {
            using var sim = New(data, grunts: 100, scouts: 0);
            sim.Step();
            return Grits(sim, data, "grunt").AsValueEnumerable().Count(static g => g == 2_100);
        }

        var some = Count();
        Assert.InRange(some, 30, 70);
        Assert.Equal(some, Count());
    }

    [Fact]
    public void A_declared_event_fires_on_its_subject_a_unit_or_a_type()
    {
        // Decision 342: `on_poke` on a grunt's own block, and on orc's `shared` one.
        var data = Load(
            (" GRUNT ", ", on_poke: [ add: { stat: grit.value, amount: 7 } ] "),
            (" ORC ", ", on_poke: [ add: { stat: grit.value, amount: 1 } ] ")
        );
        using var sim = New(data);
        Poker? poker = null;
        sim.Add(setup => poker = new Poker(setup));
        var first = Units(sim, data, "grunt")[0];

        sim.Step();
        poker!.Target = first; // !: Add ran the factory
        sim.Step();
        var unit = Grits(sim, data, "grunt");
        poker.Target = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));
        sim.Step();

        Assert.Equal([2_700, 2_000], unit);
        Assert.Equal([2_800, 2_100], Grits(sim, data, "grunt")); // orc's hook: every grunt +1
    }

    [Fact]
    public void Hooks_give_the_same_on_one_thread_and_four()
    {
        var data = Load(
            (" GRUNT ", ", on_enter_raging: [ add: { stat: grit.value, amount: { min: 1, max: 9 } } ] "),
            (" ORC ", ", on_enter_raging: [ add: { stat: grit.value, amount: 5, chance: 50 } ] ")
        );
        int[] Run(int threads)
        {
            using var sim = New(data, grunts: 40, scouts: 10, threads);
            Steps(sim, 3);
            return [.. Grits(sim, data, "grunt"), .. Grits(sim, data, "scout")];
        }

        Assert.Equal(Run(1), Run(4));
    }

    private static DataLoad Loaded(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    [Theory]
    // Decision 342: an event no one declares, a typo of a declared one, a zone of no stat.
    [InlineData(
        " GRUNT ",
        ", on_dance: [ add: { stat: grit.value, amount: 1 } ] ",
        Severity.New,
        "`on_dance` isn't implemented yet: no event `dance` is declared"
    )]
    [InlineData(" GRUNT ", ", on_pok: [] ", Severity.New, "did you mean `on_poke`?")]
    [InlineData(" GRUNT ", ", on_enter_grit: [] ", Severity.New, "`grit` is no zone of the data (decision 339)")]
    [InlineData(
        " GRUNT ",
        ", on_enter_ragin: [] ",
        Severity.New,
        "`ragin` is no zone of the data (decision 339); did you mean `on_enter_raging`?"
    )]
    // Decision 341: a verb with no form, a form none matches, a form not run yet.
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ drop: { resource: bone } ] ",
        Severity.New,
        "`drop` isn't implemented yet: no effect has that verb"
    )]
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ add: { stat: grit.value, traits: [ fiery ] } ] ",
        Severity.Error,
        "`add: { stat, traits }` is none of `add`'s forms (decision 341): `add: { stat, amount }`, `add: { stat, flat | percent }`, `add: { traits }`."
    )]
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ shout: { times: 2 } ] ",
        Severity.New,
        "`shout: { times }` isn't implemented yet: it comes with its system (decision 337)"
    )]
    // Every effect's own: a chance a whole percent, a range in order.
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ add: { stat: grit.value, amount: 1, chance: 150 } ] ",
        Severity.Error,
        "`chance`"
    )]
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ add: { stat: grit.value, amount: { min: 5, max: 1 } } ] ",
        Severity.Error,
        "its `max`, 1, is below its `min`, 5"
    )]
    // A hook's key, and where one may be: a block's own, never a grant's.
    [InlineData(
        " GRUNT ",
        ", on_Enter_raging: [] ",
        Severity.Error,
        "`on_Enter_raging` names an event after `on_`, in snake_case"
    )]
    [InlineData(
        " GRUNT ",
        ", while: [ { when: { has: raging }, grants: { on_enter_tense: [] } } ] ",
        Severity.Error,
        "`on_enter_tense` can't be gained in play yet (decision 154)"
    )]
    // An effect's body, its fields, its scope, its stat.
    [InlineData(" GRUNT ", ", on_enter_raging: [ add: 5 ] ", Severity.Error, "`add` is a map of its fields")]
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ add: { stat: grit.value, amount: 1, foo: 2 } ] ",
        Severity.Error,
        "`add: { stat, amount, foo }` is none of `add`'s forms"
    )]
    [InlineData(" GRUNT ", ", on_enter_raging: [ add: ] ", Severity.Error, "`add: {  }` is none of `add`'s forms")]
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ add: { stat: grit.value } ] ",
        Severity.Error,
        "`add: { stat }` is none of `add`'s forms"
    )]
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ add: { stat: grit.value, amount: 1, scope: camp } ] ",
        Severity.Error,
        "There's no camp yet"
    )]
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ add: { stat: grit.valu, amount: 1 } ] ",
        Severity.Warning,
        "`grit.valu` isn't a stat"
    )]
    // Decision 151: an amount within what a stat holds, past which the sim's sum would wrap.
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ add: { stat: grit.value, amount: 92233720368547758 } ] ",
        Severity.Error,
        "`amount` is 92233720368547758: it's between -10737418 and 10737418."
    )]
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ add: { stat: grit.value, amount: { min: 1, max: 10737418.01 } } ] ",
        Severity.Error,
        "`max` is 10737418.01: it's between -10737418 and 10737418."
    )]
    // Its shape: a list, of one-key maps.
    [InlineData(" GRUNT ", ", on_enter_raging: { add: {} } ", Severity.Error, "`on_enter_raging` is a list of effects")]
    [InlineData(
        " GRUNT ",
        ", on_enter_raging: [ { add: { stat: grit.value, amount: 1 }, drop: {} } ] ",
        Severity.Error,
        "An effect is a map of one key, its verb"
    )]
    public void A_hooks_mistakes_are_said_where_written(string token, string written, Severity severity, string message)
    {
        var load = Loaded(Written((token, written)));

        Assert.Contains(
            load.Diagnostics,
            d => d.Severity == severity && d.Message.Contains(message, StringComparison.Ordinal)
        );
    }

    [Fact]
    public void A_one_shot_on_a_stat_nothing_it_applies_to_holds_is_left_out_with_a_warning()
    {
        // The scouts hold no `focus`; elf neither owns it.
        var text = Written((" INCLUDE ", ", focus "))
            .Replace(
                "    grit: { stats: { value: { start: 20, max: 100 } } }",
                "    grit: { stats: { value: { start: 20, max: 100 } } }\n    focus: { stats: { value: { start: 20, max: 100 } } }",
                StringComparison.Ordinal
            )
            .Replace(
                "elf: { is: brute, traits: {} }",
                "elf: { is: brute, traits: { on_enter_serene: [ add: { stat: focus.value, amount: 1 } ] } }",
                StringComparison.Ordinal
            );
        var load = Loaded(text);

        var warning = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Warning);
        Assert.Equal(
            "`add: { stat: focus.value, amount: 1 }`: `focus.value` is on nothing it applies to below `elf (factions)`: it can never apply (decisions 307 and 338). This effect is left out (decision 281).",
            warning.Message
        );
        Assert.Empty(
            load.Data!.TraitsOf(typeof(FactionEntry), load.Data.Find<FactionEntry>("elf").Index)!.Hooks[0].Effects
        ); // !: no error
    }

    [Fact]
    public void A_zones_own_hook_on_a_stat_only_types_hold_is_left_out_with_a_warning()
    {
        // Decision 343: orc and elf own `wealth` and no unit holds it, so no unit enters `rich`. A
        // zone's own hook on a stat nothing holds (`hoard`) isn't judged: unused, not wrong; nor one
        // on a stat orc owns and its grunts hold too (`mood`), which fires on them.
        var text = Written((" ORC ", ", include: [ wealth, mood ] "), (" INCLUDE ", ", mood "))
            .Replace(
                "elf: { is: brute, traits: {} }",
                "elf: { is: brute, traits: {}, shared: { include: [ wealth ] } }",
                StringComparison.Ordinal
            )
            .Replace(
                "    fiery:",
                "    wealth: { stats: { value: { start: 60, max: 100, zones: { poor: { from: 0 }, rich: { from: 50, on_enter_rich: [ add: { stat: grit.value, amount: 1 } ] } } } } }\n"
                    + "    hoard: { stats: { value: { start: 0, max: 100, zones: { low: { from: 0, on_exit_low: [] } } } } }\n"
                    + "    mood: { stats: { value: { start: 50, max: 100, zones: { dull: { from: 0, on_enter_dull: [] } } } } }\n"
                    + "    fiery:",
                StringComparison.Ordinal
            );
        var load = Loaded(text);

        var warning = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Warning);
        Assert.Equal(
            "`on_enter_rich`: no unit holds `wealth.value`, and a zone's own hooks fire on units only (decision 343): it can never fire. Write it in the `shared` block of `elf (factions)` or `orc (factions)`. This hook is left out (decision 281).",
            warning.Message
        );
        Assert.DoesNotContain(load.Data!.HookBlocks(), static b => b.Block.Hooks.Exists(h => h.Event == "enter_rich")); // !: no error
    }

    [Theory]
    // Decision 345: `riot` comes only from the grunts' `while`, granted after raging's hooks ran.
    [InlineData("{ has: raging }", " ORC ", " ", true)]
    [InlineData("[ { has: raging }, { has: grit } ]", " ORC ", " ", true)] // an `all` needing it
    [InlineData("{ any: [ { has: raging }, { has: tense } ] }", " ORC ", " ", false)] // tense to raging: riot held
    [InlineData("{ not: { has: raging } }", " ORC ", " ", false)] // held before raging
    [InlineData("{ has: raging, scope: faction }", " ORC ", " ", false)] // orc's zone, not the grunt's
    // Another source: the scouts' data, orc's `shared`, another gauge's zone.
    [InlineData("{ has: raging }", "include: [ calm, grit ]", "include: [ calm, grit, riot ]", false)]
    [InlineData("{ has: raging }", " ORC ", ", include: [ riot ] ", false)]
    [InlineData(
        "{ has: raging }",
        "    fiery:",
        "    pluck: { stats: { value: { start: 50, max: 100, zones: { bold: { from: 0, include: [ riot ] } } } } }\n    fiery:",
        false
    )]
    // Decision 348: an effect's `add`, held until taken, so a unit may hold it first: its own,
    // orc's at its type, or one of what includes it. (Its own `on_poke`, in every case here, needs it held already.)
    [InlineData("{ has: raging }", "while: [", "on_poke: [ add: { traits: [ riot ] } ], while: [", false)]
    [InlineData("{ has: raging }", " ORC ", ", on_poke: [ add: { traits: [ riot ] } ] ", false)]
    [InlineData("{ has: raging }", "while: [", "on_poke: [ add: { traits: [ rioter ] } ], while: [", false)]
    public void A_hook_on_entering_a_zone_a_trait_is_granted_with_only_is_left_out_with_a_warning(
        string when,
        string token,
        string written,
        bool warns
    )
    {
        var text = Written(
                (" GRUNT ", $", while: [ {{ when: {when}, grants: {{ include: [ riot ] }} }} ] "),
                (token, written)
            )
            .Replace(
                "    fiery:",
                "    riot: { on_enter_raging: [ add: { stat: grit.value, amount: 1 } ], on_exit_raging: [ add: { stat: grit.value, amount: 2 } ], on_poke: [ add: { traits: [ riot ] } ] }\n    rioter: { include: [ riot ] }\n    fiery:",
                StringComparison.Ordinal
            );
        var load = Loaded(text);

        var warnings = load.Diagnostics.AsValueEnumerable().Where(static d => d.Severity == Severity.Warning).ToArray();
        var riot = load.Data!.TraitsOf(typeof(TraitEntry), load.Data.Find<TraitEntry>("riot").Index)!; // !: no error
        if (warns)
        {
            Assert.Equal(
                "`on_enter_raging`: `riot` comes only from `while`s needing `raging`, granted after the zone's hooks (decision 345): it can never fire. Write it beside the `while`, in `grunt (units)`, or in the zone `raging`. This hook is left out (decision 281).",
                Assert.Single(warnings).Message
            );
            Assert.Equal(["exit_raging", "poke"], [.. riot.Hooks.AsValueEnumerable().Select(static h => h.Event)]); // its exit fires: riot still held
        }
        else
        {
            Assert.Empty(warnings);
            Assert.Equal(3, riot.Hooks.Count);
        }
    }

    [Theory]
    [InlineData(", modifiers: [ { stat: calm.value, flat: 15 } ] ")]
    [InlineData(", include: [ soothing ] ")]
    public void What_a_type_passes_down_from_load_counts_from_the_first_tick_so_no_hook_fires_for_a_zone_never_entered(
        string orc
    )
    {
        // Decisions 332 and 333: orc's static line, or a trait's, has its grunts' calm at 45: tense
        // from the start, never raging as their 30 alone would be. Whatever a zone's hook gives
        // on its first tick (decision 339) stays.
        var data = Load(
            (" ORC ", orc),
            (" GRUNT ", ", on_enter_raging: [ add: { stat: grit.value, amount: 10 } ] "),
            ("    fiery:", "    soothing: { modifiers: [ { stat: calm.value, flat: 15 } ] }\n    fiery:")
        );
        using var sim = New(data);
        var calm = sim.Content.GaugeOf(data.Stat(new StatKey("calm", "value")));

        sim.Step();

        Assert.All(
            Units(sim, data, "grunt"),
            unit =>
                Assert.Equal(
                    (4_500, 1),
                    (sim.World.GetStat(unit, Stat(sim, data, "calm")).Value, sim.World.Get<GaugeZone>(unit, calm).Index)
                )
        );
        sim.Step();
        Assert.All(Grits(sim, data, "grunt"), static grit => Assert.Equal(2_000, grit));
    }

    [Fact]
    public void Baked_content_builds_every_form_of_hook_the_yaml_does()
    {
        var loaded = TestSims.Load(
            Written(
                (" BRUTE ", " on_enter_raging: [ add: { stat: grit.value, amount: 1 } ] "),
                (
                    " ORC ",
                    ", on_exit_raging: [ add: { stat: grit.value, amount: { min: 1, max: 3 }, chance: 40 } ], on_poke: [] "
                ),
                (" INCLUDE ", ", fiery "),
                (
                    " GRUNT ",
                    ", on_enter_tense: [ add: { stat: grit.value, amount: -2, scope: factions.elf } ], on_poke: [ add: { stat: calm.value, amount: 1, scope: faction } ] "
                )
            )
        );

        Assert.Equal(loaded.Dump(), BakeTests.Baked(loaded).Dump());
        Assert.Contains("on_poke", loaded.Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_tree_shows_each_hook_with_its_effects_a_level_aboves_shared_one_not_the_entrys()
    {
        var data = Load(
            (" GRUNT ", ", on_enter_raging: [ add: { stat: grit.value, amount: 10, chance: 50 } ] "),
            (" ORC ", ", on_enter_raging: [ add: { stat: grit.value, amount: 5 } ] ")
        );
        var grunt = data.TraitTree("units", "grunt")!; // !: grunt is there
        var orc = data.TraitTree("factions", "orc")!;

        var own = Assert.Single(grunt, static l => l is { Text: "on_enter_raging", Source: "own" });
        Assert.Equal("add: { stat: grit.value, amount: 10, chance: 50 }", Assert.Single(own.Children).Text);
        Assert.Contains(
            grunt,
            static l => l is { Text: "on_enter_raging", Source: "orc (factions) shared", Replaced: true }
        );
        Assert.Contains(orc, static l => l is { Text: "on_enter_raging", Source: "shared", Replaced: false });
    }

    [Fact]
    public void A_trait_a_type_holds_through_shared_fires_its_hooks_on_the_type()
    {
        // Decision 331: orc holds `fiery`, its hook firing once on orc as its average enters raging;
        // orc owns no grit, so every grunt +5 (decision 338). The grunts don't hold `fiery` themselves.
        var data = Load((" ORC ", ", include: [ fiery ] "));
        using var sim = New(data, grunts: 3);

        Steps(sim, 2);

        Assert.Equal([2_500, 2_500, 2_500], Grits(sim, data, "grunt"));
        Assert.Equal([2_000, 2_000], Grits(sim, data, "scout"));
    }

    [Fact]
    public void A_hook_does_nothing_where_its_holder_lacks_the_stat_or_the_scope()
    {
        // `focused` aims at the faction, which template `a` (no faction up its chain) lacks
        // (decision 241); brute's hook names `focus`, which the scouts don't hold: each acts for the
        // grunts only (decision 338).
        var text = Written((" INCLUDE ", ", focus, focused "))
            .Replace(
                "    fiery:",
                "    focus: { stats: { value: { start: 10, max: 100 } } }\n    focused: { on_enter_raging: [ add: { stat: focus.value, amount: 4, scope: faction } ] }\n    fiery:",
                StringComparison.Ordinal
            )
            .Replace(
                "families: { types: { brute: { traits: { } } } }",
                "families: { types: { brute: { traits: { on_enter_serene: [ add: { stat: focus.value, amount: 1 } ] } } } }\ntemplates: { types: { a: { traits: { include: [ calm, focused ], calm: { stats: { value: { start: 30 } } } } } } }",
                StringComparison.Ordinal
            );
        Assert.Contains("templates:", text, StringComparison.Ordinal);
        var data = TestSims.Load(text);
        using var sim = New(data);
        var template = sim.World.Spawn(sim.Content.PrefabOf(data.Find<TemplateEntry>("a")));
        var focus = Stat(sim, data, "focus");

        sim.Step();

        Assert.All(Units(sim, data, "grunt"), g => Assert.Equal(1_800, sim.World.GetStat(g, focus).Value)); // each grunt's firing: every grunt +4
        Assert.All(Units(sim, data, "scout"), s => Assert.False(sim.World.Has<StatValue>(s, focus)));
        Assert.False(sim.World.Has<StatValue>(template, focus));
    }

    [Fact]
    public void A_one_shot_at_a_level_above_an_owner_reaches_the_owner_once_and_the_units_beside_it()
    {
        // Every family averages calm: brute's (30 + 70) / 2 = 50, tense, firing its own `shared`
        // hook. orc owns grit: its own +3 once, though two unit types are below it; elf's scouts +3.
        var text = Written((" ORC ", ", include: [ grit ] "))
            .Replace(
                "families: { types: { brute: { traits: { } } } }",
                "families: { shared: { average: [ calm.value ], on_enter_tense: [ add: { stat: grit.value, amount: 3 } ] }, types: { brute: { traits: {} } } }",
                StringComparison.Ordinal
            )
            .Replace(
                "    scout: { is: elf,",
                "    brawler: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 30 } } } } }\n    scout: { is: elf,",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        using var sim = new Sim(
            1,
            data,
            SimStart
                .Empty.Spawn(data.Find<UnitEntry>("grunt"), 1)
                .Spawn(data.Find<UnitEntry>("brawler"), 1)
                .Spawn(data.Find<UnitEntry>("scout"), 2)
        );
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));

        Steps(sim, 3);

        Assert.Equal(2_300, sim.World.GetStat(orc, Stat(sim, data, "grit")).Value);
        Assert.Equal([2_000], Grits(sim, data, "grunt"));
        Assert.Equal([2_300, 2_300], Grits(sim, data, "scout"));
    }

    [Fact]
    public void A_form_not_run_yet_is_left_out_of_a_named_trait_nothing_holds_too()
    {
        // Decision 337: said and left out wherever it's written; the sim builds.
        var text = Written()
            .Replace(
                "fiery: { on_enter_raging: [ add: { stat: grit.value, amount: 5 } ] }",
                "fiery: { on_enter_raging: [ shout: { times: 2 } ] }",
                StringComparison.Ordinal
            );
        var load = Loaded(text);

        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Severity == Severity.New && d.Message.Contains("comes with its system", StringComparison.Ordinal)
        );
        using var sim = New(load.Data!); // !: no error
        sim.Step();
        Assert.Equal([2_000, 2_000], Grits(sim, load.Data!, "grunt"));
    }

    [Fact]
    public void A_one_shot_at_a_level_above_two_owners_reaches_the_one_nearest_it()
    {
        // Decision 332's rule: brute's line acts on orc's own, the next owner down, never on grunt's below it.
        var text = Written((" ORC ", ", include: [ grit ] "), (" GRUNT ", " "))
            .Replace(
                "families: { types: { brute: { traits: { } } } }",
                "families: { shared: { average: [ calm.value ], on_enter_tense: [ add: { stat: grit.value, amount: 3 } ] }, types: { brute: { traits: { } } } }",
                StringComparison.Ordinal
            )
            .Replace(
                "calm: { stats: { value: { start: 30 } } } } }",
                "calm: { stats: { value: { start: 30 } } } }, shared: { include: [ grit ] } }",
                StringComparison.Ordinal
            );
        Assert.Contains("}, shared: { include: [ grit ] } }", text, StringComparison.Ordinal);
        var data = TestSims.Load(text);
        using var sim = New(data, grunts: 1, scouts: 1);
        var grit = Stat(sim, data, "grit");

        Steps(sim, 3);

        Assert.Equal(2_300, sim.World.GetStat(sim.Content.CompanionOf(data.Find<FactionEntry>("orc")), grit).Value);
        Assert.Equal(2_000, sim.World.GetStat(sim.Content.CompanionOf(data.Find<UnitEntry>("grunt")), grit).Value);
        Assert.Equal([2_300], Grits(sim, data, "scout"));
    }

    [Fact]
    public void A_linked_stat_asleep_takes_nothing_and_says_nothing()
    {
        // Decision 305: `proud.value` is the grunts' only while they hold `proud`, gained in tense, not now.
        var text = Written(
                (
                    " GRUNT ",
                    ", on_enter_raging: [ add: { stat: proud.value, amount: 5 }, add: { stat: proud.value, amount: 1, scope: faction } ], while: [ { when: { has: tense }, grants: { include: [ proud ] } } ] "
                )
            )
            .Replace(
                "    fiery:",
                "    proud: { stats: { value: { start: 10, max: 100 } } }\n    fiery:",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        using var sim = New(data);
        Applied? applied = null;
        sim.Add(setup => applied = new Applied(setup));
        var pride = sim.Content.KeyOf(data.Stat(new StatKey("proud", "value")));

        Steps(sim, 2);

        Assert.All(Units(sim, data, "grunt"), g => Assert.Equal(1_000, sim.World.Get<StatValue>(g, pride).Value));
        Assert.Empty(applied!.Seen); // !: Add ran the factory
    }

    [Fact]
    public void A_unit_placed_and_moved_on_one_tick_hears_each_change_in_its_zone()
    {
        // Decision 339: placed in tense before the decay (decision 164), in raging after it, on its
        // first tick: tense's enter and its exit both fire, +1 and +2.
        var text = Written()
            .Replace("margin: 2", "margin: 0", StringComparison.Ordinal)
            .Replace(
                "calm: { stats: { value: { start: 30 } } }",
                "calm: { stats: { value: { start: 40, decay: { amount: 1, every: 0.05s } } } }",
                StringComparison.Ordinal
            )
            .Replace(
                "tense: { from: 40 }",
                "tense: { from: 40, on_enter_tense: [ add: { stat: grit.value, amount: 1 } ], on_exit_tense: [ add: { stat: grit.value, amount: 2 } ] }",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        using var sim = New(data, grunts: 1, scouts: 0);

        sim.Step();

        Assert.Equal([2_300], Grits(sim, data, "grunt"));
    }

    [Fact]
    public void A_zones_own_hooks_fire_on_entering_it_and_on_leaving_it()
    {
        // The zone and what it includes are held at that moment: `serene`'s own block's hooks and
        // `glad`'s, though the while service writes the zone's includes later in the tick.
        var text = Written()
            .Replace(
                "serene: { from: 60 } }",
                "serene: { from: 60, include: [ glad ], on_enter_serene: [ add: { stat: grit.value, amount: 2 } ], on_exit_serene: [ add: { stat: grit.value, amount: 7 } ] } }",
                StringComparison.Ordinal
            )
            .Replace(
                "    fiery:",
                "    glad: { on_enter_serene: [ add: { stat: grit.value, amount: 10 } ] }\n    fiery:",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        using var sim = New(data, grunts: 1, scouts: 1);
        var scout = Units(sim, data, "scout")[0];

        sim.Step();
        var entered = Grits(sim, data, "scout");
        sim.World.Set(scout, Stat(sim, data, "calm"), new StatValue { Value = 5_000 });
        sim.Step();

        Assert.Equal([3_200], entered); // +2, and +10 from `glad`, which the zone includes
        Assert.Equal([3_900], Grits(sim, data, "scout"));
    }

    [Fact]
    public void A_move_between_zones_exits_as_the_unit_was_and_enters_as_it_is()
    {
        // Decision 339, from raging to tense: `hot`, raging's, is held for the exit and gone for the
        // enter; `warm`, tense's, isn't held yet for the exit and is for the enter. Each line's
        // amount its own bit: +1 and +8 only.
        var text = Written()
            .Replace("raging: { from: 0 }", "raging: { from: 0, include: [ hot ] }", StringComparison.Ordinal)
            .Replace("tense: { from: 40 }", "tense: { from: 40, include: [ warm ] }", StringComparison.Ordinal)
            .Replace(
                "    fiery:",
                "    hot: { on_exit_raging: [ add: { stat: grit.value, amount: 1 } ], on_enter_tense: [ add: { stat: grit.value, amount: 2 } ] }\n"
                    + "    warm: { on_exit_raging: [ add: { stat: grit.value, amount: 4 } ], on_enter_tense: [ add: { stat: grit.value, amount: 8 } ] }\n"
                    + "    fiery:",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        using var sim = New(data, grunts: 1, scouts: 0);
        var grunt = Units(sim, data, "grunt")[0];

        sim.Step();
        sim.World.Set(grunt, Stat(sim, data, "calm"), new StatValue { Value = 5_000 });
        sim.Step();

        Assert.Equal([2_900], Grits(sim, data, "grunt"));
    }

    [Theory]
    [InlineData(false)] // orc's firing would reach every grunt again (decision 338)
    [InlineData(true)] // orc owns grit: its firing would change orc's own
    public void A_zones_own_hooks_fire_on_each_unit_entering_it_never_on_a_type_whose_average_does(bool owns)
    {
        // Decision 343: orc's average enters raging with its grunts; a type reacts through `shared`.
        var text = Written((" ORC ", owns ? ", include: [ grit ] " : " "))
            .Replace(
                "raging: { from: 0 }",
                "raging: { from: 0, on_enter_raging: [ add: { stat: grit.value, amount: 5 } ] }",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        using var sim = New(data, grunts: 2, scouts: 0);
        var orcs = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));
        Applied? applied = null;
        sim.Add(setup => applied = new Applied(setup));

        Steps(sim, 2);

        Assert.Equal([2_500, 2_500], Grits(sim, data, "grunt"));
        if (owns)
            Assert.Equal(2_000, sim.World.GetStat(orcs, Stat(sim, data, "grit")).Value);
        Assert.DoesNotContain(applied!.Seen, seen => seen.Applied.Subject == orcs); // !: Add ran the factory
    }

    [Fact]
    public void A_declared_event_on_an_entity_with_no_traits_or_gone_fires_nothing()
    {
        var data = Load((" GRUNT ", ", on_poke: [ add: { stat: grit.value, amount: 7 } ] "));
        using var sim = New(data);
        Poker? poker = null;
        sim.Add(setup => poker = new Poker(setup));
        var gone = Units(sim, data, "grunt")[0];
        sim.World.Delete(gone);

        poker!.Target = sim.World.CreateEntity(); // !: Add ran the factory
        sim.Step();
        poker.Target = gone;
        sim.Step();

        Assert.Equal([2_000], Grits(sim, data, "grunt"));
    }

    [Fact]
    public void A_trait_a_holding_while_grants_fires_its_hooks()
    {
        // Decision 175's sources: a grant's trait counts as the unit's own, as the while service holds it.
        var text = Written((" GRUNT ", ", while: [ { when: { has: raging }, grants: { include: [ poked ] } } ] "))
            .Replace(
                "    fiery:",
                "    poked: { on_poke: [ add: { stat: grit.value, amount: 7 } ] }\n    fiery:",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        using var sim = New(data, grunts: 1, scouts: 0);
        Poker? poker = null;
        sim.Add(setup => poker = new Poker(setup));

        sim.Step(); // the `while` holds, granting `poked`
        poker!.Target = Units(sim, data, "grunt")[0]; // !: Add ran the factory
        sim.Step();

        Assert.Equal([2_700], Grits(sim, data, "grunt"));
    }

    [Fact]
    public void A_linked_stat_awake_through_a_grant_takes_a_one_shot()
    {
        // Decision 305: `proud`, granted on the first tick, started at 10; the poke adds 5.
        var text = Written(
                (
                    " GRUNT ",
                    ", on_poke: [ add: { stat: proud.value, amount: 5 } ], while: [ { when: { has: raging }, grants: { include: [ proud ] } } ] "
                )
            )
            .Replace(
                "    fiery:",
                "    proud: { stats: { value: { start: 10, max: 100 } } }\n    fiery:",
                StringComparison.Ordinal
            );
        var data = TestSims.Load(text);
        using var sim = New(data, grunts: 1, scouts: 0);
        Poker? poker = null;
        sim.Add(setup => poker = new Poker(setup));
        var grunt = Units(sim, data, "grunt")[0];
        var proud = sim.Content.KeyOf(data.Stat(new StatKey("proud", "value")));

        sim.Step();
        poker!.Target = grunt; // !: Add ran the factory
        Steps(sim, 2);

        Assert.Equal(1_500, sim.World.Get<StatValue>(grunt, proud).Value);
    }

    [Fact]
    public void A_ranged_amount_is_drawn_anew_each_tick()
    {
        // Decision 340: the tick is in the key, so one subject's one line draws again on each firing.
        var data = Load((" GRUNT ", ", on_poke: [ add: { stat: grit.value, amount: { min: 0, max: 50 } } ] "));
        using var sim = New(data, grunts: 1, scouts: 0);
        Poker? poker = null;
        Applied? applied = null;
        sim.Add(setup => poker = new Poker(setup));
        sim.Add(setup => applied = new Applied(setup));
        var grunt = Units(sim, data, "grunt")[0];

        poker!.Target = grunt; // !: Add ran the factory
        Steps(sim, 2);
        poker.Target = grunt;
        Steps(sim, 2);

        var amounts = applied!.Seen.AsValueEnumerable().Select(static s => s.Applied.Amount).ToArray(); // !: Add ran the factory
        Assert.Equal(2, amounts.Length);
        Assert.NotEqual(amounts[0], amounts[1]);
    }

    [Fact]
    public void A_one_shot_on_a_stat_that_isnt_one_is_left_out()
    {
        // Decision 306: said where it's written, and the effect goes whole.
        var load = Loaded(Written((" GRUNT ", ", on_enter_raging: [ add: { stat: grit.valu, amount: 1 } ] ")));

        Assert.Contains(
            load.Diagnostics,
            static d => d.Message.Contains("`grit.valu` isn't a stat", StringComparison.Ordinal)
        );
        var grunt = load.Data!.Find<UnitEntry>("grunt").Index; // !: no error
        var block = Assert
            .Single(load.Data.HookBlocks(), b => b.Section == typeof(UnitEntry) && b.Index == grunt)
            .Block;
        Assert.Empty(Assert.Single(block.Hooks).Effects);
    }

    [Fact]
    public void A_draw_refuses_the_words_that_would_bias_it()
    {
        // Lemire's method: for 3, the word 0 is the one refused (2^32 mod 3 is 1).
        Assert.False(EffectsSystem.Scaled(0, 3, out _));
        Assert.True(EffectsSystem.Scaled(1, 3, out var low));
        Assert.True(EffectsSystem.Scaled(uint.MaxValue, 3, out var high));
        Assert.Equal((0u, 2u), (low, high));
    }
}
