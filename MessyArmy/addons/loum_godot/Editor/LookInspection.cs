#if TOOLS
using System.Globalization;
using Godot;
using Loum.Presentation.Looks;

namespace Loum.GodotKit.Editor;

/// <summary>
/// What the inspector shows of a look's slot the data owns (decision 100): its source, from the resource's metadata
/// (<see cref="LookSources"/>), and how Edit in YAML opens that file at that line. Godot's external editor when it's set
/// (Editor Settings &gt; Text Editor &gt; External), its arguments made as Godot makes them for a script; else the file
/// selected in the FileSystem dock and its line said in the Output panel: Godot 4.8 opens a text file in its own editor
/// from there, but gives a plugin no way to open one at a line; a data folder outside the project, its full path. Kept apart from <see cref="LooksInspector"/>'s controls,
/// so the smoke run checks it.
/// </summary>
internal static class LookInspection
{
    /// <summary>
    /// Where the data sets <paramref name="look"/>'s property <paramref name="property"/>: the file, from the data
    /// folder, and its line; null when the data doesn't own it (the artist's), or the look holds no sources.
    /// </summary>
    public static (string File, int Line)? Source(GodotObject look, string property)
    {
        ArgumentNullException.ThrowIfNull(look);
        ArgumentNullException.ThrowIfNull(property);
        if (
            !look.HasMeta(LookSources.Metadata)
            || look.GetMeta(LookSources.Metadata).Obj is not Godot.Collections.Dictionary sources
            || !sources.TryGetValue(property, out var source)
            || !LookSources.TryParse(source.AsString(), out var file, out var line)
        )
        {
            return null;
        }
        return (file, line);
    }

    /// <summary>
    /// Whether <paramref name="look"/> is a look Write looks wrote, or a block of one, a sub-resource of its <c>.tres</c>
    /// (decision 518): it holds the data's sources, even none.
    /// </summary>
    public static bool IsLook(GodotObject look) => look is Resource && look.HasMeta(LookSources.Metadata);

    /// <summary>The line under a slot the data owns: <c>set in buildings.yaml:24</c>.</summary>
    public static string Shown(string file, int line) => $"set in {LookSources.Of(file, line)}";

    /// <summary>
    /// The arguments Godot gives its external editor for <paramref name="file"/> at <paramref name="line"/> and
    /// <paramref name="column"/> (both from 1), from its flags (<c>text_editor/external/exec_flags</c>): <c>{project}</c>,
    /// <c>{file}</c>, <c>{line}</c> and <c>{col}</c> replaced in any case, split at spaces outside double quotes, the file
    /// added last when no argument names <c>{file}</c> in that case, as Godot's script editor does.
    /// </summary>
    public static List<string> Arguments(string flags, string project, string file, int line, int column)
    {
        ArgumentNullException.ThrowIfNull(flags);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(file);
        var text = Replace(Replace(flags, "{line}", Number(Math.Max(line, 1))), "{col}", Number(Math.Max(column, 1)))
            .Trim()
            .Replace("\\\\", "\\", StringComparison.Ordinal);
        var arguments = new List<string>();
        var named = false;
        if (text.Length > 0)
        {
            var from = 0;
            var count = 0;
            var quoted = false;
            for (var i = 0; i <= text.Length; i++) // one past the end, where Godot's string has its terminator
            {
                var c = i < text.Length ? text[i] : '\0';
                if (c == '"' && (i == 0 || text[i - 1] != '\\'))
                {
                    if (!quoted)
                        from++;
                    quoted = !quoted;
                }
                else if (c == '\0' || (!quoted && c == ' '))
                {
                    var argument = text.Substring(from, count);
                    named |= argument.Contains("{file}", StringComparison.Ordinal); // as Godot looks: in this case only
                    arguments.Add(Replace(Replace(argument, "{project}", project), "{file}", file));
                    from = i + 1;
                    count = 0;
                }
                else
                {
                    count++;
                }
            }
        }
        if (!named)
            arguments.Add(file);
        return arguments;
    }

    /// <summary>
    /// The data's <paramref name="file"/> (from the data folder <paramref name="data"/>, a <c>res://</c> path) opened at
    /// <paramref name="line"/>, as <see cref="LookInspection"/> says: what to say of it in the Output panel.
    /// </summary>
    public static string Open(string data, string file, int line)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(file);
        var res = $"{data.TrimEnd('/')}/{file}";
        var path = ProjectSettings.GlobalizePath(res);
        var settings = EditorInterface.Singleton.GetEditorSettings();
        if (
            settings.GetSetting("text_editor/external/use_external_editor").AsBool()
            && settings.GetSetting("text_editor/external/exec_path").AsString() is { Length: > 0 } editor
        )
        {
            var arguments = Arguments(
                settings.GetSetting("text_editor/external/exec_flags").AsString(),
                ProjectSettings.GlobalizePath("res://").TrimEnd('/'),
                path,
                line,
                1
            );
            return OS.CreateProcess(editor, [.. arguments]) >= 0
                ? $"{LookSources.Of(file, line)} opened in {editor}"
                : $"{editor} couldn't be started, set in Editor Settings > Text Editor > External: open {LookSources.Of(file, line)} by hand";
        }
        // A data folder outside the project (res://../Messy/Data) has no place in the FileSystem dock.
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(Path.GetFullPath(ProjectSettings.GlobalizePath("res://")), StringComparison.Ordinal))
        {
            return $"{LookSources.Of(file, line)}: {full} is outside Godot's project, so only an external editor opens it (Editor Settings > Text Editor > External): open it there, or by hand, at line {line}";
        }
        EditorInterface.Singleton.SelectFile(res);
        return $"{LookSources.Of(file, line)}: double-click it in the FileSystem dock to open it in Godot's editor, and go to line {line} (Godot opens a file at a line only in an external editor: Editor Settings > Text Editor > External)";
    }

    // A whole number as Godot writes one in a flag.
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    // Godot's `replacen`: every occurrence, in any letter case.
    private static string Replace(string text, string what, string with) =>
        text.Replace(what, with, StringComparison.OrdinalIgnoreCase);
}
#endif
