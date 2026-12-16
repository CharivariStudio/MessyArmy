using Loum.Presentation.Looks;

namespace Loum.Tests.Presentation;

/// <summary>
/// Godot's text resources as the look command reads and writes them (decision 504): a file Godot 4.7 saved, read whole
/// with what its values name; its strings, floats and the order of its ids as Godot writes them; a looks' folder no
/// section takes; and the data's sources as the inspector reads them back.
/// </summary>
public sealed class GodotLookFilesTests
{
    // As Godot 4.7 saved it, a sub-resource's value over several lines and a string over two among them.
    private const string Saved = """
        [gd_resource type="Resource" script_class="ProbeShamanLook" format=3 uid="uid://cx"]

        [ext_resource type="Texture2D" uid="uid://c1" path="res://Art/FlatTiles.png" id="1_avp0t"]
        [ext_resource type="Script" path="res://Looks/Generated/ProbeShamanLook.cs" id="3_6h60x"]

        [sub_resource type="SpriteFrames" id="SpriteFrames_4kdvm"]
        animations = [{
        "frames": [],
        "name": &"default"
        }]

        [resource]
        script = ExtResource("3_6h60x")
        Title = "Elder \"of\" the
        swamp \\ x [ExtResource(\"9\")"
        Aura = SubResource("SpriteFrames_4kdvm")
        Icon = ExtResource("1_avp0t")
        metadata/_loum_data = {
        "Name": "units.yaml:12",
        "Tint": "units.yaml:13"
        }

        """;

    [Fact]
    public void A_resource_Godot_saved_is_read_whole()
    {
        var file = GodotResourceText.Parse(Saved);

        Assert.Equal("ProbeShamanLook", file.Attribute("script_class"));
        Assert.Equal("uid://cx", file.Attribute("uid"));
        Assert.Null(file.Attribute("load_steps"));
        Assert.Equal(
            [
                new GodotExternal("Texture2D", "uid://c1", "res://Art/FlatTiles.png", "1_avp0t"),
                new GodotExternal("Script", null, "res://Looks/Generated/ProbeShamanLook.cs", "3_6h60x"),
            ],
            file.Externals
        );
        var sub = Assert.Single(file.SubResources);
        Assert.Equal("SpriteFrames_4kdvm", sub.Id);
        Assert.Equal("[sub_resource type=\"SpriteFrames\" id=\"SpriteFrames_4kdvm\"]", sub.HeaderLine);
        Assert.Equal("animations = [{\n\"frames\": [],\n\"name\": &\"default\"\n}]", sub.Body);
        Assert.Equal(
            ["script", "Title", "Aura", "Icon", "metadata/_loum_data"],
            file.Properties.AsValueEnumerable().Select(static p => p.Name).ToArray()
        );
        Assert.Equal("\"Elder \\\"of\\\" the\nswamp \\\\ x [ExtResource(\\\"9\\\")\"", file.Property("Title"));
        Assert.Null(file.Property("Name"));
    }

    [Fact]
    public void A_sub_resources_properties_are_read_and_a_property_naming_it_finds_it()
    {
        var file = GodotResourceText.Parse(Saved);

        var sub = Assert.Single(file.SubResources);
        Assert.Equal([("animations", "[{\n\"frames\": [],\n\"name\": &\"default\"\n}]")], sub.Properties);
        Assert.Same(sub, file.SubResource(file.Property("Aura")));
        Assert.Null(file.SubResource(file.Property("Icon")));
        Assert.Null(file.SubResource("SubResource(\"none\")"));
        Assert.Null(file.SubResource("[SubResource(\"SpriteFrames_4kdvm\")]"));
        Assert.Null(file.SubResource(null));
    }

    [Fact]
    public void A_value_names_resources_outside_its_strings_only()
    {
        var file = GodotResourceText.Parse(Saved);

        Assert.Equal("3_6h60x ;", Listed(GodotResourceText.References(file.Property("script")!))); // !: it has one
        Assert.Equal(";", Listed(GodotResourceText.References(file.Property("Title")!))); // !: it has one
        Assert.Equal(
            "1_a 2_b ; S_c",
            Listed(GodotResourceText.References("[ExtResource(\"1_a\"), SubResource(\"S_c\"), ExtResource(\"2_b\")]"))
        );
        Assert.Equal(";", Listed(GodotResourceText.References("ExtResource(\"never closed")));
    }

    // The ids a value names, the external ones, then after a `;` the sub-resources.
    private static string Listed((List<string> External, List<string> Sub) references) =>
        $"{string.Join(' ', references.External)} ; {string.Join(' ', references.Sub)}".Trim();

    [Theory]
    [InlineData(
        "[gd_scene format=3]\n[resource]\n",
        "line 1: `[gd_scene]` isn't where a Godot resource's sections go, or isn't one"
    )]
    [InlineData("[resource]\n", "line 1: `[resource]` isn't where a Godot resource's sections go, or isn't one")]
    [InlineData("", "line 1: no `[gd_resource ...]` header")]
    [InlineData("[gd_resource type=\"Resource\" format=3]\n", "line 2: no `[resource]` section")]
    [InlineData(
        "[gd_resource type=\"Resource\" format=3]\nName = \"x\"\n",
        "line 2: a property outside the resource's sections"
    )]
    [InlineData(
        "[gd_resource type=\"Resource\" format=3]\n[resource]\nName\n",
        "line 3: not a property, `name = value`"
    )]
    [InlineData(
        "[gd_resource type=\"Resource\" format=3]\n[resource]\nName = {\n",
        "line 3: its value is never closed"
    )]
    [InlineData(
        "[gd_resource type=\"Resource\" format=3]\n[ext_resource type=\"Script\" id=\"1\"]\n[resource]\n",
        "line 2: no `path`"
    )]
    [InlineData("[gd_resource type=\"Resource\" format=3\n[resource]\n", "line 1: a section's line ends with `]`")]
    [InlineData("[gd_resource type=\"Resource\" uid]\n[resource]\n", "line 1: an attribute is `name=value`")]
    [InlineData("[gd_resource type=\"Resource]\n[resource]\n", "line 1: `type`'s string isn't closed")]
    public void A_file_Godot_wouldnt_write_is_refused_at_its_line(string text, string said)
    {
        var error = Assert.Throws<FormatException>(() => GodotResourceText.Parse(text));

        Assert.Equal(said, error.Message);
    }

