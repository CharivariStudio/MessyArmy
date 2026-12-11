using Loum.Authoring;
using Loum.TestSupport;
using Messy.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Messy's trait components (decision 511, amended by #327): the committed <c>Messy/Game/Generated/TraitComponents.g.cs</c>
/// is what Loum's tool writes from Messy's data before Messy.Game compiles, reading its names with no game, and what the
/// bake, reading it whole with Messy's declarations, checks; data edited without a build to write them again fails here
/// as it fails CI.
/// </summary>
public sealed class TraitComponentsFileTests : IDisposable
{
    private const string Namespace = "Messy.Game.TraitComponents";

    private static readonly string Committed = Path.Combine(
        GameDataFileTests.Root,
        "Messy",
        "Game",
        "Generated",
        "TraitComponents.g.cs"
    );

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("messy-traits-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string Copy(string text)
    {
        var path = Path.Combine(_folder.FullName, "TraitComponents.g.cs");
        File.WriteAllText(path, text);
        return path;
    }

    private static (int Code, string Output) Tool(string folder, string file, string mode)
    {
        var output = new StringWriter();
        var code = TraitComponentsCommand.Run([folder, file, Namespace, mode], output);
        return (code, output.ToString());
    }

    [Fact]
    public void The_committed_trait_components_are_what_the_data_writes_read_for_its_names_or_whole()
    {
        var copy = Copy(File.ReadAllText(Committed));

        var (code, output) = Tool(GameDataFileTests.Folder, copy, "refuse");
        var (baked, said) = DataKit.Bake(
            GameDataFileTests.Folder,
            Path.Combine(_folder.FullName, "Content.g.cs"),
            "Messy.Content",
            LoumGame.Definition,
            Path.Combine(GameDataFileTests.Root, "Messy", "Art"),
            copy,
            Namespace
        );

        Assert.True(code == 0, output);
        Assert.True(baked == 0, said);
        Assert.Equal(File.ReadAllText(Committed), File.ReadAllText(copy));
    }

    [Fact]
    public void A_stale_file_is_refused_in_ci_and_written_again_elsewhere()
    {
        var stale = File.ReadAllText(Committed)
            .Replace("struct Berserk;", "struct Berserker;", StringComparison.Ordinal);
        var copy = Copy(stale);

        var (refused, said) = Tool(GameDataFileTests.Folder, copy, "refuse");
        var kept = File.ReadAllText(copy);
        var (written, output) = Tool(GameDataFileTests.Folder, copy, "write");

        Assert.Equal(1, refused);
        Assert.Contains(
            "error LOUMDATA: The trait components aren't what " + GameDataFileTests.Folder + " writes (decision 511)",
            said,
            StringComparison.Ordinal
        );
        Assert.Equal(stale, kept);
        Assert.True(written == 0, output);
        Assert.Equal(File.ReadAllText(Committed), File.ReadAllText(copy));
    }

    [Fact]
    public void A_trait_added_with_a_stat_to_a_copy_of_the_data_is_written_with_it()
    {
        var data = Directory.CreateDirectory(Path.Combine(_folder.FullName, "Data"));
        foreach (var file in Directory.GetFiles(GameDataFileTests.Folder, "*.yaml", SearchOption.AllDirectories))
        {
            var to = Path.Combine(data.FullName, Path.GetRelativePath(GameDataFileTests.Folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!); // !: a file's folder
            File.Copy(file, to);
        }
        var traits = Path.Combine(data.FullName, "traits.yaml");
        File.WriteAllText(
            traits,
            File.ReadAllText(traits)
                .Replace(
                    "  types:\n",
                    "  types:\n    stubborn:\n      stats:\n        will: { start: 10 }\n",
                    StringComparison.Ordinal
                )
        );
        var copy = Copy(File.ReadAllText(Committed));

        var (code, output) = Tool(data.FullName, copy, "write");

        Assert.True(code == 0, output);
        Assert.Contains(
            "[global::Loum.Ecs.TraitComponent(\"stubborn\", \"will\")]\npublic readonly partial struct Stubborn;",
            File.ReadAllText(copy),
            StringComparison.Ordinal
        );
    }
}
