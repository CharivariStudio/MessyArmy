using System.Globalization;
using System.Runtime.CompilerServices;
using Loum.Authoring;
using Loum.Core;
using Loum.TestGame;

namespace Loum.Tests.Save;

/// <summary>
/// Decision 384's checked-in values: the test game's run, its checksum every 100 ticks, the same at 1 thread and at 4,
/// and the same as <c>Snapshots/Checksums.verified.txt</c> on every build and OS <c>dotnet test</c> runs on. A rule changed
/// on purpose writes a <c>.received</c> file beside it, to read and rename.
/// </summary>
public sealed class ChecksumTests
{
    private static readonly string Assets = Path.Combine(Path.GetTempPath(), "loum-no-assets"); // never written

    private static readonly GameData Data = GameData
        .Load([("beasts.yaml", Beasts.Text)], Loum.TestGame.LoumGame.Definition, Assets)
        .Data!; // !: the game's data has no error

    private const int Ticks = 1_200;
    private const int Every = 100;

    // A sim of the test game: both clans' beasts and its systems, split from 2 rows a worker, so 4 threads split.
    private static Sim Started(int threads)
    {
        var start = SimStart.Empty.Spawn(Data.Find<BeastEntry>("cub"), 12).Spawn(Data.Find<BeastEntry>("pup"), 4);
        var sim = new Sim(1, Data, start, threads, rowsPerWorker: 2);
        Beasts.AddSystems(sim, Data);
        return sim;
    }

