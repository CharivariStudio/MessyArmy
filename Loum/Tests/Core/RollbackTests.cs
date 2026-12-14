using Loum.Authoring;
using Loum.Benchmarks;
using Loum.Core;
using Loum.TestGame;

namespace Loum.Tests.Core;

/// <summary>
/// The rollback benchmark's capture, restore and replay (#405) at 1k units, its numbers not asserted: a restore gives
/// the capture's checksum and each replayed tick the first run's, and a replay that parts from it is caught.
/// </summary>
public sealed class RollbackTests
{
    private const int Units = 1_000;

    private static readonly GameData Data = Load();

    private static GameData Load()
    {
        var load = GameData.Load(
            [("beasts.yaml", AssigningTests.Text)],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        return load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
    }

    // 1k diggers trotting, 20 ticks in, captured and run on.
    private static Rollback Start()
    {
        using var sim = new Sim(1, Data, SimStart.Empty.Spawn(Data.Find<BeastEntry>("digger"), Units), threads: 1);
        Rollback.AddSystems(sim);
        sim.Step();
        Rollback.TrotAll(sim);
        while (sim.Tick < 20)
            sim.Step();
        return new Rollback(sim, Data, threads: 1, Units);
    }

    [Fact]
    public void A_restored_sim_replays_every_tick_to_the_first_runs_checksum()
    {
        var rollback = Start();

        using var restored = rollback.Restore();
        rollback.Check(restored);
        for (var t = 0; t < Rollback.Ticks; t++)
        {
            rollback.Replay(restored);
            rollback.Check(restored);
        }

        Assert.Equal(rollback.Tick + Rollback.Ticks, restored.Tick);
        Assert.True(restored.World.Has<DigJob>(restored.SpawnSystem.Find(new SimId(1)))); // the first command replayed
    }

    [Fact]
    public void A_replay_without_its_commands_parts_from_the_first_run()
    {
        var rollback = Start();

        using var restored = rollback.Restore();
        restored.Step();

        var parted = Assert.Throws<InvalidOperationException>(() => rollback.Check(restored));
        Assert.Contains("parts from the first run", parted.Message, StringComparison.Ordinal);
    }
}
