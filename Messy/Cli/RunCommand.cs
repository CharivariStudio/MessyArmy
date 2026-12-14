using System.Diagnostics;
using System.Globalization;
using System.Text;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Presentation;
using Loum.Values;
using Messy.Game;
using Messy.Game.Commands;

namespace Messy.Cli;

// One stat of every unit that has it: the stat's key is the fixed target (decision 46). Units only,
// by their SimId: a type's companion holds its own stats' columns too (decision 334).
[Read<Bounded>("stat")]
[Read<SimId>]
internal readonly partial struct StatQuery;

// Every unit's zone in one gauge: the gauge's entity is the fixed target (decisions 159 and 286).
// Units only, as above: a type's own stat has its zone on its companion.
[Read<GaugeZone>("gauge")]
[Read<SimId>]
internal readonly partial struct ZoneQuery;

// Every template's watched average in one gauge, on its companion (decisions 197 and 243).
[Read<TemplateAverage>("gauge")]
internal readonly partial struct AverageQuery;

// Every unit the sim gave a SimId: each spawned one.
[Read<SimId>]
internal readonly partial struct UnitsQuery;

// Every mobile unit: where it is, where it walks (decision 416) and how it moves.
[Read<SimId>, Read<Position>, Read<Walk>, Read<Mobile>]
internal readonly partial struct WalkersQuery;

/// <summary>
/// <c>run</c> (decision 157): the real data's start, headless, for a number of ticks, with a table
/// of each stat's average every few ticks, read by a census watching the sim, added with <c>sim.Watch</c> (decision 406): no save holds it.
/// With <c>--load</c> (decision 383), a save's sim instead, its tick, seed and units the save's, run on for the ticks asked,
/// tolerantly across a data edit, its report printed, and with <c>--dev</c> as a hot reload loads (decision 396).
/// With <c>--checksums</c> (decision 384), <see cref="Sim.Checksum()"/> every 100 ticks to a file, for builds to compare.
/// With <c>--watch</c> (decision 422), dev builds only, the sim reloaded from the data folder whenever a file in it changes.
/// With <c>--search</c> (decision 433), which search answers the walk's routes: the Mosaic unless said, or JPSW.
/// With <c>--map</c> (decisions 487 to 490), dev builds only, a map read from a file in the Mosaic library's test format
/// in place of the seed's generator, read-only.
/// With <c>--edit</c> (decision 432), a rectangle of the map's tiles turned to a terrain by a <see cref="SetTerrain"/>
/// sent before tick <c>--at</c>, with each walker whose way it cuts said as it asks on, and each that stops for want
/// of a route; in a dev build <c>--dev</c> or <c>--watch</c> also has each edit checked against a fresh build of the
/// map's routes, a difference printed as a warning (decision 430).
/// With <c>--place</c> (#280, decision 498), a building placed on a tile by a <see cref="PlaceBuilding"/> sent
/// before tick <c>--at</c>, said placed or rejected with its reason, then each walker rerouted and each unit moved off,
/// as an edit's.
/// With <c>--build</c> (#282), units set to build the site standing on a tile by an <see cref="AssignBuilder"/> each,
/// sent before tick <c>--at</c> (the one after <c>--place</c>'s unless said), each rejected order said by its reason, how
/// far the site is built with each row, and the tick it's built (<see cref="Builds"/>).
/// With <c>--input-delay</c> (decision 517, #384), every command sent through a relay that runs it that many ticks after
/// the next.
/// </summary>
internal static class RunCommand
{
    /// <summary>The command and its options, as the usage line shows them.</summary>
    internal const string Command =
        "run <data folder> [--factions <key>,<key>] [--ticks <count>] [--every <count>] [--seed <number>] [--events] [--unit <id>] [--template <section.key>] [--threads <count>] [--path-workers <count>] [--search mosaic|jpsw] [--input-delay <ticks>] [--save-at <tick> <file>] [--load <file>] [--checksums <file>] [--move <unit> <x,y> [--at <tick>]] [--edit <x,y,width,height> <terrain> [--at <tick>]] [--place <building> <x,y> [--at <tick>]] [--build <x,y> <unit>,<unit> [--at <tick>]] [--explorer [<port>] [--stats-clock wall|sim]]"
        + DevOptions;

    // Decisions 396 and 422: a dev build's options, which a release build doesn't take.
    private const string DevOptions =
#if LOUM_NAMES
        " [--dev] [--watch] [--map <file>] [--orders <count> [--orders-out <file>]]";
#else
        "";
#endif

    internal const string Usage = "usage: " + Command;

    // The templates whose averages the table shows: the picked factions and their families, and the
    // one `--template` names; the others are taken by the sim all the same.
    private static HashSet<string> Shown(GameData data, HashSet<Id<FactionEntry>> picks, string? template)
    {
        var shown = new HashSet<string>(StringComparer.Ordinal); // looked up only
        foreach (var faction in data.Ids<FactionEntry>().AsValueEnumerable().Where(picks.Contains).ToArray()) // D2: the data's order
        {
            shown.Add($"factions.{data.Key(faction)}");
            shown.Add($"families.{data.Key(data.Entry(faction).Is)}");
        }
        if (template is not null)
            shown.Add(template);
        return shown;
    }

    /// <summary>
    /// Runs <c>run</c> with <paramref name="args"/>, the words after it, writing to
    /// <paramref name="output"/>. With <c>--explorer</c> (decision 357), the sim serves the Flecs
    /// Explorer, ticks at the data's speed, and keeps serving after its last tick until
    /// <paramref name="stop"/> (Ctrl+C).
    /// </summary>
    /// <returns>The exit code: 0 when the sim ran.</returns>
    public static int Run(
        IReadOnlyList<string> args,
        string assets,
        TextWriter output,
        CancellationToken stop = default
    ) => Run(args, assets, output, null, stop);

