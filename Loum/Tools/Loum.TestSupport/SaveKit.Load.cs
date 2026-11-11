using System.Globalization;
using Loum.Authoring;
using Loum.Core;

namespace Loum.TestSupport;

public static partial class SaveKit
{
    // Decision 384: the round trip and the continuation, at 1 and 4 threads.
    private static readonly int[] Threads = [1, 4];

    /// <summary>
    /// The round trip (decision 376): <paramref name="sim"/> saved, the file loaded, the loaded sim saved: the two files
    /// must be byte for byte the same. Blind to what a save forgets, which <see cref="Continuation"/> sees. Each line is
    /// what went wrong; none when the files are alike.
    /// </summary>
    /// <param name="sim">The sim, between two ticks, on this thread.</param>
    /// <param name="data">The data it was made from.</param>
    /// <param name="addSystems">Adds the game's systems, as a new game does (decision 388).</param>
    public static IReadOnlyList<string> RoundTrip(Sim sim, GameData data, Action<Sim> addSystems)
    {
        ArgumentNullException.ThrowIfNull(sim);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(addSystems);
        var folder = Directory.CreateTempSubdirectory("loum-round-trip-");
        try
        {
            var saved = Path.Combine(folder.FullName, "saved.sav");
            Save(sim, saved);
            var load = LoadBeside(sim, saved, data, addSystems);
            if (load.Sim is not { } loaded)
                return [Refused("loaded", load)];
            using (loaded)
                return Again(loaded, saved, folder.FullName) is { } apart ? [apart] : [];
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// The continuation (decisions 382, 386, 400 and 402), for any game: a sim played, saved, then loaded twice, once as
    /// saved and once with every table's rows and the tables themselves made the other way round. Each load is saved
    /// again, its file the one it was loaded from (the round trip), then ticks <paramref name="ticks"/> times beside the
    /// sim it was taken from, the two compared right after the load and after every tick: the checksum, and every value
    /// either holds on what a save names, the game's components, <c>[Fixed]</c> and <c>[Derived]</c> among them, and what
    /// a unit reads from its prefab. All that at 1 and 4 threads. So a state a save forgets, a value it can't hold, a
    /// field a system keeps, or a system depending on row order shows here, not in a player's game. Each line is the
    /// first time a load went apart, with what differed; none when every load kept up.
    /// </summary>
    /// <param name="data">The data the game's sims are made from.</param>
    /// <param name="played">
    /// Makes a sim at that many threads, on this thread, its systems added, and plays it to where it's saved: as the game
    /// does, with whatever it wants a save to meet (units gone, references to them, rows out of order).
    /// </param>
    /// <param name="addSystems">Adds the game's systems to a loaded sim, as a new game does (decision 388).</param>
    /// <param name="ticks">How many ticks each load runs beside the sim it was taken from.</param>
    public static IReadOnlyList<string> Continuation(
        GameData data,
        Func<int, Sim> played,
        Action<Sim> addSystems,
        int ticks
    )
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(played);
        ArgumentNullException.ThrowIfNull(addSystems);
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        var found = new List<string>();
        foreach (var threads in Threads)
            found.AddRange(ContinuationAt(data, played, addSystems, ticks, threads));
        return found;
    }

    private static List<string> ContinuationAt(
        GameData data,
        Func<int, Sim> played,
        Action<Sim> addSystems,
        int ticks,
        int threads
    )
    {
        var found = new List<string>();
        var folder = Directory.CreateTempSubdirectory("loum-continuation-");
        var loads = new List<(string When, Sim Sim, EveryColumn Columns)>();
        try
        {
            using var original = played(threads);
            var saved = Path.Combine(folder.FullName, "saved.sav");
            var reversed = Path.Combine(folder.FullName, "reversed.sav");
            Save(original, saved);
            SimLoad? refused = null; // the load as saved's refusal, which the reversed file, written from a load, shares
            foreach (var (how, path) in (ReadOnlySpan<(string, string)>)[("as saved", saved), ("reversed", reversed)])
            {
                var when = string.Create(CultureInfo.InvariantCulture, $"at {threads} thread(s), loaded {how}");
                if (refused is null && path == reversed)
                    SaveReversal.Write(saved, reversed, data, addSystems);
                var load = refused ?? LoadBeside(original, path, data, addSystems);
                if (load.Sim is not { } loaded)
                {
                    found.Add(Refused(when, load));
                    refused = load;
                    continue;
                }
                try
                {
                    loads.Add((when, loaded, new EveryColumn(loaded)));
                }
                catch
                {
                    loaded.Dispose(); // not yet in `loads`, which the finally below disposes
                    throw;
                }
                if (Again(loaded, saved, folder.FullName) is { } apart)
                    found.Add($"{when}: {apart}");
            }
            var expected = new EveryColumn(original);
            for (var tick = 0; loads.Count > 0; tick++)
            {
                var checksum = original.Checksum();
                var columns = expected.Read();
                for (var i = loads.Count - 1; i >= 0; i--)
                {
                    var (when, loaded, read) = loads[i];
                    var differences = new List<string>();
                    if (loaded.Checksum() != checksum)
                        differences.Add("the checksum");
                    differences.AddRange(EveryColumn.Differences(read.Read(), columns));
                    if (differences.Count == 0)
                        continue;
                    var at =
                        tick == 0
                            ? "right after the load"
                            : string.Create(CultureInfo.InvariantCulture, $"{tick} tick(s) after the load");
                    found.Add($"{when}, apart {at}, at tick {original.Tick}:\n  {string.Join("\n  ", differences)}");
                    loaded.Dispose();
                    loads.RemoveAt(i);
                }
                if (tick == ticks)
                    break;
                original.Step();
                foreach (var (_, loaded, _) in loads)
                    loaded.Step();
            }
            // At more than one thread, a split must have happened: else the sim is too small for its rows a worker.
            if (threads > 1 && SimColumns.SplitPasses(original) == 0)
            {
                found.Add(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"at {threads} thread(s): no pass split; make the sim with fewer rows a worker (SimColumns.NewSplit)"
                    )
                );
            }
            // And each load that kept up, its rebuild and its ticks (one that went apart is said already).
            foreach (var (when, loaded, _) in loads)
            {
                if (threads > 1 && SimColumns.SplitPasses(loaded) == 0)
                    found.Add($"{when}: no pass split");
            }
            return found;
        }
        finally
        {
            foreach (var (_, loaded, _) in loads)
                loaded.Dispose();
            folder.Delete(recursive: true);
        }
    }

