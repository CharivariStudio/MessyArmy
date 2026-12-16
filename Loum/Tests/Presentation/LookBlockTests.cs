using Loum.Presentation.Looks;

namespace Loum.Tests.Presentation;

/// <summary>
/// <c>looks</c> with blocks (decision 518): a block of a look schema written as a class of its own, after its key, each
/// entry's look holding it as a sub-resource of its <c>.tres</c>, its id the same in every rewrite, its own values, sources
/// and the artist's slots kept as at the top; an entry adding fields to a block given a class deriving the block's.
/// </summary>
public sealed class LookBlockTests : IDisposable
{
    private static readonly LookTarget Target = new("Looks", "Game.Looks", "GameLooks");

    // A block holding a block on critters; the shaman adding a field to it; templates with a block of the same key and
    // slots, which shares its class.
    private const string Data = """
        sim: { ticks_per_second: 20 }
        critters:
          look_schema:
            name: text
            badge: { icon: texture, label: text, frame: { edge: texture } }
          types:
            rat:
              look: { name: Rat, badge: { label: Chief, icon: critters/rat.png } }
            goblin_shaman:
              look_schema: { badge: { motto: text } }
              look: { name: Shaman, badge: { label: Elder, motto: Swamp } }
        templates:
          look_schema: { name: text, badge: { icon: texture, label: text, frame: { edge: texture } } }
          types:
            plain: { look: { name: Plain, badge: { label: P } } }
        """;

    private readonly string _project = Directory.CreateTempSubdirectory("loum-look-blocks-").FullName;

    public LookBlockTests()
    {
        Write("data/data.yaml", Data);
        Write("art/critters/rat.png", "");
        Write("art/critters/edge.png", "");
    }

    public void Dispose() => Directory.Delete(_project, recursive: true);

