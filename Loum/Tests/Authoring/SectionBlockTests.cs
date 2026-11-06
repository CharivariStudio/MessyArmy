using Loum.Authoring;
using Loum.Tests.Core;

namespace Loum.Tests.Authoring;

/// <summary>
/// A section's own block of traits (decision 285): beside its entries under <c>types:</c>, held by
/// every entry of the section just above the entry in its chain. What the entry writes wins, the
/// block wins over the entry's <c>is</c> chain, a keyed trait's keys come each from the nearest
/// level, modifiers add up; the block's traits are checked where the section's entries are; and
/// it shows in the trait tree and the dump.
/// </summary>
public sealed class SectionBlockTests
{
    // The family gives speed 2; every unit gets speed 4 and two stats from the block, calm and grit
    // (decision 297), tuned there; the grunt writes its own speed and tunes calm; the shaman writes none.
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { mobile: { speed: 2 } } }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          traits:
            mobile: { speed: 4 }
            include: [ calm, grit ]
            calm: { stats: { value: { start: 10 } } }
            grit: { stats: { value: { start: 20 } } }
            modifiers: [ { stat: calm.value, flat: 1 } ]
          types:
            grunt: { is: orc, traits: { mobile: { speed: 3 }, calm: { stats: { value: { start: 50 } } }, modifiers: [ { stat: grit.value, flat: 2 } ] } }
            shaman: { is: orc, traits: {} }
        traits:
          types:
            hardy: { include: [ grit ], grit: { stats: { value: { start: 90 } } } }
            quick: { mobile: { speed: 9 } }
            calm: { stats: { value: { start: 0, max: 100 } } }
            grit: { stats: { value: { start: 0, max: 100 } } }
        """;

    private static readonly GameData Loaded = TestSims.Load(Base);

    private static DataLoad Load(params (string File, string Text)[] files) =>
        GameData.Load(files, LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"));

    private static Diagnostic[] Errors(DataLoad load) =>
        load.Diagnostics.AsValueEnumerable().Where(static d => d.Severity == Severity.Error).ToArray();

    private static long Speed(GameData data, string unit) =>
        data.Entry(data.Find<UnitEntry>(unit)).Traits.TryGet<MobileData>(out var mobile)
            ? mobile.Speed
            : throw new InvalidOperationException($"{unit} has no speed.");

    private static Dictionary<string, long> Moods(GameData data, string unit)
    {
        var moods = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (key, mood) in data.Entry(data.Find<UnitEntry>(unit)).Traits.Keyed<StatData>())
            moods.Add(data.Key(key), mood.Start);
        return moods;
    }

    private static string[] Modifiers(GameData data, string unit) =>
        ModifierLines.Texts(data, data.TraitsOf(typeof(UnitEntry), data.Find<UnitEntry>(unit).Index)!); // !: every unit holds the block

    [Fact]
    public void An_entrys_own_trait_wins_over_its_sections_block_which_wins_over_its_is_chain()
    {
        Assert.Equal(3, Speed(Loaded, "grunt"));
        Assert.Equal(4, Speed(Loaded, "shaman")); // the block, nearer than the family's 2
    }

    [Fact]
    public void A_keyed_trait_takes_each_key_from_the_nearest_level()
    {
        Assert.Equal(
            new Dictionary<string, long> { ["calm.value"] = 5_000, ["grit.value"] = 2_000 },
            Moods(Loaded, "grunt")
        );
        Assert.Equal(
            new Dictionary<string, long> { ["calm.value"] = 1_000, ["grit.value"] = 2_000 },
            Moods(Loaded, "shaman")
        );
    }

    [Fact]
    public void An_entry_writing_no_traits_holds_its_sections_block()
    {
        Assert.True(Loaded.Entry(Loaded.Find<UnitEntry>("shaman")).Traits.Has<StatData>());
        Assert.Empty(ModifierLines.Of(Loaded.OwnTraitsOf(typeof(UnitEntry), Loaded.Find<UnitEntry>("shaman").Index)!)); // !: it writes `traits: {}`
    }

    [Fact]
    public void An_entry_without_its_optional_traits_holds_its_sections_block_too()
    {
        // A template's `traits` is optional: one written without it is given an empty block.
        var data = TestSims.Load(
            Base + "\ntemplates:\n  traits: { mobile: { speed: 5 } }\n  types:\n    a: { tiers: {} }\n"
        );

        var a = data.Find<TemplateEntry>("a");
        var traits = Assert.NotNull(data.Entry(a).Traits);
        Assert.True(traits.TryGet<MobileData>(out var mobile));
        Assert.Equal(5, mobile.Speed);
        Assert.NotNull(data.HeldOf(typeof(TemplateEntry), a.Index)?.Find<MobileData>()); // what its prefab bakes
    }

    [Fact]
    public void An_entry_whose_is_stays_in_its_section_holds_the_block_once_through_it()
    {
        // Template `a` is `b`: the block sits above `b`, once in the chain, so `b`'s own speed
        // wins over it on `a` too and its modifier counts once (on calm, which the block includes:
        // a modifier on a stat no template holds is left out, decision 307).
        var data = TestSims.Load(
            Base
                + "\ntemplates:\n  traits: { include: [ calm ], mobile: { speed: 5 }, modifiers: [ { stat: calm.value, flat: 1 } ] }\n  types:\n    a: { is: b }\n    b: { traits: { mobile: { speed: 3 } } }\n"
        );
        var a = data.Find<TemplateEntry>("a");
        var tree = data.TraitTree(a);

        Assert.Equal(
            [("mobile.speed: 3", "b (templates)", false), ("mobile.speed: 5", "all templates", true)],
            tree.AsValueEnumerable()
                .Where(static l => l.Text.StartsWith("mobile", StringComparison.Ordinal))
                .Select(static l => (l.Text, l.Source, l.Replaced))
                .ToArray()
        );
        Assert.Single(tree, static l => l.Text == "modifiers: { stat: calm.value, flat: 1 }");
        Assert.Empty(ModifierLines.Of(data.TraitsOf(typeof(TemplateEntry), a.Index)!)); // !: every entry holds traits; the block is `b`'s
        Assert.Single(ModifierLines.Of(data.TraitsOf(typeof(TemplateEntry), data.Find<TemplateEntry>("b").Index)!)); // !: written
    }

    [Fact]
    public void A_sections_block_is_no_entrys_own()
    {
        Assert.Null(Loaded.OwnTraitsOf(typeof(UnitEntry), -1));
        Assert.Equal(
            ["grunt", "shaman"],
            Loaded.Ids<UnitEntry>().ToArray().AsValueEnumerable().Select(Loaded.Key).ToArray()
        );
    }

    [Fact]
    public void Modifiers_of_the_entry_and_its_sections_block_add_up()
    {
        Assert.Equal(["{ stat: grit.value, flat: 2 }", "{ stat: calm.value, flat: 1 }"], Modifiers(Loaded, "grunt"));
        Assert.Equal(["{ stat: calm.value, flat: 1 }"], Modifiers(Loaded, "shaman"));
    }

    [Fact]
    public void A_sections_blocks_include_comes_below_the_blocks_own_traits_and_above_the_chain()
    {
        var data = TestSims.Load(
            Base.Replace(
                    "    include: [ calm, grit ]\n    calm: { stats: { value: { start: 10 } } }\n    grit: { stats: { value: { start: 20 } } }\n",
                    "    include: [ calm, hardy, quick ]\n    calm: { stats: { value: { start: 10 } } }\n",
                    StringComparison.Ordinal
                )
                .Replace("    mobile: { speed: 4 }\n", "", StringComparison.Ordinal)
        );

        Assert.Equal(9_000, Moods(data, "shaman")["grit.value"]); // hardy's, through the block
        Assert.Equal(1_000, Moods(data, "shaman")["calm.value"]); // the block's own
        Assert.Equal(9, Speed(data, "shaman")); // quick's, through the block, over the family's 2
        Assert.Equal(3, Speed(data, "grunt")); // its own
    }

    [Fact]
    public void Two_includes_of_a_sections_block_writing_one_trait_are_settled_in_the_block()
    {
        var text = Base.Replace("    mobile: { speed: 4 }\n", "", StringComparison.Ordinal)
            .Replace("include: [ calm, grit ]", "include: [ calm, grit, quick, swift ]", StringComparison.Ordinal)
            .Replace(
                "    quick: { mobile: { speed: 9 } }",
                "    quick: { mobile: { speed: 9 } }\n    swift: { mobile: { speed: 8 } }",
                StringComparison.Ordinal
            );

        Assert.Equal(
            "`quick` and `swift` both write `mobile.speed`: write it in `units.traits` itself, which wins over its includes.",
            Assert.Single(Errors(Load(("data.yaml", text)))).Message
        );
    }

    [Fact]
    public void A_trait_in_a_sections_block_is_checked_where_the_sections_entries_are()
    {
        var item = Assert.Single(
            Load(
                (
                    "data.yaml",
                    Base.Replace(
                        "factions:\n",
                        "factions:\n  traits: { mobile: { speed: 1 } }\n",
                        StringComparison.Ordinal
                    )
                )
            ).Diagnostics
        );

        Assert.Equal(Severity.New, item.Severity);
        Assert.StartsWith("`mobile` on `factions` isn't implemented yet", item.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sections_blocks_include_bringing_a_trait_not_on_the_section_is_an_error()
    {
        var load = Load(
            (
                "data.yaml",
                Base.Replace("factions:\n", "factions:\n  traits: { include: [quick] }\n", StringComparison.Ordinal)
            )
        );

        Assert.Contains(
            "`quick` gives `mobile`, which isn't on `factions`.",
            Errors(load).AsValueEnumerable().Select(static d => d.Message).ToArray()
        );
        Assert.Null(load.Data);
    }

    [Theory]
    // Decision 291: named traits have no section block.
    [InlineData(
        "traits:\n  traits: {}\n",
        "A named trait has no section block (decision 291): write its traits in each one, or in a named trait they include."
    )]
    // A section whose entries hold no traits.
    [InlineData(
        "probes:\n  traits: {}\n",
        "`probes`'s entries hold no traits, so `probes.traits` has nothing to give them (decision 285)."
    )]
    public void A_sections_block_where_nothing_could_hold_it_is_an_error(string text, string error)
    {
        var load = Load(("data.yaml", "sim: { ticks_per_second: 20 }\n" + text));

        Assert.Equal(error, Assert.Single(Errors(load)).Message);
    }

    [Fact]
    public void A_sections_block_is_one_block_across_all_files()
    {
        var load = Load(("a.yaml", Base), ("b.yaml", "units:\n  traits: { mobile: { speed: 1 } }\n"));

        var error = Assert.Single(Errors(load));
        Assert.Equal("b.yaml", error.Range.File);
        Assert.StartsWith("`units.traits` is already written at a.yaml:9:", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_shared_block_is_new_until_e1_0()
    {
        var item = Assert.Single(
            Load(
                ("data.yaml", Base.Replace("factions:\n", "factions:\n  shared: {}\n", StringComparison.Ordinal))
            ).Diagnostics
        );

        Assert.Equal(Severity.New, item.Severity);
        Assert.Equal("shared (a type's shared block, decision 271)", item.Subject);
    }

    [Fact]
    public void The_trait_tree_shows_the_sections_block_just_above_the_entry()
    {
        var grunt = Loaded.TraitTree(Loaded.Find<UnitEntry>("grunt"));
        var shaman = Loaded.TraitTree(Loaded.Find<UnitEntry>("shaman"));

        // The grunt's own speed replaces the block's, which replaces the family's.
        Assert.Equal(
            [
                ("mobile.speed: 3", "own", false),
                ("mobile.speed: 4", "all units", true),
                ("mobile.speed: 2", "brute (families)", true),
            ],
            grunt
                .AsValueEnumerable()
                .Where(static l => l.Text.StartsWith("mobile", StringComparison.Ordinal))
                .Select(static l => (l.Text, l.Source, l.Replaced))
                .ToArray()
        );
        Assert.Contains(new TraitLine("grit.stats.value.start: 20", "all units", [], false), grunt);
        Assert.Contains(new TraitLine("calm.stats.value.start: 10", "all units", [], true), grunt);
        Assert.Contains(new TraitLine("modifiers: { stat: calm.value, flat: 1 }", "all units", [], false), shaman);
        Assert.Contains(new TraitLine("mobile.speed: 4", "all units", [], false), shaman);
        Assert.Contains(new TraitLine("mobile.speed: 2", "brute (families)", [], true), shaman); // the block replaces it
    }

    [Fact]
    public void The_dump_shows_a_sections_block_marked_apart_from_its_entries()
    {
        var dump = Loaded.Dump();

        Assert.Contains("units[traits]:\n", dump, StringComparison.Ordinal);
        Assert.Contains("units[traits].mobile.speed: 4\n", dump, StringComparison.Ordinal);
        Assert.Contains(
            "units[traits].modifiers:\nunits[traits].modifiers[0]:\nunits[traits].modifiers[0].stat: calm.value\nunits[traits].modifiers[0].flat: 100\n",
            dump,
            StringComparison.Ordinal
        );
    }
}
