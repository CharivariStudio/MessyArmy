using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.TestSupport;

namespace Loum.Tests.Save;

/// <summary>
/// What a save holds, by name (decisions 376, 387, 391 to 394 and 398), on a game of its own: its
/// components', its events' and its words' field lists, every stream and reader, and the names that
/// say what a number in a value means. No file yet.
/// </summary>
public sealed class SaveDescriptionTests
{
    private static readonly string Assets = Path.Combine(Path.GetTempPath(), "loum-no-assets"); // never written: no look here has assets

    // Data of this game, which must have no error and no warning.
    private static GameData Load(string text = Beasts.Text)
    {
        var load = GameData.Load([("beasts.yaml", text)], Loum.TestGame.LoumGame.Definition, Assets);
        if (load.Data is null || load.Diagnostics.AsValueEnumerable().Any(static d => d.Severity == Severity.Warning))
        {
            throw new InvalidOperationException(
                load.Diagnostics.AsValueEnumerable()
                    .Where(static d => d.Severity != Severity.New)
                    .Select(static d => d.Message)
                    .JoinToString("\n")
            );
        }
        return load.Data;
    }

    private static readonly GameData Data = Load();

    private static SaveDescription Described(string? text = null)
    {
        using var sim = Beasts.New(text is null ? Data : Load(text));
        return sim.DescribeSave();
    }

    // The game's data with a line changed; a line that isn't there fails the test, never passing with nothing edited.
    private static string Edited(string from, string to)
    {
        Assert.Contains(from, Beasts.Text, StringComparison.Ordinal);
        return Beasts.Text.Replace(from, to, StringComparison.Ordinal);
    }

    private static SavedLayout Component(SaveDescription save, string name) =>
        save.Components.AsValueEnumerable().First(c => c.Name == name);

    // A field's bits' names, whole.
    private static string[] Bits(SaveDescription save, string component, string field = "traits") =>
        Whole(save, Component(save, component).Fields.AsValueEnumerable().First(f => f.Name == field).Bits!); // !: a test names a field of bits

    private static string[] Whole(SaveDescription save, IReadOnlyList<SavedText> names) =>
        [.. names.AsValueEnumerable().Select(n => n.Whole(save.KeyTable))];

    private static string[] EntityNames(SaveDescription save) =>
        [.. save.Entities.AsValueEnumerable().Select(e => e.Name.Whole(save.KeyTable))];

    [Fact]
    public Task The_schema_is_a_snapshot_of_every_field_stream_and_reader()
    {
        using var sim = Beasts.New(Data);

        return Verify(SaveKit.Schema(sim));
    }

    [Fact]
    public void The_codes_words_are_in_the_schema()
    {
        using var sim = Beasts.New(Data);

        var schema = SaveKit.Schema(sim).ReplaceLineEndings("\n").Split('\n');

        Assert.Contains("section clans scope clan", schema); // a section with its scope word
        Assert.Contains("section beasts", schema);
        Assert.Contains("trait stats", schema); // a keyed trait
        Assert.Contains("hook hatch", schema); // a declared event's word
    }

    [Fact]
    public Task Every_name_is_a_snapshot_so_rewording_a_printer_is_read_first()
    {
        using var sim = Beasts.New(Data);

        return Verify(SaveKit.Names(sim));
    }

    [Theory]
    [InlineData("brave: {}", "brave: {}\n    bold: {}")] // a trait
    [InlineData("shaggy: {}", "shaggy: {}\n    zeal: { stats: { value: { start: 1, max: 9 } } }")] // a stat
    [InlineData("uneasy: { from: 0 },", "uneasy: { from: 0 }, tense: { from: 30 },")] // a zone
    [InlineData(
        "- { when: { stat: calm.value, below: 50 }, grants: { include: [ wary ] } }",
        "- { when: { stat: calm.value, below: 50 }, grants: { include: [ wary ] } }\n          - { when: { stat: calm.value, below: 9 }, grants: { include: [ steady ] } }"
    )] // a threshold
    [InlineData("bears:", "boars: { traits: { banner: { color: 1 } } }\n    bears:")] // an entry
    [InlineData(
        "- add: { stat: grit.value, flat: 1 }",
        "- add: { stat: calm.value, flat: 1 }\n          - add: { stat: grit.value, flat: 1 }"
    )] // a line
    public void An_edit_of_the_data_alone_doesnt_change_the_schema(string from, string to)
    {
        using var sim = Beasts.New(Data);
        using var edited = Beasts.New(Load(Edited(from, to)));

        Assert.Equal(SaveKit.Schema(sim), SaveKit.Schema(edited));
    }

    [Fact]
    public void The_same_data_gives_the_same_description()
    {
        Assert.Equal(Whole(Described(Beasts.Text)), Whole(Described(Beasts.Text)));
    }

