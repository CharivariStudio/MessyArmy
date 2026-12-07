using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>What entries show (decisions 97 and 100 to 102): schemas, values, and asset paths.</summary>
public sealed class LooksTests : IDisposable
{
    private const string Base = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
        """;

    private const string Schema = "units:\n  look_schema: { name: text, color: color, icon: texture }\n  types:\n";

    private readonly DirectoryInfo _assets = Directory.CreateTempSubdirectory("loum-looks-");

    public void Dispose() => _assets.Delete(recursive: true);

    private DataLoad Load(params string[] texts) =>
        GameData.Load(
            [("base.yaml", Base), .. texts.AsValueEnumerable().Select((text, i) => ($"f{i}.yaml", text))],
            LoumGame.Definition,
            _assets.FullName
        );

    private static IReadOnlyList<Diagnostic> Errors(DataLoad load) =>
        [.. load.Diagnostics.AsValueEnumerable().Where(d => d.Severity == Severity.Error)];

    private static IReadOnlyList<LookValue> Look(DataLoad load, string unit)
    {
        Assert.NotNull(load.Data);
        Assert.True(load.Data.TryFind<UnitEntry>(unit, out var id));
        return load.Data.Looks.Of("units", id.Index);
    }

    [Fact]
    public void An_entrys_look_is_checked_against_its_sections_schema_and_kept()
    {
        var load = Load(
            Schema + "    grunt:\n      look: { name: Grunt, color: \"#A05A3C\" }\n      is: orc\n      traits: {}\n"
        );

        Assert.Empty(load.Diagnostics);
        Assert.Equal(
            [("name", "Grunt"), ("color", "#A05A3C")],
            Look(load, "grunt").AsValueEnumerable().Select(v => (v.Field, v.Value)).ToArray()
        );
    }

    [Fact]
    public void A_look_schema_is_never_an_id()
    {
        var load = Load(Schema);

        Assert.NotNull(load.Data);
        Assert.Empty(load.Data.Entries<UnitEntry>().ToArray());
    }

    [Fact]
    public void A_text_value_the_schema_asks_for_is_required()
    {
        var error = Assert.Single(
            Errors(Load(Schema + "    grunt: { look: { color: \"#000000\" }, is: orc, traits: {} }\n"))
        );

        Assert.Equal("`units.grunt` needs `name` in its `look`.", error.Message);
    }

    [Fact]
    public void An_asset_not_written_is_the_artists_and_no_error()
    {
        Assert.Empty(
            Load(Schema + "    grunt: { look: { name: G, color: \"#000000\" }, is: orc, traits: {} }\n").Diagnostics
        );
    }

    [Fact]
    public void A_value_not_in_the_schema_is_new_with_a_hint()
    {
        var item = Assert.Single(
            Load(
                Schema + "    grunt: { look: { name: G, color: \"#000000\", icn: x.png }, is: orc, traits: {} }\n"
            ).Diagnostics
        );

        Assert.Equal(Severity.New, item.Severity);
        Assert.Equal("`units.grunt.look.icn` isn't implemented yet: did you mean `icon`?", item.Message);
    }

    [Fact]
    public void A_color_is_written_as_hex()
    {
        var error = Assert.Single(
            Errors(Load(Schema + "    grunt: { look: { name: G, color: red }, is: orc, traits: {} }\n"))
        );

        Assert.Contains("`color` is red", error.Message);
    }

    [Fact]
    public void An_entry_adds_look_fields_of_its_own()
    {
        var load = Load(
            Schema
                + "    grunt:\n      look_schema: { title: text }\n      look: { name: G, color: \"#000000\", title: Elder }\n      is: orc\n      traits: {}\n"
        );

        Assert.Empty(load.Diagnostics);
        Assert.Contains(
            ("title", "Elder"),
            Look(load, "grunt").AsValueEnumerable().Select(v => (v.Field, v.Value)).ToArray()
        );
    }

    [Theory]
    [InlineData("calm", "    calm: { look_schema: { title: text }, look: { name: Calm, title: Elder } }\n")]
    [InlineData( // a zone, a named trait too (decision 180)
        "low",
        "    calm: { look: { name: Calm }, stats: { value: { start: 0, max: 10, zones: { low: { from: 0, look_schema: { title: text }, look: { name: Low, title: Elder } } } } } }\n"
    )]
    public void A_named_trait_adds_look_fields_of_its_own(string trait, string written)
    {
        var load = GameData.Load(
            [
                (
                    "data.yaml",
                    $"sim: {{ ticks_per_second: 20 }}\ntraits:\n  look_schema: {{ name: text }}\n  types:\n{written}"
                ),
            ],
            LoumGame.Definition,
            _assets.FullName
        );

        Assert.Empty(load.Diagnostics); // never `look_schema` taken for a trait, "isn't implemented yet"
        Assert.Contains(
            ("title", "Elder"),
            load.Data!.Looks.Of("traits", load.Data.Find<TraitEntry>(trait).Index) // !: no diagnostics
                .AsValueEnumerable()
                .Select(v => (v.Field, v.Value))
                .ToArray()
        );
    }

    [Fact]
    public void An_entry_never_changes_a_field_of_its_sections_schema()
    {
        var error = Assert.Single(
            Errors(
                Load(
                    Schema
                        + "    grunt:\n      look_schema: { icon: sound }\n      look: { name: G, color: \"#000000\" }\n      is: orc\n      traits: {}\n"
                )
            )
        );

        Assert.Equal(
            "`icon` is already in the section's `look_schema` at f0.yaml:2: an entry adds look fields, never changes one.",
            error.Message
        );
    }

    [Fact]
    public void A_look_in_a_section_without_a_schema_is_an_error()
    {
        var error = Assert.Single(
            Errors(Load("units:\n  types:\n    grunt: { look: { name: G }, is: orc, traits: {} }\n"))
        );

        Assert.Equal("`units` has no `look_schema`: declare there what its entries show.", error.Message);
    }

    [Fact]
    public void A_look_schema_is_one_block_across_all_files()
    {
        var error = Assert.Single(Errors(Load(Schema, Schema)));

        Assert.Contains("is already written at f0.yaml:2", error.Message);
    }

    [Fact]
    public void An_unknown_look_type_is_new_with_a_hint()
    {
        var item = Assert.Single(Load("units:\n  look_schema: { icon: textur }\n").Diagnostics);

        Assert.Equal("`textur` isn't implemented yet as a look type: did you mean `texture`?", item.Message);
    }

    [Fact]
    public void The_look_type_scene_is_new_pointing_at_prefab_its_new_name()
    {
        var item = Assert.Single(Load("units:\n  look_schema: { body: scene }\n").Diagnostics);

        Assert.Equal(Severity.New, item.Severity);
        Assert.Equal(
            "`scene` isn't implemented yet as a look type: did you mean `prefab`, its new name (decision 504)?",
            item.Message
        );
    }

    [Fact]
    public void A_prefab_is_a_scene_file_under_the_assets_root()
    {
        Directory.CreateDirectory(Path.Combine(_assets.FullName, "unit"));
        File.WriteAllText(Path.Combine(_assets.FullName, "unit", "grunt.tscn"), "");

        var load = Load(
            "units:\n  look_schema: { name: text, body: prefab }\n  types:\n    grunt: { look: { name: G, body: unit/grunt.tscn }, is: orc, traits: {} }\n"
        );

        Assert.Empty(load.Diagnostics);
        var body = Assert.Single(Look(load, "grunt"), v => v.Field == "body");
        Assert.Equal(LookType.Prefab, body.Type);
        Assert.Equal("prefab", Looks.Name(LookType.Prefab));
        Assert.Contains("prefab", Looks.Types);
    }

    [Fact]
    public void A_sections_schema_and_an_entrys_additions_are_kept_apart_in_the_order_written()
    {
        var load = Load(
            Schema
                + "    grunt:\n      look_schema: { title: text, aura: animation }\n      look: { name: G, color: \"#000000\", title: Elder }\n      is: orc\n      traits: {}\n    peon: { look: { name: P, color: \"#000000\" }, is: orc, traits: {} }\n"
        );

        Assert.NotNull(load.Data);
        var looks = load.Data.Looks;
        Assert.Equal(
            [("name", LookType.Text), ("color", LookType.Color), ("icon", LookType.Texture)],
            looks.Schema("units")!.AsValueEnumerable().Select(f => (f.Name, f.Type)).ToArray() // !: written
        );
        Assert.Null(looks.Schema("factions"));
        Assert.Equal(
            [("title", LookType.Text), ("aura", LookType.Animation)],
            looks
                .Added("units", load.Data.Find<UnitEntry>("grunt").Index)
                .AsValueEnumerable()
                .Select(f => (f.Name, f.Type))
                .ToArray()
        );
        Assert.Empty(looks.Added("units", load.Data.Find<UnitEntry>("peon").Index));
    }

    [Fact]
    public void An_asset_path_written_in_the_data_is_a_file_under_the_assets_root()
    {
        Directory.CreateDirectory(Path.Combine(_assets.FullName, "unit"));
        File.WriteAllText(Path.Combine(_assets.FullName, "unit", "grunt.png"), "");

        var load = Load(
            Schema + "    grunt: { look: { name: G, color: \"#000000\", icon: unit/grunt.png }, is: orc, traits: {} }\n"
        );

        Assert.Empty(load.Diagnostics);
        Assert.Contains(
            ("icon", "unit/grunt.png"),
            Look(load, "grunt").AsValueEnumerable().Select(v => (v.Field, v.Value)).ToArray()
        );
    }

    [Fact]
    public void An_asset_path_to_no_file_is_an_error()
    {
        var error = Assert.Single(
            Errors(
                Load(
                    Schema
                        + "    grunt: { look: { name: G, color: \"#000000\", icon: unit/none.png }, is: orc, traits: {} }\n"
                )
            )
        );

        Assert.StartsWith("`unit/none.png` isn't a file under the assets root", error.Message);
    }

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("/etc/passwd")]
    [InlineData("unit\\\\grunt.png")]
    [InlineData("./unit/grunt.png")]
    [InlineData("unit//grunt.png")]
    public void An_asset_path_stays_under_the_root(string path)
    {
        var error = Assert.Single(
            Errors(
                Load(
                    Schema
                        + $"    grunt: {{ look: {{ name: G, color: \"#000000\", icon: \"{path}\" }}, is: orc, traits: {{}} }}\n"
                )
            )
        );

        Assert.Contains("write a path under the assets root", error.Message);
    }

    [Fact]
    public void Another_contents_assets_are_new_until_mods_come()
    {
        var item = Assert.Single(
            Load(
                Schema
                    + "    grunt: { look: { name: G, color: \"#000000\", icon: \"messy:unit/g.png\" }, is: orc, traits: {} }\n"
            ).Diagnostics
        );

        Assert.Equal(Severity.New, item.Severity);
        Assert.StartsWith("`messy:` paths", item.Message);
    }
}
