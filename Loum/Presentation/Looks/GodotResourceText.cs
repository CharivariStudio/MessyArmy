using System.Globalization;
using System.Text;

namespace Loum.Presentation.Looks;

/// <summary>
/// A Godot text resource (<c>.tres</c>, format 3) as Godot 4.8 writes it, read as far as the look command needs
/// (decision 504): its header's attributes, its external resources, its sub-resources kept whole, and the main
/// resource's properties, each value kept as its text, however many lines it spans. Godot's own grammar, read so that an
/// artist's slots, set in the editor and saved there, survive a rewrite. Values are never interpreted but for the
/// references they hold and the data's sources (<see cref="Sources"/>).
/// </summary>
internal sealed class GodotResourceText
{
    private GodotResourceText(
        IReadOnlyList<(string Name, string Value)> header,
        IReadOnlyList<GodotExternal> externals,
        IReadOnlyList<GodotSubResource> subResources,
        IReadOnlyList<(string Name, string Value)> properties
    )
    {
        Header = header;
        Externals = externals;
        SubResources = subResources;
        Properties = properties;
    }

    /// <summary>The <c>[gd_resource ...]</c> line's attributes, in order, each value as written (a string unquoted).</summary>
    public IReadOnlyList<(string Name, string Value)> Header { get; }

    /// <summary>The <c>[ext_resource ...]</c> lines, in order.</summary>
    public IReadOnlyList<GodotExternal> Externals { get; }

    /// <summary>The <c>[sub_resource ...]</c> sections, in order, each kept whole.</summary>
    public IReadOnlyList<GodotSubResource> SubResources { get; }

    /// <summary>The <c>[resource]</c> section's properties, in order, each value's text as written.</summary>
    public IReadOnlyList<(string Name, string Value)> Properties { get; }

    /// <summary>A header attribute's value; null when the header has none of that name.</summary>
    public string? Attribute(string name)
    {
        foreach (var (key, value) in Header)
        {
            if (key == name)
                return value;
        }
        return null;
    }

    /// <summary>A property's value text; null when the main resource doesn't set it.</summary>
    public string? Property(string name) => Find(Properties, name);

    /// <summary>The sub-resource <paramref name="value"/>, a property's value, is: <c>SubResource("id")</c> alone; null when it's another value, or names one the file hasn't.</summary>
    public GodotSubResource? SubResource(string? value)
    {
        const string Call = "SubResource(\"";
        if (
            value is null
            || !value.StartsWith(Call, StringComparison.Ordinal)
            || !value.EndsWith("\")", StringComparison.Ordinal)
            || value.Length < Call.Length + 2
        )
        {
            return null;
        }
        var id = value[Call.Length..^2];
        foreach (var sub in SubResources)
        {
            if (sub.Id == id)
                return sub;
        }
        return null;
    }

    /// <summary>A property's value text in <paramref name="properties"/>; null when they don't set it.</summary>
    public static string? Find(IReadOnlyList<(string Name, string Value)> properties, string name)
    {
        ArgumentNullException.ThrowIfNull(properties);
        foreach (var (key, value) in properties)
        {
            if (key == name)
                return value;
        }
        return null;
    }

    /// <summary>
    /// The text of a Godot resource read; its line and why when it isn't one this reads (a resource of another kind than
    /// <c>gd_resource</c>, a section it doesn't know, a value never closed).
    /// </summary>
    /// <exception cref="FormatException">It isn't a text resource as Godot writes one.</exception>
    public static GodotResourceText Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var header = new List<(string, string)>();
        var externals = new List<GodotExternal>();
        var subs = new List<GodotSubResource>();
        var properties = new List<(string, string)>();
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var section = Section.None;
        StringBuilder? sub = null;
        string? subId = null;
        string? subHeader = null;
        List<(string, string)>? subProperties = null;
        var line = 0;
        while (line < lines.Length)
        {
            var at = line + 1;
            var current = lines[line];
            if (current.Length == 0 || current[0] == ';')
            {
                sub?.Append('\n');
                line++;
                continue;
            }
            if (current[0] == '[')
            {
                Close();
                var (tag, attributes) = Bracket(current, at);
                switch (tag)
                {
                    case "gd_resource" when section == Section.None:
                        header.AddRange(attributes);
                        section = Section.Header;
                        break;
                    case "ext_resource" when section is Section.Header or Section.External:
                        externals.Add(External(attributes, at));
                        section = Section.External;
                        break;
                    case "sub_resource" when section is Section.Header or Section.External or Section.Sub:
                        subId = Value(attributes, "id", at);
                        subHeader = current;
                        sub = new StringBuilder();
                        subProperties = [];
                        section = Section.Sub;
                        break;
                    case "resource" when section is Section.Header or Section.External or Section.Sub:
                        section = Section.Resource;
                        break;
                    default:
                        throw new FormatException(
                            $"line {at}: `[{tag}]` isn't where a Godot resource's sections go, or isn't one"
                        );
                }
                line++;
                continue;
            }
            if (section is not (Section.Sub or Section.Resource))
                throw new FormatException($"line {at}: a property outside the resource's sections");
            var equals = current.IndexOf(" = ", StringComparison.Ordinal);
            if (equals <= 0)
                throw new FormatException($"line {at}: not a property, `name = value`");
            var name = current[..equals];
            var (value, next) = ValueText(lines, line, equals + 3);
            if (sub is not null)
            {
                sub.Append(name).Append(" = ").Append(value).Append('\n');
                subProperties!.Add((name, value)); // !: set with it
            }
            else
            {
                properties.Add((name, value));
            }
            line = next;
        }
        Close();
        if (section == Section.None)
            throw new FormatException("line 1: no `[gd_resource ...]` header");
        if (section != Section.Resource)
            throw new FormatException($"line {lines.Length}: no `[resource]` section");
        return new GodotResourceText(header, externals, subs, properties);

