using System.Reflection;
using System.Text;
using Loum.Core;
using Messy.Game;
using Messy.Tests.Data;
using GameCommands = Messy.Game.LoumCommands; // the game's catalogue, not this assembly's own

namespace Messy.Tests.Presenter;

/// <summary>
/// The Manual is the list of what a presenter can send (#374): every command of Messy's catalogue, but the dev-only
/// ones, has its page, <c>Docs/Presenter/manual/commands/move-unit.md</c> for <c>move_unit</c>, in the Manual's
/// sidebar, pulling its examples from its snippets, <c>MoveUnit.cs</c>: how it's made, sent and answered, what the
/// player is told of each refusal, and a node that sends it. A command added without them fails here, naming what to
/// write. That each region pulled exists is <see cref="DocExamplesTests"/>' check.
/// </summary>
public sealed class CommandPagesTests
{
    // What every command's page pulls from its snippets: Make, Answer (Docs/Presenter/Snippets/Commands/), Node and
    // Refusals (Snippets/Kit/Commands/, which need Godot).
    private static readonly string[] Regions = ["Make", "Answer", "Refusals", "Node"];

    private static readonly string Manual = Path.Combine(GameDataFileTests.Root, "Docs", "Presenter", "manual");

    [Fact]
    public void Every_command_a_presenter_can_send_has_its_manual_page()
    {
        var toc = File.ReadAllText(Path.Combine(Manual, "toc.yml"));
        var devOnly = DevOnly();
        var pages = 0;
        foreach (var command in GameCommands.Catalogue.Commands)
        {
            if (devOnly.Contains(command.Name))
                continue; // a cheat: no release build has it
            pages++;
            var page = $"commands/{command.Name.Replace('_', '-')}.md";
            var path = Path.Combine(Manual, page);
            Assert.True(
                File.Exists(path),
                $"`{command.Name}` has no page in the Manual: write Docs/Presenter/manual/{page}, "
                    + "as the other commands' are."
            );
            Assert.True(
                toc.Contains($"href: {page}", StringComparison.Ordinal),
                $"`{command.Name}`'s page isn't in the Manual's sidebar: list {page} in Docs/Presenter/manual/toc.yml, "
                    + "under \"Commands and rejections\"."
            );
            var text = File.ReadAllText(path);
            var snippets = $"{Pascal(command.Name)}.cs";
            foreach (var region in Regions)
            {
                Assert.True(
                    text.Contains($"/{snippets}#{region})]", StringComparison.Ordinal),
                    $"`{command.Name}`'s page pulls no {region} example: write a #region {region} in its {snippets} "
                        + $"and pull it with [!code-csharp[](…/{snippets}#{region})]."
                );
            }
        }

        Assert.True(pages > 0, "Messy's catalogue has no command a presenter can send: the test reads the wrong one.");
    }

    // The console names of Messy's dev-only commands, which a debug build's catalogue holds and a release build's
    // leaves out: by [ConsoleName], or the type's name in snake_case, as the catalogue names them.
    private static HashSet<string> DevOnly()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in typeof(MoveUnit).Assembly.GetTypes())
        {
            if (type.GetCustomAttribute<DevOnlyAttribute>() is not null)
                names.Add(type.GetCustomAttribute<ConsoleNameAttribute>()?.Name ?? Snake(type.Name));
        }
        return names;
    }

    // MoveUnit → move_unit, AddHP → add_hp: Loum.Generators' rule (DataGenerator.Snake), which the catalogue names a
    // command by, an acronym kept whole.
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

    // move_unit → MoveUnit.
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
