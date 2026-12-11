using Loum.Authoring;

namespace Loum.TestSupport;

/// <summary>
/// Loum's data commands for a game's tests (decision 382): what <c>check</c> and the bake print of a data folder, the
/// bake as MSBuild reads it, so a test pins what a build does with the game's data, a warning that fails a Release build
/// among it (decision 281).
/// </summary>
public static class DataKit
{
    /// <summary>
    /// Checks <paramref name="folder"/> with <paramref name="game"/>'s declarations as <c>check</c> does: the exit code
    /// and every line it printed, each diagnostic with its place, then what the checks said of the data as a whole
    /// (<see cref="DataCheck.Note"/>), then the counts; given <paramref name="artistToDo"/>, the artist's to-do its game's
    /// program gives it too (decision 505).
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static (int Code, string Output) Check(
        string folder,
        GameDefinition game,
        string assets,
        Func<string, ArtistToDo?>? artistToDo = null
    )
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(assets);
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var code = DataCommands.Run(["check", folder], game, assets, output, artistToDo);
        return (code, output.ToString());
    }

    /// <summary>
    /// Bakes <paramref name="folder"/> with <paramref name="game"/>'s declarations into <paramref name="file"/> under
    /// <paramref name="ns"/>, as <c>bake</c> does (decision 125): the exit code and every line it printed, each error and
    /// warning in MSBuild's format, a warning failing a Release build through <c>MSBuildWarningsAsErrors</c>.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static (int Code, string Output) Bake(
        string folder,
        string file,
        string ns,
        GameDefinition game,
        string assets
    )
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(ns);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(assets);
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        var code = DataCommands.Run(["bake", folder, file, ns], game, assets, output, artistToDo: null);
        return (code, output.ToString());
    }

    /// <summary>
    /// Bakes <paramref name="folder"/> as <see cref="Bake(string, string, string, GameDefinition, string)"/> does, checking the game's committed trait components in
    /// <paramref name="traits"/> under <paramref name="traitNamespace"/> against what the data writes (decision 511): with
    /// <paramref name="rewrite"/>, as a Debug build does, a stale file written again and the bake stopping once; without,
    /// as a Release build or CI does, a stale file refused.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static (int Code, string Output) Bake(
        string folder,
        string file,
        string ns,
        GameDefinition game,
        string assets,
        string traits,
        string traitNamespace,
        bool rewrite
    )
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(ns);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(traits);
        ArgumentNullException.ThrowIfNull(traitNamespace);
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        string[] args = ["bake", folder, file, ns, "--traits", traits, traitNamespace, rewrite ? "rewrite" : "refuse"];
        var code = DataCommands.Run(args, game, assets, output, artistToDo: null);
        return (code, output.ToString());
    }
}
