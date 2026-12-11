using Loum.TestSupport;
using Messy.Game;

namespace Messy.Tests.Data;

/// <summary>
/// Messy's trait components (decision 511): the committed <c>Messy/Game/Generated/TraitComponents.g.cs</c> is what the
/// bake writes from Messy's data, so data edited without a Debug build to write them again fails here as it fails a
/// Release build and CI; a stale file is refused, or written again with the build stopping once.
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

    private (int Code, string Output) Bake(string traits, bool rewrite) =>
        DataKit.Bake(
            GameDataFileTests.Folder,
            Path.Combine(_folder.FullName, "Content.g.cs"),
            "Messy.Content",
            LoumGame.Definition,
            Path.Combine(GameDataFileTests.Root, "Messy", "Art"),
            traits,
            Namespace,
            rewrite
        );

    private string Copy(string text)
    {
        var path = Path.Combine(_folder.FullName, "TraitComponents.g.cs");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void The_committed_trait_components_are_what_the_data_writes()
    {
        var copy = Copy(File.ReadAllText(Committed));

        var (code, output) = Bake(copy, rewrite: false);

        Assert.True(code == 0, output);
        Assert.Equal(File.ReadAllText(Committed), File.ReadAllText(copy));
    }

    [Fact]
    public void A_stale_file_is_refused_where_a_build_doesnt_rewrite_it()
    {
        var stale = File.ReadAllText(Committed)
            .Replace("struct Berserk;", "struct Berserker;", StringComparison.Ordinal);
        var copy = Copy(stale);

        var (code, output) = Bake(copy, rewrite: false);

        Assert.Equal(1, code);
        Assert.Contains(
            "error LOUMDATA: The trait components aren't what the data writes (decision 511)",
            output,
            StringComparison.Ordinal
        );
        Assert.Equal(stale, File.ReadAllText(copy));
    }

    [Fact]
    public void A_stale_file_is_written_again_and_the_build_stops_once()
    {
        var copy = Copy("// an older data's\n");

        var (first, said) = Bake(copy, rewrite: true);
        var (second, output) = Bake(copy, rewrite: true);

        Assert.Equal(1, first);
        Assert.Contains(
            "The trait components changed with the data (decision 511): written; build again",
            said,
            StringComparison.Ordinal
        );
        Assert.Equal(File.ReadAllText(Committed), File.ReadAllText(copy));
        Assert.True(second == 0, output);
    }
}
