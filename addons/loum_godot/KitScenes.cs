using Loum.Presentation.Scenes;

namespace Loum.GodotKit;

/// <summary>The kit's own scenes, for a game to load: the in-game console (#227).</summary>
public static class KitScenes
{
    /// <summary>The console's view, loaded once as an overlay at the game's start (ConsoleView.tscn).</summary>
    public static readonly SceneKey Console = new("res://addons/loum_godot/Console/ConsoleView.tscn");
}
