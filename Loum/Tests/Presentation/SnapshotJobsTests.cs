using Loum.Authoring;
using Loum.Core;
using Loum.Presentation;
using Loum.TestGame;
using Loum.Tests.Core;
using Loum.Tests.Support;

namespace Loum.Tests.Presentation;

/// <summary>
/// What a presenter reads of the jobs (decision 512), as a client of the sim (decision 506): each unit's job in the
/// snapshot, its kind and its target's slot; the jobs started and ended in the frame's ticks, the moments; each unit's
/// traits, for the UI's filters; a job's kind as the bake's handle and its look. Building it allocates nothing.
/// </summary>
[Collection(AllocationGuardCollection.Name)]
public sealed class SnapshotJobsTests
{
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

    // Diggers 1 to `diggers`, then an idler.
    private static SimSession Session(int diggers = 3)
    {
        var sim = new Sim(
            1,
            Data,
            SimStart.Empty.Spawn(Data.Find<BeastEntry>("digger"), diggers).Spawn(Data.Find<BeastEntry>("idler"), 1),
            threads: 1
        );
        sim.Add(static setup => new Digging(setup));
        sim.Add(static setup => new Resting(setup));
        Loum.TestSupport.CommandLogKit.Reserve(sim, 10_000); // decision 414: the log grows by doubling, all logging allocates
        return new SimSession(sim);
    }

    // The test game's layers, `urge` above `task` (decision 513).
    private const int Urge = 0;
    private const int Task = 1;

    private static SimId Id(long value) => new(value);

    private static int Slot(SimSession session, long id)
    {
        for (var slot = 0; slot < session.Snapshot.Count; slot++)
        {
            if (session.Snapshot.IdOf(slot) == Id(id))
                return slot;
        }
        throw new InvalidOperationException($"No slot for {id}.");
    }

    [Fact]
    public void Each_units_job_is_in_the_snapshot_its_kind_and_its_targets_slot()
    {
        using var session = Session();
        var dig = session.Looks.JobKind(new EntryKey<JobEntry>("dig"));

        session.Send(new AssignDigger(Id(1), Id(3)));
        session.Step(1);
        var jobs = session.Snapshot.Jobs(Task);
        var digger = Slot(session, 1);

        Assert.True(jobs.Has(digger));
        Assert.Equal(new UnitJob(dig, Slot(session, 3)), jobs.Current(digger));
        Assert.False(jobs.Has(Slot(session, 2))); // an available one
        Assert.Equal([digger], jobs.Changed.ToArray());
    }

    [Fact]
    public void A_target_the_snapshot_holds_no_entity_of_has_no_slot_and_makes_none()
    {
        using var session = Session();
        var count = session.Snapshot.Count;

        session.Send(new AssignDigger(Id(1), Id(99)));
        session.Step(1);

        Assert.Equal(Snapshot.NoSlot, session.Snapshot.Jobs(Task).Current(Slot(session, 1)).Target);
        Assert.Equal(Snapshot.NoSlot, session.Snapshot.JobsStarted[0].Target);
        Assert.Equal(count, session.Snapshot.Count);
    }

    [Fact]
    public void A_job_ended_leaves_the_channel_and_says_so_in_its_changes()
    {
        using var session = Session();
        session.Send(new AssignDigger(Id(1), Id(3)));
        session.Step(1);

        session.Send(new Unassign(Id(1)));
        session.Step(1);
        var digger = Slot(session, 1);

        Assert.False(session.Snapshot.Jobs(Task).Has(digger));
        Assert.Equal([digger], session.Snapshot.Jobs(Task).Changed.ToArray());
    }

    [Fact]
    public void The_moments_are_the_frames_jobs_started_and_ended_in_order()
    {
        using var session = Session();
        var dig = session.Looks.JobKind(new EntryKey<JobEntry>("dig"));
        session.Send(new AssignDigger(Id(1), Id(3)));
        session.Step(1);
        var (one, three) = (Slot(session, 1), Slot(session, 3));
        var first = session.Snapshot.JobsStarted.ToArray();

        session.Send(new AssignDigger(Id(1), Id(2)));
        session.Step(1);
        session.Send(new Unassign(Id(1)));
        session.Step(2); // two ticks, one snapshot: the moments of both
        var started = session.Snapshot.JobsStarted.ToArray();
        var ended = session.Snapshot.JobsEnded.ToArray();
        session.Step(0);

        Assert.Equal([new JobMoment(one, dig, three, JobHow.Started, Task)], first);
        Assert.Empty(started); // the second assignment's frame was its own
        Assert.Equal([new JobMoment(one, dig, Slot(session, 2), JobHow.Cancelled, Task)], ended);
        Assert.True(session.Snapshot.JobsEnded.IsEmpty); // a frame that ran no tick has none
    }

