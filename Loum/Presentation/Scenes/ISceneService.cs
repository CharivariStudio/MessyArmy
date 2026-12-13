using System.Diagnostics.CodeAnalysis;

namespace Loum.Presentation.Scenes;

/// <summary>
/// One of the game's screens, or of what goes over them, by a name each engine maps to its scene: what
/// <see cref="ISceneService"/> loads, shows and removes. A game lists its own once, a static field each (Messy's
/// <c>MessyScenes</c>), as the kit lists its own in <c>KitScenes</c>.
/// </summary>
/// <param name="Name">The scene's name: in Godot, its <c>res://</c> or <c>uid://</c> path.</param>
public readonly record struct SceneKey(string Name)
{
    /// <summary>Whether the key names a scene: false for <c>default</c>.</summary>
    public bool IsValid => !string.IsNullOrEmpty(Name);
}

/// <summary>
/// Loads, shows and removes the game's screens and what's over them, each by its key and in the background: the main
/// menu, the game, the HUD, a pause menu, a loading screen. Not the scenes a screen is made of (a unit, a button):
/// those are the screen's own. Every call starts at once, beside the others: await one before the next to order them.
/// A scene that can't load is reported, and changes nothing. Use it from the engine's main thread; in Godot, a node
/// takes the kit's by <c>[Inject]</c>.
/// </summary>
/// <remarks>
/// The scenes are a set loaded and unloaded by key, each in its layer (<see cref="SceneLayer"/>). A key that names none
/// (<c>default</c>), or a switch naming a scene twice, is an <see cref="ArgumentException"/>. An engine's to
/// implement, on its main thread.
/// </remarks>
/// <example>
/// The game preloaded behind the menu, then switched to under the loading screen, bound to the switch's progress:
/// <code source="Docs/Presenter/Snippets/Kit/Scenes.cs" region="PreloadAndSwitch" lang="csharp"/>
/// </example>
public interface ISceneService
{
    /// <summary>
    /// Loads the scene in the background, without showing it, so that a later <see cref="Load"/> or
    /// <see cref="Switch"/> of it doesn't wait.
    /// </summary>
    /// <param name="scene">The scene, by its key.</param>
    /// <param name="progress">
    /// Told how far the load is, from 0 to 1. A second preload of a scene whose first preload no <see cref="Load"/>
    /// or <see cref="Switch"/> has taken yet gives that first one's load, and its own progress isn't told.
    /// </param>
    /// <returns>Done once the scene is loaded, or couldn't be.</returns>
    /// <exception cref="ArgumentException"><paramref name="scene"/> names no scene (<c>default</c>).</exception>
    Task Preload(SceneKey scene, IProgress<float>? progress = null);

    /// <summary>Shows the scene in <paramref name="layer"/>, loading it first if it isn't yet.</summary>
    /// <param name="scene">The scene, by its key.</param>
    /// <param name="layer">Over the world, fixed on screen, or in it, following the game's camera.</param>
    /// <param name="progress">Told how far the load is, from 0 to 1: a loading screen's bar.</param>
    /// <returns>
    /// True once it's shown; false when it couldn't load, or that key is loaded or loading already (said), or it was
    /// unloaded while it loaded.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="scene"/> names no scene (<c>default</c>).</exception>
    Task<bool> Load(SceneKey scene, SceneLayer layer, IProgress<float>? progress = null);

    /// <summary>Removes the scene, or drops it while it's still loading.</summary>
    /// <param name="scene">The scene, by its key.</param>
    /// <returns>True once it's gone; false when it was neither loaded nor loading.</returns>
    /// <exception cref="ArgumentException"><paramref name="scene"/> names no scene (<c>default</c>).</exception>
    Task<bool> Unload(SceneKey scene);

    /// <summary>
    /// Replaces scenes with others in one go: loads <paramref name="load"/>, then, at the same frame's start, shows
    /// them and unloads <paramref name="unload"/>, from the main menu to the game, say. It only reports its progress: a
    /// loading screen is the caller's, a scene it loaded before (<see cref="Load"/>), bound to
    /// <paramref name="progress"/>: kept and shown around the switch, or unloaded with the old scenes (in
    /// <paramref name="unload"/>) or after.
    /// </summary>
    /// <param name="load">The scenes to show, each in its layer.</param>
    /// <param name="unload">The scenes to remove.</param>
    /// <param name="progress">
    /// Every scene of <paramref name="load"/> loading at once, the average of their parts. A report can come after the
    /// switch is done (posted), so a screen bound to it takes a late one: ignored once it's gone, or reset when it's
    /// shown for the next wait.
    /// </param>
    /// <returns>
    /// True when every scene is shown; false when one didn't load, or one of <paramref name="load"/> is loaded or
    /// loading already (said), the old scenes left as they were; false too when one was unloaded while it loaded, the
    /// rest switched all the same.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A key names no scene (<c>default</c>), or a scene is named twice, in <paramref name="load"/> or
    /// <paramref name="unload"/> or in both.
    /// </exception>
    Task<bool> Switch(
        IReadOnlyList<(SceneKey Scene, SceneLayer Layer)> load,
        IReadOnlyList<SceneKey> unload,
        IProgress<float>? progress = null
    );

    /// <summary>
    /// The scene's root node, when it's shown and is a <typeparamref name="T"/>: how the game reaches a screen it
    /// loaded, to bind a loading screen's bar or update the HUD.
    /// </summary>
    /// <param name="scene">The scene, by its key.</param>
    /// <param name="root">Its root, when this returns true; null otherwise.</param>
    /// <returns>
    /// True with its root; false when it isn't shown (not loaded, still loading, unloaded, or its root freed), or its
    /// root isn't a <typeparamref name="T"/>.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="scene"/> names no scene (<c>default</c>).</exception>
    bool TryGet<T>(SceneKey scene, [NotNullWhen(true)] out T? root)
        where T : class;

    /// <summary>
    /// The scenes shown, in the order they were asked for: a live view, changed by every <see cref="Load"/>,
    /// <see cref="Unload"/> and <see cref="Switch"/>, so copy it before looping over it while calling them.
    /// </summary>
    IReadOnlyList<SceneKey> Loaded { get; }
}

/// <summary>Where a scene goes.</summary>
public enum SceneLayer
{
    /// <summary>Fixed on screen, over the world: the HUD, menus, windows, a loading screen.</summary>
    Overlay,

    /// <summary>
    /// In the game's world, following its camera: the game itself, a map's chunk, an effect. The world's scenes are
    /// drawn in the order they were asked for, not depth-sorted with each other's objects: what must mix with them (a
    /// building units walk behind) goes into the scene's own sorted node instead.
    /// </summary>
    World,
}
