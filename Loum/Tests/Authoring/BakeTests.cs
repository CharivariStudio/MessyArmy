using System.Reflection;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Core;
using Loum.Tests.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Loum.Tests.Authoring;

/// <summary>
/// The bake (decisions 114 and 119): loaded data written as C# that builds the same data, checked
/// through the canonical dump.
/// </summary>
public sealed class BakeTests
{
    // Every kind of value, and the corners of each: an id map and an empty one, a keyed word with
    // no key, the smallest number, a one-block section naming entries, and `probes`, a section with
    // no entry. Keys are snake_case (decision 131), `finalize` among them (no member a handle would
    // hide); a look field's name may be anything.
    private static readonly string Content =
        SimDataTests
            .Units.Replace(
                "orc: { is: brute, traits: {} }",
                "orc: { is: brute, traits: {}, recruits: { shaman: 2, grunt: 1 } }",
                StringComparison.Ordinal
            )
            // Decision 285: a section's own block, with a word, an include, a modifier and a `while`;
            // decision 292: a value a unit writes in part, the block giving the rest.
            .Replace(
                "units:\n  types:",
                "units:\n  traits: { mobile: { speed: 7 }, vitals: { stamina: { start: 5, max: 9 } }, stocks: { size: 4 }, include: [ hardy ], modifiers: [ { stat: moods.calm, flat: 2 } ], while: [ { when: { has: hardy }, grants: { modifiers: [ { stat: moods.grit, flat: 1 } ] } } ] }\n  types:\n    partial: { is: orc, traits: { vitals: { stamina: { max: 20 } }, stocks: { kept: { grunt: 1 } } } }",
                StringComparison.Ordinal
            )
        + """

                drafter: { is: orc, traits: { needs: { hunger: { start: 10, decay: { amount: 1, every: 2s } } } } }
                unnamed: { look_schema: { "odd \"field\"\nwith: a, line": text }, look: { "odd \"field\"\nwith: a, line": x }, is: orc, traits: { needs: {} } }
                emile: { is: orc, traits: { faults: { code: -9223372036854775808 } } }
                finalize: { is: orc, traits: {} }
                sparky: { is: orc, traits: { sparks: { hot: { max: 10000 } } } }
                sage: { is: orc, traits: { include: [ hardy ], moods: { calm: { start: 70, decay: { amount: 1, every: 1s } } }, modifiers: [ { stat: moods.calm.decay, percent: 20 }, { stat: combatant.attack, flat: 1 } ] } }
            templates:
              types:
                a: { is: b, tiers: {} }
                b: { traits: { mobile: { speed: 3 } }, tiers: { low: 1, high: 9 } }
            rules: { leader: grunt, garrison: {} }
            gauges:
              moods:
                calm: { margin: 2, zones: { raging: { from: 0, look: { name: Raging } }, calm: { from: 40, look: { name: Calm } } } }
                grit: { zones: { blunt: { from: 0, look: { name: Blunt } } } }
              sparks:
                hot: { zones: { cool: { from: 0, look: { name: Cool } }, glowing: { from: 50, look: { name: Glowing } } } }
            traits:
              look_schema: { name: text }
              types:
                hardy: { look: { name: Hardy }, include: [ steady ], moods: { grit: { start: 30 } }, modifiers: [ { stat: moods.grit.max, flat: -5 } ] }
                steady: { look: { name: Steady } }
            """;

