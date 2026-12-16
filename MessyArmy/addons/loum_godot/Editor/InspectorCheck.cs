#if TOOLS
using Godot;

namespace Loum.GodotKit.Editor;

/// <summary>
/// The looks' inspector checked in the real editor, headless (decision 504):
/// <c>godot-mono --headless -e --path MessyArmy -- --inspect-looks</c>. A look of the game's looks folder whose data
/// owns a slot is inspected; each slot the data owns must show Godot's own editor for it, read-only, with its source
/// and an Edit in YAML button for its file and line; each slot the data leaves out its editor, editable. The editor
/// then quits, 0 when that held, 1 saying what didn't. What only the editor can show: the inspector asks its plugins
/// again for the editor a plugin makes, and sets each editor's read-only state after them.
/// </summary>
internal static class InspectorCheck
{
    /// <summary>The argument, after Godot's <c>--</c>, that runs it as the editor starts.</summary>
    public const string Argument = "--inspect-looks";

    /// <summary>
    /// The first look under <paramref name="game"/>'s looks folder, by path, whose data owns a slot and that leaves one
    /// to the artist; null when there's none.
    /// </summary>
    public static Resource? Look(EditorGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var folder = ProjectSettings.GlobalizePath(game.LooksFolder);
        if (game.LooksFolder.Length == 0 || !Directory.Exists(folder))
            return null;
        var files = Directory.GetFiles(folder, "*.tres", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (
                ResourceLoader.Load(ProjectSettings.LocalizePath(file)) is { } look
                && Slots(look) is { Count: > 0 } slots
                && slots.AsValueEnumerable().Any(slot => LookInspection.Source(look, slot) is not null)
                && slots.AsValueEnumerable().Any(slot => LookInspection.Source(look, slot) is null)
            )
            {
                return look;
            }
        }
        return null;
    }

    /// <summary>
    /// Whether the inspector, editing <paramref name="look"/> now, shows each of its slots as the data owns it or not;
    /// what it found, a line each, and what didn't hold.
    /// </summary>
    public static (bool Held, List<string> Lines) Check(EditorInspector inspector, Resource look)
    {
        ArgumentNullException.ThrowIfNull(inspector);
        ArgumentNullException.ThrowIfNull(look);
        var lines = new List<string>();
        var held = inspector.GetEditedObject() == look;
        var editors = new Dictionary<string, EditorProperty>(StringComparer.Ordinal);
        var buttons = new List<(string File, int Line)>();
        var shown = new List<string>();
        foreach (var node in inspector.FindChildren("*", "", true, false))
        {
            if (node is EditorProperty editor)
                editors[editor.GetEditedProperty()] = editor;
            else if (node is Button button && button.Text == "Edit in YAML")
                buttons.Add((button.GetMeta("loum_file").AsString(), button.GetMeta("loum_line").AsInt32()));
            else if (node is Label label && label.Text.StartsWith("set in ", StringComparison.Ordinal))
                shown.Add(label.Text);
        }
        foreach (var slot in Slots(look))
        {
            var source = LookInspection.Source(look, slot);
            if (!editors.TryGetValue(slot, out var editor))
            {
                lines.Add($"{slot}: no editor");
                held = false;
                continue;
            }
            var right = source is not { } owned
                ? !editor.ReadOnly
                : editor.ReadOnly
                    && buttons.Contains(owned)
                    && shown.Contains(LookInspection.Shown(owned.File, owned.Line));
            held &= right;
            lines.Add(
                source is { } at
                    ? $"{slot}: the data's, {(editor.ReadOnly ? "read-only" : "EDITABLE")}, {LookInspection.Shown(at.File, at.Line)}{(right ? "" : ", its source or its button MISSING")}"
                    : $"{slot}: the artist's, {(editor.ReadOnly ? "READ-ONLY" : "editable")}"
            );
        }
        return (held, lines);
    }

    // The look's slots: its script's properties the inspector shows and the resource stores.
    private static List<string> Slots(GodotObject look)
    {
        var slots = new List<string>();
        foreach (var property in look.GetPropertyList())
        {
            var usage = (PropertyUsageFlags)property["usage"].AsInt64();
            if (
                usage.HasFlag(PropertyUsageFlags.ScriptVariable)
                && usage.HasFlag(PropertyUsageFlags.Editor)
                && usage.HasFlag(PropertyUsageFlags.Storage)
            )
            {
                slots.Add(property["name"].AsString());
            }
        }
        return slots;
    }
}
#endif
