using System.Diagnostics;
using System.Globalization;
using Loum.Authoring;
using Loum.Core;

namespace Loum.Benchmarks;

/// <summary>
/// What a rollback costs through a save in memory (decision 517, #405): <c>rollback 100000 [threads]</c>, one run in its
/// process, in Release, under a memory cap, Linux only, as it reads the kernel's resident memory as
/// <see cref="SavePeak"/> does. The save benchmark's sim with the test game's <see cref="Rollback"/> systems, 20 ticks
/// run first; then, each <see cref="Runs"/> times after <see cref="WarmUps"/> not counted, its median
/// and its worst: the capture and its write to memory; the restore, its save opened and loaded into a new sim, and the
/// parts of the load apart; the replay of 1, 3 and 6 ticks, a command each; the old sim's dispose; and a floor for a
/// native restore, a copy of the save's rows' raw bytes. Every restore and replayed tick is checked against the first
/// run's checksums, outside the times; the restored sim's resident memory is measured on the first restore.
/// </summary>
internal static class RollbackReport
{
    private const int Runs = 20;
    private const int WarmUps = 2;
    private const int Before = 20;

    // The save sim's data with the test game's jobs, the layers its Jobs name.
    private const string Jobs = """

        jobs: { layers: [ urge, task ], types: { dig: { layer: task }, haul: { layer: task }, rest: { layer: urge } } }
        """;

