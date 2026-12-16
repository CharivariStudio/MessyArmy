#if TOOLS
using System.Runtime.Loader;
using Godot;
using Loum.Presentation;

namespace Loum.GodotKit.Editor;

/// <summary>
/// Editor only: the kit's editor plugin, which puts Loum's tools in Godot's editor:
/// <list type="bullet">
/// <item><description>
/// Write footprints, Write sounds and Write looks, in Project &gt; Tools &gt; Loum and in the Loum dock. Each runs when
/// pressed and says what it did in the Output panel and in the dock. Write sounds also runs when a bank is reimported,
/// and Write looks after a build when the data changed, each unless its box in the dock is unticked.
/// </description></item>
/// <item><description>
/// The inspector of a look, the data's slots shown read-only (<see cref="LooksInspector"/>).
/// </description></item>
/// <item><description>
/// A map object's footprint written each time its scene is saved, when the scene's root is a
/// <see cref="FootprintNode"/> with its box ticked. The write runs in the background and is said in the Output panel;
/// past 0.3 s, a progress window blocks the editor until it's done.
/// </description></item>
/// </list>
/// Enable it in Project Settings &gt; Plugins (<c>addons/loum_godot/plugin.cfg</c>); it finds the game through
/// <see cref="EditorGame.Setting"/>.
/// </summary>
/// <remarks>
/// #143; the looks' inspector is decision 504's, the footprint on saving #149's. The saves' writes run in turn
/// (Loum's <see cref="DataWrites"/>, the kit's <c>FootprintSave</c>), the bake's lock held meanwhile (decision 448).
/// </remarks>
[Tool]
public sealed partial class LoumEditorPlugin : EditorPlugin
{
    // How a tool's line that's a warning starts.
    private const string Warning = ToolsDock.Warning;

    // The submenu's name, under Project > Tools.
    private const string Menu = "Loum";

    // The editor setting (each user's own) that has Write sounds run when a bank is reimported.
    private const string SoundsOnReimport = "loum/sounds/write_on_bank_reimport";

    // The editor setting (each user's own) that has Write looks run after a build when the data changed (decision 504).
    private const string LooksAfterBuild = "loum/looks/write_after_build";

    // Where, in the project's editor metadata, the stamp of what Write looks last wrote from is (LookCommand.Stamp).
    private const string LooksSection = "loum";
    private const string LooksStamp = "looks_written_from";

