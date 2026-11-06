using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>
/// What the loader asks of linked stats (decisions 280, 281 and 305): a <c>while</c> grants its
/// subject a trait declaring stats, never one holding a trait declared in C# or tuning another trait's stat; a
/// threshold on a linked stat reads it only where its trait is proven held, else its
/// <c>while</c> is left out with a warning.
/// </summary>
public sealed class LinkedStatsDataTests
{
    // brute grants berserk while tense; WHEN is a second `while` of brute's, BERSERK more of
    // berserk's own traits, TRAITS more named traits.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute:
              traits:
                while:
                  - { when: { has: tense }, grants: { include: [ berserk ] } }
                  WHEN
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          types:
            sage: { is: orc, traits: { include: [ calm ] } }
            rager: { is: orc, traits: { include: [ calm, berserk ] RAGER } }
        traits:
          types:
            calm: { stats: { value: { start: 50, max: 100, zones: { low: { from: 0 }, tense: { from: 40 } } } } }
            fury: {}
            berserk: { stats: { rage: { start: 100, max: 100 } } BERSERK }
            TRAITS
        """;

    private static DataLoad Load(string when = "", string berserk = "", string traits = "", string rager = "") =>
        GameData.Load(
            [
                (
                    "data.yaml",
                    Text.Replace("WHEN", when, StringComparison.Ordinal)
                        .Replace("BERSERK", berserk, StringComparison.Ordinal)
                        .Replace("TRAITS", traits, StringComparison.Ordinal)
                        .Replace("RAGER", rager, StringComparison.Ordinal)
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

    private static string[] Messages(DataLoad load, Severity severity) =>
        [.. load.Diagnostics.AsValueEnumerable().Where(d => d.Severity == severity).Select(static d => d.Message)];

    private static GameData Loaded(DataLoad load)
    {
        Assert.Empty(Messages(load, Severity.Error));
        Assert.NotNull(load.Data);
        return load.Data;
    }

    // How many `while`s brute writes, as loaded.
    private static int BruteWhiles(GameData data) =>
        data.TraitsOf(typeof(FamilyEntry), data.Find<FamilyEntry>("brute").Index)!.Whiles.Count; // !: brute writes `traits`

    private const string Unguarded =
        "`berserk.rage` is read where `berserk`, which a `while` grants, isn't proven held (decision 280): read it under `has: berserk` in the same condition, in `berserk`'s own block, or where the level includes it. This `while` is left out (decision 281).";

    [Fact]
    public void A_while_grants_a_trait_declaring_stats_to_its_subject()
    {
        var data = Loaded(Load());

        Assert.Empty(Messages(Load(), Severity.Warning));
        Assert.Equal([data.Find<TraitEntry>("berserk").Index], data.LinkedTraits());
        Assert.Equal(1, BruteWhiles(data));
    }

    [Fact]
    public void A_trait_a_while_grants_holds_no_trait_with_code_still() =>
        Assert.Contains(
            "`berserk` holds `mobile`, which can't be gained in play yet (decision 154): a `while` grants traits holding line traits (`modifiers`), and stats to its subject (decision 305), for now.",
            Messages(Load(berserk: ", mobile: { speed: 3 }"), Severity.Error)
        );

    [Fact]
    public void A_trait_declaring_stats_is_granted_to_its_subject_only() =>
        Assert.Contains(
            "`berserk` holds `stats`, which can't be gained in play yet (decision 154): a `while` grants traits holding line traits (`modifiers`), and stats to its subject (decision 305), for now.",
            Messages(
                Load(when: "- { when: { has: low }, grants: { scope: faction, include: [ berserk ] } }"),
                Severity.Error
            )
        );

    [Fact]
    public void A_trait_a_while_grants_tunes_no_other_traits_stat() =>
        Assert.Contains(
            "`berserk` tunes `calm.value`, which a grant can't carry: tune it where its trait is included (decision 283).",
            Messages(Load(berserk: ", include: [ calm ], calm: { stats: { value: { start: 10 } } }"), Severity.Error)
        );

    [Fact]
    public void A_threshold_on_a_linked_stat_nothing_proves_held_leaves_its_while_out_with_a_warning()
    {
        var load = Load(when: "- { when: { stat: berserk.rage, below: 20 }, grants: { include: [ fury ] } }");

        Assert.Equal([Unguarded], Messages(load, Severity.Warning));
        Assert.Equal(1, BruteWhiles(Loaded(load))); // the guarded one only
    }

    [Theory]
    [InlineData("- { when: [ { has: berserk }, { stat: berserk.rage, below: 20 } ], grants: { include: [ fury ] } }")] // under `has:` in its `all`
    [InlineData(
        "- { when: [ { has: tense }, [ { has: berserk }, { not: { stat: berserk.rage, below: 20 } } ] ], grants: { include: [ fury ] } }"
    )] // an `all` in an `all`
    [InlineData("- { when: [ { has: frenzied }, { stat: berserk.rage, below: 20 } ], grants: { include: [ fury ] } }")] // a trait including it
    public void A_threshold_under_has_its_trait_reads_a_linked_stat(string when)
    {
        var load = Load(when: when, traits: "frenzied: { include: [ berserk ] }");

        Assert.Empty(Messages(load, Severity.Warning));
        Assert.Equal(2, BruteWhiles(Loaded(load)));
    }

    [Theory]
    [InlineData(
        "- { when: { any: [ { has: berserk }, { stat: berserk.rage, below: 20 } ] }, grants: { include: [ fury ] } }"
    )] // `any` proves nothing
    [InlineData(
        "- { when: [ { not: { has: berserk } }, { stat: berserk.rage, below: 20 } ], grants: { include: [ fury ] } }"
    )]
    [InlineData(
        "- { when: [ { has: berserk, scope: faction }, { stat: berserk.rage, below: 20 } ], grants: { include: [ fury ] } }"
    )] // another's
    public void A_has_that_doesnt_hold_for_the_whole_condition_proves_nothing(string when) =>
        Assert.Equal([Unguarded], Messages(Load(when: when), Severity.Warning));

    [Fact]
    public void A_threshold_in_the_traits_own_block_reads_its_linked_stat()
    {
        var load = Load(
            berserk: ", while: [ { when: { stat: berserk.rage, below: 20 }, grants: { include: [ fury ] } } ]"
        );

        Assert.Empty(Messages(load, Severity.Warning));
        var data = Loaded(load);
        Assert.Single(data.TraitsOf(typeof(TraitEntry), data.Find<TraitEntry>("berserk").Index)!.Whiles); // !: berserk writes traits
    }

    [Fact]
    public void A_threshold_where_the_level_includes_the_trait_from_its_data_reads_its_stat() =>
        Assert.Empty(
            Messages(
                Load(rager: ", while: [ { when: { stat: berserk.rage, below: 20 }, grants: { include: [ fury ] } } ]"),
                Severity.Warning
            )
        );

    [Fact]
    public void A_threshold_in_a_block_of_a_trait_including_the_one_granted_reads_its_stat() =>
        Assert.Empty(
            Messages(
                Load(
                    traits: "frenzied: { include: [ berserk ], while: [ { when: { stat: berserk.rage, below: 20 }, grants: { include: [ fury ] } } ] }"
                ),
                Severity.Warning
            )
        );

    [Fact]
    public void A_tune_of_a_stat_a_trait_doesnt_declare_lists_what_it_declares_not_what_it_tunes()
    {
        // calm tunes berserk's rage in its own block: listed as calm's tune, never as its stat.
        const string Calm =
            "    calm: { stats: { value: { start: 50, max: 100, zones: { low: { from: 0 }, tense: { from: 40 } } } } }";
        var text = Text.Replace("WHEN", "", StringComparison.Ordinal)
            .Replace("BERSERK", "", StringComparison.Ordinal)
            .Replace("RAGER", "", StringComparison.Ordinal)
            .Replace(
                "TRAITS",
                "soothed: { include: [ calm ], calm: { stats: { mood: { start: 1 } } } }",
                StringComparison.Ordinal
            )
            .Replace(
                Calm,
                Calm[..^2] + ", include: [ berserk ], berserk: { stats: { rage: { start: 50 } } } }",
                StringComparison.Ordinal
            );
        Assert.Contains(Calm, Text, StringComparison.Ordinal);

        var load = GameData.Load(
            [("data.yaml", text)],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        Assert.Equal(
            [
                "`calm.mood` has no stat to tune: `traits.calm` declares `calm.value`, under `stats:` (decision 304). This tune is left out (decision 281).",
            ],
            Messages(load, Severity.Warning)
        );
    }

    [Fact]
    public void A_stat_held_as_long_as_the_unit_needs_no_guard() =>
        Assert.Empty(
            Messages(
                Load(when: "- { when: { stat: calm.value, below: 20 }, grants: { include: [ fury ] } }"),
                Severity.Warning
            )
        );
}
