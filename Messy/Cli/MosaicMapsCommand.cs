using System.Globalization;
using System.Text;
using Loum.Authoring;
using Loum.Benchmarks;
using Loum.Core;
using Messy.Game;

namespace Messy.Cli;

/// <summary>
/// <c>mosaic-maps</c> (#217; decision 478, mosaic#3's step 1): Messy's maps written for the Mosaic library's tests
/// (<see cref="MosaicMapFile"/>), with each route kind's tables hash the Mosaic gives them, which the library's frozen
/// copy of the kernel it was ported from must give too. The maps are the generator's of seeds 1 to <see cref="Seeds"/>,
/// as <c>run --seed</c> makes them from the data, and the routes benchmark's bare and wooded maps (<c>RouteMap</c>,
/// drawn by <see cref="RouteDraws"/>), 512 tiles a side, which the library generates for its bench and never commits.
/// </summary>
internal static class MosaicMapsCommand
{
    /// <summary>The command and its arguments, as the usage line shows them.</summary>
    internal const string Command = "mosaic-maps <data folder> <folder>";

    /// <summary>What a command line it refuses is told.</summary>
    internal const string Usage = "usage: " + Command;

    /// <summary>The generator's seeds it writes, from 1.</summary>
    internal const int Seeds = 6;

    /// <summary>
    /// Writes the maps into the folder <c>args[1]</c>, made if it isn't there, each <c>seed1.map</c> to
    /// <c>seed6.map</c>, <c>bare512.map</c> and <c>wooded512.map</c> written over, and a table of their hashes to
    /// <paramref name="output"/>, or why it refused. A file is opened before its map is checked: a map the kernel
    /// refused would leave its file empty and throw, though the data's and the benchmark's never are refused.
    /// </summary>
    /// <param name="assets">The assets root the data is loaded with, as <c>check</c> loads it.</param>
    /// <returns>The exit code: 0 when every map is written.</returns>
    public static int Run(IReadOnlyList<string> args, string assets, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        if (args is not [var from, var to])
        {
            output.WriteLine(Usage);
            return 1;
        }
        if (!Directory.Exists(from))
        {
            output.WriteLine($"`{from}` isn't a folder: {Usage}");
            return 1;
        }
        if (string.IsNullOrWhiteSpace(to))
        {
            output.WriteLine($"No folder to write the maps to: {Usage}");
            return 1;
        }
        var load = GameData.LoadFolder(from, LoumGame.Definition, assets);
        if (load.Data is not { } data)
        {
            output.WriteLine($"`{from}` doesn't load: run `check {from}` for its errors.");
            return 1;
        }
        var rows = new List<string>();
        try
        {
            _ = Directory.CreateDirectory(to);
            for (var seed = 1; seed <= Seeds; seed++)
            {
                if (!Generated(data, (ulong)seed, Path.Combine(to, $"seed{seed}.map"), rows, output))
                    return 1;
            }
            Bench(wooded: false, Path.Combine(to, $"bare{RouteDraws.Side}.map"), rows);
            Bench(wooded: true, Path.Combine(to, $"wooded{RouteDraws.Side}.map"), rows);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Couldn't write the maps to `{to}`: {error.Message}");
            return 1;
        }
        output.WriteLine(
            $"Wrote {Seeds + 2} maps to `{to}`, in the Mosaic library's test format ({MosaicMapFile.Format}), with each body's tables hash the Mosaic gives:"
        );
        output.WriteLine();
        output.WriteLine("| map | tiles a side | body | route kind | radius mt | tables hash |");
        output.WriteLine("| --- | ---: | ---: | --- | ---: | --- |");
        foreach (var row in rows)
            output.WriteLine(row);
        return 0;
    }

    /// <summary>
    /// Writes the map <c>run --seed <paramref name="seed"/></c> starts on to <paramref name="path"/>: the sim made as
    /// <c>run</c> makes it, the data's first factions picked, and the map its routes are made of, read before the sim is
    /// gone. Adds its rows to <paramref name="rows"/>; false, and why said, when there's no such sim.
    /// </summary>
    internal static bool Generated(GameData data, ulong seed, string path, List<string> rows, TextWriter output)
    {
        if (RunCommand.Picks(data, null, output) is not { } picks)
            return false;
        // Threads and path workers change the speed, never the map (decision 182): none, to keep it light.
        using var sim = new Sim(seed, data, MessyStart.Of(data, picks), 1, Sim.DefaultRowsPerWorker, 0);
        MessyMap map;
        try
        {
            map = MessySystems.Add(sim, data);
        }
        catch (InvalidOperationException error) // a map too small for the start, or none: said, as `run` says it
        {
            output.WriteLine(error.Message);
            return false;
        }
        var terrains = map.Terrains;
        var kinds = terrains.Kinds;
        if (kinds == 0)
        {
            output.WriteLine("The data's units move by no kind of movement a terrain lists: the map has no routes.");
            return false;
        }
        var names = new string[kinds];
        for (var kind = 0; kind < kinds; kind++)
            names[kind] = terrains.Name(kind);
        var title = string.Create(
            CultureInfo.InvariantCulture,
            $"Messy's generator, `run --seed {seed}`: {map.Size} by {map.Size} tiles; bodies: {names.AsValueEnumerable().JoinToString(", ")}"
        );
        var hashes = Written(
            path,
            writer =>
                MosaicMapFile.Write(
                    writer,
                    title,
                    map.Size,
                    map.Size,
                    kinds,
                    map.Costs(),
                    map.Ground(buildings: false), // a generated map holds no building
                    map.Masks(),
                    map.MapObjects()
                )
        );
        for (var kind = 0; kind < kinds; kind++)
            rows.Add(Row(Path.GetFileName(path), map.Size, kind, names[kind], terrains.Radius(kind), hashes[kind]));
        return true;
    }

    // The routes benchmark's map, bare or wooded, written to `path` as its report makes it (RoutesReport.Made): one
    // route kind, a point.
    private static void Bench(bool wooded, string path, List<string> rows)
    {
        var costs = RouteDraws.Costs(RouteDraws.Seed, RouteDraws.Side, out _);
        var title = string.Create(
            CultureInfo.InvariantCulture,
            $"Loum's routes benchmark, RouteMap.{(wooded ? "Wooded" : "Of")}({RouteDraws.Seed}): {RouteDraws.Side} by {RouteDraws.Side} tiles, {(wooded ? "Messy's trees and boulders on it" : "bare")}; one body, a point"
        );
        (MapGround Ground, ulong[] Masks, MapObject[] Objects) woods = wooded
            ? RouteDraws.Woods(RouteDraws.Seed, costs, RouteDraws.Side)
            : (MapGround.None, [], []);
        var hashes = Written(
            path,
            writer =>
                MosaicMapFile.Write(
                    writer,
                    title,
                    RouteDraws.Side,
                    RouteDraws.Side,
                    1,
                    costs,
                    woods.Ground,
                    woods.Masks,
                    woods.Objects
                )
        );
        rows.Add(Row(Path.GetFileName(path), RouteDraws.Side, 0, "a point", 0, hashes[0]));
    }

    // `write` given a writer of the file at `path`, UTF-8 and lines ended by "\n" on every machine, so the same map is
    // the same file whoever writes it.
    private static ulong[] Written(string path, Func<TextWriter, ulong[]> write)
    {
        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(false)) { NewLine = "\n" };
        return write(writer);
    }

    private static string Row(string file, int side, int kind, string name, int radius, ulong hash) =>
        string.Create(CultureInfo.InvariantCulture, $"| {file} | {side} | {kind} | {name} | {radius} | {hash:x16} |");
}
