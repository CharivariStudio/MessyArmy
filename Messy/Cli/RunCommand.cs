using System.Globalization;
using System.Text;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Values;
using Messy.Game;

namespace Messy.Cli;

// One need of every unit that has it: the need's key is the fixed target (decision 46).
[Read<Bounded>("need")]
internal readonly partial struct NeedQuery;

// Every unit's level in one state: the state's entity is the fixed target (decision 159).
[Read<StateLevel>("state")]
internal readonly partial struct LevelQuery;

// Every unit the sim gave a SimId: each spawned one.
[Read<SimId>]
internal readonly partial struct UnitsQuery;

/// <summary>
/// <c>run</c> (decision 157): the real data's start, headless, for a number of ticks, with a table
/// of each need's average every few ticks, read by a census system added with <c>sim.Add</c>.
/// </summary>
internal static class RunCommand
{
    /// <summary>The command and its options, as the usage line shows them.</summary>
    internal const string Command =
        "run <data folder> [--factions <key>,<key>] [--ticks <count>] [--every <count>] [--seed <number>] [--events]";

    internal const string Usage = "usage: " + Command;

    /// <summary>Runs <c>run</c> with <paramref name="args"/>, the words after it, writing to <paramref name="output"/>.</summary>
    /// <returns>The exit code: 0 when the sim ran.</returns>
    public static int Run(IReadOnlyList<string> args, string assets, TextWriter output)
    {
        if (Options.Parse(args) is not { } options)
        {
            output.WriteLine(Usage);
            return 1;
        }
        if (DataCommands.Load(options.Folder, LoumGame.Definition, assets, output) is not { } data)
            return 1;
        if (Picks(data, options.Factions, output) is not { } picks)
            return 1;

        using var sim = new Sim(options.Seed, data, MessyStart.Of(data, picks)); // the picks are checked: it doesn't throw
        Census? census = null;
        var units = picks
            .AsValueEnumerable()
            .Sum(faction => data.Entry(faction).Recruits.Items.ToArray().AsValueEnumerable().Sum(static r => r.Value));
        sim.Add(setup => census = new Census(setup, data, Needs(data), units, options, output));
        // The data's order, the spawn order too, whatever order the command line gave.
        var picked = data.Ids<FactionEntry>()
            .AsValueEnumerable()
            .Where(picks.Contains)
            .Select(data.Key)
            .JoinToString(", ");
        output.WriteLine(
            $"{data.Ids<FactionEntry>().Length} faction(s) in the data, picked: {picked}; seed {options.Seed}, {data.TicksPerSecond} ticks a second"
        );
        census!.WriteHeader(); // !: Add ran the factory
        // The census reads at the start of each tick what the ticks before left: one step more
        // than the ticks asked for, so the last row is after the last of them.
        for (var step = 0L; step <= options.Ticks; step++)
            sim.Step();
        return 0;
    }

    /// <summary>What the command line asks for.</summary>
    internal sealed record Options(
        string Folder,
        IReadOnlyList<string>? Factions,
        long Ticks,
        long Every,
        ulong Seed,
        bool Events
    )
    {
        /// <summary>The options, or null when the command line isn't one <see cref="Usage"/> allows.</summary>
        public static Options? Parse(IReadOnlyList<string> args)
        {
            if (args.Count == 0 || IsOption(args[0]))
                return null;
            var options = new Options(args[0], null, Ticks: 1_200, Every: 200, Seed: 1, Events: false);
            for (var i = 1; i < args.Count; i += 2)
            {
                if (args[i] == "--events")
                {
                    options = options with { Events = true };
                    i--; // a flag: no value follows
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
                    _ => null,
                };
                if (options is null)
                    return null;
            }

            return options;
        }

        private static bool IsOption(string word) => word.StartsWith("--", StringComparison.Ordinal);

        private static long? Count(string text, long min) =>
            long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count >= min
                ? count
                : null;
    }

    // The factions named, or the data's first `start.factions` when none is: as a set, as
    // MessyStart takes them, checked as it checks them, so the command says what's wrong in its words.
    private static HashSet<Id<FactionEntry>>? Picks(GameData data, IReadOnlyList<string>? keys, TextWriter output)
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

    // Every need some unit has, once each, in the order the data first gives them.
    private static (string Name, WordKey<NeedData> Key)[] Needs(GameData data)
    {
        var needs = new List<(string, WordKey<NeedData>)>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var unit in data.Entries<UnitEntry>())
        {
            foreach (var (need, _) in unit.Traits.Keyed<NeedData>())
            {
                if (names.Add(data.Key(need)))
                    needs.Add((data.Key(need), need));
            }
        }

