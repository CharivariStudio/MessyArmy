using Loum.Authoring;
using Loum.Tests.Core;

namespace Loum.Tests.Authoring;

/// <summary>
/// A type's shared block (decision 327): <c>shared:</c> beside a section's <c>types:</c>, for every
/// type of the section, or beside an entry's <c>traits:</c>, read for what's below the type. It
/// holds averages (decisions 310 and 312 to 316), includes, <c>while</c>s and modifiers (331 to
/// 333), a type's own stats and the game's traits a type holds as one (288, 289 and 334); anything
/// else there is new or never shared (289). An average's checks: a stat no unit below holds (310),
/// one outside a shared block (328), a zone read at a scope no level averages (329), a stat with no
/// zones (330); a threshold's, a type with no value of its stat (336).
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
            steady: {}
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
    public void An_average_in_a_trait_only_a_while_left_out_gave_a_type_is_left_out_and_the_bake_builds_the_same_data()
    {
        // Decision 336: orc has no value of grit, so its `while` is left out and nothing gives it
        // `rally`: its average is on no type, as the builder finds, given the data without the `while`.
        var load = Load(
            With(
                (
                    "shared: { average: [ { stat: calm.value, by: units } ] }",
                    "shared: { average: [ { stat: calm.value, by: units } ], while: [ { when: { stat: grit.value, below: 20 }, grants: { include: [ rally ] } } ] }"
                ),
                ("steady: {}", "steady: {}\n    rally: { average: [ fury.value ] }"),
                (
                    "grunt: { is: orc, traits: { include: [ calm ] } }",
                    "grunt: { is: orc, traits: { include: [ calm, fury ] } }"
                )
            )
        );

        Assert.Equal(2, Of(load, Severity.Warning).Length); // the `while`, then the average
        Assert.Contains(
            Of(load, Severity.Warning),
            static d => d.Message.Contains("average: fury.value", StringComparison.Ordinal)
        );
        Assert.NotNull(load.Data);
        Assert.Equal(load.Data.Dump(), BakeTests.Baked(load.Data).Dump());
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

    [Fact]
    public void A_shared_blocks_includes_whiles_and_modifiers_are_read()
    {
        // Decisions 272, 287 and 332: the type's, every unit below pointing to them.
        var data = TestSims.Load(
            With(
                (
                    "orc: { is: brute, traits: {}, shared: { ",
                    "orc: { is: brute, traits: {}, shared: { include: [ steady ], modifiers: [ { stat: calm.value, flat: 1 } ], while: [ { when: { has: high }, grants: { include: [ steady ] } } ], "
                )
            )
        );
        var shared = data.SharedOf(typeof(FactionEntry), data.Find<FactionEntry>("orc").Index)!; // !: written

        Assert.Equal(
            [data.Find<TraitEntry>("steady").Index],
            shared.Includes.AsValueEnumerable().Select(static i => i.Trait).ToArray()
        );
        Assert.Single(shared.Whiles);
        Assert.Equal(["{ stat: calm.value, flat: 1 }"], ModifierLines.Texts(data, shared));
        Assert.Contains(
            data.Find<TraitEntry>("steady").Index,
            data.TypeSharedOf(typeof(FactionEntry), data.Find<FactionEntry>("orc").Index)!.Static
        );
    }

    [Theory]
    // Decision 342: a hook names a declared event or a zone's; `spawn` is no event yet.
    [InlineData("on_spawn: {}", "on_spawn")]
    // Decision 289: a trait that doesn't say yet whether a type can hold it; one nobody declares.
    [InlineData("mobile: { speed: 2 }", "mobile in shared")]
    [InlineData("flying: {}", "flying in shared")]
    public void In_a_shared_block_what_a_type_cant_hold_yet_is_new(string written, string subject)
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
        Assert.Empty(load.Data!.SharedOf(typeof(FactionEntry), load.Data.Find<FactionEntry>("orc").Index)!.Includes); // !: no error, written; what's new is left out
    }

    [Theory]
    // Decisions 288, 289 and 334: a trait declaring stats is the type's own stat; a game's trait a
    // type may hold as one is baked on its companion, its stats the type's own.
    [InlineData("include: [ calm ]")]
    [InlineData("moods: { joy: { start: 40 } }")]
    [InlineData("include: [ joyful ]")] // a named trait holding one
    public void In_a_shared_block_a_types_own_stats_and_traits_are_read(string written)
    {
        var load = Load(
            With(
                (
                    "orc: { is: brute, traits: {}, shared: { ",
                    "orc: { is: brute, traits: {}, shared: { " + written + ", "
                ),
                Trait("joyful: { moods: { joy: { start: 40 } } }")
            )
        );

        Assert.Empty(load.Diagnostics);
        var orc = load.Data!.SharedOf(typeof(FactionEntry), load.Data.Find<FactionEntry>("orc").Index)!; // !: no error; written
        Assert.Equal(written.StartsWith("moods", StringComparison.Ordinal), orc.Find<MoodData>() is not null);
        Assert.Equal(written.StartsWith("include", StringComparison.Ordinal), orc.Includes.Count == 1);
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

    // A trait in Base's `traits:`, after `steady`.
    private static (string Old, string New) Trait(string written) =>
        ("    steady: {}", "    steady: {}\n    " + written);

    // orc's shared block, with more written first.
    private static (string Old, string New) OrcShared(string written) =>
        ("orc: { is: brute, traits: {}, shared: { ", "orc: { is: brute, traits: {}, shared: { " + written + ", ");

    [Theory]
    // Decision 289: a game's trait in a trait a type holds: one acting on each unit, a warning; one
    // not saying yet, new; reached through what it includes. Each include left out.
    [InlineData(
        "hungry",
        Severity.Warning,
        "`hungry` holds `needs`, which acts on each unit, never on a type as one (decision 289)"
    )]
    [InlineData(
        "swift",
        Severity.New,
        "`swift` holds `mobile`, which isn't implemented yet on a type holding it through `shared` (decision 289)"
    )]
    [InlineData("outer", Severity.Warning, "`outer` (through `hungry`) holds `needs`")]
    public void A_game_trait_in_a_trait_held_through_shared_follows_its_sharing(
        string included,
        Severity severity,
        string message
    )
    {
        var load = Load(
            With(
                OrcShared($"include: [ {included} ]"),
                Trait(
                    "hungry: { needs: { hunger: { start: 50 } } }\n    swift: { mobile: { speed: 2 } }\n    outer: { include: [ hungry ] }"
                )
            )
        );

        Assert.Contains(
            load.Diagnostics,
            d => d.Severity == severity && d.Message.Contains(message, StringComparison.Ordinal)
        );
        Assert.Empty(Of(load, Severity.Error));
        Assert.Empty(load.Data!.SharedOf(typeof(FactionEntry), load.Data.Find<FactionEntry>("orc").Index)!.Includes); // !: no error; written
    }

    [Theory]
    // Decision 331: unscoped, a type reads its own average's zone, and brute averages nothing.
    [InlineData("{ has: high }", "which no level averages for `brute (families)` (decision 329)")]
    // Decision 241: a family has no faction above it.
    [InlineData("{ has: high, scope: faction }", "`brute (families)` has no `faction` (decision 241)")]
    public void A_shared_while_its_type_can_never_hold_is_left_out_with_a_warning(string condition, string message)
    {
        var load = Load(
            With(
                (
                    "    brute: { traits: {} }",
                    "    brute: { traits: {}, shared: { while: [ { when: "
                        + condition
                        + ", grants: { include: [ steady ] } } ] } }"
                )
            )
        );

        Assert.Contains(message, Assert.Single(Of(load, Severity.Warning)).Message, StringComparison.Ordinal);
        Assert.Empty(load.Data!.SharedOf(typeof(FamilyEntry), load.Data.Find<FamilyEntry>("brute").Index)!.Whiles); // !: no error; written
    }

    [Fact]
    public void A_while_of_a_trait_a_type_holds_is_judged_on_the_type()
    {
        // Decision 331: `edgy`'s `while` runs on orc, which averages no fury: `hot` can never hold there.
        var load = Load(
            With(
                OrcShared("include: [ edgy ]"),
                Trait("edgy: { while: [ { when: { has: hot }, grants: { include: [ steady ] } } ] }")
            )
        );

        Assert.Contains(
            "`hot` is a zone of `fury.value`, which no level averages for `orc (factions)` (decision 329)",
            Assert.Single(Of(load, Severity.Warning)).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_shared_while_its_type_can_hold_is_kept()
    {
        var data = TestSims.Load(
            With(OrcShared("while: [ { when: { has: high }, grants: { include: [ steady ] } } ]"))
        );

        Assert.Single(data.SharedOf(typeof(FactionEntry), data.Find<FactionEntry>("orc").Index)!.Whiles); // !: written
        Assert.Contains(
            data.Find<TraitEntry>("steady").Index,
            data.TypeSharedOf(typeof(FactionEntry), data.Find<FactionEntry>("orc").Index)!.Gainable
        ); // !: holds one
    }

    [Fact]
    public void A_shared_modifier_on_a_stat_no_unit_below_holds_is_left_out_with_a_warning()
    {
        // Decision 332: it acts where its stat lives, the units below for now; no orc holds fury.
        var load = Load(With(OrcShared("modifiers: [ { stat: fury.value, flat: 1 } ]")));

        Assert.Contains(
            "`fury.value` is on no unit below `orc (factions)`: it can never apply (decision 307)",
            Assert.Single(Of(load, Severity.Warning)).Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_shared_modifier_on_its_types_own_stat_binds()
    {
        // Decision 332: grit, included in `shared`, is orc's own stat, which no unit holds: the
        // modifier acts there.
        var load = Load(With(OrcShared("include: [ grit ], modifiers: [ { stat: grit.value, flat: 1 } ]")));

        Assert.Empty(load.Diagnostics);
    }

    [Fact]
    public void An_average_in_a_trait_a_type_holds_averages_for_the_type()
    {
        // Decision 331: held by orc, not by units only (no decision 328 warning).
        var data = TestSims.Load(
            With(
                OrcShared("include: [ watchful ]"),
                Trait("watchful: { average: [ fury.value ] }"),
                (
                    "    grunt: { is: orc, traits: { include: [ calm ] } }",
                    "    grunt: { is: orc, traits: { include: [ calm, fury ] } }"
                )
            )
        );

        Assert.Contains(("fury.value", AverageBy.Templates), Averages<FactionEntry>(data, "orc"));
        Assert.Contains(("fury.value", AverageBy.Templates), Averages<UnitEntry>(data, "grunt"));
        Assert.DoesNotContain(("fury.value", AverageBy.Templates), Averages<FactionEntry>(data, "elf"));
    }

    [Theory]
    // Decision 336: a threshold on a type reads its value, its average of calm (with zones) or its
    // own grit; in a shared block, or in a trait a type holds.
    [InlineData("while: [ { when: { stat: calm.value, at_least: 50 }, grants: { include: [ steady ] } } ]", "")]
    [InlineData(
        "include: [ edgy ]",
        "edgy: { while: [ { when: { stat: calm.value, at_least: 50 }, grants: { include: [ steady ] } } ] }"
    )]
    [InlineData(
        "include: [ grit ], while: [ { when: { stat: grit.value, below: 20 }, grants: { include: [ steady ] } } ]",
        ""
    )]
    public void A_threshold_on_a_type_reads_its_value(string shared, string trait)
    {
        var load = Load(With(trait.Length == 0 ? [OrcShared(shared)] : [OrcShared(shared), Trait(trait)]));

        Assert.Empty(load.Diagnostics);
        var orc = load.Data!.SharedOf(typeof(FactionEntry), load.Data.Find<FactionEntry>("orc").Index)!; // !: no error; written
        Assert.Equal(trait.Length == 0 ? 1 : 0, orc.Whiles.Count);
    }

    [Theory]
    // Decisions 330 and 336: grit has no zones, so no average of it, and orc doesn't own it; fury
    // isn't averaged at all, at elf.
    [InlineData("orc", "{ stat: grit.value, below: 20 }", "`grit.value`")]
    [InlineData("elf", "{ stat: fury.value, at_least: 50 }", "`fury.value`")]
    public void A_threshold_on_a_type_with_no_value_of_its_stat_is_left_out_with_a_warning(
        string type,
        string when,
        string stat
    )
    {
        var item = $"while: [ {{ when: {when}, grants: {{ include: [ steady ] }} }} ]";
        var load = Load(
            With(
                type == "orc"
                    ? OrcShared(item)
                    : ("elf: { is: brute, traits: {} }", $"elf: {{ is: brute, traits: {{}}, shared: {{ {item} }} }}")
            )
        );

        var warning = Assert.Single(Of(load, Severity.Warning));
        Assert.Contains(stat, warning.Message, StringComparison.Ordinal);
        Assert.Contains(
            "its own or an average of a stat with zones (decisions 330 and 336)",
            warning.Message,
            StringComparison.Ordinal
        );
        Assert.Empty(
            load.Data!.SharedOf(typeof(FactionEntry), load.Data.Find<FactionEntry>(type).Index)!.Whiles // !: no error; written
        );
    }
}
