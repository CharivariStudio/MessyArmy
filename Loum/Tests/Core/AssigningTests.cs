using Loum.Authoring;
using Loum.Core;
using Loum.TestGame;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// Loum's jobs (decision 512), through the test game's <c>dig</c>: a unit holds at most one, given at SpawnSystem's slot,
/// ended replaced, cancelled or completed, each with its event; the index of who does what follows each slot and is
/// rebuilt by a load; the data's entry and the game's component are checked both ways when the sim is built; and what
/// the entry requires and grants.
/// </summary>
public sealed class AssigningTests
{
    /// <summary>
    /// The test game's data with its two jobs: diggers are strong, an idler isn't, a vole is through its clan's `shared`;
    /// digging, <c>dig</c>'s grant, adds 5 to grit.
    /// </summary>
    internal const string Text = """
        sim: { ticks_per_second: 20 }
        places: { types: { den: { size: 3 } } }
        clans:
          types:
            moles: { traits: {} }
            voles: { traits: {}, shared: { include: [ strong ] } }
        beasts:
          types:
            digger: { is: moles, traits: { include: [ strong, grit ], grit: { stats: { value: { start: 20 } } } } }
            idler: { is: moles, traits: { include: [ grit ], grit: { stats: { value: { start: 20 } } } } }
            vole: { is: voles, traits: { include: [ grit ], grit: { stats: { value: { start: 20 } } } } }
        traits:
          types:
            strong: {}
            digging: { modifiers: [ { stat: grit.value, flat: 5 } ] }
            resting: { modifiers: [ { stat: grit.value, flat: 1 } ] }
            grit: { stats: { value: { start: 0, max: 100 } } }
        jobs:
          look_schema: { name: text }
          layers: [ urge, task ]
          types:
            dig: { look: { name: "Dig" }, layer: task, requires: [ strong ], grants: digging }
            haul: { look: { name: "Haul" }, layer: task }
            rest: { look: { name: "Rest" }, layer: urge, grants: resting }
        """;

    private static readonly GameData Data = Load(Text);

    private static GameData Load(string text)
    {
        var load = GameData.Load(
            [("beasts.yaml", text)],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        return load.Data ?? throw new InvalidOperationException(string.Join("\n", load.Diagnostics));
    }

    // Diggers 1 to 3, idler 4, vole 5, Digging added.
    private static Sim New(int threads = 1)
    {
        var sim = SimColumns.NewSplit(
            1,
            Data,
            SimStart
                .Empty.Spawn(Data.Find<BeastEntry>("digger"), 3)
                .Spawn(Data.Find<BeastEntry>("idler"), 1)
                .Spawn(Data.Find<BeastEntry>("vole"), 1),
            threads,
            rowsPerWorker: 1 // so a few beasts' passes split at 4 threads
        );
        AddSystems(sim);
        return sim;
    }

    private static void AddSystems(Sim sim)
    {
        sim.Add(static setup => new Digging(setup));
        sim.Add(static setup => new Hauling(setup));
    }

    private static Moments Watch(Sim sim)
    {
        Moments? made = null;
        sim.Watch(setup => made = new Moments(setup));
        return made!; // !: Watch ran the factory
    }

    private static Ref<JobEntry> Dig => Data.Find<JobEntry>("dig").AsRef;

    private static SimId Id(long value) => new(value);

    // The units a crew lists, in its order.
    internal static SimId[] Units(ReadOnlySpan<JobHolder> holders)
    {
        var units = new SimId[holders.Length];
        for (var i = 0; i < units.Length; i++)
            units[i] = holders[i].Unit;
        return units;
    }

    private static int Grit(Sim sim, long unit) =>
        sim
            .World.GetStat(sim.SpawnSystem.Find(Id(unit)), sim.Content.KeyOf(Data.Stat(new StatKey("grit", "value"))))
            .Value;

    [Fact]
    public void An_assignment_starts_the_job_at_the_slot_with_its_event()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Step();

        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();

        Assert.Equal(new JobRef(Dig, Id(9), 1), sim.Assigning.Of(Id(1)));
        Assert.Equal([Id(1)], Units(sim.Assigning.On(Id(9))));
        Assert.Equal([new JobStarted(Id(1), Dig, Id(9), 1)], moments.Started);
        Assert.Empty(moments.Ended);
        Assert.Equal(new DigJob(Id(9), 1), sim.World.Get<DigJob>(sim.SpawnSystem.Find(Id(1)))); // its system dug once
    }

