#if TOOLS
using Godot;
using Loum.Presentation;

namespace Loum.GodotKit.Editor;

/// <summary>
/// The kit's editor plugin (#143): its tools in Project &gt; Tools and as buttons in the editor's toolbar, each run
/// only when pressed, saying in the Output panel and in a dialog what it did; and on saving a scene whose root is a
/// ticked <see cref="FootprintNode"/>, its element's footprint written (#149, <see cref="FootprintSave"/>) in the
/// background, in turn (Loum's <see cref="DataWrites"/>), behind a progress window blocking the editor once they have
/// run <see cref="ProgressAfter"/>, said in the Output panel. Enabled in the project's settings
/// (<c>addons/loum_godot/plugin.cfg</c>); the game is found through <see cref="EditorGame.Setting"/>.
/// </summary>
[Tool]
public sealed partial class LoumEditorPlugin : EditorPlugin
{
    // How a tool's line that's a warning starts.
    private const string Warning = "warning: ";

    // How long a save's write runs before its progress window shows, in milliseconds: a quick one never flashes it.
    private const ulong ProgressAfter = 300;

    // The saves' footprints, written in turn off the editor's thread, the bake's lock held meanwhile (decision 448).
    private readonly DataWrites _writes = new(ProjectSettings.GlobalizePath($"res://{WriteLock.LockFile}"));

    private Button? _footprints;

    // The progress window, while it shows.
    private Window? _progress;

    // When the writes last began, from none running, by Time.GetTicksMsec.
    private ulong _busySince;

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
        SceneSaved += WriteSavedFootprint;
        AddToolMenuItem(SoundsTool.Name, Callable.From(WriteSounds));
        EditorInterface.Singleton.GetResourceFilesystem().ResourcesReimported += WriteSoundsOnBanks;
    }

    /// <inheritdoc/>
    public override void _ExitTree()
    {
        SceneSaved -= WriteSavedFootprint;
        EditorInterface.Singleton.GetResourceFilesystem().ResourcesReimported -= WriteSoundsOnBanks;
        RemoveToolMenuItem(SoundsTool.Name);
        // An assembly reload or the editor's quitting: no write is left running in an assembly that goes.
        Said(_writes.Drain());
        CloseProgress();
        RemoveToolMenuItem(FootprintTool.Name);
        if (_footprints is null)
            return;
        RemoveControlFromContainer(CustomControlContainer.Toolbar, _footprints);
        _footprints.QueueFree();
        _footprints = null;
    }

    /// <inheritdoc/>
    // Polls the saves' writes while they run, and stops itself once none does: Godot starts it when ready, a save
    // again.
    public override void _Process(double delta)
    {
        Said(_writes.Finished());
        if (!_writes.Busy)
        {
            CloseProgress();
            SetProcess(false);
        }
        else if (_progress is null && Time.GetTicksMsec() - _busySince >= ProgressAfter)
        {
            ShowProgress();
        }
    }

    // Project > Tools > Write sounds: what it said in the Output panel, a warning for what it settled or couldn't do.
    private static void WriteSounds()
    {
        bool done;
        IReadOnlyList<string> lines;
        try
        {
            (done, lines) = SoundsTool.Run(EditorGame.Load());
        }
        catch (Exception error) // whatever failed, the designer reads why, and the editor runs on
        {
            (done, lines) = (false, [error.Message]);
        }

        foreach (var line in lines)
        {
            if (done && !line.StartsWith(Warning, StringComparison.Ordinal))
                GD.Print($"{SoundsTool.Name}: {line}");
            else
                GD.PushWarning($"{SoundsTool.Name}: {line}");
        }
    }

    // A bank rebuilt and reimported: the keys follow it, with no one to remember the tool.
    private static void WriteSoundsOnBanks(string[] paths)
    {
        foreach (var path in paths)
        {
            if (path.EndsWith(".bank", StringComparison.OrdinalIgnoreCase))
            {
                WriteSounds();
                return;
            }
        }
    }

    private void WriteFootprints()
    {
        Said(_writes.Drain()); // never beside a save's write: the saves before it come first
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

    // Decision 443: the scene is saved already; what it gives is read now, on the editor's thread, and written in the
    // background after the saves before it, polled by _Process.
    private void WriteSavedFootprint(string path)
    {
        if (FootprintSave.Saved(path) is not { } saved)
            return;
        Said(_writes.Finished()); // one finished and not polled yet: the window's wait starts from this one
        if (!_writes.Busy)
            _busySince = Time.GetTicksMsec();
        _writes.Add(saved.Finish);
        SetProcess(true);
    }

    // What the saves' writes said, in the Output panel, a failure as a warning there and on its node (FootprintPreview
    // reads it), never a dialog in the way of a save.
    private static void Said(List<(bool Done, IReadOnlyList<string> Lines)> writes)
    {
        foreach (var (done, lines) in writes)
        {
            foreach (var line in lines)
            {
                if (line.StartsWith(Warning, StringComparison.Ordinal))
                    GD.PushWarning($"{FootprintSave.Name}: {line[Warning.Length..]}");
                else if (done)
                    GD.Print($"{FootprintSave.Name}: {line}");
                else
                    GD.PushWarning($"{FootprintSave.Name}: {line}");
            }
        }
    }

    // A modal window, its bar moving, once the saves' writes have run ProgressAfter: from then the editor takes no
    // click nor key until they're done (decision 443); its close button does nothing.
    private void ShowProgress()
    {
        var scale = EditorInterface.Singleton.GetEditorScale();
        var margin = new MarginContainer();
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        foreach (var side in new[] { "left", "top", "right", "bottom" })
            margin.AddThemeConstantOverride($"margin_{side}", (int)(12 * scale));
        margin.AddChild(
            new ProgressBar
            {
                Indeterminate = true,
                ShowPercentage = false,
                SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            }
        );
        _progress = new Window
        {
            Title = "Writing footprints…",
            Exclusive = true,
            Transient = true,
            Unresizable = true,
        };
        _progress.AddChild(margin);
        EditorInterface.Singleton.PopupDialogCentered(_progress, new Vector2I((int)(360 * scale), (int)(64 * scale)));
    }

    private void CloseProgress()
    {
        if (_progress is null)
            return;
        _progress.Hide();
        _progress.QueueFree();
        _progress = null;
    }
}
#endif
