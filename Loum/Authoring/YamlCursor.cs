namespace Loum.Authoring;

/// <summary>
/// Where a cursor is in a data file, as the language server completes it (decision 81): the keys
/// of the maps around it, from the root, and whether it's on a key or on a key's value.
/// </summary>
/// <param name="Path">
/// The keys from the root to the map the cursor is in, <c>[units, grunt, traits]</c>; a list item
/// adds <c>-</c>, <c>[families, brute, traits, while, -, when]</c>.
/// </param>
/// <param name="ValueOf">The key whose value the cursor is on (<c>is</c> in <c>is: gob</c>); null on a key.</param>
/// <param name="Typed">The name typed so far before the cursor, <c>gob</c>, which a completion replaces.</param>
/// <param name="TypedStart">The 0-based column <paramref name="Typed"/> starts at.</param>
internal sealed record CursorPlace(IReadOnlyList<string> Path, string? ValueOf, string Typed, int TypedStart)
{
    /// <summary>The marker a list item adds to <see cref="Path"/>.</summary>
    public const string Item = "-";

    /// <summary><see cref="Path"/> without its list items' markers: the keys only.</summary>
    public IReadOnlyList<string> Keys => [.. Path.AsValueEnumerable().Where(static key => key != Item)];

    /// <summary>True when the cursor is right in a list item of its own line, <c>- ber</c>: a value of the list's key.</summary>
    public bool InItem { get; init; }
}

/// <summary>
/// Reads a cursor's place from the text as it is, often broken while typing: by indentation for
/// block maps and lists, then a scan of the cursor's own line for flow maps and lists
/// (<c>{ has: fur</c>). A flow map spanning lines isn't followed: the data writes those on one line.
/// </summary>
internal static class YamlCursor
{
    /// <summary>The place of the cursor at <paramref name="line"/> and <paramref name="character"/>, 0-based; null in a comment or a quoted string.</summary>
    public static CursorPlace? At(string text, int line, int character)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Split('\n');
        if (line < 0 || line >= lines.Length)
            return null;
        var current = lines[line].TrimEnd('\r');
        var prefix = current[..Math.Clamp(character, 0, current.Length)];

        // The cursor's line: its indentation, its list markers, then what's written after them.
        var indent = Indent(prefix);
        var at = indent;
        var items = 0;
        var dashAt = -1;
        while (at < prefix.Length && prefix[at] == '-' && (at + 1 == prefix.Length || prefix[at + 1] == ' '))
        {
            dashAt = dashAt < 0 ? at : dashAt;
            items++;
            at = Indent(prefix, at + 1);
        }
        if (Inline(prefix[at..]) is not var (inline, valueOf, open))
            return null;

