using System.Diagnostics;
using System.Globalization;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;

namespace Loum.Benchmarks;

/// <summary>A sim for measuring saves: units of two types with 8 stats each, every value and remainder uniformly random, what compresses worst.</summary>
internal static class SaveWorld
{
    private const string Data = """
        sim: { ticks_per_second: 20 }
        families: { types: { brute: { traits: {} } } }
        factions: { types: { goblin: { is: brute, traits: {} }, orc: { is: brute, traits: {} } } }
        units:
          types:
            grunt: { is: goblin, traits: { include: [ a, b, c, d, e, f, g, h ] } }
            brute: { is: orc, traits: { include: [ a, b, c, d, e, f, g, h ] } }
        traits:
          types:
            a: { stats: { value: { start: 50, max: 100, margin: 2, decay: { amount: 1, every: 3s }, zones: { low: { from: 0 }, high: { from: 50 } } } } }
            b: { stats: { value: { start: 50, max: 100, decay: { amount: 1, every: 5s } } } }
            c: { stats: { value: { start: 50, max: 100, decay: { amount: 1, every: 7s } } } }
            d: { stats: { value: { start: 50, max: 100, decay: { amount: 1, every: 11s } } } }
            e: { stats: { value: { start: 50, max: 100, decay: { amount: 1, every: 13s } } } }
            f: { stats: { value: { start: 50, max: 100, decay: { amount: 1, every: 17s } } } }
            g: { stats: { value: { start: 50, max: 100, decay: { amount: 1, every: 19s } } } }
            h: { stats: { value: { start: 50, max: 100, decay: { amount: 1, every: 23s } } } }
        """;

    /// <summary>A sim of <paramref name="count"/> units, a few ticks in; with <paramref name="outOfOrder"/>, 1 % of them deleted, so its tables' rows are out of <see cref="SimId"/> order.</summary>
    /// <param name="count">How many units.</param>
    /// <param name="outOfOrder">Whether 1 % of them are deleted.</param>
    /// <param name="threads">The sim's threads.</param>
    /// <param name="edit">What to change in the data, for a benchmark that needs hooks.</param>
    /// <param name="systems">A game's systems to add, before its first tick.</param>
    public static Sim New(
        int count,
        bool outOfOrder,
        int threads,
        Func<string, string>? edit = null,
        Action<Sim>? systems = null
    ) => New(DataOf(edit), count, outOfOrder, threads, systems);

    /// <summary>As <see cref="New(int, bool, int, Func{string, string}?, Action{Sim}?)"/>, from <paramref name="data"/>, <see cref="DataOf"/>'s.</summary>
    /// <param name="data">The data, its units' types <c>grunt</c> and <c>brute</c> with the traits a to h.</param>
    /// <param name="count">How many units.</param>
    /// <param name="outOfOrder">Whether 1 % of them are deleted.</param>
    /// <param name="threads">The sim's threads.</param>
    /// <param name="systems">A game's systems to add, before its first tick.</param>
    public static Sim New(GameData data, int count, bool outOfOrder, int threads, Action<Sim>? systems = null)
    {
        var start = SimStart
            .Empty.Spawn(data.Find<UnitEntry>("grunt"), count / 2)
            .Spawn(data.Find<UnitEntry>("brute"), count - (count / 2));
        var sim = new Sim(1, data, start, threads);
        systems?.Invoke(sim);
        sim.Step();
        Randomize(sim, data);
        sim.Step();
        sim.Step();
        sim.Step(); // the tick after the values moved them all has left the events the save would list
        if (outOfOrder)
            DeleteSome(sim);
        return sim;
    }

