using Godot;
using Loum.Presentation;
using Loum.Presentation.Scenes;
using Messy.Presenter.Audio;

namespace Messy.Presenter;

/// <summary>
/// The game's start: prepares what the first scene needs, its scene and the sounds loading together, then shows it.
/// Its services come from the composition (decision 477); it stays, the scenes change under the scene manager.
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
            if (await SceneService.Replace(mainMenu, shown))
            {
                _loadingScreen.QueueFree();
            }
            else
            {
                GD.PrintErr("Failed to load main menu");
            }
        }
        catch (Exception exception)
        {
            GD.PrintErr(exception.Message);
        }
    }
}