    // On the sim's thread, which an await would leave.
    private static void Save(Sim sim, string path)
    {
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
    }

    // A load split as `beside` is: at its threads, its rows a worker and its path workers.
    private static SimLoad LoadBeside(Sim beside, string path, GameData data, Action<Sim> addSystems) =>
        Sim.Load(
            path,
            data,
            SaveCheck.Strict,
            addSystems,
            beside.Workers.Count,
            beside.Workers.RowsPerWorker,
            beside.PathWorkers
        );

    private static string Refused(string when, SimLoad load) =>
        $"{when}: refused, {load.Refusal}{(load.Subject is null ? "" : $" ({load.Subject})")}";

    /// <summary>The loaded sim saved again: null when its file is the one it was loaded from, else where the two part.</summary>
    internal static string? Again(Sim loaded, string saved, string folder)
    {
        var path = Path.Combine(folder, "again.sav");
        Save(loaded, path);
        var (first, second) = (File.ReadAllBytes(saved), File.ReadAllBytes(path));
        var at = first.AsSpan().CommonPrefixLength(second);
        return at == first.Length && at == second.Length
            ? null
            : string.Create(
                CultureInfo.InvariantCulture,
                $"saved again, its file parts from the one it was loaded from at byte {at} ({second.Length} bytes, was {first.Length})"
            );
    }
}
