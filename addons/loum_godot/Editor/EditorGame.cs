#if TOOLS
using Godot;
using Loum.Presentation;

namespace Loum.GodotKit.Editor;

/// <summary>
/// What the kit's editor tools need of a game (#143, <c>addons/loum_godot/README.md</c>): its data folder, its
/// program, its map's projection and its elements. A game derives it once, as a <c>[Tool]</c> script, and names that
/// script in the project's settings under <see cref="Setting"/>; each tool finds it there, in the editor and headless
/// alike, so no tool knows a game.
/// </summary>
public abstract partial class EditorGame : RefCounted
{
    /// <summary>The project setting naming the game's script, a <c>res://</c> path.</summary>
    public const string Setting = "loum/editor/game";

    /// <summary>Made by <see cref="Load"/>, from the script the project's settings name, as a tool asks.</summary>
    protected EditorGame() { }

    /// <summary>The data folder the tools write into, a <c>res://</c> path: what the game's program reads.</summary>
    public abstract string DataFolder { get; }

    /// <summary>
    /// The game's program, an absolute path, empty when it isn't built: what writes into the data, with Loum's commands
    /// (<c>footprints</c>), run from the project's folder. The kit never writes the data itself.
    /// </summary>
    public abstract string Program { get; }

    /// <summary>The map's projection: its tile size, which turns the art's pixels into the sim's grid.</summary>
    public abstract Isometric Projection { get; }

    /// <summary>
    /// The sub-tiles a side the data cuts a tile into where a footprint stands (decision 445): what the editor's preview
    /// of a scene's footprint draws (#149), as the data's <c>check</c> reads its rows.
    /// </summary>
    public abstract int SubTiles { get; }

    /// <summary>
    /// Whether the game's map places <paramref name="element"/>, so that its data refuses it without a footprint: what
    /// the editor says when one goes (#149).
    /// </summary>
    public abstract bool Placed(string element);

    /// <summary>
    /// The elements whose footprint the art draws, each by its name in the data (<c>map_objects.tree</c>) and its scene
    /// (a <c>res://</c> path), in the order the tools report them.
    /// </summary>
    public abstract IReadOnlyList<(string Element, string Scene)> Footprinted { get; }

    /// <summary>
    /// The game's sounds for Write sounds: where their keys come from and go; null, the default, for a game without.
    /// </summary>
    public virtual SoundsSource? Sounds => null;

    /// <summary>
    /// The folder the game's program writes its looks into (decision 504), a <c>res://</c> path: what Write looks
    /// cleans of a run it stopped at its limit, the program itself knowing it too; empty, the default, for a game
    /// without looks, which Write looks then refuses.
    /// </summary>
    public virtual string LooksFolder => "";

    /// <summary>The game's, from the project's settings.</summary>
    /// <exception cref="InvalidOperationException">The setting is missing, or names no <c>[Tool]</c> script deriving this class.</exception>
    public static EditorGame Load()
    {
        var path = ProjectSettings.HasSetting(Setting) ? ProjectSettings.GetSetting(Setting).AsString() : "";
        if (path.Length == 0)
        {
            throw new InvalidOperationException(
                $"The project names no game for Loum's editor tools: set `{Setting}` in project.godot to the game's script deriving Loum.GodotKit.Editor.EditorGame."
            );
        }
        if (
            ResourceLoader.Load<CSharpScript>(path) is not { } script
            || script.New().AsGodotObject() is not EditorGame game
        )
        {
            throw new InvalidOperationException(
                $"`{Setting}` names `{path}`, which isn't a [Tool] script deriving Loum.GodotKit.Editor.EditorGame."
            );
        }
        return game;
    }
}
#endif