    /// <summary>
    /// Measures a rollback at <paramref name="units"/> units on <paramref name="threads"/> threads, 0 for the sim's
    /// default, and prints each part's median and worst to <paramref name="output"/>.
    /// </summary>
    public static int Run(int units, int threads, TextWriter output)
    {
        var data = SaveWorld.DataOf(
            static text => text + Jobs,
            GameDefinition.Combine(LoumGame.Definition, TestGame.LoumGame.Definition)
        );
        var sim = SaveWorld.New(data, units, outOfOrder: false, threads, Rollback.AddSystems);
        Rollback.TrotAll(sim);
        while (sim.Tick < Before)
            sim.Step();
        var rollback = new Rollback(sim, data, threads, units);

        // Memory first, on the first restore, before anything else freed leaves room to reuse.
        File.WriteAllText("/proc/self/clear_refs", "5");
        var resident = SavePeak.Resident("VmRSS");
        var first = rollback.Restore();
        var grown = SavePeak.Resident("VmRSS") - resident;
        var peak = SavePeak.Resident("VmHWM") - resident;
        rollback.Check(first);
        first.Dispose();

        var capture = new double[Runs];
        var write = new double[Runs];
        using var stream = new MemoryStream();
        for (var run = -WarmUps; run < Runs; run++)
        {
            var clock = Stopwatch.GetTimestamp();
            var save = sim.Capture();
            var captured = Stopwatch.GetElapsedTime(clock);
            stream.SetLength(0);
            clock = Stopwatch.GetTimestamp();
            save.Write(stream);
            var written = Stopwatch.GetElapsedTime(clock);
            save.Dispose();
            if (run >= 0)
            {
                capture[run] = captured.TotalMilliseconds;
                write[run] = written.TotalMilliseconds;
            }
        }
        sim.Dispose();

        var open = new double[Runs];
        var load = new double[Runs];
        var replay = new double[Rollback.Ticks][];
        for (var t = 0; t < Rollback.Ticks; t++)
            replay[t] = new double[Runs];
        var rebuild = new double[Runs];
        var checksum = new double[Runs];
        var dispose = new double[Runs];
        for (var run = -WarmUps; run < Runs; run++)
        {
            var clock = Stopwatch.GetTimestamp();
            var file = rollback.Open();
            var opened = Stopwatch.GetElapsedTime(clock);
            clock = Stopwatch.GetTimestamp();
            var restored = rollback.Load(file);
            var loaded = Stopwatch.GetElapsedTime(clock);
            file.Dispose();
            rollback.Check(restored);
            var ticks = new TimeSpan[Rollback.Ticks];
            for (var t = 0; t < Rollback.Ticks; t++)
            {
                clock = Stopwatch.GetTimestamp();
                rollback.Replay(restored);
                ticks[t] = Stopwatch.GetElapsedTime(clock);
                rollback.Check(restored);
            }
            // The load's last two passes again on their own, as load-peak gives them, on the sim 6 ticks on, its caches
            // warmer than inside the load: the checks above passed first.
            clock = Stopwatch.GetTimestamp();
            restored.Rebuild();
            var rebuilt = Stopwatch.GetElapsedTime(clock);
            clock = Stopwatch.GetTimestamp();
            _ = restored.Checksum();
            var summed = Stopwatch.GetElapsedTime(clock);
            clock = Stopwatch.GetTimestamp();
            restored.Dispose();
            var disposed = Stopwatch.GetElapsedTime(clock);
            if (run < 0)
                continue;
            open[run] = opened.TotalMilliseconds;
            load[run] = loaded.TotalMilliseconds;
            for (var t = 0; t < Rollback.Ticks; t++)
                replay[t][run] = (t == 0 ? 0 : replay[t - 1][run]) + ticks[t].TotalMilliseconds;
            rebuild[run] = rebuilt.TotalMilliseconds;
            checksum[run] = summed.TotalMilliseconds;
            dispose[run] = disposed.TotalMilliseconds;
        }

        // The rest of the load's parts: the sim built empty with its systems, and the whole file's checksum.
        var build = new double[Runs];
        var verify = new double[Runs];
        long rowBytes;
        using (var file = rollback.Open())
            rowBytes = SaveFile.RowBytes(file.Header);
        for (var run = -WarmUps; run < Runs; run++)
        {
            var clock = Stopwatch.GetTimestamp();
            var empty = new Sim(1, data, SimStart.Empty, threads);
            Rollback.AddSystems(empty);
            var built = Stopwatch.GetElapsedTime(clock);
            empty.Dispose();
            using var file = rollback.Open();
            clock = Stopwatch.GetTimestamp();
            if (file.VerifyChecksum() is { } refused)
                throw new InvalidOperationException($"The rollback's save is refused: {refused}.");
            var verified = Stopwatch.GetElapsedTime(clock);
            if (run < 0)
                continue;
            build[run] = built.TotalMilliseconds;
            verify[run] = verified.TotalMilliseconds;
        }

        // The floor: the rows' raw bytes copied into a buffer allocated and touched beforehand.
        var from = new byte[rowBytes];
        new Random(1).NextBytes(from);
        var to = new byte[rowBytes];
        Array.Fill(to, (byte)1);
        var copy = new double[Runs];
        for (var run = -WarmUps; run < Runs; run++)
        {
            var clock = Stopwatch.GetTimestamp();
            from.AsSpan().CopyTo(to);
            var copied = Stopwatch.GetElapsedTime(clock);
            if (run >= 0)
                copy[run] = copied.TotalMilliseconds;
        }

        var restore = Sum(open, load);
        var rows = new double[Runs];
        for (var run = 0; run < Runs; run++)
            rows[run] = load[run] - build[run] - verify[run] - rebuild[run] - checksum[run];
        var fixedPart = Sum(capture, write, open, load, dispose);
        var invariant = CultureInfo.InvariantCulture;
        output.WriteLine(
            string.Create(
                invariant,
                $"{units} units, {(threads == 0 ? Workers.DefaultThreads : threads)} threads, captured at tick {rollback.Tick}, save {rollback.SaveLength / 1048576.0:F2} MB, rows {rowBytes / 1048576.0:F2} MB raw; {Runs} runs after {WarmUps}, median / worst in ms"
            )
        );
        Line(output, "capture", capture);
        Line(output, "write to memory", write);
        Line(output, "open", open);
        Line(output, "load", load);
        Line(output, "  sim built empty, its systems", build);
        Line(output, "  file's checksum", verify);
        Line(output, "  rebuild", rebuild);
        Line(output, "  checksum", checksum);
        Line(output, "  the rest: rows and the load's bookkeeping, by difference", rows);
        Line(output, "restore (open + load)", restore);
        Line(output, "dispose of a sim", dispose);
        foreach (var ticks in (int[])[1, 3, 6])
            Line(output, $"replay of {ticks}", replay[ticks - 1]);
        foreach (var ticks in (int[])[1, 3, 6])
            Line(output, $"R({ticks}): capture, write, restore, dispose, replay", Sum(fixedPart, replay[ticks - 1]));
        Line(output, "floor: rows' bytes copied", copy);
        foreach (var ticks in (int[])[1, 3, 6])
            Line(output, $"floor + replay of {ticks}", Sum(copy, replay[ticks - 1]));
        output.WriteLine(
            string.Create(
                invariant,
                $"restored sim resident +{grown / 1024.0:F1} MB, peak of its load +{peak / 1024.0:F1} MB"
            )
        );
        return 0;
    }

    // Each run's sum of the parts, run by run.
    private static double[] Sum(params double[][] parts)
    {
        var sum = new double[Runs];
        foreach (var part in parts)
        {
            for (var run = 0; run < Runs; run++)
                sum[run] += part[run];
        }
        return sum;
    }

    private static void Line(TextWriter output, string what, double[] runs)
    {
        double[] sorted = [.. runs];
        Array.Sort(sorted);
        var median = (sorted[(Runs / 2) - 1] + sorted[Runs / 2]) / 2;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{what, -56} {median, 9:F3} {sorted[^1], 9:F3}"));
    }
}
