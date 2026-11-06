using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>A folder of data files, merged (decision 70), and what's reported as new (decision 76).</summary>
public class DataSetTests
{
    private static readonly SectionLayout[] Sections =
    [
        new("units", Single: false),
        new("factions", Single: false),
        new("sim", Single: true),
        new("traits", Single: false),
    ];

    private static (DataSet Data, Diagnostics Diagnostics) Load(params (string File, string Text)[] files)
    {
        var diagnostics = new Diagnostics();
        return (DataSet.Load(files, Sections, diagnostics), diagnostics);
    }

    private static string[] Ids(DataSet data, string section) =>
        [.. data.Entries(section).AsValueEnumerable().Select(entry => entry.Id)];

    [Fact]
    public void A_section_spreads_over_several_files()
    {
        var (data, diagnostics) = Load(
            ("units.yaml", "units:\n  types:\n    goblin: {}\n"),
            ("food.yaml", "units:\n  types:\n    cook: {}\nfactions:\n  types:\n    orc: {}\n")
        );

        Assert.Empty(diagnostics.Items);
        Assert.Equal(["cook", "goblin"], Ids(data, "units"));
        Assert.Equal(["orc"], Ids(data, "factions"));
    }

    [Fact]
    public void Which_file_holds_an_entry_changes_nothing()
    {
        var (together, _) = Load(("a.yaml", "units:\n  types:\n    orc: {}\n    goblin: {}\n    troll: {}\n"));
        var (apart, _) = Load(
            ("z.yaml", "units:\n  types:\n    goblin: {}\n"),
            ("b.yaml", "units:\n  types:\n    troll: {}\n    orc: {}\n")
        );

        Assert.Equal(["goblin", "orc", "troll"], Ids(together, "units"));
        Assert.Equal(Ids(together, "units"), Ids(apart, "units"));
    }

    [Fact]
    public void An_id_twice_across_files_is_reported_at_the_later_file()
    {
        var (data, diagnostics) = Load(
            ("b.yaml", "units:\n  types:\n    goblin: {}\n"),
            ("a.yaml", "units:\n  types:\n    goblin: {}\n")
        );

        var error = Assert.Single(diagnostics.Errors);
        Assert.Equal("b.yaml", error.Range.File);
        Assert.Contains("already in `units` at a.yaml:3", error.Message);
        Assert.Equal(["goblin"], Ids(data, "units"));
    }

    [Fact]
    public void The_same_id_in_two_sections_is_fine()
    {
        var (_, diagnostics) = Load(
            ("a.yaml", "units:\n  types:\n    goblin: {}\nfactions:\n  types:\n    goblin: {}\n")
        );

        Assert.Empty(diagnostics.Items);
    }

    [Fact]
    public void A_single_section_is_one_block_across_all_files()
    {
        var (data, diagnostics) = Load(
            ("a.yaml", "sim: { ticks_per_second: 20 }\n"),
            ("b.yaml", "sim: { ticks_per_second: 30 }\n")
        );

        var error = Assert.Single(diagnostics.Errors);
        Assert.Equal("b.yaml", error.Range.File);
        Assert.Contains("already written at a.yaml:1", error.Message);
        var sim = data.Single("sim");
        Assert.NotNull(sim);
        Assert.Equal("20", Assert.IsType<DataValue>(sim.Get("ticks_per_second")).Text);
    }

    [Fact]
    public void A_repeated_single_section_points_at_the_first_ones_key()
    {
        var (_, diagnostics) = Load(("a.yaml", "# settings\nsim:\n  ticks_per_second: 20\n"), ("b.yaml", "sim: {}\n"));

        Assert.Contains("already written at a.yaml:2", Assert.Single(diagnostics.Errors).Message);
    }

    [Fact]
    public void A_single_section_no_file_writes_is_null()
    {
        var (data, _) = Load(("a.yaml", "units: {}\n"));

        Assert.Null(data.Single("sim"));
    }

    [Theory]
    [InlineData("buildings")]
    [InlineData("sim")]
    public void Entries_of_a_section_not_declared_with_entries_is_refused(string section)
    {
        var (data, _) = Load(("a.yaml", ""));

        Assert.Throws<ArgumentException>(() => data.Entries(section));
    }

    [Theory]
    [InlineData("buildings")]
    [InlineData("units")]
    public void Single_of_a_section_not_declared_as_one_block_is_refused(string section)
    {
        var (data, _) = Load(("a.yaml", ""));

        Assert.Throws<ArgumentException>(() => data.Single(section));
    }

    [Fact]
    public void A_file_given_twice_is_refused()
    {
        Assert.Contains(
            "given twice",
            Assert.Throws<ArgumentException>(() => Load(("a.yaml", ""), ("a.yaml", ""))).Message
        );
    }

    [Fact]
    public void A_section_declared_twice_is_refused()
    {
        var error = Assert.Throws<ArgumentException>(() =>
            DataSet.Load([], [new("units", false), new("units", true)], new Diagnostics())
        );

        Assert.Contains("declared twice", error.Message);
    }

    [Fact]
    public void A_section_without_code_is_new_with_a_hint_when_close()
    {
        var (_, diagnostics) = Load(("a.yaml", "buildings: {}\nunts: {}\n"));

        Assert.Empty(diagnostics.Errors);
        Assert.Equal(
            ["`buildings` isn't implemented yet", "`unts` isn't implemented yet: did you mean `units`?"],
            diagnostics.New.AsValueEnumerable().Select(d => d.Message).ToArray()
        );
    }

