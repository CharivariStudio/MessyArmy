using Loum.Authoring;
using Loum.Presentation.Looks;

namespace Loum.Tests.Presentation;

/// <summary>
/// <c>looks</c> (decision 504): the data's looks written as a Godot project uses them, a class per section with a typed
/// property per slot and one per entry adding slots, a <c>.tres</c> per entry holding the data's values and their
/// sources and keeping the artist's slots, and the service; written only when its text changes, a look gone removed,
/// nothing written when one can't be made.
/// </summary>
public sealed class LookCommandTests : IDisposable
{
    private static readonly LookTarget Target = new(
        "Looks",
        "Game.Looks",
        "GameLooks",
        new LookSounds("global::Game.SoundKey", "global::Game.Sounds.All")
    );

    // Every type of slot on critters, an entry adding slots of its own, and a section with one slot.
    private const string Data = """
        sim: { ticks_per_second: 20 }
        critters:
          look_schema:
            name: text
            tint: color
            scale: number
            icon: texture
            body: animation
            cry: sound
            prefab: prefab
          types:
            rat:
              look:
                name: Rat
                tint: "#5A8C3C"
                scale: 1.5
                icon: critters/rat.png
                prefab: critters/rat.tscn
            goblin_shaman:
              look_schema: { title: text, aura: animation }
              look: { name: "Goblin \"shaman\" \\ of the\nswamp", tint: "#000000", scale: 0, title: Elder }
        templates:
          look_schema: { name: text }
          types:
            plain: { look: { name: Plain } }
        """;

    private readonly string _project = Directory.CreateTempSubdirectory("loum-looks-").FullName;

