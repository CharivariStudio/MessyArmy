using System.Text;
using Loum.Ecs;

namespace Loum.Authoring;

/// <summary>
/// Loum's data commands, run by each game's one-line program with its own declarations
/// (decision 93): <c>return DataCommands.Run(args, Messy.Game.LoumGame.Definition, assets: "Messy/Art");</c>.
/// </summary>
public static class DataCommands
{
    private const string Usage =
        "usage: check <data folder> | bake <data folder> <output .cs file> <namespace> [--traits <trait components .cs file> <namespace> rewrite|refuse] | traits <data folder> <section.key> | serve <data folder> | stamp <stamp file> <source folder, !folder left out, or file>...";

    // How long the language server waits for the designer to pause before loading (decision 81).
    private static readonly TimeSpan ServeDebounce = TimeSpan.FromMilliseconds(150);

    // The MSBuild code of every item the bake prints (decision 124): the message says what's wrong.
    private const string BuildCode = "LOUMDATA";

    /// <summary>Runs the command in <paramref name="args"/>, writing to the console, with no artist's to-do.</summary>
    /// <param name="game">The game's <c>LoumGame.Definition</c> (decision 111).</param>
    /// <param name="assets">Our content's assets root (decision 102), relative to the working directory.</param>
    /// <param name="commands">The game's own commands, as its program runs them (<c>run &lt;data folder&gt; ...</c>), shown in the usage after Loum's.</param>
    /// <returns>The exit code: 0 when the data has no error.</returns>
    public static int Run(string[] args, GameDefinition game, string assets, params string[] commands) =>
        Run(args, game, assets, artistToDo: null, commands);

