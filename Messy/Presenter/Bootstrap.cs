using Godot;
using Loum.GodotKit;
using Loum.Presentation;
using Loum.Presentation.Scenes;
using Messy.Presenter.Audio;

namespace Messy.Presenter;

/// <summary>
/// The game's start: prepares what the first scene needs, its scene and the sounds loading together, then makes the
/// one Replace of the game (#227), to the bare <see cref="MessyScenes.Root"/>, and adds the console and the main menu
/// over it; every scene after is added and unloaded, so the console lives through them all. Its services come from the
/// composition (decision 477); it stays, the scenes change under the scene manager.
/// </summary>
public sealed partial class Bootstrap : Node
{
    [Export]
    private ProgressBar _bar = null!; // !: set in Bootstrap.tscn

    [Export]
    private CanvasLayer _loadingScreen = null!; // !: set in Bootstrap.tscn

    [Inject]
    internal ISoundPlayer SoundPlayer { get; set; } = null!; // !: filled by the composition, in the constructor

    [Inject]
    internal ISceneService SceneService { get; set; } = null!; // !: filled by the composition, in the constructor

    /// <inheritdoc/>
    public override async void _Ready()
    {
        try
        {
            var mainMenu = MessyScenes.MainMenu;
            // A report can arrive after the loading screen is gone (Progress<T> posts them): it's dropped then.
            var loading = new SharedProgress(done =>
            {
                if (IsInstanceValid(_bar))
                    _bar.Value = done;
            });

            // Every part asked first, so the bar never goes back when one is added.
            var scene = loading.Part();
            var sounds = loading.Part();
            var shown = loading.Part();

            await SceneService.Preload(mainMenu, scene);
            await SoundPlayer.Preload(sounds);
            foreach (var key in SoundPlayer.Missing(Sounds.All))
                GD.PushWarning($"[Audio] no sound for {key.Name}: its key is in Sounds.g.cs, not in the banks");
            if (!await SceneService.Replace(MessyScenes.Root))
            {
                GD.PrintErr("Failed to load the root scene");
                return;
            }

            // The console lives as long as the game: nothing but Replace removes it, and there's no other Replace.
            if (!(await SceneService.Add(KitScenes.Console)).Added)
                GD.PrintErr("Failed to load the console");
            if (!(await SceneService.Add(mainMenu, SceneLayer.Overlay, shown)).Added)
            {
                GD.PrintErr("Failed to load main menu");
                return;
            }

            _loadingScreen.QueueFree();
        }
        catch (Exception exception)
        {
            GD.PrintErr(exception.Message);
        }
    }
}
