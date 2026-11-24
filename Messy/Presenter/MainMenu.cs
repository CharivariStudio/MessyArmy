using Godot;
using Loum.Presentation;
using Loum.Presentation.Scenes;
using Messy.Presenter.Audio;

namespace Messy.Presenter;

/// <summary>
/// The main menu, an overlay over the root scene: Play adds the game to the world and unloads the menu (#227), Quit
/// closes it. The game preloads in the background as soon as the menu is shown, so Play finds it ready (Add takes the
/// preload over, finished or not).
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
        try
        {
            // The game first, then the menu gone: never a frame with neither. The game stays as long as the root: its
            // handle is kept by no one, Unload(MessyScenes.Game) ends it.
            var game = await SceneService.Add(MessyScenes.Game, SceneLayer.World);
            if (game.Added)
            {
                // Play isn't offered again: a second game would be a second sim beside the first.
                if (!await SceneService.Unload(MessyScenes.MainMenu))
                    GD.PrintErr("[Scenes] the game is shown, but the menu stayed over it");
                return;
            }
        }
        catch (Exception exception) // an async void's exception reaches nothing: said here, Play offered again
        {
            GD.PrintErr($"[Scenes] couldn't show the game: {exception.Message}");
        }

        _play.Disabled = false; // it couldn't load (said in the Output panel): Play again
    }
}