    [Fact]
    public void A_replacement_is_an_end_then_a_start_in_one_frame()
    {
        using var session = Session();
        var dig = session.Looks.JobKind(new EntryKey<JobEntry>("dig"));
        session.Send(new AssignDigger(Id(1), Id(3)));
        session.Step(1);

        session.Send(new AssignDigger(Id(1), Id(2)));
        session.Step(1);
        var (one, two, three) = (Slot(session, 1), Slot(session, 2), Slot(session, 3));

        Assert.Equal([new JobMoment(one, dig, three, JobHow.Replaced, Task)], session.Snapshot.JobsEnded.ToArray());
        Assert.Equal([new JobMoment(one, dig, two, JobHow.Started, Task)], session.Snapshot.JobsStarted.ToArray());
    }

    [Fact]
    public void Each_units_traits_are_in_the_snapshot_a_jobs_grant_among_them()
    {
        using var session = Session();
        var traits = session.Snapshot.Traits;
        var strong = traits.Of(new EntryKey<TraitEntry>("strong"));
        var digging = traits.Of(new EntryKey<TraitEntry>("digging"));
        session.Step(1);
        var (digger, idler) = (Slot(session, 1), Slot(session, 4));
        var before = traits.Has(digger, digging);

        session.Send(new AssignDigger(Id(1), Id(3)));
        session.Step(1);

        Assert.True(traits.Has(digger, strong));
        Assert.False(traits.Has(idler, strong));
        Assert.False(before);
        Assert.True(traits.Has(digger, digging));
        Assert.Contains(digger, traits.Changed.ToArray());
        Assert.Equal(-1, traits.Of(new EntryKey<TraitEntry>("swift")));
    }

    [Fact]
    public void A_jobs_kind_is_named_by_the_bakes_handle_and_shows_its_look()
    {
        using var session = Session();

        var dig = session.Looks.JobKind(new EntryKey<JobEntry>("dig"));

        Assert.Equal(0, dig);
        Assert.Equal("jobs.dig", session.Looks.JobLook(dig).ToString());
        Assert.Equal(ContentLooks.None, session.Looks.JobKind(new EntryKey<JobEntry>("mine")));
        Assert.Throws<ArgumentOutOfRangeException>(() => session.Looks.JobLook(3));
    }

    [Fact]
    public void Each_units_job_on_each_layer_is_in_the_snapshot_with_which_is_active()
    {
        // Decision 513: "resting at den 3, then: dig 2", each layer its channel, the moments saying their layer.
        using var session = Session();
        var (dig, rest) = (
            session.Looks.JobKind(new EntryKey<JobEntry>("dig")),
            session.Looks.JobKind(new EntryKey<JobEntry>("rest"))
        );
        session.Send(new AssignDigger(Id(1), Id(2)));
        session.Send(new GoRest(Id(1), Id(3), 0));
        session.Step(1);
        var snapshot = session.Snapshot;
        var (one, two, three) = (Slot(session, 1), Slot(session, 2), Slot(session, 3));
        var resting = (snapshot.ActiveLayer(one), snapshot.Jobs(Urge).Current(one), snapshot.Jobs(Task).Current(one));
        var started = snapshot.JobsStarted.ToArray();

        session.Step(Resting.Restful); // rested: the dig active again

        Assert.Equal(2, snapshot.JobLayers);
        Assert.Equal((Urge, new UnitJob(rest, three), new UnitJob(dig, two)), resting);
        Assert.Equal(-1, snapshot.ActiveLayer(two)); // an available one
        Assert.Equal(
            [new JobMoment(one, dig, two, JobHow.Started, Task), new JobMoment(one, rest, three, JobHow.Started, Urge)],
            started
        );
        Assert.Equal(Task, snapshot.ActiveLayer(one));
        Assert.False(snapshot.Jobs(Urge).Has(one));
        Assert.Equal([new JobMoment(one, rest, three, JobHow.Completed, Urge)], snapshot.JobsEnded.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => snapshot.Jobs(2));
    }

    [Fact]
    public void Building_the_snapshot_with_jobs_coming_and_going_allocates_nothing()
    {
        using var session = Session(diggers: 200);
        _ = session.Snapshot.Traits; // made now, so its copy is grown below and measured with the rest
        // Every digger on a job and off it once, so every column and list has grown to the most it takes.
        for (var unit = 1; unit <= 200; unit++)
            session.Send(new AssignDigger(Id(unit), Id(1 + (unit % 7))));
        session.Step(1);
        for (var unit = 1; unit <= 200; unit++)
            session.Send(new Unassign(Id(unit)));
        session.Step(1);
        var turn = 0;

        AllocationGuard.AssertNone(
            () =>
            {
                var unit = 1 + (turn++ % 200);
                session.Send(new AssignDigger(Id(unit), Id(1 + (unit % 7))));
                session.Step(1);
                session.Send(new Unassign(Id(unit)));
                session.Step(1);
            },
            times: 100
        );
    }
}
