using System.Text.RegularExpressions;
using Messy.Tests.Data;

namespace Messy.Tests.Presenter;

/// <summary>
/// The doc comments' examples (decision 514, #339): each <c>&lt;code source&gt;</c> names a file of the repo, and its
/// <c>region</c>, when it has one, a region of it, as DocFX reads them from the repo's root (its
/// <c>codeSourceBasePath</c>). The Manual's pages too (#340): each <c>[!code-csharp[](path#region)]</c> names a file
/// from its page's folder, and a region of it. DocFX renders a missing region as an empty block, saying nothing: this
/// says it. And each type's link back to its Manual page (<c>Docs/Presenter/apilinks/</c>), which DocFX doesn't
/// check, names a page the Manual has.
/// </summary>
public sealed partial class DocExamplesTests
{
    // Where the presenter's surface is documented: Loum's, the kit's, Messy's presenter's and its commands'.
    private static readonly string[] Folders = ["Loum", "MessyArmy", "Messy"];

    // SoftwareBrewer (Loum/extern, decision 518): the team's library, a submodule outside our rules and our docs.
    private static readonly string Extern =
        Path.Combine(GameDataFileTests.Root, "Loum", "extern") + Path.DirectorySeparatorChar;

    // A <code ...> element, its attributes in any order, over several /// lines if it's wrapped.
    [GeneratedRegex(@"<code\b[^>]*>")]
    private static partial Regex CodeElement();

    [GeneratedRegex(@"\b(?<name>source|region)\s*=\s*""(?<value>[^""]*)""")]
    private static partial Regex CodeAttribute();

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
                if (file.StartsWith(Extern, StringComparison.Ordinal))
                    continue;
                foreach (Match code in CodeElement().Matches(File.ReadAllText(file)))
                {
                    var (source, region) = ((string?)null, (string?)null);
                    foreach (Match attribute in CodeAttribute().Matches(code.Value))
                    {
                        if (attribute.Groups["name"].Value == "source")
                            source = attribute.Groups["value"].Value;
                        else
                            region = attribute.Groups["value"].Value;
                    }

                    if (source is null)
                        continue; // code written inline
                    examples++;
                    var where = $"{Path.GetRelativePath(GameDataFileTests.Root, file)}'s example {source}#{region}";
                    var path = Path.Combine(GameDataFileTests.Root, source);
                    Assert.True(File.Exists(path), $"{where}: no such file.");
                    if (region is null)
                        continue; // the whole file
                    var lines = File.ReadAllLines(path).AsValueEnumerable().Select(static line => line.Trim());
                    Assert.True(lines.Contains($"#region {region}"), $"{where}: the file has no such region.");
                }
            }
        }

        Assert.True(examples > 0, "No doc comment has an example: the search looks in the wrong place.");
    }

    // A Manual page's code pulled from a file, DocFX's `[!code-csharp[](../Snippets/Session.cs#StartAndStep)]`: its
    // path from the page, and its region after the #, when it has one.
    [GeneratedRegex(@"\[!code-[\w-]+\[[^\]]*\]\((?<path>[^)#]+)(?:#(?<region>[^)]+))?\)\]")]
    private static partial Regex ManualCode();

    [Fact]
    public void Every_manual_snippet_names_a_region_of_a_file_of_the_repo()
    {
        var manual = Path.Combine(GameDataFileTests.Root, "Docs", "Presenter", "manual");
        var snippets = 0;
        foreach (var page in Directory.EnumerateFiles(manual, "*.md", SearchOption.AllDirectories))
        {
            foreach (Match code in ManualCode().Matches(File.ReadAllText(page)))
            {
                snippets++;
                var (source, region) = (code.Groups["path"].Value, code.Groups["region"]);
                var where = $"{Path.GetRelativePath(GameDataFileTests.Root, page)}'s snippet {code.Value}";
                var path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(page)!, source)); // !: a file's folder
                Assert.True(File.Exists(path), $"{where}: no such file.");
                if (!region.Success)
                    continue; // the whole file
                var lines = File.ReadAllLines(path).AsValueEnumerable().Select(static line => line.Trim());
                Assert.True(lines.Contains($"#region {region.Value}"), $"{where}: the file has no such region.");
            }
        }

        Assert.True(snippets > 0, "No Manual page pulls a snippet: the search looks in the wrong place.");
    }

    // A type's link back to its Manual page, in Docs/Presenter/apilinks/: every link, then its shape,
    // `../manual/looks.html`, from the API's folder to the Manual's built page, in a folder of it for a command's
    // (`../manual/commands/move-unit.html`).
    [GeneratedRegex(@"linkId:\s*(?<link>\S+)")]
    private static partial Regex ApiLink();

    [GeneratedRegex(@"^\.\./manual/(?<page>[\w-]+(?:/[\w-]+)*)\.html$")]
    private static partial Regex ManualPage();

    [Fact]
    public void Every_link_back_names_a_page_the_manual_has()
    {
        var presenter = Path.Combine(GameDataFileTests.Root, "Docs", "Presenter");
        var links = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(presenter, "apilinks"), "*.md"))
        {
            foreach (Match link in ApiLink().Matches(File.ReadAllText(file)))
            {
                links++;
                var target = link.Groups["link"].Value;
                var shape = ManualPage().Match(target);
                Assert.True(shape.Success, $"{Path.GetFileName(file)} links to {target}: write ../manual/<page>.html.");
                var page = shape.Groups["page"].Value;
                Assert.True(
                    File.Exists(Path.Combine(presenter, "manual", $"{page}.md")),
                    $"{Path.GetFileName(file)} links to manual/{page}.html: the Manual has no such page."
                );
            }
        }

        Assert.True(links > 0, "No type links back to the Manual: the search looks in the wrong place.");
    }
}
