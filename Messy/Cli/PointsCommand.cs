using Loum.Authoring;

namespace Messy.Cli;

/// <summary>
/// <c>points</c> (#213): a copy of a data folder whose units have no body, each a point, for JPSW's runs on the real
/// data. JPSW is frozen and refuses a unit with a body (decisions 433 and 474), so CI's JPSW checksums, the JPSW tests on
/// the real data and the JPSW smoke run take this copy, on the same map and units. The copy drops the top-level
/// <c>bodies:</c> section and every <c>body</c> key of a block map or a flow one (<see cref="WithoutBodies"/>); it then
/// loads both folders and refuses the copy unless it loads and its data is the original's but for the bodies, value
/// for value. A JPSW that keeps bodies would retire it: this file, its test, and the lines that run it.
/// </summary>
internal static class PointsCommand
{
    /// <summary>The command and its arguments, as the usage line shows them.</summary>
    internal const string Command = "points <data folder> <copy folder>";

    /// <summary>What a command line it refuses is told.</summary>
    internal const string Usage = "usage: " + Command;

    /// <summary>
    /// The file a copy holds beside its data: a folder holding files must have it for a new copy to replace its
    /// <c>*.yaml</c>, so a mistyped folder never loses its own.
    /// </summary>
    internal const string Marker = ".points";

    // The section and the key it drops: Messy's `BodyEntry` and `MobileData.Body`, no other field so named.
    private const string Section = "bodies";
    private const string Key = "body";

    // Paths as the file system compares them: Linux's by case, Windows' and macOS' by default without.
    private static readonly StringComparison PathComparison = OperatingSystem.IsLinux()
        ? StringComparison.Ordinal
        : StringComparison.OrdinalIgnoreCase;

    /// <summary>
    /// Writes the copy of <c>args[0]</c> into <c>args[1]</c>, every <c>*.yaml</c> at its place, and checks it,
    /// writing what it did or why it refused to <paramref name="output"/>.
    /// </summary>
    /// <param name="assets">The assets root the data is loaded with, as <c>check</c> loads it.</param>
    /// <returns>The exit code: 0 when the copy is written and holds the data but for its bodies.</returns>
    public static int Run(IReadOnlyList<string> args, string assets, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args is not [var from, var to])
        {
            output.WriteLine(Usage);
            return 1;
        }
        if (!Directory.Exists(from))
        {
            output.WriteLine($"`{from}` isn't a folder: {Usage}");
            return 1;
        }
        var (fullFrom, fullTo) = (Path.GetFullPath(from), Path.GetFullPath(to));
        if (Inside(fullTo, fullFrom) || Inside(fullFrom, fullTo))
        {
            output.WriteLine($"The copy `{to}` and the data `{from}` overlap: write the copy to a folder of its own.");
            return 1;
        }

        (int Keys, int Sections) dropped;
        try
        {
            dropped = Write(from, to);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            output.WriteLine($"Couldn't write the copy to `{to}`: {error.Message}");
            return 1;
        }

