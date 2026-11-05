using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;
using Loum.Values;

namespace Loum.Tests.Core;

/// <summary>
/// Static modifiers (decisions 152, 153, 169 and 170): written under any block's `modifiers:`,
/// `flat` in the stat's unit, stacking up the `is` chain and through includes, changing a stat's
/// value as read, its decay or its limits, never its stored value.
/// </summary>
public sealed class ModifiersTests
{
    // calm, every unit's through the units' block: 50 at start, losing 1 a second (5 a tick at 20
    // a second); the orc's and the sage's traits take what each test adds, calm's definition and
    // the other named traits too.
    private static string Text(string orc = "", string sage = "", string calm = "", string traits = "") =>
        $$"""
            sim: { ticks_per_second: 20 }
            families:
              types:
                brute: { traits: {} }
            factions:
              types:
                orc: { is: brute, traits: { {{orc}} } }
            units:
              traits: { include: [ calm ] }
              types:
                sage: { is: orc, traits: { calm: { stat: { start: 50, decay: { amount: 1, every: 1s } } }{{(
                  sage.Length > 0 ? ", " + sage : ""
            )}} } }
            traits:
              types:
                calm: { stat: { start: 0, max: 100 }{{calm}} }
            {{traits}}
            """;

    private static GameData Load(string orc = "", string sage = "", string calm = "", string traits = "") =>
        TestSims.Load(Text(orc, sage, calm, traits));

