#if TOOLS
using System.Runtime.Loader;
using Godot;
using Loum.Presentation;

namespace Loum.GodotKit.Editor;

/// <summary>
/// The kit's editor plugin (#143): its tools grouped in Project &gt; Tools &gt; Loum and in the Loum dock, each run
/// only when pressed (Write sounds also when a bank is reimported, unless its box in the dock is unticked), saying what
/// it did in the Output panel and in the dock; and on saving a scene whose root is a
/// ticked <see cref="FootprintNode"/>, its element's footprint written (#149, <see cref="FootprintSave"/>) in the
/// background, in turn (Loum's <see cref="DataWrites"/>), behind a progress window blocking the editor once they have
/// run <see cref="ProgressAfter"/>, said in the Output panel. Enabled in the project's settings
/// (<c>addons/loum_godot/plugin.cfg</c>); the game is found through <see cref="EditorGame.Setting"/>.
/// </summary>
[Tool]
public sealed partial class LoumEditorPlugin : EditorPlugin
{
    // How a tool's line that's a warning starts.
    private const string Warning = ToolsDock.Warning;

    // The submenu's name, under Project > Tools.
    private const string Menu = "Loum";

    // The editor setting (each user's own) that has Write sounds run when a bank is reimported.
    private const string SoundsOnReimport = "loum/sounds/write_on_bank_reimport";

    // The editor settings the dock shows as boxes: each one's key and label.
    private static readonly (string Key, string Label)[] Settings =
    [
        (SoundsOnReimport, "Write sounds when a bank is reimported"),
    ];

    // How long a save's write runs before its progress window shows, in milliseconds: a quick one never flashes it.
    private const ulong ProgressAfter = 300;

    // The saves' footprints, written in turn off the editor's thread, the bake's lock held meanwhile (decision 448).
    private readonly DataWrites _writes = new(ProjectSettings.GlobalizePath($"res://{WriteLock.LockFile}"));

    // The kit's tools, the menu's items by their index. Made with the plugin, not in _EnterTree: an assembly reload
    // makes a new plugin, its fields fresh, and connects the menu's handler to it without entering the tree again.
    private readonly KitTool[] _tools;

    // Write sounds among them, run when a bank is reimported.
    private readonly KitTool _sounds;

    // Godot objects, kept across an assembly reload (Godot saves and restores such fields): the new plugin finds them.
    private PopupMenu? _menu;

    private EditorDock? _dock;

    // The progress window, while it shows.
    private Window? _progress;

    // When the writes last began, from none running, by Time.GetTicksMsec.
    private ulong _busySince;

    // The plugin's assembly's load context, and what it does as it unloads: kept to undo it in _ExitTree.
    private readonly AssemblyLoadContext _context;
    private readonly Action<AssemblyLoadContext> _drainOnUnload;

    /// <summary>Its tools, ready before it enters the tree, and after an assembly reload makes it anew.</summary>
    public LoumEditorPlugin()
    {
        _sounds = new(
            SoundsTool.Name,
            "Writes the game's sound keys from its sounds, FMOD's banks (decision 479).",
            SoundsTool.Run
        );
        _tools =
        [
            new(
                FootprintTool.Name,
                "Writes each map object's footprint into the data from its scene's collision shapes (decision 437).",
                game =>
                {
                    Said(_writes.Drain()); // never beside a save's write: the saves before it come first
                    return FootprintTool.Run(game);
                }
            ),
            _sounds,
        ];

        // A reload doesn't call _ExitTree: the outgoing assembly waits for its writes as it unloads, so none is left
        // running, its lock held, in code that's gone. !: an assembly always has its load context.
        _context = AssemblyLoadContext.GetLoadContext(typeof(LoumEditorPlugin).Assembly)!;
        _drainOnUnload = _ => Said(_writes.Drain());
        _context.Unloading += _drainOnUnload;
    }

    /// <inheritdoc/>
    public override void _EnterTree()
    {
        var settings = EditorInterface.Singleton.GetEditorSettings();
        if (!settings.HasSetting(SoundsOnReimport))
            settings.SetSetting(SoundsOnReimport, true);
        settings.SetInitialValue(SoundsOnReimport, true, false);

        _menu = new PopupMenu();
        for (var i = 0; i < _tools.Length; i++)
        {
            _menu.AddItem(_tools[i].Name, i);
            _menu.SetItemTooltip(i, _tools[i].Description);
        }
        // Every handler a method of the plugin by name: a reload rebinds it to the new plugin (a closure it can't).
        _ = _menu.Connect(PopupMenu.SignalName.IdPressed, new Callable(this, MethodName.RunMenuItem));
        AddToolSubmenuItem(Menu, _menu);

        _dock = ToolsDock.Make(
            _tools,
            Settings,
            new Callable(this, MethodName.ToolPressed),
            new Callable(this, MethodName.BoxToggled)
        );
        AddDock(_dock);
        _ = settings.Connect(EditorSettings.SignalName.SettingsChanged, new Callable(this, MethodName.FollowSettings));

        SceneSaved += WriteSavedFootprint;
        EditorInterface.Singleton.GetResourceFilesystem().ResourcesReimported += WriteSoundsOnBanks;
    }