    /// <summary>
    /// The data <see cref="New(int, bool, int, Func{string, string}?, Action{Sim}?)"/> builds from, <paramref name="edit"/>
    /// changing it first, read with <paramref name="definition"/>, this assembly's unless said.
    /// </summary>
    public static GameData DataOf(Func<string, string>? edit = null, GameDefinition? definition = null)
    {
        var load = GameData.Load(
            [("data.yaml", edit is null ? Data : edit(Data))],
            definition ?? LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        return load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
    }

    private static void Randomize(Sim sim, GameData data)
    {
        var random = new Random(1);
        foreach (var name in (string[])["a", "b", "c", "d", "e", "f", "g", "h"])
        {
            var stat = sim.Content.KeyOf(data.Stat(new StatKey(name, "value")));
            using var values = sim.World.Query().With<StatValue>(stat, Access.ReadWrite).Build();
            foreach (var chunk in values)
            {
                foreach (ref var value in chunk.Ints<StatValue>(0))
                    value = random.Next(0, 10_000);
            }
            // Within its period, as play keeps it: a whole rate's, b's, past it would be a state no play reaches, which
            // a load's rebuild gives its phase again and so refuses (decision 407).
            using var left = sim
                .World.Query()
                .With<StatAcc>(stat, Access.ReadWrite)
                .With<StatEvery>(stat, Access.Read)
                .Build();
            foreach (var chunk in left)
            {
                var every = chunk.Ints<StatEvery>(1);
                var acc = chunk.Ints<StatAcc>(0);
                for (var i = 0; i < acc.Length; i++)
                    acc[i] = random.Next(0, 20) % Math.Max(1, every[i]);
            }
        }
    }

    private static void DeleteSome(Sim sim)
    {
        var doomed = new List<Entity>();
        using (var query = sim.World.Query().With<SimId>(Access.Read).Build())
        {
            foreach (var chunk in query)
            {
                var entities = chunk.Entities;
                for (var i = 0; i < entities.Length; i += 100)
                    doomed.Add(entities[i]);
            }
        }
        foreach (var entity in doomed)
            sim.World.Delete(entity);
    }
}

/// <summary>
/// A save at 1M units, what stops the sim and what happens beside it (decisions 383 and 385), with rows in
/// <see cref="SimId"/> order and out of it. One scenario a process, under a memory cap. The peak is
/// <see cref="SavePeak"/>'s.
/// </summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Monitoring, iterationCount: 5)]
public class SaveBenchmarks
{
    private Sim _sim = null!; // set by [GlobalSetup] before any benchmark runs
    private string _path = "";

    [Params(1_000_000)]
    public int Count { get; set; }

    [Params(false, true)]
    public bool OutOfOrder { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _sim = SaveWorld.New(Count, OutOfOrder, threads: 1);
        _path = Path.Combine(Path.GetTempPath(), $"loum-save-{Environment.ProcessId}.sav");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _sim.Dispose();
        File.Delete(_path);
    }

    /// <summary>What stops the sim.</summary>
    [Benchmark]
    public void Capture()
    {
        using var capture = _sim.Capture();
    }

    /// <summary>The same walk, pointed at a hash.</summary>
    [Benchmark]
    public ulong Checksum() => _sim.Checksum();

    /// <summary>The whole save, the sim waiting for none of the write in play.</summary>
    [Benchmark]
    public void CaptureAndWrite()
    {
        using var capture = _sim.Capture();
        capture.WriteAsync(_path).GetAwaiter().GetResult();
    }