    // Everything a description says, the entities by name.
    private static string Whole(SaveDescription save)
    {
        var text = new StringBuilder();
        foreach (var layout in save.Components.AsValueEnumerable().Concat(save.Events))
        {
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"{layout.Name} {layout.Kind} {layout.Version} {layout.Size}"
            );
            foreach (var field in layout.Fields)
            {
                text.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"  {field.Name} {field.Kind} {field.Offset} {field.Width} {field.Target} {field.Text?.Whole(save.KeyTable)} [{string.Join("; ", Whole(save, field.Bits ?? []))}]"
                );
            }
        }
        text.AppendJoin("\n", save.Streams).AppendLine();
        text.AppendJoin("\n", save.Readers).AppendLine();
        foreach (var gauge in save.Gauges)
        {
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"{gauge.Stat.Whole(save.KeyTable)} [{string.Join("; ", Whole(save, gauge.Zones))}]"
            );
        }
        text.AppendJoin("\n", Whole(save, save.Effects)).AppendLine();
        foreach (var keys in save.Keys)
        {
            text.AppendLine(
                CultureInfo.InvariantCulture,
                $"{keys.Target} [{string.Join("; ", Whole(save, keys.Keys))}]"
            );
        }
        text.AppendJoin("\n", EntityNames(save)).AppendLine();
        text.AppendJoin("\n", save.Invented).AppendLine();
        foreach (var written in save.Written)
            text.AppendLine(CultureInfo.InvariantCulture, $"{written.Name.Whole(save.KeyTable)} {written.Block}");
        text.AppendJoin("\n", save.KeyTable);
        return text.ToString();
    }

    [Fact]
    public void Every_field_list_is_what_the_runtime_lays_out()
    {
        using var sim = Beasts.New(Data);

        Assert.Empty(SaveKit.Layouts(sim));
    }

    private static readonly SavedField[] NestFields =
    [
        new("Home", SavedKind.Ref, 0, 4, "Loum.TestGame.PlaceEntry"),
        new("Mate", SavedKind.Entity, 8, 8),
        new("Eggs", SavedKind.I32, 16, 4),
        new("Warm", SavedKind.Bool, 20, 1),
    ];

    private static IReadOnlyList<string> ProblemsOf(params SavedField[] fields) =>
        SaveKit.LayoutProblems(new SavedLayout<Nest>("Nest", ComponentKind.State, 1, 24, fields));

    [Fact]
    public void A_list_saying_what_the_struct_is_has_no_problem()
    {
        Assert.Empty(ProblemsOf(NestFields));
    }

    [Fact]
    public void Two_fields_of_a_list_swapped_are_found_though_its_size_is_right()
    {
        var problems = ProblemsOf(
            NestFields[0],
            NestFields[1],
            new SavedField("Warm", SavedKind.Bool, 16, 4),
            new SavedField("Eggs", SavedKind.I32, 20, 1)
        );

        Assert.Equal(
            [
                "Nest: Warm is at 16 for 4, but sets byte 20",
                "Nest: Warm is at 16 for 4, and sets none of them",
                "Nest: Eggs is at 20 for 1, but sets byte 16",
                "Nest: Eggs is at 20 for 1, but sets byte 17",
                "Nest: Eggs is at 20 for 1, but sets byte 18",
                "Nest: Eggs is at 20 for 1, but sets byte 19",
                "Nest: Eggs is at 20 for 1, and sets none of them",
            ],
            problems
        );
    }

    [Fact]
    public void A_field_narrower_on_the_list_than_in_the_struct_is_found()
    {
        var problems = ProblemsOf(
            NestFields[0],
            NestFields[1],
            new SavedField("Eggs", SavedKind.I32, 16, 2),
            NestFields[3]
        );

        Assert.Equal(
            ["Nest: Eggs is at 16 for 2, but sets byte 18", "Nest: Eggs is at 16 for 2, but sets byte 19"],
            problems
        );
    }

    [Fact]
    public void A_field_the_list_leaves_out_is_found()
    {
        Assert.Equal(
            ["Nest: the struct has Warm, its list doesn't"],
            ProblemsOf(NestFields[0], NestFields[1], NestFields[2])
        );
    }

    [Fact]
    public void A_field_the_struct_doesnt_have_is_found()
    {
        Assert.Equal(
            ["Nest: its list has Tail, the struct doesn't", "Nest: the struct has Warm, its list doesn't"],
            ProblemsOf(NestFields[0], NestFields[1], NestFields[2], new SavedField("Tail", SavedKind.Bool, 20, 1))
        );
    }

    [Fact]
    public void A_field_listed_twice_in_place_of_another_is_found()
    {
        Assert.Equal(
            ["Nest: its list has Eggs twice", "Nest: the struct has Warm, its list doesn't"],
            ProblemsOf(NestFields[0], NestFields[1], NestFields[2], NestFields[2])
        );
    }

    [Theory]
    [InlineData(16, 5)] // over its neighbour: a writer copying that wide would overwrite it
    [InlineData(12, 8)] // the wrong place, its range still covering the field
    public void A_field_wider_on_the_list_than_in_the_struct_is_found(int offset, int width)
    {
        var problems = ProblemsOf(
            NestFields[0],
            NestFields[1],
            new SavedField("Eggs", SavedKind.I32, offset, width),
            NestFields[3]
        );

        Assert.Equal([$"Nest: Eggs is at {offset} for {width}, but holds 4 bytes"], problems);
    }

    [Fact]
    public void A_field_listed_as_another_kind_is_found()
    {
        var problems = ProblemsOf(
            NestFields[0],
            NestFields[1],
            new SavedField("Eggs", SavedKind.U32, 16, 4),
            NestFields[3]
        );

        Assert.Equal(["Nest: Eggs is listed as U32, but is I32"], problems);
    }

    [Fact]
    public void A_Ref_listed_as_pointing_elsewhere_is_found()
    {
        var problems = ProblemsOf(
            new SavedField("Home", SavedKind.Ref, 0, 4, "Loum.TestGame.BeastEntry"),
            NestFields[1],
            NestFields[2],
            NestFields[3]
        );

        Assert.Equal(
            ["Nest: Home points at Loum.TestGame.PlaceEntry, its list says Loum.TestGame.BeastEntry"],
            problems
        );
    }

    [Theory]
    [InlineData("Loum::TestGame::Nest")]
    [InlineData("Loum::TestGame::Pace")]
    [InlineData("Loum::TestGame::Banner")]
    [InlineData("Loum::TestGame::Scent")]
    [InlineData("Loum::Core::SimState")]
    [InlineData("Loum::Core::SimId")]
    [InlineData("Loum::Core::Stacks")]
    [InlineData("Loum::Ecs::StatValue")]
    [InlineData("Loum::Ecs::StatAcc")]
    [InlineData("Loum::Ecs::StatEvery")]
    [InlineData("Loum::Ecs::StatsDirty")]
    [InlineData("Loum::Traits")]
    [InlineData("Loum::PassedMods")]
    public void What_a_save_holds_is_described(string name) =>
        Assert.Contains(Described().Components, c => c.Name == name);

    [Theory]
    [InlineData("Loum::TestGame::Reach")] // [Fixed]
    [InlineData("Loum::TestGame::Asleep")] // [Tag]
    [InlineData("Loum::Ecs::StatQ")] // [Derived]
    [InlineData("Loum::Ecs::OwnMods")]
    [InlineData("Loum::Ecs::Limits")] // [SharedFixed]
    [InlineData("Loum::TemplateTraits")]
    public void What_a_save_doesnt_hold_isnt(string name) =>
        Assert.DoesNotContain(Described().Components, c => c.Name == name);

    [Fact]
    public void Components_are_listed_by_name_whichever_assembly_registered_them()
    {
        var names = Described().Components.AsValueEnumerable().Select(static c => c.Name).ToArray();

        Assert.Equal(names.AsValueEnumerable().Order(StringComparer.Ordinal).ToArray(), names);
    }

    [Fact]
    public void A_structs_fields_are_where_the_runtime_lays_them()
    {
        var nest = Component(Described(), "Loum::TestGame::Nest");
        var value = default(Nest);
        Assert.Equal(Unsafe.SizeOf<Nest>(), nest.Size);
        Assert.Equal(Of(ref value, ref value.Home), At(nest, "Home"));
        Assert.Equal(Of(ref value, ref value.Mate), At(nest, "Mate"));
        Assert.Equal(Of(ref value, ref value.Eggs), At(nest, "Eggs"));
        Assert.Equal(Of(ref value, ref value.Warm), At(nest, "Warm"));
    }

    [Fact]
    public void A_nested_structs_fields_are_flat_and_where_the_runtime_lays_them()
    {
        var pace = Component(Described(), "Loum::TestGame::Pace");
        var value = default(Pace);
        Assert.Equal(Unsafe.SizeOf<Pace>(), pace.Size);
        Assert.Equal(Of(ref value, ref value.Gait), At(pace, "Gait"));
        Assert.Equal(Of(ref value, ref value.Stride.Length), At(pace, "Stride.Length"));
        Assert.Equal(Of(ref value, ref value.Stride.Worn), At(pace, "Stride.Worn"));
        Assert.Equal(Of(ref value, ref value.Santé), At(pace, "Santé"));
    }

    [Fact]
    public void A_char_an_empty_struct_a_small_alignment_and_a_struct_of_Loums_are_where_the_runtime_lays_them()
    {
        var odds = Component(Described(), "Loum::TestGame::Odds");
        var value = default(Odds);
        Assert.Equal(Unsafe.SizeOf<Odds>(), odds.Size);
        Assert.Equal(Of(ref value, ref value.Letter), At(odds, "Letter"));
        Assert.Equal(Of(ref value, ref value.Small.A), At(odds, "Small.A"));
        Assert.Equal(Of(ref value, ref value.Small.B), At(odds, "Small.B"));
        Assert.Equal(Of(ref value, ref value.Count), At(odds, "Count"));
        Assert.Equal(Of(ref value, ref value.Owner), At(odds, "Owner.Value"));
        Assert.Equal(Of(ref value, ref value.Last), At(odds, "Last"));
    }

    [Fact]
    public void A_generic_structs_fields_at_mixed_widths_are_where_the_runtime_lays_them()
    {
        var couples = Component(Described(), "Loum::TestGame::Couples");
        var value = default(Couples);
        Assert.Equal(Unsafe.SizeOf<Couples>(), couples.Size);
        Assert.Equal(Of(ref value, ref value.Head), At(couples, "Head"));
        Assert.Equal(Of(ref value, ref value.Wide.First), At(couples, "Wide.First"));
        Assert.Equal(Of(ref value, ref value.Wide.Second), At(couples, "Wide.Second"));
        Assert.Equal(Of(ref value, ref value.Narrow.First), At(couples, "Narrow.First"));
        Assert.Equal(Of(ref value, ref value.Narrow.Second), At(couples, "Narrow.Second"));
        Assert.Equal(Of(ref value, ref value.Last), At(couples, "Last"));
    }

    private static long Of<TStruct, TField>(ref TStruct value, ref TField field) =>
        Unsafe.ByteOffset(ref Unsafe.As<TStruct, byte>(ref value), ref Unsafe.As<TField, byte>(ref field));

    private static long At(SavedLayout layout, string field) =>
        layout.Fields.AsValueEnumerable().First(f => f.Name == field).Offset;

    [Fact]
    public void A_version_comes_from_the_mark_and_defaults_to_1()
    {
        var save = Described();

        Assert.Equal(1, Component(save, "Loum::TestGame::Nest").Version);
        Assert.Equal(3, Component(save, "Loum::TestGame::Pace").Version);
        Assert.Equal(2, Component(save, "Loum::TestGame::Scent").Version);
    }

    [Fact]
    public void A_Ref_says_what_it_points_at_and_its_keys_are_listed_by_place()
    {
        var save = Described();

        var home = Component(save, "Loum::TestGame::Nest").Fields[0];
        Assert.Equal((SavedKind.Ref, "Loum.TestGame.PlaceEntry"), (home.Kind, home.Target));
        var keys = Whole(save, save.Keys.AsValueEnumerable().First(k => k.Target == home.Target).Keys);
        Assert.Equal("places.den", keys[Data.Find<PlaceEntry>("den").AsRef.Index]);
        Assert.Equal("places.cave", keys[Data.Find<PlaceEntry>("cave").AsRef.Index]);
    }

    [Fact]
    public void A_keyed_traits_keys_are_listed_as_a_sections_entries_are()
    {
        var save = Described();

        var stats = Whole(save, save.Keys.AsValueEnumerable().First(k => k.Target == typeof(StatData).FullName).Keys);

        Assert.Equal("traits.grit.value", stats[Data.Stat(new StatKey("grit", "value")).AsRef.Index]);
    }

    [Fact]
    public void A_Ref_reads_back_as_the_entry_it_was_made_from()
    {
        var den = Data.Find<PlaceEntry>("den");

        Assert.Same(den, Data.IdOf(den.AsRef));
        Assert.False(den.AsRef.IsNone);
    }

    [Fact]
    public void A_Ref_to_a_keyed_traits_key_reads_back_as_the_key()
    {
        var grit = Data.Stat(new StatKey("grit", "value"));

        Assert.Same(grit, Data.KeyOf(grit.AsRef));
    }

    [Fact]
    public void A_default_Ref_is_none_and_reading_it_is_refused()
    {
        Assert.True(default(Ref<PlaceEntry>).IsNone);
        Assert.Contains("nothing", Assert.Throws<ArgumentException>(() => Data.IdOf(default(Ref<PlaceEntry>))).Message);
        Assert.Contains("nothing", Assert.Throws<ArgumentException>(() => Data.KeyOf(default(Ref<StatData>))).Message);
    }

    [Fact]
    public void A_Ref_past_what_this_data_has_is_refused()
    {
        var many = Load(Edited("cave: { size: 9 }", "cave: { size: 9 }, zoo: { size: 1 }, yard: { size: 1 }"));
        var last = many.Find<PlaceEntry>("zoo").AsRef;

        Assert.Contains("other data", Assert.Throws<ArgumentException>(() => Data.IdOf(last)).Message);
        var stats = Load(Edited("shaggy: {}", "shaggy: {}\n    zeal: { stats: { value: { start: 1, max: 9 } } }"));
        var zeal = stats.Stat(new StatKey("zeal", "value")).AsRef;
        Assert.Contains("other data", Assert.Throws<ArgumentException>(() => Data.KeyOf(zeal)).Message);
    }

    [Fact]
    public void Each_event_kind_has_a_field_list_its_positions_typed()
    {
        var save = Described();
        var kinds = save.Events.AsValueEnumerable().Select(static e => e.Name).ToArray();

        Assert.Equal(
            [
                "Loum::Core::EffectApplied",
                "Loum::Core::TemplateZoneChanged",
                "Loum::Core::ZoneChanged",
                "Loum::TestGame::Hatched",
            ],
            kinds
        );
        var zone = save.Events.AsValueEnumerable().First(static e => e.Name == "Loum::Core::ZoneChanged");
        Assert.Equal(
            [
                ("Entity", SavedKind.Entity),
                ("Unit.Value", SavedKind.I64),
                ("Gauge", SavedKind.Gauge),
                ("From", SavedKind.Zone),
                ("To", SavedKind.Zone),
            ],
            zone.Fields.AsValueEnumerable().Select(static f => (f.Name, f.Kind)).ToArray()
        );
        var applied = save.Events.AsValueEnumerable().First(static e => e.Name == "Loum::Core::EffectApplied");
        Assert.Equal(SavedKind.Effect, applied.Fields.AsValueEnumerable().First(static f => f.Name == "Effect").Kind);
    }

    [Fact]
    public void A_games_event_has_its_version_and_its_Ref()
    {
        var hatched = Described().Events.AsValueEnumerable().First(static e => e.Name == "Loum::TestGame::Hatched");

        Assert.Equal(2, hatched.Version);
        Assert.Equal(
            "Loum.TestGame.PlaceEntry",
            hatched.Fields.AsValueEnumerable().First(static f => f.Name == "Where").Target
        );
    }

    [Fact]
    public void A_units_and_a_templates_zone_are_positions_too()
    {
        var save = Described();

        Assert.Equal(SavedKind.Zone, Component(save, "Loum::Core::GaugeZone").Fields[0].Kind);
        Assert.Equal(
            SavedKind.Zone,
            Component(save, "Loum::Core::TemplateAverage")
                .Fields.AsValueEnumerable()
                .First(static f => f.Name == "Zone")
                .Kind
        );
    }

    [Fact]
    public void Streams_and_readers_go_by_their_systems_type()
    {
        var save = Described();

        Assert.Equal(["Loum.TestGame.Nesting", "Loum.TestGame.Hatchery"], save.Streams);
        Assert.Contains((typeof(Nesting).FullName!, "Loum::Core::ZoneChanged"), save.Readers);
        Assert.Equal(
            2,
            save.Readers.AsValueEnumerable()
                .Count(static r => r == (typeof(Hatchery).FullName!, "Loum::TestGame::Hatched"))
        );
        Assert.Contains(("Loum.Core.EffectsSystem", "Loum::Core::ZoneChanged"), save.Readers);
        Assert.Contains(("Loum.Core.EffectsSystem", "Loum::Core::TemplateZoneChanged"), save.Readers);
        Assert.Contains(("Loum.Core.EffectsSystem", "Loum::TestGame::Hatched"), save.Readers);
    }

    [Fact]
    public void A_gauges_stat_and_zones_go_by_name()
    {
        var save = Described();
        var gauge = Assert.Single(save.Gauges);

        Assert.Equal("traits.calm.value", gauge.Stat.Whole(save.KeyTable));
        Assert.Equal(["traits.uneasy", "traits.serene"], Whole(save, gauge.Zones));
    }

    [Fact]
    public void A_named_trait_goes_by_its_key()
    {
        var traits = Bits(Described(), "Loum::Traits");

        Assert.Contains("traits.brave", traits);
        Assert.Contains("traits.uneasy", traits); // a zone's trait is one
    }

    // The first unit: every one of them holds the same, one tick being deterministic for all.
    private static Entity Cub(Sim sim)
    {
        var prefab = sim.Content.PrefabOf(Data.Find<BeastEntry>("cub"));
        using var query = sim.World.Query().With<SimId>(Access.Read).With<OwnPrefab>(Access.Read).Build();
        foreach (var chunk in query)
        {
            if (chunk.Shared<OwnPrefab>(1).Prefab == prefab)
                return chunk.Entities[0];
        }
        throw new InvalidOperationException("No cub spawned.");
    }

    // The names of `component`'s first `names.Length` bits set on `entity`, the bits past them left to their own field.
    private static string[] Held(Sim sim, Entity entity, WordsComponent component, string[] names)
    {
        var words = new ulong[component.Words];
        sim.World.GetWords(entity, component, words);
        var held = new List<string>();
        for (var bit = 0; bit < names.Length; bit++)
        {
            if (((words[bit / 64] >> (bit % 64)) & 1) != 0)
                held.Add(names[bit]);
        }
        return [.. held];
    }

    private static void Steps(Sim sim, int ticks)
    {
        for (var tick = 0; tick < ticks; tick++)
            sim.Step();
    }

    // 80 of calm, losing 7 a second at 20 ticks a second: serene at first, uneasy under 58 and below 50 after 5 seconds.
    private const int TicksToUneasy = 82;
    private const int TicksToBelow50 = 162;

    [Fact]
    public void A_units_bits_read_as_what_it_holds_as_the_sim_moves()
    {
        using var sim = Beasts.New(Data);
        var names = Bits(sim.DescribeSave(), "Loum::Traits");
        var bits = sim.Content.Bits;
        var cub = Cub(sim);

        Steps(sim, 2);
        Assert.Equal(
            [
                "traits.brave",
                "traits.edgy",
                "traits.fed",
                "traits.quiet",
                "traits.serene",
                "traits.steady",
                "threshold traits.calm.value at_least 5000 margin 0",
                "threshold traits.calm.value at_least 5000 margin 500",
                "clans.on_enter_traits.serene add traits.grit.value flat",
            ],
            Held(sim, cub, bits.Own, names)
        );

        Steps(sim, TicksToUneasy - 2);
        Assert.Equal(
            [
                "traits.brave",
                "traits.edgy",
                "traits.fed",
                "traits.scarred",
                "traits.steady",
                "traits.uneasy",
                "threshold traits.calm.value at_least 5000 margin 0",
                "threshold traits.calm.value at_least 5000 margin 500",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat#1",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value percent",
                "clans.on_enter_traits.serene add traits.grit.value flat",
            ],
            Held(sim, cub, bits.Own, names)
        );
        Assert.Equal(
            [
                "traits.scarred",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat#1",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value percent",
                "clans.on_enter_traits.serene add traits.grit.value flat",
            ],
            Held(sim, cub, bits.Effects, names)
        );

        Steps(sim, TicksToBelow50 - TicksToUneasy);
        Assert.Equal(
            [
                "traits.edgy",
                "traits.fed",
                "traits.scarred",
                "traits.uneasy",
                "traits.wary",
                "threshold traits.calm.value below 5000 margin 0",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat#1",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value percent",
                "clans.on_enter_traits.serene add traits.grit.value flat",
            ],
            Held(sim, cub, bits.Own, names)
        );
    }

    [Fact]
    public void A_units_while_bits_read_as_the_whiles_holding()
    {
        using var sim = Beasts.New(Data);
        var names = Bits(sim.DescribeSave(), "Loum::WhileHolds", "whiles");
        var cub = Cub(sim);

        Steps(sim, 2);
        Assert.Equal(
            [
                "beasts.cub when { stat: traits.calm.value, at_least: 5000 }",
                "beasts.cub when { stat: traits.calm.value, at_least: 5000 }#1",
                "beasts.cub when { stat: traits.calm.value, at_least: 5000, margin: 500 }",
                "beasts.cub when { not: { has: traits.scarred } }",
                "beasts.cub when { min: traits.uneasy, max: traits.serene }",
                "clans when { is: clans.wolves }",
            ],
            Held(sim, cub, sim.Content.Bits.Holds, names)
        );

        Steps(sim, TicksToBelow50 - 2);
        Assert.Equal(
            [
                "beasts.cub when { stat: traits.calm.value, below: 5000 }",
                "beasts.cub when { any: [{ has: traits.uneasy }, { is: clans.bears }] }",
                "beasts.cub when { has: traits.uneasy, scope: clans.wolves }",
                "beasts.cub when { min: traits.uneasy, max: traits.serene }",
                "beasts.cub when [{ has: traits.uneasy }, { has: traits.howling, scope: clan }]",
                "clans when { is: clans.wolves }",
            ],
            Held(sim, cub, sim.Content.Bits.Holds, names)
        );
    }

    [Fact]
    public void A_types_bits_read_as_what_it_holds()
    {
        using var sim = Beasts.New(Data);
        var save = sim.DescribeSave();
        var wolves = sim.Content.CompanionOf(Data.Find<ClanEntry>("wolves"));

        Steps(sim, TicksToUneasy);

        Assert.Equal(
            ["clans[shared] when { has: traits.uneasy }", "clans.wolves.shared when { has: traits.uneasy }"],
            Held(sim, wolves, sim.Content.Companions.Holds, Bits(save, "Loum::TypeHolds", "whiles"))
        );
        Assert.Equal(
            ["traits.alarmed", "traits.fearful", "traits.howling", "traits.pride"],
            Held(sim, wolves, sim.Content.Companions.Live, Bits(save, "Loum::LiveTraits"))
        );
        Assert.Equal(
            [
                "traits.alarmed",
                "traits.fearful",
                "traits.howling",
                "traits.pride",
                "traits.shaggy",
                "traits.uneasy",
                "clans.wolves",
                "clans",
            ],
            Held(sim, wolves, sim.Content.Companions.View, Bits(save, "Loum::TemplateView", "view"))
        );
    }

    [Theory]
    [InlineData("cub", "beasts.cub", "clans.wolves")]
    [InlineData("pup", "beasts.pup", "clans.bears")]
    public void A_templates_bits_name_its_chain_and_nothing_else(string beast, string entry, string clan)
    {
        using var sim = Beasts.New(Data);
        var names = Bits(sim.DescribeSave(), "Loum::TemplateView", "view");

        var held = Held(sim, sim.Content.PrefabOf(Data.Find<BeastEntry>(beast)), sim.Content.Bits.Template, names);

        Assert.Equal(["traits.calm", "traits.grit", "traits.shaggy", entry, clan, "clans"], held); // no own block for beasts
    }

    [Fact]
    public void A_thresholds_bit_is_the_one_its_definition_names()
    {
        using var sim = Beasts.New(Data);
        var names = Bits(sim.DescribeSave(), "Loum::Traits");

        Assert.Equal(3, sim.Content.Thresholds.Count);
        foreach (var threshold in sim.Content.Thresholds)
        {
            var side = threshold.AtLeast ? "at_least" : "below";
            Assert.Equal(
                $"threshold traits.calm.value {side} {threshold.Bound} margin {threshold.Margin}",
                names[threshold.Bit]
            );
        }
    }

    [Fact]
    public void A_permanent_lines_bit_is_the_one_its_effect_names()
    {
        using var sim = Beasts.New(Data);
        var save = sim.DescribeSave();
        var names = Bits(save, "Loum::Traits");
        var hooks = sim.Content.Hooks!; // !: this data has some

        var lines = 0;
        for (var e = 0; e < hooks.Effects.Length; e++)
        {
            if (hooks.Effects[e].Traits is not [var bit] || bit < sim.Content.Bits.FirstLine)
                continue;
            Assert.Equal(save.Effects[e].Whole(save.KeyTable), names[bit]);
            lines++;
        }
        Assert.Equal(4, lines);
    }

    [Fact]
    public void A_threshold_goes_by_its_whole_definition_and_two_alike_are_one_bit()
    {
        var traits = Bits(Described(), "Loum::Traits");

        Assert.Equal(
            [
                "threshold traits.calm.value at_least 5000 margin 0", // written twice, on two `while`s
                "threshold traits.calm.value at_least 5000 margin 500",
                "threshold traits.calm.value below 5000 margin 0",
            ],
            traits.AsValueEnumerable().Where(static b => b.StartsWith("threshold", StringComparison.Ordinal)).ToArray()
        );
    }

    [Fact]
    public void A_while_goes_by_its_owner_and_condition_twins_by_order()
    {
        var whiles = Bits(Described(), "Loum::WhileHolds", "whiles");

        Assert.Equal(
            [
                "beasts.cub when { stat: traits.calm.value, at_least: 5000 }",
                "beasts.cub when { stat: traits.calm.value, at_least: 5000 }#1",
                "beasts.cub when { stat: traits.calm.value, at_least: 5000, margin: 500 }",
                "beasts.cub when { stat: traits.calm.value, below: 5000 }",
                "beasts.cub when { not: { has: traits.scarred } }",
                "beasts.cub when { any: [{ has: traits.uneasy }, { is: clans.bears }] }",
                "beasts.cub when { has: traits.uneasy, scope: clans.wolves }",
                "beasts.cub when { min: traits.uneasy, max: traits.serene }",
                "beasts.cub when [{ has: traits.uneasy }, { has: traits.howling, scope: clan }]",
                "clans when { is: clans.wolves }", // a section's own block
            ],
            whiles
        );
    }

    [Fact]
    public void A_types_whiles_are_the_written_ones_then_its_shared_blocks()
    {
        var whiles = Bits(Described(), "Loum::TypeHolds", "whiles");

        Assert.Equal(
            ["clans[shared] when { has: traits.uneasy }", "clans.wolves.shared when { has: traits.uneasy }"],
            whiles.AsValueEnumerable().TakeLast(2).ToArray()
        );
        Assert.Equal(Bits(Described(), "Loum::WhileHolds", "whiles"), whiles.AsValueEnumerable().SkipLast(2).ToArray());
    }

    [Fact]
    public void A_permanent_line_goes_by_owner_hook_stat_and_kind_those_alike_by_order()
    {
        var lines = LinesOf(Described());

        Assert.Equal(
            [
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat#1",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value percent",
            ],
            lines
        );
    }

    private static string[] LinesOf(SaveDescription save) =>
        Bits(save, "Loum::Traits")
            .AsValueEnumerable()
            .Where(static b => b.StartsWith("beasts.", StringComparison.Ordinal))
            .ToArray();

    [Fact]
    public void A_line_inserted_elsewhere_moves_no_other_lines_name()
    {
        var before = LinesOf(Described());

        var after = LinesOf(
            Described(
                Edited(
                    "- add: { stat: grit.value, flat: 1 }",
                    "- add: { stat: calm.value, flat: 9 }\n          - add: { stat: grit.value, flat: 1 }"
                )
            )
        );

        Assert.Equal(before, after.AsValueEnumerable().Where(static l => !l.Contains("calm.value")).ToArray());
        Assert.Contains("beasts.cub.on_enter_traits.uneasy add traits.calm.value flat", after);
    }

    [Fact]
    public void A_lines_value_edited_keeps_its_name()
    {
        var before = LinesOf(Described());

        var after = LinesOf(
            Described(Edited("add: { stat: grit.value, percent: 5 }", "add: { stat: grit.value, percent: 6 }"))
        );

        Assert.Equal(before, after);
    }

    [Fact]
    public void A_template_view_names_entries_and_sections_too()
    {
        var view = Bits(Described(), "Loum::TemplateView", "view");

        Assert.Contains("beasts.cub", view);
        Assert.Contains("clans.wolves", view);
        Assert.Contains("beasts", view);
        Assert.Contains("clans", view);
        Assert.Contains("traits.brave", view);
    }

    [Fact]
    public void An_effect_goes_by_owner_hook_and_what_it_changes()
    {
        var save = Described();
        var effects = Whole(save, save.Effects);

        Assert.Equal(
            [
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat#1",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value percent",
                "beasts.cub.on_enter_traits.uneasy add traits.grit.value",
                "beasts.cub.on_enter_traits.uneasy add traits [traits.scarred]",
                "beasts.cub.on_enter_traits.serene remove traits [traits.scarred]",
                "beasts.cub.on_exit_traits.serene add traits.grit.value",
                "beasts.cub.on_hatch add traits.grit.value",
                "clans.on_enter_traits.serene add traits.grit.value flat", // a section's own block
                "traits.scarred.on_enter_traits.serene add traits.grit.value", // a named trait
                "clans[shared].on_enter_traits.uneasy add traits [traits.alarmed]", // a section's own shared block
                "clans.wolves.shared.on_enter_traits.uneasy add traits [traits.alarmed]",
            ],
            effects
        );
    }

    [Fact]
    public void A_sections_shared_block_and_an_entry_keyed_shared_read_apart()
    {
        var text = Edited(
            "bears:",
            """
            shared:
                  traits:
                    while: [ { when: { has: uneasy }, grants: { include: [ fearful ] } } ]
                    on_enter_uneasy: [ add: { traits: [ alarmed ] } ]
                bears:
            """
        );

        using var sim = Beasts.New(Load(text));
        var save = sim.DescribeSave();

        var effects = Whole(save, save.Effects);
        Assert.Contains("clans[shared].on_enter_traits.uneasy add traits [traits.alarmed]", effects);
        Assert.Contains("clans.shared.on_enter_traits.uneasy add traits [traits.alarmed]", effects);
        var whiles = Bits(save, "Loum::TypeHolds", "whiles");
        Assert.Contains("clans[shared] when { has: traits.uneasy }", whiles);
        Assert.Contains("clans.shared when { has: traits.uneasy }", whiles);
        Assert.DoesNotContain(
            effects,
            static e => e.Contains('#', StringComparison.Ordinal) && e.Contains("alarmed", StringComparison.Ordinal)
        );
        Assert.Empty(SaveKit.Duplicates(sim));
    }

    [Fact]
    public void Every_field_of_a_component_of_words_is_inside_it_and_they_dont_overlap()
    {
        var save = Described();
        foreach (var name in Words)
        {
            var component = Component(save, name);
            var at = 0;
            foreach (var field in component.Fields)
            {
                Assert.Equal(at, field.Offset);
                at += field.Width;
            }
            Assert.Equal(component.Size, at);
        }
    }

    [Fact]
    public void Every_bit_of_a_component_of_words_has_a_name_and_fits()
    {
        var save = Described();
        foreach (var name in Words)
        {
            foreach (var field in Component(save, name).Fields)
            {
                if (field.Bits is not { } bits)
                    continue;
                Assert.All(bits, bit => Assert.False(string.IsNullOrEmpty(bit?.Whole(save.KeyTable))));
                Assert.True(bits.Count <= field.Width * 8, $"{name} {field.Name}");
            }
        }
    }

    private static readonly string[] Words =
    [
        "Loum::Traits",
        "Loum::SeenTraits",
        "Loum::WhileHolds",
        "Loum::EffectTraits",
        "Loum::LiveTraits",
        "Loum::TypeHolds",
        "Loum::TemplateView",
        "Loum::PassedTraits",
        "Loum::PassedMods",
        "Loum::TypeThresholds",
        "Loum::TypeEffectTraits",
        "Loum::RemovedTraits",
        "Loum::StartedStats",
        "Loum::Tags", // decision 511: the code tags held as bits, the test game's job layers' (decision 513)
    ];

    [Fact]
    public void Every_saved_component_of_words_the_world_registers_is_described()
    {
        using var sim = Beasts.New(Data);
        var described = sim.DescribeSave().Components.AsValueEnumerable().Select(static c => c.Name).ToArray();

        foreach (var (name, _) in sim.World.WordsRegistered)
        {
            if (name == "Loum::TemplateTraits")
                Assert.DoesNotContain(name, described); // from the data
            else
                Assert.Contains(name, described);
        }
    }

    [Fact]
    public void The_tests_list_of_components_of_words_is_all_of_them()
    {
        var words = Described().Components.AsValueEnumerable().Where(static c => !c.Typed).Select(static c => c.Name);

        Assert.Equal(
            Words.AsValueEnumerable().Order(StringComparer.Ordinal).ToArray(),
            words.Order(StringComparer.Ordinal).ToArray()
        );
    }

    [Fact]
    public void A_seen_bit_says_it_was_evaluated_and_a_linked_stat_goes_by_its_stat()
    {
        var save = Described(
            Edited("shaggy: {}", "shaggy: {}\n    howl: { stats: { value: { start: 1, max: 9 } } }")
                .Replace("grants: { include: [ brave ] }", "grants: { include: [ howl ] }", StringComparison.Ordinal)
        );

        Assert.Equal("evaluated", Bits(save, "Loum::SeenTraits", "traits+evaluated")[^1]);
        Assert.Equal(["traits.howl.value", "traits.wary.value"], Bits(save, "Loum::StartedStats", "stats"));
    }

    [Fact]
    public void What_a_type_passes_down_names_its_sums_by_stat_and_its_slices_by_what_owns_them()
    {
        var save = Described();

        var passed = Component(save, "Loum::PassedTraits")
            .Fields.AsValueEnumerable()
            .Select(f => f.Text?.Whole(save.KeyTable) ?? f.Name)
            .ToArray();
        Assert.Equal(
            [
                "passed",
                "flipped",
                "counted",
                "stacks_only",
                "counted traits.pride.value",
                "stacks_only traits.pride.value",
            ],
            passed
        );
        var mods = Component(save, "Loum::PassedMods").Fields;
        Assert.Contains(
            mods,
            f => f.Text?.Whole(save.KeyTable) == "traits.grit.value.value_flat" && f.Kind == SavedKind.I64
        );
        Assert.Equal("changed", mods[^1].Name);
    }

    [Fact]
    public void Known_sums_read_back_at_the_offsets_their_names_say()
    {
        var save = Described();
        var mods = Component(save, "Loum::PassedMods");
        var words = new ulong[mods.Size / sizeof(ulong)];
        var grit = Data.Stat(new StatKey("grit", "value")).AsRef.Index;

        new StatMods(1, 2, 3, 4, 5, 6, 7, 8).WriteTo(words.AsSpan(grit * Companions.ModWords));

        string[] parts =
        [
            "value_flat",
            "value_percent",
            "decay_flat",
            "decay_percent",
            "min_flat",
            "min_percent",
            "max_flat",
            "max_percent",
        ];
        for (var p = 0; p < parts.Length; p++)
            Assert.Equal(p + 1, Sum(save, mods, words, $"traits.grit.value.{parts[p]}"));
        Assert.Equal(0, Sum(save, mods, words, "traits.calm.value.value_flat"));
        Assert.Equal(0, Sum(save, mods, words, "changed"));
    }

    [Fact]
    public void A_types_live_sums_read_at_the_offsets_their_names_say()
    {
        var data = Load(
            Edited(
                "include: [ pride ]",
                "include: [ pride ]\n        modifiers: [ { stat: grit.value, flat: 4 }, { stat: grit.value, percent: 10 } ]"
            )
        );
        using var sim = Beasts.New(data);
        var save = sim.DescribeSave();
        var mods = Component(save, "Loum::PassedMods");
        var wolves = sim.Content.CompanionOf(data.Find<ClanEntry>("wolves"));
        sim.Step();

        var words = new ulong[mods.Size / sizeof(ulong)];
        sim.World.GetWords(wolves, sim.Content.Companions.PassedMods, words);

        Assert.Equal(400, Sum(save, mods, words, "traits.grit.value.value_flat"));
        Assert.Equal(10, Sum(save, mods, words, "traits.grit.value.value_percent"));
        Assert.Equal(0, Sum(save, mods, words, "traits.grit.value.max_flat"));
        Assert.Equal(0, Sum(save, mods, words, "traits.calm.value.value_flat"));
    }

    private static long Sum(SaveDescription save, SavedLayout mods, ulong[] words, string field)
    {
        var at = mods.Fields.AsValueEnumerable().First(f => (f.Text?.Whole(save.KeyTable) ?? f.Name) == field);
        return BitConverter.ToInt64(MemoryMarshal.AsBytes(words.AsSpan()).Slice(at.Offset, at.Width));
    }

    [Fact]
    public void Nothing_is_invented_yet()
    {
        Assert.Empty(Described().Invented);
    }

    [Fact]
    public void A_factory_that_fails_leaves_no_reader_listed()
    {
        using var sim = new Sim(1, Data, SimStart.Empty);
        var before = sim.DescribeSave().Readers.Count;

        Assert.Throws<TimeoutException>(() =>
            sim.Add<Hatchery>(setup =>
            {
                _ = setup.Events<Hatched>();
                throw new TimeoutException("a factory failed");
            })
        );

        Assert.Equal(before, sim.DescribeSave().Readers.Count);
    }

    [Fact]
    public void Each_entity_a_value_can_name_has_a_name_of_its_own()
    {
        using var sim = Beasts.New(Data);
        var save = sim.DescribeSave();
        var entities = save.Entities;

        var names = EntityNames(save);
        Assert.Equal(names.Length, names.AsValueEnumerable().Distinct().Count());
        var made = entities.AsValueEnumerable().Select(static e => e.Entity).ToArray();
        Assert.Equal(made.Length, made.AsValueEnumerable().Distinct().Count());
        Assert.Equal(sim.State.Entity, Named(save, "sim")); // decision 386's own
        Assert.Equal(sim.Content.PrefabOf(Data.Find<BeastEntry>("cub")), Named(save, "prefab beasts.cub"));
        Assert.Equal(sim.Content.PrefabOf(Data.Find<BeastEntry>("pup")), Named(save, "prefab beasts.pup"));
        Assert.Equal(sim.Content.CompanionOf(Data.Find<ClanEntry>("wolves")), Named(save, "companion clans.wolves"));
        Assert.Equal(sim.Content.CompanionOf(Data.Find<ClanEntry>("bears")), Named(save, "companion clans.bears"));
        Assert.Equal(sim.Content.KeyOf(Data.Stat(new StatKey("grit", "value"))), Named(save, "key traits.grit.value"));
        Assert.Equal(sim.Content.KeyOf(Data.Stat(new StatKey("calm", "value"))), Named(save, "key traits.calm.value"));
        Assert.Equal(
            sim.Content.GaugeOf(Data.Stat(new StatKey("calm", "value"))),
            Named(save, "gauge traits.calm.value")
        );
    }

    private static Entity Named(SaveDescription save, string name) =>
        save.Entities.AsValueEnumerable().First(e => e.Name.Whole(save.KeyTable) == name).Entity;

    [Fact]
    public void A_units_prefab_is_the_one_its_entry_names()
    {
        using var sim = Beasts.New(Data);
        var named = Named(sim.DescribeSave(), "prefab beasts.cub");

        using var query = sim.World.Query().With<SimId>(Access.Read).With<OwnPrefab>(Access.Read).Build();
        var units = 0;
        foreach (var chunk in query)
        {
            Assert.Equal(named, chunk.Shared<OwnPrefab>(1).Prefab);
            units += chunk.Count;
        }

        Assert.Equal(8, units);
    }

    [Fact]
    public void A_permanent_lines_source_goes_by_its_effects_name()
    {
        using var sim = Beasts.New(Data);
        var save = sim.DescribeSave();
        var hooks = sim.Content.Hooks!; // !: this data has some

        var sources = 0;
        for (var e = 0; e < hooks.Effects.Length; e++)
        {
            if (hooks.Effects[e].Traits is not [var bit] || bit < sim.Content.Bits.FirstLine)
                continue;
            Assert.Equal(
                Named(save, $"source {save.Effects[e].Whole(save.KeyTable)}"),
                Assert.Single(hooks.Effects[e].Sources)
            );
            sources++;
        }
        Assert.Equal(4, sources);
    }

    [Fact]
    public void Every_stacks_source_in_play_is_named()
    {
        using var sim = Beasts.New(Data);
        var save = sim.DescribeSave();
        var cub = Cub(sim);
        Steps(sim, TicksToUneasy);

        var sources = save
            .Entities.AsValueEnumerable()
            .Select(e => (e.Entity, Name: e.Name.Whole(save.KeyTable)))
            .Where(static e => e.Name.StartsWith("source ", StringComparison.Ordinal))
            .ToArray();
        var held = sources
            .AsValueEnumerable()
            .Where(e => sim.World.Has<Stacks>(cub, e.Entity))
            .Select(static e => e.Name)
            .ToArray();
        Assert.Equal(
            [
                "source beasts.cub.on_enter_traits.uneasy add traits.grit.value flat",
                "source beasts.cub.on_enter_traits.uneasy add traits.grit.value flat#1",
                "source beasts.cub.on_enter_traits.uneasy add traits.grit.value percent",
                "source beasts.cub.on_enter_traits.uneasy add traits.scarred",
                "source clans.on_enter_traits.serene add traits.grit.value flat",
            ],
            held
        );
        var named = sources.AsValueEnumerable().Select(static e => e.Entity).ToArray();
        foreach (var source in sim.Content.Hooks!.SourcesOf.AsValueEnumerable().SelectMany(static s => s).ToArray()) // !: this data has some
            Assert.Contains(source, named);
    }

    [Fact]
    public void A_stacks_source_keeps_its_name_when_its_line_names_one_more_trait()
    {
        var names = EntityNames(
            Described(Edited("add: { traits: [ scarred ] }", "add: { traits: [ scarred, wary ] }"))
        );

        Assert.Contains("source beasts.cub.on_enter_traits.uneasy add traits.scarred", names);
        Assert.Contains("source beasts.cub.on_enter_traits.uneasy add traits.wary", names);
    }

    [Fact]
    public void The_sims_own_entity_is_named_and_holds_its_state()
    {
        using var sim = Beasts.New(Data);
        var entity = Named(sim.DescribeSave(), "sim");

        Steps(sim, 3);

        Assert.Equal(sim.State.Entity, entity);
        Assert.Equal(3, sim.World.Get<SimState>(entity).Tick);
    }

    [Fact]
    public void No_two_names_of_a_list_read_alike()
    {
        using var sim = Beasts.New(Data);

        Assert.Empty(SaveKit.Duplicates(sim));
    }

    [Fact]
    public void Twins_of_one_block_are_no_collision()
    {
        var table = new SavedKeyTable();
        var book = new SavedNameBook(table);

        Assert.Equal("a", book.Add(SavedText.Of("a"), "block").Whole(table.Keys));
        Assert.Equal("a#1", book.Add(SavedText.Of("a"), "block").Whole(table.Keys));
        Assert.Equal("b", book.Add(SavedText.Of("b"), "block").Whole(table.Keys));
        Assert.Empty(SaveKit.Collisions(book.All, table.Keys));
    }

    [Fact]
    public void Two_blocks_reading_alike_are_a_collision_the_number_doesnt_hide()
    {
        var table = new SavedKeyTable();
        var book = new SavedNameBook(table);
        var name = new SavedTextBuilder().Text("add ").Key(table.Of("traits.alarmed")).Build();
        book.Add(name, "the section's own shared block");
        book.Add(name, "the entry keyed shared");

        Assert.Equal(
            "add traits.alarmed#1: written by the section's own shared block and by the entry keyed shared",
            Assert.Single(SaveKit.Collisions(book.All, table.Keys))
        );
    }

    // Decision 399: a name is text with holes for its keys. Everything a save names, whole.
    private static string[] AllNames(SaveDescription save, IReadOnlyList<SavedKey> table)
    {
        var names = new List<string>();
        foreach (var layout in save.Components)
        {
            foreach (var field in layout.Fields)
            {
                if (field.Text is not null)
                    names.Add(field.Text.Whole(table));
                foreach (var bit in field.Bits ?? [])
                    names.Add(bit.Whole(table));
            }
        }
        foreach (var gauge in save.Gauges)
        {
            names.Add(gauge.Stat.Whole(table));
            foreach (var zone in gauge.Zones)
                names.Add(zone.Whole(table));
        }
        foreach (var effect in save.Effects)
            names.Add(effect.Whole(table));
        foreach (var keys in save.Keys)
        {
            foreach (var key in keys.Keys)
                names.Add(key.Whole(table));
        }
        foreach (var (_, name) in save.Entities)
            names.Add(name.Whole(table));
        return [.. names];
    }

    // The table with one key's own text changed, the line found by how it reads whole: all a rename does to a save.
    private static SavedKey[] Renamed(IReadOnlyList<SavedKey> table, string whole, string own)
    {
        for (var line = 0; line < table.Count; line++)
        {
            if (SavedKey.Whole(table, line) != whole)
                continue;
            var lines = table.AsValueEnumerable().ToArray();
            lines[line] = lines[line] with { Text = own };
            return lines;
        }
        throw new InvalidOperationException($"No line of the table reads {whole}.");
    }

    [Fact]
    public void A_keys_line_changed_once_reads_through_every_name_using_it()
    {
        var save = Described();
        var renamed = Renamed(save.KeyTable, "traits.scarred", "scar");

        var before = AllNames(save, save.KeyTable);
        var after = AllNames(save, renamed);

        Assert.Equal(before.Length, after.Length);
        var changed = 0;
        for (var n = 0; n < before.Length; n++)
        {
            Assert.Equal(before[n].Replace("traits.scarred", "traits.scar", StringComparison.Ordinal), after[n]);
            changed += before[n] == after[n] ? 0 : 1;
        }
        Assert.True(changed >= 5, $"Only {changed} names changed."); // a bit, a `while`, two effects, a source and more
        var effects = save.Effects.AsValueEnumerable().Select(e => e.Whole(renamed)).ToArray();
        Assert.Contains("beasts.cub.on_enter_traits.uneasy add traits [traits.scar]", effects);
        Assert.Contains("beasts.cub.on_enter_traits.serene remove traits [traits.scar]", effects);
        Assert.Contains("traits.scar.on_enter_traits.serene add traits.grit.value", effects);
    }

    [Fact]
    public void A_traits_line_changed_carries_its_stats()
    {
        var save = Described();
        var renamed = Renamed(save.KeyTable, "traits.calm", "composure");

        var after = AllNames(save, renamed);

        Assert.Contains("threshold traits.composure.value at_least 5000 margin 0", after);
        Assert.Contains("key traits.composure.value", after);
        Assert.Contains("gauge traits.composure.value", after);
        Assert.Contains("traits.composure.value", after);
        Assert.DoesNotContain(after, static n => n.Contains("traits.calm", StringComparison.Ordinal));
    }

    [Fact]
    public void A_stats_own_line_changed_leaves_its_traits_other_names()
    {
        var save = Described();

        var after = AllNames(save, Renamed(save.KeyTable, "traits.calm.value", "level"));

        Assert.Contains("key traits.calm.level", after);
        Assert.Contains("traits.calm", after);
        Assert.Contains("key traits.grit.value", after);
    }

    [Fact]
    public void A_sections_line_changed_reads_through_its_entries_and_its_own_blocks()
    {
        var save = Described();
        var renamed = Renamed(save.KeyTable, "clans", "tribes");

        var before = AllNames(save, save.KeyTable);
        var after = AllNames(save, renamed);

        for (var n = 0; n < before.Length; n++)
            Assert.Equal(before[n].Replace("clans", "tribes", StringComparison.Ordinal), after[n]);
        Assert.Contains("tribes.on_enter_traits.serene add traits.grit.value flat", after); // its own block's line
        Assert.Contains("source tribes.on_enter_traits.serene add traits.grit.value flat", after);
        Assert.Contains("tribes[shared].on_enter_traits.uneasy add traits [traits.alarmed]", after);
        Assert.Contains("source tribes[shared].on_enter_traits.uneasy add traits.alarmed", after);
        Assert.Contains("tribes when { is: tribes.wolves }", after);
        Assert.Contains("prefab tribes.wolves", after);
        Assert.Contains("beasts.cub when { has: traits.uneasy, scope: tribes.wolves }", after);
        Assert.Contains("tribes", after); // the bit of its own block
    }

    [Fact]
    public void A_declared_events_line_changed_reads_through_its_hooks()
    {
        var save = Described();

        var after = AllNames(save, Renamed(save.KeyTable, "on_hatch", "on_birth"));

        Assert.Contains("beasts.cub.on_birth add traits.grit.value", after);
        Assert.DoesNotContain(after, static n => n.Contains("on_hatch", StringComparison.Ordinal));
    }

    [Fact]
    public void A_section_a_trait_and_an_event_of_like_words_have_lines_of_their_own()
    {
        var table = Described().KeyTable;

        string[] lines = [.. ValueEnumerable.Range(0, table.Count).Select(l => SavedKey.Whole(table, l))];

        Assert.Equal(lines.Length, lines.AsValueEnumerable().Distinct().Count());
        Assert.Contains("clans", lines);
        Assert.Contains("clans.wolves", lines);
        Assert.Contains("traits", lines);
        Assert.Contains("traits.calm", lines);
        Assert.Contains("traits.calm.value", lines);
        Assert.Contains("on_hatch", lines);
    }

    [Fact]
    public void A_list_of_keys_sorts_again_after_a_rename()
    {
        var save = Described(Edited("add: { traits: [ scarred ] }", "add: { traits: [ scarred, wary ] }"));
        Assert.Contains(
            "beasts.cub.on_enter_traits.uneasy add traits [traits.scarred, traits.wary]",
            Whole(save, save.Effects)
        );

        var renamed = Renamed(save.KeyTable, "traits.scarred", "zebra");

        Assert.Contains(
            "beasts.cub.on_enter_traits.uneasy add traits [traits.wary, traits.zebra]",
            save.Effects.AsValueEnumerable().Select(e => e.Whole(renamed)).ToArray()
        );
    }

    [Fact]
    public void Two_keys_merged_read_as_one()
    {
        var save = Described(Edited("add: { traits: [ scarred ] }", "add: { traits: [ scarred, wary ] }"));
        var merged = Renamed(Renamed(save.KeyTable, "traits.scarred", "brute"), "traits.wary", "brute");

        var effects = save.Effects.AsValueEnumerable().Select(e => e.Whole(merged)).ToArray();

        Assert.Contains("beasts.cub.on_enter_traits.uneasy add traits [traits.brute]", effects); // a list holds it once
        Assert.Equal(
            2,
            AllNames(save, merged)
                .AsValueEnumerable()
                .Count(static n => n == "source beasts.cub.on_enter_traits.uneasy add traits.brute")
        ); // one each: what they added stays apart until s6 says what a merge does with it
    }

    [Theory]
    [InlineData("scarred", "zebra", "traits.scarred")] // a list sorted again, a hook on it, a `while`
    [InlineData("grit", "zeal", "traits.grit")] // a stat carried
    [InlineData("bears", "zebras", "clans.bears")] // an entry, its bits' order changed
    public void Names_through_a_changed_line_read_as_the_renamed_datas_own(string from, string to, string line)
    {
        var save = Described();
        var today = Described(Beasts.Text.Replace(from, to, StringComparison.Ordinal));

        var through = AllNames(save, Renamed(save.KeyTable, line, to));

        Assert.Equal(
            AllNames(today, today.KeyTable).AsValueEnumerable().Order(StringComparer.Ordinal).ToArray(),
            through.AsValueEnumerable().Order(StringComparer.Ordinal).ToArray()
        );
    }

    [Fact]
    public void A_line_on_a_stats_part_goes_by_the_part_after_its_stats_hole()
    {
        var save = Described(
            Edited("add: { stat: grit.value, percent: 5 }", "add: { stat: calm.value.decay, percent: 5 }")
        );

        var renamed = Renamed(save.KeyTable, "traits.calm", "composure");

        Assert.Contains(
            "beasts.cub.on_enter_traits.uneasy add traits.calm.value.decay percent",
            Whole(save, save.Effects)
        );
        Assert.Contains(
            "beasts.cub.on_enter_traits.uneasy add traits.composure.value.decay percent",
            save.Effects.AsValueEnumerable().Select(e => e.Whole(renamed)).ToArray()
        );
    }

    [Fact]
    public void A_sims_description_asked_twice_reads_the_same()
    {
        using var sim = Beasts.New(Data);

        Assert.Equal(Whole(sim.DescribeSave()), Whole(sim.DescribeSave()));
    }

    [Fact]
    public void A_key_of_a_games_own_keyed_trait_is_a_part_of_its_traits_key()
    {
        var data = Loum.Tests.Core.TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {} } } }
            units: { types: { grunt: { is: orc, traits: { moods: { calm: { start: 50 } } } } } }
            """
        );
        using var sim = new Sim(1, data, SimStart.Empty);

        var save = sim.DescribeSave();

        Assert.Contains("key moods.calm", EntityNames(save));
        Assert.Contains("key feelings.calm", AllNames(save, Renamed(save.KeyTable, "moods", "feelings")));
    }

    [Fact]
    public void A_table_gives_a_key_one_line()
    {
        var table = new SavedKeyTable();

        var first = table.Of("traits.a");

        Assert.Equal(first, table.Of("traits.a"));
        Assert.NotEqual(first, table.Of("traits.b"));
        Assert.NotEqual(table.Of("value", first), table.Of("value", table.Of("traits.b")));
    }

    [Fact]
    public void A_name_keeps_its_literal_text_a_hole_for_a_key_and_a_mark_on_a_list()
    {
        var table = new SavedKeyTable();
        var a = table.Of("traits.a");
        var b = table.Of("traits.b");
        var name = new SavedTextBuilder().Text("add ").Key(a).Text(" of ").List([b, a]).Build();

        Assert.Equal("add traits.a of [traits.a, traits.b]", name.Whole(table.Keys));
        Assert.Equal("add <key> of <key>", name.Shape("<key>"));
        Assert.Equal("add traits.a of [traits.a, traits.b]#2", name.WithTwin(2).Whole(table.Keys));
        Assert.Equal("add traits.a of [traits.a, traits.b]", name.WithTwin(2).Alike(table.Keys));
        Assert.Equal(
            "source add traits.a of [traits.a, traits.b]#2",
            name.WithTwin(2).After("source ").Whole(table.Keys)
        );
        Assert.Equal("traits.a", SavedText.OfKey(a).Whole(table.Keys));
        Assert.Equal("sim", SavedText.Of("sim").Whole(table.Keys));
    }

    [Fact]
    public void A_stat_in_a_name_is_a_part_of_its_traits_key()
    {
        var table = Described().KeyTable;

        var stat = ValueEnumerable.Range(0, table.Count).First(l => SavedKey.Whole(table, l) == "traits.grit.value");

        Assert.Equal("value", table[stat].Text);
        Assert.Equal("traits.grit", SavedKey.Whole(table, table[stat].Owner));
    }

    [Fact]
    public void A_name_a_list_holds_twice_is_found_each_time_it_repeats()
    {
        Assert.Equal(["bits: a", "bits: a"], SaveKit.Repeats("bits", ["a", "b", "a", "a"]));
        Assert.Empty(SaveKit.Repeats("bits", ["a", "b"]));
    }

    [Fact]
    public void A_sim_with_no_hooks_describes_no_effect()
    {
        using var sim = Loum.Tests.Core.TestSims.New();

        Assert.Empty(sim.DescribeSave().Effects);
    }

    [Fact]
    public void A_sim_with_no_system_of_a_game_describes_no_stream()
    {
        using var sim = new Sim(1, Data, SimStart.Empty);

        Assert.Empty(sim.DescribeSave().Streams);
    }

    [Fact]
    public void A_sims_event_kind_with_no_field_list_is_said()
    {
        // Its declarations with none of its components: what no generated definition does.
        var game = new GameDefinition(Loum.Tests.LoumGame.Definition.Shapes, static _ => { });
        var load = GameData.Load([("data.yaml", "sim: { ticks_per_second: 20 }\n")], game, Assets);
        using var sim = new Sim(1, load.Data!, SimStart.Empty); // !: its one line has no error

        var refused = Assert.Throws<InvalidOperationException>(sim.DescribeSave);

        Assert.Contains("Poked", refused.Message);
    }

    [Fact]
    public void A_component_of_words_the_world_never_registered_has_no_name_here()
    {
        using var sim = Beasts.New(Data);

        var refused = Assert.Throws<ArgumentException>(() =>
            sim.World.NameOf(new WordsComponent(ulong.MaxValue, 1, ComponentKind.State))
        );

        Assert.Contains("isn't this world's", refused.Message);
    }

    [Theory]
    [InlineData(ComponentKind.State)]
    [InlineData(ComponentKind.SharedState)]
    [InlineData(ComponentKind.Sparse)]
    public void A_component_a_save_holds_cant_register_without_its_field_list(ComponentKind kind)
    {
        using var world = new World();

        var refused = Assert.Throws<InvalidOperationException>(() =>
            ComponentRegistration.Register<Reach>(world, kind)
        );

        Assert.Contains("decision 387", refused.Message);
    }

    [Fact]
    public void A_default_position_is_none_as_a_default_Ref_is()
    {
        Assert.True(default(GaugeRef).IsNone);
        Assert.True(default(ZoneRef).IsNone);
        Assert.True(default(EffectRef).IsNone);
        Assert.Equal(-1, default(GaugeRef).Index);
        Assert.Equal(-1, default(ZoneRef).Index);
        Assert.Equal(-1, default(EffectRef).Index);
        Assert.Equal(default, new GaugeRef(-1));
        Assert.Equal(default, new ZoneRef(-1));
        Assert.Equal(default, new EffectRef(-1));
    }

    [Fact]
    public void A_zeroed_zone_is_none_on_a_unit_and_a_template_too()
    {
        Assert.Equal(-1, default(GaugeZone).Index);
        Assert.True(default(GaugeZone).Zone.IsNone);
        Assert.Equal(default(GaugeZone), GaugeZone.None);
        Assert.True(default(TemplateAverage).Zone.IsNone);
        Assert.Equal(default(TemplateAverage), TemplateAverage.Empty);
    }

    [Fact]
    public void A_position_made_from_a_place_keeps_it_and_shows_it()
    {
        Assert.Equal(
            (2, false, "Gauge(2)"),
            (new GaugeRef(2).Index, new GaugeRef(2).IsNone, new GaugeRef(2).ToString())
        );
        Assert.Equal((0, false, "Zone(0)"), (new ZoneRef(0).Index, new ZoneRef(0).IsNone, new ZoneRef(0).ToString()));
        Assert.Equal(
            (3, false, "Effect(3)"),
            (new EffectRef(3).Index, new EffectRef(3).IsNone, new EffectRef(3).ToString())
        );
    }

    [Fact]
    public void What_a_position_none_shows_says_so()
    {
        Assert.Equal("Gauge(none)", default(GaugeRef).ToString());
        Assert.Equal("Zone(none)", default(ZoneRef).ToString());
        Assert.Equal("Effect(none)", default(EffectRef).ToString());
        Assert.Equal("Ref<PlaceEntry>(none)", default(Ref<PlaceEntry>).ToString());
    }

    [Fact]
    public void A_Ref_shows_what_it_points_at_by_its_place()
    {
        var den = Data.Find<PlaceEntry>("den").AsRef;

        Assert.Equal($"Ref<PlaceEntry>({den.Index})", den.ToString());
    }

    [Fact]
    public void A_position_below_none_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(static () => new GaugeRef(-2));
        Assert.Throws<ArgumentOutOfRangeException>(static () => new ZoneRef(-2));
        Assert.Throws<ArgumentOutOfRangeException>(static () => new EffectRef(-2));
    }

    [Fact]
    public void A_game_makes_a_gauge_and_a_zone_from_its_data()
    {
        var calm = Data.Stat(new StatKey("calm", "value"));

        Assert.Equal(new GaugeRef(0), Data.GaugeRefOf(calm));
        Assert.Equal(new ZoneRef(0), Data.ZoneRefOf(calm, Data.Find<TraitEntry>("uneasy")));
        Assert.Equal(new ZoneRef(1), Data.ZoneRefOf(calm, Data.Find<TraitEntry>("serene")));
    }

    [Fact]
    public void A_stat_with_no_zones_has_no_gauge_and_a_zone_it_doesnt_have_is_refused()
    {
        var grit = Data.Stat(new StatKey("grit", "value"));
        var calm = Data.Stat(new StatKey("calm", "value"));

        Assert.Contains("no zones", Assert.Throws<ArgumentException>(() => Data.GaugeRefOf(grit)).Message);
        var uneasy = Data.Find<TraitEntry>("uneasy");
        Assert.Contains("no zones", Assert.Throws<ArgumentException>(() => Data.ZoneRefOf(grit, uneasy)).Message);
        var brave = Data.Find<TraitEntry>("brave");
        Assert.Contains("no zone `brave`", Assert.Throws<ArgumentException>(() => Data.ZoneRefOf(calm, brave)).Message);
    }

    [Fact]
    public void A_field_list_of_another_size_than_the_structs_is_refused()
    {
        using var world = new World();

        var refused = Assert.Throws<InvalidOperationException>(() =>
            ComponentRegistration.Register<Nest>(world, ComponentKind.State, "Nest", 1, 3, [])
        );

        Assert.Contains("decision 387", refused.Message);
    }

    [Fact]
    public void A_field_list_for_what_a_save_doesnt_hold_is_refused()
    {
        using var world = new World();

        var refused = Assert.Throws<InvalidOperationException>(() =>
            ComponentRegistration.Register<Reach>(world, ComponentKind.Fixed, "Reach", 1, 4, [])
        );

        Assert.Contains("a save holds no such component", refused.Message);
    }

    [Fact]
    public void An_event_kinds_field_list_is_noted_once_a_world()
    {
        using var world = new World();
        ComponentRegistration.RegisterEvent<Reach>(world, "Reach", 1, 4, []);

        Assert.Throws<InvalidOperationException>(() =>
            ComponentRegistration.RegisterEvent<Reach>(world, "Reach", 1, 4, [])
        );
    }
}
