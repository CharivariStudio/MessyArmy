using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// The permanent modifier (decisions 253, 355 and 356): each <c>add: { stat, flat | percent }</c>
/// line a hidden trait holding its one modifier, each application one more stack of it, at its
/// scope's level, never capped, never taken back, listed as a held modifier.
/// </summary>
public sealed class PermanentModifierTests
{
    // Grunts are orcs at 30 calm (raging); grit starts at 20. Tokens are each test's changes.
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
            lonely: { stats: { value: { start: 0 } } }
        """;

    private const string Plus10 = "add: { stat: grit.value, flat: 10 }";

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
        return text;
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

    private static Entity Grit(Sim sim, GameData data) => sim.Content.KeyOf(data.Stat(new StatKey("grit", "value")));

    // Each grunt's grit as read, in sim units: 20 is 2_000.
    private static int[] Grits(Sim sim, GameData data) =>
        [.. Grunts(sim, data).AsValueEnumerable().Select(u => sim.World.GetStat(u, Grit(sim, data)).Value)];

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

    private static void Steps(Sim sim, int count)
    {
        for (var i = 0; i < count; i++)
            sim.Step();
    }

    [Fact]
    public void Each_application_is_one_more_stack_of_its_line_listed_as_a_held_modifier()
    {
        // Decisions 253 and 356: poked thrice, +30, `modifiers: { stat: grit.value, flat: 10 } ×3`.
        var data = Load((" GRUNT ", $", on_poke: [ {Plus10} ] "));
        using var sim = New(data);
        var poker = Poking(sim);
        var grunt = Grunts(sim, data)[0];

        sim.Step();
        Poke(sim, poker, grunt, 3);
        Steps(sim, 1);

        Assert.Equal([2_000 + (3 * 1_000)], Grits(sim, data));
        Assert.Contains(
            sim.Content.TraitsOf(sim.World, grunt),
            static l => l.Text == "modifiers: { stat: grit.value, flat: 10 } ×3" && l.Source == "on_poke ×3"
        );
    }

    [Fact]
    public void A_line_at_a_scope_is_its_types_every_unit_below_holding_it()
    {
        // Decision 272: each grunt poked once adds it at orc, twice in all: every grunt +20, listed
        // as the orc's; orc's own list shows it as its own.
        var data = Load((" GRUNT ", ", on_poke: [ add: { stat: grit.value, flat: 10, scope: faction } ] "));
        using var sim = New(data, grunts: 2);
        var poker = Poking(sim);
        var grunts = Grunts(sim, data);

        sim.Step();
        poker.Targets.AddRange(grunts);
        Steps(sim, 3);

        Assert.Equal([4_000, 4_000], Grits(sim, data));
        Assert.Contains(
            sim.Content.TraitsOf(sim.World, grunts[0]),
            static l =>
                l.Text == "modifiers: { stat: grit.value, flat: 10 } ×2"
                && l.Source == "on_poke ×2, held by orc (factions)"
        );
        Assert.Contains(
            sim.Content.TemplateTraitsOf(sim.World, "factions", "orc")!, // !: orc has a companion
            static l => l.Text == "modifiers: { stat: grit.value, flat: 10 } ×2" && l.Source == "on_poke ×2"
        );
    }

    [Fact]
    public void A_line_at_a_scope_alone_makes_the_types_side()
    {
        // Decision 348's rule for a line: with no `shared` block anywhere, a scoped line is what
        // gives a type something, so the types' side is built and passes it down.
        var data = TestSims.Load(
            Written((" GRUNT ", ", on_poke: [ add: { stat: grit.value, flat: 10, scope: faction } ] "))
                .Replace(
                    "orc: { is: brute, traits: {}, shared: { average: [ calm.value ] } }",
                    "orc: { is: brute, traits: {} }",
                    StringComparison.Ordinal
                )
        );
        using var sim = New(data);
        var poker = Poking(sim);

        sim.Step();
        Poke(sim, poker, Grunts(sim, data)[0], 2);
        Steps(sim, 2);

        Assert.Empty(data.SharedBlocks());
        Assert.Equal([4_000], Grits(sim, data));
    }

    [Fact]
    public void On_a_stat_its_type_owns_a_line_acts_on_the_owner()
    {
        // Decision 332: orc owns grit; its own hook's line, twice, raises its own grit, never a grunt's.
        var data = Load((" ORC ", $", include: [ grit ], on_poke: [ {Plus10} ] "));
        using var sim = New(data);
        var poker = Poking(sim);
        var orc = sim.Content.CompanionOf(data.Find<FactionEntry>("orc"));

        sim.Step();
        Poke(sim, poker, orc, 2);
        Steps(sim, 2);

        Assert.Equal(4_000, sim.World.GetStat(orc, Grit(sim, data)).Value);
        Assert.Equal([2_000], Grits(sim, data));
    }

    [Fact]
    public void A_percent_line_counts_its_percent_once_per_stack()
    {
        // The header's stacking: 20 × (100 + 2 × 50) / 100 = 40.
        var data = Load((" GRUNT ", ", on_poke: [ add: { stat: grit.value, percent: 50 } ] "));
        using var sim = New(data);
        var poker = Poking(sim);

        sim.Step();
        Poke(sim, poker, Grunts(sim, data)[0], 2);
        Steps(sim, 1);

        Assert.Equal([4_000], Grits(sim, data));
    }

    [Fact]
    public void Each_line_is_its_own_trait_twins_too()
    {
        // Decision 340's twins: two lines written alike are two lines, each counting its own.
        var data = Load((" GRUNT ", $", on_poke: [ {Plus10}, add: {{ stat: grit.value, flat: 1 }}, {Plus10} ] "));
        using var sim = New(data);
        var poker = Poking(sim);
        var grunt = Grunts(sim, data)[0];

        sim.Step();
        Poke(sim, poker, grunt, 2);
        Steps(sim, 1);
        var listed = sim.Content.TraitsOf(sim.World, grunt);

        Assert.Equal([2_000 + (2 * 2_100)], Grits(sim, data));
        Assert.Equal(
            2,
            listed.AsValueEnumerable().Count(static l => l.Text == "modifiers: { stat: grit.value, flat: 10 } ×2")
        );
        Assert.Contains(listed, static l => l.Text == "modifiers: { stat: grit.value, flat: 1 } ×2");
    }

    [Fact]
    public void A_line_has_no_cap()
    {
        // Decision 355: twelve pokes, twelve stacks.
        var data = Load((" GRUNT ", $", on_poke: [ {Plus10} ] "));
        using var sim = New(data);
        var poker = Poking(sim);

        sim.Step();
        Poke(sim, poker, Grunts(sim, data)[0], 12);
        Steps(sim, 1);

        Assert.Equal([2_000 + (12 * 1_000)], Grits(sim, data));
    }

    [Fact]
    public void Lines_give_the_same_on_one_thread_and_four()
    {
        var data = Load(
            (
                " GRUNT ",
                ", on_poke: [ add: { stat: grit.value, flat: 1, chance: 50 }, add: { stat: grit.value, flat: 1, scope: faction } ] "
            )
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
            Steps(sim, 1);
        }

        Assert.Equal(Grits(one, data), Grits(four, data));
        Assert.True(Grits(one, data).AsValueEnumerable().Distinct().Count() > 1); // the chance's draws differ
        Assert.All(Grits(one, data), static g => Assert.InRange(g, 2_000 + 12_000, 2_000 + 12_300)); // the orc's 120, its own 0 to 3
    }

    private static DataLoad Loaded(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    [Fact]
    public void A_line_runs_and_one_on_a_stat_nothing_holds_is_left_out_with_a_warning()
    {
        // Decision 337: it runs, so it's no longer reported new; decisions 307 and 338: on a stat no
        // grunt holds, it can never apply.
        var runs = Loaded(Written((" GRUNT ", $", on_poke: [ {Plus10} ] ")));
        var nowhere = Loaded(Written((" GRUNT ", ", on_poke: [ add: { stat: lonely.value, flat: 1 } ] ")));

        Assert.DoesNotContain(runs.Diagnostics, static d => d.Severity == Severity.New);
        Assert.Contains(
            nowhere.Diagnostics,
            static d =>
                d.Severity == Severity.Warning && d.Message.Contains("can never apply", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void Baked_content_builds_a_line_as_the_yaml_does()
    {
        var loaded = Load(
            (
                " GRUNT ",
                ", on_poke: [ add: { stat: grit.value, flat: 10, scope: faction }, add: { stat: grit.value, percent: 5 } ] "
            )
        );
        var baked = BakeTests.Baked(loaded);

        Assert.Equal(loaded.Dump(), baked.Dump());
        using var fromYaml = New(loaded, grunts: 2);
        using var fromBake = New(baked, grunts: 2);
        foreach (var sim in new[] { fromYaml, fromBake })
        {
            var poker = Poking(sim);
            sim.Step();
            poker.Targets.AddRange(Grunts(sim, sim == fromYaml ? loaded : baked));
            Steps(sim, 3);
        }
        Assert.Equal(Grits(fromYaml, loaded), Grits(fromBake, baked));
        Assert.Equal([4_200, 4_200], Grits(fromYaml, loaded));
    }
}
