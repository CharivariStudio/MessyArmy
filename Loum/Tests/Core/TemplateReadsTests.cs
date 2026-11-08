using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// Units reading their templates (decisions 237, 238, 241, 246 and 247): a condition at a scope
/// reads that template's view, its static traits, the live ones up its chain and its own averages'
/// zones; a template's flip reaches its units within the tick; a scope a unit's chain lacks is
/// false there, and an error when no holder can reach it; an average's zone never flows down.
/// </summary>
public sealed class TemplateReadsTests
{
    // orc's units lose 5 hundredths of calm a tick from 61: orc's average leaves serene on tick
    // 61 (below 58). `fear` adds 10 to grit, which starts at 20. elf's scouts stay at 70.
    // Template `a` has no faction up its chain; it includes `watch`, as sage does. Each faction
    // averages calm counting every unit.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { BRUTE } }
        factions:
          shared: { average: [ { stat: calm.value, by: units } ] } # each faction's average of its units (decisions 310 and 313)
          types:
            orc: { is: brute, traits: { ORC } }
            elf: { is: brute, traits: {} }
        units:
          types:
            sage: { is: orc, traits: { include: [ calm, grit SAGE ], calm: { stats: { value: { start: 61, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 20 } } } } }
            scout: { is: elf, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70 } } }, grit: { stats: { value: { start: 20 } } } } }
            rock: { is: orc, traits: { include: [ calm, grit ], calm: { stats: { value: { start: 70 } } }, grit: { stats: { value: { start: 20 } } } } }
        templates:
          types:
            a: { traits: { include: [ watch ] } }
        traits:
          types:
            fear: { modifiers: [ { stat: grit.value, flat: 10 } ] }
            mark: {}
            chief: { include: [mark] }
            watch: { WATCH }
            grit: { stats: { value: { start: 0, max: 100 } } }
            calm:
              stats:
                value:
                  start: 0
                  max: 100
                  margin: 2
                  zones:
                    raging: { from: 0 }
                    tense: { from: 40 }
                    serene: { from: 60 }
        """;

    private static GameData Load(string brute = "", string orc = "", string watch = "", string sage = ", watch") =>
        TestSims.Load(
            Text.Replace("BRUTE", brute, StringComparison.Ordinal)
                .Replace("ORC", orc, StringComparison.Ordinal)
                .Replace("WATCH", watch, StringComparison.Ordinal)
                .Replace("SAGE", sage, StringComparison.Ordinal)
        );

    private static string While(string when, string grants = "include: [fear]") =>
        $"while: [ {{ when: {when}, grants: {{ {grants} }} }} ]";

    private static Sim New(GameData data, int sages = 2, int scouts = 2, int threads = 1, int rowsPerWorker = 16_384)
    {
        var start = SimStart.Empty;
        if (sages > 0)
            start = start.Spawn(data.Find<UnitEntry>("sage"), sages);
        if (scouts > 0)
            start = start.Spawn(data.Find<UnitEntry>("scout"), scouts);
        return new Sim(1, data, start, threads, rowsPerWorker);
    }

    // Every unit of a unit type, in its chunk's order.
    private static List<Entity> Units(Sim sim, GameData data, string unit)
    {
        var prefab = sim.Content.PrefabOf(data.Find<UnitEntry>(unit));
        var units = new List<Entity>();
        using var query = sim
            .World.Query()
            .With<OwnPrefab>(Access.Read)
            .With(sim.Content.Bits.Own, Access.Read)
            .Build();
        foreach (var chunk in query)
        {
            if (chunk.Shared<OwnPrefab>(0).Prefab == prefab)
                units.AddRange(chunk.Entities.ToArray());
        }
        return units;
    }

    private static int Grit(Sim sim, GameData data, Entity unit)
    {
        foreach (var (key, _) in data.Entry(data.Find<UnitEntry>("sage")).Traits.Keyed<StatData>())
        {
            if (data.Key(key) == "grit.value")
                return sim.World.GetStat(unit, sim.Content.KeyOf(key)).Value;
        }
        throw new InvalidOperationException("No grit.");
    }

    private static bool Has(Sim sim, GameData data, Entity unit, string trait)
    {
        var own = new ulong[sim.Content.Bits.Own.Words];
        sim.World.GetWords(unit, sim.Content.Bits.Own, own);
        return TraitBits.Test(own, data.Find<TraitEntry>(trait).Index);
    }

    private static TemplateAverage Orc(Sim sim, GameData data) =>
        sim.World.Get<TemplateAverage>(
            sim.Content.CompanionOf(data.Find<FactionEntry>("orc")),
            sim.Content.GaugeOf(data.Stat(new StatKey("calm", "value")))
        );

    [Fact]
    public void A_unit_holds_a_grant_while_its_faction_is_in_a_zone_and_loses_it_the_tick_the_faction_leaves()
    {
        // As skeletons hold `fear` while their faction is furious (decision 201): orc's units while it's serene.
        var data = Load(brute: While("{ has: serene, scope: faction }"));
        using var sim = New(data);
        var sage = Units(sim, data, "sage")[0];
        var scout = Units(sim, data, "scout")[0];
        var left = 0;

        for (var tick = 1; tick <= 80; tick++)
        {
            sim.Step();
            var serene = Orc(sim, data).Zone.Index == 2;
            if (!serene && left == 0)
                left = tick;
            Assert.Equal(serene ? 3_000 : 2_000, Grit(sim, data, sage)); // the same tick as its faction (decision 237)
            Assert.Equal(3_000, Grit(sim, data, scout)); // elf, 70: serene throughout
        }

        Assert.Equal(61, left);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70)] // over 63 traits: the evaluation's path past one word
    public void A_factions_flip_reaches_a_unit_whose_own_zone_never_changes(int fillers)
    {
        // A rock at 70 stays serene; with a sage, orc's average (70 + sage) / 2 leaves serene when
        // the sage drops below 46 (tick 301), a tick the sage, tense since tick 61, doesn't move
        // either: only the faction's flip can reach them (decision 246).
        var filler = string.Concat(ValueEnumerable.Range(0, fillers).Select(static i => $"    f{i}: {{}}\n").ToArray());
        var data = TestSims.Load(
            // `fear` once the faction is tense: the rock holds nothing before, so its last look is
            // whole and nothing of its own differs on the flip's tick: only the flip can find it.
            Text.Replace("BRUTE", While("{ has: tense, scope: faction }"), StringComparison.Ordinal)
                .Replace("ORC", "", StringComparison.Ordinal)
                .Replace("WATCH", "", StringComparison.Ordinal)
                .Replace("SAGE", ", watch", StringComparison.Ordinal)
                .Replace("  mark: {}\n", "  mark: {}\n" + filler, StringComparison.Ordinal)
        );
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1).Spawn(data.Find<UnitEntry>("rock"), 1)
        );
        var rock = Units(sim, data, "rock")[0];
        var left = 0;
        Assert.Equal(fillers > 0, sim.Content.Bits.Own.Words > 1); // the path past one word, or not

        for (var tick = 1; tick <= 320; tick++)
        {
            sim.Step();
            var serene = Orc(sim, data).Zone.Index == 2;
            if (!serene && left == 0)
                left = tick;
            Assert.Equal(serene ? 2_000 : 3_000, Grit(sim, data, rock));
        }

        Assert.Equal(301, left);
    }

    [Fact]
    public void An_average_zone_never_flows_down_to_a_units_own_has()
    {
        // Decision 247: `has: serene` is the sage's own zone. A rock at 70 keeps orc's average
        // serene while the sage itself turns tense (below 58, on tick 61).
        var data = Load(
            brute: "while: [ { when: { has: serene, scope: faction }, grants: { include: [mark] } }, { when: { has: serene }, grants: { include: [fear] } } ]"
        );
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1).Spawn(data.Find<UnitEntry>("rock"), 1)
        );
        var sage = Units(sim, data, "sage")[0];

        for (var tick = 1; tick <= 70; tick++)
            sim.Step();

        Assert.Equal(2, Orc(sim, data).Zone.Index); // (70 + 57.5) / 2: serene
        Assert.True(Has(sim, data, sage, "mark")); // read at its faction's scope
        Assert.False(Has(sim, data, sage, "fear")); // its own zone: tense
        Assert.Equal(2_000, Grit(sim, data, sage));
    }

    [Theory]
    [InlineData("{ is: factions.orc, scope: faction }", true, false)] // a template's entry, at its scope
    [InlineData("{ is: families.brute, scope: faction }", true, true)] // its chain's: a faction is its family
    [InlineData("{ min: tense, scope: faction }", true, true)] // a range of its zones
    [InlineData("{ max: tense, scope: faction }", false, false)]
    [InlineData("{ has: serene, scope: factions.orc }", true, true)] // a named scope: the same entry for all
    [InlineData("{ is: units.sage, scope: type }", true, false)] // its own entry
    [InlineData("{ not: { has: raging, scope: faction } }", true, true)]
    [InlineData("{ not: { stat: calm.value, below: 20, scope: faction } }", true, true)] // a threshold there: its average (decision 336)
    [InlineData("{ stat: calm.value, at_least: 65, scope: faction }", false, true)] // orc's 61, elf's 70
    public void A_condition_reads_the_template_its_scope_reaches(string when, bool sage, bool scout)
    {
        var data = Load(brute: While(when));
        using var sim = New(data);

        sim.Step();

        Assert.Equal(sage ? 3_000 : 2_000, Grit(sim, data, Units(sim, data, "sage")[0]));
        Assert.Equal(scout ? 3_000 : 2_000, Grit(sim, data, Units(sim, data, "scout")[0]));
    }

    [Theory]
    [InlineData("{ has: serene, scope: faction }", false, true)] // decision 241: no faction, nothing to have
    [InlineData("{ is: families.brute, scope: faction }", false, true)] // not even what every faction is
    [InlineData("{ not: { has: raging, scope: faction } }", true, true)] // and its `not` true
    public void A_scope_a_units_chain_lacks_is_false_there_and_its_not_true(string when, bool a, bool sage)
    {
        // `watch` is carried by sage (below orc, serene) and by template `a` (no faction up its chain).
        var data = Load(watch: While(when, "include: [mark]"));
        using var sim = New(data, sages: 1, scouts: 0);
        var template = sim.World.Spawn(sim.Content.PrefabOf(data.Find<TemplateEntry>("a")));

        sim.Step();

        Assert.Equal(a, Has(sim, data, template, "mark"));
        Assert.Equal(sage, Has(sim, data, Units(sim, data, "sage")[0], "mark"));
    }

    // The text with a `while` in the templates' own block (decision 285): template `a` holds it, no unit does.
    private static string WithTemplatesWhile(string item) =>
        Text.Replace("BRUTE", "", StringComparison.Ordinal)
            .Replace("ORC", "", StringComparison.Ordinal)
            .Replace("WATCH", "", StringComparison.Ordinal)
            .Replace("SAGE", ", mark", StringComparison.Ordinal)
            .Replace(
                "templates:\n  types:",
                $"templates:\n  traits: {{ while: [ {item} ] }}\n  types:",
                StringComparison.Ordinal
            );

    // Decision 307: what the data says doesn't bind, and the data loaded without it.
    private static (string[] Warnings, GameData Data) Unbound(string text)
    {
        var load = GameData.Load(
            [("data.yaml", text)],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        Assert.NotNull(load.Data);
        return (
            [
                .. load
                    .Diagnostics.AsValueEnumerable()
                    .Where(static d => d.Severity == Severity.Warning)
                    .Select(static d => d.Message),
            ],
            load.Data
        );
    }

    [Fact]
    public void A_scope_no_holder_of_a_sections_block_reaches_is_left_out_naming_the_block()
    {
        var (warnings, data) = Unbound(
            WithTemplatesWhile("{ when: { has: serene, scope: faction }, grants: { include: [fear] } }")
        );

        Assert.Equal(
            [
                "`when { has: serene, scope: faction }`: no unit below `all templates` has a `faction` (decision 241): this condition can never be true. This `while` is left out (decision 281).",
            ],
            warnings
        );
        Assert.Null(data.BlockOf(typeof(TemplateEntry))?.Whiles.AsValueEnumerable().FirstOrDefault());
        using var sim = New(data, sages: 1, scouts: 0);
    }

    [Fact]
    public void A_threshold_no_holder_of_a_sections_block_has_is_left_out_naming_the_block()
    {
        var (warnings, _) = Unbound(
            WithTemplatesWhile("{ when: { stat: calm.value, at_least: 50 }, grants: { include: [fear] } }")
        );

        Assert.Equal(
            [
                "`when { stat: calm.value, at_least: 50 }`: `calm.value` is on no unit below `all templates`: this threshold can never be true (decision 220). This `while` is left out (decision 281).",
            ],
            warnings
        );
    }

    [Fact]
    public void A_scope_no_holder_reaches_is_left_out_naming_the_trait_carrying_it()
    {
        // Only template `a` carries `watch`: no holder has a faction.
        var (warnings, _) = Unbound(
            Text.Replace("BRUTE", "", StringComparison.Ordinal)
                .Replace("ORC", "", StringComparison.Ordinal)
                .Replace("WATCH", While("{ has: serene, scope: faction }", "include: [mark]"), StringComparison.Ordinal)
                .Replace("SAGE", "", StringComparison.Ordinal)
        );

        var warning = Assert.Single(warnings);
        Assert.Contains("has a `faction` (decision 241)", warning, StringComparison.Ordinal);
        Assert.Contains("with `watch`", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4, 1)]
    [InlineData(4, 3)]
    public void A_split_sim_reads_its_templates_as_a_sequential_one(int threads, int rowsPerWorker)
    {
        var data = Load(brute: While("{ has: serene, scope: faction }"));
        using var sequential = New(data, sages: 7, scouts: 5);
        using var split = New(data, sages: 7, scouts: 5, threads, rowsPerWorker);

        for (var tick = 0; tick < 120; tick++)
        {
            sequential.Step();
            split.Step();
            foreach (var unit in new[] { "sage", "scout" })
            {
                Assert.Equal(
                    Units(sequential, data, unit).AsValueEnumerable().Select(u => Grit(sequential, data, u)).ToArray(),
                    Units(split, data, unit).AsValueEnumerable().Select(u => Grit(split, data, u)).ToArray()
                );
            }
        }
    }

    [Theory]
    [InlineData("mark")] // the trait itself
    [InlineData("chief")] // a trait including it
    public void A_scope_reads_the_live_traits_up_its_templates_chain_with_what_they_include(string live)
    {
        // A live trait an effect gave the family (a decree, decisions 238 and 348), as the effects
        // pass writes it on the family's companion: read at each faction's scope, up its chain.
        var data = Load(brute: While("{ has: mark, scope: faction }"));
        using var sim = New(data);
        var bits = new ulong[sim.Content.Companions.Effects.Words];
        TraitBits.Set(bits, data.Find<TraitEntry>(live).Index);
        sim.World.SetWords(
            sim.Content.CompanionOf(data.Find<FamilyEntry>("brute")),
            sim.Content.Companions.Effects,
            bits
        );

        sim.Step();

        Assert.Equal(3_000, Grit(sim, data, Units(sim, data, "scout")[0])); // elf's chain: brute's
        Assert.Equal(3_000, Grit(sim, data, Units(sim, data, "sage")[0]));
    }

    [Fact]
    public void A_template_read_by_no_condition_gives_no_view()
    {
        var data = Load(brute: While("{ has: serene }"));
        using var sim = New(data);

        Assert.Equal(0, sim.Content.Views.Count);
    }
}
