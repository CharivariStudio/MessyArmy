#if TOOLS
using Godot;
using Loum.Presentation;
using Loum.Presentation.Looks;

namespace Loum.GodotKit.Editor;

/// <summary>
/// "Write looks" (decision 504): the game's program's <c>looks &lt;data folder&gt;</c> run (Loum's <c>LookCommand</c>),
/// which writes each section's look class, each entry's <c>.tres</c> and the game's looks service into the game's looks
/// folder, keeping each asset slot the artist set in Godot, and lists the artist's to-do. Run from the editor's menu
/// and button (<see cref="LoumEditorPlugin"/>), headless (<see cref="EditorToolRunner"/>), and by the editor after a
/// build when the data changed. The bake's lock is held while it runs (decision 448), so a build started meanwhile
/// compiles the classes it writes, not half of them.
/// </summary>
internal static class LooksTool
{
    /// <summary>Its name, in the menu and on the button.</summary>
    public const string Name = "Write looks";

    /// <summary>How long its program may take before it's stopped (decision 448): every look, and maybe a slow first start.</summary>
    public static readonly TimeSpan ToolTime = TimeSpan.FromMinutes(1);

    /// <summary>The line it adds when the program wrote or removed a class: they're compiled code.</summary>
    public const string ClassesChanged =
        "warning: the looks' classes changed: build the project again (Godot's Build, or Play) to use them";

    /// <summary>
    /// Writes <paramref name="game"/>'s looks, the bake's lock held meanwhile: whether it did what it says, and what it
    /// said, a warning's line starting <see cref="ToolsDock.Warning"/>.
    /// </summary>
    public static (bool Done, IReadOnlyList<string> Lines) Run(EditorGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        if (game.LooksFolder.Length == 0)
            return (false, ["the game names no looks folder: override EditorGame.LooksFolder"]);
        var run = Prepare(game);
        var lockPath = ProjectSettings.GlobalizePath($"res://{WriteLock.LockFile}");
        List<string> lines;
        int exit;
        using (var held = WriteLock.Hold(lockPath))
        {
            (exit, lines) = ToolProgram.Run(run);
            if (held is null)
            {
                lines.Insert(
                    0,
                    $"{ToolsDock.Warning}`{lockPath}` couldn't be locked, so a build meanwhile may compile the classes before they're written"
                );
            }
        }
        if (lines.AsValueEnumerable().Any(static line => Classes(line)))
            lines.Add(ClassesChanged);
        return (exit == 0, lines);
    }

    /// <summary>
    /// The run of the game's program on its data folder, from the project's folder, within <see cref="ToolTime"/>,
    /// what it was writing beside the looks deleted from the looks folder if it's stopped: its Godot paths made whole
    /// here, on the editor's thread.
    /// </summary>
    public static ProgramRun Prepare(EditorGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var looks = ProjectSettings.GlobalizePath(game.LooksFolder);
        return new(
            game.Program,
            ProjectSettings.GlobalizePath("res://"),
            ["looks", ProjectSettings.GlobalizePath(game.DataFolder)],
            [],
            ToolTime,
            since => LookCommand.DeleteLeftovers(looks, since)
        );
    }

    /// <summary>
    /// What the program writes from, now (<see cref="LookCommand.Stamp"/>): the editor reruns it after a build when this
    /// isn't the stamp of the last run that wrote.
    /// </summary>
    public static string Stamp(EditorGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        return LookCommand.Stamp(ProjectSettings.GlobalizePath(game.DataFolder), game.Program);
    }

    // A line of the program saying it wrote or removed a class's file (`.../BuildingLook.cs: written`).
    private static bool Classes(string line) =>
        line.Contains(".cs: written", StringComparison.Ordinal)
        || line.Contains(".cs: removed", StringComparison.Ordinal);
}
#endif
