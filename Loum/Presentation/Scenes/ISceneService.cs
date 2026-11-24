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
/// The main scene, the one filling the window (the main menu, the game…), and the scenes added over it (the HUD, the
/// pause menu); not the scenes a screen is made of (a unit, a button). Each loaded in the background. Replace and
/// Add take effect one after another in the order they're called; Preload runs beside them. A scene that can't load is
/// said, and changes nothing; a key that names none (<c>default</c>) is an ArgumentException. An engine's to
/// implement, on its main thread.
/// </summary>
public interface ISceneService
{
    /// <summary>Loads the scene in the background, without showing it: a later Replace or Add doesn't wait.</summary>
    /// <param name="progress">Told from 0 to 1 as it loads.</param>
    Task Preload(SceneKey scene, IProgress<float>? progress = null);

    /// <summary>
    /// Shows the scene in place of the current main one, loading it first if it isn't yet; the scenes added over the
    /// old one go with it. Done once the scene is in place (its nodes' <c>_Ready</c> run): true; or false when it
    /// couldn't load, said, nothing changed.
    /// </summary>
    /// <param name="progress">Told from 0 to 1 as it loads.</param>
    Task<bool> Replace(SceneKey scene, IProgress<float>? progress = null);

    /// <summary>Shows the scene with the current main one, which stays; disposing the result removes it.</summary>
    /// <param name="layer">Where it goes: fixed on screen over everything, or in the world with the main scene.</param>
    /// <param name="progress">Told from 0 to 1 as it loads.</param>
    Task<IAddedScene> Add(SceneKey scene, SceneLayer layer = SceneLayer.Overlay, IProgress<float>? progress = null);

    /// <summary>
    /// Removes the scenes of that key added over the main one, in turn with Replace and Add (#227): the main menu,
    /// once Play has added the game, the one who adds a scene not always the one who ends it. Done once they're out
    /// of the tree: true, or false when none was there.
    /// </summary>
    Task<bool> Unload(SceneKey scene);
}

/// <summary>Where an added scene goes.</summary>
public enum SceneLayer
{
    /// <summary>Fixed on screen, over everything: the HUD, menus, windows.</summary>
    Overlay,

    /// <summary>
    /// In the game's world, with the main scene, following its camera: a map's chunk, an effect. Drawn after the main
    /// scene, not depth-sorted with its objects: what must mix with them (a building units walk behind) goes into the
    /// main scene's own sorted node instead.
    /// </summary>
    World,
}

/// <summary>A scene added over the main one: disposed, it's removed, once; Replace removes it too.</summary>
public interface IAddedScene : IDisposable
{
    /// <summary>The scene added.</summary>
    SceneKey Scene { get; }

    /// <summary>Whether it was added: false when it couldn't load (said), the handle then doing nothing.</summary>
    bool Added { get; }
}
