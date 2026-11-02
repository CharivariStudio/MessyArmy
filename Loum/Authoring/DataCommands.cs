using System.Text;

namespace Loum.Authoring;

/// <summary>
/// Loum's data commands, run by each game's one-line program with its own declarations
/// (decision 93): <c>return DataCommands.Run(args, Messy.Game.LoumGame.Definition, assets: "Messy/Art");</c>.
/// </summary>
public static class DataCommands
{
    private const string Usage = "usage: check <data folder> | bake <data folder> <output .cs file> <namespace>";

    // The MSBuild code of every item the bake prints (decision 124): the message says what's wrong.
    private const string BuildCode = "LOUMDATA";

    /// <summary>Runs the command in <paramref name="args"/>, writing to the console.</summary>
    /// <param name="game">The game's <c>LoumGame.Definition</c> (decision 111).</param>
    /// <param name="assets">Our content's assets root (decision 102), relative to the working directory.</param>
    /// <returns>The exit code: 0 when the data has no error.</returns>
    public static int Run(string[] args, GameDefinition game, string assets)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args is not ["bake", ..])
            return Run(args, game, assets, Console.Out);
        // The bake's reader is MSBuild, which reads it as UTF-8 (decision 125): a message may hold
        // `→` or a key's own letters, which Windows' code page would turn into `?`. Written so
        // without touching the console's own encoding, which a person's terminal keeps.
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        return Run(args, game, assets, output);
    }

    /// <summary>Runs the command in <paramref name="args"/>, writing to <paramref name="output"/>.</summary>
    internal static int Run(string[] args, GameDefinition game, string assets, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(args);
        switch (args)
        {
            case ["check", var folder]:
                return Check(folder, game, assets, output);
            case ["bake", var folder, var file, var ns]:
                return Bake(folder, file, ns, game, assets, output);
            case ["run", ..]:
                output.WriteLine("`run` isn't written yet.");
                return 1;
            default:
                output.WriteLine(Usage);
                return 1;
        }
    }

    /// <summary>
    /// Every error and warning with its place, then what has no code yet grouped by subject with
    /// every place it's used (decision 76), then the counts.
    /// </summary>
    private static int Check(string folder, GameDefinition game, string assets, TextWriter output)
    {
        if (!Directory.Exists(folder))
        {
            output.WriteLine($"`{folder}` isn't a folder: {Usage}");
            return 1;
        }
        var load = GameData.LoadFolder(folder, game, assets);
        string Place(SourceRange at) => $"{Path.Combine(folder, at.File).Replace('\\', '/')}:{at.Line}:{at.Column}";
        WriteFound(load, Place, output);
        var news = load.Found.NewBySubject();
        var errors = load.Diagnostics.AsValueEnumerable().Count(d => d.Severity == Severity.Error);
        var warnings = load.Diagnostics.AsValueEnumerable().Count(d => d.Severity == Severity.Warning);
        output.WriteLine();
        output.WriteLine($"{errors} error(s), {warnings} warning(s), {news.Count} not implemented yet");
        return errors == 0 ? 0 : 1;
    }

    /// <summary>
    /// Bakes our content into C# (decisions 82 and 114): loads <paramref name="folder"/> as
    /// <c>check</c> does and, if it has no error, writes <c>{ns}.BakedContent</c> and the handles to
    /// <paramref name="file"/>, rewriting it only when the code changed, so a build that bakes
    /// recompiles only when the content, or an entry's line in the YAML (its handle's summary), did. Its reader is MSBuild (decision 125): every error and
    /// warning in MSBuild's format, then only the count of what has no code yet.
    /// </summary>
    private static int Bake(
        string folder,
        string file,
        string ns,
        GameDefinition game,
        string assets,
        TextWriter output
    )
    {
        if (!Directory.Exists(folder))
        {
            output.WriteLine($"bake: error {BuildCode}: `{folder}` isn't a folder: {Usage}");
            return 1;
        }
        var load = GameData.LoadFolder(folder, game, assets);
        foreach (var diagnostic in load.Diagnostics)
        {
            if (diagnostic.Severity != Severity.New)
                output.WriteLine(BuildLine(folder, diagnostic));
        }

        var news = load.Found.NewBySubject().Count;
        if (news > 0)
            output.WriteLine($"{news} not implemented yet: `check` lists them.");
        if (load.Data is not { } data)
        {
            output.WriteLine(
                $"Not baked: the data has {load.Diagnostics.AsValueEnumerable().Count(d => d.Severity == Severity.Error)} error(s)."
            );
            return 1;
        }
        try
        {
            var code = ContentCode.Write(data, ns, folder.Replace('\\', '/'));
            if (!File.Exists(file) || File.ReadAllText(file) != code)
            {
                if (Path.GetDirectoryName(Path.GetFullPath(file)) is { } directory)
                    Directory.CreateDirectory(directory);
                File.WriteAllText(file, code);
            }
        }
        catch (Exception e)
            when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"bake: error {BuildCode}: Not baked: {OneLine(e.Message)}");
            return 1;
        }
        output.WriteLine($"Baked {folder} into {file}.");
        return 0;
    }

    /// <summary>
    /// One diagnostic in MSBuild's format: an absolute path, so a jump to it works whatever folder
    /// the build runs in, and the range, so Rider marks it.
    /// </summary>
    internal static string BuildLine(string folder, Diagnostic diagnostic)
    {
        var at = diagnostic.Range;
        var path = Path.GetFullPath(Path.Combine(folder, at.File));
        var severity = diagnostic.Severity == Severity.Error ? "error" : "warning";
        return $"{path}({at.Line},{at.Column},{at.EndLine},{at.EndColumn}): {severity} {BuildCode}: {OneLine(diagnostic.Message)}";
    }

    // A message on one line: MSBuild reads each line on its own, so a key holding a line break
    // (a quoted YAML key) could start a line it reads as another error.
    private static string OneLine(string message) =>
        message.Replace("\r", "\\r", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);

    // Every error and warning with its place, then what has no code yet, grouped (decision 76).
    private static void WriteFound(DataLoad load, Func<SourceRange, string> place, TextWriter output)
    {
        foreach (var diagnostic in load.Diagnostics)
        {
            if (diagnostic.Severity != Severity.New)
            {
                output.WriteLine(
                    $"{place(diagnostic.Range)}: {(diagnostic.Severity == Severity.Error ? "error" : "warning")}: {diagnostic.Message}"
                );
            }
        }

        var news = load.Found.NewBySubject();
        if (news.Count == 0)
            return;
        output.WriteLine();
        output.WriteLine($"Not implemented yet ({news.Count}), the developer's to-do:");
        foreach (var (subject, places) in news)
        {
            output.WriteLine(
                $"  {subject}: {places.AsValueEnumerable().Select(at => $"{at.File}:{at.Line}").JoinToString(", ")}"
            );
        }
    }
}
