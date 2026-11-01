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
    // Every kind of value, and the corners of each: odd and non-ASCII keys, an id map and an empty
    // one, a keyed word with no key, the smallest number, a one-block section naming entries, and
    // `probes`, a section with no entry.
    private static readonly string Content = SimDataTests.Units.Replace(
        "orc: { is: brute, traits: {} }", "orc: { is: brute, traits: {}, recruits: { shaman: 2, grunt: 1 } }", StringComparison.Ordinal) + """

          drafter: { is: orc, traits: { needs: { hunger: { start: 10, decay: { amount: 1, every: 2s } } } } }
          "odd \"key\"\nwith: a, line": { is: orc, traits: { needs: {} } }
          émile: { is: orc, traits: { faults: { code: -9223372036854775808 } } }
        templates:
          a: { is: b }
          b: { traits: { mobile: { speed: 3 } } }
        rules: { leader: grunt, garrison: {} }
        """;

    // The baked code compiles against Loum, this assembly and the runtime: named, not whatever is loaded.
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)   // !: set by every .NET host
            .Select(static path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(GameData).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(BakeTests).Assembly.Location),
    ];

    // Compiles the baked code and returns its BakedContent.Data: what a release would build.
    private static GameData Baked(GameData loaded)
    {
        var code = ContentCode.Write(loaded, "Game.Baked", "test");
        var compilation = CSharpCompilation.Create($"Baked{Guid.NewGuid():N}", [CSharpSyntaxTree.ParseText(code)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)));
        var type = Assembly.Load(image.ToArray()).GetType("Game.Baked.BakedContent", throwOnError: true)!;   // !: throwOnError
        return (GameData)type.GetProperty("Data")!.GetValue(null)!;   // !: the generated class has it, and it's built
    }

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
        Assert.Contains("units.drafter.traits.needs.hunger.decay: 100 every 40\n", dump);   // 1 % every 2s at 20 ticks a second
        Assert.Contains("families.brute.traits.mobile.speed: 2\n", dump);
        Assert.Contains("templates.a:\ntemplates.a.is: templates.b\n", dump);
        Assert.Contains("factions.orc.recruits.grunt: 1\nfactions.orc.recruits.shaman: 2\n", dump);   // in the order of the ids
        Assert.Contains("rules.garrison: {}\n", dump);
        Assert.Contains("rules.leader: units.grunt\n", dump);
    }

    [Fact]
    public void The_dump_quotes_a_key_that_isnt_plain_and_shows_a_word_written_with_no_key()
    {
        var dump = TestSims.Load(Content).Dump();

        Assert.Contains("units.\"odd \\\"key\\\"\\nwith: a, line\":\nunits.\"odd \\\"key\\\"\\nwith: a, line\".is: factions.orc\n", dump);
        Assert.Contains("units.\"odd \\\"key\\\"\\nwith: a, line\".traits.needs:\n", dump);
        Assert.Contains("units.\"\\u00e9mile\".traits.faults.code: -9223372036854775808\n", dump);
    }

    [Fact]
    public void Baked_content_builds_the_same_data_as_the_YAML()
    {
        var loaded = TestSims.Load(Content);

        Assert.Equal(loaded.Dump(), Baked(loaded).Dump());
    }

    [Fact]
    public void Looks_are_baked_too_with_any_text()
    {
        var withLooks = TestSims.Load(SimDataTests.Units
            .Replace("units:\n", "units:\n  look_schema: { name: text, color: color }\n", StringComparison.Ordinal)
            .Replace("  grunt:\n", "  grunt:\n    look: { name: \"Grunt \\\"the\\\" \u00e9lan\", color: \"#A05A3C\" }\n", StringComparison.Ordinal)
            .Replace("  shaman: { is: orc,", "  shaman: { look: { name: Shaman, color: \"#000000\" }, is: orc,", StringComparison.Ordinal));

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
            foreach (var (need, _) in unit.Traits.Keyed<NeedData>())
            {
                var builder = sim.World.Query();
                using var query = builder.With<Hunger>(sim.Content.KeyOf(need), Access.Read).Build();
                foreach (var chunk in query)
                    foreach (var value in chunk.Field<Hunger>(0)) found.Add($"{data.Key(need)}={value.Value}");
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
    public void A_builder_takes_each_key_once()
    {
        Assert.Throws<ArgumentException>(() => Started().Section<UnitEntry>(["orc", "orc"]));
        Assert.Equal("names", Assert.Throws<ArgumentException>(() => Started().Keys<NeedData>(["hunger", "hunger"])).ParamName);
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

        var error = Assert.Throws<ArgumentException>(() => builder.Entry(factions[0], new FactionEntry { Is = foreign[0] }));

        Assert.Equal("`factions.orc.is` names an id that isn't this builder's. (Parameter 'value')", error.Message);
    }

    [Fact]
    public void A_builder_refuses_words_another_builder_made()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);
        var other = Started();

        Assert.Throws<ArgumentException>(() => builder.Entry(families[0], new FamilyEntry { Traits = other.Traits([]) }));
        Assert.Throws<ArgumentException>(() => builder.Traits([other.Word(new MobileData { Speed = 1 })]));
    }

    [Fact]
    public void A_refused_entry_is_still_not_given()
    {
        var builder = Started();
        var families = builder.Section<FamilyEntry>(["brute"]);

        Assert.Throws<ArgumentException>(() => builder.Entry(families[0], new FamilyEntry { Traits = Started().Traits([]) }));

        Assert.Equal("`families` entry brute isn't given.", Assert.Throws<InvalidOperationException>(builder.Build).Message);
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
        Assert.Throws<ArgumentException>(() => builder.Traits([builder.Word(new MobileData { Speed = 1 }), builder.Word(new MobileData { Speed = 2 })]));
    }

    [Fact]
    public void A_builder_refuses_to_build_without_every_entry()
    {
        var builder = Started();
        builder.Section<UnitEntry>(["grunt"]);

        Assert.Equal("`units` entry grunt isn't given.", Assert.Throws<InvalidOperationException>(builder.Build).Message);
    }

    [Fact]
    public void A_builder_refuses_to_build_without_a_one_block_section_that_has_a_required_field()
    {
        var builder = new GameDataBuilder(LoumGame.Definition);

        Assert.Equal("`sim` isn't given: give it with Settings.", Assert.Throws<InvalidOperationException>(builder.Build).Message);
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

        Assert.Throws<ArgumentException>(() => builder.Keyed<NeedData>([(keys[0], new NeedData()), (keys[0], new NeedData())]));
    }

    [Fact]
    public void A_keyed_word_refuses_a_key_another_builder_made()
    {
        var builder = Started();
        builder.Keys<NeedData>(["hunger"]);

        Assert.Throws<ArgumentException>(() => builder.Keyed<NeedData>([(Started().Keys<NeedData>(["hunger"])[0], new NeedData())]));
    }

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
        var compilation = CSharpCompilation.Create("Keyword", [CSharpSyntaxTree.ParseText(code)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        Assert.Empty(compilation.GetDiagnostics().Where(static d => d.Severity == DiagnosticSeverity.Error));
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
        string Dump(string look) => TestSims.Load(SimDataTests.Units
            .Replace("units:\n", "units:\n  look_schema: { name: text, color: color }\n", StringComparison.Ordinal)
            .Replace("  grunt:\n", $"  grunt:\n    look: {look}\n", StringComparison.Ordinal)
            .Replace("  shaman: { is: orc,", "  shaman: { look: { name: S, color: \"#000000\" }, is: orc,", StringComparison.Ordinal)).Dump();

        Assert.Equal(Dump("{ name: G, color: \"#000000\" }"), Dump("{ color: \"#000000\", name: G }"));
    }
}