    /// <summary>
    /// <c>run</c> as above, a test's <paramref name="capture"/> taking a save in place of <see cref="Sim.Capture()"/>:
    /// nothing a command line can reach makes that fail.
    /// </summary>
    internal static int Run(
        IReadOnlyList<string> args,
        string assets,
        TextWriter output,
        Func<SaveData>? capture,
        CancellationToken stop
    )
    {
        if (Options.Parse(args) is not { } options)
        {
            output.WriteLine(Usage);
            return 1;
        }
        // Decision 383: a save's seed and units are its own.
        if (options.Load is not null && (options.Seed is not null || options.Factions is not null))
        {
            output.WriteLine("With --load, the seed and the factions are the save's: leave out --seed and --factions.");
            return 1;
        }
        if (MapRefusal(options) is { } refusal)
        {
            output.WriteLine(refusal);
            return 1;
        }
        if (DataCommands.Load(options.Folder, LoumGame.Definition, assets, output) is not { } data)
            return 1;
        if (Started(data, options, output) is not { } started)
            return 1;
        var (made, madeMap, picks, units, seed, report) = started;

        var shown = picks is null ? null : Shown(data, picks, options.Template);
        var first = made.Tick; // 0, or the save's
        var last = first + options.Ticks;
        StreamWriter? ordersOut = null;
        if (options.OrdersOut is { } ordersFile)
        {
            try
            {
                // Unbuffered, as the checksums' file: a write that fails says so then, never at Dispose.
                var stream = new FileStream(
                    ordersFile,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.Read,
                    bufferSize: 0
                );
                ordersOut = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                made.Dispose();
                output.WriteLine($"Couldn't write {ordersFile}: {error.Message}");
                return 1;
            }
        }
        using var ordersWriter = ordersOut;
        using var run = new Running(made, madeMap, data, units, shown, options, last, output, seed, ordersOut);
        var sim = run.Sim;
        var census = run.Census;
        var walkers = run.Walkers;
        var builds = run.Builds;
        // Decision 374: the unit `--move` sends, found as the census finds `--unit`'s; its tick one the run reaches.
        if (options.Move is { } move && walkers!.Moved is null) // !: Watch ran the factory
        {
            output.WriteLine(
                picks is null
                    ? $"There's no mobile unit {move.Unit} in {options.Load}."
                    : $"There's no mobile unit {move.Unit}: the start spawns units 1 to {units}."
            );
            return 1;
        }
        var delay = options.InputDelay; // #384: a command sent for `--at` runs that many ticks after it
        var moveAt = options.Move?.At ?? first + 1;
        if (options.Move is not null && (moveAt <= first || moveAt + delay > last))
        {
            output.WriteLine(
                $"--at {moveAt} isn't a tick this run reaches: {first + 1} to {last - delay}{Delayed(delay)}."
            );
            return 1;
        }
        // Decision 432: the terrain `--edit` names, one of the data's; its tick one the run reaches, as an order's.
        var editAt = options.Edit?.At ?? first + 1;
        if (options.Edit is { } asked)
        {
            if (!data.TryFind<TerrainEntry>(asked.Terrain, out _))
            {
                var known = data.Ids<TerrainEntry>().AsValueEnumerable().Select(data.Key).JoinToString(", ");
                output.WriteLine($"`{asked.Terrain}` isn't a terrain of the data: {known}.");
                return 1;
            }
            if (editAt <= first || editAt + delay > last)
            {
                output.WriteLine(
                    $"--at {editAt} isn't a tick this run reaches: {first + 1} to {last - delay}{Delayed(delay)}."
                );
                return 1;
            }
        }
        // #280: the building `--place` names, one of the data's; its tick one the run reaches, as an edit's.
        var placeAt = options.Place?.At ?? first + 1;
        if (options.Place is { } placing)
        {
            // Any building of the data's: one that isn't constructible is the sim's to reject, NoSuchBuilding, as the
            // console's place_building is.
            if (!data.TryFind<BuildingEntry>(placing.Building, out _))
            {
                var known = data.Ids<BuildingEntry>().AsValueEnumerable().Select(data.Key).JoinToString(", ");
                output.WriteLine($"`{placing.Building}` isn't a building of the data: {known}.");
                return 1;
            }
            if (placeAt <= first || placeAt + delay > last)
            {
                output.WriteLine(
                    $"--at {placeAt} isn't a tick this run reaches: {first + 1} to {last - delay}{Delayed(delay)}."
                );
                return 1;
            }
        }
        // #282: the builders `--build` sends, mobile units of the start or the save; its tick one the run reaches, after
        // `--place`'s, whose site stands from the tick after it.
        var buildAt = options.Build?.At ?? (options.Place is not null ? placeAt + 1 + delay : first + 1);
        if (options.Build is not null)
        {
            if (run.Builds!.Missing() is { } missing) // !: Watch ran the factory
            {
                output.WriteLine(
                    picks is null
                        ? $"There's no mobile unit {missing} in {options.Load}."
                        : $"There's no mobile unit {missing}: the start spawns units 1 to {units}."
                );
                return 1;
            }
            if ((buildAt <= first || buildAt + delay > last) && options.Build.At is null && options.Place is not null)
            {
                // A tick the command line didn't write: said as the one after --place's.
                output.WriteLine(
                    $"--build comes the tick after --place's, {buildAt}, which this run doesn't reach ({first + 1} to {last - delay}{Delayed(delay)}): give --place an earlier --at, or more --ticks."
                );
                return 1;
            }
            if (buildAt <= first || buildAt + delay > last)
            {
                output.WriteLine(
                    $"--at {buildAt} isn't a tick this run reaches: {first + 1} to {last - delay}{Delayed(delay)}."
                );
                return 1;
            }
            if (options.Place is not null && buildAt <= placeAt + delay)
            {
                output.WriteLine(
                    $"--at {buildAt} is before the building stands: --build comes after --place's tick, {placeAt + delay}{Delayed(delay)}."
                );
                return 1;
            }
        }
        // Refused by what the census looks for, so the two can't disagree.
        if (options.Unit is { } unit && census!.Unit is null) // !: Watch ran the factory
        {
            output.WriteLine(
                picks is null
                    ? $"There's no unit {unit} in {options.Load}."
                    : $"There's no unit {unit}: the start spawns units 1 to {units}."
            );
            return 1;
        }
        if (picks is null)
        {
            output.WriteLine(
                $"Loaded {options.Load} at tick {first}: seed {seed}, {data.TicksPerSecond} ticks a second"
            );
            WriteReport(report!, output); // !: a load's
        }
        else
        {
            if (options.Map is { } mapFile)
                output.WriteLine(MapLine(mapFile, madeMap));
            // The data's order, the spawn order too, whatever order the command line gave.
            var picked = data.Ids<FactionEntry>()
                .AsValueEnumerable()
                .Where(picks.Contains)
                .Select(data.Key)
                .JoinToString(", ");
            output.WriteLine(
                $"{data.Ids<FactionEntry>().Length} faction(s) in the data, picked: {picked}; seed {seed}, {data.TicksPerSecond} ticks a second"
            );
        }
#if LOUM_PROFILE
        // Decision 369: Tracy collects only while its viewer is connected, so it opens first.
        output.WriteLine(
            "Profiling with Tracy on 127.0.0.1: open its viewer first, dotnet run --file Loum/Tools/Tracy/Tracy.cs."
        );
#endif
        // Decision 243: the template `--template` names, refused now as the unit is.
        var template = options.Template?.Split('.', 2);
        if (template is not null && sim.TemplateTraitsOf(template[0], template[1]) is null)
        {
            output.WriteLine(
                $"`{options.Template}` isn't a unit type, faction or family: write `section.key`, as `factions.skeleton`."
            );
            return 1;
        }
        using var checksums = options.Checksums is { } file ? OpenChecksums(file, output) : null;
        if (options.Checksums is not null && checksums is null)
            return 1;
        if (options.Explorer is { } port && !Serve(sim, port, options.StatsClock ?? ExplorerClock.Wall, output))
            return 1;
        using var watch = Watching(options, output);
        if (options.Watch && watch is null)
            return 1;
        var clock = Stopwatch.StartNew();
        census!.WriteHeader(); // !: Watch ran the factory
        census.WriteRow(first); // the start, or the save's tick; each tick's row after it, as the census watches it end
        IReadOnlyList<TraitLine>? traits = null,
            templateTraits = null;
        SaveData? taken = null;
        Task? saving = null;
        var savedTick = 0L;
        var checksumsFailed = false; // said; the run stops, and a save begun is still written
        var lastStep = options.Ticks; // the ticks asked for, or fewer once `--orders` are all done (decision 491)
        for (var step = 0L; step <= options.Ticks; step++)
        {
            if (step == options.SaveAt)
            {
                // Between two ticks; written beside the run (decision 383). !: SaveAt comes with SaveTo.
                if (!TryBeginSave(capture ?? sim.Capture, options.SaveTo!, output, out taken, out saving))
                    return 1;
                savedTick = sim.Tick;
            }
            // Decisions 178 and 243: the unit's and template's traits after the ticks asked for, as the last row,
            // written by the last tick's watching, shows the sim; written after the table.
            if (step == lastStep && census.Unit is { } entity)
                traits = sim.TraitsOf(entity);
            if (step == lastStep && template is not null)
                templateTraits = sim.TemplateTraitsOf(template[0], template[1]);
            if (step == lastStep || stop.IsCancellationRequested)
                break; // the last tick asked for, or Ctrl+C: stopped after the tick that ran
            // Paced at the data's speed with the Explorer, and with --watch, so there's time to edit (decision 422).
            var waited = (options.Explorer is null && !options.Watch) || Wait(run, clock, step, watch, assets, stop);
            (sim, census, walkers, builds) = (run.Sim, run.Census, run.Walkers, run.Builds); // a reload's, or the same: the wait may have reloaded, stopped or not
            if (!waited)
                break;
            // Decision 374: sent between two ticks, as a presenter's click is, for the tick `--at` names, run that many ticks
            // later with `--input-delay` (#384).
            if (options.Move is { } order && sim.Tick == moveAt - 1 && walkers!.Moved is { } mover) // !: with --move
            {
                var moving = run.Relay.Send(Player, new MoveUnit(mover, order.To)); // found above, or the run stopped; a reload may lose it
                walkers.Ordering(mover, moving.Tick);
            }
            // Decision 432: the edit, sent the same way; a terrain a reload took from the data is said by its refusal.
            if (options.Edit is { } edit && sim.Tick == editAt - 1)
                walkers!.Editing(run.Relay.Send(Player, edit.Command(run.Data)), edit, sim.Tick); // !: with --edit
            // #280: the building, sent the same way, after the edit: a building the data lost on a reload is rejected.
            if (options.Place is { } place && sim.Tick == placeAt - 1)
                walkers!.Placing(run.Relay.Send(Player, place.Command(run.Data)), place, sim.Tick); // !: with --place
            // #282: the builders, sent the same way to the site standing on the tile; their rejections said by the builds'
            // watcher, by their refusal, not the walkers' as a move's.
            if (options.Build is not null && sim.Tick == buildAt - 1)
            {
                foreach (var sequence in builds!.Send(sim, run.Relay, Player)) // !: with --build
                    walkers?.Skip(sequence);
            }
            // Decision 491: each unit free of an order takes its next, sent as `--move`'s is.
            if (run.Orders is { } orders)
            {
                foreach (var due in orders.Due())
                {
                    var stamp = run.Relay.Send(Player, new MoveUnit(due.Unit, due.Goal));
                    orders.Sent(due, stamp, stamp.Tick);
                }
            }
            run.Relay.Deliver(); // #384: the commands kept for this tick, handed over first
            sim.Step();
            WriteMismatches(run, wait: false);
            // Decision 491: every order done, the run ends as if this tick were its last asked for, its row written as
            // the census writes the last one; but not before a save still to take.
            if (
                run.Orders is { Done: true }
                && lastStep == options.Ticks
                && (options.SaveAt is null || saving is not null)
            )
            {
                if (sim.Tick % options.Every != 0)
                    census.WriteRow(sim.Tick);
                output.WriteLine($"Every order done at tick {sim.Tick}: the run stops.");
                lastStep = step + 1;
            }
            if (checksums is not null && sim.Tick % ChecksumEvery == 0)
            {
                checksumsFailed = !WriteChecksum(sim, checksums, options.Checksums!, output); // !: with its file
                if (checksumsFailed)
                    break;
            }
        }
        WriteMismatches(run, wait: true); // decision 430: a check takes a whole build, and the run waited for none
        var ordersFailed = false; // said; the run's exit is 1 once its save and checksums are done with
        if (run.Orders is { } walked)
        {
            walked.Summary(sim.Tick);
            if (walked.CsvFailure is { } failure)
            {
                output.WriteLine($"Couldn't write the orders to {options.OrdersOut}: {failure}");
                ordersFailed = true;
            }
        }
        // The last lines written now, so a disk that fails says so: Dispose would throw instead.
        if (checksums is not null && !checksumsFailed)
            checksumsFailed = !Written(checksums.Flush, options.Checksums!, output); // !: with its file
        if (options.SaveAt is { } saveAt && saving is null) // Ctrl+C or a failed checksum: the run never reached it
        {
            output.WriteLine($"Stopped before tick {first + saveAt}: nothing saved to {options.SaveTo}.");
            return 1;
        }
        if (saving is not null)
        {
            using (taken)
            {
                try
                {
                    saving.GetAwaiter().GetResult();
                }
                catch (Exception error) when (IsSaveFailure(error))
                {
                    output.WriteLine($"Couldn't save to {options.SaveTo}: {error.Message}");
                    return 1;
                }
            }
            output.WriteLine($"Saved tick {savedTick} to {options.SaveTo}.");
        }
        if (checksumsFailed || ordersFailed)
            return 1;
        // Decision 384: several threads asked, rows a worker given so a small world splits, ticks run, and no pass split.
        if (options is { Threads: > 1, RowsPerWorker: { } rows } && sim.Tick > first && run.SplitPasses == 0)
        {
            output.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"No pass split over the {options.Threads} threads at {rows} rows a worker: the run was one thread's. Give fewer rows a worker."
                )
            );
            return 1;
        }
        if (traits is not null)
        {
            output.WriteLine($"unit {options.Unit}, after tick {sim.Tick}:");
            DataCommands.WriteTraits(traits, output);
        }
        if (templateTraits is not null)
        {
            output.WriteLine($"{options.Template}, after tick {sim.Tick}:");
            DataCommands.WriteTraits(templateTraits, output);
        }
        if (options.Explorer is not null && !stop.IsCancellationRequested)
        {
            output.WriteLine("Still serving the Explorer, its last tick as it stands: Ctrl+C to stop.");
            while (!stop.IsCancellationRequested)
            {
                if (watch is not null && watch.TryTake())
                    Reload(run, assets); // decision 422: served as it stands, an edit still reaches it
                Answer(run.Sim, stop);
            }
        }
        return 0;
    }

    /// <summary>
    /// What a reload replaces (decision 422): the sim, the data it runs on, and the watchers the run reads it through,
    /// which are the sim's own, made again on the new one. Disposing it disposes the sim.
    /// </summary>
    private sealed class Running : IDisposable
    {
        private readonly long _units; // the start's, or -1 for a save's, which the census counts
        private readonly IReadOnlySet<string>? _shown;
        private readonly Options _options;
        private readonly long _last;
        private readonly TextWriter _output;
        private long _splitBefore; // the passes the sims a reload replaced split
        private readonly ulong _seed; // the run's, which `--orders` draws from
        private readonly TextWriter? _ordersOut;

        public Running(
            Sim sim,
            MessyMap map,
            GameData data,
            long units,
            IReadOnlySet<string>? shown,
            Options options,
            long last,
            TextWriter output,
            ulong seed,
            TextWriter? ordersOut
        )
        {
            _seed = seed;
            _ordersOut = ordersOut;
            _units = units;
            _shown = shown;
            _options = options;
            _last = last;
            _output = output;
            (Sim, Map, Data, Relay) = (sim, map, data, new CommandRelay(sim, options.InputDelay));
            (Census, Walkers, Builds) = Watched(sim, map, data);
        }

        public Sim Sim { get; private set; }

        /// <summary>
        /// What the run sends its commands through, to the sim it holds, with <c>--input-delay</c> (decision 517, #384): a
        /// reload's starts empty, the commands kept in the one it replaces lost, as a save drops them.
        /// </summary>
        public CommandRelay Relay { get; private set; }

        /// <summary>The map the sim walks on: a reload's is made again from the seed, without what was edited in play, until a save holds the grid (decision 438).</summary>
        public MessyMap Map { get; private set; }

#if LOUM_NAMES
        /// <summary>The Dev check's findings, kept between two looks (decision 430): emptied as they're printed.</summary>
        public List<MapEditMismatch> Mismatches { get; } = [];
#endif

        public GameData Data { get; private set; }

        public Census Census { get; private set; }

        public Walkers? Walkers { get; private set; }

        /// <summary>The builders `--build` sends and the site they build (#282); none without it.</summary>
        public Builds? Builds { get; private set; }

        /// <summary>The orders `--orders` sends (decision 491); none without it.</summary>
        public Orders? Orders { get; private set; }

        public Options Options => _options;

        public TextWriter Output => _output;

        /// <summary>How many passes split over the workers, the sims a reload replaced counted too (decision 384).</summary>
        public long SplitPasses => _splitBefore + Sim.SplitPasses;

        /// <summary>Takes <paramref name="sim"/> on <paramref name="data"/> in place of the one it held, which it disposes, its watchers made anew.</summary>
        public void Replace(Sim sim, MessyMap map, GameData data)
        {
            var old = Sim;
            _splitBefore += old.SplitPasses;
            (Sim, Map, Data, Relay) = (sim, map, data, new CommandRelay(sim, _options.InputDelay)); // held first: a dispose that throws can't leak it
            (Census, Walkers, Builds) = Watched(sim, map, data);
            old.Dispose();
        }

        // Decision 406: the census, the walkers' watcher with --move, --edit or --place, and the builds' with --build
        // (#282), watching the sim. And decision 430: with --dev or --watch, each edit of the sim's map checked against a
        // fresh build.
        private (Census, Walkers?, Builds?) Watched(Sim sim, MessyMap map, GameData data)
        {
#if LOUM_NAMES
            if (_options.Dev || _options.Watch)
                sim.CheckMapEdits();
#endif
            Census? census = null;
            sim.Watch(setup => census = new Census(setup, data, Stats(data), _units, _shown, _options, _last, _output));
            Walkers? walkers = null;
            if (_options.Move is not null || _options.Edit is not null || _options.Place is not null)
                sim.Watch(setup => walkers = new Walkers(setup, _options, _last, _output, map));
            Builds? builds = null;
            var before = Builds; // a reload's: the site its orders went to, kept as the sim keeps its ids
            if (_options.Build is { } build)
                sim.Watch(setup => builds = new Builds(setup, build, _options.Every, _last, _output, before));
            if (_options.Orders is { } count)
            {
                sim.Watch(setup => Orders = new Orders(setup, map, count, _seed, _last, _output, _ordersOut));
                _output.WriteLine($"Orders: {Orders!.Planned} drawn of {count}, from seed {_seed}."); // !: Watch ran the factory
            }
            return (census!, walkers, builds); // !: Watch ran the factory
        }

        public void Dispose() => Sim.Dispose();
    }

    // #384: what a refused `--at` says of the input delay, which moves the tick its command runs on; nothing without one.
    private static string Delayed(int delay) =>
        delay == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $", with --input-delay {delay}");

    // What a refused load is about, as it names it: a system and its reason, a key and its table (decision 449).
    private static string Subject(SimLoad load) =>
        load.Subject is null ? ""
        : load.Field is null ? $" ({load.Subject})"
        : $" ({load.Subject}: {load.Field})";

    /// <summary>
    /// Writes a load's report (s5a), one line a note, each as the load typed it: nothing on the same build and data,
    /// but a <c>Dev</c> load's warning that the map's route tables aren't the save's, as under another search
    /// (decision 428). A template gone is the warning decision 396 asks for, naming it and how many units a
    /// <c>Dev</c> load dropped.
    /// </summary>
    internal static void WriteReport(IReadOnlyList<LoadNote> report, TextWriter output)
    {
        foreach (var note in report)
        {
            if (note.Item == LoadItem.Template)
            {
                output.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"  warning: {note.Key} is gone from the data: its {note.Count} unit(s) removed"
                    )
                );
                continue;
            }
            if (note.Item == LoadItem.MapTables)
            {
                // Decision 428: what a load of the same build and data refuses, a dev load says and carries on; across
                // a data edit it's only said (decision 449).
                output.WriteLine(
                    note.Change == LoadChange.New
                        ? $"  note: the map's route tables aren't the save's, loaded across another build or other data ({note.Key})"
                        : $"  warning: the map's route tables aren't the save's ({note.Key})"
                );
                continue;
            }
            if (note.Item == LoadItem.TableRows)
            {
                // Decision 449: a dev load's, what a tolerant one refuses.
                var what = note.Of switch
                {
                    MessyMapSave.GridRow => "tile(s) given the first terrain by key",
                    MessyMapSave.PlacedRow => "map object(s) removed",
                    MessyMapSave.BuildingRow => "building(s) removed from the map",
                    _ => $"row(s) of {note.Of} without it",
                };
                output.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"  warning: {note.Key} is gone from the data: {note.Count} {what}"
                    )
                );
                continue;
            }
            if (note.Item == LoadItem.Command)
            {
                // Decision 414's amendment: a load across an update drops what waited of a command it no longer has.
                output.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"  warning: no system of this build handles {note.Key}: {note.Count} waiting command(s) dropped"
                    )
                );
                continue;
            }
            if (note.Item == LoadItem.CommandRows)
            {
                // Decision 414 (#304): a dev load's, what a tolerant one refuses, as a table's rows.
                output.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"  warning: {note.Key} is gone from the data: {note.Count} {note.Of} command(s) of the log name none"
                    )
                );
                continue;
            }
            var of = note.Of is null ? "" : $" of {note.Of}";
            var count = note.Count == 0 ? "" : string.Create(CultureInfo.InvariantCulture, $": {note.Count}");
            output.WriteLine($"  {Word(note.Change)} {Word(note.Item)} {note.Key}{of}{count}");
        }
    }

    // A report's words, as the load's enums name them, in lower case: `dropped`, `event kind`.
    private static string Word<T>(T value)
        where T : struct, Enum
    {
        var name = value.ToString();
        var words = new StringBuilder(name.Length + 2);
        foreach (var c in name)
        {
            if (char.IsUpper(c) && words.Length > 0)
                words.Append(' ');
            words.Append(char.ToLowerInvariant(c));
        }
        return words.ToString();
    }

    // Decision 422: a watch on the data folder with --watch, said; null, said, when the folder can't be watched, and
    // in a release build, which has no reload.
    private static DataWatch? Watching(Options options, TextWriter output)
    {
        if (!options.Watch)
            return null; // and always in a release build, where Parse refuses --watch
        try
        {
            var watch = new DataWatch(options.Folder);
            output.WriteLine(
                $"Watching {options.Folder}: a file changed reloads the sim from the data, between two ticks."
            );
            return watch;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            output.WriteLine($"Can't watch {options.Folder}: {error.Message}");
            return null;
        }
    }

    // Decision 422: the data read again and the sim reloaded from it, between two ticks, the report printed; a data
    // error or a refusal keeps the old sim running, said. With --explorer, the new sim serves on the same port.
    private static void Reload(Running run, string assets)
    {
#if LOUM_NAMES
        var output = run.Output;
        var options = run.Options;
        output.WriteLine($"{options.Folder} changed: reloading at tick {run.Sim.Tick}.");
        if (DataCommands.Load(options.Folder, LoumGame.Definition, assets, output) is not { } data)
        {
            output.WriteLine("The sim runs on as it was.");
            return;
        }
        SimLoad load;
        MessyMap? map = null;
        try
        {
            load = run.Sim.Reload(data, sim => map = MessySystems.Add(sim, data, options.Search ?? Search.Mosaic));
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or OutOfMemoryException)
        {
            // Data with no map, or one too small, said as a new game says it; or the save too big for memory (a
            // MemoryStream holds 2 GB, decision 422's "to memory"), said the same way.
            output.WriteLine($"{error.Message}\nThe sim runs on as it was.");
            return;
        }
        if (load.Sim is not { } reloaded)
        {
            output.WriteLine($"Reload refused, {load.Refusal}{Subject(load)}: the sim runs on as it was.");
            return;
        }
        var serving = run.Sim.Serving;
        WriteMismatches(run, wait: true); // decision 430: the checks of the sim that goes, before it does
        run.Replace(reloaded, map!, data); // !: a reload that gave a sim ran the factory
        output.WriteLine($"Reloaded at tick {reloaded.Tick}: {load.Report.Count} note(s).");
        WriteReport(load.Report, output);
        if (serving && options.Explorer is { } port)
            _ = Serve(reloaded, port, options.StatsClock ?? ExplorerClock.Wall, output); // the same port, said; or why not
        run.Census.WriteHeader(); // the columns may have changed with the data
        run.Census.WriteRow(reloaded.Tick);
#else
        _ = (run, assets);
#endif
    }

    // Decision 430: what the Dev check found since the last look, each a warning naming where the tables an edit
    // left part from a fresh build's; at the run's end, once the checks still running have ended. Nothing in a
    // release build, which has no check, and nothing in a dev build while every edit is right.
    private static void WriteMismatches(Running run, bool wait)
    {
#if LOUM_NAMES
        if (!run.Options.Dev && !run.Options.Watch)
            return;
        run.Sim.TakeMapEditMismatches(run.Mismatches, wait);
        foreach (var mismatch in run.Mismatches)
            run.Output.WriteLine(MismatchLine(mismatch));
        run.Mismatches.Clear();
#else
        _ = (run, wait);
#endif
    }

