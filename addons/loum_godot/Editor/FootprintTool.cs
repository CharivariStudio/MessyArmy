#if TOOLS
using System.Diagnostics;
using System.Text;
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

    // How long a program's pipes may stay open once it ended, and how long a stopped one may take to go.
    private static readonly TimeSpan Closing = TimeSpan.FromSeconds(5);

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
    /// after <paramref name="limit"/>: its Godot paths made whole here, on the editor's thread, so that
    /// <see cref="RunProgram"/> calls no Godot API and runs on any thread (decision 448, a save's write in the
    /// background).
    /// </summary>
    public static ProgramRun Prepare(string program, string data, byte[] shapes, TimeSpan limit)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(shapes);
        return new(
            program,
            ProjectSettings.GlobalizePath("res://"),
            ProjectSettings.GlobalizePath(data),
            shapes,
            limit
        );
    }

    /// <summary>
    /// The game's program run as <paramref name="run"/> says: its exit code and what it said. Stopped at its limit,
    /// the file it was writing beside the generated one is deleted (decision 448). It calls no Godot API, so it runs
    /// on any thread.
    /// </summary>
    public static (int Exit, List<string> Lines) RunProgram(ProgramRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var program = run.Program;
        if (program.Length == 0 || !File.Exists(program))
        {
            return (
                1,
                [
                    $"The game's program isn't built{(program.Length == 0 ? "" : $": `{program}`")}. Build the project (Godot's Build, or `dotnet build`), then write again.",
                ]
            );
        }
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = run.Folder,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("footprints");
        start.ArgumentList.Add(run.Data);
        start.ArgumentList.Add("-");
        var started = DateTime.UtcNow;
        using var process =
            Process.Start(start) ?? throw new InvalidOperationException($"`{program}` couldn't be started.");
        // The limit runs from here: the shapes are fed on a task of their own, since a pipe holds a few kilobytes and a
        // program that never reads them would block a write here for ever.
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        var feed = Task.Run(() =>
        {
            try
            {
                process.StandardInput.BaseStream.Write(run.Shapes);
                process.StandardInput.Close();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) // it stopped before reading them
            { }
        });
        if (!process.WaitForExit(run.Limit))
            return (1, Stopped(process, run, started));
        var lines = new List<string>();
        // Its output ends when its pipes close; a child it left running may hold them: what came is said.
        try
        {
            _ = Task.WhenAll(output, errors, feed).Wait(Closing);
        }
        catch (AggregateException) // a stream that failed: what the others said is said
        { }
        if (!output.IsCompleted || !errors.IsCompleted)
        {
            lines.Add(
                $"`{program}` ended, but its output stayed open {Closing.TotalSeconds} s: what it said there is left out."
            );
        }
        else if (!feed.IsCompleted)
        {
            lines.Add($"`{program}` ended, but its input stayed open {Closing.TotalSeconds} s.");
        }
        foreach (var text in new[] { output, errors })
        {
            if (!text.IsCompletedSuccessfully)
                continue;
            foreach (var line in text.Result.Split('\n'))
            {
                if (line.TrimEnd('\r') is { Length: > 0 } said)
                    lines.Add(said);
            }
        }
        return (process.ExitCode, lines);
    }

    // A program at its limit stopped, with its children, waited for a while, and what it was writing beside the
    // generated file deleted (decision 448): said as stopped whatever of that fails, a failure as a further line.
    private static List<string> Stopped(Process process, ProgramRun run, DateTime started)
    {
        var lines = new List<string>
        {
            $"`{run.Program}` took more than {run.Limit.TotalSeconds} s, and was stopped: see what it wrote with git.",
        };
        var gone = false;
        try
        {
            process.Kill(entireProcessTree: true);
            // Bounded, as a child that escaped could hold its pipes.
            gone = process.WaitForExit(Closing);
            // The feed's write, blocked on a pipe nothing reads any more, ends (its ObjectDisposedException caught).
            process.StandardInput.BaseStream.Dispose();
        }
        catch (Exception e) // whatever failed, it was stopped at its limit, and that's said first
        {
            lines.Add($"Stopping it failed: {e.Message}");
        }
        if (!gone)
        {
            lines.Add($"It hadn't ended {Closing.TotalSeconds} s after it was stopped: what it was writing is left.");
            return lines;
        }
        try
        {
            _ = FootprintCommand.DeleteLeftovers(run.Data, started); // gone, so never under it: its own cleanup never ran
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lines.Add($"What it was writing beside the generated file couldn't be deleted: {e.Message}");
        }
        return lines;
    }
}

/// <summary>
/// A run of the game's <c>footprints</c> command as <see cref="FootprintTool.Prepare"/> made it: the
/// <paramref name="Program"/>, started in the project's <paramref name="Folder"/>, writing into the
/// <paramref name="Data"/> folder, both whole paths, given the <paramref name="Shapes"/> as JSON, never changed after,
/// and stopped after <paramref name="Limit"/>.
/// </summary>
internal sealed record ProgramRun(string Program, string Folder, string Data, byte[] Shapes, TimeSpan Limit);
#endif