    public LookCommandTests()
    {
        _ = Directory.CreateDirectory(Path.Combine(_project, "data"));
        _ = Directory.CreateDirectory(Path.Combine(_project, "art", "critters"));
        Write("data/data.yaml", Data);
        Write("art/critters/rat.png", "");
        Write("art/critters/rat.tscn", "");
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

    private (int Exit, string Output) Run(
        LookTarget? target = null,
        Action<string, string>? replace = null,
        bool stale = false
    )
    {
        using var output = new StringWriter();
        var exit = LookCommand.Run(
            [Path.Combine(_project, "data")],
            LoumGame.Definition,
            "art",
            target ?? Target,
            _project,
            output,
            stale,
            replace
        );
        return (exit, output.ToString().ReplaceLineEndings("\n"));
    }

    private (int Exit, string Output) RunWith(string data, LookTarget? target = null)
    {
        Write("data/data.yaml", data);
        return Run(target);
    }

    [Fact]
    public void A_jobs_look_is_written_as_any_sections_its_name_description_and_icon()
    {
        // Decision 512: Loum's `jobs:` section, each job's look the UI's: its name, description and icon.
        var (exit, output) = RunWith(
            Data
                + """

                jobs:
                  look_schema: { name: text, description: text, icon: texture }
                  layers: [ task ]
                  types:
                    dig: { layer: task, look: { name: Dig, description: "Dig a hole.", icon: critters/rat.png } }
                """
        );

        Assert.True(exit == 0, output);
        Assert.Contains("public partial class JobLook", Read("Looks/Generated/JobLook.cs"), StringComparison.Ordinal);
        Assert.Contains("Dig a hole.", Read("Looks/jobs/dig.tres"), StringComparison.Ordinal);
        Assert.Contains(
            "EntryKey<global::Loum.Authoring.JobEntry>",
            Read("Looks/Generated/GameLooks.g.cs"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public Task A_sections_class_has_a_typed_property_per_slot()
    {
        Assert.Equal(0, Run().Exit);

        return Verify(Read("Looks/Generated/CritterLook.cs"), extension: "cs");
    }

    // Decision 518: the kit's spawner reads a look's scene through IPrefabLook, so each class declaring the look's own
    // `prefab` implements it, an entry's adding it too; a scene slot of another name, a `prefab` of another kind, or a
    // block's `prefab`, a look visual, is no look's own prefab.
    [Fact]
    public void A_class_declaring_the_looks_own_prefab_is_a_prefab_look_and_no_other()
    {
        var (exit, output) = RunWith(
            """
            sim: { ticks_per_second: 20 }
            critters:
              look_schema: { name: text, prefab: prefab, badge: { prefab: prefab }, frame: { edge: texture } }
              types:
                rat:
                  look_schema: { frame: { prefab: prefab } }
                  look: { name: Rat }
            templates:
              look_schema: { name: text, scaffold: prefab }
              types:
                plain: { look: { name: Plain } }
                tent:
                  look_schema: { prefab: prefab }
                  look: { name: Tent }
            probes:
              look_schema: { prefab: texture }
              types:
                lens: {}
            """
        );

        Assert.True(exit == 0, output);
        Assert.Contains(
            "public partial class CritterLook : global::Godot.Resource, global::Loum.GodotKit.IPrefabLook\n",
            Read("Looks/Generated/CritterLook.cs"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "public sealed partial class TentLook : TemplateLook, global::Loum.GodotKit.IPrefabLook\n",
            Read("Looks/Generated/TentLook.cs"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "public global::Godot.PackedScene? Prefab { get; set; }",
            Read("Looks/Generated/TentLook.cs"),
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("IPrefabLook", Read("Looks/Generated/TemplateLook.cs"), StringComparison.Ordinal);
        Assert.Contains(
            "public global::Godot.Texture2D? Prefab { get; set; }",
            Read("Looks/Generated/ProbeLook.cs"),
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("IPrefabLook", Read("Looks/Generated/ProbeLook.cs"), StringComparison.Ordinal);
        Assert.Contains(
            "public global::Godot.PackedScene? Prefab { get; set; }",
            Read("Looks/Generated/BadgeLook.cs"),
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("IPrefabLook", Read("Looks/Generated/BadgeLook.cs"), StringComparison.Ordinal);
        Assert.Contains(
            "public global::Godot.PackedScene? Prefab { get; set; }",
            Read("Looks/Generated/RatFrameLook.cs"),
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("IPrefabLook", Read("Looks/Generated/RatFrameLook.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public Task An_entry_adding_slots_gets_a_class_deriving_its_sections()
    {
        Assert.Equal(0, Run().Exit);

        return Verify(Read("Looks/Generated/GoblinShamanLook.cs"), extension: "cs");
    }

    [Fact]
    public Task The_service_gives_each_sections_look_by_the_bakes_handle()
    {
        Assert.Equal(0, Run().Exit);

        return Verify(Read("Looks/Generated/GameLooks.g.cs"), extension: "cs");
    }

    [Fact]
    public Task An_entrys_tres_holds_the_datas_values_with_their_sources()
    {
        Assert.Equal(0, Run().Exit);

        return Verify(Read("Looks/critters/rat.tres"), extension: "tres");
    }

    [Fact]
    public Task An_entry_with_its_own_class_has_its_slots_first_and_its_text_escaped_as_Godot_does()
    {
        Assert.Equal(0, Run().Exit);

        return Verify(Read("Looks/critters/goblin_shaman.tres"), extension: "tres");
    }

    [Fact]
    public void Every_section_and_entry_is_written_said_with_a_line_each()
    {
        var (exit, output) = Run();

        Assert.Equal(0, exit);
        foreach (
            var file in new[]
            {
                "Generated/CritterLook.cs",
                "Generated/GoblinShamanLook.cs",
                "Generated/TemplateLook.cs",
                "Generated/GameLooks.g.cs",
                "critters/rat.tres",
                "critters/goblin_shaman.tres",
                "templates/plain.tres",
            }
        )
        {
            Assert.Contains($"Looks/{file}: written\n", output);
        }
        Assert.EndsWith("2 section(s), 3 look(s): 7 file(s) written, 0 unchanged.\n", output);
    }

    [Fact]
    public void Nothing_is_written_again_when_nothing_changed()
    {
        Assert.Equal(0, Run().Exit);
        var replaced = 0;

        var (exit, output) = Run(replace: (_, _) => replaced++);

        Assert.Equal(0, exit);
        Assert.Equal(0, replaced);
        Assert.DoesNotContain(": written", output, StringComparison.Ordinal);
        Assert.EndsWith("2 section(s), 3 look(s): 0 file(s) written, 7 unchanged.\n", output);
    }

    [Fact]
    public void The_artists_to_do_is_every_asset_slot_set_nowhere()
    {
        var output = Run().Output;

        Assert.Contains(
            "The artist's to-do (2), asset slots set neither in the data nor in Godot:\n  critters.goblin_shaman: aura, icon, body, cry, prefab\n  critters.rat: body, cry\n",
            output
        );
    }

    private ArtistToDo? ToDo() =>
        LookCommand.ToDo(Path.Combine(_project, "data"), LoumGame.Definition, "art", Target, _project);

    // Every file under the project, by its path from it, and its bytes.
    private SortedDictionary<string, string> Files()
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(_project, "*", SearchOption.AllDirectories))
            files.Add(Path.GetRelativePath(_project, file), Convert.ToHexString(File.ReadAllBytes(file)));
        return files;
    }

    [Fact]
    public void The_artists_to_do_is_read_without_writing_anything()
    {
        Assert.Equal(0, Run().Exit);
        File.Delete(Path.Combine(_project, "Looks", "critters", "rat.tres"));
        Write("Looks/critters/goblin_shaman.tres", "[gd_scene format=3]\n");
        var before = Files();
        var folders = Directory.GetDirectories(_project, "*", SearchOption.AllDirectories);

        Assert.NotNull(ToDo());

        Assert.Equal(before, Files());
        Assert.Equal(folders, Directory.GetDirectories(_project, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void The_artists_to_do_is_what_writing_the_looks_says()
    {
        Assert.Equal(0, Run().Exit);
        Write("Looks/critters/rat.tres", ArtistsRat.Replace("CryKey = \"sfx/squeak\"\n", "", StringComparison.Ordinal));

        var toDo = ToDo();
        var (exit, output) = Run();

        Assert.Equal(0, exit);
        Assert.NotNull(toDo);
        Assert.Equal(["critters.goblin_shaman: aura, icon, body, cry, prefab", "critters.rat: cry"], toDo.Lines);
        Assert.Empty(toDo.Notes);
        Assert.Contains(
            $"The artist's to-do (2), asset slots set neither in the data nor in Godot:\n  {string.Join("\n  ", toDo.Lines)}\n",
            output
        );
    }

    [Fact]
    public void A_look_not_written_yet_has_every_asset_slot_the_data_leaves_out_to_do()
    {
        _ = Directory.CreateDirectory(Path.Combine(_project, "Looks"));

        var toDo = ToDo();

        Assert.NotNull(toDo);
        Assert.Equal(["critters.goblin_shaman: aura, icon, body, cry, prefab", "critters.rat: body, cry"], toDo.Lines);
        Assert.Empty(toDo.Notes);
    }

    [Fact]
    public void A_tres_that_cant_be_read_is_a_note_of_the_artists_to_do_the_others_listed()
    {
        Assert.Equal(0, Run().Exit);
        Write("Looks/critters/rat.tres", "[gd_scene format=3]\n");

        var toDo = ToDo();

        Assert.NotNull(toDo);
        Assert.Equal(["critters.goblin_shaman: aura, icon, body, cry, prefab"], toDo.Lines);
        Assert.Equal(
            [
                "`Looks/critters/rat.tres` can't be read (line 1: `[gd_scene]` isn't where a Godot resource's sections go, or isn't one): fix it in Godot, or delete it to write it anew.",
            ],
            toDo.Notes
        );
    }

    [Fact]
    public void A_section_whose_looks_cant_be_written_is_a_note_of_the_artists_to_do()
    {
        Assert.Equal(0, Run().Exit);
        Write("data/data.yaml", Data.Replace("prefab: prefab\n", "prefab: prefab\n    free: texture\n"));

        var toDo = ToDo();

        Assert.NotNull(toDo);
        Assert.Empty(toDo.Lines);
        var note = Assert.Single(toDo.Notes);
        Assert.Contains("`critters.look_schema.free`", note, StringComparison.Ordinal);
    }

    [Fact]
    public void There_is_no_artists_to_do_before_any_look_is_written()
    {
        Assert.Null(ToDo());
        Assert.False(Directory.Exists(Path.Combine(_project, "Looks")));
    }

    [Fact]
    public void There_is_no_artists_to_do_for_data_with_errors()
    {
        Assert.Equal(0, Run().Exit);
        Assert.NotNull(ToDo());
        Write("data/data.yaml", Data.Replace("name: Rat", "name: Rat, tint: red"));

        Assert.Null(ToDo());
    }

    [Fact]
    public void A_value_writing_the_looks_refuses_is_a_note_of_the_artists_to_do()
    {
        Assert.Equal(0, Run().Exit);
        Write("data/data.yaml", Data.Replace("prefab: critters/rat.tscn", "prefab: critters/rat.png"));

        var toDo = ToDo();

        Assert.NotNull(toDo);
        var note = Assert.Single(toDo.Notes);
        Assert.StartsWith("`critters.rat.look.prefab` (at data.yaml:", note, StringComparison.Ordinal);
    }

    // As Godot writes the file once the artist set the body, inline, the cry's key and the shaman's icon, with uids.
    private const string ArtistsRat = """
        [gd_resource type="Resource" script_class="CritterLook" format=3 uid="uid://b2x"]

        [ext_resource type="Texture2D" uid="uid://c1" path="res://art/critters/rat.png" id="1_icon"]
        [ext_resource type="PackedScene" path="res://art/critters/rat.tscn" id="2_prefab"]
        [ext_resource type="Script" uid="uid://c3" path="res://Looks/Generated/CritterLook.cs" id="3_script"]
        [ext_resource type="Texture2D" path="res://art/frame.png" id="4_k2j9a"]

        [sub_resource type="AtlasTexture" id="AtlasTexture_a1"]
        atlas = ExtResource("4_k2j9a")

        [sub_resource type="SpriteFrames" id="SpriteFrames_b2"]
        animations = [{
        "frames": [{
        "duration": 1.0,
        "texture": SubResource("AtlasTexture_a1")
        }],
        "loop": true,
        "name": &"default",
        "speed": 5.0
        }]

        [resource]
        resource_name = "The rat"
        script = ExtResource("3_script")
        Name = "Rat"
        Tint = Color(0.3529412, 0.54901963, 0.23529412, 1)
        Scale = 1.5
        Icon = ExtResource("1_icon")
        Body = SubResource("SpriteFrames_b2")
        CryKey = "sfx/squeak"
        Prefab = ExtResource("2_prefab")
        metadata/_loum_data = {
        "Icon": "data.yaml:17",
        "Name": "data.yaml:14",
        "Prefab": "data.yaml:18",
        "Scale": "data.yaml:16",
        "Tint": "data.yaml:15"
        }
        metadata/note = "kept"

        """;

    [Fact]
    public void An_artists_slots_and_what_they_name_are_kept_across_a_rewrite_as_Godot_wrote_them()
    {
        Assert.Equal(0, Run().Exit);
        Write("Looks/critters/rat.tres", ArtistsRat);

        var (exit, output) = Run();

        Assert.Equal(0, exit);
        Assert.Equal(ArtistsRat, Read("Looks/critters/rat.tres")); // byte for byte: nothing for Godot to write again
        Assert.DoesNotContain("critters.rat:", output, StringComparison.Ordinal); // its slots all set
    }

    [Fact]
    public void A_slot_the_data_writes_is_the_datas_whatever_the_artist_set()
    {
        Assert.Equal(0, Run().Exit);
        // The artist's icon on the shaman, then the data writes one.
        var shaman = Read("Looks/critters/goblin_shaman.tres")
            .Replace(
                "[ext_resource type=\"Script\"",
                "[ext_resource type=\"Texture2D\" path=\"res://art/mine.png\" id=\"9_mine\"]\n[ext_resource type=\"Script\"",
                StringComparison.Ordinal
            )
            .Replace("Tint = ", "Icon = ExtResource(\"9_mine\")\nTint = ", StringComparison.Ordinal);
        Write("Looks/critters/goblin_shaman.tres", shaman);
        Assert.Equal(0, Run().Exit);
        Assert.Contains("Icon = ExtResource(\"9_mine\")", Read("Looks/critters/goblin_shaman.tres"));

        var (exit, _) = RunWith(Data.Replace("title: Elder }", "title: Elder, icon: critters/rat.png }"));

        Assert.Equal(0, exit);
        var written = Read("Looks/critters/goblin_shaman.tres");
        Assert.Contains("[ext_resource type=\"Texture2D\" path=\"res://art/critters/rat.png\" id=\"", written);
        Assert.DoesNotContain("mine.png", written);
        Assert.Contains("\"Icon\": \"data.yaml:", written);
    }

    [Fact]
    public void A_slot_the_data_no_longer_writes_is_unset_for_the_artist()
    {
        Assert.Equal(0, Run().Exit);

        var (exit, output) = RunWith(Data.Replace("        icon: critters/rat.png\n", ""));

        Assert.Equal(0, exit);
        var rat = Read("Looks/critters/rat.tres");
        Assert.DoesNotContain("Icon", rat);
        Assert.DoesNotContain("rat.png", rat);
        Assert.Contains("  critters.rat: icon, body, cry\n", output);
    }

    [Fact]
    public void An_entry_gone_from_the_data_has_its_tres_removed_said()
    {
        Assert.Equal(0, Run().Exit);
        Write("Looks/gone/thing.tres", ArtistsRat);
        Write("Looks/critters/notes.txt", "an artist's file: never touched");

        var (exit, output) = RunWith(Data.Replace("types:\n    plain: { look: { name: Plain } }", "types: {}"));

        Assert.Equal(0, exit);
        Assert.False(Exists("Looks/templates/plain.tres"));
        Assert.False(Directory.Exists(Path.Combine(_project, "Looks", "templates")));
        Assert.False(Directory.Exists(Path.Combine(_project, "Looks", "gone")));
        Assert.True(Exists("Looks/critters/notes.txt"));
        Assert.Contains(
            "Looks/templates/plain.tres: removed, `templates.plain` is in the data's looks no more\n",
            output
        );
        Assert.Contains("Looks/gone/thing.tres: removed, `gone.thing` is in the data's looks no more\n", output);
        Assert.EndsWith(", 2 removed.\n", output);
    }

    [Fact]
    public void A_class_no_section_or_entry_has_any_more_is_removed_with_its_uid()
    {
        Assert.Equal(0, Run().Exit);
        Write("Looks/Generated/GoblinShamanLook.cs.uid", "uid://x");

        var (exit, output) = RunWith(
            Data.Replace("      look_schema: { title: text, aura: animation }\n", "").Replace(", title: Elder", "")
        );

        Assert.Equal(0, exit);
        Assert.False(Exists("Looks/Generated/GoblinShamanLook.cs"));
        Assert.False(Exists("Looks/Generated/GoblinShamanLook.cs.uid"));
        Assert.Contains(
            "Looks/Generated/GoblinShamanLook.cs: removed, no section or entry has that class any more\n",
            output
        );
        Assert.Contains("script_class=\"CritterLook\"", Read("Looks/critters/goblin_shaman.tres"));
    }

    [Fact]
    public void A_property_no_slot_has_any_more_is_dropped_said()
    {
        Assert.Equal(0, Run().Exit);
        Write(
            "Looks/templates/plain.tres",
            Read("Looks/templates/plain.tres").Replace("Name = ", "Old = 3\nName = ", StringComparison.Ordinal)
        );

        var (exit, output) = Run();

        Assert.Equal(0, exit);
        Assert.DoesNotContain("Old", Read("Looks/templates/plain.tres"));
        Assert.Contains("warning: Looks/templates/plain.tres: `Old` dropped: no slot is named so any more\n", output);
    }

    [Theory]
    [InlineData("free: texture", "would be `Free`, which every Godot resource has")]
    [InlineData("script: texture", "would be `Script`, which every Godot resource has")]
    [InlineData("template_look: texture", "would be `TemplateLook`, its own class's name")]
    [InlineData("cry: sound, cry_key: texture", "would be `CryKey`, which another slot is")]
    public void A_slot_Godot_or_CSharp_would_refuse_writes_nothing(string schema, string said)
    {
        var slot = schema.Split(", ")[^1].Split(':')[0];

        var (exit, output) = RunWith(
            $"sim: {{ ticks_per_second: 20 }}\ntemplates:\n  look_schema: {{ {schema} }}\n  types:\n    plain: {{}}\n"
        );

        Assert.Equal(1, exit);
        Assert.Contains($"`templates.look_schema.{slot}` (at data.yaml:3) {said}: rename the slot.\n", output);
        Assert.EndsWith("Nothing was written.\n", output);
        Assert.False(Directory.Exists(Path.Combine(_project, "Looks")));
    }

    [Fact]
    public void A_slot_not_snake_case_names_no_property_and_writes_nothing()
    {
        var (exit, output) = RunWith(
            "sim: { ticks_per_second: 20 }\ntemplates:\n  look_schema: { Big-Icon: texture }\n  types:\n    plain: {}\n"
        );

        Assert.Equal(1, exit);
        Assert.Contains(
            "`templates.look_schema.Big-Icon` (at data.yaml:3) can't name a property: `Big-Icon` isn't snake_case: write `big_icon` (lowercase letters, digits and single `_`, starting with a letter).\n",
            output
        );
        Assert.EndsWith("Nothing was written.\n", output);
    }

    [Fact]
    public void A_sound_written_in_the_data_writes_nothing()
    {
        Write("art/critters/rat.ogg", "");

        var (exit, output) = RunWith(Data.Replace("scale: 1.5\n", "scale: 1.5\n        cry: critters/rat.ogg\n"));

        Assert.Equal(1, exit);
        Assert.Contains(
            "`critters.rat.look.cry` (at data.yaml:17) is a sound written in the data: no key of the game's sounds stands for a file yet, so leave the slot to the artist, set in Godot (decision 504).\n",
            output
        );
        Assert.EndsWith("Nothing was written.\n", output);
    }

    [Fact]
    public void An_asset_of_another_kind_than_its_slot_writes_nothing()
    {
        var (exit, output) = RunWith(Data.Replace("prefab: critters/rat.tscn", "prefab: critters/rat.png"));

        Assert.Equal(1, exit);
        Assert.Contains(
            "`critters.rat.look.prefab` (at data.yaml:18) is `critters/rat.png`: a prefab is a scene, `.tscn` or `.scn` (.tscn, .scn).\n",
            output
        );
    }

    [Fact]
    public void A_sound_slot_needs_the_games_sound_keys()
    {
        var (exit, output) = Run(Target with { Sounds = null });

        Assert.Equal(1, exit);
        Assert.Contains(
            "`critters.look_schema.cry` (at data.yaml:9) would be a sound, and the game names no sound keys for its looks: rename the slot.\n",
            output
        );
    }

    [Fact]
    public void An_entrys_class_another_has_already_is_named_with_its_section_said()
    {
        var (exit, output) = RunWith(
            Data.Replace(
                "    rat:\n",
                "    template:\n      look_schema: { motto: text }\n      look: { name: T, tint: \"#000000\", scale: 1, motto: M }\n    rat:\n"
            )
        );

        Assert.Equal(0, exit);
        Assert.Contains(
            "warning: critters.template: `TemplateLook` was taken, its class named `TemplateCritterLook`\n",
            output
        );
        Assert.Contains(
            "public sealed partial class TemplateCritterLook : CritterLook",
            Read("Looks/Generated/TemplateCritterLook.cs")
        );
        Assert.Contains(
            "public partial class TemplateLook : global::Godot.Resource",
            Read("Looks/Generated/TemplateLook.cs")
        );
    }

    [Fact]
    public void Data_with_errors_writes_nothing()
    {
        var (exit, output) = RunWith(Data.Replace("name: Rat", "name: Rat, tint: red"));

        Assert.Equal(1, exit);
        Assert.StartsWith("The data has errors, so no look was written: fix them first (`check`).\n", output);
        Assert.False(Directory.Exists(Path.Combine(_project, "Looks")));
    }

    [Fact]
    public void A_tres_that_cant_be_read_writes_nothing_naming_it()
    {
        Write("Looks/critters/rat.tres", "[gd_scene format=3]\n");

        var (exit, output) = Run();

        Assert.Equal(1, exit);
        Assert.Contains(
            "`Looks/critters/rat.tres` can't be read (line 1: `[gd_scene]` isn't where a Godot resource's sections go, or isn't one): fix it in Godot, or delete it to write it anew.\n",
            output
        );
        Assert.Equal("[gd_scene format=3]\n", Read("Looks/critters/rat.tres"));
    }

    [Fact]
    public void A_tres_naming_a_resource_it_doesnt_have_writes_nothing()
    {
        Assert.Equal(0, Run().Exit);
        Write(
            "Looks/critters/goblin_shaman.tres",
            Read("Looks/critters/goblin_shaman.tres")
                .Replace("Tint = ", "Body = SubResource(\"none\")\nTint = ", StringComparison.Ordinal)
        );

        var (exit, output) = Run();

        Assert.Equal(1, exit);
        Assert.Contains("it names `SubResource(\"none\")`, which it doesn't have", output);
    }

    [Fact]
    public void A_file_that_cant_be_written_is_said_and_the_rest_written()
    {
        var (exit, output) = Run(
            replace: (from, to) =>
            {
                if (to.EndsWith("plain.tres", StringComparison.Ordinal))
                    throw new IOException($"disk full writing {from}");
                File.Move(from, to, overwrite: true);
            }
        );

        Assert.Equal(1, exit);
        Assert.Contains(
            "`Looks/templates/plain.tres` couldn't be written (disk full writing Looks/templates/plain.tres), so it's as it was.\n",
            output
        );
        Assert.True(Exists("Looks/critters/rat.tres"));
        Assert.EndsWith("; some couldn't be, said above.\n", output);
    }

    [Fact]
    public void A_run_without_its_folder_says_its_usage()
    {
        using var usage = new StringWriter();

        Assert.Equal(1, LookCommand.Run([], LoumGame.Definition, "art", Target, usage));
        Assert.Equal("usage: looks <data folder>", usage.ToString().TrimEnd());
    }

    [Fact]
    public void A_data_folder_that_isnt_one_is_said()
    {
        using var missing = new StringWriter();
        var nowhere = Path.Combine(_project, "nowhere");

        Assert.Equal(1, LookCommand.Run([nowhere], LoumGame.Definition, "art", Target, _project, missing, false, null));
        Assert.Equal($"`{nowhere}` isn't a folder: looks <data folder>", missing.ToString().TrimEnd());
    }

    [Fact]
    public void A_program_built_from_other_sources_says_so_first()
    {
        Assert.StartsWith("warning: this program was built from other sources", Run(stale: true).Output);
    }

    [Fact]
    public void Looks_gone_that_cant_all_be_read_are_none_removed_said()
    {
        if (OperatingSystem.IsWindows() || Environment.UserName == "root")
            return; // Unix modes, and a user they bind
        Assert.Equal(0, Run().Exit);
        Write("Looks/gone/a.tres", ArtistsRat);
        Write("Looks/gone/b.tres", ArtistsRat);
        var unreadable = Path.Combine(_project, "Looks", "gone", "b.tres");
        File.SetUnixFileMode(unreadable, UnixFileMode.None);
        try
        {
            var (exit, output) = Run();

            Assert.Equal(1, exit);
            Assert.Contains("`Looks` couldn't be read for the looks gone (", output);
            Assert.Contains("): none was removed.\n", output);
            Assert.True(Exists("Looks/gone/a.tres"));
            Assert.DoesNotContain(": removed", output, StringComparison.Ordinal);
        }
        finally
        {
            File.SetUnixFileMode(unreadable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    [Fact]
    public void An_artists_own_resources_beside_the_looks_are_never_removed()
    {
        Assert.Equal(0, Run().Exit);
        const string Atlas = "[gd_resource type=\"AtlasTexture\" format=3]\n\n[resource]\n";
        Write("Looks/critters/rat_icon.tres", Atlas);
        Write("Looks/gone/frames.tres", Atlas);

        var (exit, output) = RunWith(Data.Replace("types:\n    plain: { look: { name: Plain } }", "types: {}"));

        Assert.Equal(0, exit);
        Assert.Equal(Atlas, Read("Looks/critters/rat_icon.tres"));
        Assert.Equal(Atlas, Read("Looks/gone/frames.tres"));
        Assert.Contains("Looks/templates/plain.tres: removed", output);
        Assert.DoesNotContain("rat_icon", output, StringComparison.Ordinal);
        Assert.DoesNotContain("frames", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_slots_naming_one_file_share_its_external_resource_as_Godot_has_them()
    {
        var data = Data.Replace("    body: animation\n", "    body: animation\n    portrait: texture\n")
            .Replace("icon: critters/rat.png\n", "icon: critters/rat.png\n        portrait: critters/rat.png\n");
        Assert.Equal(0, RunWith(data).Exit);

        var rat = Read("Looks/critters/rat.tres");
        var (exit, output) = Run();

        Assert.Equal(1, rat.Split("path=\"res://art/critters/rat.png\"").Length - 1);
        Assert.Contains("Icon = ExtResource(\"1_icon\")\n", rat);
        Assert.Contains("Portrait = ExtResource(\"1_icon\")\n", rat);
        Assert.Equal(0, exit);
        Assert.DoesNotContain(": written", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "Templates",
        "`templates`'s list of looks would be `Templates.Templates`, a member every service has or the service itself: rename the section."
    )]
    [InlineData(
        "CritterLook",
        "`critters`'s looks would be `CritterLook`, which another class is: rename the section."
    )]
    public void A_section_whose_names_the_service_takes_writes_nothing(string service, string said)
    {
        var (exit, output) = Run(Target with { Service = service });

        Assert.Equal(1, exit);
        Assert.Contains(said + "\n", output);
        Assert.EndsWith("Nothing was written.\n", output);
    }

    [Fact]
    public void A_stopped_runs_leftovers_are_deleted_and_nothing_else()
    {
        Write("Looks/critters/.rat.tres.0.writing", "");
        Write("Looks/Generated/.CritterLook.cs.1.writing", "");
        Write("Looks/critters/rat.tres", "");
        var old = Path.Combine(_project, "Looks", "critters", ".old.tres.2.writing");
        Write("Looks/critters/.old.tres.2.writing", "");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddMinutes(-5));

        Assert.Equal(2, LookCommand.DeleteLeftovers(Path.Combine(_project, "Looks"), DateTime.UtcNow.AddMinutes(-1)));
        Assert.True(Exists("Looks/critters/rat.tres"));
        Assert.True(File.Exists(old)); // written before the run began: another's
    }

    [Fact]
    public void The_stamp_follows_the_data_and_the_program()
    {
        var data = Path.Combine(_project, "data");
        var program = Path.Combine(_project, "program");
        Write("program", "v1");
        var first = LookCommand.Stamp(data, program);

        Assert.Equal(first, LookCommand.Stamp(data, program));
        Write("data/more.yaml", "templates:\n  types: {}\n");
        var more = LookCommand.Stamp(data, program);
        Assert.NotEqual(first, more);
        File.SetLastWriteTimeUtc(program, DateTime.UtcNow.AddDays(1));
        Assert.NotEqual(more, LookCommand.Stamp(data, program));
        Assert.NotEqual(more, LookCommand.Stamp(data, Path.Combine(_project, "none")));
    }
}