    private static DataLoad Raw(string sage) =>
        GameData.Load(
            [("data.yaml", Text(sage: sage))],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

    private static string[] Errors(string sage) =>
        Raw(sage)
            .Diagnostics.AsValueEnumerable()
            .Where(static d => d.Severity == Severity.Error)
            .Select(static d => d.Message)
            .ToArray();

    // The sage's calm after `ticks` steps: as read, with its limits and stored value.
    private static Bounded Calm(GameData data, int ticks = 1)
    {
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1));
        for (var tick = 0; tick < ticks; tick++)
            sim.Step();
        WordKey<StatData>? calm = null;
        foreach (var (stat, _) in data.Entry(data.Find<UnitEntry>("sage")).Traits.Keyed<StatData>())
            calm = stat;
        using var units = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in units)
            return sim.World.GetStat(chunk.Entities[0], sim.Content.KeyOf(calm!)); // !: the sage has calm
        throw new InvalidOperationException("No sage.");
    }

    [Fact]
    public void A_modifier_changes_the_value_as_read_never_the_stored_one()
    {
        // (5 000 + 1 000) × (100 + 50) / 100, on tick 1 before the decay is read: 5 000 - 5 stored.
        var calm = Calm(
            Load(orc: "modifiers: [ { stat: calm, flat: 10 } ]", sage: "modifiers: [ { stat: calm, percent: 50 } ]")
        );

        Assert.Equal(4_995, calm.Base);
        Assert.Equal((4_995 + 1_000) * 150 / 100, calm.Value);
    }

    [Fact]
    public void The_value_as_read_stays_within_the_limits()
    {
        var calm = Calm(Load(sage: "modifiers: [ { stat: calm, flat: 80 } ]"));

        Assert.Equal(10_000, calm.Value);
    }

    [Fact]
    public void A_percent_sum_below_minus_100_counts_as_minus_100()
    {
        var calm = Calm(Load(sage: "modifiers: [ { stat: calm, percent: -80 }, { stat: calm, percent: -70 } ]"));

        Assert.Equal(0, calm.Value);
    }

    [Fact]
    public void A_decay_modifier_changes_the_rate_exactly()
    {
        // 5 a tick, +100 %: 10 a tick; flat -1 a second: 5 a tick less. Over 20 ticks.
        Assert.Equal(
            5_000 - 200,
            Calm(Load(sage: "modifiers: [ { stat: calm.decay, percent: 100 } ]"), ticks: 20).Base
        );
        Assert.Equal(5_000, Calm(Load(sage: "modifiers: [ { stat: calm.decay, flat: -1 } ]"), ticks: 20).Base);
    }

    [Fact]
    public void A_limit_modifier_moves_the_limit_and_keeps_the_value_within_it()
    {
        var calm = Calm(Load(sage: "modifiers: [ { stat: calm.max, flat: -60 }, { stat: calm.min, flat: 10 } ]"));

        Assert.Equal((1_000, 4_000, 3_995), (calm.Min, calm.Max, calm.Base)); // 5 000 brought to 4 000, then a tick's decay
    }

    [Theory]
    [InlineData("", 10_000, 0)] // fixed (decision 284): the limits move within the bounds written
    [InlineData(", fixed: false", 15_000, -2_000)] // free: the limits move past them
    public void A_fixed_stats_limits_stay_within_its_bounds(string calm, int max, int min)
    {
        var text = Text(sage: "modifiers: [ { stat: calm.max, flat: 50 }, { stat: calm.min, flat: -20 } ]")
            .Replace("stat: { start: 0, max: 100 }", $"stat: {{ start: 0, max: 100{calm} }}", StringComparison.Ordinal);

        var stat = Calm(TestSims.Load(text));

        Assert.Equal((min, max), (stat.Min, stat.Max));
    }

    [Fact]
    public void Modifiers_stack_up_the_chain_and_through_includes_each_trait_once()
    {
        var data = Load(
            orc: "modifiers: [ { stat: calm, flat: 1 } ]",
            sage: "include: [ a, b ], modifiers: [ { stat: calm, flat: 2 } ]",
            traits: """
                a: { include: [ c ] }
                b: { include: [ c ] }
                c: { modifiers: [ { stat: calm, flat: 4 } ] }
            """
        );

        Assert.Equal(4_995 + 700, Calm(data).Value); // 1 + 2 + 4, c's once though both a and b include it
    }

    [Fact]
    public void A_trait_reached_twice_shows_its_modifiers_counted_once()
    {
        var data = Load(
            sage: "include: [ a, b ]",
            traits: """
                a: { include: [ c ] }
                b: { include: [ c ] }
                c: { modifiers: [ { stat: calm, flat: 4 } ] }
            """
        );
        var tree = data.TraitTree("units", "sage")!; // !: sage is there

        var c = tree.AsValueEnumerable()
            .Where(static l => l.Text is "a" or "b")
            .Select(static l => l.Children[0].Children[0])
            .ToArray();
        Assert.Equal(
            [("modifier: calm flat 4", false), ("modifier: calm flat 4", true)],
            c.AsValueEnumerable().Select(static l => (l.Text, l.Replaced)).ToArray()
        );
    }

    [Fact]
    public void A_gauge_splits_the_value_as_read()
    {
        var data = Load(
            sage: "modifiers: [ { stat: calm, flat: 30 } ]",
            calm: ", zones: { tense: { from: 0 }, serene: { from: 60 } }"
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1));
        sim.Step();

        using var zones = sim
            .World.Query()
            .With<GaugeZone>(sim.Content.GaugeOf(data.Find<TraitEntry>("calm")), Access.Read)
            .Build();
        var found = new List<int>();
        foreach (var chunk in zones)
        {
            found.AddRange(
                chunk.Field<GaugeZone>(0).ToArray().AsValueEnumerable().Select(static z => z.Index).ToArray()
            );
        }
        Assert.Equal([1], found); // 50 stored, 80 as read: serene
    }

    [Fact]
    public void Flat_is_written_in_the_stats_unit()
    {
        var data = Load(sage: "modifiers: [ { stat: calm, flat: 10 }, { stat: calm.decay, percent: 50 } ]");

        Assert.Equal(
            [(StatPart.Value, 1_000L, 0L), (StatPart.Decay, 0L, 50L)],
            data.Entry(data.Find<UnitEntry>("sage"))
                .Traits.Data!.Modifiers.AsValueEnumerable()
                .Select(static m => (m.Part, m.Flat, m.Percent))
                .ToArray() // !: read from the data
        );
    }

    [Theory]
    [InlineData("modifiers: { stat: calm }", "`modifiers` is a list: `modifiers: [ { stat: happiness, flat: -20 } ]`.")]
    [InlineData("modifiers: [ calm ]", "A modifier is `{ stat, flat }` or `{ stat, percent }`.")]
    [InlineData("modifiers: [ { flat: 1 } ]", "A modifier names its `stat`: `{ stat: happiness, flat: -20 }`.")]
    [InlineData(
        "modifiers: [ { stat: calm } ]",
        "A modifier has `flat` or `percent`, one of them: `{ stat: happiness, flat: -20 }`."
    )]
    [InlineData(
        "modifiers: [ { stat: calm, flat: 1, percent: 1 } ]",
        "A modifier has `flat` or `percent`, one of them: `{ stat: happiness, flat: -20 }`."
    )]
    [InlineData(
        "modifiers: [ { stat: calm, flat: 1, by: 2 } ]",
        "A modifier has `stat` and `flat` or `percent`, not `by`."
    )]
    [InlineData(
        "modifiers: [ { stat: calm.speed, flat: 1 } ]",
        "`speed` isn't part of a stat: write `.decay`, `.min` or `.max`, or nothing for its value."
    )]
    [InlineData(
        "modifiers: [ { stat: Moods.calm, flat: 1 } ]",
        "`Moods.calm` isn't a stat: write its name, as `hunger`, or with `.decay`, `.min` or `.max`."
    )]
    [InlineData(
        "modifiers: [ { stat: calm.decay.max, flat: 1 } ]",
        "`calm.decay.max` isn't a stat: write its name, as `hunger`, or with `.decay`, `.min` or `.max`."
    )]
    [InlineData(
        "modifiers: [ { stat: calm.rage, flat: 1 } ]",
        "`rage` isn't part of a stat: write `.decay`, `.min` or `.max`, or nothing for its value."
    )]
    [InlineData(
        "modifiers: [ { stat: mobile.speed, flat: 1 } ]",
        "`mobile` declares no stat: `mobile.speed` names none (a word's stats come with their first user, decision 296)."
    )]
    [InlineData(
        "modifiers: [ { stat: awareness, flat: 1 } ]",
        "`awareness` isn't a stat: no named trait `awareness` writes its `stat:` (decision 297)."
    )]
    [InlineData("modifiers: [ { stat: clam, flat: 1 } ]", "`clam` isn't a stat: did you mean `calm`?")]
    [InlineData("modifiers: [ { stat: calm, flat: 20000000 } ]", "`flat` is 20000000")]
    public void A_modifier_the_data_cant_mean_is_an_error_at_its_line(string modifiers, string error) =>
        Assert.Contains(Errors(modifiers), e => e.StartsWith(error, StringComparison.Ordinal));

    [Theory]
    [InlineData("combatant.attack", "`combatant.attack` isn't implemented yet")]
    [InlineData("mood.calm", "`mood.calm` isn't implemented yet: did you mean `moods`?")]
    public void A_modifier_on_a_word_not_implemented_yet_is_new_and_left_out(string stat, string message)
    {
        var load = Raw($"modifiers: [ {{ stat: {stat}, flat: 10 }} ]");

        Assert.NotNull(load.Data);
        Assert.Contains(
            load.Diagnostics,
            d => d.Severity == Severity.New && d.Message.StartsWith(message, StringComparison.Ordinal)
        );
        Assert.Equal(4_995, Calm(load.Data).Value);
        Assert.DoesNotContain("modifiers", load.Data.Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_trait_tree_lists_modifiers_with_their_source()
    {
        var data = Load(orc: "modifiers: [ { stat: calm.decay, percent: 50 } ]");

        Assert.Contains(
            data.TraitTree("units", "sage")!,
            static l => l is { Text: "modifier: calm.decay percent 50", Source: "orc (factions)", Replaced: false }
        ); // !: sage is there
    }

    [Fact]
    public void The_builder_refuses_a_modifier_with_both_numbers()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        var calm = builder.Stat(builder.Keys<StatData>(["calm"])[0]);

        Assert.Throws<ArgumentException>(() => builder.Modifier(calm, StatPart.Value, 1, 1));
    }

    [Fact]
    public void The_builder_refuses_anothers_stat_even_with_the_same_name()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        builder.Keys<StatData>(["calm"]);
        var foreign = new GameDataBuilder(LoumGame.Definition);
        var theirs = foreign.Stat(foreign.Keys<StatData>(["calm"])[0]);

        Assert.Throws<ArgumentException>(() => builder.Modifier(theirs, StatPart.Value, 1, 0));
    }

    [Fact]
    public void The_builder_refuses_a_modifier_it_didnt_make()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        var foreign = new GameDataBuilder(LoumGame.Definition);
        var theirs = foreign.Modifier(foreign.Stat(foreign.Keys<StatData>(["calm"])[0]), StatPart.Value, 1, 0);

        Assert.Throws<ArgumentException>(() => builder.Traits([], [], [theirs]));
    }

    [Fact]
    public void The_builder_refuses_numbers_past_the_bound()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        var calm = builder.Stat(builder.Keys<StatData>(["calm"])[0]);

        Assert.Throws<ArgumentException>(() => builder.Modifier(calm, StatPart.Value, Limits.Bound + 1, 0));
    }

    [Fact]
    public void A_game_query_reads_the_value_as_read_and_the_base()
    {
        var data = Load(sage: "modifiers: [ { stat: calm, flat: 10 } ]");
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1));
        sim.Step();
        var seen = new List<(int Value, int Base, int Read)>();

        foreach (var chunk in VitalsQuery.Build(sim.World))
        {
            foreach (var stat in chunk.Bounded)
                seen.Add((stat.Value, stat.Base, 0));
        }
        foreach (var chunk in ReadVitalsQuery.Build(sim.World))
        {
            for (var i = 0; i < chunk.Bounded.Length; i++)
                seen.Add((chunk.Bounded[i].Value, chunk.Bounded[i].Base, 1));
        }

        Assert.Equal([(5_995, 4_995, 0), (5_995, 4_995, 1)], seen);
    }

    [Theory]
    [InlineData(1_073_741_823, 1, 0, 1)] // past the bound once modified: scaled down, still a fraction
    [InlineData(100, 3, -1_000, 50)] // a negative rate times a percent: toward zero
    public void Compute_keeps_a_rate_within_the_bound(long amount, long every, long decayFlat, long decayPercent)
    {
        var (rate, _, _, _, _) = StatsSystem.Compute(
            new Limits(0, 10_000, new Rate(amount, every)),
            new StatMods(0, 0, decayFlat, decayPercent, 0, 0, 0, 0)
        );

        Assert.InRange(rate.Every, 1, Limits.Bound);
        Assert.InRange(Math.Abs(rate.Q), 0, Limits.Bound);
    }

    [Fact]
    public void Compute_never_lets_the_limits_cross()
    {
        var (_, min, max, _, _) = StatsSystem.Compute(
            new Limits(0, 10_000, Rate.Never),
            new StatMods(0, 0, 0, 0, 9_000, 0, -5_000, 0)
        );

        Assert.Equal((9_000, 9_000), (min, max));
    }

    [Fact]
    public void Compute_keeps_a_fixed_stats_limits_within_its_bounds()
    {
        var (_, min, max, _, _) = StatsSystem.Compute(
            new Limits(0, 10_000, Rate.Never),
            new StatMods(0, 0, 0, 0, -5_000, 0, 5_000, 0)
        );
        var (_, freeMin, freeMax, _, _) = StatsSystem.Compute(
            new Limits(0, 10_000, Rate.Never, Fixed: false),
            new StatMods(0, 0, 0, 0, -5_000, 0, 5_000, 0)
        );

        Assert.Equal((0, 10_000), (min, max)); // decision 284
        Assert.Equal((-5_000, 15_000), (freeMin, freeMax));
    }

    [Fact]
    public void Compute_truncates_a_negative_limit_toward_zero()
    {
        var (_, min, _, _, _) = StatsSystem.Compute(
            new Limits(-301, 10_000, Rate.Never, Fixed: false),
            new StatMods(0, 0, 0, 0, 0, 50, 0, 0)
        );

        Assert.Equal(-451, min); // -301 × 150 / 100 = -451.5, toward zero
    }
}