        // A sub-resource ended by the next section or the file's end: its body, trailing blank lines left out.
        void Close()
        {
            if (sub is null)
                return;
            subs.Add(new GodotSubResource(subId!, subHeader!, sub.ToString().TrimEnd('\n'), subProperties!)); // !: set with it
            sub = null;
            subProperties = null;
        }
    }

    /// <summary>
    /// The ids of the external resources (<c>ExtResource("1_a")</c>) and of the sub-resources (<c>SubResource("x")</c>)
    /// <paramref name="value"/> names, outside its strings.
    /// </summary>
    public static (List<string> External, List<string> Sub) References(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var externals = new List<string>();
        var subs = new List<string>();
        var inString = false;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (inString)
            {
                if (c == '\\')
                    i++;
                else if (c == '"')
                    inString = false;
                continue;
            }
            if (c == '"')
            {
                inString = true;
                continue;
            }
            if (Call(value, i, "ExtResource(\"", out var id, out var end))
            {
                externals.Add(id);
                i = end;
            }
            else if (Call(value, i, "SubResource(\"", out id, out end))
            {
                subs.Add(id);
                i = end;
            }
        }
        return (externals, subs);
    }

    /// <summary>
    /// The data's slots and their sources, from a <c>{ "Name": "buildings.yaml:9" }</c> dictionary as Godot writes it:
    /// each key and value a string; null when <paramref name="value"/> isn't one such.
    /// </summary>
    public static Dictionary<string, string>? Sources(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var text = value.Trim();
        if (text.Length < 2 || text[0] != '{' || text[^1] != '}')
            return null;
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var i = 1;
        while (true)
        {
            Skip(text, ref i);
            if (i == text.Length - 1)
                return sources;
            if (Quoted(text, ref i) is not { } key)
                return null;
            Skip(text, ref i);
            if (i >= text.Length || text[i] != ':')
                return null;
            i++;
            Skip(text, ref i);
            if (Quoted(text, ref i) is not { } source)
                return null;
            sources[key] = source;
            Skip(text, ref i);
            if (i < text.Length - 1 && text[i] == ',')
                i++;
            else if (i != text.Length - 1)
                return null;
        }
    }

    /// <summary><paramref name="text"/> as a Godot string literal, quoted: its backslashes and quotes escaped, its line breaks kept, as Godot writes one.</summary>
    public static string Quote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return $"\"{text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
    }

    /// <summary>
    /// A 32-bit float as Godot writes one: the shortest text that reads back to it, an exponent in lower case, and
    /// <c>.0</c> after a whole number when <paramref name="whole"/> (a property's value; a colour's channels have none).
    /// </summary>
    public static string Float(float value, bool whole)
    {
        if (value == 0f)
            return whole ? "0.0" : "0"; // never -0, as Godot
        var text = value.ToString("R", CultureInfo.InvariantCulture).Replace('E', 'e');
        return whole && !text.Contains('.', StringComparison.Ordinal) && !text.Contains('e', StringComparison.Ordinal)
            ? text + ".0"
            : text;
    }

    private enum Section
    {
        None,
        Header,
        External,
        Sub,
        Resource,
    }

    // A section's line, `[tag name="value" other=3]`: its tag and its attributes, strings unquoted.
    private static (string Tag, List<(string Name, string Value)> Attributes) Bracket(string line, int at)
    {
        if (line[^1] != ']')
            throw new FormatException($"line {at}: a section's line ends with `]`");
        var i = 1;
        while (i < line.Length - 1 && line[i] != ' ')
            i++;
        var tag = line[1..i];
        var attributes = new List<(string, string)>();
        while (i < line.Length - 1)
        {
            if (line[i] == ' ')
            {
                i++;
                continue;
            }
            var equals = line.IndexOf('=', i, StringComparison.Ordinal);
            if (equals < 0)
                throw new FormatException($"line {at}: an attribute is `name=value`");
            var name = line[i..equals];
            i = equals + 1;
            string value;
            if (i < line.Length && line[i] == '"')
            {
                value = Quoted(line, ref i) ?? throw new FormatException($"line {at}: `{name}`'s string isn't closed");
            }
            else
            {
                var start = i;
                while (i < line.Length - 1 && line[i] != ' ')
                    i++;
                value = line[start..i];
            }
            attributes.Add((name, value));
        }
        return (tag, attributes);
    }

    private static GodotExternal External(List<(string Name, string Value)> attributes, int at) =>
        new(
            Value(attributes, "type", at),
            Optional(attributes, "uid"),
            Value(attributes, "path", at),
            Value(attributes, "id", at)
        );

    private static string Value(List<(string Name, string Value)> attributes, string name, int at) =>
        Optional(attributes, name) ?? throw new FormatException($"line {at}: no `{name}`");

    private static string? Optional(List<(string Name, string Value)> attributes, string name)
    {
        foreach (var (key, value) in attributes)
        {
            if (key == name)
                return value;
        }
        return null;
    }

    // A property's value from `start` on line `first`, over as many lines as its strings and brackets span: its text,
    // and the line after it.
    private static (string Value, int Next) ValueText(string[] lines, int first, int start)
    {
        var text = new StringBuilder();
        var depth = 0;
        var inString = false;
        for (var line = first; line < lines.Length; line++)
        {
            var current = lines[line];
            for (var i = line == first ? start : 0; i < current.Length; i++)
            {
                var c = current[i];
                text.Append(c);
                if (inString)
                {
                    if (c == '\\' && i + 1 < current.Length)
                        text.Append(current[++i]);
                    else if (c == '"')
                        inString = false;
                }
                else if (c == '"')
                {
                    inString = true;
                }
                else if (c is '(' or '[' or '{')
                {
                    depth++;
                }
                else if (c is ')' or ']' or '}')
                {
                    depth--;
                }
            }
            if (!inString && depth <= 0)
                return (text.ToString(), line + 1);
            text.Append('\n');
        }
        throw new FormatException($"line {first + 1}: its value is never closed");
    }

    // A string literal at `i` read and unescaped, `i` then past its closing quote; null when it isn't one, or never closes.
    private static string? Quoted(string text, ref int i)
    {
        if (i >= text.Length || text[i] != '"')
            return null;
        var value = new StringBuilder();
        for (var j = i + 1; j < text.Length; j++)
        {
            var c = text[j];
            if (c == '"')
            {
                i = j + 1;
                return value.ToString();
            }
            if (c == '\\' && j + 1 < text.Length)
            {
                var escaped = text[++j];
                value.Append(
                    escaped switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        _ => escaped,
                    }
                );
                continue;
            }
            value.Append(c);
        }
        return null;
    }

    private static void Skip(string text, ref int i)
    {
        while (i < text.Length && char.IsWhiteSpace(text[i]))
            i++;
    }

    // Whether `value` at `i` calls `call`, `ExtResource("`, with a string id closed by `")`: the id, and its last place.
    private static bool Call(string value, int i, string call, out string id, out int end)
    {
        id = "";
        end = i;
        if (string.CompareOrdinal(value, i, call, 0, call.Length) != 0)
            return false;
        var close = value.IndexOf("\")", i + call.Length, StringComparison.Ordinal);
        if (close < 0)
            return false;
        id = value[(i + call.Length)..close];
        end = close + 1;
        return true;
    }
}

/// <summary>An <c>[ext_resource ...]</c> line: its type, its uid when written, its path and its id.</summary>
internal sealed record GodotExternal(string Type, string? Uid, string Path, string Id)
{
    /// <summary>The line as Godot writes it.</summary>
    public string Line =>
        $"[ext_resource type={GodotResourceText.Quote(Type)}{(Uid is null ? "" : $" uid={GodotResourceText.Quote(Uid)}")} path={GodotResourceText.Quote(Path)} id={GodotResourceText.Quote(Id)}]";
}

/// <summary>A <c>[sub_resource ...]</c> section kept whole: its id, its line, and its properties' lines.</summary>
/// <param name="Properties">Its properties, in order, each value's text as written, read from <paramref name="Body"/>.</param>
internal sealed record GodotSubResource(
    string Id,
    string HeaderLine,
    string Body,
    IReadOnlyList<(string Name, string Value)> Properties
);