        var path = Block(lines, line, dashAt >= 0 ? dashAt : at);
        for (var i = 0; i < items; i++)
            path.Add(CursorPlace.Item);
        path.AddRange(inline);
        var typed = Typed(prefix);
        return new CursorPlace(path, valueOf, typed, prefix.Length - typed.Length)
        {
            InItem = items > 0 && inline.Count == 0 && valueOf is null && !open,
        };
    }

    /// <summary>The name around <paramref name="character"/>: its 0-based start and end, or null when the cursor isn't on one.</summary>
    public static (int Start, int End)? NameAt(string text, int line, int character)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Split('\n');
        if (line < 0 || line >= lines.Length)
            return null;
        var current = lines[line].TrimEnd('\r');
        int start = Math.Clamp(character, 0, current.Length),
            end = start;
        while (start > 0 && IsNameChar(current[start - 1]))
            start--;
        while (end < current.Length && IsNameChar(current[end]))
            end++;
        return start == end ? null : (start, end);
    }

    /// <summary>True when the name ending at <paramref name="end"/> on <paramref name="line"/> is a key: a <c>:</c> follows it.</summary>
    public static bool IsKey(string text, int line, int end)
    {
        ArgumentNullException.ThrowIfNull(text);
        var current = text.Split('\n')[line].TrimEnd('\r');
        var at = Indent(current, end);
        return at < current.Length && current[at] == ':';
    }

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '.';

    private static string Typed(string prefix)
    {
        var start = prefix.Length;
        while (start > 0 && IsNameChar(prefix[start - 1]))
            start--;
        return prefix[start..];
    }

    private static int Indent(string line, int from = 0)
    {
        var at = from;
        while (at < line.Length && line[at] == ' ')
            at++;
        return at;
    }

    // The keys of the block maps above the cursor's line, from the root: each line above indented
    // less than the column reached so far is a parent, a list item's marker one too.
    private static List<string> Block(string[] lines, int line, int column)
    {
        var reversed = new List<string>();
        var threshold = column;
        for (var i = line - 1; i >= 0 && threshold > 0; i--)
        {
            var text = lines[i].TrimEnd('\r');
            var content = Indent(text);
            if (content == text.Length || text[content] == '#')
                continue; // blank or a comment
            var dash = -1;
            while (
                content < text.Length
                && text[content] == '-'
                && (content + 1 == text.Length || text[content + 1] == ' ')
            )
            {
                dash = dash < 0 ? content : dash;
                content = Indent(text, content + 1);
            }
            var key = KeyOf(text, content);
            if (content < threshold && key is not null)
            {
                reversed.Add(key);
                if (dash >= 0)
                    reversed.Add(CursorPlace.Item);
                threshold = dash >= 0 ? dash : content;
            }
            else if (dash >= 0 && dash < threshold)
            {
                reversed.Add(CursorPlace.Item);
                threshold = dash;
            }
            else if (content < threshold)
            {
                threshold = content; // a value alone on its line, at a lower indentation: nothing to name
            }
        }
        reversed.Reverse();
        return reversed;
    }

    // `units:`, `grunt: { is: goblin }`: the key a line starts with, or null.
    private static string? KeyOf(string line, int from)
    {
        for (var i = from; i < line.Length; i++)
        {
            var c = line[i];
            if (c is '{' or '[' or '"' or '\'' or '#' or ',')
                return null;
            if (c == ':' && (i + 1 == line.Length || line[i + 1] == ' '))
                return i == from ? null : line[from..i].Trim();
        }
        return null;
    }

    private sealed class Frame(bool list, int pathCount, string? key)
    {
        public bool List { get; } = list;
        public int PathCount { get; } = pathCount;
        public string? Key { get; } = key;
    }

    // The cursor's own line after its indentation and list markers: the keys of the flow maps
    // and lists it opens and doesn't close, and the key whose value the cursor is on. Null when
    // the cursor is in a comment or a quoted string. `Open`: a flow map or list is open.
    private static (List<string> Path, string? ValueOf, bool Open)? Inline(string text)
    {
        var path = new List<string>();
        var frames = new Stack<Frame>();
        string? pending = null; // the key whose value comes next
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            switch (c)
            {
                case '"' or '\'':
                    var close = text.IndexOf(c, i + 1, StringComparison.Ordinal);
                    if (close < 0)
                        return null;
                    i = close;
                    break;
                case '#' when i == 0 || text[i - 1] == ' ':
                    return null;
                case '{' or '[':
                    var list = c == '[';
                    frames.Push(new Frame(list, path.Count, pending));
                    if (!list && pending is not null)
                        path.Add(pending); // a list's items are its key's values: the key isn't a map of the path
                    pending = list ? frames.Peek().Key : null;
                    start = i + 1;
                    break;
                case '}' or ']':
                    if (frames.Count > 0)
                    {
                        var frame = frames.Pop();
                        path.RemoveRange(frame.PathCount, path.Count - frame.PathCount);
                    }
                    pending = null;
                    start = i + 1;
                    break;
                case ',':
                    pending = frames.Count > 0 && frames.Peek().List ? frames.Peek().Key : null;
                    start = i + 1;
                    break;
                case ':' when i + 1 == text.Length || text[i + 1] == ' ':
                    if (frames.Count == 0 || !frames.Peek().List)
                    {
                        pending = text[start..i].Trim();
                        start = i + 1;
                    }
                    break;
            }
        }
        // In a list, the list's key's value; `include: [ber`'s value is `include`'s.
        return (path, pending, frames.Count > 0);
    }
}
