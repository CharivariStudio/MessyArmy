#if TOOLS
using Godot;

namespace Loum.GodotKit.Editor;

/// <summary>One of the kit's editor tools, in Project &gt; Tools &gt; Loum and in the Loum dock.</summary>
/// <param name="Name">Its name, the menu item's and the dock button's.</param>
/// <param name="Description">What it does, in a sentence: the dock shows it, the menu as a tooltip.</param>
/// <param name="Run">Runs it for the game: whether it did what it says, and what it says, a warning's line
/// starting <see cref="ToolsDock.Warning"/>.</param>
internal sealed record KitTool(
    string Name,
    string Description,
    Func<EditorGame, (bool Done, IReadOnlyList<string> Lines)> Run
);

/// <summary>
/// The Loum dock: each of the kit's tools with a button, what it does and what it said when it last ran (from the dock,
/// the menu or by itself), and the tools' editor settings as boxes following them. Built by
/// <see cref="LoumEditorPlugin"/>, which runs the tools. The dock in the editor is a plain <see cref="EditorDock"/>,
/// no script of ours on it, so nothing of this assembly stays in the editor's tree when it reloads.
/// </summary>
internal sealed class ToolsDock
{
    /// <summary>How a tool's line that's a warning starts.</summary>
    public const string Warning = "warning: ";

    // Each tool's result label, by its name.
    private readonly Dictionary<string, Label> _results = new(StringComparer.Ordinal);

    // Each setting's box, with its key in the editor's settings.
    private readonly List<(string Key, CheckBox Box)> _boxes = [];

    private readonly Callable _settingsChanged;

    /// <summary>Its tools' rows, each button running its tool through <paramref name="run"/>, and the settings' boxes.</summary>
    /// <param name="tools">The kit's tools, in the order shown.</param>
    /// <param name="run">Runs a tool, as its menu item does.</param>
    /// <param name="settings">Each editor setting shown as a box: its key in the editor's settings and its label.</param>
    public ToolsDock(
        IReadOnlyList<KitTool> tools,
        Action<KitTool> run,
        IReadOnlyList<(string Key, string Label)> settings
    )
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(settings);
        Dock = new EditorDock
        {
            Title = "Loum",
            LayoutKey = "Loum",
            DefaultSlot = EditorDock.DockSlot.RightBl,
        };

        var scale = EditorInterface.Singleton.GetEditorScale();
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        var rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", (int)(8 * scale));
        scroll.AddChild(rows);
        Dock.AddChild(scroll);

        foreach (var tool in tools)
        {
            var button = new Button { Text = tool.Name, TooltipText = tool.Description };
            button.Pressed += () => run(tool);
            rows.AddChild(button);
            rows.AddChild(Wrapped(tool.Description));
            var result = Wrapped("Not run yet.");
            _results[tool.Name] = result;
            rows.AddChild(result);
            rows.AddChild(new HSeparator());
        }

        var editor = EditorInterface.Singleton.GetEditorSettings();
        foreach (var (key, label) in settings)
        {
            var box = new CheckBox
            {
                Text = label,
                ButtonPressed = editor.GetSetting(key).AsBool(),
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            box.Toggled += on => EditorInterface.Singleton.GetEditorSettings().SetSetting(key, on);
            rows.AddChild(box);
            _boxes.Add((key, box));
        }

        // A setting changed in Editor Settings too: the boxes follow it, as the plugin does.
        _settingsChanged = Callable.From(Follow);
        editor.Connect(EditorSettings.SignalName.SettingsChanged, _settingsChanged);
    }

    /// <summary>The dock the plugin adds to the editor.</summary>
    public EditorDock Dock { get; }

    /// <summary>What a tool said when it last ran, coloured by how it went, with the time it ran.</summary>
    public void Said(KitTool tool, bool done, IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(tool);
        ArgumentNullException.ThrowIfNull(lines);
        if (!_results.TryGetValue(tool.Name, out var result))
            return;
        var warned = false;
        foreach (var line in lines)
            warned |= line.StartsWith(Warning, StringComparison.Ordinal);
        var colour = EditorInterface
            .Singleton.GetEditorTheme()
            .GetColor(
                !done ? "error_color"
                    : warned ? "warning_color"
                    : "success_color",
                "Editor"
            );
        result.Text = $"{Time.GetTimeStringFromSystem()}, {(done ? "done" : "failed")}:\n{string.Join('\n', lines)}";
        result.AddThemeColorOverride("font_color", colour);
        result.Modulate = Colors.White;
    }

    /// <summary>Gone from the editor: its signal cut and its nodes freed now, before the assembly may unload.</summary>
    public void Free()
    {
        var editor = EditorInterface.Singleton.GetEditorSettings();
        if (editor.IsConnected(EditorSettings.SignalName.SettingsChanged, _settingsChanged))
            editor.Disconnect(EditorSettings.SignalName.SettingsChanged, _settingsChanged);
        Dock.Free();
    }

    private void Follow()
    {
        var editor = EditorInterface.Singleton.GetEditorSettings();
        foreach (var (key, box) in _boxes)
            box.SetPressedNoSignal(editor.GetSetting(key).AsBool());
    }

    // A line of text wrapped to the dock's width, dimmed until it says something of its own.
    private static Label Wrapped(string text) =>
        new()
        {
            Text = text,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Modulate = new Color(1, 1, 1, 0.7f),
        };
}
#endif
