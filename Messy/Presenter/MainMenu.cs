using Godot;
using Loum.Presentation;
using Loum.Presentation.Console;
using Loum.Presentation.Scenes;
using Messy.Presenter.Audio;

namespace Messy.Presenter;

/// <summary>
/// The main menu, an overlay: Play opens the loading screen, the transition, switches to the game, loaded into the
/// world, the menu unloaded (#227), and closes the screen; Quit closes the game. The game preloads in the
/// background as soon as the menu is shown, so Play finds it ready (the switch takes the preload over, finished or
/// not). The console's <c>play</c> does what the button does, while the menu is shown.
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

    [Inject]
    internal IConsole Console { get; set; } = null!; // !: filled by the composition, in the constructor

    /// <inheritdoc/>
    public override void _EnterTree() => Console.Add(this);

    /// <inheritdoc/>
    public override void _ExitTree() => Console.Remove(this); // the menu gone, its play with it: never a second game

    /// <inheritdoc/>
    public override void _Ready()
    {
        MusicPlayer.Play(Sounds.Music.MXMainMenu);

        _ = SceneService.Preload(MessyScenes.Game);
        _play.Pressed += () => _ = Play(); // never faulted: Play says its failures itself
        _quit.Pressed += () => GetTree().Quit();
    }

    /// <summary>Starts the game, as the menu's Play button does.</summary>
    /// <remarks>
    /// The loading screen opened, the switch to the game, the screen closed. Never faulted: a failure is said here, and
    /// Play offered again; the button discards what it answers, the console says it.
    /// </remarks>
    [ConsoleCommand("play")]
    public async Task<ConsoleResult> Play()
    {
        if (_play.Disabled)
            return ConsoleResult.Failed("the game is starting already"); // the console's: the button is disabled
        _play.Disabled = true; // one Play at a time
        // The Bootstrap's, kept for the whole game: none when it couldn't load or isn't a LoadingScreen (said then).
        _ = SceneService.TryGet<LoadingScreen>(MessyScenes.Loading, out var screen);
        var shown = false;
        try
        {
            screen?.Open();
            // The game shown and the menu gone at the same frame: never a frame with neither. Play isn't offered
            // again: the menu is gone, and a second game would be a second sim beside the first.
            shown = await SceneService.Switch([(MessyScenes.Game, SceneLayer.World)], [MessyScenes.MainMenu], screen);
        }
        catch (Exception exception) // the button discards the task: said here, Play offered again
        {
            GD.PrintErr($"[Scenes] couldn't show the game: {exception}");
        }
        finally
        {
            screen?.Close();
        }

        if (shown)
            return ConsoleResult.Done();

        // It couldn't load (said in the Output panel): Play again, unless the switch took the menu all the same (the
        // game unloaded while it loaded): then there's no button to touch.
        if (IsInstanceValid(this) && IsInsideTree()) // its holder freed takes it out of the tree, not frees it yet
            _play.Disabled = false;
        else
            GD.PrintErr("[Scenes] the game didn't show, and the menu is gone");
        return ConsoleResult.Failed("the game couldn't load");
    }
}
