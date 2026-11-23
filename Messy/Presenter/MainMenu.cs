using Godot;
using Loum.Presentation;
using Loum.Presentation.Scenes;
using Messy.Presenter.Audio;

namespace Messy.Presenter;

/// <summary>
/// The main menu: Play shows the game, Quit closes it. The game preloads in the background as soon as the menu is
/// shown, so Play finds it ready (Replace takes the preload over, finished or not).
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
            if (await SceneService.Replace(MessyScenes.Game))
                return;
        }
        catch (Exception exception) // an async void's exception reaches nothing: said here, Play offered again
        {
            GD.PrintErr($"[Scenes] couldn't show the game: {exception.Message}");
        }

        _play.Disabled = false; // it couldn't load (said in the Output panel): Play again
    }
}
