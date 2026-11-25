using Godot;
using Loum.Presentation;
using Loum.Presentation.Scenes;
using Messy.Presenter.Audio;

namespace Messy.Presenter;

/// <summary>
/// The main menu, an overlay: Play opens the loading screen, the transition, switches to the game, loaded into the
/// world, the menu unloaded (#227), and closes the screen; Quit closes the game. The game preloads in the
/// background as soon as the menu is shown, so Play finds it ready (the switch takes the preload over, finished or
/// not).
/// </summary>
public sealed partial class MainMenu : Control
{
    [Export]
    private Button _play = null!; // !: set in MainMenu.tscn

    [Export]
    private Button _quit = null!; // !: set in MainMenu.tscn

    [Inject]
    internal ISceneService SceneService { get; set; } = null!; // !: filled by the composition, in the constructor

    [Inject]
    internal IMusicPlayer MusicPlayer { get; set; } = null!; // !: filled by the composition, in the constructor

    /// <inheritdoc/>
    public override void _Ready()
    {
        MusicPlayer.Play(Sounds.Music.MXMainMenu);

        _ = SceneService.Preload(MessyScenes.Game);
        _play.Pressed += Play;
        _quit.Pressed += () => GetTree().Quit();
    }

    private async void Play()
    {
        _play.Disabled = true; // one Play at a time
        // The Bootstrap's, kept for the whole game: none when it couldn't load or isn't a LoadingScreen (said then).
        _ = SceneService.TryGet<LoadingScreen>(MessyScenes.Loading, out var screen);
        screen?.Open();
        var shown = false;
        try
        {
            // The game shown and the menu gone at the same frame: never a frame with neither. Play isn't offered
            // again: the menu is gone, and a second game would be a second sim beside the first.
            shown = await SceneService.Switch([(MessyScenes.Game, SceneLayer.World)], [MessyScenes.MainMenu], screen);
        }
        catch (Exception exception) // an async void's exception reaches nothing: said here, Play offered again
        {
            GD.PrintErr($"[Scenes] couldn't show the game: {exception}");
        }

        screen?.Close();
        if (shown)
            return;

        // It couldn't load (said in the Output panel): Play again, unless the switch took the menu all the same (the
        // game unloaded while it loaded): then there's no button to touch.
        if (IsInstanceValid(this) && IsInsideTree()) // its holder freed takes it out of the tree, not frees it yet
            _play.Disabled = false;
        else
            GD.PrintErr("[Scenes] the game didn't show, and the menu is gone");
    }
}