    // The baked code compiles against Loum, this assembly and the runtime: named, not whatever is loaded.
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!) // !: set by every .NET host
            .Split(Path.PathSeparator)
            .AsValueEnumerable()
            .Select(static path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(GameData).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(BakeTests).Assembly.Location),
    ];

    // Compiles the baked code, with nothing it warns about: what a release would build.
    private static Assembly Compiled(GameData loaded)
    {
        var code = ContentCode.Write(loaded, "Game.Baked", "test");
        var compilation = CSharpCompilation.Create(
            $"Baked{Guid.NewGuid():N}",
            [CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(documentationMode: DocumentationMode.Diagnose))],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        Assert.True(
            emitted.Success,
            emitted
                .Diagnostics.AsValueEnumerable()
                .Where(static d => d.Severity == DiagnosticSeverity.Error)
                .JoinToString("\n")
        );
        Assert.Empty(
            emitted
                .Diagnostics.AsValueEnumerable()
                .Where(static d => d.Severity == DiagnosticSeverity.Warning)
                .ToArray()
        ); // the doc comments are well formed, no handle hides a member
        return Assembly.Load(image.ToArray());
    }

    // The baked code's BakedContent.Data.
    internal static GameData Baked(GameData loaded) => Data(Compiled(loaded));

    private static GameData Data(Assembly baked) =>
        (GameData)baked.GetType("Game.Baked.BakedContent", throwOnError: true)!.GetProperty("Data")!.GetValue(null)!; // !: throwOnError; the generated class has it, built

    private static GameDataBuilder Started()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);
        builder.Settings(new SimSettings { TicksPerSecond = 20 });
        return builder;
    }

    [Fact]
    public void Two_loads_of_the_same_content_dump_the_same()
    {
        Assert.Equal(TestSims.Load(Content).Dump(), TestSims.Load(Content).Dump());
    }

    [Fact]
    public void The_dump_is_one_line_per_value_with_ids_as_their_keys()
    {
        var dump = TestSims.Load(Content).Dump();

        Assert.Contains("keys.needs: hunger, thirst\n", dump);
        Assert.Contains("sim.ticks_per_second: 20\n", dump);
        Assert.Contains("units.grunt.is: factions.orc\n", dump);
        Assert.Contains("units.grunt.traits.needs.hunger.start: 8000\n", dump);
        Assert.Contains("units.drafter.traits.needs.hunger.decay: 100 every 40\n", dump); // 1 % every 2s at 20 ticks a second
        Assert.Contains("families.brute.traits.mobile.speed: 2\n", dump);
        Assert.Contains("templates.a:\ntemplates.a.is: templates.b\n", dump);
        Assert.Contains("factions.orc.recruits.grunt: 1\nfactions.orc.recruits.shaman: 2\n", dump); // in the order of the ids
        Assert.Contains("rules.garrison: {}\n", dump);
        Assert.Contains("rules.leader: units.grunt\n", dump);
    }

    [Fact]
    public void The_dump_quotes_a_look_field_that_isnt_plain_and_shows_a_word_written_with_no_key()
    {
        var dump = TestSims.Load(Content).Dump();

        Assert.Contains("units.unnamed.look.\"odd \\\"field\\\"\\nwith: a, line\": text \"x\"\n", dump);
        Assert.Contains("units.unnamed.traits.needs:\n", dump);
        Assert.Contains("units.emile.traits.faults.code: -9223372036854775808\n", dump);
    }

    [Fact]
    public void Baked_content_builds_the_same_data_as_the_YAML()
    {
        var loaded = TestSims.Load(Content);
        var baked = Baked(loaded);

        Assert.Equal(loaded.Dump(), baked.Dump());
        // Decision 292: what each value writes is baked with it, so the builder merges as the load does.
        foreach (var data in new[] { loaded, baked })
        {
            var partial = data.Entry(data.Find<UnitEntry>("partial")).Traits;
            var (_, stamina) = Assert.Single(partial.Keyed<VitalData>().ToArray());
            Assert.Equal((5, 20), (stamina.Start, stamina.Max));
            Assert.True(partial.TryGet<StockData>(out var stocks));
            Assert.Equal(4, stocks.Size); // the block's: one value of one word, written in part
        }
    }

    [Fact]
    public void Each_entry_gets_a_handle_that_names_it_in_the_YAML_load_and_the_baked_data_alike()
    {
        var loaded = TestSims.Load(Content);
        var compiled = Compiled(loaded);
        var baked = Data(compiled);

        // One class per section of entries, that of `probes` empty; none for a one-block section;
        // gauges' nested by word (decision 174).
        Assert.Equal(
            [
                "BakedContent",
                "Factions",
                "Families",
                "Gauges",
                "Moods",
                "Probes",
                "Sparks",
                "Templates",
                "Traits",
                "Units",
            ],
            compiled.GetTypes().AsValueEnumerable().Select(static t => t.Name).Order(StringComparer.Ordinal).ToArray()
        );
        var units = compiled.GetType("Game.Baked.Units", throwOnError: true)!; // !: throwOnError
        Assert.Equal(
            ["Drafter", "Emile", "Finalize", "Grunt", "Partial", "Sage", "Shaman", "Sparky", "Unnamed"],
            units.GetProperties().AsValueEnumerable().Select(static p => p.Name).Order(StringComparer.Ordinal).ToArray()
        );
        var drafter = (EntryKey<UnitEntry>)units.GetProperty("Drafter")!.GetValue(null)!; // !: listed just above
        Assert.Same(loaded.Find<UnitEntry>("drafter"), loaded.Id(drafter));
        Assert.Same(baked.Find<UnitEntry>("drafter"), baked.Id(drafter));
        var moods = compiled.GetType("Game.Baked.Gauges+Moods", throwOnError: true)!; // !: throwOnError
        Assert.Equal(
            ["Calm", "Grit"],
            moods.GetProperties().AsValueEnumerable().Select(static p => p.Name).Order(StringComparer.Ordinal).ToArray()
        );
        var grit = (EntryKey<GaugeEntry>)moods.GetProperty("Grit")!.GetValue(null)!; // !: listed just above
        Assert.Same(loaded.Find<GaugeEntry>("moods.grit"), loaded.Id(grit));
        Assert.Same(baked.Find<GaugeEntry>("moods.grit"), baked.Id(grit));
        var hot =
            (EntryKey<GaugeEntry>)
                compiled.GetType("Game.Baked.Gauges+Sparks", throwOnError: true)!.GetProperty("Hot")!.GetValue(null)!; // !: throwOnError, then written in the data
        Assert.Same(baked.Find<GaugeEntry>("sparks.hot"), baked.Id(hot));
    }

    [Fact]
    public void A_handles_summary_is_where_its_entry_is_written()
    {
        var line =
            Array.FindIndex(Content.Split('\n'), static l => l.StartsWith("    drafter:", StringComparison.Ordinal))
            + 1;

        var code = ContentCode.Write(TestSims.Load(Content), "Game.Baked", "Our <Data>");

        Assert.Contains(
            $"/// <summary><c>units.drafter</c>, written at Our &lt;Data&gt;/data.yaml:{line}.</summary>\n",
            code
        );
    }

    // A section declared by hand, past the generator's LOUM1217.
    private struct BakedContentEntry : ISectionData<BakedContentEntry>
    {
        public static SectionShape<BakedContentEntry> Shape { get; } = new("baked_content", single: false, []);
    }

    [Fact]
    public void A_section_whose_handles_would_be_the_bakes_own_class_isnt_baked()
    {
        var game = new GameDefinition(
            DataShapes.Combine(LoumGame.Definition.Shapes, new DataShapes([BakedContentEntry.Shape], [])),
            static _ => { },
            typeof(LoumGame)
        );
        var load = GameData.Load([("data.yaml", "sim: { ticks_per_second: 20 }\n")], game, "");
        Assert.NotNull(load.Data);

        var error = Assert.Throws<InvalidOperationException>(() => ContentCode.Write(load.Data, "Game.Baked", "test"));

        Assert.StartsWith(
            "The section `baked_content` can't have handles: they would be a class BakedContent",
            error.Message
        );
    }

    [Fact]
    public void A_section_or_word_declared_with_a_key_that_isnt_snake_case_is_refused()
    {
        var section = Assert.Throws<ArgumentException>(static () =>
            new SectionShape<UnitEntry>("Hand-Built", single: false, [])
        );
        var word = Assert.Throws<ArgumentException>(static () => new WordShape<NeedData>("Hand-Built", null, [], []));

        Assert.StartsWith("`Hand-Built` isn't snake_case", section.Message);
        Assert.StartsWith("`Hand-Built` isn't snake_case", word.Message);
    }

    [Fact]
    public void Looks_are_baked_too_with_any_text()
    {
        var withLooks = TestSims.Load(
            SimDataTests
                .Units.Replace(
                    "units:\n",
                    "units:\n  look_schema: { name: text, color: color }\n",
                    StringComparison.Ordinal
                )
                .Replace(
                    "  grunt:\n",
                    "  grunt:\n      look: { name: \"Grunt \\\"the\\\" \u00e9lan\", color: \"#A05A3C\" }\n",
                    StringComparison.Ordinal
                )
                .Replace(
                    "  shaman: { is: orc,",
                    "  shaman: { look: { name: Shaman, color: \"#000000\" }, is: orc,",
                    StringComparison.Ordinal
                )
        );

        var baked = Baked(withLooks);

        Assert.Contains("units.grunt.look.name: text \"Grunt \\\"the\\\" \\u00e9lan\"\n", baked.Dump());
        Assert.Equal(withLooks.Dump(), baked.Dump());
    }

    [Fact]
    public void A_sim_made_from_baked_content_holds_what_one_made_from_the_YAML_holds()
    {
        var loaded = TestSims.Load(SimDataTests.Units);
        var baked = Baked(loaded);

        Assert.Equal(Needs(loaded), Needs(baked));
    }

    // Every unit's every need value, by the need's key, after spawning two of each unit.
    private static string Needs(GameData data)
    {
        var start = SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 2).Spawn(data.Find<UnitEntry>("shaman"), 2);
        using var sim = new Sim(1, data, start);
        var found = new List<string>();
        foreach (var unit in data.Entries<UnitEntry>())
        {
            foreach (var (need, _) in unit.Traits.Keyed<NeedData>())
            {
                var builder = sim.World.Query();
                using var query = builder.With<Hunger>(sim.Content.KeyOf(need), Access.Read).Build();
                foreach (var chunk in query)
                {
                    foreach (var value in chunk.Field<Hunger>(0))
                        found.Add($"{data.Key(need)}={value.Value}");
                }
            }
        }

        found.Sort(StringComparer.Ordinal);
        return string.Join(", ", found);
    }

    [Fact]
    public void A_builder_takes_keys_in_ordinal_order()
    {
        var error = Assert.Throws<ArgumentException>(() => Started().Section<UnitEntry>(["orc", "goblin"]));

        Assert.StartsWith("The keys of `units` are given once each, in ordinal order: orc then goblin.", error.Message);
        Assert.Equal("keys", error.ParamName);
    }

    [Fact]
    public void A_builder_refuses_a_key_the_loader_would()
    {
        var section = Assert.Throws<ArgumentException>(() => Started().Section<UnitEntry>(["Grunt"]));
        var keys = Assert.Throws<ArgumentException>(() => Started().Keys<NeedData>(["hunger", null!]));
        var dotted = Assert.Throws<ArgumentException>(() => Started().Section<UnitEntry>(["orc.sage"]));
        var gauge = Assert.Throws<ArgumentException>(() => Started().Section<GaugeEntry>(["calm"]));

        Assert.StartsWith("A key of `units`: `Grunt` isn't snake_case: write `grunt` ", section.Message);
        Assert.StartsWith("A key of `units`: `orc.sage` isn't snake_case", dotted.Message);
        Assert.StartsWith(
            "A key of `gauges`: `calm` isn't a grouped entry's key: write the word's key and the entry's, `needs.hunger`",
            gauge.Message
        );
        Assert.StartsWith("A key of `needs` is null.", keys.Message);
    }

    [Fact]
    public void A_builder_takes_each_key_once()
    {
        Assert.Throws<ArgumentException>(() => Started().Section<UnitEntry>(["orc", "orc"]));
        Assert.Equal(
            "names",
            Assert.Throws<ArgumentException>(() => Started().Keys<NeedData>(["hunger", "hunger"])).ParamName
        );
    }

    [Fact]
    public void A_builder_takes_each_section_once()
    {
        var builder = Started();
        builder.Section<UnitEntry>(["grunt"]);

        Assert.Throws<InvalidOperationException>(() => builder.Section<UnitEntry>(["grunt"]));
        Assert.Throws<InvalidOperationException>(() => builder.Settings(new SimSettings { TicksPerSecond = 20 }));
    }

    [Fact]
    public void A_builder_refuses_an_id_another_builder_made()
    {
        var builder = Started();
        builder.Section<FamilyEntry>(["brute"]);
        var other = Started().Section<FamilyEntry>(["brute"]);

        Assert.Throws<ArgumentException>(() => builder.Entry(other[0], new FamilyEntry()));
    }

    [Fact]
    public void A_builder_refuses_an_entry_naming_an_id_it_didnt_make()
    {
        var builder = Started();
        var factions = builder.Section<FactionEntry>(["orc"]);
        var foreign = Started().Section<FamilyEntry>(["brute"]);
        builder.Section<FamilyEntry>(["brute"]);

        var error = Assert.Throws<ArgumentException>(() =>
            builder.Entry(factions[0], new FactionEntry { Is = foreign[0] })
        );

        Assert.Equal("`factions.orc.is` names an id that isn't this builder's. (Parameter 'value')", error.Message);
    }

    [Fact]
    public void A_builder_refuses_words_another_builder_made()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);
        var other = Started();

        Assert.Throws<ArgumentException>(() =>
            builder.Entry(families[0], new FamilyEntry { Traits = other.Traits([]) })
        );
        Assert.Throws<ArgumentException>(() => builder.Traits([other.Word(new MobileData { Speed = 1 })]));
    }

    [Fact]
    public void A_refused_entry_is_still_not_given()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);

        Assert.Throws<ArgumentException>(() =>
            builder.Entry(families[0], new FamilyEntry { Traits = Started().Traits([]) })
        );

        Assert.Equal(
            "`families` entry brute isn't given.",
            Assert.Throws<InvalidOperationException>(builder.Build).Message
        );
    }

    [Fact]
    public void A_builder_takes_each_entry_once()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);
        builder.Entry(families[0], new FamilyEntry());

        Assert.Throws<ArgumentException>(() => builder.Entry(families[0], new FamilyEntry()));
    }

    [Fact]
    public void A_builder_takes_each_look_once()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);
        builder.Look(families[0], [("name", "text", "Brute")]);

        Assert.Throws<ArgumentException>(() => builder.Look(families[0], [("name", "text", "Brute")]));
    }

    [Fact]
    public void A_look_of_an_unknown_type_is_refused_and_can_be_given_again()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);

        var error = Assert.Throws<ArgumentException>(() => builder.Look(families[0], [("name", "txt", "Brute")]));
        Assert.Equal("`txt` isn't a look type. (Parameter 'values')", error.Message);
        builder.Look(families[0], [("name", "text", "Brute")]);
    }

    [Fact]
    public void An_id_map_or_an_entrys_words_name_each_thing_once()
    {
        var builder = Started();
        var units = builder.Section<UnitEntry>(["grunt"]);

        Assert.Throws<ArgumentException>(() => builder.IdMap<UnitEntry>([(units[0], 1), (units[0], 2)]));
        Assert.Throws<ArgumentException>(() =>
            builder.Traits([builder.Word(new MobileData { Speed = 1 }), builder.Word(new MobileData { Speed = 2 })])
        );
    }

    [Fact]
    public void A_builder_refuses_to_build_without_every_entry()
    {
        var builder = Started();
        builder.Section<UnitEntry>(["grunt"]);

        Assert.Equal(
            "`units` entry grunt isn't given.",
            Assert.Throws<InvalidOperationException>(builder.Build).Message
        );
    }

    [Fact]
    public void A_builder_refuses_to_build_without_a_one_block_section_that_has_a_required_field()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);

        Assert.Equal(
            "`sim` isn't given: give it with Settings.",
            Assert.Throws<InvalidOperationException>(builder.Build).Message
        );
    }

    [Fact]
    public void A_builders_zone_without_its_trait_is_refused()
    {
        var builder = Started();
        var gauges = builder.Section<GaugeEntry>(["moods.calm"]);
        builder.Entry(gauges[0], new GaugeEntry { Zones = builder.NameMap([("tense", 0)]) });

        Assert.Equal(
            "`gauges.moods.calm`'s zone `tense` has no trait: a zone is written with its trait (decision 180).",
            Assert.Throws<InvalidOperationException>(builder.Build).Message
        );
    }

    [Fact]
    public void A_builders_trait_of_two_zones_is_refused()
    {
        var builder = Started();
        var gauges = builder.Section<GaugeEntry>(["moods.calm", "moods.grit"]);
        builder.Entry(builder.Section<TraitEntry>(["tense"])[0], new TraitEntry());
        builder.Entry(gauges[0], new GaugeEntry { Zones = builder.NameMap([("tense", 0)]) });
        builder.Entry(gauges[1], new GaugeEntry { Zones = builder.NameMap([("tense", 0)]) });

        Assert.Equal(
            "`tense` is a zone of two gauges: each zone is a trait of its own (decision 180).",
            Assert.Throws<InvalidOperationException>(builder.Build).Message
        );
    }

    [Fact]
    public void A_builder_takes_nothing_after_it_built()
    {
        var builder = Started();
        var units = builder.Section<UnitEntry>(["grunt"]);
        builder.Entry(units[0], new UnitEntry());
        builder.Build();

        Assert.Throws<InvalidOperationException>(builder.Build);
        Assert.Throws<InvalidOperationException>(() => builder.Keys<NeedData>(["hunger"]));
        Assert.Throws<InvalidOperationException>(() => builder.Look(units[0], [("name", "text", "Grunt")]));
        Assert.Throws<InvalidOperationException>(() => builder.Traits([]));
    }

    [Fact]
    public void A_keyed_words_values_come_after_its_keys()
    {
        Assert.Throws<InvalidOperationException>(() => Started().Keyed<NeedData>([]));
    }

    [Fact]
    public void A_words_keys_are_given_once()
    {
        var builder = Started();
        builder.Keys<NeedData>(["hunger"]);

        Assert.Throws<InvalidOperationException>(() => builder.Keys<NeedData>(["hunger"]));
    }

    [Fact]
    public void A_keyed_word_names_each_key_once()
    {
        var builder = Started();
        var keys = builder.Keys<NeedData>(["hunger"]);

        Assert.Throws<ArgumentException>(() =>
            builder.Keyed<NeedData>([(keys[0], new NeedData(), 0x1UL), (keys[0], new NeedData(), 0x1UL)])
        );
    }

    [Fact]
    public void A_keyed_word_refuses_a_key_another_builder_made()
    {
        var builder = Started();
        builder.Keys<NeedData>(["hunger"]);

        Assert.Throws<ArgumentException>(() =>
            builder.Keyed<NeedData>([(Started().Keys<NeedData>(["hunger"])[0], new NeedData(), 0x1UL)])
        );
    }

    [Fact]
    public void A_stat_names_a_key_of_a_word_of_stats()
    {
        var builder = Started();

        Assert.Equal("moods.calm", builder.Stat(builder.Keys<MoodData>(["calm"])[0]).ToString());
    }

    [Fact]
    public void A_stat_from_another_builders_key_is_refused()
    {
        var builder = Started();
        builder.Keys<MoodData>(["calm"]);

        Assert.Throws<ArgumentException>(() => builder.Stat(Started().Keys<MoodData>(["calm"])[0]));
    }

    [Fact]
    public void A_stat_of_a_word_without_stats_is_refused()
    {
        var builder = Started();

        Assert.Throws<ArgumentException>(() => builder.Stat(builder.Keys<NeedData>(["hunger"])[0]));
    }

    [Fact]
    public void Words_include_only_the_builders_traits()
    {
        var builder = Started();
        builder.Section<TraitEntry>(["hardy"]);

        Assert.Throws<ArgumentException>(() => builder.Traits([], Started().Section<TraitEntry>(["hardy"])));
    }

    [Fact]
    public void A_sections_block_is_given_once_with_the_builders_words_on_a_section_whose_entries_hold_words()
    {
        // Decision 285: a section of entries holding words, once; decision 291: never named traits'.
        var builder = Started();
        builder.Block<UnitEntry>(builder.Traits([]));

        Assert.Throws<ArgumentException>(() => builder.Block<UnitEntry>(builder.Traits([])));
        Assert.Throws<ArgumentException>(() => builder.Block<FamilyEntry>(Started().Traits([])));
        Assert.Throws<ArgumentException>(() => builder.Block<FamilyEntry>(default));
        Assert.Throws<InvalidOperationException>(() => builder.Block<RuleSettings>(builder.Traits([])));
        Assert.Throws<InvalidOperationException>(() => builder.Block<TraitEntry>(builder.Traits([])));
        Assert.Throws<InvalidOperationException>(() => builder.Block<ProbeEntry>(builder.Traits([])));
        Assert.Contains(
            "isn't among the game's sections",
            Assert
                .Throws<InvalidOperationException>(() => builder.Block<BakedContentEntry>(builder.Traits([])))
                .Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_built_sections_block_is_held_by_each_of_its_entries()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);
        builder.Entry(families[0], new FamilyEntry { Traits = builder.Traits([]) });
        builder.Block<FamilyEntry>(builder.Traits([builder.Word(new MobileData { Speed = 6 })]));

        var data = builder.Build();

        Assert.True(data.Entry(data.Find<FamilyEntry>("brute")).Traits.TryGet<MobileData>(out var mobile));
        Assert.Equal(6, mobile.Speed);
    }

    [Theory]
    [InlineData("Low", "fine")]
    [InlineData("same", "same")]
    public void A_name_map_refuses_a_name_not_snake_case_or_twice(string first, string second) =>
        Assert.Throws<ArgumentException>(() => Started().NameMap([(first, 0), (second, 1)]));

    [Fact]
    public void Each_kind_of_word_is_given_its_own_way()
    {
        Assert.Throws<InvalidOperationException>(() => Started().Word(new NeedData()));
        Assert.Throws<InvalidOperationException>(() => Started().Keys<MobileData>(["fast"]));
    }

    [Fact]
    public void Content_loaded_with_a_combined_definition_isnt_baked()
    {
        var parts = GameDefinition.Combine(LoumGame.Definition);
        var data = GameData.Load([("data.yaml", "sim: { ticks_per_second: 20 }\n")], parts, Path.GetTempPath()).Data;
        Assert.NotNull(data);

        Assert.Throws<InvalidOperationException>(() => ContentCode.Write(data, "Game.Baked", "test"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Game Baked")]
    [InlineData("Game..Baked")]
    [InlineData("1Game")]
    [InlineData("Game\n")]
    public void The_baked_class_needs_a_real_namespace(string ns)
    {
        Assert.Throws<ArgumentException>(() => ContentCode.Write(TestSims.Minimal, ns, "test"));
    }

    [Fact]
    public void A_namespace_with_a_keyword_still_compiles()
    {
        var code = ContentCode.Write(TestSims.Minimal, "Game.event", "test");
        var compilation = CSharpCompilation.Create(
            "Keyword",
            [CSharpSyntaxTree.ParseText(code)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        Assert.Empty(
            compilation
                .GetDiagnostics()
                .AsValueEnumerable()
                .Where(static d => d.Severity == DiagnosticSeverity.Error)
                .ToArray()
        );
    }

    [Fact]
    public void Nothing_in_the_source_ends_the_header_comment()
    {
        var code = ContentCode.Write(TestSims.Minimal, "Game.Baked", "a\u2028class X {}\nb");

        Assert.Contains("// Baked by `bake` from a?class X {}?b ", code);
    }

    [Fact]
    public void Reordering_a_look_changes_nothing_in_the_dump()
    {
        string Dump(string look) =>
            TestSims
                .Load(
                    SimDataTests
                        .Units.Replace(
                            "units:\n",
                            "units:\n  look_schema: { name: text, color: color }\n",
                            StringComparison.Ordinal
                        )
                        .Replace("  grunt:\n", $"  grunt:\n      look: {look}\n", StringComparison.Ordinal)
                        .Replace(
                            "  shaman: { is: orc,",
                            "  shaman: { look: { name: S, color: \"#000000\" }, is: orc,",
                            StringComparison.Ordinal
                        )
                )
                .Dump();

        Assert.Equal(Dump("{ name: G, color: \"#000000\" }"), Dump("{ color: \"#000000\", name: G }"));
    }
}
