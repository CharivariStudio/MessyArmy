using System.Diagnostics.CodeAnalysis;

namespace Loum.Presentation.Scenes;

/// <summary>
/// A scene, neutral between engines: a name each engine maps to its scene (Godot: its res:// or uid:// path).
/// </summary>
public readonly record struct SceneKey(string Name)
{
    /// <summary>False for <c>default</c>: no scene named.</summary>
    public bool IsValid => !string.IsNullOrEmpty(Name);
}

/// <summary>
/// The game's scenes, a set loaded and unloaded by key, each in its layer: the screens (the main menu, the game) and
/// what's over them (the HUD, the pause menu, a loading screen); not the scenes a screen is made of (a unit, a button).
/// Each loaded in the background. Every call starts at once, beside the others: a caller wanting one after another
/// awaits. A scene that can't load is said, and changes nothing; a key that names none (<c>default</c>), or a switch
/// naming a scene twice, is an ArgumentException. An engine's to implement, on its main thread.
/// </summary>
/// <example>
/// The game preloaded behind the menu, then switched to under the loading screen, bound to the switch's progress:
/// <code source="Docs/Presenter/Snippets/Kit/Scenes.cs" region="PreloadAndSwitch" lang="csharp"/>
/// </example>
public interface ISceneService
{
    /// <summary>Loads the scene in the background, without showing it: a later Load or Switch doesn't wait.</summary>
    Task Preload(SceneKey scene, IProgress<float>? progress = null);

    /// <summary>Shows the scene in <paramref name="layer"/>, loading it first if it isn't yet.</summary>
    /// <returns>
    /// True once it's shown; false when it couldn't load, or that key is loaded or loading already (said), or it was
    /// unloaded while it loaded.
    /// </returns>
    Task<bool> Load(SceneKey scene, SceneLayer layer, IProgress<float>? progress = null);

    /// <summary>Removes the scene.</summary>
    /// <returns>True once it's gone; false when it wasn't loaded.</returns>
    Task<bool> Unload(SceneKey scene);

    /// <summary>
    /// Loads <paramref name="load"/>, then unloads <paramref name="unload"/>, at the same frame's start. It only
    /// reports its progress: a loading screen is the caller's, a scene it loaded before (<see cref="Load"/>), bound to
    /// <paramref name="progress"/>: kept and shown around the switch, or unloaded with the old scenes (in
    /// <paramref name="unload"/>) or after.
    /// </summary>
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
    Task<bool> Switch(
        IReadOnlyList<(SceneKey Scene, SceneLayer Layer)> load,
        IReadOnlyList<SceneKey> unload,
        IProgress<float>? progress = null
    );

    /// <summary>The scene's root, when it's shown and is a <typeparamref name="T"/>.</summary>
    /// <returns>
    /// True with its root; false when it isn't shown (not loaded, still loading, unloaded, or its root freed), or its
    /// root isn't a <typeparamref name="T"/>.
    /// </returns>
    bool TryGet<T>(SceneKey scene, [NotNullWhen(true)] out T? root)
        where T : class;

    /// <summary>
    /// The scenes shown, in the order they were asked for: a live view, changed by every Load, Unload and Switch, so
    /// copy it before looping over it while calling them.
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