    /// <summary>Its header, what a load's menu reads.</summary>
    [Benchmark]
    public long ReadInfo()
    {
        if (!File.Exists(_path))
            CaptureAndWrite();
        return SaveInfo.Read(_path).Tick;
    }
}

/// <summary>
/// What a save costs in memory (decisions 383 and 401), one run in its process: <c>save-peak 1000000 false</c>,
/// under <c>systemd-run --user --scope -q -p MemoryMax=...</c>. Linux: it reads the kernel's peak of the process's
/// resident memory, reset once the sim is built.
/// </summary>
internal static class SavePeak
{
    public static int Run(int count, bool outOfOrder, TextWriter output)
    {
        using var sim = SaveWorld.New(count, outOfOrder, threads: 1);
        var path = Path.Combine(Path.GetTempPath(), $"loum-peak-{Environment.ProcessId}.sav");
        File.WriteAllText("/proc/self/clear_refs", "5");
        var built = Resident("VmRSS");
        var clock = Stopwatch.StartNew();
        var capture = sim.Capture();
        var stopped = clock.Elapsed;
        var captured = Resident("VmHWM");
        clock.Restart();
        capture.WriteAsync(path).GetAwaiter().GetResult();
        var written = clock.Elapsed;
        var peak = Resident("VmHWM");
        capture.Dispose();
        var length = new FileInfo(path).Length;
        File.Delete(path);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{count} units, out of order {outOfOrder}: capture {stopped.TotalMilliseconds:F1} ms, compress and write {written.TotalMilliseconds:F1} ms, file {length / 1048576.0:F1} MB; resident built {built / 1024.0:F0} MB, after the capture +{(captured - built) / 1024.0:F0} MB, peak of the write +{(peak - built) / 1024.0:F0} MB"
            )
        );
        return 0;
    }

    /// <summary>
    /// What a save costs with many targets of one sparse component (decision 403), each needing a query of its own:
    /// <c>save-targets 225000</c>, a thousand units pairing on them in turn, each target an entity with a <see cref="SimId"/>.
    /// What noting a target costs a set, too, a first pair of a new one and a set of one known.
    /// </summary>
    public static int RunTargets(int targets, TextWriter output)
    {
        using var sim = SaveWorld.New(1_000, outOfOrder: false, threads: 1);
        var holders = new List<Entity>();
        using (var query = sim.World.Query().With<SimId>(Access.Read).Build())
        {
            foreach (var chunk in query)
                holders.AddRange(chunk.Entities.ToArray());
        }
        var made = new Entity[targets];
        for (var i = 0; i < targets; i++)
        {
            made[i] = sim.World.CreateEntity();
            sim.World.Set(made[i], new SimId(2_000_000L + i));
            sim.World.Set(holders[i % holders.Count], made[i], new Stacks { Count = 1 });
        }
        var asked = Math.Min(1_000, targets);
        var known = Stopwatch.StartNew();
        for (var i = 0; i < asked; i++)
            sim.World.Set(holders[i % holders.Count], made[i], new Stacks { Count = 2 });
        var knownSet = known.Elapsed;
        var fresh = new Entity[asked];
        for (var i = 0; i < asked; i++)
        {
            fresh[i] = sim.World.CreateEntity();
            sim.World.Set(fresh[i], new SimId(4_000_000L + i));
        }
        var first = Stopwatch.StartNew();
        for (var i = 0; i < asked; i++)
            sim.World.Set(holders[i % holders.Count], fresh[i], new Stacks { Count = 1 });
        var firstSet = first.Elapsed;

        var path = Path.Combine(Path.GetTempPath(), $"loum-targets-{Environment.ProcessId}.sav");
        File.WriteAllText("/proc/self/clear_refs", "5");
        var built = Resident("VmRSS");
        var clock = Stopwatch.StartNew();
        var capture = sim.Capture();
        var stopped = clock.Elapsed;
        var captured = Resident("VmHWM");
        clock.Restart();
        capture.WriteAsync(path).GetAwaiter().GetResult();
        var written = clock.Elapsed;
        var peak = Resident("VmHWM");
        capture.Dispose();
        clock.Restart();
        _ = sim.Checksum();
        var checksum = clock.Elapsed;
        clock.Restart();
        var again = sim.Capture();
        var secondStop = clock.Elapsed;
        again.Dispose();
        var head = new byte[24];
        using (var file = File.OpenRead(path))
            file.ReadExactly(head);
        var length = new FileInfo(path).Length;
        File.Delete(path);
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{targets} targets: capture {stopped.TotalMilliseconds:F1} ms, again {secondStop.TotalMilliseconds:F1} ms, checksum {checksum.TotalMilliseconds:F1} ms, compress and write {written.TotalMilliseconds:F1} ms, header {BitConverter.ToInt64(head, 16)} bytes, file {length / 1048576.0:F1} MB; resident built {built / 1024.0:F0} MB, after the capture +{(captured - built) / 1024.0:F0} MB, peak of the write +{(peak - built) / 1024.0:F0} MB; a set of a new target {firstSet.TotalMicroseconds / asked:F2} us, of a known one {knownSet.TotalMicroseconds / asked:F2} us"
            )
        );
        return 0;
    }

    /// <summary>
    /// Writes the save a load is measured on, <c>load-save 1000000 false a.sav</c>: in a process of its own, so the load's
    /// process holds nothing of the sim it was taken from.
    /// </summary>
    public static int SaveForLoad(int count, bool outOfOrder, string path, TextWriter output) =>
        SaveForLoad(count, outOfOrder, path, LoadCase.Plain, output);

    /// <summary>
    /// As <see cref="SaveForLoad(int, bool, string, TextWriter)"/>, its units changed in play as <paramref name="shape"/>
    /// says (#94): <c>load-save 1000000 false a.sav all</c>, then <c>load-peak a.sav all</c>.
    /// </summary>
    public static int SaveForLoad(int count, bool outOfOrder, string path, LoadCase shape, TextWriter output)
    {
        using var saved = SaveWorld.New(count, outOfOrder, threads: 1);
        if (shape is LoadCase.All or LoadCase.Half)
            Mark(saved, every: shape == LoadCase.All ? 1 : 2, static (sim, unit, _) => sim.World.Add<Marked>(unit));
        if (shape == LoadCase.Named)
        {
            Mark(saved, every: 2, static (sim, unit, first) => sim.World.Set(unit, first, new NeedValue { Value = 1 }));
        }
        using var capture = saved.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{count} units, out of order {outOfOrder}, {shape}: {new FileInfo(path).Length / 1048576.0:F1} MB at {path}"
            )
        );
        return 0;
    }

    // What one unit in `every` gained in play, by their place in their tables: `change` given the sim, the unit, and the
    // first unit of all.
    private static void Mark(Sim sim, int every, Action<Sim, Entity, Entity> change)
    {
        var marked = new List<Entity>();
        using (var query = sim.World.Query().With<SimId>(Access.Read).Build())
        {
            foreach (var chunk in query)
            {
                var entities = chunk.Entities;
                for (var i = 0; i < entities.Length; i += every)
                    marked.Add(entities[i]);
            }
        }
        foreach (var entity in marked)
            change(sim, entity, marked[0]);
    }

    /// <summary>
    /// What a load costs (decision 383, #83's s4b): <c>load-peak a.sav</c>, one run in its process, under a memory cap,
    /// the save written by <see cref="SaveForLoad(int, bool, string, TextWriter)"/>. Its time, and the kernel's peak of
    /// resident memory over what the process held before it; then its rebuild and its checksum again on their own, the
    /// two passes of the load that aren't the file's, and its first tick.
    /// </summary>
    public static int RunLoad(string path, TextWriter output) => RunLoad(path, LoadCase.Plain, output);

    /// <summary>
    /// As <see cref="RunLoad(string, TextWriter)"/>, for a save written with <paramref name="shape"/>
    /// (<c>load-peak a.sav all</c>): for <see cref="LoadCase.Lost"/>, the grunts' template gives <see cref="Marked"/>
    /// before any unit spawns, which none of the saved grunts holds.
    /// </summary>
    public static int RunLoad(string path, LoadCase shape, TextWriter output)
    {
        var data = SaveWorld.DataOf(
            shape == LoadCase.Edited
                ? static text => text.Replace("    a: {", "    aa: {}\n    a: {", StringComparison.Ordinal)
                : null
        );
        var grunt = data.Find<UnitEntry>("grunt");
        Action<Sim> systems =
            shape == LoadCase.Lost ? sim => sim.World.Add<Marked>(sim.Content.PrefabOf(grunt)) : static _ => { };
        var check = shape == LoadCase.Edited ? SaveCheck.Tolerant : SaveCheck.Strict;
        File.WriteAllText("/proc/self/clear_refs", "5");
        var before = Resident("VmRSS");
        var clock = Stopwatch.StartNew();
        var load = Sim.Load(path, data, check, systems, threads: 1);
        var loading = clock.Elapsed;
        var peak = Resident("VmHWM");
        var after = Resident("VmRSS");
        using var sim = load.Sim ?? throw new InvalidOperationException($"Refused: {load.Refusal}");
        if (shape == LoadCase.Edited)
        {
            var bits = load.Report.AsValueEnumerable().Count(static n => n.Item == LoadItem.Bit);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{load.Report.Count} notes, {bits} of bits"));
        }
        var estimate = SaveLoader.LastNeeded; // decision 419's, what the load checked
        clock.Restart();
        sim.Rebuild();
        var rebuild = clock.Elapsed;
        clock.Restart();
        _ = sim.Checksum();
        var checksum = clock.Elapsed;
        clock.Restart();
        sim.Step();
        var tick = clock.Elapsed;
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{shape}: load {loading.TotalMilliseconds:F1} ms (a rebuild alone {rebuild.TotalMilliseconds:F1} ms, a checksum {checksum.TotalMilliseconds:F1} ms), first tick {tick.TotalMilliseconds:F1} ms; resident before {before / 1024.0:F0} MB, loaded +{(after - before) / 1024.0:F0} MB, peak +{(peak - before) / 1024.0:F0} MB; estimated {estimate / 1048576.0:F0} MB, {estimate / 1024.0 / (after - before):F2} of the growth"
            )
        );
        return 0;
    }

    /// <summary>
    /// What Flecs takes for an entity beyond its columns' values (decision 419's <c>SaveLoader.FlecsEntityBytes</c>):
    /// <c>entity-cost 1000000</c>, one run in its process, under a memory cap. The save benchmark's sim built with
    /// nothing spawned, then its two templates spawned half the count each in one call, as a load spawns a group: the
    /// growth of resident memory less the units' column bytes, over the units. Then as many entities made and deleted,
    /// as a load's dead references are.
    /// </summary>
    public static int RunEntityCost(int count, TextWriter output)
    {
        var data = SaveWorld.DataOf();
        using var sim = new Sim(1, data, SimStart.Empty, threads: 1);
        var templates = (Id<UnitEntry>[])[data.Find<UnitEntry>("grunt"), data.Find<UnitEntry>("brute")];
        var halves = (int[])[count / 2, count - (count / 2)];
        var made = new Entity[count];
        var ids = new SimId[count];
        for (var i = 0; i < count; i++)
            ids[i] = new SimId(i + 1L);
        var columns = 0L;
        for (var t = 0; t < templates.Length; t++)
            columns += halves[t] * SaveLoader.UnitBytes(sim.World, sim.Content.PrefabOf(templates[t]));
        made.AsSpan().Fill(Entity.None); // touched, so their pages count before
        var before = Resident("VmRSS");
        var at = 0;
        for (var t = 0; t < templates.Length; t++)
        {
            sim.World.Spawn(sim.Content.PrefabOf(templates[t]), made.AsSpan(at, halves[t]), ids.AsSpan(at, halves[t]));
            at += halves[t];
        }
        var spawned = Resident("VmRSS");
        var dead = new Entity[count];
        dead.AsSpan().Fill(Entity.None);
        var beforeDead = Resident("VmRSS");
        for (var i = 0; i < count; i++)
            dead[i] = sim.World.CreateEntity();
        foreach (var entity in dead)
            sim.World.Delete(entity);
        var afterDead = Resident("VmRSS");
        var growth = (spawned - before) * 1024.0;
        output.WriteLine(
            string.Create(
                CultureInfo.InvariantCulture,
                $"{count} units: resident +{growth / 1048576.0:F1} MB, columns {columns / 1048576.0:F1} MB ({(double)columns / count:F1} bytes a unit), Flecs {(growth - columns) / count:F1} bytes a unit; {count} dead +{(afterDead - beforeDead) / 1024.0:F1} MB, {(afterDead - beforeDead) * 1024.0 / count:F1} bytes each"
            )
        );
        return 0;
    }

    /// <summary>A line of the kernel's status of this process, in KB, Linux only: <c>VmRSS</c> or <c>VmHWM</c>.</summary>
    internal static long Resident(string line)
    {
        foreach (var text in File.ReadLines("/proc/self/status"))
        {
            if (text.StartsWith(line, StringComparison.Ordinal))
            {
                return long.Parse(
                    text.AsSpan(line.Length + 1, text.Length - line.Length - 4),
                    NumberStyles.AllowLeadingWhite,
                    CultureInfo.InvariantCulture
                );
            }
        }
        throw new InvalidOperationException($"The kernel says no {line}.");
    }
}

/// <summary>How a load benchmark's units changed in play (#94), each change a table of their own a load builds.</summary>
internal enum LoadCase
{
    /// <summary>None changed: every unit in its template's table.</summary>
    Plain,

    /// <summary>Every unit gained <see cref="Marked"/>.</summary>
    All,

    /// <summary>One unit in two gained <see cref="Marked"/>.</summary>
    Half,

    /// <summary>The grunts' template gives <see cref="Marked"/> at the load, and none of them holds it: half the units lost it.</summary>
    Lost,

    /// <summary>One unit in two gained a <see cref="NeedValue"/> pair on the first unit: its group names a unit, so a load spawns it from its template and moves it.</summary>
    Named,

    /// <summary>
    /// None changed, saved as <see cref="Plain"/>; loaded tolerant on data with a trait inserted before every other, so
    /// every unit's every bit moves by its name (s5a, decision 378): <c>load-peak a.sav edited</c>.
    /// </summary>
    Edited,
}

/// <summary>A tag a unit gains in play, for <see cref="LoadCase"/>.</summary>
[Tag]
public struct Marked;