    /// <summary>Runs the command in <paramref name="args"/>, writing to the console.</summary>
    /// <param name="game">The game's <c>LoumGame.Definition</c> (decision 111).</param>
    /// <param name="assets">Our content's assets root (decision 102), relative to the working directory.</param>
    /// <param name="artistToDo">
    /// The artist's to-do of the data folder it's given, read by the game's program from its engine's files, which
    /// <c>check</c> says when the data has no error (decision 505); null, or giving null, for none. The language server
    /// and the bake never ask it.
    /// </param>
    /// <param name="commands">The game's own commands, as its program runs them (<c>run &lt;data folder&gt; ...</c>), shown in the usage after Loum's.</param>
    /// <returns>The exit code: 0 when the data has no error.</returns>
    public static int Run(
        string[] args,
        GameDefinition game,
        string assets,
        Func<string, ArtistToDo?>? artistToDo,
        params string[] commands
    )
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(commands);
        // The language server speaks LSP on stdin and stdout (decision 81): nothing else may write there.
        if (args is ["serve", var folder])
        {
            using var input = Console.OpenStandardInput();
            using var stdout = Console.OpenStandardOutput();
            // Decision 233: a published server checks it was built from the sources of the repository it's in.
            var current = SourceStamp.ServerIsCurrent(AppContext.BaseDirectory);
            return LanguageServer.Serve(
                folder,
                game,
                assets,
                input,
                stdout,
                Console.Error,
                ServeDebounce,
                stale: !current
            );
        }
        // The build hashes the server's sources before publishing it, and stamps it with them (decision 233).
        if (args is ["stamp", var stamp, .. var sources] && sources.Length > 0)
        {
            SourceStamp.Write(stamp, Directory.GetCurrentDirectory(), sources);
            return 0;
        }
        if (args is not ["bake", ..])
            return Run(args, game, assets, Console.Out, artistToDo, commands);
        // The bake's reader is MSBuild, which reads it as UTF-8 (decision 125): a message may hold
        // `→` or a key's own letters, which Windows' code page would turn into `?`. Written so
        // without touching the console's own encoding, which a person's terminal keeps.
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        return Run(args, game, assets, output, artistToDo: null, commands); // the bake never says it (decision 505)
    }

    /// <summary>Runs the command in <paramref name="args"/>, writing to <paramref name="output"/>.</summary>
    internal static int Run(
        string[] args,
        GameDefinition game,
        string assets,
        TextWriter output,
        Func<string, ArtistToDo?>? artistToDo,
        params string[] commands
    )
    {
        ArgumentNullException.ThrowIfNull(args);
        switch (args)
        {
            case ["check", var folder]:
                return Check(folder, game, assets, output, artistToDo);
            case ["bake", var folder, var file, var ns]:
                return Bake(folder, file, ns, game, assets, output, traits: null);
            case ["bake", var folder, var file, var ns, "--traits", var traitFile, var traitNs, "rewrite" or "refuse"]:
                return Bake(folder, file, ns, game, assets, output, (traitFile, traitNs, args[^1] == "rewrite"));
            case ["traits", var folder, var entry]:
                return Traits(folder, entry, game, assets, output);
            default:
                output.WriteLine(
                    string.Concat(Usage, commands.AsValueEnumerable().Select(static c => " | " + c).JoinToString(""))
                );
                return 1;
        }
    }

    /// <summary>
    /// Every error and warning with its place, then what has no code yet grouped by subject with
    /// every place it's used (decision 76), then the artist's to-do when the game's program gives it
    /// and the data has no error (decision 505), then what the game's checks said of the data as a
    /// whole (<see cref="DataCheck.Note"/>), then the counts, which leave the to-do out.
    /// </summary>
    private static int Check(
        string folder,
        GameDefinition game,
        string assets,
        TextWriter output,
        Func<string, ArtistToDo?>? artistToDo
    )
    {
        if (!Directory.Exists(folder))
        {
            output.WriteLine($"`{folder}` isn't a folder: {Usage}");
            return 1;
        }
        var load = GameData.LoadFolder(folder, game, assets);
        WriteFound(load, at => Place(folder, at), output);
        // Data with an error gives no looks to read (decision 94's rule for the game's checks).
        if (load.Data is not null && artistToDo?.Invoke(folder) is { } toDo)
            WriteToDo(toDo, output);
        if (load.Data is { } data)
            WriteStorages(data, output);
        if (load.Notes.Count > 0)
            output.WriteLine();
        foreach (var note in load.Notes)
            output.WriteLine(note);
        var news = load.Found.NewBySubject();
        var errors = load.Diagnostics.AsValueEnumerable().Count(d => d.Severity == Severity.Error);
        var warnings = load.Diagnostics.AsValueEnumerable().Count(d => d.Severity == Severity.Warning);
        output.WriteLine();
        output.WriteLine($"{errors} error(s), {warnings} warning(s), {news.Count} not implemented yet");
        return errors == 0 ? 0 : 1;
    }

    /// <summary>
    /// An entry's traits (decisions 166 and 168): its own traits, its named traits as a tree, then
    /// up its <c>is</c> chain, each line with its source, what something nearer replaces marked so.
    /// </summary>
    private static int Traits(string folder, string entry, GameDefinition game, string assets, TextWriter output)
    {
        if (Load(folder, game, assets, output) is not { } data)
            return 1;
        var dot = entry.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || data.TraitTree(entry[..dot], entry[(dot + 1)..]) is not { } tree)
        {
            output.WriteLine($"`{entry}` isn't an entry of the data: write `section.key`, as `units.grunt`.");
            return 1;
        }
        output.WriteLine(entry);
        WriteTraits(tree, output);
        return 0;
    }

    // Where the sources start: past the longest line of the list, at least this far.
    private const int TraitColumn = 56;

    /// <summary>Writes a trait list as <c>traits</c> does: one line each, indented by depth, its source in a column.</summary>
    public static void WriteTraits(IReadOnlyList<TraitLine> lines, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(output);
        WriteLines(lines, 1, Math.Max(TraitColumn, Widest(lines, 1)), output);
    }

    // The widest line of the list, indented as it's written.
    private static int Widest(IReadOnlyList<TraitLine> lines, int depth)
    {
        var widest = 0;
        foreach (var line in lines)
            widest = Math.Max(widest, Math.Max(depth * 2 + line.Text.Length, Widest(line.Children, depth + 1)));
        return widest;
    }

    private static void WriteLines(IReadOnlyList<TraitLine> lines, int depth, int column, TextWriter output)
    {
        foreach (var line in lines)
        {
            var text = new string(' ', depth * 2) + line.Text;
            output.WriteLine($"{text.PadRight(column)} {line.Source}{(line.Replaced ? ", replaced" : "")}".TrimEnd());
            WriteLines(line.Children, depth + 1, column, output);
        }
    }

    /// <summary>
    /// Loads <paramref name="folder"/> for a game's own command (Messy's <c>run</c>), writing every
    /// error and warning with its place as <c>check</c> does, then the count of errors if any, or
    /// of warnings: the run goes on without what they left out (decision 281).
    /// </summary>
    /// <returns>The data, or null when it has an error or the folder doesn't exist (said on <paramref name="output"/>).</returns>
    public static GameData? Load(string folder, GameDefinition game, string assets, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(output);
        if (!Directory.Exists(folder))
        {
            output.WriteLine($"`{folder}` isn't a folder.");
            return null;
        }
        var load = GameData.LoadFolder(folder, game, assets);
        WriteDiagnostics(load, at => Place(folder, at), output);
        if (load.Data is null)
        {
            output.WriteLine(
                $"{load.Diagnostics.AsValueEnumerable().Count(d => d.Severity == Severity.Error)} error(s): `check` lists them all."
            );
        }
        else if (
            load.Diagnostics.AsValueEnumerable().Count(d => d.Severity == Severity.Warning) is var warnings and > 0
        )
        {
            output.WriteLine($"{warnings} warning(s): what each names is left out of this run (decision 281).");
        }

        return load.Data;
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
        TextWriter output,
        (string File, string Namespace, bool Rewrite)? traits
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
            WriteWhenChanged(file, code);
            if (traits is { } components && !TraitComponentsWritten(data, components, output))
                return 1;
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

    private static void WriteWhenChanged(string file, string code)
    {
        if (File.Exists(file) && File.ReadAllText(file) == code)
            return;
        if (Path.GetDirectoryName(Path.GetFullPath(file)) is { } directory)
            Directory.CreateDirectory(directory);
        File.WriteAllText(file, code);
    }

    // Decision 511: the game's committed trait components are what the data writes. A Debug build (`rewrite`) writes
    // them again and stops once, since the game's code was compiled with the old ones; a Release build or CI
    // (`refuse`) refuses a stale file. False when the build stops, the line said.
    private static bool TraitComponentsWritten(
        GameData data,
        (string File, string Namespace, bool Rewrite) traits,
        TextWriter output
    )
    {
        var code = TraitComponentsCode.Write(data, traits.Namespace);
        if (File.Exists(traits.File) && File.ReadAllText(traits.File) == code)
            return true;
        var path = Path.GetFullPath(traits.File);
        if (!traits.Rewrite)
        {
            output.WriteLine(
                $"{path}: error {BuildCode}: The trait components aren't what the data writes (decision 511): build in Debug, which writes them, and commit the file."
            );
            return false;
        }
        WriteWhenChanged(traits.File, code);
        output.WriteLine(
            $"{path}: error {BuildCode}: The trait components changed with the data (decision 511): written; build again, the game's code compiling with them, and commit the file."
        );
        return false;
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

    // A place in the data as a person reads it: the file under the folder, its line and column.
    private static string Place(string folder, SourceRange at) =>
        $"{Path.Combine(folder, at.File).Replace('\\', '/')}:{at.Line}:{at.Column}";

    // Every error and warning with its place.
    private static void WriteDiagnostics(DataLoad load, Func<SourceRange, string> place, TextWriter output)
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
    }

    // The artist's to-do (decision 505), a group of its own after the developer's, then what couldn't be read for it.
    // Plain text: `check` writes no colour anywhere yet, so decision 101's blue waits for an output that has colours.
    // Decision 511: each named trait's storage, `table` or `bits` with what makes it bits or the override's place.
    private static void WriteStorages(GameData data, TextWriter output)
    {
        var traits = data.Ids<TraitEntry>();
        if (traits.Length == 0)
            return;
        output.WriteLine();
        output.WriteLine($"The named traits' storage ({traits.Length}), decision 511:");
        foreach (var trait in traits)
        {
            var key = data.Key(trait);
            output.WriteLine(
                data.StorageOf(trait.Index) == Storage.Bits
                    ? $"  {key}: bits, {data.StorageWhy(trait.Index)}"
                    : $"  {key}: table"
            );
        }
    }

    private static void WriteToDo(ArtistToDo toDo, TextWriter output)
    {
        if (toDo.Lines.Count == 0 && toDo.Notes.Count == 0)
            return;
        output.WriteLine();
        // Its title even with no line, so its notes never read as the developer's group's.
        output.WriteLine(
            $"The artist's to-do ({toDo.Lines.Count}), asset slots set neither in the data nor in the engine:"
        );
        foreach (var line in toDo.Lines)
            output.WriteLine($"  {line}");
        foreach (var note in toDo.Notes)
            output.WriteLine($"note: {note}");
    }

    // Every error and warning with its place, then what has no code yet, grouped (decision 76).
    private static void WriteFound(DataLoad load, Func<SourceRange, string> place, TextWriter output)
    {
        WriteDiagnostics(load, place, output);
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
