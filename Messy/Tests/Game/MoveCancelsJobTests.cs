using Loum.Authoring;
using Loum.Core;
using Loum.TestGame;
using Messy.Game;

namespace Messy.Tests.Game;

/// <summary>
/// A player's move ends the unit's job (decision 512), the last order winning: <c>Walking</c>'s handler asks Loum's
/// <see cref="Assigning"/> to cancel whatever the unit holds, naming no job. Messy has no job of its own yet (#282's step
/// 2), so Loum's test game lends its <c>dig</c>, its component and system beside Messy's.
/// </summary>
public sealed class MoveCancelsJobTests
{
    // Messy's data with a walker and a sitter, and the test game's job.
    private const string Text = """
        sim: { ticks_per_second: 20 }
        start: { factions: 1 }
        map: { size: 8, sub_tiles: 5 }
        terrains:
          types:
            grass: { cost: { walk: 1 } }
            dirt: { cost: { walk: 2 } }
            water: { cost: {} }
            rock: { cost: {} }
        map_objects:
          types:
            tree: { traits: {} }
            boulder: { traits: {} }
        footprints:
          types:
            tree: { shapes: [ [ [ [-150, 0], [0, -150], [150, 0], [0, 150] ] ] ], rows: [ ".....", ".....", "..x..", ".....", "....." ] }
            boulder: { shapes: [ [ [ [-250, -250], [250, -250], [250, 250], [-250, 250] ] ] ], rows: [ ".....", ".xxx.", ".xxx.", ".xxx.", "....." ] }
        families: { types: { folk: { traits: {} } } }
        factions: { types: { band: { is: folk, recruits: { walker: 1, sitter: 1 }, traits: {} } } }
        units:
          traits: { placed: {} }
          types:
            walker: { is: band, traits: { mobile: { speed: 2.5 } } }
            sitter: { is: band, traits: {} }
        jobs: { types: { dig: {}, haul: {} } }
        """;

    private static GameData Load()
    {
        var folder = Directory.CreateTempSubdirectory("messy-jobs-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "messy.yaml"), Text);
            var load = GameData.LoadFolder(
                folder.FullName,
                GameDefinition.Combine(Messy.Game.LoumGame.Definition, Loum.TestGame.LoumGame.Definition),
                folder.FullName
            );
            return load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    // Messy's systems and the test game's job's, its events watched.
    private static (Sim Sim, Ended Ended, MovementTests.Look Look) New()
    {
        var data = Load();
        var sim = new Sim(
            1,
            data,
            MessyStart.Of(data, new HashSet<Id<FactionEntry>> { data.Find<FactionEntry>("band") }),
            1
        );
        MessySystems.Add(sim, data);
        sim.Add(static setup => new Digging(setup));
        Ended? ended = null;
        var dig = data.Find<JobEntry>("dig").AsRef;
        sim.Watch(setup => ended = new Ended(setup, dig));
        return (sim, ended!, MovementTests.Look.On(sim)); // !: Watch ran the factory
    }

    [Fact]
    public void A_move_cancels_the_units_job()
    {
        var (sim, ended, look) = New();
        using var _ = sim;
        var (walker, at) = (look.Units()[0].Id, look.Units()[0].At);
        var site = walker; // any id: what a job works on is its system's to check, dig's checking none
        sim.Send(0, new AssignDigger(walker, site));
        sim.Step();

        sim.Send(0, new MoveUnit(walker, at));
        sim.Step();

        Assert.Equal([new JobEnded(walker, ended.Dig, site, JobEnd.Cancelled)], ended.Seen);
    }

    [Fact]
    public void A_move_its_handler_refuses_keeps_the_job()
    {
        var (sim, ended, look) = New();
        using var _ = sim;
        var walker = look.Units()[0].Id;
        sim.Send(0, new AssignDigger(walker, walker));
        sim.Step();

        sim.Send(0, new MoveUnit(walker, new Position(-5_000, 1_000)));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 2, (int)MoveRefusal.OffMap)], look.Rejected);
        Assert.Empty(ended.Seen);
    }

    [Fact]
    public void A_move_the_walk_refuses_later_has_cancelled_the_job_all_the_same()
    {
        // The last order wins (decision 512): the handler cancels before the pass finds the sitter can't walk.
        var (sim, ended, look) = New();
        using var _ = sim;
        var walker = look.Units()[0].Id;
        var sitter = MovementTests.Ids(sim).AsValueEnumerable().Single(id => id != walker);
        sim.Send(0, new AssignDigger(sitter, walker));
        sim.Step();

        sim.Send(0, new MoveUnit(sitter, new Position(1_000, 1_000)));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 2, (int)MoveRefusal.NotMobile)], look.Rejected);
        Assert.Equal([new JobEnded(sitter, ended.Dig, walker, JobEnd.Cancelled)], ended.Seen);
    }

    [Fact]
    public void A_move_of_a_unit_with_no_job_ends_none_and_still_walks()
    {
        var (sim, ended, look) = New();
        using var _ = sim;
        var walker = look.Units()[0].Id;
        var to = new Position(4_500, 4_500);

        sim.Send(0, new MoveUnit(walker, to));
        sim.Step();

        Assert.Empty(ended.Seen);
        Assert.Empty(look.Rejected);
        Assert.Equal(to, look.Units()[0].Walk.Goal);
    }

    // Every job ended, as a presenter's watcher reads them.
    private sealed class Ended(WatchSetup setup, Ref<JobEntry> dig) : IWatcher
    {
        private readonly WatchReader<JobEnded> _ended = setup.Events<JobEnded>();

        public Ref<JobEntry> Dig { get; } = dig;

        public List<JobEnded> Seen { get; } = [];

        public void Watch(in Tick tick) => Seen.AddRange(_ended.Read());
    }
}
