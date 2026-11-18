using System.Globalization;
using System.Text;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;

namespace Loum.Tests.Core;

/// <summary>
/// The data's <c>while</c>s evaluated on the unit itself (decisions 199, 200, 204, 209, 210, 214
/// and 216 to 224): one holds from the tick its condition does and stops exactly when it doesn't,
/// its grants' traits and modifiers with it, each trait once; a chain settles within the tick;
/// what carries a <c>while</c> (its entry, a named trait) decides whether a unit has it; the unit's
/// trait list shows what holds. Then the hard cases a red team looked for: word boundaries,
/// nesting, zones and their includes, carriers, chains, cycles, spawns and threads.
/// </summary>
public sealed class WhileEvaluationTests
{
    // calm starts at 70 and loses 5 hundredths a tick: serene until tick 240, tense from 241,
    // raging from 641 (below 40 minus 2). grit and ease don't move.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { while: [ WHILE ] } }
        factions:
          shared: { average: [ calm.value ] } # each faction's average of calm, read at `scope: faction` (decision 310)
          types:
            orc: { is: brute, traits: {} }
            elf: { is: brute, traits: {} }
        units:
          types:
            sage: { is: orc, traits: { include: [ calm, grit, ease INCLUDE ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 20 } } }, ease: { stats: { value: { start: 80 } } } } }
            scout: { is: elf, traits: { include: [ calm, grit, ease ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 20 } } }, ease: { stats: { value: { start: 80 } } } } }
        traits:
          types:
            berserk: { modifiers: [ { stat: grit.value, flat: 10 } ] }
            focus: { modifiers: [ { stat: ease.value, flat: 5 } ] }
            a: {}
            b: {}
        FILLER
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
            grit: { stats: { value: { start: 0, max: 100 } } }
            ease: { stats: { value: { start: 0, max: 100 } } }
        """;

    private static string Build(string whiles, string include = "", string filler = "") =>
        Text.Replace("WHILE", whiles, StringComparison.Ordinal)
            .Replace("INCLUDE", include, StringComparison.Ordinal)
            .Replace("FILLER", filler, StringComparison.Ordinal);

    private static GameData Load(string whiles, string include = "", string filler = "") =>
        TestSims.Load(Build(whiles, include, filler));

    // `count` empty traits, f0 to f{count - 1}, as lines of `traits:`.
    private static string Fillers(int count)
    {
        var text = new StringBuilder();
        for (var i = 0; i < count; i++)
            text.Append("    f").Append(i).Append(": {}\n");
        return text.ToString();
    }

    private static Sim New(GameData data, int count = 3, int threads = 1, int rows = 16_384) =>
        new(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), count), threads, rows);

    private static Entity First(Sim sim, GameData data, string unit = "sage")
    {
        using var units = sim.World.Query().With<SimId>(Access.Read).With<OwnPrefab>(Access.Read).Build();
        var prefab = sim.Content.PrefabOf(data.Find<UnitEntry>(unit));
        foreach (var chunk in units)
        {
            if (chunk.Shared<OwnPrefab>(1).Prefab == prefab)
                return chunk.Entities[0];
        }

        throw new InvalidOperationException($"No {unit}.");
    }

    private static List<Entity> All(Sim sim)
    {
        using var units = sim.World.Query().With<SimId>(Access.Read).Build();
        var all = new List<Entity>();
        foreach (var chunk in units)
            all.AddRange(chunk.Entities.ToArray());
        return all;
    }

    private static int Read(Sim sim, GameData data, Entity unit, string mood)
    {
        foreach (var (key, _) in data.Entry(data.Find<UnitEntry>("sage")).Traits.Keyed<StatData>())
        {
            if (data.Key(key) == $"{mood}.value")
                return sim.World.GetStat(unit, sim.Content.KeyOf(key)).Value;
        }

        throw new InvalidOperationException($"No mood {mood}.");
    }

    // The traits and modifiers a unit holds through its written `while`s: each line's text and source.
    private static (string Text, string Source)[] Granted(Sim sim, Entity unit) =>
        sim.TraitsOf(unit)
            .AsValueEnumerable()
            .Where(static l => l.Source.StartsWith("when ", StringComparison.Ordinal))
            .Select(static l => (l.Text, l.Source))
            .ToArray();

    // Their texts alone.
    private static string[] GrantedNames(Sim sim, Entity unit) =>
        sim.TraitsOf(unit)
            .AsValueEnumerable()
            .Where(static l => l.Source.StartsWith("when ", StringComparison.Ordinal))
            .Select(static l => l.Text)
            .ToArray();

    private static bool HasBit(Sim sim, GameData data, Entity unit, string trait)
    {
        var bits = new ulong[sim.Content.Bits.Own.Words];
        sim.World.GetWords(unit, sim.Content.Bits.Own, bits);
        return TraitBits.Test(bits, data.Find<TraitEntry>(trait).Index);
    }

    private static void Steps(Sim sim, int count)
    {
        for (var i = 0; i < count; i++)
            sim.Step();
    }

    [Fact]
    public void A_while_holds_from_the_tick_its_condition_does_and_stops_exactly()
    {
        var data = Load("{ when: { has: serene }, grants: { include: [berserk] } }");
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step(); // placed serene: the `while` holds, its grant set, the stats computed again

        Assert.Equal(3_000, Read(sim, data, sage, "grit")); // 20 + 10
        Assert.Equal([("berserk", "when { has: serene }, from brute (families)")], Granted(sim, sage));
        Steps(sim, 239);
        Assert.Equal(3_000, Read(sim, data, sage, "grit")); // still serene at tick 240
        sim.Step(); // tick 241: tense

        Assert.Equal(2_000, Read(sim, data, sage, "grit"));
        Assert.Empty(Granted(sim, sage));
    }

    [Fact]
    public void A_chain_settles_within_the_tick()
    {
        // Decision 223: berserk, granted on the first tick, is read by the second `while` that tick.
        var data = Load(
            "{ when: { has: serene }, grants: { include: [berserk] } }, { when: { has: berserk }, grants: { include: [focus] } }"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();
        Assert.Equal((3_000, 8_500), (Read(sim, data, sage, "grit"), Read(sim, data, sage, "ease")));
        Assert.Equal(["berserk", "focus"], GrantedNames(sim, sage));

        Steps(sim, 240); // tick 241: tense, berserk goes, and focus with it
        Assert.Equal((2_000, 8_000), (Read(sim, data, sage, "grit"), Read(sim, data, sage, "ease")));
        Assert.Empty(Granted(sim, sage));
    }

    [Fact]
    public void A_while_on_a_named_trait_holds_only_on_units_that_have_the_trait()
    {
        // watchful carries the `while`: the sage includes it, the scout doesn't (decision 210:
        // the template's traits count as the unit's).
        var data = TestSims.Load(
            Build("WHILE", include: ", watchful")
                .Replace("traits: { while: [ WHILE ] }", "traits: {}", StringComparison.Ordinal)
                .Replace(
                    "focus: {",
                    "watchful: { while: [ { when: { has: serene }, grants: { include: [focus] } } ] }\n    focus: {",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1).Spawn(data.Find<UnitEntry>("scout"), 1)
        );
        var sage = First(sim, data);
        var scout = First(sim, data, "scout");

        sim.Step();

        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        Assert.Equal([("focus", "when { has: serene }, from watchful (traits)")], Granted(sim, sage));
        Assert.Equal(8_000, Read(sim, data, scout, "ease"));
        Assert.Empty(Granted(sim, scout));
    }

    [Fact]
    public void A_while_on_a_granted_trait_holds_once_the_trait_is_granted()
    {
        // berserk carries the second `while`: present only once the first grants it.
        var loaded = TestSims.Load(
            Build("{ when: { has: serene }, grants: { include: [berserk] } }")
                .Replace(
                    "berserk: { modifiers: [ { stat: grit.value, flat: 10 } ] }",
                    "berserk: { modifiers: [ { stat: grit.value, flat: 10 } ], while: [ { when: { has: serene }, grants: { include: [focus] } } ] }",
                    StringComparison.Ordinal
                )
        );
        using var sim = New(loaded);
        var sage = First(sim, loaded);

        sim.Step(); // berserk granted, its own `while` evaluated in the same tick (decision 223)

        Assert.Equal(8_500, Read(sim, loaded, sage, "ease"));
        Assert.Equal(
            [
                ("berserk", "when { has: serene }, from brute (families)"),
                ("focus", "when { has: serene }, from berserk (traits)"),
            ],
            Granted(sim, sage)
        );
    }

    [Theory]
    [InlineData("{ is: factions.orc }", true)] // true with nothing flipped: holds from the first tick
    [InlineData("{ is: factions.elf }", false)]
    [InlineData("{ not: { has: raging } }", true)]
    [InlineData("{ min: tense }", true)]
    [InlineData("{ max: tense }", false)]
    [InlineData("[ { is: factions.orc }, { any: [ { has: raging }, { min: serene } ] } ]", true)]
    [InlineData("{ has: serene, scope: faction }", true)] // orc's average of calm, 70: serene (decisions 238 and 310)
    [InlineData("{ has: raging, scope: faction }", false)]
    [InlineData("{ stat: calm.value, at_least: 10 }", true)] // a threshold (decision 217)
    [InlineData("{ stat: calm.value, below: 60 }", false)]
    [InlineData("{ not: { stat: calm.value, at_least: 80 } }", true)]
    public void A_condition_is_evaluated_on_the_first_tick(string when, bool holds)
    {
        var data = Load($"{{ when: {when}, grants: {{ include: [focus] }} }}");
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();

        Assert.Equal(holds ? 8_500 : 8_000, Read(sim, data, sage, "ease"));
        Assert.Equal(holds ? 1 : 0, Granted(sim, sage).Length);
    }

    [Fact]
    public void A_range_of_zones_holds_until_the_unit_leaves_it()
    {
        var data = Load("{ when: { min: serene }, grants: { include: [focus] } }");
        using var sim = New(data);
        var sage = First(sim, data);

        Steps(sim, 240);
        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        sim.Step(); // tick 241: tense

        Assert.Equal(8_000, Read(sim, data, sage, "ease"));
    }

    [Fact]
    public void Each_written_while_is_numbered_after_the_zones_with_its_bit()
    {
        var data = Load(
            "{ when: { has: serene }, grants: { include: [berserk] } }, { when: { has: serene, scope: faction }, grants: { include: [focus] } }"
        );
        using var sim = New(data);
        var written = sim.Content.Whiles.Written;

        Assert.Equal([(3, 0), (4, 1)], written.AsValueEnumerable().Select(static w => (w.Number, w.Slot)).ToArray());
        Assert.NotNull(written[0].Steps);
        Assert.Contains(written[1].Steps!, static s => s.Code == StepCode.ScopeBit); // !: compiled: a template's scope reads its view
        Assert.Equal(2, sim.Content.Bits.WhileCount);
    }

    [Fact]
    public void A_grant_blocks_own_modifiers_count_once_per_while_holding()
    {
        // Decision 219: no trait to count once, so each holding `while` gives its block's modifiers.
        var data = Load(
            "{ when: { has: serene }, grants: { modifiers: [ { stat: ease.value, flat: 3 } ] } }, { when: { not: { has: raging } }, grants: { modifiers: [ { stat: ease.value, flat: 3 } ] } }"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();

        Assert.Equal(8_600, Read(sim, data, sage, "ease"));
        Assert.Equal(
            [
                ("modifiers: { stat: ease.value, flat: 3 }", "when { has: serene }, from brute (families)"),
                ("modifiers: { stat: ease.value, flat: 3 }", "when { not: { has: raging } }, from brute (families)"),
            ],
            Granted(sim, sage)
        );
        Steps(sim, 240); // tense: the first stops
        Assert.Equal(8_300, Read(sim, data, sage, "ease"));
    }

    [Fact]
    public void A_trait_the_template_has_counts_once_and_shows_in_its_tree_only()
    {
        // Decision 219: the sage includes focus; the `while` granting it again adds nothing.
        var data = TestSims.Load(Build("{ when: { has: serene }, grants: { include: [focus] } }", include: ", focus"));
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();

        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        Assert.Empty(Granted(sim, sage));
        Assert.Contains(sim.TraitsOf(sage), static l => l is { Text: "focus", Source: "included" });
    }

    [Fact]
    public void A_prefab_holds_no_while()
    {
        var data = Load("{ when: { is: factions.orc }, grants: { include: [focus] } }");
        using var sim = New(data);
        sim.Step();

        Assert.Empty(Granted(sim, sim.Content.PrefabOf(data.Find<UnitEntry>("sage"))));
    }

    // ---- the hard cases ----

    // ---- zones' traits and what they include ----

    [Fact]
    public void Has_a_trait_a_zone_includes()
    {
        // A zone's trait including a named trait gives the unit that trait's bit with its modifiers:
        // the service makes a unit's bits whole from its zones, their includes with them.
        var data = TestSims.Load(
            Build("{ when: { has: calmness }, grants: { include: [focus] } }", filler: "    calmness: {}\n")
                .Replace("serene: { from: 60 }", "serene: { from: 60, include: [calmness] }", StringComparison.Ordinal)
        );
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step(); // serene, which includes calmness

        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
    }

    [Fact]
    public void A_while_carried_by_a_trait_a_zone_includes_holds_in_that_zone()
    {
        // calmness's own `while` has calmness's bit as its carrier: a unit in serene has it.
        var data = TestSims.Load(
            Build(
                    "{ when: { has: a }, grants: {} }",
                    filler: "    calmness: { while: [ { when: { has: serene }, grants: { include: [focus] } } ] }\n"
                )
                .Replace("serene: { from: 60 }", "serene: { from: 60, include: [calmness] }", StringComparison.Ordinal)
        );
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step(); // serene's include, then its `while`, the same tick

        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
    }

    // ---- thresholds (decisions 207, 217 and 220) ----

    [Fact]
    public void A_threshold_holds_from_its_bound_and_stops_past_its_margin()
    {
        // calm from 70 down 5 hundredths a tick: below 65 from tick 101, but on until it's
        // below 65 minus 1: tick 121 (6 395).
        var data = Load("{ when: { stat: calm.value, at_least: 65, margin: 1 }, grants: { include: [focus] } }");
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();
        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        Steps(sim, 119); // tick 120: calm 64, within the margin
        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        sim.Step(); // tick 121: below 64
        Assert.Equal(8_000, Read(sim, data, sage, "ease"));
        Assert.Empty(Granted(sim, sage));
    }

    [Fact]
    public void A_threshold_reads_the_value_as_read_its_margin_on_the_other_side_for_below()
    {
        // ease 80, below 90: on. Tense gives ease +12 as read (92: past 90, within its
        // 5 margin), raging +15 (95: off). A zone's modifier reaches the value as read at its
        // tick's end (decision 173), so the threshold pass reads it the tick after.
        var data = TestSims.Load(
            Build("{ when: { stat: ease.value, below: 90, margin: 5 }, grants: { include: [berserk] } }")
                .Replace(
                    "tense: { from: 40 }",
                    "tense: { from: 40, modifiers: [ { stat: ease.value, flat: 12 } ] }",
                    StringComparison.Ordinal
                )
                .Replace(
                    "raging: { from: 0 }",
                    "raging: { from: 0, modifiers: [ { stat: ease.value, flat: 15 } ] }",
                    StringComparison.Ordinal
                )
        );
        using var sim = New(data);
        var sage = First(sim, data);

        Steps(sim, 242); // tense since 241: ease 92, still on
        Assert.Equal((9_200, 3_000), (Read(sim, data, sage, "ease"), Read(sim, data, sage, "grit")));
        Steps(sim, 400); // raging since 641: ease 95, off on 642
        Assert.Equal((9_500, 2_000), (Read(sim, data, sage, "ease"), Read(sim, data, sage, "grit")));
    }

    [Theory]
    [InlineData("include")] // the sage includes watchful
    [InlineData("grant")] // the brutes are granted watchful while serene
    [InlineData("zone")] // serene's trait carries it
    public void A_threshold_while_on_a_named_trait_is_held_wherever_the_trait_is(string how)
    {
        // Decision 220: whatever brings the trait carrying it, a unit with the stat can hold it.
        const string Watchful =
            "watchful: { while: [ { when: { stat: ease.value, at_least: 50 }, grants: { include: [focus] } } ] }";
        var text = how switch
        {
            "include" => Build(
                "{ when: { has: serene }, grants: { include: [a] } }",
                include: ", watchful",
                filler: $"    {Watchful}\n"
            ),
            "grant" => Build("{ when: { has: serene }, grants: { include: [watchful] } }", filler: $"    {Watchful}\n"),
            _ => Build("{ when: { has: serene }, grants: { include: [a] } }")
                .Replace(
                    "serene: { from: 60 }",
                    "serene: { from: 60, while: [ { when: { stat: ease.value, at_least: 50 }, grants: { include: [focus] } } ] }",
                    StringComparison.Ordinal
                ),
        };
        var data = TestSims.Load(text);
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();

        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
    }

    [Fact]
    public void A_self_threshold_beside_a_grant_to_another_receiver_grants_its_own_part()
    {
        var data = Load(
            "{ when: { stat: calm.value, at_least: 60 }, grants: [ { include: [focus] }, { scope: faction, include: [berserk] } ] }"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();

        Assert.Equal((8_500, 2_000), (Read(sim, data, sage, "ease"), Read(sim, data, sage, "grit")));
    }

    [Fact]
    public void Whiles_testing_one_threshold_share_its_hidden_trait()
    {
        var data = Load(
            "{ when: { stat: calm.value, at_least: 65, margin: 1 }, grants: { include: [focus] } }, { when: [ { stat: calm.value, at_least: 65, margin: 1 }, { has: serene } ], grants: { include: [berserk] } }, { when: { stat: calm.value, at_least: 65 }, grants: { include: [a] } }"
        );
        using var sim = New(data);

        // Two distinct thresholds (the margin is part of one), after the named traits; never listed.
        Assert.Equal(sim.Content.Bits.NamedCount + 2, sim.Content.Bits.TraitCount);
        sim.Step();
        Assert.Equal(["a", "berserk", "focus"], GrantedNames(sim, First(sim, data)));
    }

    [Fact]
    public void A_threshold_is_false_on_a_unit_without_its_stat()
    {
        // The rock is a brute with no moods: the family's threshold is false there, its `not` true.
        var data = TestSims.Load(
            Build(
                    "{ when: { stat: ease.value, at_least: 50 }, grants: { include: [a] } }, { when: { not: { stat: ease.value, at_least: 50 } }, grants: { include: [b] } }"
                )
                .Replace(
                    "units:\n  types:",
                    "units:\n  types:\n    rock: { is: orc, traits: {} }",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1).Spawn(data.Find<UnitEntry>("rock"), 1)
        );

        sim.Step();

        Assert.Equal(["a"], GrantedNames(sim, First(sim, data)));
        Assert.Equal(["b"], GrantedNames(sim, First(sim, data, "rock")));
    }

    [Fact]
    public void A_threshold_whose_stat_no_unit_below_has_is_left_out_with_a_warning()
    {
        // Decisions 220 and 307: the elves' faction reads ease, and its only unit has no moods.
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    Build("{ when: { has: serene }, grants: { include: [a] } }")
                        .Replace(
                            "elf: { is: brute, traits: {} }",
                            "elf: { is: brute, traits: { while: [ { when: { stat: ease.value, at_least: 50 }, grants: { include: [b] } } ] } }",
                            StringComparison.Ordinal
                        )
                        .Replace(
                            "scout: { is: elf, traits: { include: [ calm, grit, ease ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 20 } } }, ease: { stats: { value: { start: 80 } } } } }",
                            "scout: { is: elf, traits: {} }",
                            StringComparison.Ordinal
                        )
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        Assert.Equal(
            [
                "`when { stat: ease.value, at_least: 50 }`: `ease.value` is on no unit below `elf (factions)`: this threshold can never be true (decision 220). This `while` is left out (decision 281).",
            ],
            load.Diagnostics.AsValueEnumerable()
                .Where(static d => d.Severity == Severity.Warning)
                .Select(static d => d.Message)
                .ToArray()
        );
        var data = load.Data!; // !: a warning loads
        Assert.Empty(data.TraitsOf(typeof(FactionEntry), data.Find<FactionEntry>("elf").Index)!.Whiles); // !: elf writes `traits`
        using var sim = New(data); // the sim starts: nothing left can never hold
    }

    // ---- chains, settled within the tick (decision 223) ----

    // `start` grants c1, c1's reader grants c2, ... up to c{steps}, whose reader grants ease +3:
    // `steps` `while`s granting traits, the loader's count, then one granting modifiers only.
    private static string Chain(string start, int steps)
    {
        var whiles = new StringBuilder($"{{ when: {start}, grants: {{ include: [c1] }} }}");
        for (var i = 2; i <= steps; i++)
        {
            whiles.Append(
                CultureInfo.InvariantCulture,
                $", {{ when: {{ has: c{i - 1} }}, grants: {{ include: [c{i}] }} }}"
            );
        }
        whiles.Append(
            CultureInfo.InvariantCulture,
            $", {{ when: {{ has: c{steps} }}, grants: {{ modifiers: [ {{ stat: ease.value, flat: 3 }} ] }} }}"
        );
        return whiles.ToString();
    }

    private static string Links(int steps)
    {
        var traits = new StringBuilder();
        for (var i = 1; i <= steps; i++)
            traits.Append(CultureInfo.InvariantCulture, $"    c{i}: {{}}\n");
        return traits.ToString();
    }

    [Theory]
    [InlineData("{ has: serene }")]
    [InlineData("{ min: serene }")] // a zone range: its zones are where the chain starts
    [InlineData("{ is: factions.orc }")] // no trait read: the chain still counts it
    public void A_chain_of_eight_steps_settles_on_its_first_tick_and_a_ninth_is_refused(string start)
    {
        var data = Load(Chain(start, 8), filler: Links(8));
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step(); // nine passes: the loader's eight steps and the reader granting modifiers

        Assert.Equal(8_300, Read(sim, data, sage, "ease"));
        var refusal = Assert.Throws<InvalidOperationException>(() => Load(Chain(start, 9), filler: Links(9)));
        Assert.Contains("a chain of 9 `while` steps", refusal.Message, StringComparison.Ordinal);
    }

    // ---- cycles through conditions, refused at load (decision 218) ----

    // The loader's refusal of `whiles`, as TestSims.Load reports it.
    private static string Refusal(string whiles) =>
        Assert.Throws<InvalidOperationException>(() => Load(whiles)).Message;

    [Fact]
    public void A_while_negating_its_own_grant_is_refused()
    {
        // It would flicker every tick, and make the service visit every unit every tick.
        Assert.Contains(
            "`focus` grants itself back through `while`s: focus → focus.",
            Refusal("{ when: { not: { has: focus } }, grants: { include: [focus] } }")
        );
    }

    [Fact]
    public void Two_whiles_negating_each_other_are_refused()
    {
        // a → b, not b → a: it would cycle with a period of 4 ticks.
        Assert.Contains(
            "grants itself back through `while`s",
            Refusal(
                "{ when: { has: a }, grants: { include: [b] } }, { when: { not: { has: b } }, grants: { include: [a, focus] } }"
            )
        );
    }

    [Fact]
    public void Two_whiles_granting_each_others_input_are_refused()
    {
        // serene grants a; a grants b; b grants a: once serene went, a and b would keep each other forever.
        Assert.Contains(
            "grants itself back through `while`s",
            Refusal(
                "{ when: { has: serene }, grants: { include: [a] } }, { when: { has: a }, grants: { include: [b] } }, { when: { has: b }, grants: { include: [a] } }"
            )
        );
    }

    // ---- widths and depths ----

    [Fact]
    public void A_wide_has_list_the_loader_accepts_builds_a_sim()
    {
        // `has: [f0, ..., f63]`: compiled two items at a time, a flat list costs no depth.
        var list = string.Join(", ", ValueEnumerable.Range(0, 64).Select(static i => $"f{i}").ToArray());
        var data = Load($"{{ when: {{ has: [{list}] }}, grants: {{ include: [focus] }} }}", filler: Fillers(64));

        var built = Record.Exception(() => New(data).Dispose());

        Assert.Null(built);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)] // the parser refuses YAML nested past 64 levels: about 13 of these
    public void Deep_nested_not_and_single_item_lists_evaluate(int depth)
    {
        // Passing: `not` and single-item `any`/lists nest without widening the stack.
        var condition = "{ has: serene }";
        for (var i = 0; i < depth; i++)
            condition = $"{{ not: {{ any: [ {{ not: [ {condition} ] }} ] }} }}";
        var data = Load($"{{ when: {condition}, grants: {{ include: [focus] }} }}");
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();
        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        Steps(sim, 240);
        Assert.Equal(8_000, Read(sim, data, sage, "ease"));
    }

    [Fact]
    public void Not_of_a_combination_and_of_a_range()
    {
        // Passing: not of all, not of any, not of a range, after a zone change.
        var data = Load(
            "{ when: { not: [ { has: serene }, { is: factions.orc } ] }, grants: { include: [focus] } }, { when: { not: { any: [ { has: raging }, { max: tense } ] } }, grants: { include: [berserk] } }"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();
        Assert.Equal((8_000, 3_000), (Read(sim, data, sage, "ease"), Read(sim, data, sage, "grit")));
        Steps(sim, 240); // tense
        Assert.Equal((8_500, 2_000), (Read(sim, data, sage, "ease"), Read(sim, data, sage, "grit")));
    }

    // ---- word boundaries ----

    // Named traits are berserk, focus, a, b, the stats' calm, grit and ease, the fillers, then
    // calm's zones' three: fillers + 10 in all.
    [Theory]
    [InlineData(53)] // 63 traits: Seen's flag shares the last word with them
    [InlineData(54)] // 64: Seen's flag alone in a second word
    [InlineData(55)] // 65: the traits take two words
    [InlineData(56)]
    [InlineData(118)] // 128
    public void A_chain_through_the_last_bits_settles_and_stops(int fillers)
    {
        var last = $"f{fillers - 1}";
        var data = Load(
            $"{{ when: {{ has: serene }}, grants: {{ include: [{last}] }} }}, {{ when: {{ has: {last} }}, grants: {{ include: [focus] }} }}",
            filler: Fillers(fillers)
        );
        using var sim = New(data);
        var sage = First(sim, data);
        Assert.Equal(fillers + 10, sim.Content.Bits.TraitCount);

        sim.Step(); // the chain settles within the tick (decision 223)
        Assert.True(HasBit(sim, data, sage, last));
        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        Steps(sim, 240); // tick 241: tense, the last filler goes, and focus with it
        Assert.False(HasBit(sim, data, sage, last));
        Assert.Equal(8_000, Read(sim, data, sage, "ease"));
        Assert.Empty(GrantedNames(sim, sage));
    }

    [Theory]
    [InlineData(62)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(129)]
    public void The_last_while_of_many_holds_and_stops(int whiles)
    {
        // whiles - 1 that never hold, then one on serene, its bit the last.
        var text = new StringBuilder();
        for (var i = 0; i < whiles - 1; i++)
            text.Append("{ when: { has: raging }, grants: { include: [berserk] } }, ");
        text.Append("{ when: { min: serene }, grants: { include: [focus] } }");
        var data = Load(text.ToString());
        using var sim = New(data);
        var sage = First(sim, data);
        Assert.Equal(whiles, sim.Content.Bits.WhileCount);

        sim.Step();
        Assert.Equal((8_500, 2_000), (Read(sim, data, sage, "ease"), Read(sim, data, sage, "grit")));
        Assert.Equal(["focus"], GrantedNames(sim, sage));
        Steps(sim, 240);
        Assert.Equal(8_000, Read(sim, data, sage, "ease"));
        Steps(sim, 600); // raging from 641: every other one holds, berserk once (decision 219)
        Assert.True(HasBit(sim, data, sage, "berserk"));
        Assert.Equal(["berserk"], GrantedNames(sim, sage));
        Assert.Equal(3_000, Read(sim, data, sage, "grit")); // +10 once, not once per `while`
    }

    [Fact]
    public void Past_one_word_a_zones_include_and_a_chain_settle_and_others_stay_quiet()
    {
        // 70 fillers: the traits take two words. serene includes f69, which grants f68 to orcs only,
        // which grants focus: the scouts, marked at spawn, are visited again in the chain's next
        // pass and have nothing flipped.
        var data = TestSims.Load(
            Build(
                    "{ when: [ { has: f69 }, { is: factions.orc } ], grants: { include: [f68] } }, { when: { has: f68 }, grants: { include: [focus] } }",
                    filler: Fillers(70)
                )
                .Replace("serene: { from: 60 }", "serene: { from: 60, include: [f69] }", StringComparison.Ordinal)
        );
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 2).Spawn(data.Find<UnitEntry>("scout"), 2)
        );
        var sage = First(sim, data);
        var scout = First(sim, data, "scout");
        Assert.Equal(2, sim.Content.Bits.Own.Words);

        sim.Step();
        Assert.Equal((8_500, 8_000), (Read(sim, data, sage, "ease"), Read(sim, data, scout, "ease")));
        Assert.True(HasBit(sim, data, scout, "f69")); // the zone's include, on every unit in serene
        Steps(sim, 240); // tense: f69 goes, then f68, then focus
        Assert.Equal((8_000, 8_000), (Read(sim, data, sage, "ease"), Read(sim, data, scout, "ease")));
        Assert.False(HasBit(sim, data, sage, "f68"));
    }

    // ---- zone ranges ----

    [Theory]
    [InlineData("{ max: raging }", 0, 0, 1)] // first zone only
    [InlineData("{ min: raging }", 1, 1, 1)] // the whole gauge
    [InlineData("{ min: serene }", 1, 0, 0)] // last zone only
    [InlineData("{ max: serene }", 1, 1, 1)]
    [InlineData("{ min: tense, max: tense }", 0, 1, 0)]
    [InlineData("{ min: raging, max: tense }", 0, 1, 1)]
    public void A_range_holds_in_each_zone_it_covers(string range, int serene, int tense, int raging)
    {
        var data = Load($"{{ when: {range}, grants: {{ include: [focus] }} }}");
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();
        Assert.Equal(serene == 1 ? 8_500 : 8_000, Read(sim, data, sage, "ease"));
        Steps(sim, 240);
        Assert.Equal(tense == 1 ? 8_500 : 8_000, Read(sim, data, sage, "ease"));
        Steps(sim, 600);
        Assert.Equal(raging == 1 ? 8_500 : 8_000, Read(sim, data, sage, "ease"));
    }

    // ---- carriers, templates and grants ----

    [Fact]
    public void A_trait_the_template_includes_stays_had_when_a_grant_of_it_stops()
    {
        // The sage includes a; a `while` grants a too while serene; another reads a.
        var data = Load(
            "{ when: { has: serene }, grants: { include: [a] } }, { when: { has: a }, grants: { include: [focus] } }",
            include: ", a"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        Steps(sim, 245); // granted, then not: the template still has it

        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        Assert.Equal(["focus"], GrantedNames(sim, sage));
    }

    [Fact]
    public void Two_whiles_granting_one_trait_keep_its_bit_while_either_holds()
    {
        var data = Load(
            "{ when: { has: serene }, grants: { include: [a] } }, { when: { not: { has: raging } }, grants: { include: [a] } }, { when: { has: a }, grants: { include: [focus] } }"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        Steps(sim, 245); // serene's stopped, not raging still holds
        Assert.True(HasBit(sim, data, sage, "a"));
        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        Steps(sim, 395); // tick 640: still tense
        Assert.True(HasBit(sim, data, sage, "a"));
        sim.Step(); // tick 641: raging, both stopped, and focus with them
        Assert.False(HasBit(sim, data, sage, "a"));
        Assert.Equal(8_000, Read(sim, data, sage, "ease"));
    }

    [Fact]
    public void A_chain_whose_start_stops_stops_its_end_the_same_tick()
    {
        // serene → a → b → focus: three steps, settled each tick (decision 223).
        var data = Load(
            "{ when: { has: serene }, grants: { include: [a] } }, { when: { has: a }, grants: { include: [b] } }, { when: { has: b }, grants: { include: [focus] } }"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();
        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        Steps(sim, 240); // tick 241: a goes, then b, then focus
        Assert.Equal((false, false), (HasBit(sim, data, sage, "a"), HasBit(sim, data, sage, "b")));
        Assert.Equal(8_000, Read(sim, data, sage, "ease"));
        Assert.Empty(GrantedNames(sim, sage));
    }

    [Fact]
    public void A_while_on_a_trait_included_twice_through_a_granted_trait()
    {
        // A diamond: top includes left and right, both include base, whose `while` gives focus;
        // the brute grants top while serene.
        var data = Load(
            "{ when: { has: serene }, grants: { include: [top] } }",
            filler: "    top: { include: [left, right] }\n    left: { include: [base] }\n    right: { include: [base] }\n    base: { while: [ { when: { not: { has: raging } }, grants: { include: [focus] } } ] }\n"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step(); // top granted, base's `while` holding, the same tick
        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        Steps(sim, 240); // tick 241: top goes, and base's `while` with it
        Assert.Equal(8_000, Read(sim, data, sage, "ease"));
        Assert.Empty(GrantedNames(sim, sage));
    }

    [Theory]
    [InlineData("{ is: units.sage }", true, false)]
    [InlineData("{ is: units.scout }", false, true)]
    [InlineData("{ is: families.brute }", true, true)]
    [InlineData("{ is: [factions.elf, units.sage] }", true, true)]
    [InlineData("{ not: { is: factions.orc } }", false, true)]
    public void Is_names_entries_of_every_section(string when, bool sage, bool scout)
    {
        var data = Load($"{{ when: {when}, grants: {{ include: [focus] }} }}");
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 2).Spawn(data.Find<UnitEntry>("scout"), 2)
        );

        sim.Step();

        Assert.Equal(sage ? 8_500 : 8_000, Read(sim, data, First(sim, data), "ease"));
        Assert.Equal(scout ? 8_500 : 8_000, Read(sim, data, First(sim, data, "scout"), "ease"));
    }

    [Fact]
    public void A_zone_and_a_grant_flipping_together_never_hold_out_of_step()
    {
        // `[a, tense]` is never true in a settled state (a is granted only while serene): with the
        // chain settled within the tick (decision 223), it never holds, not even on tick 241.
        var data = Load(
            "{ when: { has: serene }, grants: { include: [a] } }, { when: [ { has: a }, { has: tense } ], grants: { include: [focus] } }"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        for (var tick = 1; tick <= 250; tick++)
        {
            sim.Step();
            Assert.Equal(8_000, Read(sim, data, sage, "ease"));
        }
    }

    [Fact]
    public void A_granted_diamond_counts_its_shared_base_once()
    {
        // top includes left and right, both include base, whose modifier is ease +5.
        var data = Load(
            "{ when: { has: serene }, grants: { include: [top] } }",
            filler: "    top: { include: [left, right] }\n    left: { include: [base] }\n    right: { include: [base] }\n    base: { modifiers: [ { stat: ease.value, flat: 5 } ] }\n"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();

        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
        Assert.True(HasBit(sim, data, sage, "base"));
    }

    [Fact]
    public void A_while_granting_to_its_faction_and_itself_gives_the_unit_its_own_part_only()
    {
        var data = Load(
            "{ when: { has: serene }, grants: [ { scope: faction, include: [berserk] }, { include: [focus] } ] }"
        );
        using var sim = New(data);
        var sage = First(sim, data);

        sim.Step();

        Assert.Equal((8_500, 2_000), (Read(sim, data, sage, "ease"), Read(sim, data, sage, "grit")));
        Assert.Equal(["focus"], GrantedNames(sim, sage));
        Assert.False(HasBit(sim, data, sage, "berserk"));
    }

    [Fact]
    public void A_trait_had_three_ways_gives_its_modifiers_once()
    {
        // Decision 219: the sage includes focus and two `while`s grant it: one bit, one bonus.
        var data = Load(
            "{ when: { has: serene }, grants: { include: [focus] } }, { when: { not: { has: raging } }, grants: { include: [focus] } }",
            include: ", focus"
        );
        using var sim = New(data);
        var sage = First(sim, data);
        sim.Step();
        Assert.Equal(8_500, Read(sim, data, sage, "ease"));
    }

    // ---- a section's own block (decision 285) ----

    // `Build` with a section's own block written beside its entries.
    private static GameData WithBlock(
        string section,
        string block,
        string whiles = "{ when: { has: raging }, grants: { include: [b] } }"
    ) =>
        TestSims.Load(
            Build(whiles).Replace($"\n{section}:\n", $"\n{section}:\n  traits: {block}\n", StringComparison.Ordinal)
        );

    private static Sim Both(GameData data) =>
        new(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 1).Spawn(data.Find<UnitEntry>("scout"), 1));

    [Fact]
    public void A_while_in_a_sections_block_holds_on_every_unit_of_the_section()
    {
        var data = WithBlock("units", "{ while: [ { when: { has: serene }, grants: { include: [focus] } } ] }");
        using var sim = Both(data);

        sim.Step();

        foreach (var unit in new[] { First(sim, data), First(sim, data, "scout") })
        {
            Assert.Equal(8_500, Read(sim, data, unit, "ease"));
            Assert.Equal([("focus", "when { has: serene }, from all units")], Granted(sim, unit));
        }
    }

    [Fact]
    public void A_while_in_a_sections_block_above_holds_on_every_unit_below_it()
    {
        // The factions' block: the sage is an orc, the scout an elf, both below it. Its threshold
        // reads each unit's own stat (decision 217).
        var data = WithBlock(
            "factions",
            "{ while: [ { when: { stat: ease.value, at_least: 50 }, grants: { include: [focus] } } ] }"
        );
        using var sim = Both(data);

        sim.Step();

        Assert.Equal(8_500, Read(sim, data, First(sim, data), "ease"));
        Assert.Equal(
            [("focus", "when { stat: ease.value, at_least: 50 }, from all factions")],
            Granted(sim, First(sim, data, "scout"))
        );
    }

    [Fact]
    public void A_sections_blocks_include_and_modifiers_reach_every_unit_and_its_conditions()
    {
        // focus through the block: its modifier counts, and `has: focus` holds on both.
        var data = WithBlock(
            "units",
            "{ include: [focus], modifiers: [ { stat: grit.value, flat: 3 } ] }",
            "{ when: { has: focus }, grants: { include: [a] } }"
        );
        using var sim = Both(data);

        sim.Step();

        foreach (var unit in new[] { First(sim, data), First(sim, data, "scout") })
        {
            Assert.Equal(8_500, Read(sim, data, unit, "ease"));
            Assert.Equal(2_300, Read(sim, data, unit, "grit"));
            Assert.Equal(["a"], GrantedNames(sim, unit));
        }
    }

    [Fact]
    public void A_while_in_a_sections_block_that_would_flicker_is_refused()
    {
        var refusal = Assert.Throws<InvalidOperationException>(() =>
            WithBlock(
                "units",
                "{ while: [ { when: { stat: calm.value, at_least: 60 }, grants: { modifiers: [ { stat: calm.value, flat: -1 } ] } } ] }"
            )
        );

        Assert.Contains("it would switch every tick (decision 221)", refusal.Message, StringComparison.Ordinal);
    }

    // ---- spawns, chunks, threads ----

    [Fact]
    public void A_unit_spawned_mid_run_is_evaluated_whole()
    {
        var data = Load(
            "{ when: { not: { has: raging } }, grants: { include: [a] } }, { when: { has: a }, grants: { include: [focus] } }"
        );
        using var sim = New(data);
        Steps(sim, 50);
        var late = sim.World.Spawn(sim.Content.PrefabOf(data.Find<UnitEntry>("sage")));

        sim.Step(); // evaluated whole, its chain settled the same tick
        Assert.True(HasBit(sim, data, late, "a"));
        Assert.Equal(8_500, Read(sim, data, late, "ease"));
        Assert.Equal(["a", "focus"], GrantedNames(sim, late));
    }

    [Fact]
    public void Threads_give_the_same_values_and_bits_as_one()
    {
        var whiles =
            "{ when: { has: serene }, grants: { include: [a] } }, { when: [ { has: a }, { not: { has: berserk } } ], grants: { include: [b, focus] } }, { when: { max: tense }, grants: { include: [berserk] } }";
        var one = Run(1, 1_000_000);
        var four = Run(4, 7);

        Assert.Equal(one, four);

        List<string> Run(int threads, int rows)
        {
            var data = Load(whiles);
            using var sim = new Sim(
                1,
                data,
                SimStart.Empty.Spawn(data.Find<UnitEntry>("sage"), 200).Spawn(data.Find<UnitEntry>("scout"), 150),
                threads,
                rows
            );
            var states = new List<string>();
            for (var t = 0; t < 900; t++)
            {
                sim.Step();
                if (t % 7 != 0 && t is not (240 or 241 or 242))
                    continue;
                var all = All(sim);
                var line = new StringBuilder();
                var bits = sim.Content.Bits;
                var own = new ulong[bits.Own.Words];
                var holds = new ulong[bits.Holds.Words];
                foreach (var unit in all)
                {
                    sim.World.GetWords(unit, bits.Own, own);
                    sim.World.GetWords(unit, bits.Holds, holds);
                    line.Append(Read(sim, data, unit, "ease")).Append(',');
                    line.Append(Read(sim, data, unit, "grit")).Append(',');
                    line.AppendJoin('.', own).Append(',').AppendJoin('.', holds).Append(';');
                }
                states.Add(line.ToString());
            }
            return states;
        }
    }

    [Fact]
    public void A_unit_without_stats_holds_its_whiles()
    {
        // The scout's units have stats; here a faction-carried `while` on a unit with no gauge.
        var data = TestSims.Load(
            Build(
                    "{ when: { is: factions.elf }, grants: { include: [a] } }, { when: { has: a }, grants: { include: [b] } }"
                )
                .Replace(
                    "scout: { is: elf, traits: { include: [ calm, grit, ease ], calm: { stats: { value: { start: 70, decay: { amount: 1, every: 1s } } } }, grit: { stats: { value: { start: 20 } } }, ease: { stats: { value: { start: 80 } } } } }",
                    "scout: { is: elf, traits: {} }",
                    StringComparison.Ordinal
                )
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("scout"), 2));
        var scout = First(sim, data, "scout");

        sim.Step(); // no stat, no mark: its chain's next pass looks at every unit (decision 223)

        Assert.True(HasBit(sim, data, scout, "b"));
        Assert.Equal(["a", "b"], GrantedNames(sim, scout));
    }
}
