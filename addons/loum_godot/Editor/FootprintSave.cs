#if TOOLS
using System.Reflection;
using Godot;

namespace Loum.GodotKit.Editor;

/// <summary>
/// "Footprint on save" (#149, decision 443): when the editor saves a scene whose root is a <see cref="FootprintNode"/>
/// with its box ticked, that scene's element's footprint written from its collision shapes, through the same door as
/// Write footprints (<see cref="FootprintTool.Prepare"/>, the game's <c>footprints</c> command given that one element),
/// which writes only what differs; without a collider, its footprint removed. An unticked scene is never written. What
/// the save gives is read here, on the editor's thread, at the save, and the program run later on another
/// (<see cref="Pending.Finish"/>, in turn behind Loum's <see cref="Loum.Presentation.DataWrites"/>). A failure is
/// said in the Output panel, the scene saved anyway: only the footprint is left as it was, which the node's warning
/// then says, read from the generated file (<see cref="FootprintPreview"/>).
/// </summary>
internal static class FootprintSave
{
    /// <summary>Its name, before each line it says.</summary>
    public const string Name = "Footprint on save";

    // The scripts of the FootprintNode classes, by their res:// paths: a scene's root is one when its script is among
    // them. The game's scripts are compiled into the project's one assembly, the kit's own, so they're all here; made
    // once an assembly, when first asked, a reload making it again. Looked up only.
    private static HashSet<string>? _scripts;

