using Loum.Presentation.Looks;

namespace Messy.Cli;

/// <summary>
/// Where Messy's looks go in its Godot project, and what its code names them (decision 504): what its program hands
/// Loum's <c>looks</c> command. The folder is the one Write looks cleans after a stopped run
/// (<c>MessyEditorGame.LooksFolder</c>): the two name the same folder. A sound slot is a key of Write sounds'.
/// </summary>
internal static class LooksTarget
{
    /// <summary>Messy's: <c>Messy/Presenter/Looks</c>, its classes in <c>Messy.Presenter.Looks</c>, its service <c>MessyLooks</c>.</summary>
    public static LookTarget Messy { get; } =
        new(
            "Messy/Presenter/Looks",
            "Messy.Presenter.Looks",
            "MessyLooks",
            new LookSounds(
                "global::Loum.Presentation.Audio.SoundKey<global::Messy.Presenter.Audio.MessyAudioChannel>",
                "global::Messy.Presenter.Audio.Sounds.All"
            )
        );
}
