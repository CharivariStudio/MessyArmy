using System.Globalization;
using Loum.Core;
using Messy.Game;

namespace Messy.Cli;

/// <summary>
/// <c>save replay</c> (decision 414, #304): the save's game played again from its seed, its start and its command log,
/// with Messy's systems as <c>run</c> adds them, and its end compared with the save's checksum. Refused when the build
/// or the data aren't the save's, saying which, and when its log doesn't go back to tick 0.
/// </summary>
internal static class ReplayCommand
{
    /// <summary>The command and its arguments, as the usage line shows them.</summary>
    internal const string Command =
        "save replay <file> <data folder> [--threads <count>] [--rows-per-worker <count>] [--path-workers <count>] [--search mosaic|jpsw]";

    private const string Usage = "usage: " + Command;

    /// <summary>Replays the save <paramref name="args"/> names, the words after <c>save replay</c>, writing to <paramref name="output"/>.</summary>
    /// <returns>The exit code: 0 when the replay ends on the save's checksum.</returns>
    public static int Run(IReadOnlyList<string> args, string assets, TextWriter output)
    {
        if (args.Count < 2)
        {
            output.WriteLine(Usage);
            return 1;
        }
        if (Options(args, out var threads, out var rows, out var workers, out var search) is { } wrong)
        {
            output.WriteLine($"{wrong} {Usage}");
            return 1;
        }
        if (Loum.Authoring.DataCommands.Load(args[1], LoumGame.Definition, assets, output) is not { } data)
            return 1;
        SimReplay replay;
        try
        {
            replay = Sim.Replay(args[0], data, sim => MessySystems.Add(sim, data, search), threads, rows, workers);
        }
        catch (InvalidOperationException error) // a map too small for the start, bodies under JPSW: said, as `run` says it
        {
            output.WriteLine(error.Message);
            return 1;
        }
        var culture = CultureInfo.InvariantCulture;
        if (replay.Refusal is { } refusal)
        {
            output.WriteLine(replay.Subject is null ? $"Refused: {refusal}" : $"Refused: {refusal} ({replay.Subject})");
            return 1;
        }
        if (replay.PartedAt is { } parted)
        {
            output.WriteLine(
                string.Create(
                    culture,
                    $"replay parts from the log at tick {parted}: a command for it was stamped otherwise than logged; checksum at tick {replay.Tick}: {replay.Checksum:x16}"
                )
            );
            return 1;
        }
        if (!replay.Matches)
        {
            output.WriteLine(
                string.Create(
                    culture,
                    $"replay differs at tick {replay.Tick}: checksum {replay.Checksum:x16}, the save's {replay.Saved:x16}, {replay.Commands} commands sent"
                )
            );
            if (replay.Maps is { } maps)
                output.WriteLine($"  the map's route tables aren't the save's, as under another search: {maps}");
            return 1;
        }
        output.WriteLine(
            string.Create(
                culture,
                $"replay matches: tick {replay.Tick}, checksum {replay.Checksum:x16}, {replay.Commands} commands sent"
            )
        );
        return 0;
    }

    // The options after the file and the folder: null, or what's wrong with them.
    private static string? Options(
        IReadOnlyList<string> args,
        out int threads,
        out int rowsPerWorker,
        out int pathWorkers,
        out Search search
    )
    {
        (threads, rowsPerWorker, pathWorkers, search) = (
            0,
            Sim.DefaultRowsPerWorker,
            Sim.DefaultPathWorkers,
            Search.Mosaic
        );
        for (var i = 2; i < args.Count; i += 2)
        {
            if (i + 1 >= args.Count)
                return $"{args[i]} needs a value.";
            var (option, value) = (args[i], args[i + 1]);
            var number = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed);
            switch (option)
            {
                case "--threads" when number && parsed is >= 1 and <= 64:
                    threads = parsed;
                    break;
                case "--rows-per-worker" when number && parsed >= 1:
                    rowsPerWorker = parsed;
                    break;
                case "--path-workers" when number && parsed <= Sim.MostPathWorkers:
                    pathWorkers = parsed;
                    break;
                case "--search" when value == "mosaic":
                    search = Search.Mosaic;
                    break;
                case "--search" when value == "jpsw":
                    search = Search.Jpsw;
                    break;
                default:
                    return $"`{option} {value}` isn't an option of save replay.";
            }
        }
        return null;
    }
}
