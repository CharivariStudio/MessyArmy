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
/// <see cref="LoumEditorPlugin"/>, which runs the tools. The dock is a plain <see cref="EditorDock"/>, no script of
/// ours on it, its buttons and boxes calling the plugin's methods by name: an assembly reload makes a new plugin
/// without entering the tree again, and only a Godot object and a callable naming a method on one survive it, never a
/// C# object or a closure. Its parts carry their tool's name or their setting's key as metadata, so a reload that
/// changed the tools finds them by what they are, not where they were; the buttons share a <see cref="ButtonGroup"/>,
/// whose signal names the button pressed (a C# callable binds no argument).
/// </summary>
internal static class ToolsDock
{
    /// <summary>How a tool's line that's a warning starts.</summary>
    public const string Warning = "warning: ";

    // The metadata a tool's button and result label hold its name in, and a box its setting's key.
    private static readonly StringName ToolMeta = "loum_tool";
    private static readonly StringName KeyMeta = "loum_key";

    /// <summary>
    /// The dock: each tool's row, its button calling <paramref name="pressed"/> with the button (its tool by
    /// <see cref="ToolOf"/>), and each setting's box calling <paramref name="toggled"/> (the boxes stored by
    /// <see cref="Store"/>).
    /// </summary>
    /// <param name="tools">The kit's tools, in the order shown.</param>
    /// <param name="settings">Each editor setting shown as a box: its key in the editor's settings, its label.</param>
    /// <param name="pressed">The plugin's method a button pressed calls: (BaseButton button).</param>
    /// <param name="toggled">The plugin's method a box ticked or unticked calls: (bool on).</param>
    public static EditorDock Make(
        IReadOnlyList<KitTool> tools,
        IReadOnlyList<(string Key, string Label)> settings,
        Callable pressed,
        Callable toggled
    )
    {
        ArgumentNullException.ThrowIfNull(tools);
        ArgumentNullException.ThrowIfNull(settings);
        var dock = new EditorDock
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
        dock.AddChild(scroll);

        // Toggle buttons, unpressed by the plugin as it runs the tool: a group's signal says which was pressed.
        var group = new ButtonGroup { AllowUnpress = true };
        _ = group.Connect(ButtonGroup.SignalName.Pressed, pressed);
        foreach (var tool in tools)
        {
            var button = new Button
            {
                Text = tool.Name,
                TooltipText = tool.Description,
                ToggleMode = true,
                ButtonGroup = group,
            };
            button.SetMeta(ToolMeta, tool.Name);
            rows.AddChild(button);
            rows.AddChild(Wrapped(tool.Description));
            var result = Wrapped("Not run yet.");
            result.SetMeta(ToolMeta, tool.Name);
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
            box.SetMeta(KeyMeta, key);
            _ = box.Connect(BaseButton.SignalName.Toggled, toggled);
            rows.AddChild(box);
        }

        return dock;
    }

    /// <summary>What the tool said when it last ran, coloured by how it went, timed; nothing without a row.</summary>
    public static void Said(EditorDock dock, string tool, bool done, IReadOnlyList<string> lines)
    {
        ArgumentNullException.ThrowIfNull(dock);
        ArgumentNullException.ThrowIfNull(lines);
        Label? result = null;
        foreach (var label in dock.FindChildren("*", nameof(Label), true, false))
        {
            if (label is Label found && Tagged(found, ToolMeta) == tool)
                result = found;
        }
        if (result is null)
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

    /// <summary>The name of the tool whose button this is; null for another button.</summary>
    public static string? ToolOf(BaseButton button)
    {
        ArgumentNullException.ThrowIfNull(button);
        return Tagged(button, ToolMeta);
    }

    /// <summary>The settings' boxes following the editor's settings, changed in Editor Settings too.</summary>
    public static void Follow(EditorDock dock)
    {
        ArgumentNullException.ThrowIfNull(dock);
        var editor = EditorInterface.Singleton.GetEditorSettings();
        foreach (var (key, box) in Boxes(dock))
            box.SetPressedNoSignal(editor.GetSetting(key).AsBool());
    }

    /// <summary>Each setting set from its box.</summary>
    public static void Store(EditorDock dock)
    {
        ArgumentNullException.ThrowIfNull(dock);
        var editor = EditorInterface.Singleton.GetEditorSettings();
        foreach (var (key, box) in Boxes(dock))
            editor.SetSetting(key, box.ButtonPressed);
    }

    // Every box of the dock with its setting's key.
    private static List<(string Key, CheckBox Box)> Boxes(EditorDock dock)
    {
        var boxes = new List<(string, CheckBox)>();
        foreach (var node in dock.FindChildren("*", nameof(CheckBox), true, false))
        {
            if (node is CheckBox box && Tagged(box, KeyMeta) is { } key)
                boxes.Add((key, box));
        }
        return boxes;
    }

    // The string a node holds in that metadata; null when it holds none.
    private static string? Tagged(Node node, StringName meta) =>
        node.HasMeta(meta) ? node.GetMeta(meta).AsString() : null;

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