    private void Write(string file, string text)
    {
        var path = Path.Combine(_project, file);
        _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!); // !: a file's folder
        File.WriteAllText(path, text);
    }

    private string Read(string file) => File.ReadAllText(Path.Combine(_project, file));

    private bool Exists(string file) => File.Exists(Path.Combine(_project, file));

    private (int Exit, string Output) Run()
    {
        using var output = new StringWriter();
        var exit = LookCommand.Run(
            [Path.Combine(_project, "data")],
            LoumGame.Definition,
            "art",
            Target,
            _project,
            output,
            stale: false,
            replace: null
        );
        return (exit, output.ToString().ReplaceLineEndings("\n"));
    }

    private (int Exit, string Output) RunWith(string data)
    {
        Write("data/data.yaml", data);
        return Run();
    }

    [Fact]
    public Task A_block_is_a_class_of_its_own_after_its_key_shared_by_blocks_of_the_same_slots()
    {
        Assert.Equal(0, Run().Exit);

        Assert.False(Exists("Looks/Generated/TemplateBadgeLook.cs"));
        return Verify(Read("Looks/Generated/BadgeLook.cs"), extension: "cs");
    }

    [Fact]
    public Task A_looks_block_is_a_property_typed_by_its_class_never_null()
    {
        Assert.Equal(0, Run().Exit);

        return Verify(Read("Looks/Generated/CritterLook.cs"), extension: "cs");
    }

    [Fact]
    public Task An_entry_adding_fields_to_a_block_gets_a_class_deriving_the_blocks()
    {
        Assert.Equal(0, Run().Exit);

        Assert.False(Exists("Looks/Generated/GoblinShamanLook.cs")); // it adds nothing outside the block
        return Verify(Read("Looks/Generated/GoblinShamanBadgeLook.cs"), extension: "cs");
    }

    [Fact]
    public Task Each_block_is_a_sub_resource_of_the_entrys_tres_with_its_values_and_sources_empty_ones_too()
    {
        Assert.Equal(0, Run().Exit);

        return Verify(Read("Looks/critters/rat.tres"), extension: "tres");
    }

    [Fact]
    public Task An_entrys_block_is_of_its_class_deriving_the_blocks()
    {
        Assert.Equal(0, Run().Exit);

        return Verify(Read("Looks/critters/goblin_shaman.tres"), extension: "tres");
    }

    [Fact]
    public void The_artists_to_do_names_a_blocks_slots_by_their_paths()
    {
        var output = Run().Output;

        Assert.Contains(
            "The artist's to-do (3), asset slots set neither in the data nor in Godot:\n  critters.goblin_shaman: badge.icon, badge.frame.edge\n  critters.rat: badge.frame.edge\n  templates.plain: badge.icon, badge.frame.edge\n",
            output
        );
    }

    // The rat's look once the artist set the frame's edge in Godot and saved it, as Godot 4.8 writes it: its texture,
    // numbered as Godot found it, in Godot's order of ids, and the uids Godot adds.
    private string ArtistsRat() =>
        Read("Looks/critters/rat.tres")
            .Replace("format=3]", "format=3 uid=\"uid://r1\"]", StringComparison.Ordinal)
            .Replace(
                "id=\"1_icon\"]\n",
                "id=\"1_icon\"]\n[ext_resource type=\"Texture2D\" uid=\"uid://e1\" path=\"res://art/critters/edge.png\" id=\"1_k2j9a\"]\n",
                StringComparison.Ordinal
            )
            .Replace(
                "[sub_resource type=\"Resource\" id=\"rat_badge_frame\"]\nscript = ExtResource(\"2_script\")\n",
                "[sub_resource type=\"Resource\" id=\"rat_badge_frame\"]\nscript = ExtResource(\"2_script\")\nEdge = ExtResource(\"1_k2j9a\")\n",
                StringComparison.Ordinal
            );

    [Fact]
    public void An_artists_slot_in_a_block_is_kept_across_a_rewrite_its_ids_as_they_were()
    {
        Assert.Equal(0, Run().Exit);
        var artists = ArtistsRat();
        Assert.Contains("Edge = ExtResource(\"1_k2j9a\")", artists); // the replacements above found their text
        Write("Looks/critters/rat.tres", artists);

        var (exit, output) = Run();

        Assert.Equal(0, exit);
        Assert.Equal(artists, Read("Looks/critters/rat.tres")); // byte for byte: nothing for Godot to write again
        Assert.DoesNotContain("critters.rat:", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_blocks_sub_resource_is_found_by_the_property_naming_it_and_written_back_with_its_own_id()
    {
        Assert.Equal(0, Run().Exit);
        var artists = ArtistsRat();
        // Another id for the frame, as a hand or another tool would give it.
        Write(
            "Looks/critters/rat.tres",
            artists.Replace("rat_badge_frame", "Resource_x7k2p", StringComparison.Ordinal)
        );

        Assert.Equal(0, Run().Exit);

        Assert.Equal(artists, Read("Looks/critters/rat.tres"));
    }

    [Fact]
    public void A_value_the_data_writes_in_a_block_is_the_datas_whatever_the_artist_set()
    {
        Assert.Equal(0, Run().Exit);
        Write("Looks/critters/rat.tres", ArtistsRat());

        var (exit, _) = RunWith(
            Data.Replace("icon: critters/rat.png", "icon: critters/rat.png, frame: { edge: critters/rat.png }")
        );

        Assert.Equal(0, exit);
        var rat = Read("Looks/critters/rat.tres");
        Assert.DoesNotContain("edge.png", rat);
        Assert.Contains("\"Edge\": \"data.yaml:", rat);
    }

    [Fact]
    public void A_block_gone_from_the_data_is_dropped_said_and_its_classes_removed()
    {
        Assert.Equal(0, Run().Exit);

        // Both sections' `badge` become a `frame` block of their own.
        var (exit, output) = RunWith(
            Data.Replace(
                    "badge: { icon: texture, label: text, frame: { edge: texture } }",
                    "frame: { edge: texture }",
                    StringComparison.Ordinal
                )
                .Replace(", badge: { label: Chief, icon: critters/rat.png }", "", StringComparison.Ordinal)
                .Replace(
                    "look_schema: { badge: { motto: text } }",
                    "look_schema: { motto: text }",
                    StringComparison.Ordinal
                )
                .Replace(", badge: { label: Elder, motto: Swamp }", ", motto: Swamp", StringComparison.Ordinal)
                .Replace(", badge: { label: P }", "", StringComparison.Ordinal)
        );

        Assert.Equal(0, exit);
        Assert.Contains("warning: Looks/critters/rat.tres: `Badge` dropped: no slot is named so any more\n", output);
        var rat = Read("Looks/critters/rat.tres");
        Assert.DoesNotContain("rat_badge", rat, StringComparison.Ordinal);
        Assert.Contains("[sub_resource type=\"Resource\" id=\"rat_frame\"]", rat);
        Assert.Contains(
            "Looks/Generated/GoblinShamanBadgeLook.cs: removed, no section or entry has that class any more\n",
            output
        );
        Assert.Contains("Looks/Generated/BadgeLook.cs: removed, no section or entry has that class any more\n", output);
        Assert.False(Exists("Looks/Generated/BadgeLook.cs"));
        Assert.True(Exists("Looks/Generated/FrameLook.cs"));
    }

    [Fact]
    public void A_block_become_an_asset_slot_is_dropped_said_the_slot_left_to_the_artist()
    {
        Assert.Equal(0, Run().Exit);

        // Both sections' `badge` become a texture; the shaman's additions go with its block.
        var (exit, output) = RunWith(
            Data.Replace(
                    "badge: { icon: texture, label: text, frame: { edge: texture } }",
                    "badge: texture",
                    StringComparison.Ordinal
                )
                .Replace(", badge: { label: Chief, icon: critters/rat.png }", "", StringComparison.Ordinal)
                .Replace(
                    "look_schema: { badge: { motto: text } }",
                    "look_schema: { motto: text }",
                    StringComparison.Ordinal
                )
                .Replace(", badge: { label: Elder, motto: Swamp }", ", motto: Swamp", StringComparison.Ordinal)
                .Replace(", badge: { label: P }", "", StringComparison.Ordinal)
        );

        Assert.Equal(0, exit);
        Assert.Contains("warning: Looks/critters/rat.tres: `Badge` was a block: dropped, the slot unset\n", output);
        var rat = Read("Looks/critters/rat.tres");
        Assert.DoesNotContain("Badge", rat, StringComparison.Ordinal);
        Assert.DoesNotContain("sub_resource", rat, StringComparison.Ordinal);
        Assert.DoesNotContain("BadgeLook.cs", rat, StringComparison.Ordinal);
        Assert.Contains("  critters.rat: badge\n", output);
    }

    [Fact]
    public void A_shared_blocks_class_and_the_classes_of_the_blocks_in_it_name_every_place_they_serve()
    {
        Assert.Equal(0, Run().Exit);

        Assert.Contains(
            "/// <c>critters.look_schema.badge.frame</c> and <c>templates.look_schema.badge.frame</c>.\n",
            Read("Looks/Generated/FrameLook.cs")
        );
    }

    [Fact]
    public void Nothing_is_written_again_when_nothing_changed()
    {
        Assert.Equal(0, Run().Exit);

        var (exit, output) = Run();

        Assert.Equal(0, exit);
        Assert.DoesNotContain(": written", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_block_of_the_same_key_with_other_slots_is_named_with_its_section_said()
    {
        var (exit, output) = RunWith(
            Data.Replace(
                "{ name: text, badge: { icon: texture, label: text, frame: { edge: texture } } }",
                "{ name: text, badge: { label: text } }"
            )
        );

        Assert.Equal(0, exit);
        Assert.Contains(
            "warning: templates.look_schema.badge: `BadgeLook` was taken, its class named `TemplateBadgeLook`\n",
            output
        );
        Assert.Contains(
            "public TemplateBadgeLook Badge { get; set; } = new();",
            Read("Looks/Generated/TemplateLook.cs")
        );
    }

    [Fact]
    public void A_slot_in_a_block_Godot_would_refuse_writes_nothing_naming_its_path()
    {
        var (exit, output) = RunWith(
            Data.Replace(
                "frame: { edge: texture } }\n  types:\n    rat",
                "frame: { edge: texture, free: texture } }\n  types:\n    rat",
                StringComparison.Ordinal
            )
        );

        Assert.Equal(1, exit);
        Assert.Contains(
            "`critters.look_schema.badge.frame.free` (at data.yaml:5) would be `Free`, which every Godot resource has: rename the slot.\n",
            output
        );
        Assert.EndsWith("Nothing was written.\n", output);
    }

    [Fact]
    public void A_value_in_a_block_its_slot_cant_take_writes_nothing_naming_its_path()
    {
        Write("art/critters/rat.tscn", "");

        var (exit, output) = RunWith(
            Data.Replace(
                "icon: critters/rat.png }",
                "icon: critters/rat.png, frame: { edge: critters/rat.tscn } }",
                StringComparison.Ordinal
            )
        );

        Assert.Equal(1, exit);
        Assert.Contains(
            "`critters.rat.look.badge.frame.edge` (at data.yaml:8) is `critters/rat.tscn`: a texture is an image Godot imports as a texture",
            output
        );
    }

    [Fact]
    public void Two_blocks_whose_sub_resources_would_share_an_id_write_nothing()
    {
        var (exit, output) = RunWith(
            Data.Replace("    name: text\n    badge:", "    name: text\n    badge_frame: { edge: texture }\n    badge:")
        );

        Assert.Equal(1, exit);
        Assert.Contains(
            "`critters.rat`'s blocks would have two sub-resources `rat_badge_frame`, `badge.frame` one of them: rename a block.\n",
            output
        );
    }
}
