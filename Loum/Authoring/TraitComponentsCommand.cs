namespace Loum.Authoring;

/// <summary>
/// Loum's trait components' tool (decision 511, amended by #327), run by the build before the game's assembly compiles
/// (<c>Loum/Tools/TraitComponents/TraitComponents.targets</c>): reads the data for the names alone, with Loum's
/// declarations and no game's (<see cref="GameData.LoadNames"/>), so it needs nothing the game's assembly holds, and
/// writes the game's committed file of trait components when it isn't what the data writes. A trait added to the data
/// and named in the game's code in one change builds at once.
/// </summary>
// D3, D7: a build tool's files and text, never the sim's.
public static class TraitComponentsCommand
{
    /// <summary>The command's arguments, as its program's usage says them.</summary>
    internal const string Usage = "<data folder> <trait components .cs file> <namespace> write|refuse";

    /// <summary>
    /// Runs it on <paramref name="args"/>: the data folder, the file, its namespace, then <c>write</c> to write a file
    /// that isn't what the data writes (rewritten whole, only then, so a build that changed nothing in the names
    /// recompiles nothing), or <c>refuse</c> to refuse it (CI: the committed file must be what the data writes). Every
    /// line in MSBuild's format (decision 124), an error at its YAML line; a warning or what has no code yet left to the
    /// bake, which reads the data whole. 0 when the file is what the data writes, 1 otherwise.
    /// </summary>
    public static int Run(IReadOnlyList<string> args, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args is not [var folder, var file, var ns, var mode] || mode is not ("write" or "refuse"))
        {
            output.WriteLine($"usage: {Usage}");
            return 1;
        }
        if (!Directory.Exists(folder))
        {
            output.WriteLine($"traits: error {DataCommands.BuildCode}: `{folder}` isn't a folder: {Usage}");
            return 1;
        }
        var load = GameData.LoadNames(folder);
        foreach (var diagnostic in load.Found.Errors)
            output.WriteLine(DataCommands.BuildLine(folder, diagnostic));
        var path = Path.GetFullPath(file);
        if (load.Names is not { } names)
        {
            output.WriteLine($"Not written: {path}, the data having {load.Found.Errors.Length} error(s).");
            return 1;
        }
        string code;
        try
        {
            code = TraitComponentsCode.Write(names, ns);
        }
        catch (InvalidOperationException e)
        {
            output.WriteLine($"{path}: error {DataCommands.BuildCode}: Not written: {DataCommands.OneLine(e.Message)}");
            return 1;
        }
        if (File.Exists(file) && File.ReadAllText(file) == code)
            return 0;
        if (mode == "refuse")
        {
            output.WriteLine(
                $"{path}: error {DataCommands.BuildCode}: The trait components aren't what {folder} writes (decision 511): a build outside CI writes them before the game compiles; commit the file."
            );
            return 1;
        }
        try
        {
            Replace(file, code);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"{path}: error {DataCommands.BuildCode}: Not written: {DataCommands.OneLine(e.Message)}");
            return 1;
        }
        output.WriteLine($"Wrote {path}: the trait components changed with the data (decision 511); commit the file.");
        return 0;
    }

    // Written beside it, then moved over it: what reads it meanwhile (another build of the game, an IDE) reads the
    // old file or the new one whole, never half of one. The temporary file is hidden (a dot first), so neither an
    // engine's editor nor a glob of the game's sources takes it for one.
    private static void Replace(string file, string code)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(file))!; // !: a file's folder
        _ = Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(file)}.{Environment.ProcessId}.tmp");
        try
        {
            File.WriteAllText(temporary, code);
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            File.Delete(temporary); // gone once moved: deleting no file does nothing
        }
    }
}
