using Loum.Authoring;
using Loum.Core;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Game;

/// <summary>
/// Decision 382's test on the real data: every <c>[Derived]</c> column kept, zeroed and rebuilt comes
/// back equal, no saved column moves, and the run goes on as it would have, at 1 and 4 threads
/// (Loum's <c>RebuildTests</c> reach every source of a modifier; the data here is what ships).
/// </summary>
public sealed class RebuildTests
{
    // Early ticks, then across the thresholds the data's needs cross within a minute.
    private static readonly int[] Checkpoints = [1, 2, 20, 200, 600, 900, 1_200];

    // A start picks two factions: each of these once.
    private static readonly (EntryKey<FactionEntry> First, EntryKey<FactionEntry> Second)[] Starts =
    [
        (Factions.Goblin, Factions.Orc),
        (Factions.Skeleton, Factions.Troll),
    ];

    private static Sim New((EntryKey<FactionEntry> First, EntryKey<FactionEntry> Second) picks, int threads)
    {
        var data = GameDataFileTests.Data;
        var factions = new HashSet<Id<FactionEntry>> { data.Id(picks.First), data.Id(picks.Second) };
        return SimColumns.NewSplit(1, data, MessyStart.Of(data, factions), threads, rowsPerWorker: 4);
    }

    private static void StepTo(Sim sim, int tick)
    {
        while (sim.Tick < tick)
            sim.Step();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Every_derived_column_comes_back_equal_and_no_saved_column_moves(int threads)
    {
        var held = false;
        foreach (var picks in Starts)
        {
            using var sim = New(picks, threads);

            foreach (var tick in Checkpoints)
            {
                StepTo(sim, tick);
                var before = SimColumns.Of(sim);
                held |= before
                    .Rows.AsValueEnumerable()
                    .Any(static row => row.Column == "OwnMods" && row.Values.AsSpan().IndexOfAnyExcept(0L) >= 0);
                SimColumns.ZeroDerived(sim);

                SimColumns.Rebuild(sim);

                SimColumns.Of(sim).RequireSame(before, $"rebuilt at tick {tick}");
            }
        }
        Assert.True(held); // a grant held at some checkpoint: the sums weren't all zeros
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_sim_rebuilt_goes_on_as_the_same_sim_never_rebuilt(int threads)
    {
        foreach (var picks in Starts)
        {
            using var rebuilt = New(picks, threads);
            using var left = New(picks, threads);

            foreach (var tick in Checkpoints)
            {
                StepTo(rebuilt, tick);
                StepTo(left, tick);
                SimColumns.Of(rebuilt).RequireSame(SimColumns.Of(left), $"at tick {tick}");
                SimColumns.ZeroDerived(rebuilt);
                SimColumns.Rebuild(rebuilt);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void A_new_sim_given_the_saved_columns_rebuilds_the_derived_ones_with_nothing_of_the_old_one(int threads)
    {
        foreach (var picks in Starts)
        {
            foreach (var tick in new[] { 1, 200, 1_200 })
            {
                using var running = New(picks, threads);
                StepTo(running, tick);
                using var loaded = New(picks, threads);
                var saved = SimColumns.Of(running, spent: true);

                saved.CopySavedTo(loaded);
                SimColumns.Rebuild(loaded);

                SimColumns.Of(loaded, spent: true).RequireSame(saved, $"loaded at tick {tick}");
            }
        }
    }
}