        return [.. needs];
    }

    /// <summary>
    /// Writes a row of each need's average, in %, and each state's units per level, every few ticks
    /// and after the last; with <c>--events</c>, each level change as it's read.
    /// </summary>
    private sealed class Census : ISystem
    {
        private const int Width = 10;

        // A need's sim unit: 10_000 is 100 % (NeedData's Bake).
        private const long PerPercent = 100;

        private readonly (string Name, NeedQuery Query)[] _needs;
        private readonly (string Name, string[] Levels, int Width, LevelQuery Query)[] _states;
        private readonly UnitsQuery _units;
        private readonly EventReader<LevelChanged> _changes;
        private readonly long _every;
        private readonly long _last;
        private readonly bool _events;

        // S1: the command's console, not sim state: the census only reads the sim and writes out.
        private readonly TextWriter _output;

        public Census(
            SystemSetup setup,
            GameData data,
            (string Name, WordKey<NeedData> Key)[] needs,
            long units,
            Options options,
            TextWriter output
        )
        {
            _needs = needs
                .AsValueEnumerable()
                .Select(need => (need.Name, NeedQuery.Build(setup.World, need: setup.KeyOf(need.Key))))
                .ToArray();
            // Each state's column as wide as its widest cell, every level and "none" shown with the
            // most units, so no cell pushes the columns after it.
            var digits = units.ToString(CultureInfo.InvariantCulture).Length;
            _states = data.Ids<StateEntry>()
                .AsValueEnumerable()
                .Select(id =>
                {
                    var levels = data.Entry(id)
                        .Levels.Items.ToArray()
                        .AsValueEnumerable()
                        .Select(static l => l.Name)
                        .ToArray();
                    var widest =
                        levels.AsValueEnumerable().Sum(static l => l.Length)
                        + "none".Length
                        + ((levels.Length + 1) * (digits + 1))
                        + (levels.Length * " · ".Length);
                    var name = data.Key(id);
                    return (
                        name,
                        levels,
                        Math.Max(widest, name.Length),
                        LevelQuery.Build(setup.World, state: setup.EntityOf(id))
                    );
                })
                .ToArray();
            _units = UnitsQuery.Build(setup.World);
            _changes = setup.Events<LevelChanged>();
            _every = options.Every;
            _last = options.Ticks;
            _events = options.Events;
            _output = output;
        }

        public void WriteHeader() =>
            _output.WriteLine(
                "tick".PadLeft(Width)
                    + "units".PadLeft(Width)
                    + _needs.AsValueEnumerable().Select(need => need.Name.PadLeft(Width)).JoinToString("")
                    + _states
                        .AsValueEnumerable()
                        .Select(state => "  " + state.Name.PadRight(state.Width))
                        .JoinToString("")
            );

        public void Run(in Tick tick)
        {
            var elapsed = tick.Number - 1; // what the ticks before this one left
            // X5: a command's report, not a game's tick: it allocates its lines.
            var changes = _changes.Read(); // the last tick's: read every tick, so none is left for later
            if (_events)
            {
                foreach (var change in changes)
                {
                    var (name, levels, _, _) = _states[change.State];
                    var from = change.From < 0 ? "none" : levels[change.From];
                    _output.WriteLine(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"  tick {elapsed}  unit {change.Unit.Value}  {name}  {from} → {levels[change.To]}"
                        )
                    );
                }
            }
            if (elapsed % _every != 0 && elapsed != _last)
                return;
            var units = 0;
            foreach (var chunk in _units)
                units += chunk.Count;
            var row = new StringBuilder()
                .Append(elapsed.ToString(CultureInfo.InvariantCulture).PadLeft(Width))
                .Append(units.ToString(CultureInfo.InvariantCulture).PadLeft(Width));
            foreach (var (_, query) in _needs)
                row.Append(Average(query).PadLeft(Width));
            foreach (var (_, levels, width, query) in _states)
                row.Append("  ").Append(Counts(levels, query).PadRight(width));
            _output.WriteLine(row.ToString());
        }

        // The need's average over the units that have it, in % with one decimal, in integers; "-"
        // when none has it.
        private static string Average(NeedQuery query)
        {
            long sum = 0,
                count = 0;
            foreach (var chunk in query)
            {
                foreach (var need in chunk.Bounded)
                    sum += need.Value;
                count += chunk.Count;
            }
            if (count == 0)
                return "-";
            var tenths = sum * 10 / PerPercent / count; // truncated, as the sim's integers are
            return string.Create(CultureInfo.InvariantCulture, $"{tenths / 10}.{tenths % 10} %");
        }

        // The state's units per level, in the levels' order, the empty ones left out: "fed 3 · hungry 3";
        // units not placed yet (their first tick to come, decision 161) as "none"; "-" when no unit has its stat.
        private static string Counts(string[] levels, LevelQuery query)
        {
            var counts = new int[levels.Length];
            var none = 0;
            foreach (var chunk in query)
            {
                foreach (var level in chunk.StateLevel)
                {
                    if (level.Index >= 0)
                        counts[level.Index]++;
                    else
                        none++;
                }
            }
            var parts = ValueEnumerable
                .Range(0, levels.Length)
                .Where(i => counts[i] > 0)
                .Select(i => string.Create(CultureInfo.InvariantCulture, $"{levels[i]} {counts[i]}"))
                .ToList();
            if (none > 0)
                parts.Insert(0, string.Create(CultureInfo.InvariantCulture, $"none {none}"));
            return parts.Count == 0 ? "-" : parts.AsValueEnumerable().JoinToString(" · ");
        }
    }
}
