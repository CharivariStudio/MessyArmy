using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Loum.Presentation.Scenes;
using Messy.Presenter.Audio;

namespace Messy.Presenter;

/// <summary>
/// The game's start, the project's main scene: shows the loading screen, the transition, then behind it prepares the
/// main menu's and the console's scenes and the sounds together, loads the console, which lives as long as the game,
/// and the main menu as overlays, then hides the loading screen, kept for the whole game, and frees itself, on a
/// failure too (said in the console). Every scene after is loaded and unloaded through the scene service. Its services
/// come from the composition (decision 477).
/// </summary>
public sealed partial class Bootstrap : Node
{
    [Inject]
    internal ISoundPlayer SoundPlayer { get; set; } = null!; // !: filled by the composition, in the constructor

    [Inject]
    internal ISceneService SceneService { get; set; } = null!; // !: filled by the composition, in the constructor

    /// <inheritdoc/>
    public override async void _Ready()
    {
        LoadingScreen? screen = null;
        try
        {
            // Loaded once, for the whole game: shown now, then hidden until the next wait.
            if (!await SceneService.Load(MessyScenes.Loading, SceneLayer.Overlay))
                GD.PrintErr("Failed to load the loading screen: the game starts without it");
            else if (!SceneService.TryGet(MessyScenes.Loading, out screen))
                GD.PrintErr("Loading.tscn's root isn't a LoadingScreen: the game starts without it");
            screen?.Open();
            var loading = new SharedProgress(done => screen?.Report(done));

            // Every part asked first, so the bar never goes back when one is added.
            var scene = loading.Part();
            var sounds = loading.Part();
            var shown = loading.Part();

            // The console beside them, too small to count on the bar.
            await Task.WhenAll(
                SceneService.Preload(MessyScenes.MainMenu, scene),
                SceneService.Preload(KitScenes.Console),
                SoundPlayer.Preload(sounds)
            );
            foreach (var key in SoundPlayer.Missing(Sounds.All))
                GD.PushWarning($"[Audio] no sound for {key.Name}: its key is in Sounds.g.cs, not in the banks");

            // The console lives as long as the game: nothing unloads it.
            if (!await SceneService.Load(KitScenes.Console, SceneLayer.Overlay))
                GD.PrintErr("Failed to load the console");
            if (!await SceneService.Load(MessyScenes.MainMenu, SceneLayer.Overlay, shown))
                GD.PrintErr("Failed to load main menu");
        }
        catch (Exception exception) // an async void's exception reaches nothing: said here
        {
            GD.PrintErr(exception.ToString());
        }
        finally
        {
            // Hidden whatever happened, so a failure shows in the console beneath it.
            screen?.Close();
            QueueFree(); // its work done: the scenes live under the scene service's own nodes
        }
    }
}