    /// <summary>
    /// What saving the scene at <paramref name="path"/> does to its element's footprint, read now, on the editor's
    /// thread: null when its root is no <see cref="FootprintNode"/>, nothing then said; else the write to finish.
    /// </summary>
    public static Pending? Saved(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            // Every scene the editor saves comes here (the main scene, Save All, the save before Play): those whose
            // root isn't a FootprintNode are told apart from the scene's state alone, the editor's own copy, never
            // loaded again nor instantiated.
            if (
                (!path.EndsWith(".tscn", StringComparison.Ordinal) && !path.EndsWith(".scn", StringComparison.Ordinal))
                || ResourceLoader.Load<PackedScene>(path) is not { } saved
                || !Footprinted(saved)
            )
            {
                return null;
            }
            // From the file just saved, never the cache, which another scene's edit may hold.
            return ResourceLoader.Load<PackedScene>(path, cacheMode: ResourceLoader.CacheMode.Ignore) is { } scene
                ? Prepare(null, path, scene, null)
                : null;
        }
        catch (Exception error) // whatever failed, the artist reads why, the scene saved and the editor running on
        {
            return new(false, [error.Message], null);
        }
    }

    /// <summary>
    /// Whether <paramref name="scene"/>'s root is a <see cref="FootprintNode"/>, read from its state: its script, or the
    /// script of the scene it inherits.
    /// </summary>
    public static bool Footprinted(PackedScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var state = scene.GetState();
        if (state.GetNodeCount() == 0)
            return false;
        for (var i = 0; i < state.GetNodePropertyCount(0); i++)
        {
            if (state.GetNodePropertyName(0, i) == "script")
            {
                return state.GetNodePropertyValue(0, i).AsGodotObject() is Script script
                    && (_scripts ??= FootprintScripts()).Contains(script.ResourcePath);
            }
        }
        return state.GetNodeInstance(0) is { } inherited && Footprinted(inherited);
    }

    private static HashSet<string> FootprintScripts()
    {
        var scripts = new HashSet<string>(StringComparer.Ordinal);
        Type?[] types;
        try
        {
            types = typeof(FootprintNode).Assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e) // a type whose assembly isn't loaded here (the editor's, in a game): the rest
        {
            types = e.Types;
        }
        foreach (var type in types)
        {
            if (
                type is not null
                && type.IsAssignableTo(typeof(FootprintNode))
                && type.GetCustomAttribute<ScriptPathAttribute>(inherit: false) is { } at
            )
            {
                _ = scripts.Add(at.Path);
            }
        }
        return scripts;
    }

    /// <summary>
    /// What saving <paramref name="scene"/>, the scene at <paramref name="path"/>, does to its element's footprint, its
    /// element looked up in <paramref name="game"/>'s list (the project's when null) and written into
    /// <paramref name="data"/> (the game's data folder when null), written now: <see cref="Prepare"/> then
    /// <see cref="Pending.Finish"/>, a test giving the game, a scene made in memory and a copy of the data.
    /// </summary>
    /// <exception cref="InvalidOperationException">The project names no game (<see cref="EditorGame.Load"/>).</exception>
    public static (bool Done, IReadOnlyList<string> Lines)? Write(
        EditorGame? game,
        string path,
        PackedScene scene,
        string? data
    ) => Prepare(game, path, scene, data)?.Finish();

    /// <summary>
    /// What saving <paramref name="scene"/> does to its element's footprint, as <see cref="Write"/> says, read now, on
    /// the editor's thread: its shapes, its element and the program's paths; null when its root is no
    /// <see cref="FootprintNode"/>. The program runs when the result is finished (<see cref="Pending.Finish"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The project names no game (<see cref="EditorGame.Load"/>).</exception>
    public static Pending? Prepare(EditorGame? game, string path, PackedScene scene, string? data)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(scene);
        var root = scene.Instantiate(); // not in the tree: no script of it runs
        try
        {
            if (root is not FootprintNode node)
                return null;
            if (!node.FootprintFromColliders)
            {
                return new(
                    true,
                    [$"{path}: Footprint From Colliders is unticked, so its footprint is left as it is"],
                    null
                );
            }
            game ??= EditorGame.Load();
            if (Element(game, path) is not { } element)
            {
                return new(
                    true,
                    [
                        $"warning: {path} is no element's scene in the game's list (`{EditorGame.Setting}`), so no footprint was written",
                    ],
                    null
                );
            }
            (int X, int Y)[][][] shapes;
            try
            {
                shapes = FootprintShapes.Read(root, game.Projection);
            }
            catch (InvalidOperationException e)
            {
                return new(false, [$"{element}: {e.Message} Its footprint was left as it was."], null);
            }
            var lines = new List<string>();
            if (shapes.Length == 0)
            {
                lines.Add(
                    $"warning: {element}: {path} has {FootprintTool.NoCollider}{FootprintTool.Refused(game, element)}"
                );
            }
            return new(
                true,
                lines,
                FootprintTool.Prepare(
                    game.Program,
                    data ?? game.DataFolder,
                    FootprintTool.Json([(element, shapes)]),
                    FootprintTool.SaveTime
                )
            );
        }
        finally
        {
            root.Free();
        }
    }

    /// <summary>
    /// The element of <paramref name="game"/>'s list drawn by the scene at <paramref name="path"/>; null when none is.
    /// </summary>
    public static string? Element(EditorGame game, string path)
    {
        ArgumentNullException.ThrowIfNull(game);
        foreach (var (element, scene) in game.Footprinted)
        {
            if (string.Equals(scene, path, StringComparison.Ordinal))
                return element;
        }
        return null;
    }

    /// <summary>
    /// What a save does to its element's footprint, read at the save: what it has to say already, and
    /// <paramref name="Run"/>, the game's program to run, null when there's none to run; <paramref name="Done"/> false
    /// when it failed already.
    /// </summary>
    internal sealed record Pending(bool Done, IReadOnlyList<string> Lines, ProgramRun? Run)
    {
        /// <summary>
        /// The program run, when there's one: the lines to say, and false when it failed. It calls no Godot API, so it
        /// runs on any thread, and never throws.
        /// </summary>
        public (bool Done, IReadOnlyList<string> Lines) Finish()
        {
            if (Run is null)
                return (Done, Lines);
            var lines = new List<string>(Lines);
            try
            {
                var (exit, said) = FootprintTool.RunProgram(Run);
                lines.AddRange(said);
                return (Done && exit == 0, lines);
            }
            catch (Exception error) // off the editor's thread, whatever failed is said, never thrown into a task
            {
                lines.Add(error.Message);
                return (false, lines);
            }
        }
    }
}
#endif
