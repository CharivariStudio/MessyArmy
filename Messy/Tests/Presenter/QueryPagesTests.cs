using System.Reflection;
using System.Text;
using Loum.Core;
using Messy.Tests.Data;
using GameCommands = Messy.Game.LoumCommands; // the game's catalogue, not this assembly's own

namespace Messy.Tests.Presenter;

/// <summary>
/// The Manual is the list of what a presenter can ask (decision 517): every query of Loum's catalogue and Messy's has
/// its page, <c>Docs/Presenter/manual/queries/crew-of.md</c> for <c>crew_of</c>, in the Manual's sidebar under "Asking
/// the sim", pulling its example from its snippet, <c>Queries/CrewOf.cs</c>: how a view asks it and reads its answer.
/// The dev-only ones, a debug view's (#381), are a dev build's catalogue's alone, and several asked together share one
/// snippet. A query added without them fails here, naming what to write, as <see cref="CommandPagesTests"/> does for
/// commands.
/// </summary>
public sealed class QueryPagesTests
{
    private static readonly string Manual = Path.Combine(GameDataFileTests.Root, "Docs", "Presenter", "manual");

    [Fact]
    public void Every_query_a_presenter_can_ask_has_its_manual_page()
    {
        var toc = File.ReadAllText(Path.Combine(Manual, "toc.yml"));
        var devOnly = DevOnly();
        var pages = 0;
        foreach (var query in CommandCatalogue.Combine(Loum.LoumCommands.Catalogue, GameCommands.Catalogue).Queries)
        {
            pages++;
            var page = $"queries/{query.Name.Replace('_', '-').Replace('.', '-')}.md";
            var path = Path.Combine(Manual, page);
            Assert.True(
                File.Exists(path),
                $"`{query.Name}` has no page in the Manual: write Docs/Presenter/manual/{page}, as the other queries' are."
            );
            Assert.True(
                toc.Contains($"href: {page}", StringComparison.Ordinal),
                $"`{query.Name}`'s page isn't in the Manual's sidebar: list {page} in Docs/Presenter/manual/toc.yml, "
                    + "under \"Asking the sim\"."
            );
            // A debug view's queries asked together share one example: theirs is pulled from any query's snippet.
            var snippets = $"{Pascal(query.Name)}.cs";
            var pulled = devOnly.Contains(query.Name)
                ? PullsAnAsk(File.ReadAllText(path))
                : File.ReadAllText(path).Contains($"/Queries/{snippets}#Ask)]", StringComparison.Ordinal);
            Assert.True(
                pulled,
                $"`{query.Name}`'s page pulls no Ask example: write a #region Ask in Docs/Presenter/Snippets/Queries/"
                    + $"{snippets} and pull it with [!code-csharp[](…/Queries/{snippets}#Ask)]."
            );
        }

        Assert.True(pages > 0, "Loum's and Messy's catalogues have no query: the test reads the wrong ones.");
#if LOUM_NAMES
        Assert.True(devOnly.Count > 0, "No query is marked [DevOnly]: the debug views' are (#381).");
#endif
    }

    // Whether a page pulls an Ask region from one of the queries' snippets.
    private static bool PullsAnAsk(string page)
    {
        var at = page.IndexOf("/Queries/", StringComparison.Ordinal);
        return at >= 0 && page.IndexOf(".cs#Ask)]", at, StringComparison.Ordinal) > at;
    }

    // The console names of the dev-only queries, which a debug build's catalogue holds and a release build's leaves out:
    // by [ConsoleName], or the type's name in snake_case, as the catalogue names them.
    private static HashSet<string> DevOnly()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        Assembly[] assemblies = [typeof(Loum.Presentation.CrewOf).Assembly, typeof(Messy.Game.MoveUnit).Assembly];
        foreach (var assembly in assemblies)
        {
            foreach (var type in assembly.GetTypes())
            {
                if (type.GetCustomAttribute<DevOnlyAttribute>() is not null)
                    names.Add(type.GetCustomAttribute<ConsoleNameAttribute>()?.Name ?? Snake(type.Name));
            }
        }
        return names;
    }

    // CrewOf → crew_of: Loum.Generators' rule (DataGenerator.Snake), which the catalogue names a query by.
    private static string Snake(string name)
    {
        var snake = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                var afterLower = i > 0 && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]));
                var endsAcronym =
                    i > 0 && char.IsUpper(name[i - 1]) && i + 1 < name.Length && char.IsLower(name[i + 1]);
                if (afterLower || endsAcronym)
                    snake.Append('_');
            }
            snake.Append(char.ToLowerInvariant(c));
        }
        return snake.ToString();
    }

    // crew_of → CrewOf.
    private static string Pascal(string name)
    {
        var pascal = new StringBuilder();
        foreach (var word in name.Split('_', '.'))
        {
            if (word.Length > 0)
                pascal.Append(char.ToUpperInvariant(word[0])).Append(word.AsSpan(1));
        }
        return pascal.ToString();
    }
}
