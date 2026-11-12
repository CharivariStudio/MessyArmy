#if TOOLS
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Godot;

namespace Loum.GodotKit.Editor;

/// <summary>
/// "Write footprints" (#143, decisions 437, 441 and 444): every footprinted element's shapes read from its scene
/// (<see cref="FootprintShapes"/>) and handed, as plain vertices, to the game's program, whose <c>footprints</c>
/// command (Loum's <c>FootprintCommand</c>) writes each element's shapes, with the rows they block at a tile's centre
/// at the data's sub-tiles, and rewrites the data folder's <c>Generated/footprints.yaml</c> whole. Run from the
/// editor's menu and button (<see cref="LoumEditorPlugin"/>) and headless (<see cref="EditorToolRunner"/>), never by
/// itself: not on Play, not on save. All or nothing: a shape it can't read writes nothing.
/// </summary>
internal static class FootprintTool
{
    /// <summary>Its name, in the menu and on the button.</summary>
    public const string Name = "Write footprints";

    // How long the program may take before it's given up on: a load of the data, a few footprints.
    private static readonly TimeSpan MostTime = TimeSpan.FromMinutes(1);

    /// <summary>Writes every footprint <paramref name="game"/> lists; the lines say what happened to each, and true when nothing failed.</summary>
    public static (bool Done, IReadOnlyList<string> Lines) Run(EditorGame game)
    {
        ArgumentNullException.ThrowIfNull(game);
        var lines = new List<string>();
        var elements = new List<(string Element, (int X, int Y)[][][] Shapes)>();
        var failed = false;
        foreach (var (element, scene) in game.Footprinted)
        {
            try
            {
                var shapes = FootprintShapes.Read(Scene(scene), game.Projection);
                if (shapes.Length == 0)
                    lines.Add($"{element}: without a shape in {scene}, left as it is");
                else
                    elements.Add((element, shapes));
            }
            catch (InvalidOperationException e)
            {
                lines.Add($"{element}: {e.Message}");
                failed = true;
            }
        }
        if (failed)
        {
            lines.Add("Nothing was written.");
            return (false, lines);
        }
        if (elements.Count == 0)
            return (true, lines);
        var (exit, said) = Write(game, Json(elements));
        lines.AddRange(said);
        return (exit == 0, lines);
    }

    /// <summary>The scene at <paramref name="path"/>.</summary>
    /// <exception cref="InvalidOperationException">There's none.</exception>
    public static PackedScene Scene(string path) =>
        ResourceLoader.Load<PackedScene>(path)
        ?? throw new InvalidOperationException($"`{path}` isn't a scene: fix the game's list of footprinted elements.");

    // The elements as the command reads them: names and vertices, nothing else, in the game's order.
    private static byte[] Json(List<(string Element, (int X, int Y)[][][] Shapes)> elements)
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

    // The game's program run on the shapes, from the project's folder: its exit code and what it said.
    private static (int Exit, List<string> Lines) Write(EditorGame game, byte[] shapes)
    {
        var program = game.Program;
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
            WorkingDirectory = ProjectSettings.GlobalizePath("res://"),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("footprints");
        start.ArgumentList.Add(ProjectSettings.GlobalizePath(game.DataFolder));
        start.ArgumentList.Add("-");
        using var process =
            Process.Start(start) ?? throw new InvalidOperationException($"`{program}` couldn't be started.");
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            process.StandardInput.BaseStream.Write(shapes);
            process.StandardInput.Close();
        }
        catch (IOException) // it stopped before reading them: what it said says why
        { }
        if (!process.WaitForExit(MostTime))
        {
            process.Kill();
            return (
                1,
                [$"`{program}` took more than {MostTime.TotalSeconds} s, and was stopped: see what it wrote with git."]
            );
        }
        var lines = new List<string>();
        foreach (var text in new[] { output.Result, errors.Result })
        {
            foreach (var line in text.Split('\n'))
            {
                if (line.TrimEnd('\r') is { Length: > 0 } said)
                    lines.Add(said);
            }
        }
        return (process.ExitCode, lines);
    }
}
#endif
