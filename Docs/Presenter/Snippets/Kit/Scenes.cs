using Godot;
using Loum.Presentation;
using Loum.Presentation.Scenes;
using Messy.Presenter;

namespace Messy.Snippets;

#region PreloadAndSwitch
/// <summary>A menu that loads the game behind it, then switches to it under the loading screen.</summary>
internal sealed partial class PlayMenu : Control
{
    [Inject]
    internal ISceneService Scenes { get; set; } = null!; // !: filled by the composition, in the constructor

    // Shown: the game loads in the background meanwhile, so Play finds it ready, or partly.
    public override void _Ready() => _ = Scenes.Preload(MessyScenes.Game);

    public async Task<bool> Play()
    {
        // The loading screen, loaded once at the game's start: it is the progress the switch reports to.
        _ = Scenes.TryGet<LoadingScreen>(MessyScenes.Loading, out var screen);
        screen?.Open();
        try
        {
            // The game shown and the menu gone at the same frame: never a frame with neither.
            return await Scenes.Switch([(MessyScenes.Game, SceneLayer.World)], [MessyScenes.MainMenu], screen);
        }
        finally
        {
            screen?.Close();
        }
    }
}
#endregion

#region Overlay
/// <summary>A pause menu over the game, shown and taken away by its key.</summary>
internal sealed partial class PauseCommands : Node
{
    // A key of the game's own, beside its others (Messy's are in MessyScenes): the scene's res:// path, or its uid://.
    private static readonly SceneKey PauseMenu = new("res://Messy/Presenter/PauseMenu.tscn");

    [Inject]
    internal ISceneService Scenes { get; set; } = null!; // !: filled by the composition, in the constructor

    public async Task Pause()
    {
        // Over the world, fixed on screen; false when it can't load, or it's loaded already (said in the output).
        if (!await Scenes.Load(PauseMenu, SceneLayer.Overlay))
            return;
        if (Scenes.TryGet<Control>(PauseMenu, out var menu)) // its root, once it's shown
            menu.GrabFocus();
    }

    public Task<bool> Resume() => Scenes.Unload(PauseMenu); // gone at the next frame's start
}
#endregion
