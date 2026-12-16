#if TOOLS
using System.Text.Json;
using Godot;
using Loum.Presentation;

namespace Loum.GodotKit.Editor;

/// <summary>
/// "Write footprints" (#143, decisions 437, 441 and 444): every footprinted element's shapes read from its scene
/// (<see cref="FootprintShapes"/>) and handed, as plain vertices, to the game's program, whose <c>footprints</c>
/// command (Loum's <c>FootprintCommand</c>) writes each element's shapes, with the rows they block at a tile's centre
/// at the data's sub-tiles, and rewrites the data folder's <c>Generated/footprints.yaml</c> whole. Run from the
/// editor's menu and button (<see cref="LoumEditorPlugin"/>) and headless (<see cref="EditorToolRunner"/>), never on
/// Play; on save, one scene's element is <see cref="FootprintSave"/>'s (decision 443). An element whose scene's root has
/// <see cref="FootprintNode.FootprintFromColliders"/> unticked is left as it is; one ticked without a collider has its
/// footprint removed, as a save would. All or nothing: a shape it can't read writes nothing.
/// </summary>
internal static class FootprintTool
{
    /// <summary>Its name, in the menu and on the button.</summary>
    public const string Name = "Write footprints";

    /// <summary>What the designer is told of a ticked scene with no collider (decision 443).</summary>
    public const string NoCollider = "no collider, so it blocks nothing";

    /// <summary>
    /// How long a save's program may take before it's stopped (decision 448): a load of the data and one footprint,
    /// a few tenths of a second; the editor waits behind its progress window, and the bake for its lock, until then.
    /// </summary>
    public static readonly TimeSpan SaveTime = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long Write footprints' program may take before it's stopped (decision 448): every object, and maybe a slow
    /// first start of the program (a disk cold, a virus scanner reading a new program).
    /// </summary>
    public static readonly TimeSpan ToolTime = TimeSpan.FromMinutes(1);

    /// <summary>Writes every footprint <paramref name="game"/> lists; the lines say what happened to each, and true when nothing failed.</summary>
    public static (bool Done, IReadOnlyList<string> Lines) Run(EditorGame game) => PrepareAll(game).Finish();

    /// <summary>
    /// What <see cref="Run"/> writes, read now, on the editor's thread: every footprinted element's shapes, and the
    /// program to run on them within <see cref="ToolTime"/>, none when nothing is to be written.
    /// </summary>
    public static FootprintSave.Pending PrepareAll(EditorGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var lines = new List<string>();
        var elements = new List<(string Element, (int X, int Y)[][][] Shapes)>();
        var failed = false;
        foreach (var (element, scene) in game.Footprinted)
        {
            Node? root = null;
            try
            {
                root = Scene(scene).Instantiate(); // not in the tree: no script of it runs
                if (root is FootprintNode { FootprintFromColliders: false })
                {
                    lines.Add($"{element}: Footprint From Colliders is unticked in {scene}, so it's left as it is");
                    continue;
                }
                var shapes = FootprintShapes.Read(root, game.Projection);
                if (shapes.Length == 0)
                    lines.Add($"warning: {element}: {scene} has {NoCollider}{Refused(game, element)}");
                elements.Add((element, shapes));
            }
            catch (InvalidOperationException e)
            {
                lines.Add($"{element}: {e.Message}");
                failed = true;
            }
            finally
            {
                root?.Free();
            }
        }
        if (failed)
        {
            lines.Add("Nothing was written.");
            return new(false, lines, null);
        }
        return new(
            true,
            lines,
            elements.Count == 0 ? null : Prepare(game.Program, game.DataFolder, Json(elements), ToolTime)
        );
    }

    /// <summary>
    /// What follows <see cref="NoCollider"/> when <paramref name="element"/>'s footprint goes: that the data's check
    /// refuses it, and the build fails, when the game's map places it; empty otherwise.
    /// </summary>
    public static string Refused(EditorGame game, string element)
    {
        ArgumentNullException.ThrowIfNull(game);
        return game.Placed(element)
            ? ", and the map places it: with its footprint removed, the data's check refuses it and the build fails until a collider is back"
            : "";
    }

    /// <summary>The scene at <paramref name="path"/>.</summary>
    /// <exception cref="InvalidOperationException">There's none.</exception>
    public static PackedScene Scene(string path) =>
        ResourceLoader.Load<PackedScene>(path)
        ?? throw new InvalidOperationException($"`{path}` isn't a scene: fix the game's list of footprinted elements.");

    /// <summary>
    /// The elements as the command reads them: names and vertices, nothing else, in the game's order; one without a
    /// shape has its footprint removed.
    /// </summary>
    public static byte[] Json(IReadOnlyList<(string Element, (int X, int Y)[][][] Shapes)> elements)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteStartArray("elements");
            foreach (var (element, shapes) in elements)
            {
                json.WriteStartObject();
                json.WriteString("name", element);
                json.WriteStartArray("shapes");
                foreach (var shape in shapes)
                {
                    json.WriteStartArray();
                    foreach (var ring in shape)
                    {
                        json.WriteStartArray();
                        foreach (var (x, y) in ring)
                        {
                            json.WriteStartArray();
                            json.WriteNumberValue(x);
                            json.WriteNumberValue(y);
                            json.WriteEndArray();
                        }
                        json.WriteEndArray();
                    }
                    json.WriteEndArray();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>
    /// A run of the game's <paramref name="program"/> on the <paramref name="shapes"/> (<see cref="Json"/>), from the
    /// project's folder, writing into <paramref name="data"/> (a <c>res://</c> path, or a folder's whole path), stopped
    /// after <paramref name="limit"/>, what it was writing beside the generated file then deleted: its Godot paths made
    /// whole here, on the editor's thread, so that <see cref="ToolProgram.Run"/> calls no Godot API and runs on any
    /// thread (decision 448, a save's write in the background).
    /// </summary>
    public static ProgramRun Prepare(string program, string data, byte[] shapes, TimeSpan limit)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(shapes);
        var folder = ProjectSettings.GlobalizePath(data);
        return new(
            program,
            ProjectSettings.GlobalizePath("res://"),
            ["footprints", folder, "-"],
            shapes,
            limit,
            since => FootprintCommand.DeleteLeftovers(folder, since)
        );
    }
}
#endif
