#if TOOLS
using Godot;

namespace Loum.GodotKit.Editor;

/// <summary>
/// Runs the kit's editor tools from the command line, as the editor's menu runs them, so that a script or a test
/// runs them without the editor's window:
/// <c>godot-mono --headless --path . res://addons/loum_godot/Editor/EditorTools.tscn -- footprints</c> (or
/// <c>sounds</c>, <c>looks</c>). It runs the tool named after <c>--</c>, prints what it said, and quits Godot: 0 when
/// the tool did what it says, 1 otherwise. Only the editor's builds have it: an exported game holds the scene, not
/// this code.
/// </summary>
/// <remarks>#143. The editor's builds are Godot's Debug ones, <c>TOOLS</c> defined.</remarks>
public sealed partial class EditorToolRunner : Node
{
    /// <summary>Made by Godot as it loads <c>EditorTools.tscn</c>, the scene a headless run starts.</summary>
    public EditorToolRunner() { }

    /// <summary>
    /// Runs the tool named on the command line after <c>--</c> (<c>footprints</c>, <c>sounds</c> or <c>looks</c>),
    /// prints what it said, and quits Godot: 0 when the tool did what it says, 1 when it didn't or failed, or when the
    /// command line names none of them alone.
    /// </summary>
    public override void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();
        int exit;
        try
        {
            exit = Run(args);
        }
        catch (Exception error) // whatever failed, the run ends saying it: a headless run that hangs does nothing
        {
            GD.PrintErr(error.Message);
            exit = 1;
        }
        GetTree().Quit(exit);
    }

    private static int Run(string[] args)
    {
        if (args is ["footprints"])
        {
            var (done, lines) = FootprintTool.Run(EditorGame.Load());
            foreach (var line in lines)
                GD.Print(line);
            return done ? 0 : 1;
        }
        if (args is ["sounds"])
        {
            var (done, lines) = SoundsTool.Run(EditorGame.Load());
            foreach (var line in lines)
                GD.Print(line);
            return done ? 0 : 1;
        }
        if (args is ["looks"])
        {
            var (done, lines) = LooksTool.Run(EditorGame.Load());
            foreach (var line in lines)
                GD.Print(line);
            return done ? 0 : 1;
        }
        GD.PrintErr(
            "usage: godot-mono --headless --path . res://addons/loum_godot/Editor/EditorTools.tscn -- footprints|sounds|looks"
        );
        return 1;
    }
}
#endif
