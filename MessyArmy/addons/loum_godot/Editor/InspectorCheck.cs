#if TOOLS
using Godot;

namespace Loum.GodotKit.Editor;

/// <summary>
/// The looks' inspector checked in the real editor, headless (decision 504):
/// <c>godot-mono --headless -e --path MessyArmy -- --inspect-looks</c>. A look of the game's looks folder whose data
/// owns a slot is inspected; each slot the data owns must show Godot's own editor for it, read-only, with its source
/// and an Edit in YAML button for its file and line; each slot the data leaves out its editor, editable; each block
/// (decision 518) its editor, editable, the block then inspected the same way. The editor then quits, 0 when that held,
/// 1 saying what didn't. What only the editor can show: the inspector asks its plugins again for the editor a plugin
/// makes, and sets each editor's read-only state after them.
/// </summary>
internal static class InspectorCheck
{
    /// <summary>The argument, after Godot's <c>--</c>, that runs it as the editor starts.</summary>
    public const string Argument = "--inspect-looks";

    /// <summary>
    /// The first look under <paramref name="game"/>'s looks folder, by path, whose data owns a slot and that leaves one
    /// to the artist, the first holding a block when one does; null when there's none.
    /// </summary>
    public static Resource? Look(EditorGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var folder = ProjectSettings.GlobalizePath(game.LooksFolder);
        if (game.LooksFolder.Length == 0 || !Directory.Exists(folder))
            return null;
        var files = Directory.GetFiles(folder, "*.tres", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        Resource? first = null;
        foreach (var file in files)
        {
            if (
                ResourceLoader.Load(ProjectSettings.LocalizePath(file)) is { } look
                && Slots(look) is { Count: > 0 } slots
                && slots.AsValueEnumerable().Any(slot => LookInspection.Source(look, slot) is not null)
                && slots
                    .AsValueEnumerable()
                    .Any(slot => LookInspection.Source(look, slot) is null && Block(look, slot) is null)
            )
            {
                if (Blocks(look).Count > 0)
                    return look;
                first ??= look;
            }
        }
        return first;
    }

    /// <summary>
    /// Each block of <paramref name="look"/> (decision 518), in the order of its slots: a slot holding a look's resource
    /// of its own, a sub-resource of the look's <c>.tres</c>, which the check inspects after the look.
    /// </summary>
    public static List<Resource> Blocks(GodotObject look)
    {
        ArgumentNullException.ThrowIfNull(look);
        var blocks = new List<Resource>();
        foreach (var slot in Slots(look))
        {
            if (Block(look, slot) is { } block)
                blocks.Add(block);
        }
        return blocks;
    }

    /// <summary>
    /// Whether the inspector, editing <paramref name="look"/> now, shows each of its slots as the data owns it or not,
    /// and each block's editable; what it found, a line each, and what didn't hold.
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
            if (Block(look, slot) is not null)
            {
                held &= !editor.ReadOnly;
                lines.Add($"{slot}: a block, {(editor.ReadOnly ? "READ-ONLY" : "editable")}, inspected next");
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

    // The block a look's slot holds: a look's resource of its own, a sub-resource Write looks wrote; null for any other
    // slot.
    private static Resource? Block(GodotObject look, string slot) =>
        look.Get(slot).Obj is Resource block && LookInspection.IsLook(block) ? block : null;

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