#if LOUM_NAMES
    /// <summary>The warning a mismatch is printed as (decision 430): the tick of the edit, the kind and the storage tile's first tile.</summary>
    internal static string MismatchLine(MapEditMismatch mismatch) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"  warning: the map's route tables after the edit of tick {mismatch.Tick} aren't a fresh build's: kind {mismatch.Kind}, the storage tile at {mismatch.X},{mismatch.Y} (decision 430)"
        );
#endif

    /// <summary>How many ticks apart <c>--checksums</c> takes its checksums (decision 384): from tick 100.</summary>
    internal const long ChecksumEvery = 100;

    // The file `--checksums` names, created for its lines, each ending in "\n" on every OS; null, and why said, when it
    // can't be.
    private static StreamWriter? OpenChecksums(string path, TextWriter output)
    {
        try
        {
            // The writer's buffer alone, not the file's too: once its flush failed, nothing is left for Dispose to throw on.
            var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 0);
            return new StreamWriter(file, new UTF8Encoding(false)) { NewLine = "\n" };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            output.WriteLine($"Couldn't write the checksums to {path}: {error.Message}");
            return null;
        }
    }

    // One line of `--checksums`, `700 0123456789abcdef`: the tick, and the checksum as `save info` shows it; false, and
    // why said, when it can't be written.
    private static bool WriteChecksum(Sim sim, StreamWriter checksums, string path, TextWriter output)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"{sim.Tick} {sim.Checksum():x16}");
        return Written(() => checksums.WriteLine(line), path, output);
    }

    // `write` done; false, and why said, when the checksums' file refused it (a full disk, a drive gone).
    private static bool Written(Action write, string path, TextWriter output)
    {
        try
        {
            write();
            return true;
        }
        catch (IOException error)
        {
            output.WriteLine($"Couldn't write the checksums to {path}: {error.Message}");
            return false;
        }
    }

    // The seed a run takes when none is given.
    private const ulong DefaultSeed = 1;

    // The player `--move` sends as: the only one, headless.
    private const int Player = 0;

    // The sim the run goes on with, the factions picked, the units spawned and the seed: a new one from the start, the picks
    // checked as MessyStart checks them; or the save `--load` names (decision 383), its picks and units then its own, the
    // census finding them, its seed read from the file before it loads. Null, and why said, when there's none.
    private static (
        Sim Sim,
        MessyMap Map,
        HashSet<Id<FactionEntry>>? Picks,
        long Units,
        ulong Seed,
        IReadOnlyList<LoadNote>? Report
    )? Started(GameData data, Options options, TextWriter output)
    {
        if (options.Load is { } path)
        {
            // Decision 388: Messy's systems, as a new game adds them.
            var seed = SaveInfo.Read(path).Seed; // 0 for a file that can't be read, which the load then refuses
            SimLoad load;
            MessyMap? loadedMap = null;
            try
            {
                load = Sim.Load(
                    path,
                    data,
                    Check(options),
                    sim => loadedMap = MessySystems.Add(sim, data, options.Search ?? Search.Mosaic),
                    options.Threads ?? 0,
                    options.RowsPerWorker ?? Sim.DefaultRowsPerWorker,
                    options.PathWorkers ?? Sim.DefaultPathWorkers
                );
            }
            catch (InvalidOperationException error) // data with no map, or one too small: said, as a new game says it
            {
                output.WriteLine(error.Message);
                return null;
            }
            if (load.Sim is { } loaded)
                return (loaded, loadedMap!, null, -1, seed, load.Report); // !: a load that gave a sim ran the factory
            output.WriteLine($"Couldn't load {path}: refused, {load.Refusal}{Subject(load)}.");
            return null;
        }
        if (Picks(data, options.Factions, output) is not { } picks)
            return null;
        MessyMap? fromFile = null;
        if (options.Map is { } file)
        {
            try
            {
                fromFile = MessyMapFile.Read(data, file);
            }
            catch (MapFileException error) // decision 489: said at its line
            {
                output.WriteLine($"{file}: refused at {error.Message}");
                return null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                output.WriteLine($"Couldn't read {file}: {error.Message}");
                return null;
            }
        }
        var units = picks
            .AsValueEnumerable()
            .Sum(faction => data.Entry(faction).Recruits.Items.ToArray().AsValueEnumerable().Sum(static r => r.Value));
        // The picks are checked: it doesn't throw. Threads change the speed, never the result (decision 182).
        var given = options.Seed ?? DefaultSeed;
        var sim = new Sim(
            given,
            data,
            MessyStart.Of(data, picks),
            options.Threads ?? 0,
            options.RowsPerWorker ?? Sim.DefaultRowsPerWorker,
            options.PathWorkers ?? Sim.DefaultPathWorkers
        );
        try
        {
            var search = options.Search ?? Search.Mosaic;
            var map = fromFile is null
                ? MessySystems.Add(sim, data, search)
                : MessySystems.Add(sim, data, search, fromFile);
            return (sim, map, picks, units, given, null);
        }
        catch (InvalidOperationException error) // a map too small for the start, said
        {
            sim.Dispose();
            output.WriteLine(error.Message);
            return null;
        }
    }

    // Decision 490: a map read from a file is read-only, so a run on it takes no edit and no save, and reloads nothing; the
    // reason said, or null when the run doesn't read one or asks none of those.
    private static string? MapRefusal(Options options)
    {
        // Decision 491: the orders are the run's, drawn once, so nothing else sends one and nothing reloads.
        if (options.Orders is not null && options.Move is not null)
            return "With --orders, the orders are drawn for every unit: leave out --move.";
        if (options.Orders is not null && options.Watch)
            return "With --orders, the orders are drawn once for the sim the run starts: leave out --watch.";
        if (options.Orders is not null && options.Edit is not null)
            return "With --orders, every pair is walked on the map as it starts, which an edit would change: leave out --edit.";
        if (options.Orders is not null && options.Place is not null)
            return "With --orders, every pair is walked on the map as it starts, which a building would change: leave out --place.";
        if (options.Orders is not null && options.Build is not null)
            return "With --orders, every unit walks its drawn orders, which a build order would replace: leave out --build.";
        if (options.Map is null)
            return null;
        if (options.Edit is not null)
            return "With --map, the map is read from its file and takes no edit (decision 490): leave out --edit.";
        if (options.Place is not null)
            return "With --map, the map is read from its file and takes no building (decision 490): leave out --place.";
        if (options.Build is not null)
            return "With --map, the map is read from its file and holds no site (decision 490): leave out --build.";
        if (options.SaveAt is not null)
            return "With --map, no save is taken: it would name terrains and shapes a load can't find (decision 490). Leave out --save-at.";
        if (options.Load is not null)
            return "With --map, the map is the file's, where a save holds its own (decision 490): leave out --load.";
        if (options.Watch)
            return "With --map, the map is read once from its file, never reloaded from the data (decision 490): leave out --watch.";
        return null;
    }

    // What a run says of the map it read from a file (decision 487): its size, the terrains its tiles hold by key, in the
    // order the tiles first show them (the map numbers them in the data's order, #383, the data's unused ones among
    // them), its objects.
    private static string MapLine(string file, MessyMap map)
    {
        var placed = map.MapObjects().Length;
        var shown = new List<string>();
        var seen = new bool[map.Terrains.Count];
        foreach (var terrain in map.Tiles)
        {
            if (seen[terrain])
                continue;
            seen[terrain] = true;
            shown.Add(map.Terrains.Keys[terrain]);
        }
        return $"Map read from {file}: {map.Size} by {map.Size} tiles, terrains {string.Join(", ", shown)}; {placed} map object(s); read-only";
    }

    // How closely --load holds the save to the data: a player's load across an edit (decision 396's Tolerant, Strict on
    // the same build and data), or --dev's, which drops a removed template's units with a warning.
    private static SaveCheck Check(Options options) =>