    // The editor settings the dock shows as boxes: each one's key and label, each ticked unless unticked.
    private static readonly (string Key, string Label)[] Settings =
    [
        (SoundsOnReimport, "Write sounds when a bank is reimported"),
        (LooksAfterBuild, "Write looks after a build, when the data changed"),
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

    // Write looks among them, run after a build when the data changed.
    private readonly KitTool _looks;

    // Godot objects, kept across an assembly reload (Godot saves and restores such fields): the new plugin finds them.
    private PopupMenu? _menu;

    private EditorDock? _dock;

    private LooksInspector? _inspector;

    // The look or block the inspector check inspects, between its two steps; those it inspects next, a look's blocks
    // after it (decision 518); and whether all it checked held so far.
    private Resource? _checked;
    private readonly Queue<Resource> _toCheck = new();
    private bool _held;

    // The progress window, while it shows.
    private Window? _progress;

    // When the writes last began, from none running, by Time.GetTicksMsec.
    private ulong _busySince;

    // The plugin's assembly's load context, and what it does as it unloads: kept to undo it in _ExitTree.
    private readonly AssemblyLoadContext _context;
    private readonly Action<AssemblyLoadContext> _drainOnUnload;

    /// <summary>
    /// Made by Godot as the plugin is enabled, and made anew after each C# build reloads the editor's assemblies: its
    /// tools are ready before it enters the tree.
    /// </summary>
    public LoumEditorPlugin()
    {
        _sounds = new(
            SoundsTool.Name,
            "Writes the game's sound keys from its sounds, FMOD's banks (decision 479).",
            SoundsTool.Run
        );
        _looks = new(
            LooksTool.Name,
            "Writes each section's look class and each entry's look resource from the data, keeping the artist's slots (decision 504).",
            WriteLooks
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
            _looks,
        ];

        // A reload doesn't call _ExitTree: the outgoing assembly waits for its writes as it unloads, so none is left
        // running, its lock held, in code that's gone. !: an assembly always has its load context.
        _context = AssemblyLoadContext.GetLoadContext(typeof(LoumEditorPlugin).Assembly)!;
        _drainOnUnload = _ => Said(_writes.Drain());
        _context.Unloading += _drainOnUnload;

        // Made at the editor's start and after every build (an assembly reload): the looks follow a bake, once the
        // editor is ready.
        _ = CallDeferred(MethodName.WriteLooksAfterBuild);
    }

    /// <summary>
    /// When Play's build is done, writes the looks again before the game runs if the data changed, unless unticked in
    /// the Loum dock. Never stops Play: what failed is said in the Output panel.
    /// </summary>
    // The C# build comes first, decision 448.
    public override bool _Build()
    {
        WriteLooksAfterBuild();
        return true;
    }

    /// <summary>
    /// Puts the kit's tools in the editor: the looks' inspector, the tools' menu under Project > Tools > Loum, the Loum
    /// dock with its boxes, and the writes that follow the editor (a scene's footprint on saving it, the sounds when a
    /// bank is reimported).
    /// </summary>
    public override void _EnterTree()
    {
        var settings = EditorInterface.Singleton.GetEditorSettings();
        foreach (var (key, _) in Settings)
        {
            if (!settings.HasSetting(key))
                settings.SetSetting(key, true);
            settings.SetInitialValue(key, true, false);
        }

        _inspector = new LooksInspector();
        AddInspectorPlugin(_inspector);
        // The inspector checked headless, once the editor is up (InspectorCheck).
        if (OS.GetCmdlineUserArgs().AsSpan().Contains(InspectorCheck.Argument))
        {
            _ = GetTree()
                .CreateTimer(1)
                .Connect(SceneTreeTimer.SignalName.Timeout, new Callable(this, MethodName.InspectLook));
        }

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

    /// <summary>
    /// Takes the kit's tools out of the editor, the plugin disabled or the editor quitting, once the writes running
    /// have ended and been said.
    /// </summary>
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
        if (_inspector is not null && IsInstanceValid(_inspector))
            RemoveInspectorPlugin(_inspector);
        _inspector = null;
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

    /// <summary>
    /// Follows the footprints' writes a scene's save started, saying each as it ends, with a progress window while
    /// they take long; it stops itself once none runs, a save starting it again.
    /// </summary>
    // Godot starts it when ready.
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

    // Write looks, from the menu, the dock or after a build: the saves' footprints first, never beside it; once it wrote,
    // what it wrote from stamped in the project's editor metadata, and Godot's file system scanned, so the editor reloads
    // the looks it has open.
    private (bool Done, IReadOnlyList<string> Lines) WriteLooks(EditorGame game)
    {
        Said(_writes.Drain());
        var stamp = LooksTool.Stamp(game); // before the run: data changed while it runs is written again next time
        var (done, lines) = LooksTool.Run(game);
        if (done)
        {
            EditorInterface.Singleton.GetEditorSettings().SetProjectMetadata(LooksSection, LooksStamp, stamp);
            EditorInterface.Singleton.GetResourceFilesystem().Scan();
        }
        return (done, lines);
    }

    // After a build (an assembly reload at the editor's start and after each, and Play's), the looks written again when
    // the data or the program changed since they were last written, the bake having read that data (decision 504), unless
    // its box is unticked. A game with no looks or no program yet has nothing to write. Never throws: Play's _Build calls
    // it, and what failed is said, the game run all the same.
    private void WriteLooksAfterBuild()
    {
        var settings = EditorInterface.Singleton.GetEditorSettings();
        if (!settings.HasSetting(LooksAfterBuild) || !settings.GetSetting(LooksAfterBuild).AsBool())
            return;
        try
        {
            var game = EditorGame.Load();
            if (game.LooksFolder.Length == 0 || game.Program.Length == 0 || !File.Exists(game.Program))
                return;
            if (settings.GetProjectMetadata(LooksSection, LooksStamp, "").AsString() == LooksTool.Stamp(game))
                return;
        }
        catch (InvalidOperationException) // no game named: the tools say so when asked for
        {
            return;
        }
        catch (Exception error) // the data unreadable now (a file locked as it's saved): said, and tried after the next build
        {
            GD.PushWarning($"{LooksTool.Name}: whether the data changed couldn't be read: {error.Message}");
            return;
        }
        Run(_looks, show: false); // says what failed itself
    }

    // The inspector check's first step (InspectorCheck): a look the data owns a slot of, inspected; the check a moment
    // later, once the inspector has built its editors and set their read-only state.
    private void InspectLook()
    {
        try
        {
            if (InspectorCheck.Look(EditorGame.Load()) is not { } look)
            {
                GD.PrintErr("inspect-looks: no look whose data owns a slot and leaves one to the artist");
                GetTree().Quit(1);
                return;
            }
            _toCheck.Clear();
            _toCheck.Enqueue(look);
            _held = true;
            InspectNext();
        }
        catch (Exception error) // whatever failed, the run ends saying it: a headless run that hangs checks nothing
        {
            GD.PrintErr($"inspect-looks: {error.Message}");
            GetTree().Quit(1);
        }
    }

    // The inspector check's next look or block inspected, its check a moment later; once none is left, the editor quit
    // with what held.
    private void InspectNext()
    {
        if (!_toCheck.TryDequeue(out var next))
        {
            GD.Print($"inspect-looks: {(_held ? "ok" : "FAILED")}");
            GetTree().Quit(_held ? 0 : 1);
            return;
        }
        try
        {
            _checked = next;
            EditorInterface.Singleton.InspectObject(next);
            _ = GetTree()
                .CreateTimer(1)
                .Connect(SceneTreeTimer.SignalName.Timeout, new Callable(this, MethodName.CheckLook));
        }
        catch (Exception error) // whatever failed, the run ends saying it: a headless run that hangs checks nothing
        {
            GD.PrintErr($"inspect-looks: {error.Message}");
            GetTree().Quit(1);
        }
    }

    // The inspector check's last step for a look or a block: what the inspector shows of it, said; its blocks inspected
    // next (decision 518).
    private void CheckLook()
    {
        try
        {
            var (held, lines) = _checked is null
                ? (false, ["no look inspected"])
                : InspectorCheck.Check(EditorInterface.Singleton.GetInspector(), _checked);
            foreach (var line in lines)
                GD.Print($"inspect-looks: {_checked?.ResourcePath}: {line}");
            _held &= held;
            if (_checked is not null)
            {
                foreach (var block in InspectorCheck.Blocks(_checked))
                    _toCheck.Enqueue(block);
            }
        }
        catch (Exception error) // whatever failed, the run ends saying it: a headless run that hangs checks nothing
        {
            GD.PrintErr($"inspect-looks: {error.Message}");
            _held = false;
            _toCheck.Clear();
        }
        InspectNext();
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
