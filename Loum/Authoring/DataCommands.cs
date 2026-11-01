namespace Loum.Authoring;

/// <summary>
/// Loum's data commands, run by each game's one-line program with its own declarations
/// (decision 93): <c>return DataCommands.Run(args, Messy.Game.LoumData.Shapes, assets: "Messy/Art");</c>.
/// </summary>
public static class DataCommands
{
    private const string Usage = "usage: check <data folder>";

    /// <summary>Runs the command in <paramref name="args"/>, writing to the console.</summary>
    /// <param name="shapes">The game's <c>LoumData.Shapes</c>.</param>
    /// <param name="assets">Our content's assets root (decision 102), relative to the working directory.</param>
    /// <returns>The exit code: 0 when the data has no error.</returns>
    public static int Run(string[] args, DataShapes shapes, string assets) => Run(args, shapes, assets, Console.Out);

    /// <summary>Runs the command in <paramref name="args"/>, writing to <paramref name="output"/>.</summary>
    internal static int Run(string[] args, DataShapes shapes, string assets, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(args);
        switch (args)
        {
            case ["check", var folder]:
                return Check(folder, shapes, assets, output);
            case ["bake" or "run", ..]:
                output.WriteLine($"`{args[0]}` isn't written yet: it comes with the content bake (decision 84).");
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
    private static int Check(string folder, DataShapes shapes, string assets, TextWriter output)
    {
        if (!Directory.Exists(folder))
        {
            output.WriteLine($"`{folder}` isn't a folder: {Usage}");
            return 1;
        }
        var load = GameData.LoadFolder(folder, shapes, assets);
        string Place(SourceRange at) => $"{Path.Combine(folder, at.File).Replace('\\', '/')}:{at.Line}:{at.Column}";

        foreach (var diagnostic in load.Diagnostics)
            if (diagnostic.Severity != Severity.New)
                output.WriteLine($"{Place(diagnostic.Range)}: {(diagnostic.Severity == Severity.Error ? "error" : "warning")}: {diagnostic.Message}");

        var news = load.Found.NewBySubject();
        if (news.Count > 0)
        {
            output.WriteLine();
            output.WriteLine($"Not implemented yet ({news.Count}), the developer's to-do:");
            foreach (var (subject, places) in news)
                output.WriteLine($"  {subject}: {string.Join(", ", places.Select(at => $"{at.File}:{at.Line}"))}");
        }

        var errors = load.Diagnostics.Count(d => d.Severity == Severity.Error);
        var warnings = load.Diagnostics.Count(d => d.Severity == Severity.Warning);
        output.WriteLine();
        output.WriteLine($"{errors} error(s), {warnings} warning(s), {news.Count} not implemented yet");
        return errors == 0 ? 0 : 1;
    }
}
