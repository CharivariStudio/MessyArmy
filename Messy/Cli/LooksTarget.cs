using Loum.Authoring;
using Loum.Presentation.Looks;

namespace Messy.Cli;

/// <summary>
/// Where Messy's looks go in its Godot project, and what its code names them (decision 504): what its program hands
/// Loum's <c>looks</c> command. The folder is the one Write looks cleans after a stopped run
/// (<c>MessyEditorGame.LooksFolder</c>): the two name the same folder. A sound slot is a key of Write sounds'.
/// </summary>
internal static class LooksTarget
{
    /// <summary>
    /// Messy's: <c>Looks</c> in Godot's project, <c>MessyArmy/</c> (decision 519), its classes in <c>MessyArmy</c>, its
    /// service <c>MessyLooks</c>.
    /// </summary>
    public static LookTarget Messy { get; } =
        new(
            "Looks",
            "MessyArmy",
            "MessyLooks",
            new LookSounds(
                "global::Loum.Presentation.Audio.SoundKey<global::MessyArmy.MessyAudioChannel>",
                "global::MessyArmy.Sounds.All"
            )
        );

    /// <summary>
    /// Godot's project folder, which the looks' paths are from, seen from the working directory
    /// <paramref name="working"/> (decision 519): that folder when it is the project, as when Write looks runs the
    /// program from <c>res://</c>; else its <c>MessyArmy/</c> when that is, as from the repo's root; else that folder.
    /// </summary>
    public static string Project(string working)
    {
        var game = Path.Combine(working, "MessyArmy");
        return !File.Exists(Path.Combine(working, "project.godot")) && File.Exists(Path.Combine(game, "project.godot"))
            ? game
            : working;
    }

    /// <summary>
    /// What Messy's program gives <c>check</c> (decision 505): the artist's to-do of a data folder's looks, read from
    /// <see cref="Messy"/>'s folder in the project's folder <paramref name="project"/>, the data's assets root
    /// <paramref name="assets"/> from it, as <c>looks</c> reads them.
    /// </summary>
    public static Func<string, ArtistToDo?> ToDo(string assets, string project) =>
        folder => LookCommand.ToDo(folder, Game.LoumGame.Definition, assets, Messy, project);
}