#if LOUM_NAMES
        options.Dev ? SaveCheck.Dev : SaveCheck.Tolerant;
#else
        SaveCheck.Tolerant; // Parse refuses --dev in a release build
#endif

    /// <summary>Takes a save and starts writing it, Ctrl+C not stopping that: false, and why said, when it can't.</summary>
    internal static bool TryBeginSave(
        Func<SaveData> capture,
        string path,
        TextWriter output,
        out SaveData? taken,
        out Task? writing
    )
    {
        taken = null;
        writing = null;
        try
        {
            taken = capture();
            writing = taken.WriteAsync(path, CancellationToken.None);
            return true;
        }
        catch (Exception error) when (IsSaveFailure(error))
        {
            output.WriteLine($"Couldn't save to {path}: {error.Message}");
            taken?.Dispose();
            taken = null;
            return false;
        }
    }

    /// <summary>
    /// What taking or writing a save fails with, said rather than thrown: <see cref="Loum.Interop.LoumNativeException"/> is
    /// an <see cref="InvalidOperationException"/>, <see cref="InsufficientMemoryException"/> native memory running out,
    /// <see cref="OutOfMemoryException"/> managed memory, and <see cref="OverflowException"/> a column past what an array holds.
    /// </summary>
    internal static bool IsSaveFailure(Exception error) =>
        error
            is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or InsufficientMemoryException
                or OutOfMemoryException
                or OverflowException;

    // Decision 357: serving on `port`, said with where to look; false, said, when it can't.
    private static bool Serve(Sim sim, int port, ExplorerClock clock, TextWriter output)
    {
        try
        {
            sim.ServeExplorer(port, clock);
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException)
        {
            output.WriteLine($"No Explorer: {e.Message}");
            return false;
        }
        output.WriteLine(
            $"Serving the Flecs Explorer on 127.0.0.1:{port}, read-only, its statistics on {(clock == ExplorerClock.Sim ? "sim time" : "the wall clock")}: open https://www.flecs.dev/explorer and connect it to localhost:{port}."
        );
        return true;
    }

    // Ticks at the data's speed, so the world can be watched changing (decision 357): answers the
    // Explorer until `step`'s time comes, and reloads the sim when the data changed (decision 422); false once stopped.
    private static bool Wait(
        Running run,
        Stopwatch clock,
        long step,
        DataWatch? watch,
        string assets,
        CancellationToken stop
    )
    {
        var due = TimeSpan.FromSeconds((double)step / run.Data.TicksPerSecond);
        while (clock.Elapsed < due)
        {
            if (stop.IsCancellationRequested)
                return false;
            if (watch is not null && watch.TryTake())
                Reload(run, assets);
            Answer(run.Sim, stop);
        }
        return !stop.IsCancellationRequested;
    }

    // One round of answering, then a short wait: the Explorer's requests come a few times a second.
    private static void Answer(Sim sim, CancellationToken stop)
    {
        sim.AnswerExplorer();
        _ = stop.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(10));
    }

    /// <summary>What the command line asks for.</summary>
    internal sealed record Options(
        string Folder,
        IReadOnlyList<string>? Factions,
        long Ticks,
        long Every,
        ulong? Seed,
        bool Events,
        long? Unit = null,
        int? Threads = null,
        string? Template = null,
        int? Explorer = null,
        ExplorerClock? StatsClock = null,
        long? SaveAt = null,
        string? SaveTo = null,
        string? Load = null,
        string? Checksums = null,
        int? RowsPerWorker = null,
        int? PathWorkers = null,
        Search? Search = null,
        Order? Move = null,
        bool Dev = false,
        bool Watch = false,
        TerrainEdit? Edit = null,
        string? Map = null,
        int? Orders = null,
        string? OrdersOut = null,
        BuildingPlace? Place = null,
        BuildOrder? Build = null,
        int InputDelay = 0
    )
    {
        /// <summary>The options, or null when the command line isn't one <see cref="Usage"/> allows.</summary>
        public static Options? Parse(IReadOnlyList<string> args)
        {
            if (args.Count == 0 || IsOption(args[0]))
                return null;
            var options = new Options(args[0], null, Ticks: 1_200, Every: 200, Seed: null, Events: false);
            // Each `--at`, by which of `--move`, `--edit`, `--place` and `--build` it follows; one before any is the first's
            // to come.
            long? at = null,
                moveAt = null,
                editAt = null,
                placeAt = null,
                buildAt = null;
            var last = ""; // the last of `--move`, `--edit`, `--place` and `--build` read
            for (var i = 1; i < args.Count; i += 2)
            {
                // Decisions 374 and 432, #280: the tick the order, the edit or the building runs on; checked below.
                if (args[i] == "--at")
                {
                    if (i + 1 >= args.Count || Count(args[i + 1], 1) is not { } tick)
                        return null;
                    // Its own, or the one before both: taken already, it's a second tick for one of them.
                    var taken =
                        last == "--move" ? moveAt
                        : last == "--edit" ? editAt
                        : last == "--place" ? placeAt
                        : last == "--build" ? buildAt
                        : at;
                    if (taken is not null)
                        return null;
                    if (last == "--move")
                        moveAt = tick;
                    else if (last == "--edit")
                        editAt = tick;
                    else if (last == "--place")
                        placeAt = tick;
                    else if (last == "--build")
                        buildAt = tick;
                    else
                        at = tick;
                    continue;
                }
                if (args[i] == "--events")
                {
                    options = options with { Events = true };
                    i--; // a flag: no value follows
                    continue;
                }
#if LOUM_NAMES
                // Decisions 396 and 422: a dev build's flags, the Dev load and the reload on a data edit.
                if (args[i] == "--dev")
                {
                    options = options with { Dev = true };
                    i--;
                    continue;
                }
                if (args[i] == "--watch")
                {
                    options = options with { Watch = true };
                    i--;
                    continue;
                }
                // Decisions 487 to 490: a map read from a file, in place of the seed's generator.
                if (args[i] == "--map")
                {
                    if (i + 1 >= args.Count || IsOption(args[i + 1]) || args[i + 1].Length == 0)
                        return null;
                    options = options with { Map = args[i + 1] };
                    continue;
                }
                // Decision 491: many orders in one run, drawn up front, and where each one's row goes.
                if (args[i] == "--orders")
                {
                    if (i + 1 >= args.Count || Count(args[i + 1], 1) is not { } orders || orders > MaxOrders)
                        return null;
                    options = options with { Orders = (int)orders };
                    continue;
                }
                if (args[i] == "--orders-out")
                {
                    if (i + 1 >= args.Count || IsOption(args[i + 1]) || args[i + 1].Length == 0)
                        return null;
                    options = options with { OrdersOut = args[i + 1] };
                    continue;
                }
#endif
                // Decision 383: a save after that tick, the run going on.
                if (args[i] == "--save-at")
                {
                    if (
                        i + 2 >= args.Count
                        || Count(args[i + 1], 0) is not { } tick
                        || IsOption(args[i + 2])
                        || args[i + 2].Length == 0
                    )
                    {
                        return null;
                    }
                    options = options with { SaveAt = tick, SaveTo = args[i + 2] };
                    i++; // two values follow
                    continue;
                }
                // Decision 374: a unit sent to a point, in tiles, `--at` a tick or the first.
                if (args[i] == "--move")
                {
                    if (
                        i + 2 >= args.Count
                        || Count(args[i + 1], 1) is not { } unit
                        || Point(args[i + 2]) is not { } point
                    )
                    {
                        return null;
                    }
                    options = options with { Move = new Order(unit, point, null) };
                    (moveAt, at) = (moveAt ?? at, null);
                    last = args[i];
                    i++; // two values follow
                    continue;
                }
                // Decision 432: a rectangle of tiles turned to a terrain, `--at` a tick or the first.
                if (args[i] == "--edit")
                {
                    if (
                        i + 2 >= args.Count
                        || TerrainEdit.Rectangle(args[i + 1]) is not { } tiles
                        || IsOption(args[i + 2])
                        || args[i + 2].Length == 0
                    )
                    {
                        return null;
                    }
                    options = options with
                    {
                        Edit = new TerrainEdit(tiles.X, tiles.Y, tiles.Width, tiles.Height, args[i + 2], null),
                    };
                    (editAt, at) = (editAt ?? at, null);
                    last = args[i];
                    i++; // two values follow
                    continue;
                }
                // #280: a building placed on a tile, `--at` a tick or the first.
                if (args[i] == "--place")
                {
                    if (
                        i + 2 >= args.Count
                        || IsOption(args[i + 1])
                        || args[i + 1].Length == 0
                        || BuildingPlace.Tile(args[i + 2]) is not { } tile
                    )
                    {
                        return null;
                    }
                    options = options with { Place = new BuildingPlace(args[i + 1], tile.X, tile.Y, null) };
                    (placeAt, at) = (placeAt ?? at, null);
                    last = args[i];
                    i++; // two values follow
                    continue;
                }
                // #282: builders sent to the site on a tile, `--at` a tick, or the one after `--place`'s, or the first.
                if (args[i] == "--build")
                {
                    if (
                        i + 2 >= args.Count
                        || BuildingPlace.Tile(args[i + 1]) is not { } site
                        || BuildOrder.UnitsOf(args[i + 2]) is not { } builders
                    )
                    {
                        return null;
                    }
                    options = options with { Build = new BuildOrder(site.X, site.Y, builders, null) };
                    (buildAt, at) = (buildAt ?? at, null);
                    last = args[i];
                    i++; // two values follow
                    continue;
                }
                // Decision 357: the Explorer, on its port when one follows, else Flecs' own.
                if (args[i] == "--explorer")
                {
                    if (i + 1 < args.Count && !IsOption(args[i + 1]))
                    {
                        if (Count(args[i + 1], 1) is not { } port || port > ushort.MaxValue)
                            return null;
                        options = options with { Explorer = (int)port };
                        continue;
                    }
                    options = options with { Explorer = Sim.ExplorerPort };
                    i--; // no port: no value follows
                    continue;
                }

                if (i + 1 >= args.Count || IsOption(args[i + 1]))
                    return null; // an option without its value
                var value = args[i + 1];
                options = args[i] switch
                {
                    "--factions" => options with
                    {
                        Factions = value.Split(
                            ',',
                            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries
                        ),
                    },
                    // Below long.MaxValue: the loop steps one more time than the ticks asked for.
                    "--ticks" when Count(value, 0) is { } ticks and < long.MaxValue => options with { Ticks = ticks },
                    "--every" when Count(value, 1) is { } every => options with { Every = every },
                    "--seed"
                        when ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seed) =>
                        options with
                        {
                            Seed = seed,
                        },
                    // A SimId: units are numbered from 1 (decision 139).
                    "--unit"
                        when long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                            && id > 0 => options with
                    {
                        Unit = id,
                    },
                    // Decision 243: a template's traits at the end, `factions.skeleton`.
                    "--template" when value.IndexOf('.', StringComparison.Ordinal) > 0 => options with
                    {
                        Template = value,
                    },
                    // Decision 187: 1 is the sequential run; more than 64 helps no pass.
                    "--threads" when Count(value, 1) is { } threads and <= MaxThreads => options with
                    {
                        Threads = (int)threads,
                    },
                    // Decision 415: the path workers, 0 for searches on the sim's thread when their answers are due.
                    "--path-workers" when Count(value, 0) is { } workers && workers <= MaxPathWorkers => options with
                    {
                        PathWorkers = (int)workers,
                    },
                    // Decision 433: which search answers the walk's routes, the Mosaic unless said.
                    "--search" when value == "mosaic" => options with { Search = Loum.Core.Search.Mosaic },
                    "--search" when value == "jpsw" => options with { Search = Loum.Core.Search.Jpsw },
                    // Decision 517, #384: how many ticks after the next one each command sent runs, 0 for the next.
                    "--input-delay" when Count(value, 0) is { } delay and <= int.MaxValue => options with
                    {
                        InputDelay = (int)delay,
                    },
                    // Decision 383: a save's sim, run on.
                    "--load" when value.Length > 0 => options with { Load = value },
                    // Decision 384: the checksums every 100 ticks, to that file.
                    "--checksums" when value.Length > 0 => options with { Checksums = value },
                    // Decision 384: a small world's passes split, so a run at several threads isn't one thread's.
                    // Not in the usage line: CI's, not a player's.
                    "--rows-per-worker" when Count(value, 1) is { } rows and <= int.MaxValue => options with
                    {
                        RowsPerWorker = (int)rows,
                    },
                    // Decision 372: the clock of Flecs' statistics, with the Explorer.
                    "--stats-clock" when value == "wall" => options with { StatsClock = ExplorerClock.Wall },
                    "--stats-clock" when value == "sim" => options with { StatsClock = ExplorerClock.Sim },
                    _ => null,
                };
                if (options is null)
                    return null;
            }

            if (options.SaveAt > options.Ticks)
                return null; // a tick the run doesn't reach
            if (options.Dev && options.Load is null && options.Edit is null && options.Place is null)
                return null; // --dev says how a save is loaded and has an edit checked: nothing without one
            if (options.OrdersOut is not null && options.Orders is null)
                return null; // a file for no orders
            // A tick for no order, edit, building or build: one left over, or one kept for a word that never came.
            var stray =
                at is not null
                || (moveAt is not null && options.Move is null)
                || (editAt is not null && options.Edit is null)
                || (placeAt is not null && options.Place is null)
                || (buildAt is not null && options.Build is null);
            if (stray)
                return null;
            if (options.Move is not null)
                options = options with { Move = options.Move with { At = moveAt } };
            if (options.Edit is not null)
                options = options with { Edit = options.Edit with { At = editAt } };
            if (options.Place is not null)
                options = options with { Place = options.Place with { At = placeAt } };
            if (options.Build is not null)
                options = options with { Build = options.Build with { At = buildAt } };
            return options.StatsClock is not null && options.Explorer is null ? null : options; // a clock serves nothing alone
        }

        /// <summary>A point written in tiles, <c>40.5,30</c>, as milli-tiles; null when it isn't one, or has more than three decimals.</summary>
        internal static Position? Point(string text)
        {
            var parts = text.Split(',');
            if (parts.Length != 2 || Tiles(parts[0]) is not { } x || Tiles(parts[1]) is not { } y)
                return null;
            return new Position(x, y);
        }

        // Tiles, `40.5`, as whole milli-tiles at most an int: null otherwise.
        private static int? Tiles(string text)
        {
            if (
                !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var tiles)
                || tiles > int.MaxValue / MessyMap.TileSize
            )
            {
                return null;
            }
            var milli = tiles * MessyMap.TileSize;
            return milli == decimal.Truncate(milli) ? (int)milli : null;
        }

        /// <summary>The most orders <c>--orders</c> draws.</summary>
        internal const int MaxOrders = 1_000_000;

        /// <summary>The most threads <c>--threads</c> takes.</summary>
        internal const int MaxThreads = 64;

        /// <summary>The most path workers <c>--path-workers</c> takes: the sim's own most.</summary>
        internal static int MaxPathWorkers => Sim.MostPathWorkers;

        private static bool IsOption(string arg) => arg.StartsWith("--", StringComparison.Ordinal);

        private static long? Count(string text, long min) =>
            long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count >= min
                ? count
                : null;
    }

    /// <summary>
    /// The factions named, or the data's first <c>start.factions</c> when none is: as a set, as
    /// MessyStart takes them, checked as it checks them, so the command says what's wrong in its words; null, and why
    /// said, when they aren't. <c>mosaic-maps</c> picks as a run does.
    /// </summary>
    internal static HashSet<Id<FactionEntry>>? Picks(GameData data, IReadOnlyList<string>? keys, TextWriter output)
    {
        var ids = data.Ids<FactionEntry>();
        var expected = data.Settings<StartSettings>().Factions;
        var picks = new HashSet<Id<FactionEntry>>();
        if (keys is null)
        {
            foreach (var id in ids[..(int)Math.Min(expected, ids.Length)])
                picks.Add(id);
        }
        else
        {
            foreach (var key in keys)
            {
                if (!data.TryFind<FactionEntry>(key, out var id))
                {
                    var known = ids.AsValueEnumerable().Select(data.Key).JoinToString(", ");
                    output.WriteLine($"`{key}` isn't a faction of the data: {known}.");
                    return null;
                }

                if (!picks.Add(id))
                {
                    output.WriteLine($"`{key}` is picked twice.");
                    return null;
                }
            }
        }

        if (picks.Count != expected)
        {
            output.WriteLine(
                $"Pick {expected} faction{(expected == 1 ? "" : "s")} (`start.factions`): {picks.Count} {(picks.Count == 1 ? "is" : "are")} picked."
            );
            return null;
        }

        return picks;
    }

    // Every stat some unit holds (its needs, decision 277), once each, in the order the data first gives them.
    private static (string Name, TraitKey<StatData> Key)[] Stats(GameData data)
    {
        var stats = new List<(string, TraitKey<StatData>)>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var unit in data.Entries<UnitEntry>())
        {
            foreach (var (stat, _) in unit.Traits.Keyed<StatData>())
            {
                if (names.Add(data.Key(stat)))
                    stats.Add((data.Key(stat), stat));
            }
        }

        return [.. stats];
    }

    /// <summary>What <c>--move</c> asks: the unit, by its id, the point in milli-tiles, and the tick, null for the run's first.</summary>
    internal sealed record Order(long Unit, Position To, long? At);

    /// <summary>
    /// What <c>--edit</c> asks (decision 432): the rectangle, in tiles, its first tile then its width and height, the
    /// terrain's key, and the tick, null for the run's first.
    /// </summary>
    internal sealed record TerrainEdit(int X, int Y, int Width, int Height, string Terrain, long? At)
    {
        /// <summary>A rectangle written <c>30,20,1,20</c>, whole tiles: null when it isn't one, or has no tile.</summary>
        internal static (int X, int Y, int Width, int Height)? Rectangle(string text)
        {
            var parts = text.Split(',');
            if (parts.Length != 4)
                return null;
            Span<int> numbers = stackalloc int[4];
            for (var i = 0; i < numbers.Length; i++)
            {
                if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[i]))
                    return null;
            }
            return numbers[2] < 1 || numbers[3] < 1 ? null : (numbers[0], numbers[1], numbers[2], numbers[3]);
        }

        /// <summary>
        /// The command, its terrain the entry of <paramref name="data"/> keyed as asked; one pointing at nothing when
        /// the data has it no more, a reload having taken it, which the sim then rejects.
        /// </summary>
        internal SetTerrain Command(GameData data) =>
            new(X, Y, Width, Height, data.TryFind<TerrainEntry>(Terrain, out var id) ? id.AsRef : default);

        /// <summary>As the command line wrote it: <c>30,20 1x20 rock</c>.</summary>
        public override string ToString() =>
            string.Create(CultureInfo.InvariantCulture, $"{X},{Y} {Width}x{Height} {Terrain}");
    }

    /// <summary>
    /// What <c>--place</c> asks (#280, decision 498): the building's key, the tile it stands on, the centre of its
    /// footprint, and the tick, null for the run's first.
    /// </summary>
    internal sealed record BuildingPlace(string Building, int X, int Y, long? At)
    {
        /// <summary>A tile written <c>30,30</c>, whole tiles: null when it isn't one.</summary>
        internal static (int X, int Y)? Tile(string text)
        {
            var parts = text.Split(',');
            if (
                parts.Length != 2
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var x)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var y)
            )
            {
                return null;
            }
            return (x, y);
        }

        /// <summary>
        /// The command, its building the entry of <paramref name="data"/> keyed as asked; one pointing at nothing when
        /// the data has it no more, a reload having taken it, which the sim then rejects.
        /// </summary>
        internal PlaceBuilding Command(GameData data) =>
            new(data.TryFind<BuildingEntry>(Building, out var id) ? id.AsRef : default, X, Y);

        /// <summary>As the command line wrote it: <c>warehouse 30,30</c>.</summary>
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Building} {X},{Y}");
    }

    /// <summary>
    /// With <c>--move</c> (decision 374), <c>--edit</c> (decision 432) or <c>--place</c> (#280), each walker's
    /// position every few ticks, after the census's row, and as it happens: each arrival, each rejected order, the edit
    /// and whether it changed the map, the building placed or why not, each walker that stands and asks its way on
    /// again, its way cut, and each that stops for want of a route; and each unit the edit or the building moved off a
    /// tile it can no longer cross, or left on one, its kind crossing no tile of the map any more (decision 442). A watcher, read only, as the census is (decision 406): it tells each
    /// from what the units' walks hold from one tick to the next, and from the map, nothing of the sim saying it
    /// outright.
    /// </summary>
    internal sealed class Walkers : IWatcher
    {
        private readonly WalkersQuery _walkers;
        private readonly WatchReader<CommandRejected> _rejected;
        private readonly MessyMap _map;

        // Last tick's walkers, each with where it was going, its waypoint and the tick its way on was due; looked up
        // only (D2).
        private readonly Dictionary<SimId, (Position Goal, Position Next, Position Then, long Due)> _walking = [];

        // Where each unit on or by the tiles of the edit or the building stood when it was sent, and what may have closed
        // its tile: `edit`, `building`, or `edit or the building` for a unit by both; looked up only (D2).
        private readonly Dictionary<SimId, (Position Stood, string By)> _noted = [];

        // What this tick says of each unit, in the order said: printed by unit, then that order.
        private readonly List<(SimId Unit, int Order, string Line)> _said = [];
        private readonly long _every;
        private readonly long _last;
        private readonly TextWriter _output;
        private (long Sequence, TerrainEdit Edit, long Edits, long Tick)? _editing; // sent, for its tick
        private (long Sequence, BuildingPlace Place, long Tick)? _placing; // sent, for its tick
        private (SimId Unit, long Tick)? _ordered; // the unit an order was sent for, for its tick
        private readonly HashSet<long> _skipped = []; // other watchers' commands, said by them; looked up only (D2)

        public Walkers(WatchSetup setup, Options options, long last, TextWriter output, MessyMap map)
        {
            _walkers = WalkersQuery.Build(setup.View);
            _rejected = setup.Events<CommandRejected>();
            _map = map;
            _every = options.Every;
            _last = last;
            _output = output;
            foreach (var chunk in _walkers.Chunks)
            {
                foreach (var id in chunk.SimId)
                {
                    if (id.Value == options.Move?.Unit)
                        Moved = id;
                }
            }
        }

        /// <summary>The unit <c>--move</c> sends, found at setup among the mobile units; null when none has its id.</summary>
        public SimId? Moved { get; }

        /// <summary>
        /// Says the edit just sent as <paramref name="stamp"/> runs on its tick (decision 432), the next one unless the
        /// run has an input delay (#384): that tick's watching says what it did to the map, or why it was rejected, and
        /// where each unit standing on its tiles now went (decision 442), which is why they're noted between the tick
        /// before and its own: now, sent on <paramref name="now"/> for the next, or by the tick before's watching.
        /// </summary>
        public void Editing(in CommandStamp stamp, TerrainEdit edit, long now)
        {
            _editing = (stamp.Sequence, edit, _map.Edits, stamp.Tick);
            if (stamp.Tick == now + 1)
                NoteEditing();
        }

        // The units on the edit's tiles, and the map's edits so far, as the edit's tick starts.
        private void NoteEditing()
        {
            if (_editing is not { } editing)
                return;
            _editing = editing with { Edits = _map.Edits };
            Note(editing.Edit.X, editing.Edit.Y, editing.Edit.Width, editing.Edit.Height, "edit");
        }

        /// <summary>
        /// Says the building just sent as <paramref name="stamp"/> is placed on its tick (#280), the next one unless the
        /// run has an input delay (#384): that tick's watching says it placed, or why it was rejected, and where each
        /// unit standing on its footprint now went (decision 442), noted as an edit's. Sent after an edit of the same
        /// tick, as <c>run</c> sends them.
        /// </summary>
        public void Placing(in CommandStamp stamp, BuildingPlace place, long now)
        {
            _placing = (stamp.Sequence, place, stamp.Tick);
            if (stamp.Tick == now + 1)
                NotePlacing();
        }

        // The units on the building's footprint, as its tick starts.
        private void NotePlacing()
        {
            if (_placing is not { Place: var place })
                return;
            var buildings = _map.Objects.Buildings;
            var number = buildings.Index.NumberOf(place.Building);
            if (number < 0)
                return; // no building of the data's: the sim rejects it, and no unit moves
            var (dx, dy, width, height) = buildings.Bounds(number);
            if (width > 0)
                Note(place.X + dx, place.Y + dy, width, height, "building");
        }

        // Notes each unit on a tile of the rectangle, or a tile round it, where it stands, `by` what closed it.
        private void Note(int left, int top, int width, int height, string by)
        {
            foreach (var chunk in _walkers.Chunks)
            {
                var ids = chunk.SimId;
                var positions = chunk.Position;
                for (var i = 0; i < ids.Length; i++)
                {
                    int x = positions[i].X / MessyMap.TileSize,
                        y = positions[i].Y / MessyMap.TileSize;
                    // A tile round the rectangle too: a body there can be left within its radius of it (decision 474).
                    var inside =
                        positions[i].X >= 0
                        && positions[i].Y >= 0
                        && x >= left - 1
                        && y >= top - 1
                        && x - left < width + 1
                        && y - top < height + 1;
                    if (!inside)
                        continue;
                    // By both, sent for the same tick: which closed its tile isn't told apart, so both are said.
                    var noted = _noted.TryGetValue(ids[i], out var before) && before.By != by;
                    _noted[ids[i]] = (positions[i], noted ? "edit or the building" : by);
                }
            }
        }

        /// <summary>
        /// Says an order was just sent for <paramref name="unit"/>, to run on tick <paramref name="runsOn"/>: what its
        /// walk does on that tick is the order's doing, a new goal or none, and no way cut nor route lost.
        /// </summary>
        public void Ordering(SimId unit, long runsOn) => _ordered = (unit, runsOn);

        /// <summary>
        /// Leaves the command sent as <paramref name="sequence"/> to another watcher, which says its rejection by its own
        /// refusal: <c>--build</c>'s orders (#282), not moves.
        /// </summary>
        public void Skip(long sequence) => _skipped.Add(sequence);

        public void Watch(in Tick tick)
        {
            // #384: what was sent for this tick, which an input delay may have sent ticks ago.
            var now = tick.Number;
            var editing = _editing is { } forEdit && forEdit.Tick == now ? _editing : null;
            var placing = _placing is { } forPlace && forPlace.Tick == now ? _placing : null;
            var ordered = _ordered is { } order && order.Tick == now ? order.Unit : (SimId?)null;
            bool refused = false,
                placeRefused = false;
            foreach (var rejected in _rejected.Read())
            {
                if (_skipped.Contains(rejected.Sequence))
                    continue; // another watcher's to say
                // A reason is its command kind's own: the edit's and the building's are told from an order's by their
                // sequence.
                if (editing is { } sent && sent.Sequence == rejected.Sequence)
                {
                    refused = true;
                    _output.WriteLine(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"  tick {tick.Number}  edit {sent.Edit} rejected: {(TerrainRefusal)rejected.Reason}"
                        )
                    );
                    continue;
                }
                if (placing is { } asked && asked.Sequence == rejected.Sequence)
                {
                    placeRefused = true;
                    _output.WriteLine(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"  tick {tick.Number}  place {asked.Place} rejected: {(PlaceRefusal)rejected.Reason}"
                        )
                    );
                    continue;
                }
                _output.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"  tick {tick.Number}  order {rejected.Sequence} rejected: {(MoveRefusal)rejected.Reason}"
                    )
                );
            }
            // A building placed is always one edit of the map: the edit changed tiles when the map's edits grew by more.
            var placed = placing is not null && !placeRefused;
            var changed = editing is { } made && !refused && _map.Edits - made.Edits > (placed ? 1 : 0);
            if (editing is { } edit && !refused)
            {
                _output.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"  tick {tick.Number}  edit {edit.Edit}{(changed ? "" : ": its tiles were that already")}"
                    )
                );
            }
            if (placing is { } building && placed)
            {
                _output.WriteLine(
                    string.Create(CultureInfo.InvariantCulture, $"  tick {tick.Number}  place {building.Place}")
                );
            }
            // Decision 442: the units on the tiles of the edit or the building looked at only when either changed some.
            var edited = changed || placed;
            if (editing is not null)
                _editing = null;
            if (placing is not null)
                _placing = null;
            var row = tick.Number % _every == 0 || tick.Number == _last; // as the census's rows
            _said.Clear();
            foreach (var chunk in _walkers.Chunks)
            {
                var ids = chunk.SimId;
                var positions = chunk.Position;
                var walks = chunk.Walk;
                var mobiles = chunk.Mobile;
                for (var i = 0; i < ids.Length; i++)
                {
                    var (at, walk) = (positions[i], walks[i]);
                    var walking = at != walk.Goal;
                    if (walking && row)
                    {
                        _output.WriteLine(
                            string.Create(
                                CultureInfo.InvariantCulture,
                                $"  unit {ids[i].Value}  at {Tiles(at)} → {Tiles(walk.Goal)}"
                            )
                        );
                    }
                    var moved = false;
                    if (edited && _noted.TryGetValue(ids[i], out var stood))
                        moved = MovedOff(ids[i], stood.Stood, stood.By, at, mobiles[i].Kind);
                    // A unit moved off says no more of a way cut: it asks its way on from where it was put.
                    if (
                        _walking.TryGetValue(ids[i], out var before)
                        && ids[i] != ordered
                        && (!moved || at == walk.Goal)
                    )
                    {
                        Said(ids[i], at, walk, mobiles[i].Kind, before);
                    }
                    if (walking)
                        _walking[ids[i]] = (walk.Goal, walk.Next, walk.CutsLeft > 0 ? walk.Cut1 : walk.Next, walk.Due);
                    else
                        _walking.Remove(ids[i]);
                }
            }
            if (ordered is not null)
                _ordered = null;
            _noted.Clear();
            // D5: the report reads alike in any row order, a unit's lines in the order said.
            _said.Sort(static (a, b) => a.Unit != b.Unit ? a.Unit.CompareTo(b.Unit) : a.Order.CompareTo(b.Order));
            foreach (var (id, _, line) in _said)
            {
                _output.WriteLine(
                    string.Create(CultureInfo.InvariantCulture, $"  tick {tick.Number}  unit {id.Value}  {line}")
                );
            }
            // #384: an edit or a building sent ticks ago with an input delay, its units noted as its own tick starts.
            if (_editing is { } nextEdit && nextEdit.Tick == now + 1)
                NoteEditing();
            if (_placing is { } nextPlace && nextPlace.Tick == now + 1)
                NotePlacing();
        }

        // What became this tick of a unit that was walking to `before.Goal`, its waypoint `before.Next`, no order
        // run for it this tick. Standing on its goal: arrived, or, the goal not the one it had, stopped, the walk
        // having let its goal go for want of a route (decisions 425 and 432). Standing short of its goal with its
        // goal kept and its way on asked: rerouted when its way was cut, which is told three ways. It stands off the
        // waypoint it was walking to, and the straight line there is no longer open on the map: the edit closed a
        // tile of it. Or it stands on that waypoint, a point of a turn's cut with more of it to walk (decision 469),
        // and the line on to the cut's next point is no longer open. Or it stands on that waypoint and asked again,
        // its way on due later than the one it waited for: the answer it took was the map's as it was, its first leg
        // closed since. A unit merely waiting on a waypoint for its way on is none of them: the line it walked is
        // open, and what it waits for is due when it was.
        private void Said(
            SimId unit,
            Position at,
            in Walk walk,
            int kind,
            (Position Goal, Position Next, Position Then, long Due) before
        )
        {
            if (at == walk.Goal)
            {
                Say(unit, at == before.Goal ? "arrived" : $"stopped at {Tiles(at)}: no route to {Tiles(before.Goal)}");
                return;
            }
            if (walk.Goal != before.Goal || walk.Next != at || walk.Left != 0 || walk.Due == 0)
                return;
            var cut =
                before.Next != at ? !_map.Open(kind, at, before.Next)
                : before.Then != at ? !_map.Open(kind, at, before.Then)
                : before.Due != 0 && walk.Due > before.Due;
            if (cut)
                Say(unit, $"rerouted at {Tiles(at)}: its way to {Tiles(walk.Goal)} is cut");
        }

        // What became of a unit that stood on a tile of the rectangle of the edit or the building, `by`, or one round it,
        // at `stood`, when it was sent: moved off it when that closed it to its kind, or left its body no room there
        // (decision 474), said with where it went; or still on it, its kind crossing no tile of the map any more, which the walk's own rule
        // says (MessyMap.Reachable, decision 442). True when it was moved.
        private bool MovedOff(SimId unit, Position stood, string by, Position at, int kind)
        {
            var room = _map.Terrains.Radius(kind) == 0 || _map.LineClear(kind, stood, stood);
            if (_map.Cost(kind, stood) != 0 && room)
                return false; // still a place it crosses, its sub-tile's under the Mosaic: the edit left it there
            if (at == stood && _map.Reachable(kind, stood) is null)
            {
                Say(unit, $"stays at {Tiles(at)}, a tile it can no longer cross: its kind crosses none of the map");
                return false;
            }
            if (at == stood)
                return false; // on a closed tile before the edit already, which the walk doesn't look at
            Say(
                unit,
                _map.Cost(kind, stood) == 0
                    ? $"moved from {Tiles(stood)} to {Tiles(at)}, its tile closed by the {by}"
                    : $"moved from {Tiles(stood)} to {Tiles(at)}, the {by} leaving its body no room there"
            );
            return true;
        }

        private void Say(SimId unit, string line) => _said.Add((unit, _said.Count, line));

        // A point in tiles, three decimals: `31.500,30.500`.
        private static string Tiles(Position point) =>
            string.Create(
                CultureInfo.InvariantCulture,
                $"{point.X / (decimal)MessyMap.TileSize:0.000},{point.Y / (decimal)MessyMap.TileSize:0.000}"
            );
    }

    /// <summary>
    /// Writes a row of each stat's average, each gauge's units per zone, and each watched
    /// template's average with its zone (decision 243), every few ticks and after the last; with
    /// <c>--events</c>, each zone change as it's read, units' and templates', then each effect a
    /// hook applied (decision 248), with the amount it added.
    /// </summary>
    internal sealed class Census : IWatcher
    {
        private const int Width = 10;

        // A stat's sim unit: a hundredth (decision 284).
        private const long PerUnit = 100;

        private readonly (string Name, int Width, StatQuery Query)[] _stats;
        private readonly (string Name, string[] Zones, int Width, ZoneQuery Query)[] _gauges;
        private readonly (string Name, string Gauge, string[] Zones, Entity Template, AverageQuery Query)[] _averages;
        private readonly Dictionary<Entity, string> _templates; // each companion's entry, `factions.skeleton`; looked up only
        private readonly UnitsQuery _units;
        private readonly WatchReader<ZoneChanged> _changes;
        private readonly WatchReader<TemplateZoneChanged> _averageChanges;
        private readonly WatchReader<EffectApplied> _effects;
        private readonly WatchSetup _setup; // each effect's text, each companion's name
        private readonly long _every;
        private readonly long _last;
        private readonly bool _events;

        private readonly TextWriter _output;

        public Census(
            WatchSetup setup,
            GameData data,
            (string Name, TraitKey<StatData> Key)[] stats,
            long units,
            IReadOnlySet<string>? shown,
            Options options,
            long last,
            TextWriter output
        )
        {
            _units = UnitsQuery.Build(setup.View);
            if (units < 0)
                units = Count(_units); // a save's: as many as it holds
            _stats = stats
                .AsValueEnumerable()
                .Select(stat =>
                    (
                        stat.Name,
                        Math.Max(Width, stat.Name.Length + 1), // a stat's name, `happiness.value`, may pass the width
                        StatQuery.Build(setup.View, stat: setup.KeyOf(stat.Key))
                    )
                )
                .ToArray();
            // Each gauge's column as wide as its widest cell, every zone and "none" shown with the
            // most units, so no cell pushes the columns after it.
            var digits = units.ToString(CultureInfo.InvariantCulture).Length;
            _gauges = data
                .Gauges.ToArray()
                .AsValueEnumerable()
                .Select(id =>
                {
                    var zones = Zones(data, id);
                    var widest =
                        zones.AsValueEnumerable().Sum(static z => z.Length)
                        + "none".Length
                        + ((zones.Length + 1) * (digits + 1))
                        + (zones.Length * " · ".Length);
                    var name = data.Key(id); // its stat's, `hunger.value` (decision 304)
                    return (
                        name,
                        zones,
                        Math.Max(widest, ZonesTitle(name).Length),
                        ZoneQuery.Build(setup.View, gauge: setup.GaugeOf(id))
                    );
                })
                .ToArray();
            // Decision 243: a column per average shown, those the sim keeps on the picked factions'
            // companions and their families', and `--template`'s, by name.
            _templates = [];
            shown ??= Held(setup, data, options.Template);
            var averages = new List<(string Entry, string Path, string[] Zones, Entity Template, AverageQuery Query)>();
            foreach (var id in data.Gauges)
            {
                var query = AverageQuery.Build(setup.View, gauge: setup.GaugeOf(id));
                var path = data.Key(id); // `happiness.value`
                var zones = Zones(data, id);
                foreach (var chunk in query.Chunks)
                {
                    foreach (var template in chunk.Entities)
                    {
                        var entry = setup.CompanionName(template)!; // !: a TemplateAverage is only on a companion
                        if (!shown.Contains(entry))
                            continue;
                        _templates[template] = entry;
                        averages.Add((entry, path, zones, template, query));
                    }
                }
            }
            var names = ColumnNames([.. averages.AsValueEnumerable().Select(static a => (a.Entry, a.Path))]);
            _averages =
            [
                .. averages
                    .AsValueEnumerable()
                    .Select((a, i) => (names[i], a.Path, a.Zones, a.Template, a.Query))
                    .OrderBy(static a => a.Item1, StringComparer.Ordinal),
            ];
            // The start's units are spawned before any tick: the one `--unit` names is found now.
            foreach (var chunk in _units.Chunks)
            {
                var ids = chunk.SimId;
                for (var i = 0; i < ids.Length; i++)
                {
                    if (ids[i].Value == options.Unit)
                        Unit = chunk.Entities[i];
                }
            }
            _changes = setup.Events<ZoneChanged>();
            _averageChanges = setup.Events<TemplateZoneChanged>();
            _effects = setup.Events<EffectApplied>();
            _setup = setup;
            _every = options.Every;
            _last = last;
            _events = options.Events;
            _output = output;
        }

        private static long Count(UnitsQuery units)
        {
            var count = 0L;
            foreach (var chunk in units.Chunks)
                count += chunk.Count;
            return count;
        }

        // The averages a loaded run shows, as the run that saved it did: the factions holding units, picked then, and
        // their families, found by their averages' counts; and `--template`'s.
        private static HashSet<string> Held(WatchSetup setup, GameData data, string? template)
        {
            var held = new HashSet<string>(StringComparer.Ordinal); // looked up only
            foreach (var id in data.Gauges)
            {
                using var query = AverageQuery.Build(setup.View, gauge: setup.GaugeOf(id));
                foreach (var chunk in query.Chunks)
                {
                    var averages = chunk.TemplateAverage;
                    for (var i = 0; i < averages.Length; i++)
                    {
                        var entry = setup.CompanionName(chunk.Entities[i])!; // !: a TemplateAverage is only on a companion
                        var section = entry[..entry.IndexOf('.', StringComparison.Ordinal)];
                        if (averages[i].Count > 0 && section is "factions" or "families")
                            held.Add(entry);
                    }
                }
            }
            if (template is not null)
                held.Add(template);
            return held;
        }

        // A gauge's column title, apart from its stat's average: `hunger.value zones`.
        private static string ZonesTitle(string gauge) => gauge + " zones";

        // A gauge's zones' names, in their order.
        private static string[] Zones(GameData data, TraitKey<StatData> gauge) =>
            [.. data.Zones(gauge)!.Items.ToArray().AsValueEnumerable().Select(static z => z.Name)]; // !: a gauge's stat has zones

        /// <summary>
        /// Each watched average's column name (decision 243), by place: the entry's key and the
        /// stat, <c>skeleton happiness.value</c>; with the entry's section,
        /// <c>factions.skeleton happiness.value</c>, when two would read the same.
        /// </summary>
        internal static string[] ColumnNames(IReadOnlyList<(string Entry, string Path)> averages)
        {
            static string Short(string entry, string path) =>
                $"{entry[(entry.IndexOf('.', StringComparison.Ordinal) + 1)..]} {path}";
            return
            [
                .. averages
                    .AsValueEnumerable()
                    .Select(a =>
                        averages.AsValueEnumerable().Count(b => Short(b.Entry, b.Path) == Short(a.Entry, a.Path)) > 1
                            ? $"{a.Entry} {a.Path}"
                            : Short(a.Entry, a.Path)
                    ),
            ];
        }

        /// <summary>The unit <c>--unit</c> names, found at setup; null without the option.</summary>
        public Entity? Unit { get; }

        public void WriteHeader() =>
            _output.WriteLine(
                "tick".PadLeft(Width)
                    + "units".PadLeft(Width)
                    + _stats.AsValueEnumerable().Select(static stat => stat.Name.PadLeft(stat.Width)).JoinToString("")
                    + _gauges
                        .AsValueEnumerable()
                        .Select(gauge => "  " + ZonesTitle(gauge.Name).PadRight(gauge.Width))
                        .JoinToString("")
                    + _averages
                        .AsValueEnumerable()
                        .Select(static a => "  " + a.Name.PadRight(AverageWidth(a)))
                        .JoinToString("")
            );

        // An average's column: as wide as its name, or its value with its longest zone.
        private static int AverageWidth(
            (string Name, string Gauge, string[] Zones, Entity Template, AverageQuery Query) average
        ) =>
            Math.Max(
                average.Name.Length,
                "100.0 ".Length
                    + Math.Max("no units".Length, average.Zones.AsValueEnumerable().Max(static z => z.Length))
            );

        public void Watch(in Tick tick)
        {
            var elapsed = tick.Number; // what this tick left
            // X5: a command's report, not a game's tick: it allocates its lines.
            var changes = _events ? _changes.ReadSorted() : _changes.Read(); // this tick's, as a system reads them: every tick, so none is left
            if (_events)
            {
                foreach (var change in changes)
                {
                    var (name, zones, _, _) = _gauges[change.Gauge.Index];
                    var from = change.From.IsNone ? "none" : zones[change.From.Index];
                    var to = change.To.IsNone ? "none" : zones[change.To.Index]; // a linked stat gone (decision 282)
                    _output.WriteLine(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"  tick {elapsed}  unit {change.Unit.Value}  {name}  {from} → {to}"
                        )
                    );
                }
            }
            var averageChanges = _events ? _averageChanges.ReadSorted() : _averageChanges.Read(); // as the units'
            if (_events)
            {
                foreach (var change in averageChanges)
                {
                    if (!_templates.TryGetValue(change.Template, out var template))
                        continue; // a template whose averages aren't shown
                    var (name, zones, _, _) = _gauges[change.Gauge.Index];
                    var from = change.From.IsNone ? "none" : zones[change.From.Index];
                    var to = change.To.IsNone ? "no units" : zones[change.To.Index]; // decision 239
                    _output.WriteLine(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"  tick {elapsed}  {template}  {name}  {from} → {to}"
                        )
                    );
                }
            }
            var effects = _events ? _effects.ReadSorted() : _effects.Read(); // decision 248: what the tick's hooks did, after its zone changes
            if (_events)
            {
                foreach (var effect in effects)
                {
                    var who =
                        effect.Unit != default
                            ? $"unit {effect.Unit.Value}"
                            : _setup.CompanionName(effect.Subject) ?? "?";
                    // A one-shot with what it added; a traits' effect as written (decision 348).
                    var amount = _setup.EffectHasAmount(effect.Effect)
                        ? string.Create(CultureInfo.InvariantCulture, $"  {effect.Amount / (double)PerUnit:0.##}")
                        : "";
                    _output.WriteLine(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"  tick {elapsed}  {who}  {_setup.EffectText(effect.Effect)}{amount}"
                        )
                    );
                }
            }
            if (elapsed % _every == 0 || elapsed == _last)
                WriteRow(elapsed);
        }

        /// <summary>The row of the sim as it stands, after <paramref name="elapsed"/> ticks.</summary>
        public void WriteRow(long elapsed)
        {
            var units = 0;
            foreach (var chunk in _units.Chunks)
                units += chunk.Count;
            var row = new StringBuilder()
                .Append(elapsed.ToString(CultureInfo.InvariantCulture).PadLeft(Width))
                .Append(units.ToString(CultureInfo.InvariantCulture).PadLeft(Width));
            foreach (var (_, width, query) in _stats)
                row.Append(Average(query).PadLeft(width));
            foreach (var (_, zones, width, query) in _gauges)
                row.Append("  ").Append(Counts(zones, query).PadRight(width));
            foreach (var average in _averages)
            {
                var cell = Cell(average.Zones, average.Template, average.Query);
                row.Append("  ").Append(cell.PadRight(AverageWidth(average)));
            }
            _output.WriteLine(row.ToString());
        }

        // A template's average with one decimal and its zone, `8.5 furious`; `no units` with none (decision 239).
        private static string Cell(string[] zones, Entity template, AverageQuery query)
        {
            foreach (var chunk in query.Chunks)
            {
                var entities = chunk.Entities;
                for (var i = 0; i < entities.Length; i++)
                {
                    if (entities[i] != template)
                        continue;
                    var average = chunk.TemplateAverage[i];
                    if (average.Zone.IsNone)
                        return "no units";
                    return $"{Tenths(average.Value)} {zones[average.Zone.Index]}";
                }
            }
            return "-";
        }

        // The stat's average over the units that have it, with one decimal, in integers; "-" when
        // none has it.
        private static string Average(StatQuery query)
        {
            long sum = 0,
                count = 0;
            foreach (var chunk in query.Chunks)
            {
                foreach (var need in chunk.Bounded)
                    sum += need.Value;
                count += chunk.Count;
            }
            if (count == 0)
                return "-";
            return Tenths(sum / count);
        }

        // A stat's value with one decimal, truncated toward zero as the sim's integers are: `-0.5` (decision 284: no unit).
        private static string Tenths(long value) =>
            (value * 10 / PerUnit / 10m).ToString("0.0", CultureInfo.InvariantCulture);

        // The gauge's units per zone, in the zones' order, the empty ones left out: "fed 3 · hungry 3";
        // units not placed yet (their first tick to come, decision 161) as "none"; "-" when no unit has its stat.
        private static string Counts(string[] zones, ZoneQuery query)
        {
            var counts = new int[zones.Length];
            var none = 0;
            foreach (var chunk in query.Chunks)
            {
                foreach (var zone in chunk.GaugeZone)
                {
                    if (zone.Index >= 0)
                        counts[zone.Index]++;
                    else
                        none++;
                }
            }
            var parts = ValueEnumerable
                .Range(0, zones.Length)
                .Where(i => counts[i] > 0)
                .Select(i => string.Create(CultureInfo.InvariantCulture, $"{zones[i]} {counts[i]}"))
                .ToList();
            if (none > 0)
                parts.Insert(0, string.Create(CultureInfo.InvariantCulture, $"none {none}"));
            return parts.Count == 0 ? "-" : parts.AsValueEnumerable().JoinToString(" · ");
        }
    }
}
