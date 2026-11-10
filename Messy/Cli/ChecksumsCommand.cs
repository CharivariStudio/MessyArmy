using System.Globalization;

namespace Messy.Cli;

/// <summary>
/// <c>checksums</c> (decision 384): compares the files <c>run --checksums</c> wrote, one per build, OS or thread count,
/// as CI does. They must all be the same; when one isn't, it's named with the first file and the first tick they part at.
/// </summary>
internal static class ChecksumsCommand
{
    /// <summary>The command and its arguments, as the usage line shows them.</summary>
    internal const string Command = "checksums <file or folder of .txt files> <file or folder>...";

    /// <summary>What a command line it refuses is told.</summary>
    internal const string Usage = "usage: " + Command;

    /// <summary>Compares the files <paramref name="args"/> names, a folder's <c>.txt</c> files in name order, writing to <paramref name="output"/>.</summary>
    /// <returns>The exit code: 0 when every file holds the same checksums.</returns>
    public static int Run(IReadOnlyList<string> args, TextWriter output)
    {
        var paths = new List<string>();
        foreach (var arg in args)
        {
            if (Directory.Exists(arg))
            {
                string[] inside;
                try
                {
                    inside = Directory.GetFiles(arg, "*.txt");
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    output.WriteLine($"Couldn't read {arg}: {error.Message}");
                    return 1;
                }
                Array.Sort(inside, StringComparer.Ordinal);
                paths.AddRange(inside);
            }
            else
            {
                paths.Add(arg);
            }
        }
        if (paths.Count < 2)
        {
            output.WriteLine($"Nothing to compare: {paths.Count} file(s). {Usage}");
            return 1;
        }

        var files = new List<(string Path, (long Tick, ulong Checksum)[] Lines)>();
        foreach (var path in paths)
        {
            if (Read(path, output) is not { } lines)
                return 1;
            files.Add((path, lines));
        }

        var (first, expected) = files[0];
        var differ = 0;
        foreach (var (path, lines) in files.AsValueEnumerable().Skip(1))
        {
            if (Difference(first, expected, path, lines) is { } difference)
            {
                output.WriteLine(difference);
                differ++;
            }
        }
        if (differ > 0)
        {
            output.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{differ} of {files.Count} files differ from {first}. To look: run each build with `--save-at <that tick> <file>` and compare their `save dump`s."
                )
            );
            return 1;
        }
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{files.Count} files alike: {expected.Length} checksums, ticks {expected[0].Tick} to {expected[^1].Tick}."
            )
        );
        return 0;
    }

    // A file's lines, `700 0123456789abcdef`, blank ones skipped; null, and why said, when it can't be read or holds none.
    private static (long Tick, ulong Checksum)[]? Read(string path, TextWriter output)
    {
        string[] text;
        try
        {
            text = File.ReadAllLines(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Couldn't read {path}: {error.Message}");
            return null;
        }
        var lines = new List<(long, ulong)>();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i].Length == 0)
                continue;
            var parts = text[i].Split(' ');
            if (
                parts.Length != 2
                || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var tick)
                || !ulong.TryParse(
                    parts[1],
                    NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture,
                    out var checksum
                )
            )
            {
                output.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"{path}:{i + 1}: `{text[i]}` isn't a tick and a checksum, `700 0123456789abcdef`."
                    )
                );
                return null;
            }
            lines.Add((tick, checksum));
        }
        if (lines.Count == 0)
        {
            output.WriteLine($"{path} holds no checksum: did its run stop before tick {RunCommand.ChecksumEvery}?");
            return null;
        }
        return [.. lines];
    }

    // Where `otherPath`'s lines part from `firstPath`'s, said; null when alike.
    private static string? Difference(
        string firstPath,
        (long Tick, ulong Checksum)[] first,
        string otherPath,
        (long Tick, ulong Checksum)[] other
    )
    {
        for (var i = 0; i < Math.Min(first.Length, other.Length); i++)
        {
            var (tick, checksum) = first[i];
            var (otherTick, otherChecksum) = other[i];
            if (tick != otherTick)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{otherPath} and {firstPath} differ: first at tick {Math.Min(tick, otherTick)}, which only one has."
                );
            }
            if (checksum != otherChecksum)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"{otherPath} and {firstPath} differ: first at tick {tick}, {otherChecksum:x16} against {checksum:x16}."
                );
            }
        }
        if (first.Length == other.Length)
            return null;
        var (shorter, longer, lines) =
            other.Length < first.Length ? (otherPath, firstPath, first) : (firstPath, otherPath, other);
        var next = lines[Math.Min(first.Length, other.Length)].Tick;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{otherPath} and {firstPath} differ: first at tick {next}, which {longer} has and {shorter} doesn't."
        );
    }
}