    [Fact]
    public void Blank_lines_comments_and_carriage_returns_are_read_past()
    {
        var file = GodotResourceText.Parse(
            "[gd_resource type=\"Resource\" format=3]\r\n\r\n; a comment\r\n[sub_resource type=\"X\" id=\"x\"]\r\na = 1\r\n\r\nb = 2\r\n\r\n[resource]\r\nName = \"n\"\r\n"
        );

        Assert.Equal("a = 1\n\nb = 2", Assert.Single(file.SubResources).Body);
        Assert.Equal("\"n\"", file.Property("Name"));
    }

    [Fact]
    public void The_datas_sources_are_read_from_Godots_dictionary()
    {
        Assert.Equal(
            new Dictionary<string, string> { ["Name"] = "units.yaml:12", ["Tint"] = "units.yaml:13" },
            GodotResourceText.Sources(GodotResourceText.Parse(Saved).Property("metadata/_loum_data")!) // !: it has one
        );
        Assert.Equal(new Dictionary<string, string>(), GodotResourceText.Sources("{}"));
        Assert.Equal(
            new Dictionary<string, string> { ["A \"b\""] = "c\nd" },
            GodotResourceText.Sources("{ \"A \\\"b\\\"\": \"c\\nd\" }")
        );
        Assert.Null(GodotResourceText.Sources("[]"));
        Assert.Null(GodotResourceText.Sources("{ \"a\" }"));
        Assert.Null(GodotResourceText.Sources("{ \"a\": 3 }"));
        Assert.Null(GodotResourceText.Sources("{ \"a\": \"b\" \"c\": \"d\" }"));
        Assert.Null(GodotResourceText.Sources("{ 3: \"b\" }"));
    }

    [Theory]
    [InlineData(0f, true, "0.0")]
    [InlineData(0f, false, "0")]
    [InlineData(2f, true, "2.0")]
    [InlineData(1f, false, "1")]
    [InlineData(1.5f, true, "1.5")]
    [InlineData(0.1f, true, "0.1")]
    [InlineData(140f / 255f, false, "0.54901963")]
    [InlineData(1e20f, true, "1e+20")]
    public void A_float_is_written_as_Godot_writes_it(float value, bool whole, string written)
    {
        Assert.Equal(written, GodotResourceText.Float(value, whole));
    }

    [Fact]
    public void A_negative_zero_is_written_as_zero_never_minus_zero()
    {
        Assert.Equal("0.0", GodotResourceText.Float(-0f, whole: true));
        Assert.Equal("0", GodotResourceText.Float(-0f, whole: false));
    }

    [Fact]
    public void A_string_is_quoted_as_Godot_writes_it_its_line_breaks_kept()
    {
        Assert.Equal("\"a \\\"b\\\" \\\\ c\nd\"", GodotResourceText.Quote("a \"b\" \\ c\nd"));
    }

    [Theory]
    [InlineData("1_a", "2_a", -1)]
    [InlineData("2_a", "10_a", -1)]
    [InlineData("10_a", "2_a", 1)]
    [InlineData("1_pxr1v", "1_script", -1)]
    [InlineData("1_A", "1_a", 0)]
    [InlineData("01_a", "1_a", 0)]
    [InlineData("1_a", "1_a2", -1)]
    [InlineData("12_b", "13_a", -1)]
    public void External_ids_are_in_Godots_natural_order(string a, string b, int order)
    {
        Assert.Equal(order, Math.Sign(GodotLookFiles.Natural(a, b)));
    }

    [Theory]
    [InlineData("generated")]
    [InlineData("Generated")]
    public void No_sections_looks_take_the_classes_folder(string section)
    {
        Assert.Equal(
            $"`{section}`'s looks would go in `Generated/`, the classes' folder: rename the section.",
            GodotLookFiles.FolderRefusal(section)
        );
        Assert.Null(GodotLookFiles.FolderRefusal("generated_things"));
    }

    [Theory]
    [InlineData("buildings.yaml:24", "buildings.yaml", 24)]
    [InlineData("sub/c:units.yaml:3", "sub/c:units.yaml", 3)]
    public void A_source_is_read_back_as_its_file_and_line(string source, string file, int line)
    {
        Assert.True(LookSources.TryParse(source, out var readFile, out var readLine));
        Assert.Equal((file, line), (readFile, readLine));
        Assert.Equal(source, LookSources.Of(file, line));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("buildings.yaml")]
    [InlineData(":3")]
    [InlineData("a.yaml:")]
    [InlineData("a.yaml:0")]
    [InlineData("a.yaml:-2")]
    [InlineData("a.yaml:x")]
    public void A_source_that_isnt_one_is_refused(string? source)
    {
        Assert.False(LookSources.TryParse(source, out var file, out var line));
        Assert.Null(file);
        Assert.Equal(0, line);
    }
}
