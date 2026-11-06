using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Core;

namespace Loum.Tests.Authoring;

/// <summary>
/// Named traits (decisions 154 and 165 to 168): bundles of traits written flat in Loum's `traits:`
/// section, used with `include`; an entry's own traits win, two includes writing the same key are an
/// error, and an entry's trait tree says where each trait comes from.
/// </summary>
public sealed class TraitsTests
{
    // mobile is on units, families and templates; moods on units and factions; needs on units only.
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: { mobile: { speed: 2 } } }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          types:
            grunt: { is: orc, traits: { include: [ glutton ], mobile: { speed: 3 }, moods: { calm: { start: 50 } } } }
        traits:
          look_schema: { name: text }
          types:
            big_appetite:
              look: { name: Big appetite }
              moods: { calm: { start: 70 }, grit: { start: 20 } }
            glutton:
              look: { name: Glutton }
              include: [ big_appetite ]
              mobile: { speed: 9 }
        """;

    private static GameData Loaded { get; } = TestSims.Load(Base);

    private static string[] Errors(string text) =>
        GameData
            .Load([("data.yaml", text)], LoumGame.Definition, Path.Combine(Path.GetTempPath(), "loum-no-assets"))
            .Diagnostics.AsValueEnumerable()
            .Where(static d => d.Severity == Severity.Error)
            .Select(static d => d.Message)
            .ToArray();

    private static Dictionary<string, int> Moods(GameData data, string unit)
    {
        var found = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (mood, value) in data.Entry(data.Find<UnitEntry>(unit)).Traits.Keyed<MoodData>())
            found[data.Key(mood)] = (int)value.Start;
        return found;
    }

    [Fact]
    public void An_entry_has_the_traits_of_what_it_includes_its_own_winning()
    {
        Assert.Equal(new Dictionary<string, int> { ["calm"] = 5_000, ["grit"] = 2_000 }, Moods(Loaded, "grunt")); // calm its own, grit included
        Assert.True(Loaded.Entry(Loaded.Find<UnitEntry>("grunt")).Traits.TryGet<MobileData>(out var mobile));
        Assert.Equal(3, mobile.Speed); // its own, not glutton's 9
    }

    [Fact]
    public void The_sim_bakes_the_included_traits_as_if_written_in_the_entry()
    {
        using var sim = new Sim(1, Loaded, SimStart.Empty.Spawn(Loaded.Find<UnitEntry>("grunt"), 1));
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        using var units = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in units)
        {
            foreach (var (mood, _) in Loaded.Entry(Loaded.Find<UnitEntry>("grunt")).Traits.Keyed<MoodData>())
                values[Loaded.Key(mood)] = sim.World.GetStat(chunk.Entities[0], sim.Content.KeyOf(mood)).Value;
        }

        Assert.Equal(new Dictionary<string, int> { ["calm"] = 5_000, ["grit"] = 2_000 }, values);
    }

    [Fact]
    public void An_include_written_wrong_is_an_error_at_its_line() =>
        Assert.Contains(
            "`include` is a list of traits: `include: [ glutton ]`.",
            Errors(Base.Replace("include: [ glutton ]", "include: glutton", StringComparison.Ordinal))
        );

    [Fact]
    public void An_include_naming_no_trait_is_left_out_with_a_warning()
    {
        // Decision 306: the entry alone; the others stay.
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    Base.Replace("include: [ glutton ]", "include: [ glutonn, glutton ]", StringComparison.Ordinal)
                ),
            ],
            LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        Assert.Equal(
            ["`glutonn` isn't in `traits`: did you mean `glutton`? This `include` is left out (decision 281)."],
            load.Diagnostics.AsValueEnumerable()
                .Where(static d => d.Severity == Severity.Warning)
                .Select(static d => d.Message)
                .ToArray()
        );
        Assert.NotNull(load.Data);
        var grunt = load.Data.Find<UnitEntry>("grunt");
        Assert.Single(load.Data.OwnTraitsOf(typeof(UnitEntry), grunt.Index)!.Includes); // !: the grunt writes `traits`
    }

    [Fact]
    public void Two_included_traits_writing_the_same_key_are_an_error()
    {
        var text =
            Base.Replace("include: [ glutton ]", "include: [ glutton, calmer ]", StringComparison.Ordinal)
            + "\n    calmer: { look: { name: Calmer }, moods: { grit: { start: 40 } } }\n";

        Assert.Contains(
            "`glutton` and `calmer` both write `moods.grit.start`: write it in the entry itself, which wins over its includes.",
            Errors(text)
        );
    }

    [Fact]
    public void An_entrys_own_trait_settles_what_its_includes_both_write()
    {
        // glutton and quick both write mobile; grunt writes it too, so its own speed is used.
        var data = TestSims.Load(
            Base.Replace("include: [ glutton ]", "include: [ glutton, quick ]", StringComparison.Ordinal)
                + "\n    quick: { look: { name: Quick }, mobile: { speed: 5 } }\n"
        );

        Assert.True(data.Entry(data.Find<UnitEntry>("grunt")).Traits.TryGet<MobileData>(out var mobile));
        Assert.Equal(3, mobile.Speed);
    }

    [Fact]
    public void Two_traits_sharing_a_base_trait_dont_collide()
    {
        // glutton and hungry both include big_appetite: its moods reach grunt twice, from one place.
        var data = TestSims.Load(
            Base.Replace("include: [ glutton ]", "include: [ glutton, hungry ]", StringComparison.Ordinal)
                + "\n    hungry: { look: { name: Hungry }, include: [ big_appetite ] }\n"
        );

        Assert.Equal(2_000, Moods(data, "grunt")["grit"]);
    }

    [Fact]
    public void An_include_coming_back_to_its_trait_is_an_error()
    {
        // glutton includes big_appetite, which includes glutton back.
        var text = Base.Replace(
            "    moods: { calm: { start: 70 }",
            "    include: [ glutton ]\n    moods: { calm: { start: 70 }",
            StringComparison.Ordinal
        );

        Assert.Contains("`big_appetite` comes back to itself: big_appetite → glutton → big_appetite.", Errors(text));
    }

    [Fact]
    public void A_trait_including_itself_is_an_error()
    {
        var text = Base.Replace(
            "include: [ big_appetite ]",
            "include: [ big_appetite, glutton ]",
            StringComparison.Ordinal
        );

        Assert.Contains("`glutton` comes back to itself: glutton → glutton.", Errors(text));
    }

    [Fact]
    public void A_trait_an_include_brings_onto_a_section_it_isnt_on_is_an_error()
    {
        var text = Base.Replace(
            "orc: { is: brute, traits: {} }",
            "orc: { is: brute, traits: { include: [ glutton ] } }",
            StringComparison.Ordinal
        );

        Assert.Contains("`glutton` gives `mobile`, which isn't on `factions`.", Errors(text));
    }

    [Fact]
    public void A_trait_reads_its_look_beside_its_traits()
    {
        var glutton = Loaded.Find<TraitEntry>("glutton");

        Assert.True(Loaded.Entry(glutton).Traits.Has<MobileData>());
        Assert.Contains("Glutton", Loaded.Dump(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("include")]
    [InlineData("look")]
    [InlineData("while")]
    public void A_reserved_key_is_refused_as_a_trait_name(string key)
    {
        var error = Assert.Throws<ArgumentException>(() =>
            new TraitShape<MobileData>(key, null, [typeof(UnitEntry)], [])
        );

        Assert.StartsWith($"No trait is named `{key}`", error.Message);
    }

    [Theory]
    [InlineData("traits")]
    [InlineData("is")]
    public void A_trait_written_nested_is_an_error_not_an_empty_trait(string key) =>
        Assert.Contains(
            $"A named trait is written flat (decision 167): put its traits directly under `traits.quick`, without `{key}`.",
            Errors(Base + $"\n    quick: {{ look: {{ name: Quick }}, {key}: {{}} }}\n")
        );

    [Fact]
    public void A_trait_included_twice_is_an_error()
    {
        var text = Base.Replace("include: [ glutton ]", "include: [ glutton, glutton ]", StringComparison.Ordinal);

        Assert.Contains("`glutton` is included twice: once is enough.", Errors(text));
    }

    [Fact]
    public void Built_data_expands_its_includes_too()
    {
        var baked = BakeTests.Baked(Loaded);

        Assert.Equal(new Dictionary<string, int> { ["calm"] = 5_000, ["grit"] = 2_000 }, Moods(baked, "grunt"));
    }

    [Fact]
    public void A_named_trait_has_no_entity()
    {
        using var sim = new Sim(1, Loaded, SimStart.Empty);

        var error = Assert.Throws<InvalidOperationException>(() =>
            sim.Content.PrefabOf(Loaded.Find<TraitEntry>("glutton"))
        );

        Assert.StartsWith("A named trait is a bundle of traits", error.Message);
    }

    [Fact]
    public void A_trait_tree_is_found_by_the_entrys_id_too()
    {
        static string Flat(IReadOnlyList<TraitLine> lines) =>
            lines
                .AsValueEnumerable()
                .Select(l => $"{l.Text}|{l.Source}|{l.Replaced}[{Flat(l.Children)}]")
                .JoinToString(";");

        Assert.Equal(
            Flat(Loaded.TraitTree("units", "grunt")!),
            Flat(Loaded.TraitTree(Loaded.Find<UnitEntry>("grunt")))
        ); // !: grunt is there
    }

    [Fact]
    public void A_trait_tree_lists_own_traits_then_includes_then_the_chain_each_with_its_source()
    {
        var tree = Loaded.TraitTree("units", "grunt")!; // !: grunt is there

        Assert.Equal(
            [
                ("mobile.speed: 3", "own", false, 0),
                ("moods.calm.start: 50 %", "own", false, 0),
                ("glutton", "included", false, 2),
                ("mobile.speed: 2", "brute (families)", true, 0),
            ],
            tree.AsValueEnumerable().Select(static l => (l.Text, l.Source, l.Replaced, l.Children.Count)).ToArray()
        );
        var glutton = tree[2].Children;
        Assert.Equal(("mobile.speed: 9", "glutton", true), (glutton[0].Text, glutton[0].Source, glutton[0].Replaced));
        var bigAppetite = glutton[1];
        Assert.Equal(("big_appetite", "included by glutton"), (bigAppetite.Text, bigAppetite.Source));
        Assert.Equal(
            [("moods.calm.start: 70 %", true), ("moods.grit.start: 20 %", false)],
            bigAppetite.Children.AsValueEnumerable().Select(static l => (l.Text, l.Replaced)).ToArray()
        );
    }

    // Decisions 226, 227, 235 and 236: a % with its unit, a rate as written then per second, a
    // threshold and a modifier as the YAML writes them; a stat with no unit (decision 284), tuned.
    private static GameData WithUnits() =>
        TestSims.Load(
            Base.Replace(
                    "include: [ glutton ], mobile: { speed: 3 }, moods: { calm: { start: 50 } }",
                    "include: [ glutton, zeal, spark ], mobile: { speed: 3 }, moods: { calm: { start: 50, decay: { amount: 0.5, every: 5s } }, grit: { start: 2.5, decay: { amount: 1, every: 10m } } }, zeal: { stats: { value: { decay: { amount: 0.25, every: 5s } } } }, while: [ { when: { stat: zeal.value, at_least: 90, margin: 2 }, grants: { modifiers: [ { stat: spark.value, flat: 5 } ] } } ]",
                    StringComparison.Ordinal
                )
                .Replace(
                    "    glutton:\n",
                    "    zeal: { look: { name: Zeal }, stats: { value: { start: 95, max: 100 } } }\n    spark: { look: { name: Spark }, stats: { value: { start: 0, min: -1.5, max: 100 } } }\n    glutton:\n",
                    StringComparison.Ordinal
                )
        );

    [Fact]
    public void A_trait_tree_shows_design_units()
    {
        var own = WithUnits()
            .TraitTree("units", "grunt")!
            .AsValueEnumerable()
            .Where(static l => l.Source == "own")
            .ToArray(); // !: grunt is there

        Assert.Equal(
            [
                "mobile.speed: 3",
                "moods.calm.start: 50 %",
                "moods.calm.decay: 0.5 % every 5 s (0.1 %/s)",
                "moods.grit.start: 2.5 %",
                "moods.grit.decay: 1 % every 10 m (0.0017 %/s)",
                "zeal.stats.value.decay: 0.25 every 5 s (0.05/s)",
                "while: when { stat: zeal.value, at_least: 90, margin: 2 }",
            ],
            own.AsValueEnumerable().Select(static l => l.Text).ToArray()
        );
        Assert.Equal("modifiers: { stat: spark.value, flat: 5 }", Assert.Single(own[^1].Children).Text);
    }

    [Fact]
    public void The_dump_keeps_sim_units()
    {
        var dump = WithUnits().Dump(); // decision 116: the bake compares exact integers

        Assert.Contains("units.grunt.traits.moods.calm.decay: 50 every 100\n", dump, StringComparison.Ordinal);
        Assert.Contains(
            "units.grunt.traits.while[0]: when { stat: zeal.value, at_least: 9000, margin: 200 }\n",
            dump,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "units.grunt.traits.while[0].grants[0].modifiers:\nunits.grunt.traits.while[0].grants[0].modifiers[0]:\nunits.grunt.traits.while[0].grants[0].modifiers[0].stat: spark.value\nunits.grunt.traits.while[0].grants[0].modifiers[0].flat: 500\n",
            dump,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("units", "nobody")]
    [InlineData("nowhere", "grunt")]
    [InlineData("sim", "sim")]
    public void A_trait_tree_of_no_entry_is_null(string section, string key) =>
        Assert.Null(Loaded.TraitTree(section, key));
}
