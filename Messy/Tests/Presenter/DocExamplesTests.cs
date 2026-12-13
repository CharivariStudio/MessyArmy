using System.Text.RegularExpressions;
using Messy.Tests.Data;

namespace Messy.Tests.Presenter;

/// <summary>
/// The doc comments' examples (decision 514, #339): each <c>&lt;code source region&gt;</c> names a file of the repo and
/// a region of it, as DocFX reads them from the repo's root (its <c>codeSourceBasePath</c>). DocFX says a missing file,
/// but renders a missing region as an empty block, saying nothing: this says it.
/// </summary>
public sealed partial class DocExamplesTests
{
    // Where the presenter's surface is documented: Loum's, the kit's, Messy's presenter's and its commands'.
    private static readonly string[] Folders = ["Loum", "addons", "Messy"];

    [GeneratedRegex(@"<code\s+source=""(?<source>[^""]+)""\s+region=""(?<region>[^""]+)""")]
    private static partial Regex CodeSource();

    [Fact]
    public void Every_example_names_a_region_of_a_file_of_the_repo()
    {
        var examples = 0;
        foreach (var folder in Folders)
        {
            foreach (
                var file in Directory.EnumerateFiles(
                    Path.Combine(GameDataFileTests.Root, folder),
                    "*.cs",
                    SearchOption.AllDirectories
                )
            )
            {
                foreach (Match code in CodeSource().Matches(File.ReadAllText(file)))
                {
                    examples++;
                    var (source, region) = (code.Groups["source"].Value, code.Groups["region"].Value);
                    var where = $"{Path.GetRelativePath(GameDataFileTests.Root, file)}'s example {source}#{region}";
                    var path = Path.Combine(GameDataFileTests.Root, source);
                    Assert.True(File.Exists(path), $"{where}: no such file.");
                    var lines = File.ReadAllLines(path).AsValueEnumerable().Select(static line => line.Trim());
                    Assert.True(lines.Contains($"#region {region}"), $"{where}: the file has no such region.");
                }
            }
        }

        Assert.True(examples > 0, "No doc comment has an example: the search looks in the wrong place.");
    }
}
