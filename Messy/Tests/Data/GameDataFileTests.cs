using System.Text.RegularExpressions;
using Loum.Authoring;
using Loum.Values;
using Messy.Content;
using Messy.Game;

namespace Messy.Tests.Data;

/// <summary>The real game data, <c>Messy/Data</c>, read with Messy's declarations.</summary>
public sealed partial class GameDataFileTests
{
    /// <summary>The repo root, found from the test's folder upward.</summary>
    internal static readonly string Root = FindRoot();

    /// <summary>Messy's content: every <c>*.yaml</c> under it is the data.</summary>
    internal static readonly string Folder = Path.Combine(Root, "Messy", "Data");

    private static readonly DataLoad Load = GameData.LoadFolder(
        Folder,
        LoumGame.Definition,
        Path.Combine(Root, "Messy", "Art")
    );

    /// <summary>
    /// A folder of the data with <c>GD.yaml</c>'s text edited by <paramref name="edit"/>, for a test of a load or a
    /// reload across a data edit (s5a); the caller deletes it. An edit that leaves the text as it was fails here.
    /// </summary>
    internal static DirectoryInfo EditedFolder(Func<string, string> edit)
    {
        var text = File.ReadAllText(Path.Combine(Folder, "GD.yaml"));
        var edited = edit(text);
        Assert.NotEqual(text, edited);
        var folder = Directory.CreateTempSubdirectory("messy-edited-");
        WriteData(folder.FullName, edited);
        return folder;
    }

    /// <summary>
    /// Writes a data folder of <paramref name="text"/> as its <c>GD.yaml</c>, with the real data's generated files
    /// beside it (decision 441's <c>Generated/</c>), which a <c>GD.yaml</c> alone lacks.
    /// </summary>
    internal static void WriteData(string folder, string text)
    {
        File.WriteAllText(Path.Combine(folder, "GD.yaml"), text);
        var generated = Path.Combine(Folder, "Generated");
        foreach (var file in Directory.EnumerateFiles(generated, "*.yaml"))
        {
            var to = Path.Combine(folder, "Generated", Path.GetFileName(file));
            _ = Directory.CreateDirectory(Path.GetDirectoryName(to)!); // !: a file's folder
            File.Copy(file, to, overwrite: true);
        }
    }

    /// <summary>The data as <see cref="EditedFolder"/> edits it, loaded, which must load.</summary>
    internal static GameData Edited(Func<string, string> edit)
    {
        var folder = EditedFolder(edit);
        try
        {
            var load = GameData.LoadFolder(folder.FullName, LoumGame.Definition, Path.Combine(Root, "Messy", "Art"));
            Assert.True(load.Data is not null, string.Join("\n", load.Diagnostics));
            return load.Data;
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // The repo root, found from the test's folder upward: the data is read where it's written.
    private static string FindRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Messy.slnx")))
                return folder.FullName;
        }

        throw new InvalidOperationException("Messy.slnx isn't above the test's folder: run the tests from the repo.");
    }

    /// <summary>
    /// A YAML file cut into one text per top-level section, each section's entries in reverse when
    /// <paramref name="backwards"/>: the same content, written in another order. It reads our files'
    /// style only: every section a block mapping of <c>key:</c> entries indented by two spaces, a
    /// comment going with the entry above it.
    /// </summary>
    /// <exception cref="InvalidOperationException">A line indented by two spaces isn't an entry's <c>key:</c>.</exception>
    internal static List<string> Sections(IReadOnlyList<string> lines, bool backwards)
    {
        var sections = new List<(string Head, List<List<string>> Entries)>();
        foreach (var line in lines)
        {
            if (line.Length > 0 && line[0] is not (' ' or '#'))
            {
                sections.Add((line, []));
            }
            else if (sections.Count == 0)
            {
                continue; // the header's comments
            }
            else if (line.StartsWith("  ", StringComparison.Ordinal) && line.Length > 2 && line[2] is not (' ' or '#'))
            {
                if (!EntryKey().IsMatch(line))
                {
                    throw new InvalidOperationException(
                        $"`{line.Trim()}` isn't an entry's `key:`: the cut reads block mappings only."
                    );
                }

                sections[^1].Entries.Add([line]);
            }
            else if (sections[^1].Entries.Count > 0)
            {
                sections[^1].Entries[^1].Add(line);
            }
        }
        if (backwards)
        {
            foreach (var section in sections)
                section.Entries.Reverse();
        }
        return
        [
            .. sections
                .AsValueEnumerable()
                .Select(section =>
                    section
                        .Entries.AsValueEnumerable()
                        .SelectMany(static entry => entry)
                        .Prepend(section.Head)
                        .JoinToString("\n") + "\n"
                ),
        ];
    }

    [GeneratedRegex(@"\A  [a-z0-9_]+:")]
    private static partial Regex EntryKey();

    /// <summary>The real data, which must have no error.</summary>
    internal static GameData Data =>
        Load.Data
        ?? throw new InvalidOperationException(
            "The data has errors: "
                + Load.Diagnostics.AsValueEnumerable().Where(d => d.Severity == Severity.Error).JoinToString("\n")
        );

    [Fact]
    public void The_data_has_no_error_or_warning()
    {
        Assert.DoesNotContain(Load.Diagnostics, d => d.Severity != Severity.New);
    }

    [Fact]
    public void A_goblins_hunger_is_read_in_sim_units()
    {
        // A need is a named trait's stat, `value` (decisions 277 and 304), tuned by the goblin; code
        // names it by the bake's handle (decision 301).
        var key = Data.Stat(Stats.Hunger.Value);
        var stats = Data.Entry(Data.Id(Units.Goblin)).Traits.Keyed<StatData>();
        var hunger = Assert.Single(stats.ToArray(), stat => stat.Key == key).Data;
        Assert.Equal(10_000, hunger.Start); // 100, the trait's
        Assert.Equal(10_000, hunger.Max);
        Assert.Equal(new Rate(50, 5 * Data.TicksPerSecond), hunger.Decay); // 0.5 every 5s, the goblin's
    }

    [Fact]
    public void Each_faction_recruits_some_units()
    {
        foreach (var faction in Data.Entries<FactionEntry>())
            Assert.NotEqual(0, faction.Recruits.Count);
    }

    [Fact]
    public void Traits_not_implemented_yet_are_listed_as_new()
    {
        Assert.Contains(Load.Diagnostics, d => d.Severity == Severity.New && d.Subject == "destructible");
    }

    [Fact]
    public void A_decay_period_past_what_a_stat_holds_is_an_error_at_its_line()
    {
        var file = Path.Combine(Folder, "GD.yaml");
        var text = File.ReadAllText(file)
            .Replace(
                "decay: { amount: 1, every: 10s }",
                "decay: { amount: 1, every: 999999999s }",
                StringComparison.Ordinal
            );
        Assert.Contains("every: 999999999s", text, StringComparison.Ordinal); // the data still has such a decay to change

        var folder = Directory.CreateTempSubdirectory("messy-data-");
        DataLoad load;
        try
        {
            WriteData(folder.FullName, text);
            load = GameData.LoadFolder(folder.FullName, LoumGame.Definition, Path.Combine(Root, "Messy", "Art"));
        }
        finally
        {
            folder.Delete(recursive: true);
        }

        Assert.Contains(
            load.Diagnostics,
            static d =>
                d.Message.StartsWith("`every` is at most 53687091.15 s (decision 151)", StringComparison.Ordinal)
        );
    }
}
