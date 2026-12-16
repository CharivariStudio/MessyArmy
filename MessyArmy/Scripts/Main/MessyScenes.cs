using Loum.Presentation.Scenes;

namespace Messy.Presenter;

/// <summary>
/// Messy's scenes the scene service loads, by their path: a uid (<c>uid://…</c>, the FileSystem dock's Copy UID)
/// survives the scene's moving, a <c>res://</c> path doesn't.
/// </summary>
internal static class MessyScenes
{
    /// <summary>
    /// The loading screen, the transition (Loading.tscn): an overlay over everything, loaded once by the Bootstrap and
    /// kept for the whole game, its <see cref="LoadingScreen"/> opened for a wait and closed after.
    /// </summary>
    public static readonly SceneKey Loading = new("res://Messy/Presenter/Loading.tscn");

    /// <summary>The main menu: Play, Quit (MainMenu.tscn), an overlay until Play.</summary>
    public static readonly SceneKey MainMenu = new("res://Messy/Presenter/MainMenu.tscn");

    /// <summary>The game: the map, its units, its overlays (Main.tscn), loaded into the world by Play.</summary>
    public static readonly SceneKey Game = new("res://Messy/Presenter/Main.tscn");
}
