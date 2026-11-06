using Loum.Authoring;
using Loum.Tests.Core;

namespace Loum.Tests.Authoring;

/// <summary>
/// A type's shared block (decision 327): <c>shared:</c> beside a section's <c>types:</c>, for every
/// type of the section, or beside an entry's <c>traits:</c>, read for what's below the type. In
/// e1-0b it holds averages (decisions 310 and 312 to 316); anything else there is new or never
/// shared (decision 289). An average's checks: a stat no unit below holds (310), one outside a
/// shared block (328), a zone read at a scope no level averages (329), a stat with no zones (330).
/// </summary>
public sealed class SharedBlockTests
{
    // Every faction averages calm, orc by its units; the family averages nothing of its own.
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          shared:
            average: [ calm.value ]
          types:
            orc: { is: brute, traits: {}, shared: { average: [ { stat: calm.value, by: units } ] } }
            elf: { is: brute, traits: {} }
        units:
          types:
            grunt: { is: orc, traits: { include: [ calm ] } }
            archer: { is: elf, traits: { include: [ calm ] } }
        traits:
          types:
            calm: { stats: { value: { start: 50, max: 100, zones: { low: { from: 0 }, high: { from: 60 } } } } }
            fury: { stats: { value: { start: 0, max: 100, zones: { cold: { from: 0 }, hot: { from: 50 } } } } }
            grit: { stats: { value: { start: 0, max: 100 } } }
        """;

    private static DataLoad Load(string text) =>
        GameData.Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    // Base with `old` replaced, each once.
    private static string With(params (string Old, string New)[] changes)
    {
        var text = Base;
        foreach (var (old, written) in changes)
        {
            Assert.Contains(old, text, StringComparison.Ordinal);
            text = text.Replace(old, written, StringComparison.Ordinal);
        }
        return text;
    }

    private static Diagnostic[] Of(DataLoad load, Severity severity) =>
        load.Diagnostics.AsValueEnumerable().Where(d => d.Severity == severity).ToArray();

    // The average lines a block writes, each as written.
    private static string[] Lines(GameData data, TraitsData? traits) =>
        traits is null
            ? []
            :
            [
                .. traits
                    .LinesOf<AverageData>()
                    .AsValueEnumerable()
                    .Select(line => AverageData.Trait.LineText(in line.Data, line.Written, data)),
            ];

    private static (string Stat, AverageBy By)[] Averages<T>(GameData data, string key)
        where T : struct, ISectionData<T> =>
        [
            .. data.AveragesOf(typeof(T), data.Find<T>(key).Index)
                .AsValueEnumerable()
                .Select(a => ($"{StatTrait(data, a.Stat)}.value", a.By)),
        ];

    // The named trait of the stat at `index`: the tests' stats are each `<trait>.value`.
    private static string StatTrait(GameData data, int index)
    {
        foreach (var trait in new[] { "calm", "fury", "grit" })
        {
            if (data.Stat(new StatKey(trait, "value")).Index == index)
                return trait;
        }
        throw new InvalidOperationException($"No stat of the tests at {index}.");
    }

    [Fact]
    public void A_sections_and_an_entrys_shared_blocks_are_read_beside_their_traits()
    {
        var data = TestSims.Load(Base); // no warning

        Assert.Equal(["calm.value"], Lines(data, data.SharedBlockOf(typeof(FactionEntry))));
        Assert.Equal(
            ["{ stat: calm.value, by: units }"],
            Lines(data, data.SharedOf(typeof(FactionEntry), data.Find<FactionEntry>("orc").Index))
        );
        Assert.Null(data.SharedOf(typeof(FactionEntry), data.Find<FactionEntry>("elf").Index));
        Assert.Null(data.SharedBlockOf(typeof(FamilyEntry)));
    }

    [Fact]
    public void Each_template_averages_its_own_levels_lines_its_way_and_those_above_by_templates()
    {
        // Decisions 314 and 315: orc's own line wins over its section's, by units; elf takes the
        // section's, by templates; the unit types below them take theirs by templates.
        var data = TestSims.Load(Base);

        Assert.Equal([("calm.value", AverageBy.Units)], Averages<FactionEntry>(data, "orc"));
        Assert.Equal([("calm.value", AverageBy.Templates)], Averages<FactionEntry>(data, "elf"));
        Assert.Equal([("calm.value", AverageBy.Templates)], Averages<UnitEntry>(data, "grunt"));
        Assert.Equal([("calm.value", AverageBy.Templates)], Averages<UnitEntry>(data, "archer"));
        Assert.Empty(Averages<FamilyEntry>(data, "brute")); // nothing above it writes one
    }

    [Fact]
    public void A_family_line_reaches_every_template_below_it()
    {
        var data = TestSims.Load(
            With(
                ("    brute: { traits: {} }", "    brute: { traits: {}, shared: { average: [ fury.value ] } }"),
                (
                    "    grunt: { is: orc, traits: { include: [ calm ] } }",
                    "    grunt: { is: orc, traits: { include: [ calm, fury ] } }"
                )
            )
        );

        Assert.Equal([("fury.value", AverageBy.Templates)], Averages<FamilyEntry>(data, "brute"));
        Assert.Contains(("fury.value", AverageBy.Templates), Averages<FactionEntry>(data, "elf"));
        Assert.Contains(("fury.value", AverageBy.Templates), Averages<UnitEntry>(data, "grunt"));
    }

    [Fact]
    public void A_section_whose_entries_declare_no_shared_refuses_a_shared_block()
    {
        var load = Load(Base + "\ntemplates:\n  shared: { average: [ calm.value ] }\n  types:\n    t: {}\n");

        var error = Assert.Single(Of(load, Severity.Error));
        Assert.Contains("declares no `Shared` field (decision 327)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_whose_section_declares_no_shared_refuses_a_shared_block()
    {
        var load = Load(Base + "\ntemplates:\n  types:\n    t: { traits: {}, shared: {} }\n");

        Assert.Equal(
            "`templates.t.shared`: its section's entries have no shared side, their struct declares no `Shared` field (decision 327).",
            Assert.Single(Of(load, Severity.Error)).Message
        );
    }

    [Theory]
    [InlineData("shared: [ calm.value ]")]
    [InlineData("shared: calm")]
    public void A_shared_block_is_a_map_of_traits(string written)
    {
        var load = Load(With(("  shared:\n    average: [ calm.value ]", "  " + written)));

        Assert.Contains(
            Of(load, Severity.Error),
            static d => d.Message.StartsWith("`shared` is a map of traits", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void An_empty_shared_block_is_nothing()
    {
        var load = Load(With(("  shared:\n    average: [ calm.value ]", "  shared:")));

        Assert.Empty(Of(load, Severity.Error));
        Assert.Empty(Of(load, Severity.Warning));
    }

    [Theory]
    // Decisions 272 and 287: a type's shared traits and `while`s come with e1-0c; its hooks with e1-1.
    [InlineData("include: [ calm ]", "include in shared (e1-0c, decisions 272 and 287)")]
    [InlineData("while: []", "while in shared (e1-0c, decisions 272 and 287)")]
    [InlineData("on_spawn: {}", "on_spawn in shared (hooks, e1-1, decision 271)")]
    // Decision 288: a trait a type may hold as one, held by its companion from e1-0d.
    [InlineData("moods: {}", "moods in shared (a type's own traits, e1-0d, decision 288)")]
    // Decision 289: a trait that doesn't say yet whether a type can hold it; one nobody declares.
    [InlineData("mobile: { speed: 2 }", "mobile in shared")]
    [InlineData("flying: {}", "flying in shared")]
    public void In_a_shared_block_what_isnt_an_average_yet_is_new(string written, string subject)
    {
        var load = Load(
            With(
                (
                    "orc: { is: brute, traits: {}, shared: { ",
                    "orc: { is: brute, traits: {}, shared: { " + written + ", "
                )
            )
        );

        Assert.Empty(Of(load, Severity.Error));
        Assert.Empty(Of(load, Severity.Warning));
        Assert.Contains(load.Diagnostics, d => d.Severity == Severity.New && d.Subject == subject);
    }

    [Fact]
    public void A_trait_never_shared_is_left_out_with_a_warning()
    {
        var load = Load(
            With(("orc: { is: brute, traits: {}, shared: { ", "orc: { is: brute, traits: {}, shared: { needs: {}, "))
        );

        var warning = Assert.Single(Of(load, Severity.Warning));
        Assert.Equal(
            "`needs` acts on each unit, never on a type as one (decision 289): write it in `traits`. It's left out (decision 281).",
            warning.Message
        );
        Assert.Empty(Of(load, Severity.Error));
        Assert.Null(
            load.Data!.SharedOf(typeof(FactionEntry), load.Data.Find<FactionEntry>("orc").Index)!.Find<NeedData>()
        ); // !: no error; orc's shared block holds its average
    }

    [Theory]
    [InlineData("by: unit", "`by` is `templates` or `units`: did you mean `units`?")]
    [InlineData("by: \"units\"", "`by` is `templates` or `units`.")]
    [InlineData("by: 2", "`by` is `templates` or `units`.")]
    public void An_averages_by_is_templates_or_units(string written, string message)
    {
        var load = Load(With(("{ stat: calm.value, by: units }", "{ stat: calm.value, " + written + " }")));

        Assert.Equal(message, Assert.Single(Of(load, Severity.Error)).Message);
    }

    [Fact]
    public void An_average_of_a_stat_no_unit_below_holds_is_left_out_with_a_warning()
    {
        // Decision 310: no faction's unit holds fury, so there's nothing to average.
        var load = Load(With(("    average: [ calm.value ]", "    average: [ calm.value, fury.value ]")));

        var warning = Assert.Single(Of(load, Severity.Warning));
        Assert.Equal(
            "`average: fury.value`: `fury.value` is on no unit below `all factions`: there's nothing to average (decision 310). This average is left out (decision 281).",
            warning.Message
        );
        Assert.Equal([("calm.value", AverageBy.Templates)], Averages<FactionEntry>(load.Data!, "elf")); // !: no error
    }

    [Fact]
    public void An_average_of_a_stat_a_unit_below_gains_in_play_is_kept()
    {
        // Decision 310: a `while` granting fury below the factions gives a unit something to average.
        var load = Load(
            With(
                ("    average: [ calm.value ]", "    average: [ calm.value, fury.value ]"),
                (
                    "    grunt: { is: orc, traits: { include: [ calm ] } }",
                    "    grunt: { is: orc, traits: { include: [ calm ], while: [ { when: { has: low }, grants: { include: [ fury ] } } ] } }"
                )
            )
        );

        Assert.Empty(Of(load, Severity.Warning));
        Assert.Contains(("fury.value", AverageBy.Templates), Averages<FactionEntry>(load.Data!, "elf")); // !: no error
    }

    [Theory]
    // Decision 328: a unit has nothing below it to average, in its own block, its section's, or a
    // grant to itself; a template's `traits:` is what its units hold.
    [InlineData(
        "    grunt: { is: orc, traits: { include: [ calm ] } }",
        "    grunt: { is: orc, traits: { include: [ calm ], average: [ calm.value ] } }"
    )]
    [InlineData("units:\n  types:", "units:\n  traits: { average: [ calm.value ] }\n  types:")]
    [InlineData("    elf: { is: brute, traits: {} }", "    elf: { is: brute, traits: { average: [ calm.value ] } }")]
    [InlineData(
        "    grunt: { is: orc, traits: { include: [ calm ] } }",
        "    grunt: { is: orc, traits: { include: [ calm ], while: [ { when: { has: low }, grants: { average: [ calm.value ] } } ] } }"
    )]
    public void An_average_outside_a_shared_block_is_left_out_with_a_warning(string old, string written)
    {
        var load = Load(With((old, written)));

        var warning = Assert.Single(Of(load, Severity.Warning));
        Assert.Equal(
            "`average: calm.value`: only units hold this block, and a unit has nothing below it to average (decision 328): write it in a type's `shared`. This average is left out (decision 281).",
            warning.Message
        );
    }

    [Fact]
    public void An_average_of_a_stat_with_no_zones_is_new()
    {
        // Decision 330: nothing reads an average of a stat with no zones yet.
        var load = Load(
            With(
                ("    average: [ calm.value ]", "    average: [ calm.value, grit.value ]"),
                (
                    "    archer: { is: elf, traits: { include: [ calm ] } }",
                    "    archer: { is: elf, traits: { include: [ calm, grit ] } }"
                )
            )
        );

        Assert.Empty(Of(load, Severity.Warning));
        var item = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.New);
        Assert.Equal("average of a stat with no zones (decision 330)", item.Subject);
        Assert.Equal([("calm.value", AverageBy.Templates)], Averages<FactionEntry>(load.Data!, "elf")); // !: no error
    }

    [Theory]
    // Decision 329: `high` is calm's; fury's `hot` has no average at any faction.
    [InlineData("{ has: hot, scope: faction }", "hot", "fury.value")]
    [InlineData("{ has: high, scope: family }", "high", "calm.value")]
    [InlineData("{ has: hot, scope: type }", "hot", "fury.value")]
    [InlineData("{ has: high, scope: families.brute }", "high", "calm.value")]
    [InlineData("{ any: [ { has: low }, { has: hot, scope: faction } ] }", "hot", "fury.value")]
    public void A_zone_read_at_a_scope_no_level_averages_leaves_its_while_out_with_a_warning(
        string condition,
        string zone,
        string stat
    )
    {
        var load = Load(
            With(
                (
                    "    grunt: { is: orc, traits: { include: [ calm ] } }",
                    "    grunt: { is: orc, traits: { include: [ calm, fury ], while: [ { when: "
                        + condition
                        + ", grants: { include: [ grit ] } } ] } }"
                )
            )
        );

        var warning = Assert.Single(Of(load, Severity.Warning));
        Assert.Contains(
            $"`{zone}` is a zone of `{stat}`, which no level averages for the `",
            warning.Message,
            StringComparison.Ordinal
        );
        Assert.EndsWith(
            "(decision 329): this condition can never be true. This `while` is left out (decision 281).",
            warning.Message,
            StringComparison.Ordinal
        );
        Assert.Empty(load.Data!.TraitsOf(typeof(UnitEntry), load.Data.Find<UnitEntry>("grunt").Index)!.Whiles); // !: no error; grunt writes traits
    }

    [Theory]
    // A zone read where a level averages it: the faction's, the faction named, the unit's own.
    [InlineData("{ has: high, scope: faction }")]
    [InlineData("{ has: high, scope: factions.elf }")]
    [InlineData("{ has: high, scope: type }")]
    [InlineData("{ has: hot }")]
    public void A_zone_read_where_a_level_averages_it_keeps_its_while(string condition)
    {
        var load = Load(
            With(
                (
                    "    grunt: { is: orc, traits: { include: [ calm ] } }",
                    "    grunt: { is: orc, traits: { include: [ calm, fury ], while: [ { when: "
                        + condition
                        + ", grants: { include: [ grit ] } } ] } }"
                )
            )
        );

        Assert.Empty(Of(load, Severity.Warning));
        Assert.Single(load.Data!.TraitsOf(typeof(UnitEntry), load.Data.Find<UnitEntry>("grunt").Index)!.Whiles); // !: no error
    }
}
