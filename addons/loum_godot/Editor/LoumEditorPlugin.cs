#if TOOLS
using Godot;

namespace Loum.GodotKit.Editor;

/// <summary>
/// The kit's editor plugin (#143): its tools in Project &gt; Tools and as buttons in the editor's toolbar, each run
/// only when pressed, saying in the Output panel and in a dialog what it did. Enabled in the project's settings
/// (<c>addons/loum_godot/plugin.cfg</c>); the game is found through <see cref="EditorGame.Setting"/>.
/// </summary>
[Tool]
public sealed partial class LoumEditorPlugin : EditorPlugin
{
    private Button? _footprints;

    /// <inheritdoc/>
    public override void _EnterTree()
    {
        AddToolMenuItem(FootprintTool.Name, Callable.From(WriteFootprints));
        _footprints = new Button
        {
            Text = FootprintTool.Name,
            TooltipText =
                "Writes each map object's footprint into the data from its scene's collision shapes (decision 437).",
            Flat = true,
        };
        _footprints.Pressed += WriteFootprints;
        AddControlToContainer(CustomControlContainer.Toolbar, _footprints);
    }

    /// <inheritdoc/>
    public override void _ExitTree()
    {
        RemoveToolMenuItem(FootprintTool.Name);
        if (_footprints is null)
            return;
        RemoveControlFromContainer(CustomControlContainer.Toolbar, _footprints);
        _footprints.QueueFree();
        _footprints = null;
    }

    private void WriteFootprints()
    {
        bool done;
        IReadOnlyList<string> lines;
        try
        {
            (done, lines) = FootprintTool.Run(EditorGame.Load());
        }
        catch (Exception error) // whatever failed, the artist reads why, and the editor runs on
        {
            (done, lines) = (false, [error.Message]);
        }
        foreach (var line in lines)
        {
            if (done && !line.StartsWith("warning:", StringComparison.Ordinal))
                GD.Print($"{FootprintTool.Name}: {line}");
            else
                GD.PushWarning($"{FootprintTool.Name}: {line}");
        }
        var dialog = new AcceptDialog { Title = FootprintTool.Name, DialogText = string.Join('\n', lines) };
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        EditorInterface.Singleton.PopupDialogCentered(dialog);
    }
}
#endif