    [Fact]
    public void A_new_assignment_replaces_the_old_job_which_ends_replaced_first()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();

        sim.Send(0, new AssignDigger(Id(1), Id(8)));
        sim.Step();

        Assert.Equal(new JobRef(Dig, Id(8), 1), sim.Assigning.Of(Id(1)));
        Assert.True(sim.Assigning.On(Id(9)).IsEmpty);
        Assert.Equal([Id(1)], Units(sim.Assigning.On(Id(8))));
        Assert.Equal([new JobEnded(Id(1), Dig, Id(9), JobEnd.Replaced, 1)], moments.Ended);
        Assert.Equal([new JobStarted(Id(1), Dig, Id(9), 1), new JobStarted(Id(1), Dig, Id(8), 1)], moments.Started);
        Assert.Equal(new DigJob(Id(8), 1), sim.World.Get<DigJob>(sim.SpawnSystem.Find(Id(1)))); // the new job's own fields
    }

    [Fact]
    public void A_job_of_another_kind_takes_the_old_ones_component_off()
    {
        using var sim = New();
        var moments = Watch(sim);
        var haul = Data.Find<JobEntry>("haul").AsRef;
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();

        sim.Send(0, new AssignHauler(Id(1), Id(8)));
        sim.Step();
        var unit = sim.SpawnSystem.Find(Id(1));
        var hauling = (sim.World.Has<DigJob>(unit), sim.World.Get<HaulJob>(unit));
        sim.Send(0, new Unassign(Id(1)));
        sim.Step();

        Assert.Equal((false, new HaulJob(Id(8))), hauling);
        Assert.Equal(
            [
                new JobEnded(Id(1), Dig, Id(9), JobEnd.Replaced, 1),
                new JobEnded(Id(1), haul, Id(8), JobEnd.Cancelled, 1),
            ],
            moments.Ended
        );
        Assert.Equal([new JobStarted(Id(1), Dig, Id(9), 1), new JobStarted(Id(1), haul, Id(8), 1)], moments.Started);
        Assert.False(sim.World.Has<HaulJob>(sim.SpawnSystem.Find(Id(1))));
        Assert.Equal(haul, sim.Assigning.KindRef<HaulJob>());
    }

    [Fact]
    public void A_cancel_ends_the_job_cancelled()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();

        sim.Send(0, new Unassign(Id(1)));
        sim.Step();

        Assert.True(sim.Assigning.Of(Id(1)).IsNone);
        Assert.True(sim.Assigning.On(Id(9)).IsEmpty);
        Assert.False(sim.World.Has<DigJob>(sim.SpawnSystem.Find(Id(1))));
        Assert.Equal([new JobEnded(Id(1), Dig, Id(9), JobEnd.Cancelled, 1)], moments.Ended);
    }

    [Fact]
    public void A_cancel_of_a_unit_without_a_job_does_nothing()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Add(static setup => new Asker(setup));
        sim.Step();

        sim.Send(0, new AskOf(Id(2), Asking.Cancel));
        sim.Step();

        Assert.Empty(moments.Ended);
        Assert.Empty(moments.Started);
        Assert.True(sim.Assigning.Of(Id(2)).IsNone);
    }

    [Fact]
    public void Unassign_is_refused_for_no_living_unit_and_for_a_unit_without_a_job()
    {
        using var sim = New();
        var rejected = Rejected.Watch(sim);
        sim.Step();

        sim.Send(0, new Unassign(Id(2)));
        sim.Send(0, new Unassign(Id(99)));
        sim.Step();

        Assert.Equal(
            [
                new CommandRejected(0, 1, (int)UnassignRefusal.NoJob),
                new CommandRejected(0, 2, (int)UnassignRefusal.NoSuchUnit),
            ],
            rejected.Seen
        );
    }

    [Fact]
    public void A_complete_from_a_handler_ends_the_job_completed()
    {
        // Decision 512: a handler's complete, applied at SpawnSystem's first slot.
        using var sim = New();
        var moments = Watch(sim);
        sim.Send(0, new AssignDigger(Id(2), Id(9)));
        sim.Step();

        sim.Send(0, new FinishDig(Id(2)));
        sim.Step();

        Assert.True(sim.Assigning.Of(Id(2)).IsNone);
        Assert.Equal([new JobEnded(Id(2), Dig, Id(9), JobEnd.Completed, 1)], moments.Ended);
    }

    [Fact]
    public void A_complete_from_a_pass_ends_the_job_at_the_second_slot_its_grant_gone_on_that_tick()
    {
        // Decision 512: given at the first slot, completed in the Finisher's pass, ended at the second, before Loum's
        // passes, which take digging's 5 off grit on the same tick.
        using var sim = New();
        var moments = Watch(sim);
        sim.Add(static setup => new Finisher(setup));
        sim.Step();

        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();

        Assert.True(sim.Assigning.Of(Id(1)).IsNone);
        Assert.True(sim.Assigning.On(Id(9)).IsEmpty);
        Assert.False(sim.World.Has<DigJob>(sim.SpawnSystem.Find(Id(1))));
        Assert.Equal([new JobStarted(Id(1), Dig, Id(9), 1)], moments.Started);
        Assert.Equal([new JobEnded(Id(1), Dig, Id(9), JobEnd.Completed, 1)], moments.Ended);
        Assert.Equal(2_000, Grit(sim, 1));
    }

    [Fact]
    public void A_dig_deep_enough_is_completed_by_its_systems_pass()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        for (var tick = 1; tick < Digging.Deepest; tick++)
            sim.Step(); // one level a tick: Deepest - 1 deep

        var digging = sim.Assigning.Of(Id(1));
        sim.Step();

        Assert.Equal(new JobRef(Dig, Id(9), 1), digging);
        Assert.True(sim.Assigning.Of(Id(1)).IsNone);
        Assert.Equal([new JobEnded(Id(1), Dig, Id(9), JobEnd.Completed, 1)], moments.Ended);
    }

    [Fact]
    public void A_complete_asked_off_the_sims_thread_during_a_pass_is_refused()
    {
        using var sim = New();
        sim.Add(static setup => new OffThread(setup));
        sim.Step();
        sim.Send(0, new AssignDigger(Id(1), Id(9)));

        var refused = Assert.Throws<InvalidOperationException>(sim.Step);

        Assert.Contains("A system's pass asks on the sim's thread", refused.Message);
    }

    [Fact]
    public void Asks_of_one_tick_see_each_other_a_cancel_after_an_assignment_taking_the_new_job_off()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();

        sim.Send(0, new AssignDigger(Id(1), Id(8)));
        sim.Send(0, new Unassign(Id(1)));
        sim.Send(0, new AssignDigger(Id(3), Id(8)));
        sim.Step();

        Assert.True(sim.Assigning.Of(Id(1)).IsNone);
        Assert.False(sim.World.Has<DigJob>(sim.SpawnSystem.Find(Id(1))));
        Assert.Equal([Id(3)], Units(sim.Assigning.On(Id(8))));
        Assert.Equal(
            [new JobEnded(Id(1), Dig, Id(9), JobEnd.Replaced, 1), new JobEnded(Id(1), Dig, Id(8), JobEnd.Cancelled, 1)],
            moments.Ended
        );
        Assert.Equal(
            [
                new JobStarted(Id(1), Dig, Id(9), 1),
                new JobStarted(Id(1), Dig, Id(8), 1),
                new JobStarted(Id(3), Dig, Id(8), 1),
            ],
            moments.Started
        );
    }

    [Fact]
    public void A_job_ended_by_an_ask_is_held_by_none_of_the_ticks_later_asks()
    {
        // The second Unassign sees the first's: the job given this tick, then the one held before, gone either way.
        using var sim = New();
        var rejected = Rejected.Watch(sim);
        var moments = Watch(sim);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();

        sim.Send(0, new Unassign(Id(1)));
        sim.Send(0, new Unassign(Id(1)));
        sim.Send(0, new AssignDigger(Id(2), Id(9)));
        sim.Send(0, new Unassign(Id(2)));
        sim.Send(0, new Unassign(Id(2)));
        sim.Step();

        Assert.Equal(
            [
                new CommandRejected(0, 3, (int)UnassignRefusal.NoJob),
                new CommandRejected(0, 6, (int)UnassignRefusal.NoJob),
            ],
            rejected.Seen
        );
        Assert.Equal(
            [
                new JobEnded(Id(1), Dig, Id(9), JobEnd.Cancelled, 1),
                new JobEnded(Id(2), Dig, Id(9), JobEnd.Cancelled, 1),
            ],
            moments.Ended
        );
    }

    [Fact]
    public void A_unit_with_no_job_given_one_and_unassigned_on_one_tick_ends_holding_none()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Step();

        sim.Send(0, new AssignDigger(Id(2), Id(9)));
        sim.Send(0, new Unassign(Id(2)));
        sim.Step();

        Assert.True(sim.Assigning.Of(Id(2)).IsNone);
        Assert.False(sim.World.Has<DigJob>(sim.SpawnSystem.Find(Id(2))));
        Assert.Equal([new JobStarted(Id(2), Dig, Id(9), 1)], moments.Started);
        Assert.Equal([new JobEnded(Id(2), Dig, Id(9), JobEnd.Cancelled, 1)], moments.Ended);
    }

    [Fact]
    public void Two_jobs_of_two_kinds_given_on_one_tick_leave_the_last_ones_component_alone()
    {
        using var sim = New();
        sim.Step();

        sim.Send(0, new AssignDigger(Id(2), Id(9)));
        sim.Send(0, new AssignHauler(Id(2), Id(8)));
        sim.Step();
        var unit = sim.SpawnSystem.Find(Id(2));

        Assert.False(sim.World.Has<DigJob>(unit));
        Assert.Equal(new HaulJob(Id(8)), sim.World.Get<HaulJob>(unit));
        Assert.Equal(new JobRef(Data.Find<JobEntry>("haul").AsRef, Id(8), 1), sim.Assigning.Of(Id(2)));
    }

    [Fact]
    public void A_crew_lists_its_units_by_id_whatever_order_they_came_in()
    {
        using var sim = New();
        sim.Send(0, new AssignDigger(Id(3), Id(9)));
        sim.Step();
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Send(0, new AssignDigger(Id(2), Id(9)));
        sim.Step();
        var all = Units(sim.Assigning.On(Id(9)));

        sim.Send(0, new Unassign(Id(2)));
        sim.Step();

        Assert.Equal([Id(1), Id(2), Id(3)], all);
        Assert.Equal([Id(1), Id(3)], Units(sim.Assigning.On(Id(9))));
    }

    [Fact]
    public void CanTake_asks_what_the_entry_requires_from_the_unit_its_template_or_its_type()
    {
        using var sim = New();
        var rejected = Rejected.Watch(sim);
        sim.Step();

        sim.Send(0, new AssignDigger(Id(4), Id(9))); // the idler isn't strong
        sim.Send(0, new AssignDigger(Id(5), Id(9))); // the vole is, through its clan's `shared`
        sim.Step();

        Assert.Equal([new CommandRejected(0, 1, (int)DigRefusal.CantDig)], rejected.Seen);
        Assert.True(sim.Assigning.Of(Id(4)).IsNone);
        Assert.Equal(new JobRef(Dig, Id(9), 1), sim.Assigning.Of(Id(5)));
    }

    [Fact]
    public void The_jobs_grant_comes_and_goes_with_the_job()
    {
        using var sim = New();
        sim.Step();
        var before = Grit(sim, 1);

        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();
        var digging = Grit(sim, 1);
        var other = Grit(sim, 2);
        var lines = sim.TraitsOf(sim.SpawnSystem.Find(Id(1)));
        sim.Send(0, new Unassign(Id(1)));
        sim.Step();

        Assert.Equal(2_000, before);
        Assert.Equal(2_500, digging); // digging's 5
        Assert.Equal(2_000, other);
        Assert.Contains(lines, line => line.Text == "digging" && line.Source == "granted by Loum::TestGame::DigJob");
        Assert.Equal(2_000, Grit(sim, 1));
    }

    [Fact]
    public void A_unit_removed_on_its_job_leaves_the_index_with_no_event()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Add(static setup => new Asker(setup));
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Send(0, new AssignDigger(Id(2), Id(9)));
        sim.Step();

        sim.Send(0, new AskOf(Id(1), Asking.Remove));
        sim.Step(); // a tick, its events read

        Assert.True(sim.SpawnSystem.Find(Id(1)).IsNone);
        Assert.True(sim.Assigning.Of(Id(1)).IsNone);
        Assert.Equal([Id(2)], Units(sim.Assigning.On(Id(9))));
        Assert.Empty(moments.Ended);
    }

    [Fact]
    public void Unassign_of_a_unit_removed_on_its_job_is_refused_as_no_living_unit()
    {
        using var sim = New();
        var rejected = Rejected.Watch(sim);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();
        SimUnits.Delete(sim, Id(1));

        sim.Send(0, new Unassign(Id(1)));
        sim.Step();

        Assert.Equal([new CommandRejected(0, 2, (int)UnassignRefusal.NoSuchUnit)], rejected.Seen);
    }

    [Fact]
    public void A_cancel_of_a_unit_whose_removal_is_asked_does_nothing_its_job_going_with_it()
    {
        using var sim = New();
        var moments = Watch(sim);
        sim.Add(static setup => new Asker(setup));
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step();

        sim.Send(0, new AskOf(Id(1), Asking.RemoveThenCancel));
        sim.Step();

        Assert.True(sim.SpawnSystem.Find(Id(1)).IsNone);
        Assert.True(sim.Assigning.On(Id(9)).IsEmpty);
        Assert.Empty(moments.Ended);
    }

    [Fact]
    public void A_load_fills_the_index_again_from_the_job_components()
    {
        using var sim = New();
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Send(0, new AssignDigger(Id(2), Id(9)));
        sim.Send(0, new AssignDigger(Id(3), Id(8)));
        sim.Step();
        sim.Step();
        var folder = Directory.CreateTempSubdirectory("loum-jobs-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(sim, path);

            using var loaded = Sim.Load(path, Data, SaveCheck.Strict, AddSystems, threads: 1).Sim!; // !: this build's own save

            Assert.Equal(new JobRef(Dig, Id(9), 1), loaded.Assigning.Of(Id(1)));
            Assert.Equal(new JobRef(Dig, Id(8), 1), loaded.Assigning.Of(Id(3)));
            Assert.Equal([Id(1), Id(2)], Units(loaded.Assigning.On(Id(9))));
            Assert.Equal([Id(3)], Units(loaded.Assigning.On(Id(8))));
            Assert.Equal(sim.Checksum(), loaded.Checksum());
            Assert.Equal(Grit(sim, 1), Grit(loaded, 1));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

#if LOUM_NAMES
    [Fact]
    public void A_hot_reload_fills_the_index_again_too()
    {
        using var sim = New();
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Send(0, new AssignHauler(Id(4), Id(9)));
        sim.Step();

        using var reloaded = sim.Reload(Data, AddSystems).Sim!; // !: the same data, a dev load

        Assert.Equal(new JobRef(Dig, Id(9), 1), reloaded.Assigning.Of(Id(1)));
        Assert.Equal([Id(1), Id(4)], Units(reloaded.Assigning.On(Id(9))));
    }
#endif

    [Fact]
    public void Jobs_carry_on_across_a_load_as_in_the_run_that_saved_them()
    {
        // Past Digging.Deepest: units 1 and 3 complete in the pass on one tick, after the load, at the second slot.
        Assert.Empty(SaveKit.Continuation(Data, Played, AddSystems, ticks: Digging.Deepest));
        using var played = Played(threads: 1);
        var digging = Units(played.Assigning.On(Id(9)));
        for (var tick = 0; tick < Digging.Deepest; tick++)
            played.Step();
        Assert.Equal([Id(3)], digging); // unit 1 moved to 8
        Assert.True(played.Assigning.Of(Id(1)).IsNone && played.Assigning.Of(Id(3)).IsNone); // both dug out
    }

    // A run of a few jobs, at `threads`, assigned, replaced, cancelled and completed on its ticks.
    private static Sim Played(int threads)
    {
        var sim = New(threads);
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Send(0, new AssignDigger(Id(2), Id(9)));
        sim.Step();
        sim.Send(0, new AssignDigger(Id(1), Id(8)));
        sim.Send(0, new AssignDigger(Id(3), Id(9)));
        sim.Send(0, new AssignDigger(Id(5), Id(8)));
        sim.Step();
        sim.Send(0, new Unassign(Id(2)));
        sim.Send(0, new FinishDig(Id(5)));
        sim.Step();
        return sim;
    }

    [Fact]
    public void A_jobs_component_without_its_entry_is_refused_when_the_sim_is_built()
    {
        var data = Load(Text.Replace("dig: { look:", "mine: { look:", StringComparison.Ordinal));

        var refused = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.Contains("DigJob is the component of jobs.dig, which this data has no entry of", refused.Message);
    }

    [Fact]
    public void An_entry_without_its_component_is_refused_when_the_sim_is_built()
    {
        var data = Load(Text + "\n    mine: { look: { name: \"Mine\" }, layer: task }");

        var refused = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.Contains("jobs.mine has no component in the game's code", refused.Message);
    }

    [Fact]
    public void A_job_granting_a_trait_with_stats_is_an_error_at_its_line()
    {
        var load = GameData.Load(
            [("beasts.yaml", Text.Replace("grants: digging", "grants: grit", StringComparison.Ordinal))],
            Loum.TestGame.LoumGame.Definition,
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        var error = Assert.Single(load.Diagnostics, static d => d.Severity == Severity.Error);
        Assert.Contains("`jobs.dig` grants `grit`, a trait with stats", error.Message);
        Assert.Equal(22, error.Range.Line); // `dig:`'s
    }

    [Fact]
    public void SpawnSystem_refuses_a_jobs_component_asked_of_it_directly()
    {
        using var sim = New();
        Bypass? made = null;
        sim.Add(setup => made = new Bypass(setup));
        sim.Step();

        sim.Send(0, new BypassAsk(Id(1)));
        sim.Step();

        Assert.Contains(
            made!.Refused,
            static r =>
                r.Contains("DigJob is a job's component: Assigning gives and takes it", StringComparison.Ordinal)
        ); // !: Add ran the factory
    }

    [Fact]
    public void An_unregistered_job_is_refused_and_a_registration_after_the_first_tick_too()
    {
        using var sim = new Sim(1, Data, SimStart.Empty.Spawn(Data.Find<BeastEntry>("digger"), 1), threads: 1);
        Bypass? made = null;
        sim.Add(setup => made = new Bypass(setup));
        sim.Step();

        sim.Send(0, new BypassAsk(Id(1), Assign: true));
        sim.Step();
        var late = Assert.Throws<InvalidOperationException>(() => made!.Late.Register<DigJob>()); // !: as above

        Assert.Contains(made!.Refused, static r => r.Contains("DigJob isn't registered", StringComparison.Ordinal)); // !: as above
        Assert.Contains("registered after the sim's first tick", late.Message);
    }

    [Fact]
    public void A_sim_none_of_whose_systems_registers_a_job_publishes_no_job_event()
    {
        using var sim = new Sim(1, Data, SimStart.Empty);

        Assert.DoesNotContain(sim.DescribeSave().Events, static e => e.Name.Contains("Job", StringComparison.Ordinal));
        var unhandled = Assert.Throws<InvalidOperationException>(() => sim.Send(0, new Unassign(Id(1))));
        Assert.Contains("No system handles Unassign", unhandled.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_job_registered_by_a_system_whose_factory_failed_is_forgotten_with_it()
    {
        using var sim = new Sim(1, Data, SimStart.Empty.Spawn(Data.Find<BeastEntry>("digger"), 1), threads: 1);

        Assert.Throws<InvalidOperationException>(() => sim.Add<Digging>(static setup => throw Failing(setup)));
        Bypass? made = null;
        sim.Add(setup => made = new Bypass(setup));
        sim.Step();
        sim.Send(0, new BypassAsk(Id(1), Assign: true));
        sim.Step();

        Assert.Contains(made!.Refused, static r => r.Contains("DigJob isn't registered", StringComparison.Ordinal)); // !: Add ran the factory
        Assert.DoesNotContain(sim.DescribeSave().Events, static e => e.Name.Contains("Job", StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => sim.Send(0, new Unassign(Id(1))));
    }

    // A factory that registers dig, then throws, as a broken one would.
    private static InvalidOperationException Failing(SystemSetup setup)
    {
        setup.Assigning().Register<DigJob>();
        return new InvalidOperationException("A factory failing once its job is registered.");
    }

#if LOUM_NAMES
    [Fact]
    public void A_dev_build_refuses_a_jobs_target_changed_behind_it()
    {
        using var sim = New();
        sim.Add(static setup => new Redirect(setup));
        sim.Send(0, new AssignDigger(Id(1), Id(9)));
        sim.Step(); // Redirect moves it onto 7 in its pass

        sim.Send(0, new Unassign(Id(1)));
        var refused = Assert.Throws<InvalidOperationException>(sim.Step);

        Assert.Contains("works on 7, but it was given on 9: a job's target is fixed", refused.Message);
    }

    // Writes every digger's target, which a job's system never does.
    private sealed class Redirect(SystemSetup setup) : ISystem
    {
        private readonly RedirectQuery _diggers = RedirectQuery.Build(setup.World);

        public void Run(in Tick tick)
        {
            foreach (var row in _diggers)
                row.DigJob.Place = new SimId(7);
        }
    }
#endif

    // On the sim's thread, which an await would leave.
    private static void Save(Sim sim, string path)
    {
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
    }

    // The job events of every tick, in order.
    private sealed class Moments(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<JobStarted> _started = setup.Events<JobStarted>();
        private readonly WatchReader<JobEnded> _ended = setup.Events<JobEnded>();

        public List<JobStarted> Started { get; } = [];

        public List<JobEnded> Ended { get; } = [];

        public void Watch(in Tick tick)
        {
            Started.AddRange(_started.Read().ToArray());
            Ended.AddRange(_ended.Read().ToArray());
        }
    }

    // The rejections of every tick, in order.
    private sealed class Rejected(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<CommandRejected> _rejected = setup.Events<CommandRejected>();

        public List<CommandRejected> Seen { get; } = [];

        public static Rejected Watch(Sim sim)
        {
            Rejected? made = null;
            sim.Watch(setup => made = new Rejected(setup));
            return made!; // !: Watch ran the factory
        }

        public void Watch(in Tick tick) => Seen.AddRange(_rejected.Read().ToArray());
    }

    // Completes unit 1's job in its pass, applied at SpawnSystem's second slot.
    private sealed class Finisher(SystemSetup setup) : ISystem
    {
        private readonly Assigning _assigning = setup.Assigning();

        public void Run(in Tick tick)
        {
            if (!_assigning.Of(new SimId(1)).IsNone)
                _assigning.Complete<DigJob>(new SimId(1));
        }
    }

    // Completes unit 1's job from another thread during its pass, which SpawnSystem refuses.
    private sealed class OffThread(SystemSetup setup) : ISystem
    {
        private readonly Assigning _assigning = setup.Assigning();

        public void Run(in Tick tick)
        {
            if (_assigning.Of(new SimId(1)).IsNone)
                return;
            Exception? refused = null;
            var other = new Thread(() =>
            {
                try
                {
                    _assigning.Complete<DigJob>(new SimId(1));
                }
                catch (InvalidOperationException error)
                {
                    refused = error;
                }
            });
            other.Start();
            other.Join();
            if (refused is not null)
                throw refused;
        }
    }

    internal enum Asking
    {
        Remove, // the unit removed
        RemoveThenCancel, // removed, then its job cancelled: the job goes with it
        Cancel, // its job cancelled, from code
    }

    [ConsoleHidden]
    internal readonly record struct AskOf(SimId Unit, Asking How);

    // Asks SpawnSystem and Assigning what its commands say, in one handler.
    private sealed class Asker : ISystem, ICommandHandler<AskOf>
    {
        private readonly SpawnSystem _spawning;
        private readonly Assigning _assigning;

        public Asker(SystemSetup setup)
        {
            _spawning = setup.SpawnSystem();
            _assigning = setup.Assigning();
            setup.Handle(this);
        }

        public void Handle(in Tick tick, in Command<AskOf> command)
        {
            var (unit, how) = command.Value;
            if (how != Asking.Cancel)
                _spawning.Despawn(unit);
            if (how != Asking.Remove)
                _assigning.Cancel<DigJob>(unit);
        }

        public void Run(in Tick tick) { }
    }

    [ConsoleHidden]
    internal readonly record struct BypassAsk(SimId Unit, bool Assign = false);

    // Asks SpawnSystem for a job's component itself, or assigns a job no system registered; keeps the refusals.
    private sealed class Bypass : ISystem, ICommandHandler<BypassAsk>
    {
        private readonly SpawnSystem _spawning;

        public Bypass(SystemSetup setup)
        {
            _spawning = setup.SpawnSystem();
            Late = setup.Assigning();
            setup.Handle(this);
        }

        public Assigning Late { get; }

        public List<string> Refused { get; } = [];

        public void Handle(in Tick tick, in Command<BypassAsk> command)
        {
            try
            {
                if (command.Value.Assign)
                    Late.Assign(command.Value.Unit, new DigJob(new SimId(9), 0));
                else
                    _spawning.Add(command.Value.Unit, new DigJob(new SimId(9), 0));
            }
            catch (InvalidOperationException refused)
            {
                Refused.Add(refused.Message);
            }
        }

        public void Run(in Tick tick) { }
    }
}

#if LOUM_NAMES
/// <summary>Every digger's job, written: what a dev build's check of a job's target is tested with.</summary>
[Loum.Ecs.Write<DigJob>]
internal readonly partial struct RedirectQuery;
#endif
