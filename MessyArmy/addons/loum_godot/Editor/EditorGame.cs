#if TOOLS
using Godot;
using Loum.Presentation;

namespace Loum.GodotKit.Editor;

/// <summary>
/// Editor only: what the kit's editor tools need to know of a game: its data folder, its program, its map's projection
/// and its map objects. A game derives it once, as a <c>[Tool]</c> script, and names that script in the project's
/// settings under <see cref="Setting"/>; every tool finds it there, in the editor and headless alike.
/// </summary>
/// <remarks>
/// #143; the Manual's <c>Docs/Presenter/manual/editor-tools.md</c>, "Write a tool of your own". No tool knows a game:
/// a tool needing more of one adds an abstract member here.
/// </remarks>
public abstract partial class EditorGame : RefCounted
{
    /// <summary>The project setting naming the game's script, a <c>res://</c> path.</summary>
    public const string Setting = "loum/editor/game";

    /// <summary>Made by <see cref="Load"/>, from the script the project's settings name, as a tool asks.</summary>
    protected EditorGame() { }

    /// <summary>
    /// The data folder the tools write into, a <c>res://</c> path, which may lead out of Godot's project
    /// (<c>res://../Messy/Data</c>): what the game's program reads.
    /// </summary>
    public abstract string DataFolder { get; }

    /// <summary>
    /// The game's command-line program, an absolute path, or empty when it isn't built: what the tools run, from the
    /// project's folder, to write into the data. The kit never writes the data itself.
    /// </summary>
    /// <remarks>It writes with Loum's commands, <c>footprints</c> and <c>looks</c> among them.</remarks>
    public abstract string Program { get; }

    /// <summary>The map's projection: its tile size, which turns the art's pixels into the sim's grid.</summary>
    public abstract Isometric Projection { get; }

    /// <summary>
    /// How many sub-tiles a side the data cuts a tile into where a footprint stands: what the editor's preview of a
    /// scene's footprint is drawn at.
    /// </summary>
    /// <remarks>Decision 445; the preview is #149's. The data's <c>check</c> reads a footprint's rows by it.</remarks>
    public abstract int SubTiles { get; }

    /// <summary>
    /// Whether the game's map places the map object <paramref name="element"/>, so that its data refuses it without a
    /// footprint: the editor then warns when its footprint goes.
    /// </summary>
    /// <remarks>#149.</remarks>
    /// <param name="element">The map object, by its name in the data: <c>map_objects.tree</c>.</param>
    public abstract bool Placed(string element);

    /// <summary>
    /// The map objects whose footprint the art draws, each by its name in the data (<c>map_objects.tree</c>) and its
    /// scene (a <c>res://</c> path), in the order the tools report them.
    /// </summary>
    public abstract IReadOnlyList<(string Element, string Scene)> Footprinted { get; }

    /// <summary>
    /// The game's sounds for Write sounds: where their keys come from and go; null, the default, for a game without.
    /// </summary>
    public virtual SoundsSource? Sounds => null;

    /// <summary>
    /// The folder the game's program writes its looks into, a <c>res://</c> path; empty, the default, for a game
    /// without looks, which Write looks then refuses.
    /// </summary>
    /// <remarks>
    /// Decision 504. Write looks cleans it of a run it stopped at its limit; the program itself knows the folder too.
    /// </remarks>
    public virtual string LooksFolder => "";

    /// <summary>The game's, made from the script the project's settings name under <see cref="Setting"/>.</summary>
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
