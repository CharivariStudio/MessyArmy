using System.Security.Cryptography;
using System.Text;

namespace Loum.Authoring;

/// <summary>
/// The code a published language server was built from, as one hash (decision 233): every source
/// (<c>*.cs</c>, project and build files, native headers) under the given entries, relative to the
/// repository's root, each file's hash in the order of its path. An entry is a folder, read with
/// everything below it; one starting with <c>!</c> is a folder left out of the entries above it
/// (the tests under an engine folder), not of one named inside it; a file names itself. The build computes it before publishing and stamps the published
/// server with it; the server, started among sources that hash otherwise, says it's stale.
/// </summary>
internal static class SourceStamp
{
    /// <summary>The stamp's file name, beside the published program.</summary>
    internal const string FileName = "server.stamp";

    // What counts as a source: the code, what builds it, and the native headers it reads constants from.
    private static readonly string[] Patterns = ["*.cs", "*.csproj", "*.props", "*.targets", "*.h"];

    /// <summary>
    /// The hash of the sources the <paramref name="entries"/> name under <paramref name="root"/>;
    /// null when none of the entries exists there: not the repository it was built in, so it can't tell.
    /// </summary>
    internal static string? Compute(string root, IReadOnlyList<string> entries)
    {
        var excluded = entries
            .AsValueEnumerable()
            .Where(static e => e.StartsWith('!', StringComparison.Ordinal))
            .Select(static e => e[1..].TrimEnd('/') + "/")
            .ToArray();
        var lines = new SortedSet<string>(StringComparer.Ordinal); // D2: the paths' order, never the file system's
        var found = false;
        foreach (var entry in entries)
        {
            if (entry.StartsWith('!', StringComparison.Ordinal))
                continue;
            var path = Path.Combine(root, entry);
            if (File.Exists(path))
            {
                found = true;
                lines.Add(Line(root, path));
                continue;
            }
            if (!Directory.Exists(path))
                continue; // gone: its files' lines gone with it
            found = true;
            // The folders left out below this one only: a folder named inside one left out stays in.
            var below = entry.TrimEnd('/') + "/";
            var left = excluded.AsValueEnumerable().Where(e => e.StartsWith(below, StringComparison.Ordinal)).ToArray();
            foreach (var pattern in Patterns)
            {
                foreach (var file in Directory.EnumerateFiles(path, pattern, SearchOption.AllDirectories))
                {
                    var relative = Relative(root, file);
                    var output =
                        relative.Contains("/obj/", StringComparison.Ordinal)
                        || relative.Contains("/bin/", StringComparison.Ordinal);
                    var skipped = left.AsValueEnumerable().Any(e => relative.StartsWith(e, StringComparison.Ordinal));
                    if (!output && !skipped) // a build's outputs aren't sources
                        lines.Add(Line(root, file));
                }
            }
        }

        return found ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines)))) : null;
    }

    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    private static string Line(string root, string file) =>
        $"{Relative(root, file)} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))}";

    /// <summary>
    /// Writes the stamp of the sources the <paramref name="entries"/> name: their hash, then the
    /// entries. Left untouched when it would say the same, so its time says when the sources last
    /// changed: a file deleted or renamed included, which file times alone miss.
    /// </summary>
    internal static void Write(string path, string root, IReadOnlyList<string> entries)
    {
        string[] lines = [Compute(root, entries) ?? "", .. entries];
        if (File.Exists(path) && File.ReadAllLines(path).AsValueEnumerable().SequenceEqual(lines))
            return;
        File.WriteAllLines(path, lines);
    }

    /// <summary>
    /// False when the stamp at <paramref name="path"/> names sources that hash otherwise under
    /// <paramref name="root"/>; true when they hash the same, when there's no stamp (a program run
    /// from its build, not published) or none of its sources is there (not the repository it was
    /// built in: it can't tell). A source that can't be read makes it stale: build again.
    /// </summary>
    internal static bool IsCurrent(string path, string root)
    {
        try
        {
            if (!File.Exists(path))
                return true;
            var lines = File.ReadAllLines(path);
            if (lines.Length == 0)
                return false;
            return Compute(root, lines[1..]) is not { } hash || hash == lines[0];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// True when the server published in <paramref name="directory"/> (the build's
    /// <c>artifacts/server/&lt;platform&gt;/</c>) was built from the sources of the repository it's
    /// in, three folders up, whatever folder it was started from.
    /// </summary>
    internal static bool ServerIsCurrent(string directory) =>
        IsCurrent(Path.Combine(directory, FileName), Path.GetFullPath(Path.Combine(directory, "..", "..", "..")));
}
