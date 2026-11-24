using Loum.Presentation.Scenes;

namespace Loum.GodotKit;

/// <summary>The kit's own scenes, for a game to add: the in-game console (#227).</summary>
public static class KitScenes
{
    /// <summary>The console's view, added once as an overlay after the main scene's one Replace (ConsoleView.tscn).</summary>
    public static readonly SceneKey Console = new("res://addons/loum_godot/Console/ConsoleView.tscn");
}
