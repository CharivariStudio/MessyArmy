using Loum.Presentation.Scenes;

namespace Loum.GodotKit;

/// <summary>The kit's own scenes, for a game to load through its <see cref="ISceneService"/>.</summary>
/// <remarks>The in-game console is #227's.</remarks>
public static class KitScenes
{
    /// <summary>
    /// The in-game console's view (<see cref="Loum.GodotKit.Console.ConsoleView"/>): load it once, as an overlay, when
    /// the game starts, and keep it for the whole game.
    /// </summary>
    public static readonly SceneKey Console = new("res://addons/loum_godot/Console/ConsoleView.tscn");
}