        var original = GameData.LoadFolder(from, Messy.Game.LoumGame.Definition, assets);
        if (original.Data is null)
        {
            output.WriteLine($"`{from}` doesn't load: run `check {from}` for its errors.");
            return 1;
        }
        var copy = GameData.LoadFolder(to, Messy.Game.LoumGame.Definition, assets);
        if (copy.Data is null)
        {
            output.WriteLine($"The copy in `{to}` doesn't load, a fault of `points`: run `check {to}` for its errors.");
            return 1;
        }
        if (Differs(Unbodied(original.Data.Dump()), copy.Data.Dump()) is { } line)
        {
            output.WriteLine(
                $"The copy in `{to}` isn't the data but for its bodies, a fault of `points`: it parts from it at `{line}`."
            );
            return 1;
        }
        output.WriteLine(
            $"Wrote `{to}`: the data of `{from}` with its units as points, {dropped.Keys} `{Key}` key(s) and {dropped.Sections} `{Section}:` section(s) dropped."
        );
        return 0;
    }

    /// <summary>
    /// Writes every <c>*.yaml</c> under <paramref name="from"/> into <paramref name="to"/>, at its place, each without
    /// its bodies (<see cref="WithoutBodies"/>), after deleting the <c>*.yaml</c> a former copy left there, and marks
    /// the folder a copy (<see cref="Marker"/>).
    /// </summary>
    /// <returns>How many <c>body</c> keys and <c>bodies:</c> sections it dropped.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="to"/> holds files and isn't a former copy.</exception>
    internal static (int Keys, int Sections) Write(string from, string to)
    {
        if (Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).AsValueEnumerable().Any())
        {
            if (!File.Exists(Path.Combine(to, Marker)))
            {
                throw new InvalidOperationException(
                    $"it holds files and no `{Marker}`, so it isn't a former copy: give `points` an empty or new folder."
                );
            }
            DeleteStale(to);
        }
        var dropped = (Keys: 0, Sections: 0);
        var files = Directory.GetFiles(from, "*.yaml", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var file in files)
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            _ = Directory.CreateDirectory(Path.GetDirectoryName(target)!); // !: a file's path has a folder
            var (text, keys, sections) = WithoutBodies(File.ReadAllText(file));
            File.WriteAllText(target, text);
            dropped = (dropped.Keys + keys, dropped.Sections + sections);
        }
        _ = Directory.CreateDirectory(to); // a data folder with no file still makes a copy
        File.WriteAllText(
            Path.Combine(to, Marker),
            "A copy `points` wrote (#213): the next copy into this folder replaces its *.yaml.\n"
        );
        return dropped;
    }

    // Deletes the `*.yaml` under `folder`, a former copy's, a link to a file among them (the link alone), recursing into
    // its subfolders but never into a linked one: a folder linked into the copy keeps its own files. A folder it can't
    // read throws, as the copy's caller reports.
    private static void DeleteStale(string folder)
    {
        foreach (var stale in Directory.GetFiles(folder, "*.yaml"))
            File.Delete(stale);
        foreach (var sub in Directory.GetDirectories(folder))
        {
            if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0)
                DeleteStale(sub);
        }
    }

    /// <summary>
    /// <paramref name="text"/>, one data file, without its top-level <c>bodies:</c> section and without each
    /// <c>body</c> key: a block map's, at its line's start, with the lines indented under it; a flow map's
    /// (<c>{ speed: 2.5, body: small }</c>, first, last or between, the map on one line or over several), with its
    /// comma. Comments, quoted text and every other line are kept as written. Not handled, as Messy's data writes
    /// none: a quoted key (<c>"body":</c>), one in a sequence item (<c>- body:</c>), an explicit one (<c>? body</c>).
    /// </summary>
    /// <returns>The text, and how many <c>body</c> keys and <c>bodies:</c> sections it dropped.</returns>
    internal static (string Text, int Keys, int Sections) WithoutBodies(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = new List<string>(text.Split('\n'));
        var (keys, sections) = (0, 0);
        var depth = 0; // how deep in flow collections a line starts, carried over lines
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var end = CodeEnd(line);
            if (depth == 0 && Indent(line, end) == 0 && KeyAt(line, 0, end, Section) >= 0)
            {
                Drop(lines, i, 0);
                sections++;
                i--;
                continue;
            }
            var dropped = false;
            while (FindKey(line, end, depth) is { } at)
            {
                keys++;
                if (at.Depth == 0)
                {
                    // A block map's key, at its line's start: its value on its line or under it, a plain scalar's
                    // commas among it.
                    Drop(lines, i, Indent(line, end));
                    i--;
                    dropped = true;
                    break;
                }
                line = Cut(line, at, ValueEnd(line, at.Colon + 1, end), end);
                lines[i] = line;
                end = CodeEnd(line);
            }
            if (!dropped)
                depth = DepthAfter(line, end, depth);
        }
        return (string.Join('\n', lines), keys, sections);
    }

    /// <summary>
    /// <paramref name="dump"/>, a <see cref="GameData.Dump"/>, without the lines of the bodies: the <c>bodies</c>
    /// section's and each unit's <c>mobile.body</c>, what the copy drops.
    /// </summary>
    internal static string Unbodied(string dump)
    {
        ArgumentNullException.ThrowIfNull(dump);
        return dump.Split('\n')
            .AsValueEnumerable()
            .Where(static line =>
                !line.StartsWith(Section + ".", StringComparison.Ordinal)
                && !line.StartsWith(Section + "[", StringComparison.Ordinal)
                && !line.StartsWith(Section + ":", StringComparison.Ordinal)
                && !line.Contains(".mobile." + Key + ":", StringComparison.Ordinal)
            )
            .JoinToString("\n");
    }

    // The first line where two dumps part, or null when they're the same.
    private static string? Differs(string expected, string actual)
    {
        var a = expected.Split('\n');
        var b = actual.Split('\n');
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var left = i < a.Length ? a[i] : "(end)";
            var right = i < b.Length ? b[i] : "(end)";
            if (!string.Equals(left, right, StringComparison.Ordinal))
                return $"{left}` against `{right}";
        }
        return null;
    }

    // Whether `path` is `folder` or under it, both full paths.
    private static bool Inside(string path, string folder)
    {
        var root = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        return string.Equals(
                Path.TrimEndingDirectorySeparator(path),
                Path.TrimEndingDirectorySeparator(folder),
                PathComparison
            ) || path.StartsWith(root, PathComparison);
    }

    // Drops line `first` and what's under it, a block key's: every line after it with code indented deeper than
    // `indent`, or a sequence item at it (`key:` then `- item` is a sequence the key holds), and the blank and comment
    // lines between them; a blank or comment line after the last is kept, the next key's.
    private static void Drop(List<string> lines, int first, int indent)
    {
        var last = first;
        for (var j = first + 1; j < lines.Count; j++)
        {
            var line = lines[j];
            var end = CodeEnd(line);
            var at = Indent(line, end);
            if (at == end) // no code: blank, or a comment
                continue;
            var item = at == indent && line[at] == '-' && (at + 1 == end || line[at + 1] is ' ' or '\t');
            if (at <= indent && !item)
                break;
            last = j;
        }
        lines.RemoveRange(first, last - first + 1);
    }

    // The `body` key on a line that starts `depth` deep in flow collections: where it starts, the flow indicator before
    // it (`{` or `,`, -1 at the line's start), its colon, and how deep in flow collections it stands; null when there's
    // none outside quotes and comments. A comma ends an entry only in a flow collection: a block's plain scalar holds
    // any.
    private static (int Start, int Before, int Colon, int Depth)? FindKey(string line, int end, int depth)
    {
        var quote = '\0';
        for (var i = 0; i < end; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                if (c == '\\' && quote == '"')
                    i++;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if ((c == '"' || c == '\'') && OpensQuote(line, i))
            {
                quote = c;
                continue;
            }
            if (c is '{' or '[')
                depth++;
            else if (c is '}' or ']' && depth > 0)
                depth--;
            if (c != Key[0])
                continue;
            var before = Previous(line, i);
            var opens = before < 0 || line[before] == '{' || (line[before] == ',' && depth > 0);
            if (opens && KeyAt(line, i, end, Key) is var colon and >= 0)
                return (i, before, colon, depth);
        }
        return null;
    }

    // How deep in flow collections the line after this one starts, this one starting `depth` deep.
    private static int DepthAfter(string line, int end, int depth)
    {
        var quote = '\0';
        for (var i = 0; i < end; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                if (c == '\\' && quote == '"')
                    i++;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if ((c == '"' || c == '\'') && OpensQuote(line, i))
                quote = c;
            else if (c is '{' or '[')
                depth++;
            else if (c is '}' or ']' && depth > 0)
                depth--;
        }
        return depth;
    }

    // The colon of `key` written at `start` (`key:` or `key :`, then a space, a flow indicator or the end), else -1.
    private static int KeyAt(string line, int start, int end, string key)
    {
        if (start + key.Length > end || string.CompareOrdinal(line, start, key, 0, key.Length) != 0)
            return -1;
        var i = start + key.Length;
        while (i < end && line[i] is ' ' or '\t')
            i++;
        if (i >= end || line[i] != ':')
            return -1;
        return i + 1 >= end || line[i + 1] is ' ' or '\t' or ',' or '}' ? i : -1;
    }

    // Where a flow value starting at `from` ends: at the `,` or `}` after it outside quotes and brackets, or at `end`,
    // the spaces before it left out.
    private static int ValueEnd(string line, int from, int end)
    {
        var quote = '\0';
        var depth = 0;
        for (var i = from; i < end; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                if (c == '\\' && quote == '"')
                    i++;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if ((c == '"' || c == '\'') && OpensQuote(line, i))
                quote = c;
            else if (c is '{' or '[')
                depth++;
            else if (c is '}' or ']' && depth > 0)
                depth--;
            else if (c is ',' or '}' && depth == 0)
                return TrimmedEnd(line, from, i);
        }
        return TrimmedEnd(line, from, end);
    }

    // `end`, moved back over the spaces and tabs before it, never before `from`.
    private static int TrimmedEnd(string line, int from, int end)
    {
        while (end > from && line[end - 1] is ' ' or '\t')
            end--;
        return end;
    }

    // The line without the key at `at` and its value, which ends at `valueEnd`, and the comma that joined it.
    private static string Cut(string line, (int Start, int Before, int Colon, int Depth) at, int valueEnd, int end)
    {
        if (at.Before >= 0 && line[at.Before] == ',')
        {
            var start = TrimmedEnd(line, 0, at.Before);
            return string.Concat(line.AsSpan(0, start), line.AsSpan(valueEnd)); // ` , body: small` with its comma
        }
        var after = valueEnd;
        while (after < end && line[after] is ' ' or '\t')
            after++;
        if (after < end && line[after] == ',')
        {
            after++;
            while (after < end && line[after] is ' ' or '\t')
                after++;
            return string.Concat(line.AsSpan(0, at.Start), line.AsSpan(after)); // `body: small, ` with its comma
        }
        return string.Concat(line.AsSpan(0, at.Start), line.AsSpan(valueEnd).TrimStart(' ')); // `{ body: small }`
    }

    // Where a line's code ends: at a comment's `#` (a space, a tab or the line's start before it, outside quotes),
    // or before a `\r` ending the line, or at its end.
    private static int CodeEnd(string line)
    {
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                if (c == '\\' && quote == '"')
                    i++;
                else if (c == quote)
                    quote = '\0';
                continue;
            }
            if ((c == '"' || c == '\'') && OpensQuote(line, i))
                quote = c;
            else if (c == '#' && (i == 0 || line[i - 1] is ' ' or '\t'))
                return i;
        }
        return line.EndsWith('\r', StringComparison.Ordinal) ? line.Length - 1 : line.Length;
    }

    // A quote opens a quoted scalar only where a value starts: at the line's start or after `{`, `[`, `,`, `:` or `-`.
    private static bool OpensQuote(string line, int at)
    {
        var before = Previous(line, at);
        return before < 0 || line[before] is '{' or '[' or ',' or ':' or '-';
    }

    // The place of the last character before `at` that isn't a space or a tab, -1 when there's none.
    private static int Previous(string line, int at)
    {
        var i = at - 1;
        while (i >= 0 && line[i] is ' ' or '\t')
            i--;
        return i;
    }

    // A line's indent, its spaces before its code; a line with no code (blank, or a comment alone) gives `end`, its
    // comment's column.
    private static int Indent(string line, int end)
    {
        var i = 0;
        while (i < end && line[i] == ' ')
            i++;
        return i;
    }
}
