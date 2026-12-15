using Loum.Presentation;
using Loum.TestSupport;
using Messy.Content;
using Messy.Game;
using Messy.Game.Commands;
using Messy.Tests.Game;

namespace Messy.Tests.Presenter;

/// <summary>
/// Every command of Messy's catalogue leaves the session's pending orders the frame its tick runs, listed in the
/// snapshot's <c>Ran</c>, refused or not, in both modes (#407): no kind's order stays pending for good, a sequence
/// the sim skipped (the plan's red team).
/// </summary>
public sealed class PendingCommandsTests
{
    /// <summary>Both modes.</summary>
    public static TheoryData<SimThread> Threads => [SimThread.Caller, SimThread.Worker];

    [Theory]
    [MemberData(nameof(Threads))]
    public void Every_command_of_Messy_s_catalogue_leaves_pending_the_frame_its_tick_runs(SimThread thread)
    {
        var data = BakedContent.Data;
        var game = MessyGame.New(data, 1, Factions.Goblin, Factions.Orc);
        var (x, y) = ConstructionTests.NearestFreeForWarehouse(game.Map);
        using var session = new SimSession(game.Sim, inputDelay: 2, thread: thread);
        if (thread == SimThread.Worker)
            session.Paused = true;
        var snapshot = session.Snapshot;
        var unit = snapshot.IdOf(0);
        var at = snapshot.Component<Position>().Current(0);

        long[] sent =
        [
            session.Send(new MoveUnit(unit, at)),
            session.Send(SetTerrain.Of(data, Terrains.Grass, 0, 0, 1, 1)),
            session.Send(PlaceBuilding.Of(data, Buildings.Warehouse, x, y)),
            session.Send(new AssignBuilder(unit, unit)), // refused: a unit is no site
            session.Send(new RemoveBuilding(unit)), // refused: a unit is no building
        ];
        var pending = Count(session);
        var ran = new List<long>();
        var frames = new List<int>();
        for (var frame = 0; frame < 3; frame++)
        {
            session.Step(1);
            SimWorkerKit.Settle(session); // nothing to wait for on the caller's thread
            ran.AddRange(snapshot.Ran.ToArray());
            frames.Add(Count(session));
        }

        var names = new List<string>();
        foreach (var command in Messy.Game.LoumCommands.Catalogue.Commands)
            names.Add(command.Name);
        names.Sort(StringComparer.Ordinal);
        // A command added to Messy's catalogue is sent above too.
        Assert.Equal(["assign_builder", "move_unit", "place_building", "remove_building", "set_terrain"], names);
        Assert.Equal(5, pending);
        Assert.Equal([5, 5, 0], frames); // run on tick 3, the delay's 2 after the next
        Assert.Equal(sent, ran);
        Assert.True(
            snapshot.Rejected(sent[3], out BuilderRefusal _) && snapshot.Rejected(sent[4], out RemoveRefusal _)
        );
    }

    // Every kind's pending orders.
    private static int Count(SimSession session) =>
        session.Pending<MoveUnit>().Length
        + session.Pending<SetTerrain>().Length
        + session.Pending<PlaceBuilding>().Length
        + session.Pending<AssignBuilder>().Length
        + session.Pending<RemoveBuilding>().Length;
}
