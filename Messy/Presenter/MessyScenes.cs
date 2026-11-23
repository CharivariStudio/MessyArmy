using Loum.Presentation.Scenes;

namespace Messy.Presenter;

/// <summary>
/// Messy's main scenes and the ones added over them, by their path: a uid (<c>uid://…</c>, the FileSystem dock's
/// Copy UID) survives the scene's moving, a <c>res://</c> path doesn't.
/// </summary>
internal static class MessyScenes
{
    /// <summary>The main menu: Play, Quit (MainMenu.tscn).</summary>
    public static readonly SceneKey MainMenu = new("res://Messy/Presenter/MainMenu.tscn");

    /// <summary>The game: the map, its units, its overlays (Main.tscn).</summary>
    public static readonly SceneKey Game = new("res://Messy/Presenter/Main.tscn");
}