    // The run's lines, `700 0123456789abcdef`, as `run --checksums` writes them; `after` run after each tick.
    private static string[] Checksums(int threads, Action<Sim>? after = null)
    {
        using var sim = Started(threads);
        var lines = new List<string>();
        for (var tick = 1; tick <= Ticks; tick++)
        {
            sim.Step();
            after?.Invoke(sim);
            if (tick % Every == 0)
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"{tick} {sim.Checksum():x16}"));
        }
        Assert.True(threads == 1 || sim.SplitPasses > 0, "The run at 4 threads never split.");
        return [.. lines];
    }

    // The first tick where `actual` parts from `expected`, null when they're alike: each line starts with its tick.
    private static long? FirstDifference(IReadOnlyList<string> expected, IReadOnlyList<string> actual)
    {
        for (var i = 0; i < Math.Max(expected.Count, actual.Count); i++)
        {
            var line = i < expected.Count ? expected[i] : actual[i];
            if (i >= expected.Count || i >= actual.Count || expected[i] != actual[i])
                return long.Parse(line[..line.IndexOf(' ', StringComparison.Ordinal)], CultureInfo.InvariantCulture);
        }
        return null;
    }

    /// <summary>
    /// What's wrong, said: the runs at 1 and 4 threads parting, or both parting from <paramref name="verified"/>, with
    /// where it starts and how to look (saves of this build at that tick, written to <paramref name="folder"/>); null
    /// when all three agree, or when there's no <paramref name="verified"/> yet.
    /// </summary>
    private static string? Failure(
        IReadOnlyList<string>? verified,
        IReadOnlyList<string> one,
        IReadOnlyList<string> four,
        Func<string> folder,
        Action<Sim>? after = null
    )
    {
        if (FirstDifference(one, four) is { } apart)
        {
            return $"First different at tick {apart}, at 4 threads against 1. To look: {Saves(apart, folder(), after, 1, 4)}";
        }
        if (verified is not null && FirstDifference(verified, one) is { } changed)
        {
            return $"First different at tick {changed}, at 1 and 4 threads, from Checksums.verified.txt. To look: {Saves(changed, folder(), after, 1)}, "
                + "against a save at that tick from the commit that wrote Checksums.verified.txt. "
                + "If the rules changed on purpose, read Checksums.received.txt, beside it, and rename it to .verified.";
        }
        return null;
    }

    // Saves of this build's runs at `tick`, one per thread count, and the command that dumps them.
    private static string Saves(long tick, string folder, Action<Sim>? after, params int[] threads)
    {
        var paths = new List<string>();
        foreach (var count in threads)
        {
            using var sim = Started(count);
            while (sim.Tick < tick)
            {
                sim.Step();
                after?.Invoke(sim);
            }
            var path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{count}-thread.sav"));
            using (var capture = sim.Capture())
                capture.WriteAsync(path, CancellationToken.None).GetAwaiter().GetResult(); // on the sim's thread
            paths.Add(path);
        }
        return $"compare `dotnet run --project Messy/Cli -- save dump <file>` of {paths.AsValueEnumerable().JoinToString(" and ")}";
    }

    private static string[]? Verified([CallerFilePath] string source = "")
    {
        var path = Path.Combine(Path.GetDirectoryName(source)!, "..", "Snapshots", "Checksums.verified.txt");
        return File.Exists(path)
            ? [.. File.ReadAllLines(path).AsValueEnumerable().Where(static l => l.Length > 0)]
            : null;
    }

    [Fact]
    public async Task The_test_game_gives_its_checked_in_checksums_at_1_and_4_threads()
    {
        var one = Checksums(threads: 1);
        var four = Checksums(threads: 4);
        Assert.Equal(Ticks / Every, one.Length);

        var failure = Failure(
            Verified(),
            one,
            four,
            static () => Directory.CreateTempSubdirectory("loum-checksums-").FullName
        );
        if (failure is not null && FirstDifference(one, four) is not null)
            Assert.Fail(failure); // the builds' own disagreement: no .received to accept
        try
        {
            await Verify(string.Join('\n', one)).UseFileName("Checksums");
        }
        catch (Exception) when (failure is not null)
        {
            Assert.Fail(failure); // Verify wrote Checksums.received.txt; this says where it starts
        }
    }

    // ---------- each way it fails, shown

    // A rule changed at one tick: after tick 650, every nest holds an egg more. Not a system: one more would change the
    // checksum from the first tick, its stream among what a save holds.
    private static void Steals(Sim sim)
    {
        if (sim.Tick != 650)
            return;
        using var nests = NestsQuery.Build(sim.World);
        foreach (var chunk in nests.Chunks)
        {
            foreach (ref var nest in chunk.Nest)
                nest.Eggs++;
        }
    }

    [Fact]
    public void An_egg_more_after_tick_650_parts_from_the_checked_in_checksums_at_700_with_a_save_to_look_at()
    {
        var folder = Directory.CreateTempSubdirectory("loum-checksums-");
        try
        {
            var one = Checksums(threads: 1, Steals);
            var four = Checksums(threads: 4, Steals);

            var failure = Failure(Verified(), one, four, () => folder.FullName, Steals);

            Assert.NotNull(failure);
            Assert.StartsWith(
                "First different at tick 700, at 1 and 4 threads, from Checksums.verified.txt.",
                failure,
                StringComparison.Ordinal
            );
            var save = Path.Combine(folder.FullName, "1-thread.sav");
            Assert.Contains(save, failure, StringComparison.Ordinal);
            Assert.Equal(700, SaveInfo.Read(save).Tick);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Runs_parting_at_4_threads_say_the_tick_and_save_both()
    {
        var folder = Directory.CreateTempSubdirectory("loum-checksums-");
        try
        {
            var one = Checksums(threads: 1);
            string[] four = [.. one[..2], "300 0000000000000000", .. one[3..]];

            var failure = Failure(Verified(), one, four, () => folder.FullName);

            Assert.NotNull(failure);
            Assert.StartsWith(
                "First different at tick 300, at 4 threads against 1.",
                failure,
                StringComparison.Ordinal
            );
            Assert.Equal(300, SaveInfo.Read(Path.Combine(folder.FullName, "1-thread.sav")).Tick);
            Assert.Equal(300, SaveInfo.Read(Path.Combine(folder.FullName, "4-thread.sav")).Tick);
            Assert.Null(Failure(Verified(), one, one, () => throw new InvalidOperationException("no save when alike")));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_sim_or_a_load_given_fewer_than_one_row_a_worker_is_refused()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(static () =>
            new Sim(1, Data, SimStart.Empty, threads: 4, rowsPerWorker: 0)
        );
        Assert.Equal("rowsPerWorker", error.ParamName);
        error = Assert.Throws<ArgumentOutOfRangeException>(static () =>
            Sim.Load("never-opened.sav", Data, SaveCheck.Strict, static _ => { }, threads: 4, rowsPerWorker: 0)
        );
        Assert.Equal("rowsPerWorker", error.ParamName);
    }

    [Fact]
    public void A_sim_says_how_many_passes_split_none_at_the_default_rows_for_a_small_world()
    {
        using var split = Started(threads: 4);
        using var whole = new Sim(1, Data, SimStart.Empty.Spawn(Data.Find<BeastEntry>("cub"), 12), threads: 4);
        split.Step();
        whole.Step();

        Assert.True(split.SplitPasses > 0);
        Assert.Equal(0, whole.SplitPasses);
        Assert.Equal(2_048, Sim.DefaultRowsPerWorker);
    }

    [Fact]
    public void Runs_of_different_lengths_part_at_the_first_tick_only_one_has()
    {
        Assert.Equal(200, FirstDifference(["100 a"], ["100 a", "200 b"]));
        Assert.Equal(200, FirstDifference(["100 a", "200 b"], ["100 a"]));
        Assert.Null(FirstDifference(["100 a"], ["100 a"]));
    }
}