    /// <inheritdoc/>
    public override void _ExitTree()
    {
        SceneSaved -= WriteSavedFootprint;
        EditorInterface.Singleton.GetResourceFilesystem().ResourcesReimported -= WriteSoundsOnBanks;
        // The plugin disabled or the editor quitting (a reload doesn't come here: the constructor's Unloading does it).
        Said(_writes.Drain());
        _context.Unloading -= _drainOnUnload; // drained: a disabled plugin left for the next unload would leak
        var settings = EditorInterface.Singleton.GetEditorSettings();
        var follow = new Callable(this, MethodName.FollowSettings);
        if (settings.IsConnected(EditorSettings.SignalName.SettingsChanged, follow))
            settings.Disconnect(EditorSettings.SignalName.SettingsChanged, follow);
        CloseProgress();
        RemoveToolMenuItem(Menu);
        if (_menu is not null && IsInstanceValid(_menu)) // the editor may have freed it with its item
            _menu.QueueFree();
        _menu = null;
        if (_dock is null || !IsInstanceValid(_dock))
            return;
        RemoveDock(_dock);
        _dock.Free(); // now, not at the frame's end
        _dock = null;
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

    // A tool run: what it said in the Output panel, a warning for what it settled or couldn't do, and in the dock, shown
    // when it was asked for (the menu, the dock's button), left where it is when the tool ran by itself.
    private void Run(KitTool tool, bool show)
    {
        bool done;
        IReadOnlyList<string> lines;
        try
        {
            (done, lines) = tool.Run(EditorGame.Load());
        }
        catch (Exception error) // whatever failed, whoever ran it reads why, and the editor runs on
        {
            (done, lines) = (false, [error.Message]);
        }

        foreach (var line in lines)
        {
            if (done && !line.StartsWith(Warning, StringComparison.Ordinal))
                GD.Print($"{tool.Name}: {line}");
            else
                GD.PushWarning($"{tool.Name}: {line}");
        }

        if (_dock is null || !IsInstanceValid(_dock))
            return;
        ToolsDock.Said(_dock, tool.Name, done, lines);
        if (show)
            _dock.MakeVisible();
    }

    // A dock's button pressed: the tool at its index.
    private void ToolPressed(BaseButton button)
    {
        button.SetPressedNoSignal(false); // a toggle button, for its group's signal: never left pressed
        RunNamed(ToolsDock.ToolOf(button), "the dock's button");
    }

    // A dock's box ticked or unticked: the settings follow the boxes, every one stored, so which it was doesn't matter.
    private void BoxToggled(bool on)
    {
        _ = on;
        if (_dock is not null && IsInstanceValid(_dock))
            ToolsDock.Store(_dock);
    }

    // A setting changed in Editor Settings too: the dock's boxes follow it, as the plugin does.
    private void FollowSettings()
    {
        if (_dock is not null && IsInstanceValid(_dock))
            ToolsDock.Follow(_dock);
    }

    // A menu item pressed: its tool, by the item's text.
    private void RunMenuItem(long id) =>
        RunNamed(
            _menu is not null && IsInstanceValid(_menu) ? _menu.GetItemText(_menu.GetItemIndex((int)id)) : null,
            "the menu's item"
        );

    // The tool of that name, as the menu or the dock asks: by name, not place, so a reload that changed the tools
    // (the menu and the dock built by the code before it) runs the one asked or none.
    private void RunNamed(string? name, string from)
    {
        var index = Array.FindIndex(_tools, tool => tool.Name == name);
        if (index >= 0)
        {
            Run(_tools[index], show: true);
            return;
        }
        GD.PushError(
            $"[Loum] {from} '{name}' is no tool now: the tools changed since it was made, re-enable the plugin"
        );
    }

    // A bank rebuilt and reimported: the keys follow it, with no one to remember the tool.
    private void WriteSoundsOnBanks(string[] paths)
    {
        if (!EditorInterface.Singleton.GetEditorSettings().GetSetting(SoundsOnReimport).AsBool())
            return;
        foreach (var path in paths)
        {
            if (path.EndsWith(".bank", StringComparison.OrdinalIgnoreCase))
            {
                Run(_sounds, show: false);
                return;
            }
        }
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