    [Fact]
    public void An_entry_with_nothing_under_it_is_an_empty_entry()
    {
        var (data, diagnostics) = Load(("a.yaml", "units:\n  types:\n    goblin:\n"));

        Assert.Empty(diagnostics.Items);
        Assert.Empty(Assert.Single(data.Entries("units")).Fields.Pairs);
    }

    [Theory]
    [InlineData("units:\n")] // a section written with nothing under it
    [InlineData("units:\n  types:\n")] // its entries, none
    public void A_section_written_with_nothing_under_it_has_no_entries(string text)
    {
        var (data, diagnostics) = Load(("a.yaml", text));

        Assert.Empty(diagnostics.Items);
        Assert.Empty(data.Entries(text[..text.IndexOf(':', StringComparison.Ordinal)]));
    }

    [Fact]
    public void A_traits_zones_are_traits_of_their_own_named_where_written()
    {
        // Decisions 180 and 286: each zone of a trait's stat is a trait; the trait keeps its bound.
        var (data, diagnostics) = Load(
            (
                "a.yaml",
                "traits:\n  types:\n    calm: { stats: { value: { start: 0, zones: { low: { from: 0 }, high: { from: 50 } } } } }\n"
            )
        );

        Assert.Empty(diagnostics.Items);
        Assert.Equal(["calm", "high", "low"], Ids(data, "traits"));
        Assert.Equal(
            "traits.calm.stats.value.zones.high",
            data.Entries("traits").AsValueEnumerable().First(e => e.Id == "high").Shown
        );
        var stats = Assert.IsType<DataMap>(
            data.Entries("traits").AsValueEnumerable().First(e => e.Id == "calm").Fields.Get("stats")
        );
        var zones = Assert.IsType<DataMap>(Assert.IsType<DataMap>(stats.Get("value")).Get("zones"));
        Assert.Equal(["low", "high"], zones.Pairs.AsValueEnumerable().Select(static p => p.Key.Text).ToArray());
    }

    [Theory]
    [InlineData("units: [goblin]\n", "its entries under `types:`")]
    [InlineData("units:\n  types: [goblin]\n", "map of entries keyed by id")]
    [InlineData("units:\n  goblin: {}\n", "a section's entries go under `types:` (decision 285)")] // the shape before it
    [InlineData("traits:\n  calm: {}\n", "beside it, only `look_schema`.")] // named traits: no block (decision 291)
    [InlineData("units:\n  types:\n    goblin: 5\n", "map of fields")]
    [InlineData("sim: 20\n", "map of fields")]
    public void A_section_or_an_entry_of_the_wrong_shape_is_an_error(string text, string expected)
    {
        var (_, diagnostics) = Load(("a.yaml", text));

        Assert.Contains(expected, Assert.Single(diagnostics.Errors).Message);
    }

    [Fact]
    public void A_file_that_cant_be_read_doesnt_stop_the_others()
    {
        var (data, diagnostics) = Load(("a.yaml", "units: [\n"), ("b.yaml", "units:\n  types:\n    goblin: {}\n"));

        Assert.Single(diagnostics.Errors);
        Assert.Equal(["goblin"], Ids(data, "units"));
        Assert.True(data.Unreadable);
        Assert.False(Load(("b.yaml", "units:\n  types:\n    goblin: {}\n")).Data.Unreadable);
    }

    [Fact]
    public void A_file_that_cant_be_opened_is_an_error_and_the_others_load()
    {
        var folder = Directory.CreateTempSubdirectory("loum-data-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "units.yaml"), "units:\n  types:\n    goblin: {}\n");
            var broken = Path.Combine(folder.FullName, "broken.yaml");
            // Unreadable on each OS: Windows enforces a file held open with no sharing, Linux and
            // macOS don't, but fail on a link to nothing (Windows needs a privilege to make one).
            using var held = OperatingSystem.IsWindows()
                ? new FileStream(broken, FileMode.Create, FileAccess.ReadWrite, FileShare.None)
                : null;
            if (!OperatingSystem.IsWindows())
                File.CreateSymbolicLink(broken, Path.Combine(folder.FullName, "missing.yaml"));
            var diagnostics = new Diagnostics();

            var data = DataSet.LoadFolder(folder.FullName, Sections, diagnostics);
            held?.Dispose(); // before the folder is deleted

            var error = Assert.Single(diagnostics.Errors);
            Assert.Equal("broken.yaml", error.Range.File);
            Assert.Contains("Couldn't read the file", error.Message);
            Assert.Equal(["goblin"], Ids(data, "units"));
            Assert.True(data.Unreadable); // what it writes is unknown
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_folder_is_read_with_its_subfolders()
    {
        var folder = Directory.CreateTempSubdirectory("loum-data-");
        try
        {
            Directory.CreateDirectory(Path.Combine(folder.FullName, "food"));
            File.WriteAllText(Path.Combine(folder.FullName, "units.yaml"), "units:\n  types:\n    goblin: {}\n");
            File.WriteAllText(
                Path.Combine(folder.FullName, "food", "cooks.yaml"),
                "units:\n  types:\n    goblin: {}\n"
            );
            File.WriteAllText(Path.Combine(folder.FullName, "notes.md"), "not data");
            var diagnostics = new Diagnostics();

            DataSet.LoadFolder(folder.FullName, Sections, diagnostics);

            var error = Assert.Single(diagnostics.Errors);
            Assert.Equal("units.yaml", error.Range.File); // "food/cooks.yaml" sorts first
            Assert.Contains("at food/cooks.yaml:3", error.Message);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
